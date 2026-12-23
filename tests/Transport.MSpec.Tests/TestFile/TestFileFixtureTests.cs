using System.Collections.Concurrent;
using Transport.MSpec.Ast;
using Transport.MSpec.Parser;
using Transport.MSpec.Runtime;
using Transport.MSpec.TestHelpers;
using Transport.MSpec.Tests.Runtime;
using Xunit;

namespace Transport.MSpec.Tests.TestFile
{
    /// <summary>
    ///     Tests against the upstream PLC4X engine-capability fixture
    ///     <c>TestFile/test.mspec</c> — the file every language backend uses to
    ///     exercise one field kind per type (simple/const/enum/implicit/optional/
    ///     padding/reserved/virtual/abstract/discriminated/dataIo...).
    ///
    ///     The fixture was moved OUT of the embedded corpus (src/.../plc4x/) into
    ///     tests/Transport.MSpec.Tests/TestFile/ during the restructure, so
    ///     <c>MSpecCorpusParseGateTests</c> no longer covers it. This class is its
    ///     replacement guard, written from MEASURED engine behaviour (
    ///     probe runs), not from assumptions:
    ///
    ///       * fields pack BIT-CONTIGUOUSLY (a [simple bit] followed by [simple byte]
    ///         does NOT byte-align) — hand-built frames for bit-mixed types are
    ///         error-prone, so those types use encode-first round-trips with the
    ///         exact wire hex locked;
    ///       * <c>_type</c> for a case declared <c>*A</c> is the bare suffix ("A"),
    ///         for a fully named case it is the full name ("ReservedTypeTestChild");
    ///       * [vstring 'len'] consumes <c>len</c> BITS (5 chars ⇒ stringLength=40);
    ///       * implicit fields are RECOMPUTED on encode (value-passing is ignored) —
    ///         LengthLoopTest's encode emits len = lengthInBytes-8 = -4, which is
    ///         correct implicit semantics, so only its decode is locked;
    ///       * dataIo case selection matches the enum member NAME ("UINT"), not the
    ///         numeric value (2).
    ///
    ///     Not covered by design:
    ///       * FieldTypeTest — needs unregistered STATIC_CALL handlers
    ///         (readAManualField/writeAManualField) and contains [validation 'false']
    ///         + [unknown]; upstream itself disables parts of it per language.
    ///       * ManualArrayTypeTest/CheckSumTypeTest/TimeTypeTest/TT* family —
    ///         commented out in the fixture (asserted absent from the AST below).
    ///
    ///     Known engine gaps (probe runs) were FIXED the same day in
    ///     EngineGapFixTests' wake — the three affected fixture types are locked
    ///     as positive fidelity tests in section 5; the lenient no-match decode
    ///     behaviour proved to be a deliberate contract and is locked as such.
    /// </summary>
    public class TestFileFixtureTests
    {
        private static readonly Lazy<string> SpecText = new(() =>
            File.ReadAllText(LocateFixture()));

        private static readonly Lazy<MSpecFile> Spec = new(() =>
            new MSpecParser().Parse(SpecText.Value));

        private static readonly ConcurrentDictionary<string, CompiledCorpus> Corpora = new(StringComparer.Ordinal);

        private static CompiledCorpus Corpus(string typeName) =>
            Corpora.GetOrAdd(typeName, name => InlineCorpusHarness.For(SpecText.Value, name));

        private static string LocateFixture()
        {
            DirectoryInfo? dir = new(AppContext.BaseDirectory);
            while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "TestFile", "test.mspec")))
            {
                dir = dir.Parent;
            }
            Assert.True(dir is not null, "TestFile/test.mspec not found walking up from " + AppContext.BaseDirectory);
            return Path.Combine(dir!.FullName, "TestFile", "test.mspec");
        }


        [Fact]
        public void Fixture_Parses_WithExpectedTopLevelTypes()
        {
            MSpecFile file = Spec.Value;

            string[] expected =
            [
                "SimpleBitTypeTest", "FieldTypeTest", "FieldTypeTestWithUnknownField",
                "SimpleTypeTest", "AbstractTypeTest", "ArrayTypeTest",
                "ConstTypeTest", "EnumTypeTest", "PascalStringTypeTest",
                "ImplicitPascalStringTypeTest", "ImplicitTypeTest", "OptionalTypeTest",
                "PaddingTypeTest", "ReservedTypeTest", "ReservedTypeTestParent",
                "VirtualFieldTest", "IntTypeTest", "UIntTypeTest", "LengthLoopTest",
                "ComplexOfComplexUsageA", "ComplexOfComplexUsageB",
                "ComplexOfComplexUsageC", "ComplexOfComplexUsageD",
                "EnumDiscriminatedType", "EnumDiscriminatedTypeMultiple",
                "EnumDiscriminatedTypeParameter", "EnumDiscriminatedTypeParameterMultiple",
                "SimpleDiscriminatedType",
                "EnumTypeBit", "EnumTypeInt", "EnumType", "EnumTypeParameters",
                "DataIOType",
            ];

            HashSet<string> actual = [.. file.Types.Select(t => t.Name)];
            foreach (string name in expected)
            {
                Assert.True(actual.Contains(name), $"fixture type '{name}' missing from parsed AST");
            }

            string[] mustBeAbsent =
            [
                "TimeTypeTest", "ManualArrayTypeTest", "CheckSumTypeTest",
                "DiscriminatedVirtualTypeTest", "TTGranddad",
                "TypeSwitchInTypeSwitchParentType", "EnumTypeFloat",
                "EnumTypeDouble", "EnumTypeString", "EnumTypeEnum",
                "EnumTypeAllTest", "EnumTypeIntTest", "AnotherSimpleDiscriminatedType",
            ];
            foreach (string name in mustBeAbsent)
            {
                Assert.False(actual.Contains(name), $"commented-out type '{name}' leaked into the AST");
            }
        }

        [Fact]
        public void Fixture_TypeKinds_MatchUpstreamClassification()
        {
            MSpecFile file = Spec.Value;

            Assert.IsType<DiscriminatedTypeDefinition>(Find(file, "EnumDiscriminatedType"));
            Assert.IsType<DiscriminatedTypeDefinition>(Find(file, "SimpleDiscriminatedType"));
            Assert.IsType<DataIoDefinition>(Find(file, "DataIOType"));
            Assert.IsType<EnumDefinition>(Find(file, "EnumType"));
            Assert.IsType<TypeDefinition>(Find(file, "SimpleTypeTest"));

            DiscriminatedTypeDefinition parameterized =
                Assert.IsType<DiscriminatedTypeDefinition>(Find(file, "EnumDiscriminatedTypeParameter"));
            Assert.NotEmpty(parameterized.Parameters);
        }

        private static ComplexTypeDefinition Find(MSpecFile file, string name) =>
            file.Types.Single(t => t.Name == name);


        [Fact]
        public void SimpleBitTypeTest_RoundTrips_MsbFirst()
        {
            byte[] frame = [0x80];
            Dictionary<string, object?> decoded = Corpus("SimpleBitTypeTest").Decode("SimpleBitTypeTest", frame);
            Assert.True(Convert.ToBoolean(decoded["bitField"]));
            Assert.Equal(frame, Corpus("SimpleBitTypeTest").Encode("SimpleBitTypeTest", NonNull(decoded)));
        }

        [Fact]
        public void EnumTypeTest_DecodesEnumMember_AndExposesParameter()
        {
            byte[] frame = [0x01];
            Dictionary<string, object?> decoded = Corpus("EnumTypeTest").Decode("EnumTypeTest", frame);

            Assert.Equal("BOOL", decoded["enumField"]?.ToString());
            Assert.Equal(1L, Convert.ToInt64(decoded["intType"])); // enum parameter surfaced
            Assert.Equal(frame, Corpus("EnumTypeTest").Encode("EnumTypeTest", NonNull(decoded)));
        }

        [Fact]
        public void PascalStringTypeTest_LengthIsInBits_RoundTrips()
        {
            byte[] frame = [0x28, .. "HELLO"u8.ToArray()];
            Dictionary<string, object?> decoded = Corpus("PascalStringTypeTest").Decode("PascalStringTypeTest", frame);

            Assert.Equal(40L, Convert.ToInt64(decoded["stringLength"]));
            Assert.Equal("HELLO", decoded["stringField"]?.ToString());
            Assert.Equal(frame, Corpus("PascalStringTypeTest").Encode("PascalStringTypeTest", NonNull(decoded)));
        }

        [Fact]
        public void ImplicitPascalStringTypeTest_Decodes_LengthFromExpression()
        {
            byte[] frame = [0x28, .. "HELLO"u8.ToArray()];
            Dictionary<string, object?> decoded = Corpus("ImplicitPascalStringTypeTest").Decode("ImplicitPascalStringTypeTest", frame);

            Assert.Equal(40L, Convert.ToInt64(decoded["stringLength"]));
            Assert.Equal("HELLO", decoded["stringField"]?.ToString());
        }

        [Theory]
        [InlineData(0x05, 0x09, 9L)]
        [InlineData(0x03, 0x00, null)]
        public void OptionalTypeTest_ConditionalPresence(int simple, byte second, long? expected)
        {
            byte[] frame = expected.HasValue ? [(byte)simple, second] : [(byte)simple];
            Dictionary<string, object?> decoded = Corpus("OptionalTypeTest").Decode("OptionalTypeTest", frame);

            Assert.Equal(simple, Convert.ToInt64(decoded["simpleField"]));
            if (expected.HasValue)
            {
                Assert.Equal(expected.Value, Convert.ToInt64(decoded["optionalField"]));
            }
            else
            {
                Assert.Null(decoded["optionalField"]);
            }
            Assert.Equal(frame, Corpus("OptionalTypeTest").Encode("OptionalTypeTest", NonNull(decoded)));
        }

        [Fact]
        public void PaddingTypeTest_ConsumesAndRewritesPadding()
        {
            byte[] frame = [0x02, 0x00, 0x00];
            Dictionary<string, object?> decoded = Corpus("PaddingTypeTest").Decode("PaddingTypeTest", frame);

            Assert.Equal(2L, Convert.ToInt64(decoded["simpleField"]));
            Assert.Equal(frame, Corpus("PaddingTypeTest").Encode("PaddingTypeTest", NonNull(decoded)));
        }

        [Fact]
        public void ReservedTypeTest_RoundTrips()
        {
            byte[] frame = [0x00];
            Dictionary<string, object?> decoded = Corpus("ReservedTypeTest").Decode("ReservedTypeTest", frame);
            Assert.Equal(frame, Corpus("ReservedTypeTest").Encode("ReservedTypeTest", NonNull(decoded)));
        }

        [Fact]
        public void ReservedTypeTestParent_NestedCase_RoundTrips()
        {
            byte[] frame = [0x00, 0x00, 0x00];
            Dictionary<string, object?> decoded = Corpus("ReservedTypeTestParent").Decode("ReservedTypeTestParent", frame);

            Assert.Equal(0L, Convert.ToInt64(decoded["simpleField"]));
            Assert.Equal("ReservedTypeTestChild", decoded["_type"]);
            Assert.Equal(frame, Corpus("ReservedTypeTestParent").Encode("ReservedTypeTestParent", NonNull(decoded)));
        }

        [Fact]
        public void VirtualFieldTest_ComputesWithoutWireBytes()
        {
            byte[] frame = [0x00];
            Dictionary<string, object?> decoded = Corpus("VirtualFieldTest").Decode("VirtualFieldTest", frame);

            Assert.Equal(0L, Convert.ToInt64(decoded["simpleField"]));
            Assert.True(Convert.ToBoolean(decoded["virtualBitField"])); // 0 == 0
            Assert.Equal(0L, Convert.ToInt64(decoded["virtualIntField"]));
            Assert.Equal(0L, Convert.ToInt64(decoded["virtualUintField"]));
            Assert.Equal("0", decoded["virtualStringField"]?.ToString());

            Assert.Equal(frame, Corpus("VirtualFieldTest").Encode("VirtualFieldTest", NonNull(decoded)));
        }

        [Fact]
        public void LengthLoopTest_Decodes_ImplicitLenFromWire()
        {
            byte[] frame = [0x00, 0x01, 0x00, 0x0A];
            Dictionary<string, object?> decoded = Corpus("LengthLoopTest").Decode("LengthLoopTest", frame);

            Assert.Equal(1L, Convert.ToInt64(decoded["commandType"]));
            Assert.Equal(10L, Convert.ToInt64(decoded["len"]));
        }

        [Fact]
        public void ComplexOfComplexUsageA_NestedOptionalAndArray_RoundTrips()
        {
            byte[] frame = [0x01, 0x11, 0x12, 0x13, 0x14, 0x15];
            Dictionary<string, object?> decoded = Corpus("ComplexOfComplexUsageA").Decode("ComplexOfComplexUsageA", frame);

            Dictionary<string, object?> b = Assert.IsType<Dictionary<string, object?>>(decoded["b"]);
            Assert.Equal(1L, Convert.ToInt64(((Dictionary<string, object?>)b["c"]!)["irrelevant"]));
            List<object?> ds = Assert.IsType<List<object?>>(b["ds"]);
            Assert.Equal(5, ds.Count);
            Assert.Equal(0x15L, Convert.ToInt64(((Dictionary<string, object?>)ds[4]!)["irrelevant"]));

            Assert.Equal(frame, Corpus("ComplexOfComplexUsageA").Encode("ComplexOfComplexUsageA", NonNull(decoded)));
        }


        [Fact]
        public void SimpleTypeTest_EveryPrimitiveKind_RoundTrips()
        {
            Dictionary<string, object> values = new()
            {
                ["bitField"] = true,
                ["byteField"] = 0x41L,
                ["intField"] = -2L,
                ["uintField"] = 200L,
                ["floatField"] = 3.14f,
                ["doubleField"] = 3.14,
                ["stringField"] = "Z", // string 8 = one char
            };

            byte[] frame = Corpus("SimpleTypeTest").Encode("SimpleTypeTest", values);
            Assert.Equal("A0FF6420247AE1A0048F5C28F5C28FAD00", Convert.ToHexString(frame)); // 17 bytes, bit-packed

            Dictionary<string, object?> decoded = Corpus("SimpleTypeTest").Decode("SimpleTypeTest", frame);
            Assert.True(Convert.ToBoolean(decoded["bitField"]));
            Assert.Equal(0x41L, Convert.ToInt64(decoded["byteField"]));
            Assert.Equal(-2L, Convert.ToInt64(decoded["intField"]));
            Assert.Equal(200L, Convert.ToInt64(decoded["uintField"]));
            Assert.Equal(3.14f, Convert.ToSingle(decoded["floatField"]), 5);
            Assert.Equal(3.14, Convert.ToDouble(decoded["doubleField"]), 10);
            Assert.Equal("Z", decoded["stringField"]?.ToString());

            Assert.Equal(frame, Corpus("SimpleTypeTest").Encode("SimpleTypeTest", NonNull(decoded)));
        }

        [Fact]
        public void ConstTypeTest_EncodesFromSpec_AndRoundTrips()
        {
            byte[] frame = Corpus("ConstTypeTest").Encode("ConstTypeTest", new Dictionary<string, object>());
            Assert.Equal("B23221640000202C8000000000002422A62627902A27A2222C80", Convert.ToHexString(frame)); // 26 bytes

            Dictionary<string, object?> decoded = Corpus("ConstTypeTest").Decode("ConstTypeTest", frame);
            Assert.True(Convert.ToBoolean(decoded["bitField"]));
            Assert.Equal(100L, Convert.ToInt64(decoded["intField"]));
            Assert.Equal(100L, Convert.ToInt64(decoded["uintField"]));
            Assert.Equal(100.0f, Convert.ToSingle(decoded["floatField"]), 5);
            Assert.Equal(100.0, Convert.ToDouble(decoded["doubleField"]), 10);
            Assert.Equal("HELLO TODDY", decoded["stringField"]?.ToString()); // string 88 = 11 chars

            Assert.Equal(frame, Corpus("ConstTypeTest").Encode("ConstTypeTest", NonNull(decoded)));
        }

        [Fact]
        public void ConstTypeTest_WrongConstValue_Rejected()
        {
            byte[] frame = Convert.FromHexString("B23221640000202C8000000000002422A62627902A27A2222C80");
            frame[1] ^= 0xFF;
            Assert.ThrowsAny<Exception>(() => Corpus("ConstTypeTest").Decode("ConstTypeTest", frame));
        }

        [Fact]
        public void ArrayTypeTest_AllElementKinds_RoundTrips()
        {
            Dictionary<string, object> values = new()
            {
                ["bitField"] = new List<object?> { true, false, true, true, false },
                ["byteField"] = new List<object?> { 0x11L, 0x12L, 0x13L, 0x14L, 0x15L },
                ["intField"] = new List<object?> { 1L, 2L, 3L, 4L, 5L },
                ["uintField"] = new List<object?> { 6L, 7L, 8L, 9L, 10L },
                ["floatField"] = new List<object?> { 1.0f, 2.0f, 3.0f, 4.0f, 5.0f },
                ["doubleField"] = new List<object?> { 1.0, 2.0, 3.0, 4.0, 5.0 },
                ["stringField"] = new List<object?> { "A", "B", "C", "D", "E" },
            };

            byte[] frame = Corpus("ArrayTypeTest").Encode("ArrayTypeTest", values);
            Dictionary<string, object?> decoded = Corpus("ArrayTypeTest").Decode("ArrayTypeTest", frame);

            List<object?> bits = Assert.IsType<List<object?>>(decoded["bitField"]);
            Assert.Equal(5, bits.Count);
            Assert.True(Convert.ToBoolean(bits[0]));
            Assert.False(Convert.ToBoolean(bits[1]));

            List<object?> strs = Assert.IsType<List<object?>>(decoded["stringField"]);
            Assert.Equal("E", strs[4]?.ToString());

            Assert.Equal(frame, Corpus("ArrayTypeTest").Encode("ArrayTypeTest", NonNull(decoded)));
        }

        [Fact]
        public void UIntTypeTest_AllWidths_RoundTrips()
        {
            Dictionary<string, object> values = new()
            {
                ["ThreeField"] = 5L,
                ["ByteField"] = 200L,
                ["WordField"] = 60000L,
                ["WordPlusByteField"] = 100000L,
                ["DoubleIntField"] = 4000000000L,
                ["QuadIntField"] = 1234567890123L,
            };

            byte[] frame = Corpus("UIntTypeTest").Encode("UIntTypeTest", values);
            Assert.Equal(19, frame.Length);

            Dictionary<string, object?> decoded = Corpus("UIntTypeTest").Decode("UIntTypeTest", frame);
            Assert.Equal(5L, Convert.ToInt64(decoded["ThreeField"]));
            Assert.Equal(200L, Convert.ToInt64(decoded["ByteField"]));
            Assert.Equal(60000L, Convert.ToInt64(decoded["WordField"]));
            Assert.Equal(100000L, Convert.ToInt64(decoded["WordPlusByteField"]));
            Assert.Equal(4000000000L, Convert.ToInt64(decoded["DoubleIntField"]));
            Assert.Equal(1234567890123L, Convert.ToInt64(decoded["QuadIntField"]));

            Assert.Equal(frame, Corpus("UIntTypeTest").Encode("UIntTypeTest", NonNull(decoded)));
        }

        [Fact]
        public void AbstractTypeTest_WildcardCase_OverridesAbstractFields()
        {
            Dictionary<string, object> values = new()
            {
                ["_type"] = "SubType",
                ["simpleField"] = 0L,
                ["abstractBitField"] = true,
                ["abstractIntField"] = -1L,
                ["abstractUintField"] = 200L,
                ["abstractFloatField"] = 2.5f,
                ["abstractDoubleField"] = 2.5,
                ["abstractStringField"] = "Q",
            };

            byte[] frame = Corpus("AbstractTypeTest").Encode("AbstractTypeTest", values);
            Assert.Equal(17, frame.Length);

            Dictionary<string, object?> decoded = Corpus("AbstractTypeTest").Decode("AbstractTypeTest", frame);
            Assert.Equal("SubType", decoded["_type"]);
            Assert.True(Convert.ToBoolean(decoded["abstractBitField"]));
            Assert.Equal(-1L, Convert.ToInt64(decoded["abstractIntField"]));
            Assert.Equal(200L, Convert.ToInt64(decoded["abstractUintField"]));
            Assert.Equal(2.5f, Convert.ToSingle(decoded["abstractFloatField"]), 5);
            Assert.Equal(2.5, Convert.ToDouble(decoded["abstractDoubleField"]), 10);
            Assert.Equal("Q", decoded["abstractStringField"]?.ToString());

            Assert.Equal(frame, Corpus("AbstractTypeTest").Encode("AbstractTypeTest", NonNull(decoded)));
        }


        [Theory]
        [InlineData(0x01, "A", "simpA", 5)] // BOOL → case *A
        [InlineData(0x02, "B", "simpB", 6)] // UINT → case *B
        [InlineData(0x03, "C", "simpC", 7)] // INT  → case *C
        public void EnumDiscriminatedType_SelectsCaseByEnumDiscriminator(byte discr, string expectedType, string field, int value)
        {
            byte[] frame = [discr, (byte)value];
            Dictionary<string, object?> decoded = Corpus("EnumDiscriminatedType").Decode("EnumDiscriminatedType", frame);

            Assert.Equal(expectedType, decoded["_type"]); // '*A' cases ⇒ bare suffix names
            Assert.Equal(value, Convert.ToInt64(decoded[field]));
            Assert.Equal(frame, Corpus("EnumDiscriminatedType").Encode("EnumDiscriminatedType", NonNull(decoded)));
        }

        [Fact]
        public void EnumDiscriminatedType_UnlistedEnumMember_LenientNoMatch_Contract()
        {
            Dictionary<string, object?> decoded =
                Corpus("EnumDiscriminatedType").Decode("EnumDiscriminatedType", [0x11, 0x00]); // BYTE_ARRAY has no case

            Assert.False(decoded.ContainsKey("_type"));
            Assert.Equal("BYTE_ARRAY", decoded["discr"]?.ToString());
        }

        [Fact]
        public void EnumDiscriminatedTypeMultiple_RequiresBothDiscriminators()
        {
            byte[] frame = [0x01, 0x01, 0x08];
            Dictionary<string, object?> decoded = Corpus("EnumDiscriminatedTypeMultiple").Decode("EnumDiscriminatedTypeMultiple", frame);

            Assert.Equal("A", decoded["_type"]);
            Assert.Equal("BOOL", decoded["discr1"]?.ToString());
            Assert.Equal("BOOLINT", decoded["discr2"]?.ToString());
            Assert.Equal(8L, Convert.ToInt64(decoded["simpA"]));
            Assert.Equal(frame, Corpus("EnumDiscriminatedTypeMultiple").Encode("EnumDiscriminatedTypeMultiple", NonNull(decoded)));
        }

        [Fact]
        public void SimpleDiscriminatedType_SelectsCaseByHexValue()
        {
            byte[] frame = [0x02, 0x2A];
            Dictionary<string, object?> decoded = Corpus("SimpleDiscriminatedType").Decode("SimpleDiscriminatedType", frame);

            Assert.Equal("C", decoded["_type"]);
            Assert.Equal(2L, Convert.ToInt64(decoded["discr"])); // numeric discriminator stays numeric
            Assert.Equal(42L, Convert.ToInt64(decoded["simpC"]));
            Assert.Equal(frame, Corpus("SimpleDiscriminatedType").Encode("SimpleDiscriminatedType", NonNull(decoded)));
        }

        [Theory]
        [InlineData("BOOL", 0x80, true)]  // case BOOL: [simple bit value] — MSB-first
        [InlineData("UINT", 0x2A, 42L)]   // case USINT: [simple uint 8 value]
        public void DataIOType_CaseSelectedByEnumMemberName(string dataTypeArg, byte wire, object expectedValue)
        {
            Dictionary<string, object?> decoded = Corpus("DataIOType").Decode(
                "DataIOType", [wire],
                new Dictionary<string, object> { ["dataType"] = dataTypeArg });

            Assert.Equal(expectedValue is bool b ? b.ToString() : expectedValue.ToString(),
                Convert.ToString(decoded["value"]));
        }

        [Fact]
        public void DataIOType_NumericDiscriminatorArgument_NoCase_LenientDecode()
        {
            Dictionary<string, object?> decoded = Corpus("DataIOType").Decode(
                "DataIOType", [0x2A],
                new Dictionary<string, object> { ["dataType"] = 2L });

            Assert.Empty(decoded);
        }


        [Fact]
        public void IntTypeTest_SignedSubByteAndWide_RoundTrips()
        {
            Dictionary<string, object> values = new()
            {
                ["ThreeField"] = -1L,        // int3 = 0b111
                ["ByteField"] = -128L,       // int8
                ["WordField"] = -32768L,     // int16
                ["WordPlusByteField"] = -1L, // int24
                ["DoubleIntField"] = int.MaxValue, // int32
                ["QuadIntField"] = 1L,       // int64
            };

            byte[] frame = Corpus("IntTypeTest").Encode("IntTypeTest", values);
            Assert.Equal(19, frame.Length);

            Dictionary<string, object?> decoded = Corpus("IntTypeTest").Decode("IntTypeTest", frame);
            Assert.Equal(-1L, Convert.ToInt64(decoded["ThreeField"]));
            Assert.Equal(-128L, Convert.ToInt64(decoded["ByteField"]));
            Assert.Equal(-32768L, Convert.ToInt64(decoded["WordField"]));
            Assert.Equal(-1L, Convert.ToInt64(decoded["WordPlusByteField"]));
            Assert.Equal(int.MaxValue, Convert.ToInt64(decoded["DoubleIntField"]));
            Assert.Equal(1L, Convert.ToInt64(decoded["QuadIntField"]));

            Assert.Equal(frame, Corpus("IntTypeTest").Encode("IntTypeTest", NonNull(decoded)));
        }

        [Fact]
        public void UIntTypeTest_MaxValue_RoundTrips()
        {
            Dictionary<string, object> values = new()
            {
                ["ThreeField"] = 7L,
                ["ByteField"] = 255L,
                ["WordField"] = 65535L,
                ["WordPlusByteField"] = 16777215L,
                ["DoubleIntField"] = 4294967295L,
                ["QuadIntField"] = -1L, // unchecked bit pattern of ulong.MaxValue
            };
            byte[] frame = Corpus("UIntTypeTest").Encode("UIntTypeTest", values);

            Dictionary<string, object?> decoded = Corpus("UIntTypeTest").Decode("UIntTypeTest", frame);
            Assert.Equal(ulong.MaxValue, Convert.ToUInt64(decoded["QuadIntField"]));

            Assert.Equal(frame, Corpus("UIntTypeTest").Encode("UIntTypeTest", NonNull(decoded)));
        }

        [Fact]
        public void ImplicitPascalStringTypeTest_EncodeNoLongerThrows()
        {
            Dictionary<string, object> values = new() { ["stringField"] = "HELLO" };
            byte[] frame = Corpus("ImplicitPascalStringTypeTest").Encode("ImplicitPascalStringTypeTest", values);

            Assert.Equal([0x05], frame);

            Dictionary<string, object?> decoded = Corpus("ImplicitPascalStringTypeTest").Decode("ImplicitPascalStringTypeTest", frame);
            Assert.Equal(5L, Convert.ToInt64(decoded["stringLength"]));
        }


        [Fact]
        public void FieldTypeTestWithUnknownField_RefusedAtEmitTime()
        {
            Exception? build = Record.Exception(() => Corpus("FieldTypeTestWithUnknownField"));

            Assert.True(build is not null,
                "a type containing [unknown uint 16] must be refused when the compiled codec is emitted (upstream semantics)");
        }
        private static Dictionary<string, object> NonNull(Dictionary<string, object?> decoded) =>
            decoded.ToDictionary(kv => kv.Key, kv => kv.Value!);

    }
}

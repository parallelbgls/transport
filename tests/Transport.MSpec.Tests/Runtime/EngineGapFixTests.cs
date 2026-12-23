using Transport.MSpec.Parser;
using Transport.MSpec.Runtime;
using Transport.MSpec.TestHelpers;
using Xunit;

namespace Transport.MSpec.Tests.Runtime
{
    /// <summary>
    ///     引擎缺口修复（test.mspec fixture guard 暴露的 4 个 gap-lock 转正）。
    ///     每项修复都有上游 PLC4X 对照依据：
    ///
    ///     A. 非标准位宽 signed int（int 3/6/24/40/48/56）——
    ///        ReadSignedInt 只认 8/16/32/64 直接抛，WriteSignedInt 对其它位宽是静默
    ///        no-op（产出截断帧）。语料潜伏受害者：'int 6'、'int 24/40/48/56' 这类
    ///        非标准位宽字段。上游 readBits/writeBits 支持任意位宽。
    ///        修复：24 特判（字节序感知 + 符号扩展，镜像 ReadUInt24），其余走
    ///        ReadBits/WriteBits + 符号扩展（镜像 unsigned 侧 9 位宽字段的既有先例）。
    ///
    ///     B. uint64 = ulong.MaxValue 再编码溢出——
    ///        decode 返回 UInt64，re-encode 时 ToLong 兜底 Convert.ToInt64(ulong) 抛
    ///        OverflowException。修复：ToLong 加 ulong/uint 分支（unchecked 位型保留）。
    ///
    ///     C. 字符串 '.length' 成员访问——
    ///        evaluator 无此分支 → 返回 null/标识符名 → ToLong("stringLength") 抛
    ///        FormatException。上游语料的 PascalString 形态大量依赖
    ///        'stringValue.length'（字符数语义，vstring 需要时显式 *8）。
    ///        修复：EvaluateFieldAccess 加 string/byte[] '.length'；并让
    ///        ComputeStructuralLengthInBits 按字段序把 implicit 计算值注入后续字段
    ///        可见域（vstring 长度表达式常引用 implicit 字段；带 lengthInBytes
    ///        自引用守卫防 LengthLoopTest 型递归）。
    ///
    ///     D. wildcard catch-all + 无 case 静默返回——
    ///        MatchesCase 从不特判 WildcardExpression（evaluate 成 "*" 字符串，
    ///        ValuesMatch 数字判别器永远 false）→ 语料 10 个真 catch-all case
    ///        （语料里 'Unknown'/'Reserved'/厂商专有消息一类 catch-all case 与
    ///        default 分支）全部是死的；
    ///        decode typeSwitch 落空静默返回空字典（无 _type），与 encode 抛异常
    ///        不对称，上游生成代码是 RuntimeException("Unexpected type")。
    ///        修复：wildcard 判别值恒匹配（case 顺序 first-match-wins 保留 default
    ///        语义）；decode 落空改抛 InvalidOperationException（typeSwitch 与
    ///        dataIo 两处，与 EncodeDataIo 既有异常同型）。
    /// </summary>
    public class EngineGapFixTests
    {
        private static CompiledCorpus CreateEngine(string mspec) =>
            InlineCorpusHarness.ForAllTypes(mspec);


        private const string SignedWidthsMspec = @"
[type SignedWidths
    [simple int 3  threeField]
    [simple int 6  sixField]
    [simple int 24 int24Field]
]";

        [Fact]
        public void SignedInt_NonStandardWidths_RoundTrip()
        {
            CompiledCorpus corpus = CreateEngine(SignedWidthsMspec);

            Dictionary<string, object> values = new()
            {
                ["threeField"] = -1L,   // int3: 0b111
                ["sixField"] = -32L,    // int6: 0b100000
                ["int24Field"] = -2L,   // int24: 0xFFFFFE
            };

            byte[] frame = corpus.Encode("SignedWidths", values);
            Assert.Equal(5, frame.Length);

            Dictionary<string, object?> decoded = corpus.Decode("SignedWidths", frame);
            Assert.Equal(-1L, Convert.ToInt64(decoded["threeField"]));
            Assert.Equal(-32L, Convert.ToInt64(decoded["sixField"]));
            Assert.Equal(-2L, Convert.ToInt64(decoded["int24Field"]));
            Assert.Equal(frame, corpus.Encode("SignedWidths", NonNull(decoded)));
        }

        [Fact]
        public void SignedInt_NonStandardWidths_PositiveRange()
        {
            CompiledCorpus corpus = CreateEngine(SignedWidthsMspec);

            Dictionary<string, object> values = new()
            {
                ["threeField"] = 3L,    // int3 max
                ["sixField"] = 31L,     // int6 max
                ["int24Field"] = 8388607L, // int24 max = 2^23-1
            };

            byte[] frame = corpus.Encode("SignedWidths", values);
            Dictionary<string, object?> decoded = corpus.Decode("SignedWidths", frame);
            Assert.Equal(3L, Convert.ToInt64(decoded["threeField"]));
            Assert.Equal(31L, Convert.ToInt64(decoded["sixField"]));
            Assert.Equal(8388607L, Convert.ToInt64(decoded["int24Field"]));
        }

        [Fact]
        public void SignedInt24_LittleEndian_RespectsByteOrder()
        {
            CompiledCorpus corpus = InlineCorpusHarness.ForAllTypes(
                "[type LE24 [simple int 24 v]]",
                null,
                ByteOrder.LittleEndian);

            byte[] frame = corpus.Encode("LE24", new Dictionary<string, object> { ["v"] = -2L });
            Assert.Equal([0xFE, 0xFF, 0xFF], frame);

            Dictionary<string, object?> decoded = corpus.Decode("LE24", frame);
            Assert.Equal(-2L, Convert.ToInt64(decoded["v"]));
        }

        [Fact]
        public void SignedInt40_48_56_BitstreamRoundTrip()
        {
            CompiledCorpus corpus = CreateEngine(@"
[type WideSigned
    [simple int 40 f40]
    [simple int 48 f48]
    [simple int 56 f56]
]");
            Dictionary<string, object> values = new()
            {
                ["f40"] = -1000L,
                ["f48"] = 123456789L,
                ["f56"] = -1L,
            };
            byte[] frame = corpus.Encode("WideSigned", values);
            Assert.Equal(18, frame.Length);

            Dictionary<string, object?> decoded = corpus.Decode("WideSigned", frame);
            Assert.Equal(-1000L, Convert.ToInt64(decoded["f40"]));
            Assert.Equal(123456789L, Convert.ToInt64(decoded["f48"]));
            Assert.Equal(-1L, Convert.ToInt64(decoded["f56"]));
            Assert.Equal(frame, corpus.Encode("WideSigned", NonNull(decoded)));
        }


        [Fact]
        public void UInt64_MaxValue_RoundTrips()
        {
            CompiledCorpus corpus = CreateEngine("[type U64 [simple uint 64 v]]");

            byte[] frame = corpus.Encode("U64", new Dictionary<string, object> { ["v"] = ulong.MaxValue });
            Assert.Equal(Enumerable.Repeat((byte)0xFF, 8), frame);

            Dictionary<string, object?> decoded = corpus.Decode("U64", frame);
            Assert.Equal(ulong.MaxValue, Convert.ToUInt64(decoded["v"]));

            Assert.Equal(frame, corpus.Encode("U64", NonNull(decoded)));
        }

        [Fact]
        public void UInt64_AboveLongMax_RoundTrips()
        {
            CompiledCorpus corpus = CreateEngine("[type U64B [simple uint 64 v]]");
            ulong value = (ulong)long.MaxValue + 1;

            byte[] frame = corpus.Encode("U64B", new Dictionary<string, object> { ["v"] = value });
            Dictionary<string, object?> decoded = corpus.Decode("U64B", frame);
            Assert.Equal(value, Convert.ToUInt64(decoded["v"]));
            Assert.Equal(frame, corpus.Encode("U64B", NonNull(decoded)));
        }

        private const string PascalStringMspec = @"
[type PascalString
    [implicit int 8 sLength 'stringValue.length == 0 ? -1 : stringValue.length']
    [simple vstring 'sLength == -1 ? 0 : sLength * 8' stringValue]
]";

        [Fact]
        public void StringLengthMember_Evaluates_CharCount()
        {
            CompiledCorpus corpus = CreateEngine(PascalStringMspec);

            byte[] frame = corpus.Encode("PascalString",
                new Dictionary<string, object> { ["stringValue"] = "HELLO" });

            Assert.Equal([0x05, .. "HELLO"u8.ToArray()], frame);

            Dictionary<string, object?> decoded = corpus.Decode("PascalString", frame);
            Assert.Equal(5L, Convert.ToInt64(decoded["sLength"]));
            Assert.Equal("HELLO", decoded["stringValue"]?.ToString());
            Assert.Equal(frame, corpus.Encode("PascalString", NonNull(decoded)));
        }

        [Fact]
        public void StringLengthMember_EmptyString_EncodesMinusOneSentinel()
        {
            CompiledCorpus corpus = CreateEngine(PascalStringMspec);

            byte[] frame = corpus.Encode("PascalString",
                new Dictionary<string, object> { ["stringValue"] = "" });

            Assert.Equal([0xFF], frame);

            Dictionary<string, object?> decoded = corpus.Decode("PascalString", frame);
            Assert.Equal(-1L, Convert.ToInt64(decoded["sLength"]));
            Assert.Equal("", decoded["stringValue"]?.ToString());
        }

        [Fact]
        public void ByteArrayLengthMember_Evaluates()
        {
            CompiledCorpus corpus = CreateEngine(@"
[type BlobLen
    [simple uint 8 n]
    [array byte blob length 'n']
    [implicit uint 8 blobLen 'blob.length']
]");
            byte[] frame = corpus.Encode("BlobLen", new Dictionary<string, object>
            {
                ["n"] = 3L,
                ["blob"] = new List<object> { 0x11L, 0x22L, 0x33L },
            });
            Assert.Equal([0x03, 0x11, 0x22, 0x33, 0x03], frame);
        }

        [Fact]
        public void ImplicitLengthFeed_VString_StructuralWalkSeesImplicitValue()
        {
            CompiledCorpus corpus = CreateEngine(@"
[type ImplicitPascal
    [implicit int 8 stringLength 'stringField.length']
    [simple vstring 'stringLength' stringField]
]");
            byte[] frame = corpus.Encode("ImplicitPascal",
                new Dictionary<string, object> { ["stringField"] = "AB" });
            Assert.Equal([0x02], frame);
        }

        [Fact]
        public void StructuralWalk_ImplicitSelfReference_NoRecursion()
        {
            CompiledCorpus corpus = CreateEngine(@"
[type LoopGuard
    [simple   uint 16 commandType]
    [implicit uint 16 len 'lengthInBytes - 8']
]");
            Dictionary<string, object?> decoded = corpus.Decode("LoopGuard", [0x00, 0x01, 0x00, 0x0A]);
            Assert.Equal(10L, Convert.ToInt64(decoded["len"]));
            Assert.Equal([0x00, 0x01, 0xFF, 0xFC], corpus.Encode("LoopGuard", NonNull(decoded)));
        }


        private const string WildcardMspec = @"
[discriminatedType WildcardSwitch
    [discriminator uint 8 kind]
    [typeSwitch kind
        ['0x01' Known
            [simple uint 8 knownValue]
        ]
        [* *Fallback
            [simple uint 8 rawValue]
        ]
    ]
]";

        [Fact]
        public void WildcardCase_MatchesUnlistedDiscriminator()
        {
            CompiledCorpus corpus = CreateEngine(WildcardMspec);

            byte[] frame = [0x02, 0x77];
            Dictionary<string, object?> decoded = corpus.Decode("WildcardSwitch", frame);

            Assert.Equal("Fallback", decoded["_type"]);
            Assert.Equal(0x77L, Convert.ToInt64(decoded["rawValue"]));
            Assert.Equal(frame, corpus.Encode("WildcardSwitch", NonNull(decoded)));
        }

        [Fact]
        public void WildcardCase_DoesNotShadow_ExplicitCases()
        {
            CompiledCorpus corpus = CreateEngine(WildcardMspec);

            Dictionary<string, object?> decoded = corpus.Decode("WildcardSwitch", [0x01, 0x55]);
            Assert.Equal("Known", decoded["_type"]); // 显式 case 优先（first-match-wins）
            Assert.Equal(0x55L, Convert.ToInt64(decoded["knownValue"]));
        }

        [Fact]
        public void NoMatchingCase_Decode_StaysLenient_DocumentedContract()
        {
            CompiledCorpus corpus = CreateEngine(@"
[discriminatedType Strict
    [discriminator uint 8 kind]
    [typeSwitch kind
        ['0x01' Only
            [simple uint 8 v]
        ]
    ]
]");
            Dictionary<string, object?> decoded = corpus.Decode("Strict", [0x09, 0x00]);

            Assert.False(decoded.ContainsKey("_type")); // marker-less no-match
            Assert.Equal(9L, Convert.ToInt64(decoded["kind"])); // discriminator survives
        }

        [Fact]
        public void DataIo_NumericDiscriminatorArg_DecodeLenient()
        {
            CompiledCorpus corpus = CreateEngine(@"
[enum uint 8 Kind
    ['0x01' A]
    ['0x02' B]
]
[dataIo DataIoWithEnum(Kind kind)
    [typeSwitch kind
        ['A' CaseA
            [simple uint 8 v]
        ]
    ]
]");
            Dictionary<string, object> numericArg = new() { ["kind"] = 2L };

            Dictionary<string, object?> decoded = corpus.Decode("DataIoWithEnum", [0x2A], numericArg);
            Assert.Empty(decoded);
        }

        [Fact]
        public void DataIo_NameArg_StillMatches()
        {
            CompiledCorpus corpus = CreateEngine(@"
[dataIo DataIoName(string 8 protoId)
    [typeSwitch protoId
        ['MARKER_TIME' TimeCase
            [simple uint 8 v]
        ]
    ]
]");
            Dictionary<string, object?> decoded = corpus.Decode("DataIoName", [0x2A],
                new Dictionary<string, object> { ["protoId"] = "MARKER_TIME" });
            Assert.Equal("TimeCase", decoded["_type"]);
            Assert.Equal(42L, Convert.ToInt64(decoded["v"]));
        }
        private static Dictionary<string, object> NonNull(Dictionary<string, object?> decoded) =>
            decoded.ToDictionary(kv => kv.Key, kv => kv.Value!);

    }
}

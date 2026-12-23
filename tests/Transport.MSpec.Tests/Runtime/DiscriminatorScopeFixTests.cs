using Transport.MSpec.Parser;
using Transport.MSpec.Runtime;
using Transport.MSpec.TestHelpers;
using Xunit;

namespace Transport.MSpec.Tests.Runtime
{
    /// <summary>
    ///     嵌套判别形状：引擎判别符/表达式作用域修复。
    ///
    ///     主阻断：discriminatedType 的 case 体内再套一层 typeSwitch，且内层
    ///     判别符是**同一个 case 体里先解出来的字段**（[simple]/[virtual]，非类型参数）。
    ///     旧引擎 <c>DecodeTypeSwitch</c> 的判别符解析走 static
    ///     <c>ResolveDiscriminator(VariableLiteral, ParseContext)</c>——只查 context 变量，
    ///     看不到 case 体 result 字典（逐字段求值器用的 merged 视图却能看到）→
    ///     匹配 0 个 case、case 字段从未读、body 断流。编码侧
    ///     <c>ResolveDiscriminatorFromValues</c> 本来就读 values 字典——作用域不对称。
    ///     影响上游 ExtensionObject.bodyKind / Variant 值体那一类语料帧。
    ///
    ///     case 体内 <c>[optional]</c> 字段判空后以 null 落 result，
    ///     <c>MergeVariablesWithResult</c> 跳过 null 值 → 后续
    ///     <c>[array] count 'arrayLength == null ? 1 : arrayLength'</c> 查不到
    ///     <c>arrayLength</c> → 标识符兜底返回**变量名字符串** →
    ///     <c>ToLong("arrayLength")</c> 抛 FormatException。影响同类语料帧。
    ///     修复语义 = PLC4X 局部变量语义：声明了但为 null 的字段，在 array 循环计数
    ///     求值作用域内可见为 null（不静默返回名字）。
    ///
    ///     复现锚点（合成语料形状）：
    ///     · G-A simple 判别（本文件 NestedSimpleDiscrim）
    ///     · G-B virtual 判别（上游 ExtensionObject bodyKind 形状，NestedVirtualDiscrim）
    ///     · G-C 类型参数形判别符（对照，修复前即可达，NestedParamDiscrim）
    ///     · 帧 #10 最小形状 = Variant 的 arrayLengthSpecified/arrayLength 结构（OptionalNullArrayCount）
    /// </summary>
    public class DiscriminatorScopeFixTests
    {
        private static CompiledCorpus CreateEngine(string mspec, ByteOrder byteOrder = ByteOrder.LittleEndian) =>
            InlineCorpusHarness.ForAllTypes(mspec, null, byteOrder);

        private static Dictionary<string, object> NonNull(Dictionary<string, object?> source)
        {
            Dictionary<string, object> copy = new Dictionary<string, object>();
            foreach (KeyValuePair<string, object?> kvp in source)
            {
                if (kvp.Value is not null)
                {
                    copy[kvp.Key] = kvp.Value;
                }
            }

            return copy;
        }


        private const string NestedSimpleDiscrim = @"
[discriminatedType Root(bit outer)
    [typeSwitch outer
        ['true' Inner
            [simple uint 8 kind]
            [typeSwitch kind
                ['1' CaseOne
                    [simple uint 16 pOne]
                ]
                ['2' CaseTwo
                    [simple uint 16 pTwo]
                ]
            ]
        ]
    ]
]
";

        private static readonly byte[] GASimpleFrame = Convert.FromHexString("010134120000");

        [Fact]
        public void E1_Decode_NestedSwitchInCaseBody_ReadsSimpleDiscriminatorFromCaseResult()
        {
            CompiledCorpus corpus = CreateEngine(NestedSimpleDiscrim);
            Dictionary<string, object> parameters = new Dictionary<string, object> { ["outer"] = true };

            Dictionary<string, object?> result = corpus.Decode("Root", GASimpleFrame, parameters);

            Assert.Equal("Inner", result["_type"]);
            Assert.Equal(1L, Convert.ToInt64(result["kind"]));
            Assert.Equal("CaseOne", result["_type.kind"]);
            Assert.Equal(0x3401L, Convert.ToInt64(result["pOne"]));
            Assert.False(result.ContainsKey("pTwo"));
        }

        [Fact]
        public void E1_Encode_RoundTrip_DecodedNestedCaseDictionary_ReproducesInnerBody()
        {
            CompiledCorpus corpus = CreateEngine(NestedSimpleDiscrim);
            Dictionary<string, object> parameters = new Dictionary<string, object> { ["outer"] = true };

            Dictionary<string, object?> decoded = corpus.Decode("Root", GASimpleFrame, parameters);
            byte[] encoded = corpus.Encode("Root", NonNull(decoded), parameters);

            Assert.Equal(Convert.FromHexString("010134"), encoded);
        }


        private const string NestedVirtualDiscrim = @"
[discriminatedType Root(bit outer)
    [typeSwitch outer
        ['true' Inner
            [simple uint 8 flagA]
            [virtual uint 8 kind 'flagA']
            [typeSwitch kind
                ['1' CaseOne
                    [simple uint 16 pOne]
                ]
            ]
        ]
    ]
]
";

        [Fact]
        public void E1_Decode_NestedSwitchDiscriminator_VirtualFieldInCaseBody()
        {
            CompiledCorpus corpus = CreateEngine(NestedVirtualDiscrim);
            Dictionary<string, object> parameters = new Dictionary<string, object> { ["outer"] = true };

            Dictionary<string, object?> result = corpus.Decode("Root", GASimpleFrame, parameters);

            Assert.Equal("Inner", result["_type"]);
            Assert.Equal(1L, Convert.ToInt64(result["flagA"]));
            Assert.Equal(1L, Convert.ToInt64(result["kind"]));
            Assert.Equal("CaseOne", result["_type.kind"]);
            Assert.Equal(0x3401L, Convert.ToInt64(result["pOne"]));
        }


        private const string NestedParamDiscrim = @"
[discriminatedType Root(bit outer, uint 8 ext)
    [typeSwitch outer
        ['true' Inner(uint 8 ext)
            [typeSwitch ext
                ['1' CaseOne
                    [simple uint 16 pOne]
                ]
            ]
        ]
    ]
]
";

        [Fact]
        public void E1_NegativeControl_TypeParameterDiscriminator_BehaviorUnchanged()
        {
            CompiledCorpus corpus = CreateEngine(NestedParamDiscrim);
            Dictionary<string, object> parameters = new Dictionary<string, object> { ["outer"] = true, ["ext"] = (ulong)1 };

            Dictionary<string, object?> result = corpus.Decode("Root", Convert.FromHexString("341200"), parameters);

            Assert.Equal("Inner", result["_type"]);
            Assert.Equal("CaseOne", result["_type.ext"]);
            Assert.Equal(0x1234L, Convert.ToInt64(result["pOne"]));
        }

        [Fact]
        public void E1_NegativeControl_UndeclaredDiscriminator_RejectedAtEmitTime()
        {
            Assert.Throws<NotSupportedException>(() => CreateEngine(@"
[discriminatedType Root(bit outer)
    [typeSwitch outer
        ['true' Inner
            [typeSwitch missingDiscrim
                ['1' CaseOne
                    [simple uint 16 pOne]
                ]
            ]
        ]
    ]
]
"));
        }


        private const string OptionalNullArrayCount = @"
[discriminatedType OptArrRoot
    [simple bit arrayLengthSpecified]
    [reserved int 7 '0x00']
    [simple uint 8 variantType]
    [typeSwitch variantType,arrayLengthSpecified
        ['1' VariantBoolean
            [optional int 32 arrayLength 'arrayLengthSpecified']
            [array uint 8 value count 'arrayLength == null ? 1 : arrayLength']
        ]
    ]
]
";

        [Fact]
        public void E2_Decode_OptionalFieldDecodedNull_CountExpressionSeesNull()
        {
            CompiledCorpus corpus = CreateEngine(OptionalNullArrayCount);

            Dictionary<string, object?> result = corpus.Decode("OptArrRoot", Convert.FromHexString("00012A"));

            Assert.Equal("VariantBoolean", result["_type"]);
            Assert.Null(result["arrayLength"]);
            List<object?> values = Assert.IsAssignableFrom<List<object?>>(result["value"]);
            Assert.Single(values);
            Assert.Equal(42L, Convert.ToInt64(values[0]));
        }

        [Fact]
        public void E2_NegativeControl_OptionalPresent_UsesDecodedLength()
        {
            CompiledCorpus corpus = CreateEngine(OptionalNullArrayCount);

            Dictionary<string, object?> result = corpus.Decode("OptArrRoot", Convert.FromHexString("800102000000FFEE"));

            Assert.Equal("VariantBoolean", result["_type"]);
            Assert.Equal(2L, Convert.ToInt64(result["arrayLength"]));
            List<object?> values = Assert.IsAssignableFrom<List<object?>>(result["value"]);
            Assert.Equal(2, values.Count);
            Assert.Equal(255L, Convert.ToInt64(values[0]));
            Assert.Equal(238L, Convert.ToInt64(values[1]));
        }
    }
}

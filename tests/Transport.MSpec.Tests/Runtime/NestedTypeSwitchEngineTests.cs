using Transport.MSpec.Parser;
using Transport.MSpec.Runtime;
using Transport.MSpec.TestHelpers;
using Xunit;

namespace Transport.MSpec.Tests.Runtime
{
    /// <summary>
    ///     引擎嵌套 typeSwitch 复合键判别。
    ///
    ///     场景：discriminatedType 的 case 体内再套一层 typeSwitch，内层判别变量
    ///     （如仅存在于类型参数/上下文中的 <c>revision</c>）来自**外层类型**，
    ///     外层 case 选中后才可知。旧引擎在 Encode（EncodeTypeSwitch）与长度计算
    ///     （ComputeStructuralLengthInBits / FieldLengthInBits）只用单一
    ///     <c>values["_type"]</c> 选 case：
    ///     ① 解码时内层 case 名**覆盖**外层 <c>_type</c>（内层 Rev1
    ///        顶掉外层长名 case），回喂编码即失联；
    ///     ② 编码时内层 <c>_type</c>=外层名 → 永不匹配 → case body 静默丢弃（残缺帧）；
    ///     ③ 长度计算同款失联 → implicit lengthInBytes 少算 body → ASCII 头长度字段错。
    ///
    ///     修复契约（本测试锁定）：
    ///     · 读：外层 switch 的 case 名留在 <c>_type</c>；嵌套层 case 名写入分层键
    ///       <c>_type.&lt;判别字段名&gt;</c>（不冲突）。既有单层协议的 <c>_type</c> 语义零改动。
    ///     · 写：case 选择三级 —— ① <c>_type</c> 同名（既有，零回归）② 分层键同名
    ///       ③ 判别器值匹配（与解码 MatchesCase 同语义，取 values∪parameters）。
    ///     · 长度：与写同用同一选择器，implicit lengthInBytes 计入嵌套 body。
    ///
    ///     上游语义依据（release v1.0.0，权威参考源）：生成代码的
    ///     staticParse(readBuffer, int revision) —— 内层 switch 按
    ///     EvaluationHelper.equals(revision, 1..6) 逐支判别（外层类型参数注入子上下文）；
    ///     上游测试套件按 selectedRevision=1 这类参数化实参驱动解析。
    /// </summary>
    public class NestedTypeSwitchEngineTests
    {

        private static CompiledCorpus CreateEngine(string mspec) =>
            InlineCorpusHarness.ForAllTypes(mspec);


        private const string NestedMspec = @"
[discriminatedType NestRoot(uint 8 rev)
    [discriminator uint 16 kind]
    [typeSwitch kind
        ['1' *AlphaBody
            [typeSwitch rev
                ['1' *Rev1
                    [const uint 8  magic   0xAA ]
                    [simple uint 16 payload    ]
                ]
                ['2' *Rev2
                    [const uint 8  magic   0xBB ]
                    [simple uint 32 payload    ]
                ]
            ]
        ]
        ['2' *BetaBody
            [simple uint 8 plain]
        ]
    ]
]";

        private static readonly byte[] AlphaRev1Frame = [0x00, 0x01, 0xAA, 0x12, 0x34];

        private static readonly byte[] AlphaRev2Frame = [0x00, 0x01, 0xBB, 0x0A, 0x0B, 0x0C, 0x0D];

        private static readonly byte[] BetaFrame = [0x00, 0x02, 0x42];


        [Fact]
        public void Decode_Nested_InnerCaseSelectedByOuterParameter()
        {
            CompiledCorpus corpus = CreateEngine(NestedMspec);
            Dictionary<string, object> parameters = new Dictionary<string, object> { ["rev"] = 1L };

            Dictionary<string, object?> result = corpus.Decode("NestRoot", AlphaRev1Frame, parameters);

            Assert.Equal(0xAA, Convert.ToByte(result["magic"]));
            Assert.Equal(0x1234L, Convert.ToInt64(result["payload"]));
        }

        [Fact]
        public void Decode_Nested_OuterCaseKeepsTypeKey_InnerUsesScopedKey()
        {
            CompiledCorpus corpus = CreateEngine(NestedMspec);
            Dictionary<string, object> parameters = new Dictionary<string, object> { ["rev"] = 1L };

            Dictionary<string, object?> result = corpus.Decode("NestRoot", AlphaRev1Frame, parameters);

            Assert.Equal("AlphaBody", result["_type"]);
            Assert.Equal("Rev1", result["_type.rev"]);
        }

        [Fact]
        public void Decode_Nested_DifferentInnerParam_PicksDifferentCase()
        {
            CompiledCorpus corpus = CreateEngine(NestedMspec);

            Dictionary<string, object> rev2 = new Dictionary<string, object> { ["rev"] = 2L };
            Dictionary<string, object?> result = corpus.Decode("NestRoot", AlphaRev2Frame, rev2);

            Assert.Equal(0xBB, Convert.ToByte(result["magic"]));
            Assert.Equal(0x0A0B0C0DL, Convert.ToInt64(result["payload"]));
            Assert.Equal("AlphaBody", result["_type"]);
            Assert.Equal("Rev2", result["_type.rev"]);
        }

        [Fact]
        public void Decode_FlatSibling_Unaffected()
        {
            CompiledCorpus corpus = CreateEngine(NestedMspec);
            Dictionary<string, object> parameters = new Dictionary<string, object> { ["rev"] = 1L };

            Dictionary<string, object?> result = corpus.Decode("NestRoot", BetaFrame, parameters);

            Assert.Equal("BetaBody", result["_type"]);
            Assert.False(result.ContainsKey("_type.rev"));
            Assert.Equal(0x42, Convert.ToByte(result["plain"]));
        }


        [Fact]
        public void Encode_Nested_FromDecodedDictionary_RoundTrips()
        {
            CompiledCorpus corpus = CreateEngine(NestedMspec);
            Dictionary<string, object> parameters = new Dictionary<string, object> { ["rev"] = 1L };

            Dictionary<string, object?> decoded = corpus.Decode("NestRoot", AlphaRev1Frame, parameters);
            byte[] encoded = corpus.Encode("NestRoot", NonNull(decoded), parameters);

            Assert.Equal(AlphaRev1Frame, encoded);
        }

        [Fact]
        public void Encode_Nested_ValueFallbackWithoutScopedKey_WritesInnerBody()
        {
            CompiledCorpus corpus = CreateEngine(NestedMspec);
            Dictionary<string, object> values = new Dictionary<string, object>
            {
                ["_type"] = "AlphaBody",
                ["kind"] = 1L,
                ["payload"] = 0x1234L,
            };
            Dictionary<string, object> parameters = new Dictionary<string, object> { ["rev"] = 1L };

            byte[] encoded = corpus.Encode("NestRoot", values, parameters);

            Assert.Equal(AlphaRev1Frame, encoded);
        }

        [Fact]
        public void Encode_Nested_ScopedKeyWinsOverStaleParameter()
        {
            CompiledCorpus corpus = CreateEngine(NestedMspec);
            Dictionary<string, object> values = new Dictionary<string, object>
            {
                ["_type"] = "AlphaBody",
                ["kind"] = 1L,
                ["_type.rev"] = "Rev2",
                ["payload"] = 0x0A0B0C0DL,
            };
            Dictionary<string, object> parameters = new Dictionary<string, object> { ["rev"] = 1L };

            byte[] encoded = corpus.Encode("NestRoot", values, parameters);

            Assert.Equal(AlphaRev2Frame, encoded);
        }


        [Fact]
        public void ComputeLength_Nested_CountsInnerBody()
        {
            CompiledCorpus corpus = CreateEngine(NestedMspec);
            Dictionary<string, object> parameters = new Dictionary<string, object> { ["rev"] = 1L };

            Dictionary<string, object?> decoded = corpus.Decode("NestRoot", AlphaRev1Frame, parameters);

            int len = corpus.ComputeLengthInBytes("NestRoot", NonNull(decoded), parameters);
            Assert.Equal(5, len);
        }

        [Fact]
        public void ComputeLength_Nested_ValuePath_CountsInnerBody()
        {
            CompiledCorpus corpus = CreateEngine(NestedMspec);
            Dictionary<string, object> values = new Dictionary<string, object>
            {
                ["_type"] = "AlphaBody",
                ["kind"] = 1L,
                ["payload"] = 0x1234L,
            };
            Dictionary<string, object> parameters = new Dictionary<string, object> { ["rev"] = 1L };

            Assert.Equal(5, corpus.ComputeLengthInBytes("NestRoot", values, parameters));
        }


        private const string FlatMspec = @"
[discriminatedType FlatRoot
    [discriminator uint 8 which]
    [typeSwitch which
        ['1' *One
            [simple uint 8 a]
        ]
        ['2' *Two
            [simple uint 16 b]
        ]
    ]
]";

        [Fact]
        public void Encode_Flat_TypeNameSelection_Unchanged()
        {
            CompiledCorpus corpus = CreateEngine(FlatMspec);
            Dictionary<string, object> values = new Dictionary<string, object> { ["_type"] = "Two", ["which"] = 2L, ["b"] = 0x0102L };

            byte[] encoded = corpus.Encode("FlatRoot", values);
            Assert.Equal([0x02, 0x01, 0x02], encoded);

            Dictionary<string, object?> decoded = corpus.Decode("FlatRoot", encoded);
            Assert.Equal("Two", decoded["_type"]);
            Assert.Equal(0x0102L, Convert.ToInt64(decoded["b"]));
        }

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
    }
}

using Transport.MSpec.Parser;
using Transport.MSpec.Runtime;
using Transport.MSpec.TestHelpers;
using Xunit;

namespace Transport.MSpec.Tests.Runtime
{
    /// <summary>
    ///     ComputeStructuralLengthInBits 的
    ///     [dataIo] 结构 walk 缺口修复锁定测试。
    ///
    ///     缺口（探针实证）：walk 只处理 TypeDefinition /
    ///     DiscriminatedTypeDefinition，DataIoDefinition 落到兜底 return 0 →
    ///     上游长帧实测 34B、walk=32B → 自引用 implicit
    ///     packetLength 'lengthInBytes'（经 EncodeType selfLengthInBytes 注入）
    ///     声明 0x0020=32 ≠ 34，帧不自洽（探针复现同型）。
    ///
    ///     上游对照（release v1.0.0，当轮实测）：
    ///     plc4j/drivers/plc4x/src/main/generated/org/apache/plc4x/java/plc4x/readwrite/
    ///     Plc4xTagValueRequest.java L110-125 getLengthInBits()，其中 L122
    ///     <c>lengthInBits += (value != null) ? Plc4xValue.getLengthInBits(value, (Plc4xValueType)(valueType)) : 0;</c>
    ///     —— 上游生成码把 dataIo 体长计入，且判别值 (valueType) 作为参数显式传递
    ///     （L79 staticParse / L98 staticSerialize / L122 getLengthInBits 三处同型）。
    ///
    ///     修复的同源性契约：walk 分支的 case 选择必须与 EncodeDataIo（引擎 L2455，
    ///     判别值 MatchesCase 分发，非 case 名）/ DecodeDataIo（L741，同型）一致 ——
    ///     <see cref="DataIoWalk_WalkMatchesEncode_EvenWhenTypeNameClashesWithDiscriminator"/> 专门
    ///     用「_type 名与判别值指向不同 case」的语料钉死这一点（防 walk 与实际编码
    ///     选到不同 case → 长度再次不自洽）。
    /// </summary>
    public class DataIoLengthWalkTests
    {
        private static CompiledCorpus CreateEngine(string mspec) =>
            InlineCorpusHarness.ForAllTypes(mspec);

        private const string DataIoHolderMspec = @"
[enum uint 8 Kind
    ['0x01' A]
    ['0x02' B]
]
[dataIo KindValue(Kind kind)
    [typeSwitch kind
        ['A' CaseA
            [simple uint 8 v]
        ]
        ['B' CaseB
            [simple uint 32 v]
        ]
    ]
]
[type Holder
    [simple Kind kind]
    [optional KindValue('kind') value]
]";

        private static Dictionary<string, object> NonNull(Dictionary<string, object?> decoded) =>
            decoded.ToDictionary(kv => kv.Key, kv => kv.Value!);

        [Fact]
        public void DataIoWalk_OptionalDataIoField_CountsCaseBodyBits()
        {
            CompiledCorpus corpus = CreateEngine(DataIoHolderMspec);
            Dictionary<string, object> values = new()
            {
                ["kind"] = "B",
                ["value"] = new Dictionary<string, object> { ["_type"] = "CaseB", ["v"] = 7L },
            };

            Assert.Equal(5, corpus.ComputeLengthInBytes("Holder", values));
        }

        [Fact]
        public void DataIoWalk_WalkMatchesEncode_EvenWhenTypeNameClashesWithDiscriminator()
        {
            CompiledCorpus corpus = CreateEngine(DataIoHolderMspec);
            Dictionary<string, object> values = new()
            {
                ["kind"] = "A",
                ["value"] = new Dictionary<string, object> { ["_type"] = "CaseB", ["v"] = 7L },
            };

            int walk = corpus.ComputeLengthInBytes("Holder", values);
            int encoded = corpus.Encode("Holder", values).Length;
            Assert.Equal(encoded, walk);
        }

        [Fact]
        public void DataIoWalk_DecodeRoundTrip_LengthMatchesEncodedBytes()
        {
            CompiledCorpus corpus = CreateEngine(DataIoHolderMspec);
            Dictionary<string, object?> decoded = corpus.Decode("Holder", [0x02, 0x00, 0x00, 0x00, 0x07]);
            Assert.Equal("B", decoded["kind"]);

            Dictionary<string, object> values = NonNull(decoded);
            Assert.Equal(5, corpus.ComputeLengthInBytes("Holder", values));
            Assert.Equal([0x02, 0x00, 0x00, 0x00, 0x07], corpus.Encode("Holder", values));
        }

        [Fact]
        public void DataIoWalk_AbsentOptional_ContributesZero()
        {
            CompiledCorpus corpus = CreateEngine(DataIoHolderMspec);
            Dictionary<string, object> values = new() { ["kind"] = "B" };

            Assert.Equal(1, corpus.ComputeLengthInBytes("Holder", values)); // 仅 enum 8 bit
        }
    }
}

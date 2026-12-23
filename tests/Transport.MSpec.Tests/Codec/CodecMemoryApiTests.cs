using Transport.MSpec.Tests.Runtime;
using Xunit;

namespace Transport.MSpec.Tests.Codec
{
    /// <summary>
    ///     IProtocolCodec 的 ReadOnlyMemory 解码入口（expand 阶段，
    ///     纯增量：旧 <c>Decode(byte[])</c> 原样保留，全部现有实现零改动可编译）。
    ///
    ///     契约（本文件锁定）：
    ///      1. 只实现 <c>Decode(byte[])</c> 的 codec 自动获得 ROM 入口（DIM 桥接），
    ///         且解码结果与直接调 byte[] 版完全等价；
    ///      2. **零拷贝快路径**：ROM 恰好整体包裹一个数组（offset=0 且覆盖全长）时，
    ///         桥接必须把**同一个数组实例**交给实现（引用相等），不得复制；
    ///      3. **切片正确性**：ROM 是大数组的一段（池化缓冲的典型形态）时，实现收到的
    ///         数组必须**正好是那段内容**——长度等于 count、不含前导/尾随垃圾。
    ///         这是池化缓冲安全的前提，写错会导致帧解析偏移。
    ///      4. <see cref="MSpecProtocolCodec" /> 暴露 ROM 虚方法入口，生成代码驱动的
    ///         协议解码结果与 byte[] 路径逐字段一致。
    /// </summary>
    public class CodecMemoryApiTests
    {
        private sealed class RecordingCodec : IProtocolCodec
        {
            /// <summary>最近一次 Decode 收到的数组实例（引用相等断言用）。</summary>
            public byte[]? LastArray { get; private set; }

            public string ProtocolName => "Recording";

            public byte[] Encode(ProtocolRequest request) => [0x01];

            public ProtocolResponse Decode(byte[] data)
            {
                LastArray = data;
                return new ProtocolResponse { IsSuccess = true, Data = data };
            }

            public FrameCheckResult CheckFrame(byte[] buffer, int offset, int length) =>
                FrameCheckResult.Complete;
        }

        private const string MinimalMspec = """
            [type Packet
                [simple uint 8 kind]
                [simple uint 16 value]
            ]
            """;

        static CodecMemoryApiTests()
        {
            InlineCorpusHarness.RegisterForCodec(MinimalMspec, "Packet");
        }


        [Fact]
        public void Decode_Rom_Bridge_EquivalentToByteArrayPath()
        {
            RecordingCodec codec = new();
            IProtocolCodec viaInterface = codec;
            byte[] frame = [0x07, 0x00, 0x2A];

            ProtocolResponse fromArray = viaInterface.Decode(frame);
            ProtocolResponse fromMemory = viaInterface.Decode(new ReadOnlyMemory<byte>(frame));

            Assert.True(fromMemory.IsSuccess);
            Assert.Equal(fromArray.Data!.Value.ToArray(), fromMemory.Data!.Value.ToArray());
            Assert.Equal(3, fromMemory.Data!.Value.Length);
        }

        [Fact]
        public void Decode_Rom_Bridge_WrappingWholeArray_PassesSameInstance()
        {
            RecordingCodec codec = new();
            IProtocolCodec viaInterface = codec;
            byte[] frame = [0x07, 0x00, 0x2A];

            viaInterface.Decode(new ReadOnlyMemory<byte>(frame));

            Assert.Same(frame, codec.LastArray);
        }

        [Fact]
        public void Decode_Rom_Bridge_SliceOfLargerArray_PassesExactSegment()
        {
            RecordingCodec codec = new();
            IProtocolCodec viaInterface = codec;

            byte[] pooled = new byte[64];
            Array.Fill(pooled, (byte)0xEE);
            pooled[8] = 0x07;
            pooled[9] = 0x00;
            pooled[10] = 0x2A;

            viaInterface.Decode(pooled.AsMemory(8, 3));

            Assert.NotNull(codec.LastArray);
            byte[] received = codec.LastArray!;
            Assert.Equal(3, received.Length);
            Assert.Equal([0x07, 0x00, 0x2A], received);
            Assert.NotSame(pooled, received);
        }

        [Fact]
        public void Decode_Rom_Bridge_EmptySlice_Succeeds()
        {
            RecordingCodec codec = new();
            IProtocolCodec viaInterface = codec;

            ProtocolResponse response = viaInterface.Decode(ReadOnlyMemory<byte>.Empty);

            Assert.True(response.IsSuccess);
            Assert.Empty(response.Data!.Value.ToArray());
        }


        [Fact]
        public void MSpecCodec_DecodeRom_MatchesByteArrayPath_FieldByField()
        {
            MSpecProtocolCodec codec = new(MinimalMspec, "Packet", "TestPacket");
            byte[] frame = [0x07, 0x00, 0x2A];

            ProtocolResponse fromArray = codec.Decode(frame);
            ProtocolResponse fromMemory = codec.Decode(new ReadOnlyMemory<byte>(frame));

            Assert.True(fromArray.IsSuccess);
            Assert.True(fromMemory.IsSuccess);
            Assert.Equal(7L, Convert.ToInt64(fromMemory.Extensions!["kind"]));
            Assert.Equal(42L, Convert.ToInt64(fromMemory.Extensions!["value"]));
            Assert.Equal(
                fromArray.Extensions!.ToDictionary(kv => kv.Key, kv => Convert.ToString(kv.Value)),
                fromMemory.Extensions!.ToDictionary(kv => kv.Key, kv => Convert.ToString(kv.Value)));
        }

        [Fact]
        public void MSpecCodec_DecodeRom_FromPooledSlice_DecodesCorrectly()
        {
            MSpecProtocolCodec codec = new(MinimalMspec, "Packet", "TestPacket");

            byte[] pooled = new byte[32];
            Array.Fill(pooled, (byte)0xEE);
            pooled[4] = 0x07;
            pooled[5] = 0x00;
            pooled[6] = 0x2A;

            ProtocolResponse response = codec.Decode(pooled.AsMemory(4, 3));

            string failure = response.Extensions?.TryGetValue("error", out object? err) == true
                ? Convert.ToString(err) ?? "?"
                : "(no error recorded)";
            Assert.True(response.IsSuccess, $"decode failed: {failure}");
            Assert.Equal(7L, Convert.ToInt64(response.Extensions!["kind"]));
            Assert.Equal(42L, Convert.ToInt64(response.Extensions!["value"]));
        }

        [Fact]
        public void MSpecCodec_DecodeRom_TooShortSlice_ReportsFailure_NotGarbage()
        {
            MSpecProtocolCodec codec = new(MinimalMspec, "Packet", "TestPacket");

            ProtocolResponse response = codec.Decode(new ReadOnlyMemory<byte>(new byte[] { 0x07, 0x00 }));

            Assert.False(response.IsSuccess);
        }

    }
}

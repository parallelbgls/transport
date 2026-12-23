using Xunit;

namespace Transport.MSpec.Tests.Codec
{
    /// <summary>
    ///     三态成帧 API（对齐上游 PLC4X <c>MessageCodecBase.calculateTotalMessageSize</c>）。
    ///
    ///     上游语义（`plc4j/spi/drivers/.../MessageCodecBase.java` L64/L72/L128-212）：
    ///       <c>NEED_MORE_DATA = -1</c>  帧头不足以定长 → 等，**不消费任何字节**
    ///       <c>DESYNCHRONIZED = -2</c>  这些字节不构成消息开头 → 重同步
    ///       <c>&gt; 0</c>               整帧总长
    ///
    ///     契约（本文件锁定）：
    ///      1. **DIM 桥接**：只实现布尔 <c>CheckFrame</c> 的 codec 自动获得三态入口，映射为
    ///         Complete→availableBytes、Incomplete→NeedMoreData、Invalid→Desynchronized。
    ///         这是纯增量：21 个 <c>*InterfaceLockTests</c> 里的 <c>StubCodec</c> 零改动可编译。
    ///      2. **NeedMoreData 必须"不消费"**：返回值不携带任何长度信息，调用方据此原样保留缓冲。
    ///      3. <see cref="MSpecProtocolCodec" />：长度字段本身不够读 → NeedMoreData；
    ///         够读 → <c>FrameLengthAdjustment + declaredLen</c>；无长度字段 → availableBytes。
    ///      4. **无符号读取**（上游 bug 教训，`ModbusPlcDiscoverer.aduLength` L67-70 注释：
    ///         *"Read as a signed short ... a declared length near the top of the field came out
    ///         negative - and the next thing done with it was to allocate an array that long."*）
    ///         → declared = 0xFFFF 必须得正数，绝不为负。
    /// </summary>
    public class FrameFramingApiTests
    {
        private sealed class BoolOnlyCodec : IProtocolCodec
        {
            public FrameCheckResult Result { get; set; } = FrameCheckResult.Complete;

            /// <summary>CheckFrame 收到的 length（验证桥接传参正确）。</summary>
            public int LastLength { get; private set; }

            public string ProtocolName => "BoolOnly";

            public byte[] Encode(ProtocolRequest request) => [0x01];

            public ProtocolResponse Decode(byte[] data) => new() { IsSuccess = true, Data = data };

            public FrameCheckResult CheckFrame(byte[] buffer, int offset, int length)
            {
                LastLength = length;
                return Result;
            }
        }

        private const string MinimalMspec = """
            [type Packet
                [simple uint 8 kind]
                [simple uint 16 value]
            ]
            """;

        private sealed class LengthFieldCodec : MSpecProtocolCodec
        {
            public LengthFieldCodec() : base(MinimalMspec, "Packet", "LengthField")
            {
            }

            protected override int MinFrameSize => 4;
            protected override int FrameLengthOffset => 2;
            protected override int FrameLengthAdjustment => 4;
        }

        private sealed class NoLengthFieldCodec : MSpecProtocolCodec
        {
            public NoLengthFieldCodec() : base(MinimalMspec, "Packet", "NoLengthField")
            {
            }

            protected override int MinFrameSize => 2;
        }


        [Fact]
        public void FrameFraming_Constants_MatchUpstreamValues()
        {
            Assert.Equal(-1, FrameFraming.NeedMoreData);
            Assert.Equal(-2, FrameFraming.Desynchronized);
        }

        [Fact]
        public void FramingFailureMode_DefaultIsThrow_PerUserDecision()
        {
            Assert.Equal(FramingFailureMode.Throw, default(FramingFailureMode));
            Assert.Equal(0, (int)FramingFailureMode.Throw);
            Assert.Equal(1, (int)FramingFailureMode.Resynchronize);
        }


        [Fact]
        public void GetFrameLength_DimBridge_Complete_ReturnsAvailableBytes()
        {
            BoolOnlyCodec codec = new() { Result = FrameCheckResult.Complete };
            IProtocolCodec via = codec;
            byte[] buffer = new byte[16];

            int len = via.GetFrameLength(buffer, 10);

            Assert.Equal(10, len);
            Assert.Equal(10, codec.LastLength);
        }

        [Fact]
        public void GetFrameLength_DimBridge_Incomplete_ReturnsNeedMoreData()
        {
            BoolOnlyCodec codec = new() { Result = FrameCheckResult.Incomplete };
            IProtocolCodec via = codec;

            Assert.Equal(FrameFraming.NeedMoreData, via.GetFrameLength(new byte[16], 10));
        }

        [Fact]
        public void GetFrameLength_DimBridge_Invalid_ReturnsDesynchronized()
        {
            BoolOnlyCodec codec = new() { Result = FrameCheckResult.Invalid };
            IProtocolCodec via = codec;

            Assert.Equal(FrameFraming.Desynchronized, via.GetFrameLength(new byte[16], 10));
        }

        [Fact]
        public void MinimumHeaderSize_DimDefault_IsOne()
        {
            BoolOnlyCodec codec = new();
            IProtocolCodec via = codec;

            Assert.Equal(1, via.MinimumHeaderSize);
        }


        [Fact]
        public void GetFrameLength_LengthFieldNotFullyArrived_ReturnsNeedMoreData()
        {
            LengthFieldCodec codec = new();
            byte[] buffer = [0xAA, 0x55, 0x00];

            Assert.Equal(FrameFraming.NeedMoreData, codec.GetFrameLength(buffer, buffer.Length));
        }

        [Fact]
        public void GetFrameLength_DeclaredLengthSatisfied_ReturnsTotalLength()
        {
            LengthFieldCodec codec = new();
            byte[] buffer = [0xAA, 0x55, 0x00, 0x0A, 0x11, 0x22, 0x33, 0x44, 0x55, 0x66, 0x77, 0x88, 0x99, 0xAA];

            Assert.Equal(14, codec.GetFrameLength(buffer, buffer.Length));
        }

        [Fact]
        public void GetFrameLength_DeclaredLengthExceedsAvailable_ReturnsDeclaredTotalNotNeedMoreData()
        {
            LengthFieldCodec codec = new();
            byte[] buffer = [0xAA, 0x55, 0x00, 0x0A, 0x11, 0x22];

            Assert.Equal(14, codec.GetFrameLength(buffer, 6));
        }

        [Fact]
        public void GetFrameLength_NeedMoreData_OnlyWhenLengthItselfUnknown()
        {
            LengthFieldCodec codec = new();
            byte[] headerOnly = [0xAA, 0x55, 0x00, 0x0A];

            Assert.Equal(FrameFraming.NeedMoreData, codec.GetFrameLength([0xAA, 0x55, 0x00], 3));
            Assert.Equal(14, codec.GetFrameLength(headerOnly, 4));
        }

        [Fact]
        public void GetFrameLength_NoLengthField_ReturnsAvailableBytes()
        {
            NoLengthFieldCodec codec = new();
            byte[] buffer = [0x01, 0x02, 0x03, 0x04, 0x05];

            Assert.Equal(5, codec.GetFrameLength(buffer, buffer.Length));
        }

        [Fact]
        public void GetFrameLength_BelowMinFrameSize_ReturnsNeedMoreData()
        {
            LengthFieldCodec codec = new();
            byte[] buffer = [0xAA, 0x55];

            Assert.Equal(FrameFraming.NeedMoreData, codec.GetFrameLength(buffer, 2));
        }

        [Fact]
        public void MinimumHeaderSize_MSpecDefault_EqualsMinFrameSize()
        {
            LengthFieldCodec codec = new();

            Assert.Equal(4, codec.MinimumHeaderSize);
        }


        [Fact]
        public void GetFrameLength_DeclaredLengthTopOfField_StaysPositive()
        {
            LengthFieldCodec codec = new();
            byte[] buffer = [0xAA, 0x55, 0xFF, 0xFF];

            int len = codec.GetFrameLength(buffer, buffer.Length);

            Assert.True(len > 0, $"declared 0xFFFF 必须得正帧长，实得 {len}");
            Assert.Equal(4 + 0xFFFF, len);
        }
    }
}

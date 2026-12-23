using Transport.MSpec;

namespace Transport.MSpec.Tests.Codec
{
    /// <summary>
    ///     声明式成帧钩子的**宽度**（<c>FrameLengthFieldWidth</c> 1/2/4）语义锁定。
    ///
    ///     宽度 2 是生产路径（Modbus TCP 的 MBAP length）；宽度 1 / 4 的替身按上游
    ///     uint8（1 字节长度字段）与 uint32（4 字节长度字段 + 6 字节头）的形态取参，
    ///     锁定"钩子暂无生产用户也要有测试"的边界语义，防止它悄悄坏掉。
    ///
    ///     关键契约（与手写实现同规）：
    ///     - 声明长度 &gt; availableBytes 时**返回声明长度**而非 NeedMoreData
    ///       （FrameReader 的 ReceiveCapacity 上界校验依赖它）
    ///     - 宽度 4 按 **long** 无符号累加（上游 long 运算后收窄的教训），
    ///       总长超 int.MaxValue → Desynchronized（可表达性守卫）
    ///     - 长度字段一律按大端（BE）读取
    /// </summary>
    public class FrameLengthWidthHookTests
    {
        private const string MinimalMspec = """
            [type Packet
                [simple uint 8 kind]
                [simple uint 16 value]
            ]
            """;

        private sealed class Width1Codec : MSpecProtocolCodec
        {
            public Width1Codec() : base(MinimalMspec, "Packet", "Width1") { }
            public override int MinimumHeaderSize => 2;
            protected override int FrameLengthOffset => 1;
            protected override int FrameLengthFieldWidth => 1;
            protected override int FrameLengthAdjustment => 2;
        }

        private sealed class Width4NoMaxCodec : MSpecProtocolCodec
        {
            public Width4NoMaxCodec() : base(MinimalMspec, "Packet", "Width4NoMax") { }
            public override int MinimumHeaderSize => 6;
            protected override int FrameLengthOffset => 2;
            protected override int FrameLengthFieldWidth => 4;
            protected override int FrameLengthAdjustment => 6;
        }


        [Fact]
        public void Width1_NormalFrame_ReturnsDeclaredPlusAdjustment()
        {
            Width1Codec codec = new();

            byte[] frame = [0x68, 10, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];

            Assert.Equal(12, codec.GetFrameLength(frame, frame.Length));
        }

        [Fact]
        public void Width1_LengthFieldNotArrived_NeedMoreData()
        {
            Width1Codec codec = new();
            byte[] frame = [0x68];

            Assert.Equal(FrameFraming.NeedMoreData, codec.GetFrameLength(frame, 1));
        }

        [Fact]
        public void Width1_DeclaredLengthExceedsAvailable_ReturnsDeclaredNotNeedMoreData()
        {
            Width1Codec codec = new();

            byte[] frame = [0x68, 200];

            Assert.Equal(202, codec.GetFrameLength(frame, 2));
        }

        [Fact]
        public void Width1_MaxDeclared_IsBoundedBy255()
        {
            Width1Codec codec = new();

            byte[] frame = [0x68, 255];

            Assert.Equal(257, codec.GetFrameLength(frame, frame.Length));
        }


        [Fact]
        public void Width4NoMax_TotalExceedsIntMax_Desynchronized()
        {
            Width4NoMaxCodec codec = new();

            byte[] frame = [0x00, 0x00, 0xFF, 0xFF, 0xFF, 0xFF];

            Assert.Equal(FrameFraming.Desynchronized, codec.GetFrameLength(frame, frame.Length));
        }


        [Fact]
        public void Width2Default_BigEndian_BehaviorUnchanged()
        {
            Declared2BeCodec codec = new();

            byte[] frame = [0x00, 0x08, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];

            Assert.Equal(12, codec.GetFrameLength(frame, frame.Length));
        }

        private sealed class Declared2BeCodec : MSpecProtocolCodec
        {
            public Declared2BeCodec() : base(MinimalMspec, "Packet", "D2Be") { }
            protected override int FrameLengthOffset => 0;
            protected override int FrameLengthAdjustment => 4;
        }
    }
}

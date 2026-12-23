using Transport.Modbus.Codec;
using Xunit;

namespace Transport.Modbus.Tests.Codec
{
    /// <summary>
    ///     路线 a 片2 — Modbus TCP 三态成帧（用户决策 4 确认：offset 4 / adjustment 6）。
    ///
    ///     上游对标（双重印证）：
    ///       `plc4j/drivers/modbus/.../tcp/ModbusTcpMessageCodec.java`
    ///         getMinimumHeaderSize()      = MODBUS_TCP_HEADER_SIZE = **6**
    ///         calculateTotalMessageSize() = MODBUS_TCP_HEADER_SIZE + length
    ///                                       （length = header[4..5] big-endian）
    ///       `plc4j/drivers/modbus/.../tcp/discovery/ModbusPlcDiscoverer.java`
    ///         MODBUS_TCP_MAX_ADU_SIZE = **260**
    ///         注释："the MBAP header, a unit identifier and a PDU of at most **253** bytes.
    ///                A declared length past this is not a Modbus response, whatever else it may be."
    ///         aduLength(): `total <= 6 || total > 260 → -1`（即 declared ∈ [1, 254]）
    ///
    ///     ⚠️ **行为收紧**（决策 1「对齐上游」授权）：
    ///       迁移前 CheckFrame 的边界是 `declaredLength < 2 || > 256 → Invalid`（total ∈ [8, 262]）；
    ///       迁移后取上游值 total ∈ [7, 260]。即 declared=1 从 Invalid 变为合法、
    ///       declared=255/256 从 Complete 变为畸形。
    ///       现有测试未锁定这些边界值（已全仓核查），故不产生回归。
    /// </summary>
    public class ModbusTcpFramingTests
    {
        private readonly ModbusTcpMSpecCodec _codec = new();

        private static byte[] Mbap(ushort declaredLength, int fillTo = 260)
        {
            byte[] buffer = new byte[fillTo];
            buffer[0] = 0x00; buffer[1] = 0x01;
            buffer[2] = 0x00; buffer[3] = 0x00;
            buffer[4] = (byte)(declaredLength >> 8);
            buffer[5] = (byte)(declaredLength & 0xFF);
            buffer[6] = 0x01;
            return buffer;
        }


        [Fact]
        public void MinimumHeaderSize_IsSix_AligningUpstreamMbapHeader()
        {
            Assert.Equal(6, _codec.MinimumHeaderSize);
        }


        [Fact]
        public void GetFrameLength_ReadResponse_ReturnsTotalIncludingMbap()
        {
            byte[] buffer = Mbap(6);

            Assert.Equal(12, _codec.GetFrameLength(buffer, buffer.Length));
        }

        [Fact]
        public void GetFrameLength_LengthFieldArrivedButBodyNot_ReturnsDeclaredTotal()
        {
            byte[] buffer = Mbap(6);

            Assert.Equal(12, _codec.GetFrameLength(buffer, 6));
        }

        [Fact]
        public void GetFrameLength_BelowMinimumHeaderSize_ReturnsNeedMoreData()
        {
            byte[] buffer = Mbap(6);

            Assert.Equal(FrameFraming.NeedMoreData, _codec.GetFrameLength(buffer, 5));
        }


        [Theory]
        [InlineData(0)]
        public void GetFrameLength_DeclaredBelowUpstreamMinimum_ReturnsDesynchronized(ushort declared)
        {
            byte[] buffer = Mbap(declared);

            Assert.Equal(FrameFraming.Desynchronized, _codec.GetFrameLength(buffer, buffer.Length));
        }

        [Theory]
        [InlineData(1)]
        [InlineData(254)]
        public void GetFrameLength_DeclaredAtUpstreamBounds_IsAccepted(ushort declared)
        {
            byte[] buffer = Mbap(declared);

            int len = _codec.GetFrameLength(buffer, buffer.Length);

            Assert.Equal(6 + declared, len);
        }

        [Theory]
        [InlineData(255)]
        [InlineData(0xFFFF)]
        public void GetFrameLength_DeclaredAboveUpstreamMaximum_ReturnsDesynchronized(ushort declared)
        {
            byte[] buffer = Mbap(declared, fillTo: 70000);

            Assert.Equal(FrameFraming.Desynchronized, _codec.GetFrameLength(buffer, buffer.Length));
        }


        [Fact]
        public void GetFrameLength_DeclaredTopOfField_NeverNegative()
        {
            byte[] buffer = Mbap(0xFFFF, fillTo: 70000);

            int len = _codec.GetFrameLength(buffer, buffer.Length);

            Assert.True(len == FrameFraming.Desynchronized || len > 0,
                $"帧长只能是三态哨兵或正数，实得 {len}");
        }


        [Fact]
        public void CheckFrame_AgreesWithGetFrameLength()
        {
            byte[] complete = Mbap(6);
            Assert.Equal(FrameCheckResult.Complete, _codec.CheckFrame(complete, 0, 12));
            Assert.Equal(12, _codec.GetFrameLength(complete, 12));

            Assert.Equal(12, _codec.GetFrameLength(complete, 8));
            Assert.Equal(FrameCheckResult.Incomplete, _codec.CheckFrame(complete, 0, 8));
        }

        [Fact]
        public void CheckFrame_NonZeroOffset_StillFrames()
        {
            byte[] buffer = new byte[32];
            Array.Fill(buffer, (byte)0xEE);
            byte[] frame = Mbap(6, fillTo: 12);
            Array.Copy(frame, 0, buffer, 5, 12);

            Assert.Equal(12, _codec.GetFrameLength(buffer.AsSpan(5, 12), 12));
            Assert.Equal(FrameCheckResult.Complete, _codec.CheckFrame(buffer, 5, 12));
        }
    }
}

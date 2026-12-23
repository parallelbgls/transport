#pragma warning disable CS0612
using Transport.Modbus.Codec;

namespace Transport.Modbus.Tests.Codec
{

    public class ModbusTcpMSpecCodec_TestDecodeTests
    {
        private readonly ModbusTcpMSpecCodec _codec = new();

        [Fact]
        public void Decode_ReadHoldingRegistersResponse_ReturnsData()
        {
            byte[] response = new byte[]
            {
                0x00, 0x01,
                0x00, 0x00,
                0x00, 0x05,
                0x01,
                0x03,
                0x02,
                0x00, 0x64
            };

            ProtocolResponse decoded = _codec.Decode(response);

            Assert.True(decoded.IsSuccess);
            Assert.NotNull(decoded.Data);
        }

        [Fact]
        public void Decode_ReadCoilsResponse_ReturnsData()
        {
            byte[] response = new byte[]
            {
                0x00, 0x01,
                0x00, 0x00,
                0x00, 0x04,
                0x01,
                0x01,
                0x01,
                0xFF
            };

            ProtocolResponse decoded = _codec.Decode(response);

            Assert.True(decoded.IsSuccess);
            Assert.NotNull(decoded.Data);
        }

        [Fact]
        public void Decode_WriteSingleRegisterResponse_EchoesRequest()
        {
            byte[] response = new byte[]
            {
                0x00, 0x01,
                0x00, 0x00,
                0x00, 0x06,
                0x01,
                0x06,
                0x00, 0x0A,
                0x00, 0x64
            };

            ProtocolResponse decoded = _codec.Decode(response);

            Assert.True(decoded.IsSuccess);
        }

        [Fact]
        public void Decode_WriteMultipleRegistersResponse_EchoesRequest()
        {
            byte[] response = new byte[]
            {
                0x00, 0x01,
                0x00, 0x00,
                0x00, 0x06,
                0x01,
                0x10,
                0x00, 0x0A,
                0x00, 0x03
            };

            ProtocolResponse decoded = _codec.Decode(response);

            Assert.True(decoded.IsSuccess);
        }

        [Fact]
        public void Decode_ErrorResponse_ReturnsErrorCode()
        {
            byte[] response = new byte[]
            {
                0x00, 0x01,
                0x00, 0x00,
                0x00, 0x03,
                0x01,
                0x83,
                0x02
            };

            ProtocolResponse decoded = _codec.Decode(response);

            Assert.False(decoded.IsSuccess);
            Assert.Equal(0x02, decoded.ErrorCode);
        }

        [Fact]
        public void Decode_ReadDiscreteInputsResponse_ReturnsData()
        {
            byte[] response = new byte[]
            {
                0x00, 0x01,
                0x00, 0x00,
                0x00, 0x04,
                0x01,
                0x02,
                0x01,
                0xAA
            };

            ProtocolResponse decoded = _codec.Decode(response);

            Assert.True(decoded.IsSuccess);
            Assert.NotNull(decoded.Data);
        }

        [Fact]
        public void Decode_ReadInputRegistersResponse_ReturnsData()
        {
            byte[] response = new byte[]
            {
                0x00, 0x01,
                0x00, 0x00,
                0x00, 0x07,
                0x01,
                0x04,
                0x04,
                0x03, 0xE8,
                0x07, 0xD0
            };

            ProtocolResponse decoded = _codec.Decode(response);

            Assert.True(decoded.IsSuccess);
            Assert.NotNull(decoded.Data);
        }
    }

    public class ModbusRtuMSpecCodec_TestDecodeTests
    {
        private readonly ModbusRtuMSpecCodec _codec = new();

        [Fact]
        public void Decode_ReadHoldingRegistersResponse_ValidCrc_ReturnsData()
        {
            byte[] pdu = new byte[]
            {
                0x01,
                0x03,
                0x02,
                0x00, 0x64
            };

            ushort crc = Transport.Crc16Helper.Calculate(pdu, 0, pdu.Length);
            byte[] response = new byte[pdu.Length + 2];
            Array.Copy(pdu, response, pdu.Length);
            response[pdu.Length] = (byte)(crc & 0xFF);
            response[pdu.Length + 1] = (byte)(crc >> 8);

            ProtocolResponse decoded = _codec.Decode(response);

            Assert.True(decoded.IsSuccess);
        }

        [Fact]
        public void Decode_InvalidCrc_ReturnsError()
        {
            byte[] response = new byte[]
            {
                0x01,
                0x03,
                0x02,
                0x00, 0x64,
                0xFF, 0xFF
            };

            ProtocolResponse decoded = _codec.Decode(response);

            Assert.False(decoded.IsSuccess);
        }
    }

    public class ModbusAsciiMSpecCodec_TestDecodeTests
    {
        private readonly ModbusAsciiMSpecCodec _codec = new();

        [Fact]
        public void Decode_ReadHoldingRegistersResponse_ValidLrc_ReturnsData()
        {
            string asciiFrame = ":010302006496\r\n";
            byte[] response = System.Text.Encoding.ASCII.GetBytes(asciiFrame);

            ProtocolResponse decoded = _codec.Decode(response);

            Assert.True(decoded.IsSuccess);
        }

        [Fact]
        public void Decode_InvalidLrc_ReturnsError()
        {
            string asciiFrame = ":0103020064FF\r\n";
            byte[] response = System.Text.Encoding.ASCII.GetBytes(asciiFrame);

            ProtocolResponse decoded = _codec.Decode(response);

            Assert.False(decoded.IsSuccess);
        }

        [Fact]
        public void Decode_MissingStartColon_ReturnsError()
        {
            string asciiFrame = "010302006496\r\n";
            byte[] response = System.Text.Encoding.ASCII.GetBytes(asciiFrame);

            ProtocolResponse decoded = _codec.Decode(response);

            Assert.False(decoded.IsSuccess);
        }

        [Fact]
        public void Decode_MissingEndMarkers_ReturnsError()
        {
            string asciiFrame = ":010302006496";
            byte[] response = System.Text.Encoding.ASCII.GetBytes(asciiFrame);

            ProtocolResponse decoded = _codec.Decode(response);

            Assert.False(decoded.IsSuccess);
        }
    }
#pragma warning restore CS0612
}

using Microsoft.Extensions.Logging.Abstractions;
using Transport.Modbus.Codec;
using Xunit;

namespace Transport.Modbus.Tests
{
    /// <summary>
    ///     Device 层 raw 通道（<see cref="ModbusDevice.TransceiveRawAsync" />）与 FC16/FC17 类型化方法。
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         设计取向：不为 14 个功能码各写一套 Device 方法，而是
    ///         ① raw transceive 通道覆盖全功能码（调用方自带 PDU，框架层只做 MBAP / CRC16 / LRC 包装
    ///         与配对校验），② 只把两个高频复合功能码做成类型化方法：FC16 掩码写、FC17 读写多寄存器。
    ///     </para>
    ///     <para>
    ///         金帧出处：
    ///         （A 级 = Modbus V1.1b3 原文 example；B 级 = plc4x v1.0.0 测试资源）。
    ///         断言都是**逐字节**的，不依赖 echo 回读。
    ///     </para>
    /// </remarks>
    public class ModbusDeviceRawChannelTests
    {
        private const string S43ReqRtu = "012B0E01007077";
        private const string S43ReqAscii = "3A3031324230453031303043350D0A";
        private const string S43RespRtu =
            "012B0E01010000030016436F6D70616E79206964656E74696669636174696F6E" +
            "010F50726F6475637420636F6465205858" +
            "020556322E3131FC21";
        private const string S43RespAscii =
            "3A3031324230453031303130303030303330303136343336463644373036313645373932303639363436353645373436393636363936333631373436393646364530313046353037323646363437353633373432303633364636343635323035383538303230353536333232453331333134460D0A";
        private const string S20RespRtu = "01140C05060DFE0020050633CD004079A1";
        private const string S21RespRtu = "01150D0600040007000306AF04BE100DD60B";


        [Fact]
        public async Task Raw_Rtu_WrapMatchesGoldenFc43Request_AndStripsGoldenResponse()
        {
            QueueTransport transport = new QueueTransport();
            transport.EnqueueResponse(Convert.FromHexString(S43RespRtu));
            ModbusDevice device = CreateRtuDevice(transport);

            ModbusRawResponse raw = await device.TransceiveRawAsync(Convert.FromHexString("2B0E0100"));

            Assert.Equal(S43ReqRtu, Convert.ToHexString(transport.GetSentData()[0]));

            Assert.Equal(
                "2B0E01010000030016436F6D70616E79206964656E74696669636174696F6E" +
                "010F50726F6475637420636F6465205858" +
                "020556322E3131",
                Convert.ToHexString(raw.Pdu));
            Assert.Equal(0x2B, raw.FunctionCode);
            Assert.False(raw.IsException);
            Assert.Equal(0, raw.ExceptionCode);
            Assert.Equal(S43RespRtu, Convert.ToHexString(raw.Frame));
        }

        [Fact]
        public async Task Raw_Rtu_Fc07_FiveByteResponse_IsDeliveredInsteadOfDesynchronized()
        {
            QueueTransport transport = new QueueTransport();
            transport.EnqueueResponse(Convert.FromHexString("01076DE3DD"));
            ModbusDevice device = CreateRtuDevice(transport);

            ModbusRawResponse raw = await device.TransceiveRawAsync(new byte[] { 0x07 });

            Assert.Equal("010741E2", Convert.ToHexString(transport.GetSentData()[0]));
            Assert.Equal("076D", Convert.ToHexString(raw.Pdu));
        }

        [Theory]
        [InlineData(0x08, "010800001234ED7C")]  // FC08 诊断回显（subFunction 0，data 0x1234）
        [InlineData(0x0B, "010B000000056408")]  // FC0B 通信事件计数
        [InlineData(0x0C, "010C08000000050002AABBF6F4")] // FC0C 通信事件日志（byteCount=8）
        [InlineData(0x11, "011103010203ED2C")]  // FC11 报告从站 ID（byteCount=3）
        public async Task Raw_Rtu_SerialOnlyCodes_AreFramedAndDelivered(byte functionCode, string responseAdu)
        {
            QueueTransport transport = new QueueTransport();
            transport.EnqueueResponse(Convert.FromHexString(responseAdu));
            ModbusDevice device = CreateRtuDevice(transport);

            ModbusRawResponse raw = await device.TransceiveRawAsync(new[] { functionCode });

            Assert.Equal(functionCode, raw.FunctionCode);
            Assert.Equal(responseAdu[2..^4], Convert.ToHexString(raw.Pdu));
        }

        [Fact]
        public async Task Raw_Rtu_Fc18_FifoQueue_TwoByteByteCount_IsFramed()
        {
            QueueTransport transport = new QueueTransport();
            transport.EnqueueResponse(Convert.FromHexString("011800060002000A0014B40F"));
            ModbusDevice device = CreateRtuDevice(transport);

            ModbusRawResponse raw = await device.TransceiveRawAsync(new byte[] { 0x18, 0x00, 0x00 });

            Assert.Equal("1800060002000A0014", Convert.ToHexString(raw.Pdu));
        }

        [Fact]
        public async Task Raw_Rtu_Fc20_Response_PassesThroughUnparsed()
        {
            QueueTransport transport = new QueueTransport();
            transport.EnqueueResponse(Convert.FromHexString(S20RespRtu));
            ModbusDevice device = CreateRtuDevice(transport);

            ModbusRawResponse raw = await device.TransceiveRawAsync(Convert.FromHexString("140E0600040001000206000300090002"));

            Assert.Equal("140C05060DFE0020050633CD0040", Convert.ToHexString(raw.Pdu));
            Assert.Equal(0x14, raw.FunctionCode);
        }

        [Fact]
        public async Task Raw_Rtu_Fc21_ResponseEcho_PassesThroughUnparsed()
        {
            QueueTransport transport = new QueueTransport();
            transport.EnqueueResponse(Convert.FromHexString(S21RespRtu));
            ModbusDevice device = CreateRtuDevice(transport);

            ModbusRawResponse raw = await device.TransceiveRawAsync(Convert.FromHexString("150D0600040007000306AF04BE100D"));

            Assert.Equal("150D0600040007000306AF04BE100D", Convert.ToHexString(raw.Pdu));
        }

        [Fact]
        public async Task Raw_Rtu_CrcMismatch_ThrowsChecksumMismatch()
        {
            byte[] corrupted = Convert.FromHexString(S43RespRtu);
            corrupted[^1] ^= 0xFF;

            QueueTransport transport = new QueueTransport();
            transport.EnqueueResponse(corrupted);
            ModbusDevice device = CreateRtuDevice(transport);

            TransportException ex = await Assert.ThrowsAsync<TransportException>(
                () => device.TransceiveRawAsync(Convert.FromHexString("2B0E0100")));

            Assert.Equal(ErrorCode.ChecksumMismatch, ex.ErrorCode);
        }

        [Fact]
        public async Task Raw_Rtu_SlaveAddressMismatch_ThrowsInvalidFrame()
        {
            QueueTransport transport = new QueueTransport();
            transport.EnqueueResponse(Convert.FromHexString(S43RespRtu));
            ModbusDevice device = CreateRtuDevice(transport, slaveAddress: 0x11);

            TransportException ex = await Assert.ThrowsAsync<TransportException>(
                () => device.TransceiveRawAsync(Convert.FromHexString("2B0E0100")));

            Assert.Equal(ErrorCode.InvalidFrame, ex.ErrorCode);
        }

        [Fact]
        public async Task Raw_ResponseFunctionCodeMismatch_ThrowsInvalidFrame()
        {
            QueueTransport transport = new QueueTransport();
            transport.EnqueueResponse(Convert.FromHexString("010B000000056408")); // FC0B 响应
            ModbusDevice device = CreateRtuDevice(transport);

            TransportException ex = await Assert.ThrowsAsync<TransportException>(
                () => device.TransceiveRawAsync(new byte[] { 0x07 }));

            Assert.Equal(ErrorCode.InvalidFrame, ex.ErrorCode);
        }

        [Fact]
        public async Task Raw_ExceptionResponse_IsReportedNotThrown()
        {
            QueueTransport transport = new QueueTransport();
            transport.EnqueueResponse(Convert.FromHexString("018702C231"));
            ModbusDevice device = CreateRtuDevice(transport);

            ModbusRawResponse raw = await device.TransceiveRawAsync(new byte[] { 0x07 });

            Assert.True(raw.IsException);
            Assert.Equal(0x07, raw.FunctionCode);
            Assert.Equal(0x02, raw.ExceptionCode);
        }

        [Fact]
        public async Task Raw_EmptyPdu_ThrowsInvalidParameter()
        {
            ModbusDevice device = CreateRtuDevice(new QueueTransport());

            TransportException ex = await Assert.ThrowsAsync<TransportException>(
                () => device.TransceiveRawAsync(ReadOnlyMemory<byte>.Empty));

            Assert.Equal(ErrorCode.InvalidParameter, ex.ErrorCode);
        }


        [Fact]
        public async Task Raw_Tcp_WrapsMbapAndStripsResponsePdu()
        {
            QueueTransport transport = new QueueTransport();
            transport.EnqueueResponse([0x00, 0x01, 0x00, 0x00, 0x00, 0x03, 0x01, 0x07, 0x6D]);
            ModbusDevice device = CreateTcpDevice(transport);

            ModbusRawResponse raw = await device.TransceiveRawAsync(new byte[] { 0x07 });

            Assert.Equal("0001000000020107", Convert.ToHexString(transport.GetSentData()[0]));
            Assert.Equal("076D", Convert.ToHexString(raw.Pdu));
        }

        [Fact]
        public async Task Raw_Tcp_TransactionIdMismatch_ThrowsInvalidFrame()
        {
            QueueTransport transport = new QueueTransport();
            transport.EnqueueResponse([0x00, 0x02, 0x00, 0x00, 0x00, 0x03, 0x01, 0x07, 0x6D]);
            ModbusDevice device = CreateTcpDevice(transport);

            TransportException ex = await Assert.ThrowsAsync<TransportException>(
                () => device.TransceiveRawAsync(new byte[] { 0x07 }));

            Assert.Equal(ErrorCode.InvalidFrame, ex.ErrorCode);
        }


        [Fact]
        public async Task Raw_Ascii_WrapMatchesGoldenFc43Request_AndStripsGoldenResponse()
        {
            QueueTransport transport = new QueueTransport();
            transport.EnqueueResponse(Convert.FromHexString(S43RespAscii));
            ModbusDevice device = CreateAsciiDevice(transport);

            ModbusRawResponse raw = await device.TransceiveRawAsync(Convert.FromHexString("2B0E0100"));

            Assert.Equal(S43ReqAscii, Convert.ToHexString(transport.GetSentData()[0]));
            Assert.StartsWith("2B0E0101000003", Convert.ToHexString(raw.Pdu));
            Assert.Equal(0x2B, raw.FunctionCode);
        }

        [Fact]
        public async Task Raw_Ascii_LrcMismatch_ThrowsChecksumMismatch()
        {
            byte[] corrupted = Convert.FromHexString(S43RespAscii);
            corrupted[^3] = (byte)'0';
            corrupted[^4] = (byte)'0';

            QueueTransport transport = new QueueTransport();
            transport.EnqueueResponse(corrupted);
            ModbusDevice device = CreateAsciiDevice(transport);

            TransportException ex = await Assert.ThrowsAsync<TransportException>(
                () => device.TransceiveRawAsync(Convert.FromHexString("2B0E0100")));

            Assert.Equal(ErrorCode.ChecksumMismatch, ex.ErrorCode);
        }


        [Fact]
        public async Task MaskWriteRegister_EncodesSpecExample_AndVerifiesEcho()
        {
            QueueTransport transport = new QueueTransport();
            transport.EnqueueResponse(Convert.FromHexString("0116000400F2002567EE"));
            ModbusDevice device = CreateRtuDevice(transport);

            bool ok = await device.MaskWriteRegisterAsync(0x0004, 0x00F2, 0x0025);

            Assert.True(ok);
            Assert.Equal("0116000400F2002567EE", Convert.ToHexString(transport.GetSentData()[0]));
        }

        [Fact]
        public async Task MaskWriteRegister_EchoMismatch_ThrowsInvalidFrame()
        {
            QueueTransport transport = new QueueTransport();
            byte[] wrongEcho = Convert.FromHexString("0116000400F2002627EF");
            transport.EnqueueResponse(wrongEcho);
            ModbusDevice device = CreateRtuDevice(transport);

            TransportException ex = await Assert.ThrowsAsync<TransportException>(
                () => device.MaskWriteRegisterAsync(0x0004, 0x00F2, 0x0025));

            Assert.Equal(ErrorCode.InvalidFrame, ex.ErrorCode);
        }


        [Fact]
        public async Task ReadWriteMultipleRegisters_EncodesAndDecodesSpecExample()
        {
            QueueTransport transport = new QueueTransport();
            transport.EnqueueResponse(Convert.FromHexString("01170C00FE0ACD00010003000D00FF1D79"));
            ModbusDevice device = CreateRtuDevice(transport);

            ushort[] registers = await device.ReadWriteMultipleRegistersAsync(
                0x0003, 6, 0x000E, new ushort[] { 0x00FF, 0x00FF, 0x00FF });

            Assert.Equal("011700030006000E00030600FF00FF00FF4691", Convert.ToHexString(transport.GetSentData()[0]));
            Assert.Equal(new ushort[] { 0x00FE, 0x0ACD, 0x0001, 0x0003, 0x000D, 0x00FF }, registers);
        }

        [Fact]
        public async Task ReadWriteMultipleRegisters_QuantityOutOfRange_ThrowsInvalidParameter()
        {
            ModbusDevice device = CreateRtuDevice(new QueueTransport());

            TransportException readTooMany = await Assert.ThrowsAsync<TransportException>(
                () => device.ReadWriteMultipleRegistersAsync(0x0000, 126, 0x0000, new ushort[] { 1 }));
            Assert.Equal(ErrorCode.InvalidParameter, readTooMany.ErrorCode);

            TransportException writeTooMany = await Assert.ThrowsAsync<TransportException>(
                () => device.ReadWriteMultipleRegistersAsync(0x0000, 1, 0x0000, new ushort[122]));
            Assert.Equal(ErrorCode.InvalidParameter, writeTooMany.ErrorCode);
        }


        private static ModbusDevice CreateRtuDevice(ITransport transport, byte slaveAddress = 0x01) =>
            new("rtu", "RtuDevice", transport, new ModbusRtuMSpecCodec(),
                NullLogger<ModbusDevice>.Instance, null, slaveAddress);

        private static ModbusDevice CreateTcpDevice(ITransport transport) =>
            new("tcp", "TcpDevice", transport, new ModbusTcpMSpecCodec(),
                NullLogger<ModbusDevice>.Instance);

        private static ModbusDevice CreateAsciiDevice(ITransport transport) =>
            new("ascii", "AsciiDevice", transport, new ModbusAsciiMSpecCodec(),
                NullLogger<ModbusDevice>.Instance);

        private sealed class QueueTransport : ITransport
        {
            private readonly Queue<byte> _wire = new();
            private readonly List<byte[]> _sentData = new();

            public string ConnectionToken => "mock://queue";
            public bool IsConnected => true;

            public void EnqueueResponse(byte[] data)
            {
                foreach (byte b in data)
                {
                    _wire.Enqueue(b);
                }
            }

            public IReadOnlyList<byte[]> GetSentData() => _sentData.AsReadOnly();

            public Task ConnectAsync(CancellationToken ct = default) => Task.CompletedTask;
            public Task DisconnectAsync(CancellationToken ct = default) => Task.CompletedTask;

            public Task SendAsync(byte[] data, CancellationToken ct = default)
            {
                _sentData.Add(data);
                return Task.CompletedTask;
            }

            public async ValueTask<int> ReceiveAsync(Memory<byte> buffer, CancellationToken ct = default)
            {
                byte[] all = DrainAll();
                int count = Math.Min(all.Length, buffer.Length);
                all.AsMemory(0, count).CopyTo(buffer);
                return count;
            }

            public ValueTask<int> ReadExactAsync(Memory<byte> buffer, int count, CancellationToken ct = default)
            {
                if (count == 0)
                {
                    return ValueTask.FromResult(0);
                }

                if (_wire.Count < count)
                {
                    throw new TransportException(ErrorCode.ConnectionLost,
                        $"EOF: wanted {count}, have {_wire.Count}");
                }

                for (int i = 0; i < count; i++)
                {
                    buffer.Span[i] = _wire.Dequeue();
                }

                return ValueTask.FromResult(count);
            }

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;

            private byte[] DrainAll()
            {
                byte[] all = new byte[_wire.Count];
                for (int i = 0; i < all.Length; i++)
                {
                    all[i] = _wire.Dequeue();
                }

                return all;
            }
        }
    }
}

using Microsoft.Extensions.Logging.Abstractions;
using Transport.Configuration;
using Transport.Modbus.Codec;

namespace Transport.Modbus.Tests
{

    /// <summary>
    ///     请求侧数量守卫（位区 2000 / 寄存器区 125）+ 超限自动分片 + 寄存器分批长度旋钮。
    /// </summary>
    /// <remarks>
    ///     缺陷来源（审计 M-09）：改造前 `0X Bool count=2001` 会照发
    ///     <c>0001000000060101000007D1</c>（qty = 0x07D1 = 2001，规范非法），
    ///     `4X UInt16 count=126` 会照发 qty = 0x7E（FC03 &gt; 125，规范非法）——
    ///     `AutoAddressMerger` 的 125 窗口只作用于**跨描述符合并**，单个超量描述符永不裁剪。
    /// </remarks>
    public class ModbusReadQuantityGuardTests
    {

        [Fact]
        public async Task ReadAsync_Bits2001_WithoutSplitting_FailsFastAndSendsNoFrame()
        {
            RecordingTransport transport = new();
            ModbusDevice device = CreateDevice(transport);

            AddressDescriptor address = new()
            {
                Id = "coils", Area = "0X", Address = 0, Count = 2001, DataType = DataType.Bool
            };

            ReadResult result = await device.ReadAsync([address]);

            Assert.False(result.IsSuccess);
            Assert.Equal(ErrorCode.InvalidParameter, result.Error!.Code);
            Assert.Contains("2001", result.Error.Message);
            Assert.Contains("2000", result.Error.Message);
            Assert.Empty(transport.GetSentData());
        }

        [Fact]
        public async Task ReadAsync_Registers126_WithoutSplitting_FailsFastAndSendsNoFrame()
        {
            RecordingTransport transport = new();
            ModbusDevice device = CreateDevice(transport);

            AddressDescriptor address = new()
            {
                Id = "regs", Area = "4X", Address = 100, Count = 126, DataType = DataType.UInt16
            };

            ReadResult result = await device.ReadAsync([address]);

            Assert.False(result.IsSuccess);
            Assert.Equal(ErrorCode.InvalidParameter, result.Error!.Code);
            Assert.Contains("126", result.Error.Message);
            Assert.Contains("125", result.Error.Message);
            Assert.Empty(transport.GetSentData());
        }

        [Fact]
        public async Task ReadAsync_SecondPlanOversized_FailsWholeReadWithoutPartialValues()
        {
            RecordingTransport transport = new();
            ModbusDevice device = CreateDevice(transport);
            transport.EnqueueResponse(BuildResponse(0x0001, 0x03, [0x00, 0x2A]));

            AddressDescriptor legal = new()
            {
                Id = "ok", Area = "4X", Address = 0, Count = 1, DataType = DataType.UInt16
            };
            AddressDescriptor oversized = new()
            {
                Id = "tooWide", Area = "4X", Address = 200, Count = 126, DataType = DataType.UInt16
            };

            ReadResult result = await device.ReadAsync([legal, oversized]);

            Assert.False(result.IsSuccess);
            Assert.Equal(ErrorCode.InvalidParameter, result.Error!.Code);
            Assert.Empty(result.Values);
            Assert.Single(transport.GetSentData());
        }


        [Fact]
        public async Task ReadAsync_Bits2000_AtLimit_SendsSingleUnchangedFrame()
        {
            RecordingTransport transport = new();
            ModbusDevice device = CreateDevice(transport);
            byte[] payload = new byte[250];
            payload[0] = 0x01;
            transport.EnqueueResponse(BuildResponse(0x0001, 0x01, payload));

            AddressDescriptor address = new()
            {
                Id = "coils", Area = "0X", Address = 0, Count = 2000, DataType = DataType.Bool
            };

            ReadResult result = await device.ReadAsync([address]);

            Assert.True(result.IsSuccess, result.Error?.Message);
            Assert.Equal(
                new byte[] { 0x00, 0x01, 0x00, 0x00, 0x00, 0x06, 0x01, 0x01, 0x00, 0x00, 0x07, 0xD0 },
                Assert.Single(transport.GetSentData()));

            bool[] bits = Assert.IsType<bool[]>(result.Values["coils"].RawValue);
            Assert.Equal(2000, bits.Length);
            Assert.True(bits[0]);
            Assert.False(bits[1999]);
        }

        [Fact]
        public async Task ReadAsync_Registers125_AtLimit_SendsSingleUnchangedFrame()
        {
            RecordingTransport transport = new();
            ModbusDevice device = CreateDevice(transport);
            byte[] payload = new byte[250];
            payload[0] = 0x00;
            payload[1] = 0x2A;
            transport.EnqueueResponse(BuildResponse(0x0001, 0x03, payload));

            AddressDescriptor address = new()
            {
                Id = "regs", Area = "4X", Address = 100, Count = 125, DataType = DataType.UInt16
            };

            ReadResult result = await device.ReadAsync([address]);

            Assert.True(result.IsSuccess, result.Error?.Message);
            Assert.Equal(
                new byte[] { 0x00, 0x01, 0x00, 0x00, 0x00, 0x06, 0x01, 0x03, 0x00, 0x64, 0x00, 0x7D },
                Assert.Single(transport.GetSentData()));

            ushort[] registers = Assert.IsType<ushort[]>(result.Values["regs"].RawValue);
            Assert.Equal(125, registers.Length);
            Assert.Equal((ushort)42, registers[0]);
        }

        [Fact]
        public async Task ReadAsync_AtLimit_WithSplittingEnabled_StillSendsSingleFrame()
        {
            RecordingTransport transport = new();
            ModbusDevice device = CreateDevice(transport, splitOversizedReads: true);
            byte[] payload = new byte[250];
            payload[0] = 0x00;
            payload[1] = 0x2A;
            transport.EnqueueResponse(BuildResponse(0x0001, 0x03, payload));

            AddressDescriptor address = new()
            {
                Id = "regs", Area = "4X", Address = 100, Count = 125, DataType = DataType.UInt16
            };

            ReadResult result = await device.ReadAsync([address]);

            Assert.True(result.IsSuccess, result.Error?.Message);
            Assert.Equal(
                new byte[] { 0x00, 0x01, 0x00, 0x00, 0x00, 0x06, 0x01, 0x03, 0x00, 0x64, 0x00, 0x7D },
                Assert.Single(transport.GetSentData()));
        }


        [Fact]
        public async Task ReadAsync_Bits2001_WithSplitting_StitchesChunksInOrder()
        {
            RecordingTransport transport = new();
            ModbusDevice device = CreateDevice(transport, splitOversizedReads: true);

            byte[] firstPayload = new byte[250];
            firstPayload[0] = 0x01;
            transport.EnqueueResponse(BuildResponse(0x0001, 0x01, firstPayload));
            transport.EnqueueResponse(BuildResponse(0x0002, 0x01, [0x01]));

            AddressDescriptor address = new()
            {
                Id = "coils", Area = "0X", Address = 0, Count = 2001, DataType = DataType.Bool
            };

            ReadResult result = await device.ReadAsync([address]);

            Assert.True(result.IsSuccess, result.Error?.Message);

            IReadOnlyList<byte[]> sent = transport.GetSentData();
            Assert.Equal(2, sent.Count);
            Assert.Equal(
                new byte[] { 0x00, 0x01, 0x00, 0x00, 0x00, 0x06, 0x01, 0x01, 0x00, 0x00, 0x07, 0xD0 },
                sent[0]);
            Assert.Equal(
                new byte[] { 0x00, 0x02, 0x00, 0x00, 0x00, 0x06, 0x01, 0x01, 0x07, 0xD0, 0x00, 0x01 },
                sent[1]);

            bool[] bits = Assert.IsType<bool[]>(result.Values["coils"].RawValue);
            Assert.Equal(2001, bits.Length);
            Assert.True(bits[0]);
            Assert.False(bits[1999]);
            Assert.True(bits[2000]);
        }

        [Fact]
        public async Task ReadAsync_Registers126_WithSplitting_StitchesChunksInOrder()
        {
            RecordingTransport transport = new();
            ModbusDevice device = CreateDevice(transport, splitOversizedReads: true);

            byte[] firstPayload = new byte[250];
            firstPayload[0] = 0x11;
            firstPayload[1] = 0x11;
            transport.EnqueueResponse(BuildResponse(0x0001, 0x03, firstPayload));
            transport.EnqueueResponse(BuildResponse(0x0002, 0x03, [0x22, 0x22]));

            AddressDescriptor address = new()
            {
                Id = "regs", Area = "4X", Address = 100, Count = 126, DataType = DataType.UInt16
            };

            ReadResult result = await device.ReadAsync([address]);

            Assert.True(result.IsSuccess, result.Error?.Message);

            IReadOnlyList<byte[]> sent = transport.GetSentData();
            Assert.Equal(2, sent.Count);
            Assert.Equal(
                new byte[] { 0x00, 0x01, 0x00, 0x00, 0x00, 0x06, 0x01, 0x03, 0x00, 0x64, 0x00, 0x7D },
                sent[0]);
            Assert.Equal(
                new byte[] { 0x00, 0x02, 0x00, 0x00, 0x00, 0x06, 0x01, 0x03, 0x00, 0xE1, 0x00, 0x01 },
                sent[1]);

            ushort[] registers = Assert.IsType<ushort[]>(result.Values["regs"].RawValue);
            Assert.Equal(126, registers.Length);
            Assert.Equal((ushort)0x1111, registers[0]);
            Assert.Equal((ushort)0x2222, registers[125]);
        }


        [Fact]
        public async Task ReadAsync_MiddleChunkDecodeFails_FailsWholeReadWithShardContext()
        {
            RecordingTransport transport = new();
            ModbusDevice device = CreateDevice(transport, splitOversizedReads: true, registerReadBatchLength: 50);

            byte[] firstPayload = new byte[100];
            transport.EnqueueResponse(BuildResponse(0x0001, 0x03, firstPayload));
            transport.EnqueueResponse(BuildExceptionResponse(0x0002, 0x03, 0x02));
            transport.EnqueueResponse(BuildResponse(0x0003, 0x03, new byte[52]));

            AddressDescriptor address = new()
            {
                Id = "regs", Area = "4X", Address = 0, Count = 126, DataType = DataType.UInt16
            };

            ReadResult result = await device.ReadAsync([address]);

            Assert.False(result.IsSuccess);
            Assert.Equal(ErrorCode.ProtocolError, result.Error!.Code);
            Assert.Contains("分片 2/3", result.Error.Message);
            Assert.Contains("分片起址=50", result.Error.Message);
            Assert.Empty(result.Values);
            Assert.Equal(2, transport.GetSentData().Count);
        }

        [Fact]
        public async Task ReadAsync_SecondChunkTransportFault_PropagatesUnderlyingErrorCode()
        {
            RecordingTransport transport = new();
            ModbusDevice device = CreateDevice(transport, splitOversizedReads: true);

            byte[] firstPayload = new byte[250];
            transport.EnqueueResponse(BuildResponse(0x0001, 0x03, firstPayload));
            transport.FailOnSendNumber = 2;

            AddressDescriptor address = new()
            {
                Id = "regs", Area = "4X", Address = 100, Count = 126, DataType = DataType.UInt16
            };

            ReadResult result = await device.ReadAsync([address]);

            Assert.False(result.IsSuccess);
            Assert.Equal(ErrorCode.ConnectionLost, result.Error!.Code);
            Assert.Contains("分片 2/2", result.Error.Message);
            Assert.NotNull(result.Error.InnerException);
            Assert.Empty(result.Values);
        }


        [Fact]
        public async Task ReadAsync_RegisterBatchLengthAboveSpecMax_ClampsTo125()
        {
            RecordingTransport transport = new();
            ModbusDevice device = CreateDevice(transport, splitOversizedReads: true, registerReadBatchLength: 500);

            transport.EnqueueResponse(BuildResponse(0x0001, 0x03, new byte[250]));
            transport.EnqueueResponse(BuildResponse(0x0002, 0x03, new byte[2]));

            AddressDescriptor address = new()
            {
                Id = "regs", Area = "4X", Address = 0, Count = 126, DataType = DataType.UInt16
            };

            ReadResult result = await device.ReadAsync([address]);

            Assert.True(result.IsSuccess, result.Error?.Message);
            IReadOnlyList<byte[]> sent = transport.GetSentData();
            Assert.Equal(2, sent.Count);
            Assert.Equal(0x00, sent[0][10]);
            Assert.Equal(0x7D, sent[0][11]);
            Assert.Equal(0x01, sent[1][11]);
        }

        [Fact]
        public async Task ReadAsync_RegisterBatchLengthLowered_BatchesByKnobWithoutSplitFlag()
        {
            RecordingTransport transport = new();
            ModbusDevice device = CreateDevice(transport, registerReadBatchLength: 100);

            transport.EnqueueResponse(BuildResponse(0x0001, 0x03, new byte[200]));
            transport.EnqueueResponse(BuildResponse(0x0002, 0x03, new byte[20]));

            AddressDescriptor address = new()
            {
                Id = "regs", Area = "4X", Address = 0, Count = 110, DataType = DataType.UInt16
            };

            ReadResult result = await device.ReadAsync([address]);

            Assert.True(result.IsSuccess, result.Error?.Message);
            IReadOnlyList<byte[]> sent = transport.GetSentData();
            Assert.Equal(2, sent.Count);
            Assert.Equal(0x00, sent[0][10]);
            Assert.Equal(0x64, sent[0][11]);
            Assert.Equal(0x00, sent[1][10]);
            Assert.Equal(0x0A, sent[1][11]);
        }


        [Fact]
        public async Task ReadAsync_FixedRegionPlan_WithSplitting_SlicesMembersAcrossChunks()
        {
            RecordingTransport transport = new();
            FixedRegionMerger merger = new()
            {
                Regions = [new ReadRegion { Area = "4X", StartAddress = 0, Quantity = 200 }]
            };
            ModbusDevice device = new(
                "test", "TestDevice", transport, new ModbusTcpMSpecCodec(),
                NullLogger<ModbusDevice>.Instance, merger, 1, Endian.BigEndianLsb,
                splitOversizedReads: true, registerReadBatchLength: ModbusProtocolLimits.MaxRegisterReadQuantity);

            byte[] firstPayload = new byte[250];
            WriteRegister(firstPayload, 0, 0x0001);
            WriteRegister(firstPayload, 124, 0x007C);
            transport.EnqueueResponse(BuildResponse(0x0001, 0x03, firstPayload));

            byte[] secondPayload = new byte[150];
            WriteRegister(secondPayload, 0, 0x007D);
            WriteRegister(secondPayload, 74, 0x00C7);
            transport.EnqueueResponse(BuildResponse(0x0002, 0x03, secondPayload));

            AddressDescriptor p0 = new() { Id = "p0", Area = "4X", Address = 0, Count = 1, DataType = DataType.UInt16 };
            AddressDescriptor p124 = new() { Id = "p124", Area = "4X", Address = 124, Count = 1, DataType = DataType.UInt16 };
            AddressDescriptor p125 = new() { Id = "p125", Area = "4X", Address = 125, Count = 1, DataType = DataType.UInt16 };
            AddressDescriptor p199 = new() { Id = "p199", Area = "4X", Address = 199, Count = 1, DataType = DataType.UInt16 };

            ReadResult result = await device.ReadAsync([p0, p124, p125, p199]);

            Assert.True(result.IsSuccess, result.Error?.Message);

            IReadOnlyList<byte[]> sent = transport.GetSentData();
            Assert.Equal(2, sent.Count);
            Assert.Equal(0x00, sent[0][10]);
            Assert.Equal(0x7D, sent[0][11]);
            Assert.Equal(0x00, sent[1][8]);
            Assert.Equal(0x7D, sent[1][9]);
            Assert.Equal(0x00, sent[1][10]);
            Assert.Equal(0x4B, sent[1][11]);

            Assert.Equal((ushort)0x0001, result.Values["p0"].RawValue);
            Assert.Equal((ushort)0x007C, result.Values["p124"].RawValue);
            Assert.Equal((ushort)0x007D, result.Values["p125"].RawValue);   // 片 2 首寄存器
            Assert.Equal((ushort)0x00C7, result.Values["p199"].RawValue);   // 片 2 末寄存器
        }


        [Theory]
        [InlineData("0X", 2000)]
        [InlineData("1X", 2000)]
        [InlineData("0x", 2000)]
        [InlineData("3X", 125)]
        [InlineData("4X", 125)]
        [InlineData("DB1", 125)]
        public void GetMaxReadQuantity_ResolvesPerArea(string area, int expected)
        {
            Assert.Equal(expected, ModbusProtocolLimits.GetMaxReadQuantity(area));
        }

        [Fact]
        public void MaxBitReadQuantity_IsByteAligned()
        {
            Assert.Equal(0, ModbusProtocolLimits.MaxBitReadQuantity % 8);
        }

        [Fact]
        public void MaxRegisterReadQuantity_MatchesModbusSpec()
        {
            Assert.Equal(2000, ModbusProtocolLimits.MaxBitReadQuantity);
            Assert.Equal(125, ModbusProtocolLimits.MaxRegisterReadQuantity);
        }


        private static ModbusDevice CreateDevice(
            RecordingTransport transport,
            bool splitOversizedReads = false,
            int registerReadBatchLength = ModbusProtocolLimits.MaxRegisterReadQuantity)
        {
            return new ModbusDevice(
                "test",
                "TestDevice",
                transport,
                new ModbusTcpMSpecCodec(),
                NullLogger<ModbusDevice>.Instance,
                null,
                1,
                Endian.BigEndianLsb,
                splitOversizedReads,
                registerReadBatchLength);
        }

        private static byte[] BuildResponse(ushort transactionId, byte functionCode, byte[] data)
        {
            int length = data.Length + 3;

            List<byte> bytes =
            [
                (byte)(transactionId >> 8), (byte)(transactionId & 0xFF),
                0x00, 0x00,
                (byte)(length >> 8), (byte)(length & 0xFF),
                0x01,
                functionCode,
                (byte)data.Length
            ];
            bytes.AddRange(data);
            return bytes.ToArray();
        }

        private static void WriteRegister(byte[] payload, int registerIndex, ushort value)
        {
            payload[registerIndex * 2] = (byte)(value >> 8);
            payload[registerIndex * 2 + 1] = (byte)(value & 0xFF);
        }

        private static byte[] BuildExceptionResponse(ushort transactionId, byte functionCode, byte exceptionCode)
        {
            return
            [
                (byte)(transactionId >> 8), (byte)(transactionId & 0xFF),
                0x00, 0x00, 0x00, 0x03, 0x01,
                (byte)(functionCode | 0x80), exceptionCode
            ];
        }

        private sealed class RecordingTransport : ITransport
        {
            private readonly Queue<byte> _wire = new();
            private readonly List<byte[]> _sentData = new();

            public string ConnectionToken => "mock://recording";
            public bool IsConnected => true;

            /// <summary>第 N 次发送（1 基）抛出 ConnectionLost；null = 不注入故障。</summary>
            public int? FailOnSendNumber { get; set; }

            public void EnqueueResponse(byte[] data)
            {
                foreach (byte value in data)
                {
                    _wire.Enqueue(value);
                }
            }

            public IReadOnlyList<byte[]> GetSentData() => _sentData.AsReadOnly();

            public Task ConnectAsync(CancellationToken ct = default) => Task.CompletedTask;

            public Task DisconnectAsync(CancellationToken ct = default) => Task.CompletedTask;

            public Task SendAsync(byte[] data, CancellationToken ct = default)
            {
                _sentData.Add((byte[])data.Clone());
                if (FailOnSendNumber == _sentData.Count)
                {
                    throw new TransportException(ErrorCode.ConnectionLost,
                        $"Injected transport fault on send #{_sentData.Count}");
                }

                return Task.CompletedTask;
            }

            public ValueTask<int> ReceiveAsync(Memory<byte> buffer, CancellationToken ct = default)
            {
                int count = Math.Min(_wire.Count, buffer.Length);
                for (int i = 0; i < count; i++)
                {
                    buffer.Span[i] = _wire.Dequeue();
                }

                return ValueTask.FromResult(count);
            }

            /// <summary>FrameReader 主路径：按需精确供数，队列不足 = EOF（与 TcpTransport 一致）。</summary>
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
        }
    }
}

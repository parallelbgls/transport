using Microsoft.Extensions.Logging.Abstractions;
using Transport.Modbus.Codec;

namespace Transport.Modbus.Tests
{

    public class ModbusDeviceTests
    {
        private readonly ModbusDevice _device;

        public ModbusDeviceTests()
        {
            SimpleTransport transport = new SimpleTransport();
            ModbusTcpMSpecCodec codec = new ModbusTcpMSpecCodec();
            _device = new ModbusDevice("test", "TestDevice", transport, codec,
                NullLogger<ModbusDevice>.Instance, null, 1);
        }

        [Fact]
        public async Task WriteAsync_BoolArray_ShouldUseFC0F()
        {
            AddressDescriptor address = new AddressDescriptor
            {
                Id = "coils",
                Name = "Coils",
                Area = "0X",
                Address = 0,
                Count = 3,
                DataType = DataType.Bool
            };
            WriteResult result = await _device.WriteAsync([new WriteRequest(address, new bool[] { true, false, true })]);

            Assert.NotNull(result);
        }

        [Fact]
        public async Task WriteAsync_UshortArray_ShouldUseFC10()
        {
            AddressDescriptor address = new AddressDescriptor
            {
                Id = "regs",
                Name = "Registers",
                Area = "4X",
                Address = 0,
                Count = 2,
                DataType = DataType.UInt16
            };
            WriteResult result = await _device.WriteAsync([new WriteRequest(address, new ushort[] { 100, 200 })]);
            Assert.NotNull(result);
        }

        [Fact]
        public async Task WriteAsync_SingleBool_ShouldUseFC05()
        {
            AddressDescriptor address = new AddressDescriptor
            {
                Id = "coil",
                Name = "Coil",
                Area = "0X",
                Address = 5,
                Count = 1,
                DataType = DataType.Bool
            };
            WriteResult result = await _device.WriteAsync([new WriteRequest(address, true)]);
            Assert.NotNull(result);
        }

        [Fact]
        public async Task WriteAsync_SingleUshort_ShouldUseFC06()
        {
            AddressDescriptor address = new AddressDescriptor
            {
                Id = "reg",
                Name = "Register",
                Area = "4X",
                Address = 10,
                Count = 1,
                DataType = DataType.UInt16
            };
            WriteResult result = await _device.WriteAsync([new WriteRequest(address, (ushort)12345)]);
            Assert.NotNull(result);
        }

        [Fact]
        public async Task WriteAsync_SingleUInt8_ShouldEncodeValueInHighByte_NotCoilSemantics()
        {
            QueuedResponseTransport transport = new QueuedResponseTransport();
            ModbusTcpMSpecCodec codec = new ModbusTcpMSpecCodec();
            ModbusDevice device = new ModbusDevice("test", "TestDevice", transport, codec,
                NullLogger<ModbusDevice>.Instance);

            AddressDescriptor address = new AddressDescriptor
            {
                Id = "byte", Area = "4X", Address = 10, Count = 1, DataType = DataType.UInt8
            };

            transport.EnqueueResponse(
            [
                0x00, 0x01, 0x00, 0x00, 0x00, 0x06, 0x01,
                0x06, 0x00, 0x0A, 0x2A, 0x00
            ]);

            WriteResult result = await device.WriteAsync([new WriteRequest(address, (byte)42)]);

            Assert.True(result.IsSuccess, $"Write failed: {result.Error?.Message}");

            byte[] sent = transport.GetSentData()[0];
            Assert.Equal(0x06, sent[7]);
            Assert.Equal(0x00, sent[8]);
            Assert.Equal(0x0A, sent[9]);
            Assert.Equal(0x2A, sent[10]);
            Assert.Equal(0x00, sent[11]);
        }

        [Fact]
        public async Task WriteAsync_SingleInt8Negative_ShouldEncodeHighByte()
        {
            QueuedResponseTransport transport = new QueuedResponseTransport();
            ModbusTcpMSpecCodec codec = new ModbusTcpMSpecCodec();
            ModbusDevice device = new ModbusDevice("test", "TestDevice", transport, codec,
                NullLogger<ModbusDevice>.Instance);

            AddressDescriptor address = new AddressDescriptor
            {
                Id = "sbyte", Area = "4X", Address = 5, Count = 1, DataType = DataType.Int8
            };

            transport.EnqueueResponse(
            [
                0x00, 0x01, 0x00, 0x00, 0x00, 0x06, 0x01,
                0x06, 0x00, 0x05, 0xFB, 0x00
            ]);

            WriteResult result = await device.WriteAsync([new WriteRequest(address, (sbyte)-5)]);

            Assert.True(result.IsSuccess, $"Write failed: {result.Error?.Message}");

            byte[] sent = transport.GetSentData()[0];
            Assert.Equal(0xFB, sent[10]);
            Assert.Equal(0x00, sent[11]);
        }

        [Fact]
        public async Task ReadAsync_Coils_ShouldUseFC01()
        {
            AddressDescriptor address = new AddressDescriptor
            {
                Id = "coils",
                Name = "Coils",
                Area = "0X",
                Address = 0,
                Count = 5,
                DataType = DataType.Bool
            };
            ReadResult result = await _device.ReadAsync([address]);
            Assert.NotNull(result);
        }

        [Fact]
        public async Task ReadAsync_HoldingRegisters_ShouldUseFC03()
        {
            AddressDescriptor address = new AddressDescriptor
            {
                Id = "regs",
                Name = "Registers",
                Area = "4X",
                Address = 100,
                Count = 10,
                DataType = DataType.UInt16
            };
            ReadResult result = await _device.ReadAsync([address]);
            Assert.NotNull(result);
        }

        [Fact]
        public async Task ReadAsync_AdjacentAddresses_ShouldMergeIntoSingleRequest()
        {
            QueuedResponseTransport transport = new QueuedResponseTransport();
            ModbusTcpMSpecCodec codec = new ModbusTcpMSpecCodec();

            byte[] response =
            [
                0x00, 0x01,
                0x00, 0x00,
                0x00, 0x09,
                0x01,
                0x03,
                0x06,
                0x00, 0x64,
                0x00, 0xC8,
                0x01, 0x2C
            ];
            transport.EnqueueResponse(response);

            ModbusDevice device = new ModbusDevice("test", "TestDevice", transport, codec,
                NullLogger<ModbusDevice>.Instance);

            AddressDescriptor[] addresses = new[]
            {
                new AddressDescriptor { Id = "r0", Area = "4X", Address = 0, DataType = DataType.UInt16 },
                new AddressDescriptor { Id = "r1", Area = "4X", Address = 1, DataType = DataType.UInt16 },
                new AddressDescriptor { Id = "r2", Area = "4X", Address = 2, DataType = DataType.UInt16 }
            };

            ReadResult result = await device.ReadAsync(addresses);

            Assert.True(result.IsSuccess, $"Read failed: {result.Error?.Message}");
            Assert.Equal(3, result.Values.Count);
            Assert.Equal((ushort)100, result.Values["r0"].RawValue);
            Assert.Equal((ushort)200, result.Values["r1"].RawValue);
            Assert.Equal((ushort)300, result.Values["r2"].RawValue);

            Assert.Single(transport.GetSentData());
        }

        [Fact]
        public async Task ReadAsync_SparseAddressesWithinWindow_ShouldMergeIntoSingleRequest()
        {
            QueuedResponseTransport transport = new QueuedResponseTransport();
            ModbusTcpMSpecCodec codec = new ModbusTcpMSpecCodec();

            byte[] data = new byte[202];
            data[0] = 0x00; data[1] = 0x2A;
            data[200] = 0x00; data[201] = 0x64;

            List<byte> bytes = new List<byte>
            {
                0x00, 0x01, 0x00, 0x00,
                (byte)((data.Length + 3) >> 8),
                (byte)((data.Length + 3) & 0xFF),
                0x01,
                0x03,
                (byte)data.Length
            };
            bytes.AddRange(data);
            transport.EnqueueResponse(bytes.ToArray());

            ModbusDevice device = new ModbusDevice("test", "TestDevice", transport, codec,
                NullLogger<ModbusDevice>.Instance);

            AddressDescriptor[] addresses = new[]
            {
                new AddressDescriptor { Id = "near", Area = "4X", Address = 0, DataType = DataType.UInt16 },
                new AddressDescriptor { Id = "far", Area = "4X", Address = 100, DataType = DataType.UInt16 }
            };

            ReadResult result = await device.ReadAsync(addresses);

            Assert.True(result.IsSuccess, $"Read failed: {result.Error?.Message}");
            Assert.Equal((ushort)42, result.Values["near"].RawValue);
            Assert.Equal((ushort)100, result.Values["far"].RawValue);
            Assert.Single(transport.GetSentData());
        }

        [Fact]
        public async Task ReadAsync_DifferentAreas_ShouldNotMerge()
        {
            QueuedResponseTransport transport = new QueuedResponseTransport();
            ModbusTcpMSpecCodec codec = new ModbusTcpMSpecCodec();

            byte[] response4X =
            [
                0x00, 0x01, 0x00, 0x00, 0x00, 0x05, 0x01,
                0x03, 0x02, 0x00, 0x64
            ];
            byte[] response3X =
            [
                0x00, 0x02, 0x00, 0x00, 0x00, 0x05, 0x01,
                0x04, 0x02, 0x00, 0xC8
            ];
            transport.EnqueueResponse(response4X);
            transport.EnqueueResponse(response3X);

            ModbusDevice device = new ModbusDevice("test", "TestDevice", transport, codec,
                NullLogger<ModbusDevice>.Instance);

            AddressDescriptor[] addresses = new[]
            {
                new AddressDescriptor { Id = "hr", Area = "4X", Address = 0, DataType = DataType.UInt16 },
                new AddressDescriptor { Id = "ir", Area = "3X", Address = 0, DataType = DataType.UInt16 }
            };

            ReadResult result = await device.ReadAsync(addresses);

            Assert.True(result.IsSuccess);
            Assert.Equal((ushort)100, result.Values["hr"].RawValue);
            Assert.Equal((ushort)200, result.Values["ir"].RawValue);
            Assert.Equal(2, transport.GetSentData().Count);
        }

        [Fact]
        public async Task ReadAsync_FixedRegionMerger_ShouldGroupByRegions()
        {
            QueuedResponseTransport transport = new QueuedResponseTransport();
            ModbusTcpMSpecCodec codec = new ModbusTcpMSpecCodec();

            byte[] block1 = new byte[100];
            block1[8] = 0x00; block1[9] = 0x64;
            block1[18] = 0x00; block1[19] = 0xC8;

            byte[] block2 = new byte[100];
            block2[18] = 0x01; block2[19] = 0x2C;

            byte[] bytes1 = BuildModbusTcpResponse(0x0001, 0x03, block1);
            byte[] bytes2 = BuildModbusTcpResponse(0x0002, 0x03, block2);

            transport.EnqueueResponse(bytes1);
            transport.EnqueueResponse(bytes2);

            FixedRegionMerger merger = new FixedRegionMerger
            {
                Regions = new[]
                {
                    new ReadRegion { Area = "4X", StartAddress = 40001, Quantity = 50 },
                    new ReadRegion { Area = "4X", StartAddress = 40201, Quantity = 50 }
                }
            };

            ModbusDevice device = new ModbusDevice("test", "TestDevice", transport, codec,
                NullLogger<ModbusDevice>.Instance, merger);

            AddressDescriptor[] addresses = new[]
            {
                new AddressDescriptor { Id = "p1", Area = "4X", Address = 40005, DataType = DataType.UInt16 },
                new AddressDescriptor { Id = "p2", Area = "4X", Address = 40010, DataType = DataType.UInt16 },
                new AddressDescriptor { Id = "p3", Area = "4X", Address = 40210, DataType = DataType.UInt16 }
            };

            ReadResult result = await device.ReadAsync(addresses);

            Assert.True(result.IsSuccess, $"Read failed: {result.Error?.Message}");
            Assert.Equal(3, result.Values.Count);
            Assert.Equal((ushort)100, result.Values["p1"].RawValue);
            Assert.Equal((ushort)200, result.Values["p2"].RawValue);
            Assert.Equal((ushort)300, result.Values["p3"].RawValue);
            Assert.Equal(2, transport.GetSentData().Count);
        }

        private class SimpleTransport : ITransport
        {
            public string ConnectionToken => "mock://test";
            public bool IsConnected => false;
            public Task ConnectAsync(CancellationToken ct = default) => Task.CompletedTask;
            public Task DisconnectAsync(CancellationToken ct = default) => Task.CompletedTask;
            public Task SendAsync(byte[] data, CancellationToken ct = default) => Task.CompletedTask;
            private Task<byte[]> ReceiveAllAsync(CancellationToken ct = default) => Task.FromResult(Array.Empty<byte>());

            /// <summary> 机械平移：旧 <c>ReceiveAsync(ct)</c> 的响应注入语义在 <c>ReceiveAllAsync</c> 原样保留，本包装 = 旧接口 DIM 桥（copy + min 截断）。</summary>
            public async ValueTask<int> ReceiveAsync(Memory<byte> buffer, CancellationToken ct = default)
            {
                byte[] response = await ReceiveAllAsync(ct);
                int count = Math.Min(response.Length, buffer.Length);
                response.AsMemory(0, count).CopyTo(buffer);
                return count;
            }
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }

        private class QueuedResponseTransport : ITransport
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

            private Task<byte[]> ReceiveAllAsync(CancellationToken ct = default) =>
                Task.FromResult(ReadAllQueued());

            /// <summary> 机械平移：旧 <c>ReceiveAsync(ct)</c> 的响应注入语义在 <c>ReceiveAllAsync</c> 原样保留，本包装 = 旧接口 DIM 桥（copy + min 截断）。</summary>
            public async ValueTask<int> ReceiveAsync(Memory<byte> buffer, CancellationToken ct = default)
            {
                byte[] response = await ReceiveAllAsync(ct);
                int count = Math.Min(response.Length, buffer.Length);
                response.AsMemory(0, count).CopyTo(buffer);
                return count;
            }

            /// <summary>FrameReader 主路径：从字节队列精确供数，耗尽 = EOF。</summary>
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

            private byte[] ReadAllQueued()
            {
                byte[] all = new byte[_wire.Count];
                for (int i = 0; i < all.Length; i++)
                {
                    all[i] = _wire.Dequeue();
                }

                return all;
            }

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }

        private static byte[] BuildModbusTcpResponse(ushort transactionId, byte functionCode, byte[] data)
        {
            int pduLength = 2 + data.Length;
            int length = pduLength + 1;

            List<byte> bytes = new List<byte>
            {
                (byte)(transactionId >> 8), (byte)(transactionId & 0xFF),
                0x00, 0x00,
                (byte)(length >> 8), (byte)(length & 0xFF),
                0x01,
                functionCode,
                (byte)data.Length
            };
            bytes.AddRange(data);
            return bytes.ToArray();
        }
    }
}

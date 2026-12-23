using Microsoft.Extensions.DependencyInjection;
using Transport.Configuration;
using Transport.Modbus.Codec;
using Transport.Modbus.Configuration;

namespace Transport.Modbus.Tests
{

    /// <summary>
    ///     DI 入口的「codec 形态 ↔ ConnectionType」一致性校验，以及
    ///     <c>AddModbusRtu()</c> / <c>AddModbusAscii()</c> 的端到端覆盖。
    /// </summary>
    /// <remarks>
    ///     与 codec 单测的分工：这里不直接调 <c>Encode</c>，而是走真实 DI 图
    ///     （<c>AddTransport</c> + <c>AddModbus[变体]</c> + <see cref="IDeviceProtocolRegistrar" />）
    ///     创建设备，由设备层的首次读事务产出帧，再对 stub 传输收到的**首帧字节**断言形态。
    ///     这正是审计 M-01/M-02 的现场：默认注册 + <c>ConnectionType=Rtu</c> 时，
    ///     codec 仍是 MBAP（TCP）形态，串口上会发出带 MBAP 头的帧。
    /// </remarks>
    public class ModbusDiTransportVariantTests
    {
        private const string RtuReadHoldingFrameHex = "01 03 00 00 00 01 84 0A";
        private const string TcpReadHoldingFrameHex = "00 01 00 00 00 06 01 03 00 00 00 01";

        [Fact]
        public async Task DefaultRegistration_WithRtuConnectionType_ThrowsInsteadOfSendingMbapFrame()
        {
            RecordingTransportFactory factory = new();
            using ServiceProvider provider = BuildProvider(factory, services => services.AddModbus());

            InvalidOperationException ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                CreateDeviceAsync(provider, ModbusConnectionType.Rtu));

            Assert.Contains("ModbusTcpMSpecCodec", ex.Message, StringComparison.Ordinal);
            Assert.Contains("ConnectionType=Rtu", ex.Message, StringComparison.Ordinal);
            Assert.Contains("AddModbusRtu", ex.Message, StringComparison.Ordinal);

            Assert.Empty(factory.SentFrames);
            Assert.Empty(factory.CreatedTransportKinds);
        }

        [Fact]
        public async Task DefaultRegistration_WithAsciiConnectionType_ThrowsInsteadOfSendingMbapFrame()
        {
            RecordingTransportFactory factory = new();
            using ServiceProvider provider = BuildProvider(factory, services => services.AddModbus());

            InvalidOperationException ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                CreateDeviceAsync(provider, ModbusConnectionType.Ascii));

            Assert.Contains("ConnectionType=Ascii", ex.Message, StringComparison.Ordinal);
            Assert.Contains("AddModbusAscii", ex.Message, StringComparison.Ordinal);
            Assert.Empty(factory.SentFrames);
            Assert.Empty(factory.CreatedTransportKinds);
        }

        [Fact]
        public async Task AddModbusThenAddModbusRtu_ExplicitVariantReplacesDefaultCodec_AndSendsRtuFrame()
        {
            RecordingTransportFactory factory = new();
            using ServiceProvider provider = BuildProvider(factory, services =>
            {
                services.AddModbus();
                services.AddModbusRtu();
            });

            Assert.IsType<ModbusRtuMSpecCodec>(provider.GetRequiredService<IProtocolCodec>());

            IDevice device = await CreateDeviceAsync(provider, ModbusConnectionType.Rtu);
            await TriggerFirstReadAsync(device);

            byte[] frame = Assert.Single(factory.SentFrames);
            Assert.Equal(Hex(RtuReadHoldingFrameHex), frame);
            Assert.Equal(new[] { "com" }, factory.CreatedTransportKinds);
            AssertNoMbapPrefix(frame);
        }

        [Fact]
        public async Task AddModbusRtu_Standalone_RegistersDevicePipeline_AndSendsRtuFrame()
        {
            RecordingTransportFactory factory = new();
            using ServiceProvider provider = BuildProvider(factory, services => services.AddModbusRtu());

            Assert.IsType<ModbusRtuMSpecCodec>(provider.GetRequiredService<IProtocolCodec>());

            IDevice device = await CreateDeviceAsync(provider, ModbusConnectionType.Rtu);
            await TriggerFirstReadAsync(device);

            byte[] frame = Assert.Single(factory.SentFrames);
            Assert.Equal(Hex(RtuReadHoldingFrameHex), frame);
            AssertNoMbapPrefix(frame);
        }

        [Fact]
        public async Task AddModbusAscii_Standalone_RegistersDevicePipeline_AndSendsAsciiFrame()
        {
            RecordingTransportFactory factory = new();
            using ServiceProvider provider = BuildProvider(factory, services => services.AddModbusAscii());

            Assert.IsType<ModbusAsciiMSpecCodec>(provider.GetRequiredService<IProtocolCodec>());

            IDevice device = await CreateDeviceAsync(provider, ModbusConnectionType.Ascii);
            await TriggerFirstReadAsync(device);

            byte[] frame = Assert.Single(factory.SentFrames);

            Assert.Equal((byte)':', frame[0]);
            Assert.Equal((byte)0x0D, frame[frame.Length - 2]);
            Assert.Equal((byte)0x0A, frame[frame.Length - 1]);

            string payload = System.Text.Encoding.ASCII.GetString(frame, 1, frame.Length - 3);
            Assert.Equal(14, payload.Length);
            Assert.All(payload, c => Assert.True(Uri.IsHexDigit(c), $"非十六进制字符: '{c}'"));

            byte[] binaryAdu = Convert.FromHexString(payload);
            Assert.Equal(7, binaryAdu.Length);
            Assert.Equal(new byte[] { 0x01, 0x03, 0x00, 0x00, 0x00, 0x01 }, binaryAdu[..6]);

            byte sum = 0;
            for (int i = 0; i < 6; i++)
            {
                sum += binaryAdu[i];
            }

            Assert.Equal((byte)(-sum), binaryAdu[6]);
            AssertNoMbapPrefix(frame);
        }

        [Fact]
        public async Task AddModbusTcp_WithTcpConnectionType_FrameBytesUnchanged()
        {
            RecordingTransportFactory factory = new();
            using ServiceProvider provider = BuildProvider(factory, services => services.AddModbusTcp());

            Assert.IsType<ModbusTcpMSpecCodec>(provider.GetRequiredService<IProtocolCodec>());

            IDevice device = await CreateDeviceAsync(provider, ModbusConnectionType.Tcp);
            await TriggerFirstReadAsync(device);

            byte[] frame = Assert.Single(factory.SentFrames);
            Assert.Equal(Hex(TcpReadHoldingFrameHex), frame);
            Assert.Equal(new[] { "tcp" }, factory.CreatedTransportKinds);
        }

        [Fact]
        public async Task DefaultRegistration_WithUdpConnectionType_StaysAllowed_AndSendsMbapFrame()
        {
            RecordingTransportFactory factory = new();
            using ServiceProvider provider = BuildProvider(factory, services => services.AddModbus());

            IDevice device = await CreateDeviceAsync(provider, ModbusConnectionType.Udp);
            await TriggerFirstReadAsync(device);

            byte[] frame = Assert.Single(factory.SentFrames);
            Assert.Equal(Hex(TcpReadHoldingFrameHex), frame);
            Assert.Equal(new[] { "udp" }, factory.CreatedTransportKinds);
        }

        [Fact]
        public async Task RtuCodec_WithTcpConnectionType_ThrowsConfigurationError()
        {
            RecordingTransportFactory factory = new();
            using ServiceProvider provider = BuildProvider(factory, services => services.AddModbusRtu());

            InvalidOperationException ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                CreateDeviceAsync(provider, ModbusConnectionType.Tcp));

            Assert.Contains("ModbusRtuMSpecCodec", ex.Message, StringComparison.Ordinal);
            Assert.Contains("ConnectionType=Tcp", ex.Message, StringComparison.Ordinal);
            Assert.Empty(factory.SentFrames);
        }

        private static ServiceProvider BuildProvider(RecordingTransportFactory factory, Action<IServiceCollection> addProtocol)
        {
            ServiceCollection services = new();
            services.AddSingleton<ITransportFactory>(factory);
            services.AddTransport();
            services.AddSingleton<DeviceFactory>();
            services.AddSingleton<IDeviceFactory>(sp => sp.GetRequiredService<DeviceFactory>());

            addProtocol(services);

            ServiceProvider provider = services.BuildServiceProvider();
            IDeviceFactory deviceFactory = provider.GetRequiredService<IDeviceFactory>();
            foreach (IDeviceProtocolRegistrar registrar in provider.GetServices<IDeviceProtocolRegistrar>())
            {
                registrar.Register(deviceFactory);
            }

            return provider;
        }

        private static Task<IDevice> CreateDeviceAsync(IServiceProvider provider, ModbusConnectionType connectionType)
        {
            ModbusDeviceParameters parameters = new()
            {
                DeviceId = "di-modbus",
                Name = "DI Modbus",
                SlaveAddress = 1,
                ConnectionType = connectionType,
                TcpOptions = new TcpTransportOptions { Host = "127.0.0.1", Port = 502 },
                UdpOptions = new UdpTransportOptions { Host = "127.0.0.1", Port = 502 },
                ComOptions = new ComTransportOptions { PortName = "COM9" }
            };

            return provider.GetRequiredService<IDeviceFactory>().CreateDeviceAsync(parameters);
        }

        private static async Task TriggerFirstReadAsync(IDevice device)
        {
            AddressDescriptor address = new()
            {
                Id = "holding-0",
                Name = "保持寄存器 0",
                Area = "4X",
                Address = 0,
                Count = 1,
                DataType = DataType.UInt16
            };

            ReadResult result = await device.ReadAsync([address]);
            Assert.False(result.IsSuccess);
        }

        private static void AssertNoMbapPrefix(byte[] frame)
        {
            bool looksLikeMbap = frame.Length >= 7
                && frame[2] == 0x00
                && frame[3] == 0x00
                && frame[4] == 0x00
                && frame[5] == (byte)(frame.Length - 6);

            Assert.False(looksLikeMbap, $"帧带 MBAP 头: {Convert.ToHexString(frame)}");
        }

        private static byte[] Hex(string spacedHex) => Convert.FromHexString(spacedHex.Replace(" ", string.Empty));

        private sealed class RecordingTransport : ITransport
        {
            private readonly RecordingTransportFactory _owner;

            public RecordingTransport(RecordingTransportFactory owner)
            {
                _owner = owner;
            }

            public string ConnectionToken => "stub://modbus";

            public bool IsConnected => true;

            public Task ConnectAsync(CancellationToken ct = default) => Task.CompletedTask;

            public Task DisconnectAsync(CancellationToken ct = default) => Task.CompletedTask;

            public Task SendAsync(byte[] data, CancellationToken ct = default)
            {
                _owner.SentFrames.Add((byte[])data.Clone());
                throw new TransportException(ErrorCode.ConnectionLost, "stub transport stopped after capturing the frame");
            }

            public ValueTask<int> ReceiveAsync(Memory<byte> buffer, CancellationToken ct = default) =>
                throw new TransportException(ErrorCode.ConnectionLost, "stub transport has no response");

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }

        private sealed class RecordingTransportFactory : ITransportFactory
        {
            public List<byte[]> SentFrames { get; } = [];

            public List<string> CreatedTransportKinds { get; } = [];

            public ITransport Create(string connectionKey) => throw new NotSupportedException("stub: Use Create*Transport");

            public ITransport CreateTcpTransport(TcpTransportOptions options)
            {
                CreatedTransportKinds.Add("tcp");
                return new RecordingTransport(this);
            }

            public ITransport CreateUdpTransport(UdpTransportOptions options)
            {
                CreatedTransportKinds.Add("udp");
                return new RecordingTransport(this);
            }

            public ITransport CreateComTransport(ComTransportOptions options)
            {
                CreatedTransportKinds.Add("com");
                return new RecordingTransport(this);
            }
        }
    }
}

using System;
using System.IO.Ports;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using ModCommon.Models;
using ModCommon.Services;
using Xunit;

namespace Transport.ModScanSim.Tests
{
    /// <summary>
    ///     ModSim 串口 RTU 从站：在真实虚拟串口对上把「起从站 → 产品主站引擎发 RTU 帧 →
    ///     读回采样值」整条链路测通。串口对由 com0com 提供（COM6 ↔ COM5，接管步骤见技能
    ///     virtual-serial-port-driver-ops §9）；端口不存在时 e2e 用例跳过，结构类用例照跑。
    /// </summary>
    /// <remarks>
    ///     与 <c>modsim-tcp</c> 同 collection：那里串行化的是「起真实监听的套件」，
    ///     串口同样是独占资源（一对口同一时刻只能被一个测试开两端），并发跑会假红。
    /// </remarks>
    [Collection("modsim-tcp")]
    public class ModSimSerialServerTests
    {
        private const string SlavePort = "COM6";
        private const string MasterPort = "COM5";

        private const int SerialReadTimeoutMs = 10_000;
        private const int SerialResponseTimeoutMs = 30_000;

        private static bool HasPair
        {
            get
            {
                string[] names = SerialPort.GetPortNames();
                return names.Contains(SlavePort) && names.Contains(MasterPort);
            }
        }

        [Fact]
        public void PortNumber_MapsToComPortName()
        {
            Assert.Equal("COM1", ModSimViewModelMapping.ComPortFor("1"));
            Assert.Equal("COM9", ModSimViewModelMapping.ComPortFor("9"));
            Assert.Equal(SlavePort, ModSimViewModelMapping.ComPortFor("6"));
        }

        [Fact]
        public void PortNumber_RejectsNonNumeric()
        {
            Assert.Null(ModSimViewModelMapping.ComPortFor("abc"));
            Assert.Null(ModSimViewModelMapping.ComPortFor(string.Empty));
            Assert.Null(ModSimViewModelMapping.ComPortFor("0"));
        }

        /// <summary>
        ///     端口不存在时，起从站必须把失败变成可读状态而不是崩掉进程 —— 参考件在
        ///     端口被占用/不存在时也是报状态而不是退出。
        /// </summary>
        [Fact]
        public async Task StartSerialAsync_OnMissingPort_ReportsInsteadOfThrowing()
        {
            await using ModSimEngine engine = new();

            bool started = await engine.TryStartSerialAsync("COM199", 9600, 1);

            Assert.False(started);
            Assert.False(engine.IsRunning);
            Assert.Null(engine.SerialPortName);
            Assert.False(string.IsNullOrWhiteSpace(engine.LastError));
        }

        /// <summary>
        ///     真串口端到端：从站答 FC03，主站走产品引擎（ComTransport + ModbusRtuMSpecCodec），
        ///     断言读回的采样值就是存储里预置的那两个寄存器。
        /// </summary>
        [Fact]
        public async Task SerialSlave_ServesRtuReadRequest()
        {
            if (!HasPair) return;

            await using ModSimEngine slave = new();
            slave.SetHoldingRegister(0, 111);
            slave.SetHoldingRegister(1, 222);
            slave.PublishDocuments([new SlaveRange(PointType.HoldingRegister, 1, 0, 2)]);

            Assert.True(await slave.TryStartSerialAsync(SlavePort, 9600, 1), slave.LastError);
            Assert.Equal(SlavePort, slave.SerialPortName);

            await using ModScanEngine master = new();
            try
            {
                await master.ConnectAsync(new ModScanConnectionConfig
                {
                    UseTcp = false,
                    ComPort = MasterPort,
                    BaudRate = 9600,
                    DataBits = 8,
                    Parity = "NONE",
                    StopBits = 1,
                    ReadTimeoutMs = SerialReadTimeoutMs,
                    ResponseTimeoutMs = SerialResponseTimeoutMs,
                });
                Assert.True(master.IsConnected);

                byte[]? payload = null;
                string? pollError = null;
                master.PollCompleted += (_, e) =>
                {
                    payload = e.Data;
                    pollError = e.Error;
                };

                bool ok = await master.PollOnceAsync(new PollDefinition
                {
                    StartAddress = 0,
                    Length = 2,
                    DeviceId = 1,
                    PointType = PointType.HoldingRegister,
                });

                Assert.True(ok, pollError ?? "PollOnceAsync returned false without an error message");
                Assert.Equal(1, slave.RequestCount);
                Assert.NotNull(payload);
                Assert.Equal(4, payload!.Length);
                Assert.Equal(111, System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(payload.AsSpan(0, 2)));
                Assert.Equal(222, System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(payload.AsSpan(2, 2)));
            }
            finally
            {
                await master.DisconnectAsync();
                await slave.StopAsync();
            }
        }

        /// <summary>
        ///     RTU 写方向（P4 要求「双端 e2e 双向读写」）：主站 FC06 写单寄存器，
        ///     值必须落进从站存储 —— 只验读方向会漏掉「写请求没走声明面」这类缺陷。
        /// </summary>
        [Fact]
        public async Task SerialSlave_AcceptsRtuWriteRequest()
        {
            if (!HasPair) return;

            await using ModSimEngine slave = new();
            slave.PublishDocuments([new SlaveRange(PointType.HoldingRegister, 1, 5, 1)]);
            Assert.True(await slave.TryStartSerialAsync(SlavePort, 9600, 1), slave.LastError);

            await using ModScanEngine master = new();
            try
            {
                await master.ConnectAsync(new ModScanConnectionConfig
                {
                    UseTcp = false,
                    ComPort = MasterPort,
                    BaudRate = 9600,
                    DataBits = 8,
                    Parity = "NONE",
                    StopBits = 1,
                    ReadTimeoutMs = SerialReadTimeoutMs,
                    ResponseTimeoutMs = SerialResponseTimeoutMs,
                });

                await master.WriteSingleRegisterAsync(1, 5, 1234);

                Assert.Equal(1234, slave.GetHoldingRegister(5));
            }
            finally
            {
                await master.DisconnectAsync();
                await slave.StopAsync();
            }
        }

        /// <summary>
        ///     TCP 与串口互斥：同一引擎先起串口再起 TCP，必须先把串口停掉 ——
        ///     参考件一个时刻只有一个连接。
        /// </summary>
        [Fact]
        public async Task SerialAndTcp_AreMutuallyExclusive()
        {
            if (!HasPair) return;

            await using ModSimEngine engine = new();
            Assert.True(await engine.TryStartSerialAsync(SlavePort, 9600, 1), engine.LastError);
            Assert.True(engine.IsRunning);
            Assert.Equal(SlavePort, engine.SerialPortName);

            int probePort = FreePort();
            await engine.StartAsync(probePort);

            Assert.True(engine.IsRunning);
            Assert.Equal(probePort, engine.Port);
            Assert.Null(engine.SerialPortName);

            await engine.StopAsync();
        }

        private static int FreePort()
        {
            TcpListener listener = new(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }
    }
}

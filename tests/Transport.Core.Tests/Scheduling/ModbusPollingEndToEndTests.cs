using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Transport.Modbus;
using Transport.Modbus.Codec;
using Transport.Modbus.Server;
using Transport.Scheduling;

namespace Transport.Core.Tests.Scheduling
{
    /// <summary>
    ///     E2E：Modbus TCP 端到端定时轮询——真实
    ///     <see cref="ModbusTcpServer"/> + 真实 <see cref="ModbusDevice"/> 经
    ///     <see cref="ScheduledWork.PollDevice"/> 注册到 <see cref="WorkScheduler"/>，
    ///     行为对照 samples 旧 <c>ModScanEngine.StartPolling</c>（周期轮询、异常跳过继续、
    ///     停止后不再轮询）。本文件用系统时钟 + 短真实间隔（50ms clamp 下界），
    ///     与假时钟单测互补：假时钟验证时序语义，本 E2E 验证真 I/O 管道。
    /// </summary>
    [Collection("core-timing")]
    public class ModbusPollingEndToEndTests
    {
        private static int GetFreePort()
        {
            using TcpListener listener = new(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }

        private static async Task WaitForAsync(Func<bool> condition, string message, int timeoutMs = 10_000)
        {
            System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
            while (!condition() && sw.ElapsedMilliseconds < timeoutMs)
            {
                await Task.Delay(10);
            }

            Assert.True(condition(), $"{message} (waited {sw.ElapsedMilliseconds}ms)");
        }

        [Fact]
        public async Task PollDevice_ReadsRegistersPeriodically_UntilStopped()
        {
            DataStore store = new();
            store.WriteHoldingRegisters(0, [111, 222, 333]);
            int port = GetFreePort();
            await using ModbusTcpServer server = new(store, new ModbusTcpServerOptions
            {
                Port = port,
                ListenAddress = IPAddress.Loopback,
            });
            int serverRequests = 0;
            server.RequestReceived += (_, _) => Interlocked.Increment(ref serverRequests);
            await server.StartAsync();

            await using TcpTransport transport = new(
                new TcpTransportOptions { Host = "127.0.0.1", Port = port },
                NullLogger<TcpTransport>.Instance);
            await transport.ConnectAsync();

            ModbusDevice device = new("plc1", "PLC-1", transport, new ModbusTcpMSpecCodec(),
                NullLogger<ModbusDevice>.Instance);
            await device.ConnectAsync();

            AddressDescriptor[] addresses =
            [
                new() { Id = "hr0", Area = "4X", Address = 0, Count = 1, DataType = DataType.UInt16 },
                new() { Id = "hr1", Area = "4X", Address = 1, Count = 1, DataType = DataType.UInt16 },
                new() { Id = "hr2", Area = "4X", Address = 2, Count = 1, DataType = DataType.UInt16 },
            ];

            ReadResult probe = await device.ReadAsync(addresses);
            Assert.True(probe.IsSuccess, $"probe read failed: {probe.Error?.Message}");
            Assert.Equal(3, probe.Values.Count);
            Assert.Equal((ushort)111, (ushort)probe.Values["hr0"].RawValue!);
            Assert.Equal((ushort)333, (ushort)probe.Values["hr2"].RawValue!);

            await using WorkScheduler scheduler = new();
            IScheduledWork poll = ScheduledWork.PollDevice(device, addresses, new IntervalTrigger(50));
            Assert.Equal("poll:plc1", poll.Name); // 缺省名 = "poll:{DeviceId}"
            scheduler.Register(poll);
            scheduler.Start();

            await WaitForAsync(() => Volatile.Read(ref serverRequests) >= 4, "expected >=4 server requests (1 probe + >=3 polls)");

            scheduler.Stop();
            int atStop = Volatile.Read(ref serverRequests);
            await Task.Delay(250);
            Assert.Equal(atStop, Volatile.Read(ref serverRequests));

            await device.DisposeAsync();
        }

        [Fact]
        public async Task PollDevice_ServerDown_FailureSkipped_LoopSurvives_AndRecovers()
        {
            DataStore store = new();
            store.WriteHoldingRegisters(0, [7]);
            int port = GetFreePort();

            await using TcpTransport transport = new(
                new TcpTransportOptions
                {
                    Host = "127.0.0.1",
                    Port = port,
                    ConnectTimeoutMs = 2000,
                    ReadTimeoutMs = 500,
                },
                NullLogger<TcpTransport>.Instance);

            ModbusDevice device = new("plc2", "PLC-2", transport, new ModbusTcpMSpecCodec(),
                NullLogger<ModbusDevice>.Instance);

            int polls = 0;
            AddressDescriptor[] addresses =
            [
                new() { Id = "hr0", Area = "4X", Address = 0, Count = 1, DataType = DataType.UInt16 },
            ];

            await using WorkScheduler scheduler = new();
            scheduler.Register(new ScheduledWork("poll:plc2", async ct =>
            {
                Interlocked.Increment(ref polls);
                await device.ReadAsync(addresses, ct);
            }, new IntervalTrigger(50)));
            scheduler.Start();

            await WaitForAsync(() => Volatile.Read(ref polls) >= 2, "loop survives failures");
            Assert.Contains("poll:plc2", scheduler.WorkNames); // 任务仍在注册表（skip 策略）

            await using ModbusTcpServer server = new(store, new ModbusTcpServerOptions
            {
                Port = port,
                ListenAddress = IPAddress.Loopback,
            });
            int serverRequests = 0;
            server.RequestReceived += (_, _) => Interlocked.Increment(ref serverRequests);
            await server.StartAsync();
            await transport.ConnectAsync();

            await WaitForAsync(() => Volatile.Read(ref serverRequests) >= 2, "polling recovers after server up");

            scheduler.Stop();
            await device.DisposeAsync();
        }
    }
}

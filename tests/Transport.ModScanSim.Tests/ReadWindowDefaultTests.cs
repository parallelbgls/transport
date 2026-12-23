using System.Diagnostics;
using ModCommon.Models;
using ModCommon.Services;
using Transport;
using Transport.Modbus.Codec;

namespace Transport.ModScanSim.Tests
{
    /// <summary>
    ///     读窗口默认值对齐参考件：真机取证
    ///     实测 TCP 应答延迟
    ///     5000 / 8000 ms 时下一帧分别在 5005.9–5011.4 / 8005.8–8013.6 ms 才发出（应答到达后 6–14 ms），
    ///     参考件**没有读上界**；`Slave Response Timeout` 只判应答有效性，不中止等待。
    ///     <para>
    ///         复刻侧默认改为无读上界（<see cref="Timeout.Infinite" />），仍保留显式有限
    ///         <see cref="ModScanConnectionConfig.ReadTimeoutMs" /> 的能力（测试/其它调用方按需限制）。
    ///     </para>
    /// </summary>
    public class ReadWindowDefaultTests
    {
        [Fact]
        public void DefaultConfig_HasNoReadUpperBound()
        {
            ModScanConnectionConfig config = new();

            Assert.Equal(Timeout.Infinite, ModScanConnectionConfig.DefaultReadTimeoutMs);
            Assert.Equal(Timeout.Infinite, config.ReadTimeoutMs);

            Assert.Equal(2000, config.ResponseTimeoutMs);

            Assert.Equal(Timeout.Infinite, ModScanEngine.BuildTcpOptions(config).ReadTimeoutMs);
            Assert.Equal(Timeout.Infinite, ModScanEngine.BuildSerialOptions(
                new ModScanConnectionConfig { UseTcp = false }).ReadTimeoutMs);
        }

        [Fact]
        public async Task DefaultConfig_LateResponseBeyond3000Ms_IsNotCutByAnyReadUpperBound_AndIsJudgedByTheValidityThreshold()
        {
            ReadWindowTransport transport = new() { ResponseDelayMs = 3100 };
            ModScanEngine engine = new(transportFactory: cfg => (transport.Attach(cfg), new ModbusTcpMSpecCodec()));
            await engine.ConnectAsync(new ModScanConnectionConfig { UseTcp = true, ResponseTimeoutMs = 100 });

            List<PollResultEventArgs> results = [];
            engine.PollCompleted += (_, e) => results.Add(e);

            bool ok = await engine.PollOnceAsync(Poll());

            Assert.False(ok);
            Assert.Equal(1, engine.PollCount);
            Assert.Equal(0, engine.ValidResponses);
            Assert.Equal(1, transport.SendCount);
            Assert.Single(results);
            Assert.Equal(ModScanEngine.TimeoutMessage, results[0].Error);
            Assert.Equal(1, transport.ReceiveCompletedCount);

            await engine.DisposeAsync();
        }

        [Fact]
        public async Task ExplicitFiniteReadTimeout_StillAbortsAtThatValue()
        {
            ReadWindowTransport transport = new() { ResponseDelayMs = 800 };
            ModScanEngine engine = new(transportFactory: cfg => (transport.Attach(cfg), new ModbusTcpMSpecCodec()));
            await engine.ConnectAsync(new ModScanConnectionConfig
            {
                UseTcp = true,
                ReadTimeoutMs = 120,
                ResponseTimeoutMs = 5000,
            });

            List<PollResultEventArgs> results = [];
            engine.PollCompleted += (_, e) => results.Add(e);

            Stopwatch watch = Stopwatch.StartNew();
            bool ok = await engine.PollOnceAsync(Poll());
            watch.Stop();

            Assert.False(ok);
            Assert.Equal(1, engine.PollCount);
            Assert.Equal(0, engine.ValidResponses);
            Assert.Equal(1, transport.SendCount);
            Assert.Single(results);
            Assert.Contains("timed out", results[0].Error);
            Assert.InRange(watch.ElapsedMilliseconds, 60, 500);

            await engine.DisposeAsync();
        }

        private static PollDefinition Poll() => new()
        {
            StartAddress = 0,
            Length = 2,
            DeviceId = 1,
            PointType = PointType.HoldingRegister,
            IntervalMs = 1000,
        };

        private sealed class ReadWindowTransport : ITransport
        {
            private ModScanConnectionConfig? _config;
            private byte[]? _lastRequest;

            public int ResponseDelayMs { get; set; }
            public int SendCount { get; private set; }
            public int ReceiveCompletedCount { get; private set; }
            public bool IsConnected { get; private set; }
            public string ConnectionToken => "read-window";
            public int ReceiveCapacity => 512;

            public ReadWindowTransport Attach(ModScanConnectionConfig config)
            {
                _config = config;
                return this;
            }

            public Task ConnectAsync(CancellationToken ct = default)
            {
                IsConnected = true;
                return Task.CompletedTask;
            }

            public Task DisconnectAsync(CancellationToken ct = default)
            {
                IsConnected = false;
                return Task.CompletedTask;
            }

            public Task SendAsync(byte[] data, CancellationToken ct = default)
            {
                SendCount++;
                _lastRequest = data;
                return Task.CompletedTask;
            }

            public async ValueTask<int> ReceiveAsync(Memory<byte> buffer, CancellationToken ct = default)
            {
                int readTimeoutMs = _config?.ReadTimeoutMs ?? Timeout.Infinite;
                using CancellationTokenSource window = CancellationTokenSource.CreateLinkedTokenSource(ct);
                if (readTimeoutMs > 0)
                {
                    window.CancelAfter(readTimeoutMs);
                }

                try
                {
                    if (ResponseDelayMs > 0)
                    {
                        await Task.Delay(ResponseDelayMs, window.Token);
                    }
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    throw new TransportException(ErrorCode.Timeout, "Read on read-window timed out");
                }

                ReceiveCompletedCount++;

                byte[] request = _lastRequest ?? [];
                byte[] response = new byte[13];
                if (request.Length >= 2)
                {
                    response[0] = request[0];
                    response[1] = request[1];
                    response[5] = 0x07;
                    response[6] = 0x01;
                    response[7] = 0x03;
                    response[8] = 0x04;
                    response[9] = 0x00;
                    response[10] = 0x01;
                    response[11] = 0x00;
                    response[12] = 0x02;
                }

                int count = Math.Min(response.Length, buffer.Length);
                response.AsMemory(0, count).CopyTo(buffer);
                return count;
            }

            public ValueTask DisposeAsync()
            {
                IsConnected = false;
                return ValueTask.CompletedTask;
            }
        }
    }
}

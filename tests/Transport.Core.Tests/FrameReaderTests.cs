using System.Text;
using Xunit;

namespace Transport.Core.Tests
{
    /// <summary>
    ///     <see cref="FrameReader" />：长度驱动成帧接收循环。
    ///
    ///     对标上游 <c>MessageCodecBase.processIncomingData()</c>（L128-212，22 个 codec 共用）：
    ///       ① 不足最小帧头 → 等          ② 读帧头                ③ 三态算整帧长
    ///       ④ 不可能的长度 → 失步处理    ⑤ 超容量 → 失步处理      ⑥ 读满整帧
    ///       ⑦ 交付精确长度的 owned byte[]
    ///
    ///     与上游的结构差异（有意，已论证）：上游有 peek + ringBuffer 基础设施；
    ///     Transport 用 <c>ReadExactAsync</c>——长度字段总在帧头，帧头就是下一次
    ///     读取的起点，故"读满帧头 → 算总长 → 读满剩余"无需 peek 即可完成成帧。
    ///
    ///     契约（本文件锁定）：
    ///      1. **绝不消费半帧**（上游 L188 "never consume a partial frame"）
    ///      2. NeedMoreData → 增量读 1 字节重试，受 <c>ReceiveCapacity</c> 约束（防无限增长）
    ///      3. 声明长度 &gt; ReceiveCapacity → 畸形（上游：装不下的长度不值得等）
    ///      4. 声明长度 &lt; MinimumHeaderSize → 畸形（上游 L153：消费零字节 = 活锁）
    ///      5. 双模式（Throw / Resynchronize 两种选定形态）：Throw（默认）抛 <see cref="TransportException" /> 含前导 hex；
    ///         Resynchronize 按 <c>ResyncMagicBytes</c> 扫描跳转（有 magic）或逐字节丢（无 magic）
    ///      6. magic 扫描须防上游警示的伪长度陷阱（"03 00 00 00" 逐字节丢会落到 "00 00 03 00"
    ///         读出长度 768 而永久等待），且**保留末尾 magic.Length-1 字节**（magic 可能跨界）
    ///      7. 消息型传输（UDP）：整报读入本地缓冲再切帧；一报多帧时 leftover 留给下一次调用
    ///      8. 返回的 byte[] 是**精确长度的 owned 副本**（Device 层 DataValue.RawValue 保留引用，
    ///         池化缓冲会 use-after-return；精确 new byte[] 最简单最安全）
    /// </summary>
    public class FrameReaderTests
    {
        private sealed class FakeStreamTransport : ITransport
        {
            private readonly Queue<byte> _pending = new();

            public FakeStreamTransport(int receiveCapacity = 8192) => ReceiveCapacityValue = receiveCapacity;

            public int ReceiveCapacityValue { get; }

            /// <summary>ReadExactAsync 调用次数（验证增量读取行为）。</summary>
            public int ReadExactCalls { get; private set; }

            public void Feed(params byte[] bytes)
            {
                foreach (byte b in bytes)
                {
                    _pending.Enqueue(b);
                }
            }

            public void FeedFrame(byte[] frame) => Feed(frame);

            public int Pending => _pending.Count;

            public int ReceiveCapacity => ReceiveCapacityValue;
            public string ConnectionToken => "fake://stream";
            public bool IsConnected => true;
            public Task ConnectAsync(CancellationToken ct = default) => Task.CompletedTask;
            public Task DisconnectAsync(CancellationToken ct = default) => Task.CompletedTask;

            public Task SendAsync(byte[] data, CancellationToken ct = default) => Task.CompletedTask;

            private Task<byte[]> ReceiveAllAsync(CancellationToken ct = default) =>
                Task.FromResult(Array.Empty<byte>());

            /// <summary>机械平移：旧 <c>ReceiveAsync(ct)</c> 的响应注入语义在 <c>ReceiveAllAsync</c> 原样保留，本包装 = 旧接口 DIM 桥（copy + min 截断）。</summary>
            public async ValueTask<int> ReceiveAsync(Memory<byte> buffer, CancellationToken ct = default)
            {
                byte[] response = await ReceiveAllAsync(ct);
                int count = Math.Min(response.Length, buffer.Length);
                response.AsMemory(0, count).CopyTo(buffer);
                return count;
            }

            public ValueTask<int> ReadExactAsync(Memory<byte> buffer, int count, CancellationToken ct = default)
            {
                ReadExactCalls++;
                if (count == 0)
                {
                    return ValueTask.FromResult(0);
                }

                if (_pending.Count < count)
                {
                    throw new TransportException(ErrorCode.ConnectionLost,
                        $"EOF: wanted {count}, have {_pending.Count}");
                }

                for (int i = 0; i < count; i++)
                {
                    buffer.Span[i] = _pending.Dequeue();
                }

                return ValueTask.FromResult(count);
            }

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }

        private sealed class FakeDatagramTransport : ITransport
        {
            private readonly Queue<byte[]> _datagrams = new();

            public FakeDatagramTransport(int receiveCapacity = 65507) => ReceiveCapacityValue = receiveCapacity;

            public int ReceiveCapacityValue { get; }

            public void FeedDatagram(params byte[] datagram) => _datagrams.Enqueue(datagram);

            public int ReceiveCapacity => ReceiveCapacityValue;
            public string ConnectionToken => "fake://datagram";

            /// <summary>类实现优先于 DIM —— 消息型传输覆写为 true。</summary>
            public bool IsMessageOriented => true;

            /// <summary>ReceiveAsync(Memory) 调用次数（验证"等下一报"行为）。</summary>
            public int ReadOnceCalls { get; private set; }
            public bool IsConnected => true;
            public Task ConnectAsync(CancellationToken ct = default) => Task.CompletedTask;
            public Task DisconnectAsync(CancellationToken ct = default) => Task.CompletedTask;

            public Task SendAsync(byte[] data, CancellationToken ct = default) => Task.CompletedTask;

            public ValueTask<int> ReceiveAsync(Memory<byte> buffer, CancellationToken ct = default)
            {
                ReadOnceCalls++;
                if (_datagrams.Count == 0)
                {
                    throw new TransportException(ErrorCode.ConnectionLost, "no datagram");
                }

                byte[] datagram = _datagrams.Dequeue();
                if (datagram.Length > buffer.Length)
                {
                    throw new TransportException(ErrorCode.InvalidFrame, "datagram exceeds buffer");
                }

                datagram.CopyTo(buffer);
                return ValueTask.FromResult(datagram.Length);
            }

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }

        private sealed class MagicLengthCodec : IProtocolCodec
        {
            public string ProtocolName => "MagicLength";
            public int MinimumHeaderSize => 4;
            public byte[]? ResyncMagicBytes => [0xAA, 0x55];

            public int GetFrameLength(ReadOnlySpan<byte> buffer, int availableBytes)
            {
                if (availableBytes < 4)
                {
                    return FrameFraming.NeedMoreData;
                }

                if (buffer[0] != 0xAA || buffer[1] != 0x55)
                {
                    return FrameFraming.Desynchronized;
                }

                int declared = (buffer[2] << 8) | buffer[3];
                int total = 2 + declared;
                return total < 4 ? FrameFraming.Desynchronized : total;
            }

            public byte[] Encode(ProtocolRequest request) => [];
            public ProtocolResponse Decode(byte[] data) => new() { IsSuccess = true, Data = data };
            public FrameCheckResult CheckFrame(byte[] buffer, int offset, int length) =>
                FrameCheckResult.Complete;
        }

        private sealed class DelimitedCodec : IProtocolCodec
        {
            public string ProtocolName => "Delimited";
            public int MinimumHeaderSize => 2;
            public byte[]? ResyncMagicBytes => [(byte)'#', (byte)'#'];

            public int GetFrameLength(ReadOnlySpan<byte> buffer, int availableBytes)
            {
                if (availableBytes < 2)
                {
                    return FrameFraming.NeedMoreData;
                }

                if (buffer[0] != (byte)'#' || buffer[1] != (byte)'#')
                {
                    return FrameFraming.Desynchronized;
                }

                ReadOnlySpan<byte> data = buffer.Slice(0, availableBytes);
                for (int i = 0; i + 2 <= availableBytes; i++)
                {
                    if (data[i] == (byte)'\r' && data[i + 1] == (byte)'\n')
                    {
                        return i + 2;
                    }
                }

                return FrameFraming.NeedMoreData;
            }

            public byte[] Encode(ProtocolRequest request) => [];
            public ProtocolResponse Decode(byte[] data) => new() { IsSuccess = true, Data = data };
            public FrameCheckResult CheckFrame(byte[] buffer, int offset, int length) =>
                FrameCheckResult.Complete;
        }

        private static byte[] BuildFrame(params byte[] payload)
        {
            int total = 4 + payload.Length;
            byte[] frame = new byte[total];
            frame[0] = 0xAA;
            frame[1] = 0x55;
            frame[2] = (byte)((total - 2) >> 8);
            frame[3] = (byte)((total - 2) & 0xFF);
            payload.CopyTo(frame, 4);
            return frame;
        }


        [Fact]
        public async Task ReadFrame_LengthFieldProtocol_ReturnsExactFrame()
        {
            FakeStreamTransport transport = new();
            byte[] frame = BuildFrame(0x11, 0x22, 0x33);
            transport.Feed(frame);
            FrameReader reader = new(transport, new MagicLengthCodec());

            byte[] result = await reader.ReadFrameAsync();

            Assert.Equal(frame, result);
            Assert.Equal(0, transport.Pending);
        }

        [Fact]
        public async Task ReadFrame_TwoConsecutiveFrames_ReturnsThemSeparately()
        {
            FakeStreamTransport transport = new();
            byte[] frame1 = BuildFrame(0x01);
            byte[] frame2 = BuildFrame(0x02, 0x03);
            transport.Feed(frame1);
            transport.Feed(frame2);
            FrameReader reader = new(transport, new MagicLengthCodec());

            Assert.Equal(frame1, await reader.ReadFrameAsync());
            Assert.Equal(frame2, await reader.ReadFrameAsync());
        }

        [Fact]
        public async Task ReadFrame_ReturnedArrayIsOwnedExactCopy()
        {
            FakeStreamTransport transport = new();
            byte[] frame1 = BuildFrame(0x77);
            byte[] frame2 = BuildFrame(0x88);
            transport.Feed(frame1);
            transport.Feed(frame2);
            FrameReader reader = new(transport, new MagicLengthCodec());

            byte[] first = await reader.ReadFrameAsync();
            byte[] second = await reader.ReadFrameAsync();

            Assert.NotSame(first, second);
            Assert.Equal(frame1, first);
            Assert.Equal(frame2, second);
            Assert.Equal(5, first.Length);
            Assert.Equal(0x77, first[4]);
        }


        [Fact]
        public async Task ReadFrame_DelimiterProtocol_GrowsIncrementallyUntilDelimiter()
        {
            FakeStreamTransport transport = new();
            byte[] frame = Encoding.ASCII.GetBytes("##ST=32;CN=2011\r\n");
            transport.Feed(frame);
            FrameReader reader = new(transport, new DelimitedCodec());

            byte[] result = await reader.ReadFrameAsync();

            Assert.Equal(frame, result);
            Assert.True(transport.ReadExactCalls > 2,
                $"分隔符协议应增量读取，实际 ReadExactCalls={transport.ReadExactCalls}");
        }

        [Fact]
        public async Task ReadFrame_DelimiterNeverArrives_StopsAtCapacity_Throws()
        {
            FakeStreamTransport transport = new(receiveCapacity: 64);
            byte[] garbage = new byte[200];
            garbage[0] = (byte)'#';
            garbage[1] = (byte)'#';
            transport.Feed(garbage);
            FrameReader reader = new(transport, new DelimitedCodec());

            TransportException ex = await Assert.ThrowsAsync<TransportException>(
                () => reader.ReadFrameAsync().AsTask());

            Assert.Equal(ErrorCode.FrameTooLarge, ex.ErrorCode);
        }


        [Fact]
        public async Task ReadFrame_BadMagic_DefaultMode_ThrowsWithHexDiagnostics()
        {
            FakeStreamTransport transport = new();
            transport.Feed(0xDE, 0xAD, 0x00, 0x08, 0x01, 0x02, 0x03, 0x04);
            FrameReader reader = new(transport, new MagicLengthCodec());

            TransportException ex = await Assert.ThrowsAsync<TransportException>(
                () => reader.ReadFrameAsync().AsTask());

            Assert.Equal(ErrorCode.InvalidFrame, ex.ErrorCode);
            Assert.Contains("DE", ex.Message, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public async Task ReadFrame_DeclaredLengthExceedsCapacity_Throws()
        {
            FakeStreamTransport transport = new(receiveCapacity: 64);
            transport.Feed(0xAA, 0x55, 0xFF, 0xFF);
            FrameReader reader = new(transport, new MagicLengthCodec());

            TransportException ex = await Assert.ThrowsAsync<TransportException>(
                () => reader.ReadFrameAsync().AsTask());

            Assert.Equal(ErrorCode.FrameTooLarge, ex.ErrorCode);
        }

        [Fact]
        public async Task ReadFrame_ImpossibleLength_BelowMinimumHeader_Throws()
        {
            FakeStreamTransport transport = new();
            transport.Feed(0xAA, 0x55, 0x00, 0x01);
            FrameReader reader = new(transport, new MagicLengthCodec());

            TransportException ex = await Assert.ThrowsAsync<TransportException>(
                () => reader.ReadFrameAsync().AsTask());

            Assert.Equal(ErrorCode.InvalidFrame, ex.ErrorCode);
        }

        [Fact]
        public async Task ReadFrame_EofBeforeFrameComplete_PropagatesConnectionLost()
        {
            FakeStreamTransport transport = new();
            byte[] frame = BuildFrame(0x01, 0x02, 0x03);
            transport.Feed(frame.AsSpan(0, 5).ToArray());
            FrameReader reader = new(transport, new MagicLengthCodec());

            TransportException ex = await Assert.ThrowsAsync<TransportException>(
                () => reader.ReadFrameAsync().AsTask());

            Assert.Equal(ErrorCode.ConnectionLost, ex.ErrorCode);
        }


        [Fact]
        public async Task ReadFrame_ResyncMode_ByteWise_SkipsGarbageAndFrames()
        {
            FakeStreamTransport transport = new();
            byte[] frame = BuildFrame(0x42);
            transport.Feed(0x01, 0x02, 0x03);
            transport.Feed(frame);
            FrameReader reader = new(transport, new MagicLengthCodec(), FramingFailureMode.Resynchronize);

            byte[] result = await reader.ReadFrameAsync();

            Assert.Equal(frame, result);
        }

        [Fact]
        public async Task ReadFrame_ResyncMode_MagicScan_AvoidsFalseLengthTrap()
        {
            FakeStreamTransport transport = new();
            byte[] frame = BuildFrame(0x99);
            transport.Feed(0xAA, 0x55, 0x00, 0x00);
            transport.Feed(frame);
            FrameReader reader = new(transport, new MagicLengthCodec(), FramingFailureMode.Resynchronize);

            byte[] result = await reader.ReadFrameAsync();

            Assert.Equal(frame, result);
        }

        [Fact]
        public async Task ReadFrame_ResyncMode_MagicStraddlingReadBoundary_IsNotLost()
        {
            FakeStreamTransport transport = new();
            byte[] frame = BuildFrame(0x5A);
            transport.Feed(0x01);
            transport.Feed(frame);
            FrameReader reader = new(transport, new MagicLengthCodec(), FramingFailureMode.Resynchronize);

            byte[] result = await reader.ReadFrameAsync();

            Assert.Equal(frame, result);
        }

        [Fact]
        public async Task ReadFrame_ResyncMode_CapacityExceeded_SkipsAndFindsNextFrame()
        {
            FakeStreamTransport transport = new(receiveCapacity: 64);
            byte[] frame = BuildFrame(0x42);
            transport.Feed(0xAA, 0x55, 0xFF, 0xFF);
            transport.Feed(frame);
            FrameReader reader = new(transport, new MagicLengthCodec(), FramingFailureMode.Resynchronize);

            byte[] result = await reader.ReadFrameAsync();

            Assert.Equal(frame, result);
        }

        [Fact]
        public async Task ReadFrame_ResyncMode_AlwaysMakesProgress_NoLivelock()
        {
            FakeStreamTransport transport = new(receiveCapacity: 64);
            byte[] garbage = new byte[100];
            Array.Fill(garbage, (byte)0x01);
            transport.Feed(garbage);
            FrameReader reader = new(transport, new MagicLengthCodec(), FramingFailureMode.Resynchronize);

            TransportException ex = await Assert.ThrowsAsync<TransportException>(
                () => reader.ReadFrameAsync().AsTask());

            Assert.Equal(ErrorCode.ConnectionLost, ex.ErrorCode);
            Assert.Equal(0, transport.Pending);
        }


        [Fact]
        public async Task ReadFrame_DatagramTransport_OneFramePerDatagram()
        {
            FakeDatagramTransport transport = new();
            byte[] frame = BuildFrame(0x01, 0x02);
            transport.FeedDatagram(frame);
            FrameReader reader = new(transport, new MagicLengthCodec());

            Assert.Equal(frame, await reader.ReadFrameAsync());
        }

        [Fact]
        public async Task ReadFrame_DatagramTransport_TwoFramesInOneDatagram_SplitAcrossCalls()
        {
            FakeDatagramTransport transport = new();
            byte[] frame1 = BuildFrame(0x01);
            byte[] frame2 = BuildFrame(0x02);
            byte[] combined = new byte[frame1.Length + frame2.Length];
            frame1.CopyTo(combined, 0);
            frame2.CopyTo(combined, frame1.Length);
            transport.FeedDatagram(combined);
            FrameReader reader = new(transport, new MagicLengthCodec());

            Assert.Equal(frame1, await reader.ReadFrameAsync());
            Assert.Equal(frame2, await reader.ReadFrameAsync());
        }

        [Fact]
        public async Task ReadFrame_DatagramTransport_PartialHeaderAcrossDatagrams_CompletesFrame()
        {
            FakeDatagramTransport transport = new();
            byte[] frame = BuildFrame(0x07);
            transport.FeedDatagram(frame[0]);
            transport.FeedDatagram(frame.AsSpan(1).ToArray());
            FrameReader reader = new(transport, new MagicLengthCodec());

            byte[] result = await reader.ReadFrameAsync();

            Assert.Equal(frame, result);
            Assert.Equal(2, transport.ReadOnceCalls);
        }


        [Fact]
        public void IsMessageOriented_DimDefault_IsFalse()
        {
            ITransport stream = new FakeStreamTransport();
            Assert.False(stream.IsMessageOriented);

            ITransport datagram = new FakeDatagramTransport();
            Assert.True(datagram.IsMessageOriented);
        }

        [Fact]
        public async Task IsMessageOriented_UdpTransport_IsTrue()
        {
            await using UdpTransport udp = new(
                new UdpTransportOptions(), Microsoft.Extensions.Logging.Abstractions.NullLogger<UdpTransport>.Instance);
            Assert.True(((ITransport)udp).IsMessageOriented);

            await using TcpTransport tcp = new(
                new TcpTransportOptions(), Microsoft.Extensions.Logging.Abstractions.NullLogger<TcpTransport>.Instance);
            Assert.False(((ITransport)tcp).IsMessageOriented);
        }
    }
}

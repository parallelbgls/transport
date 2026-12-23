using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Transport.Configuration;
using Xunit;

namespace Transport.Core.Tests
{
    /// <summary>
    ///     <c>ReadExactAsync</c>：精确读满 N 字节的传输原语。
    ///
    ///     为什么需要它：上游成帧的最后一步是 <c>transport.read(totalMessageSize)</c>
    ///     （<c>MessageCodecBase</c> L196、上游 transport 实例 L356）——
    ///     一旦长度算出，就必须**读满那么多字节**才能消费。Transport 现有的
    ///     <c>ReceiveAsync</c> 家族全部是"尽力聚合"语义（TCP/COM 靠 50ms inter-byte 超时，
    ///     UDP 数据报即帧），没有任何一个能保证读满指定字节数。
    ///
    ///     契约（本文件锁定）：
    ///      1. <c>count == 0</c> → 立即返回，不触碰连接（上游 <c>read(0)</c> 会消费零字节导致活锁，
    ///         故容量/长度下界防护必须在调用方；本原语对 0 的处理是 no-op）。
    ///      2. 对端分多段发送 → 循环读满，返回 <c>count</c>；**不得**因单段短于 count 就提前返回。
    ///      3. 对端提前关闭（EOF 时仍未读满）→ 抛 <see cref="TransportException" />，
    ///         错误码 <see cref="ErrorCode.ConnectionLost" />（沿用现有 EOF 语义）。
    ///      4. 超时（对端不再发数据）→ 抛 <see cref="TransportException" />，
    ///         错误码 <see cref="ErrorCode.Timeout" />；**超时归传输层配置，帧边界归 codec**
    ///         —— 上游 <c>TcpTransportInstance</c> L100-104 明确
    ///         "Read timeouts are enforced at the protocol/driver layer, not by the transport"，
    ///         这里的超时是"等够 N 字节的上限"，不参与帧边界判定。
    ///      5. 缓冲可以长于 count（池化缓冲切片形态）：只写满 [0, count)，不越界。
    /// </summary>
    public class ReadExactAsyncTests
    {

        [Fact]
        public async Task ReadExact_ZeroCount_ReturnsImmediatelyWithoutConnecting()
        {
            await using TcpTransport transport = new(
                new TcpTransportOptions { Host = "127.0.0.1", Port = 1 }, // 永不监听的端口
                NullLogger<TcpTransport>.Instance);

            byte[] buffer = new byte[8];

            int read = await transport.ReadExactAsync(buffer, 0);

            Assert.Equal(0, read);
        }


        [Fact]
        public async Task ReadExact_ChunkedArrival_ReadsUntilCountReached()
        {
            TcpListener listener = new(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;

            try
            {
                Task server = SendInChunksAsync(listener, [[0xAA], [0xBB], [0xCC], [0xDD]], delayMs: 5);
                await using TcpTransport transport = await ConnectAsync(port);

                byte[] buffer = new byte[4];
                int read = await transport.ReadExactAsync(buffer, 4);
                await server;

                Assert.Equal(4, read);
                Assert.Equal([0xAA, 0xBB, 0xCC, 0xDD], buffer);
            }
            finally
            {
                listener.Stop();
            }
        }

        [Fact]
        public async Task ReadExact_SingleSegmentLargerThanCount_ReadsOnlyCount()
        {
            TcpListener listener = new(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;

            try
            {
                Task server = SendAsync(listener, [0x11, 0x22, 0x33, 0x44, 0x55, 0x66, 0x77, 0x88]);
                await using TcpTransport transport = await ConnectAsync(port);

                byte[] buffer = new byte[3];
                int read = await transport.ReadExactAsync(buffer, 3);

                Assert.Equal(3, read);
                Assert.Equal([0x11, 0x22, 0x33], buffer);

                byte[] rest = new byte[5];
                int restRead = await transport.ReadExactAsync(rest, 5);
                await server;

                Assert.Equal(5, restRead);
                Assert.Equal([0x44, 0x55, 0x66, 0x77, 0x88], rest);
            }
            finally
            {
                listener.Stop();
            }
        }


        [Fact]
        public async Task ReadExact_RemoteClosesBeforeCount_ThrowsConnectionLost()
        {
            TcpListener listener = new(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;

            try
            {
                Task server = SendThenCloseAsync(listener, [0x01, 0x02]);
                await using TcpTransport transport = await ConnectAsync(port);

                byte[] buffer = new byte[8];

                TransportException ex = await Assert.ThrowsAsync<TransportException>(
                    () => transport.ReadExactAsync(buffer, 8).AsTask());

                Assert.Equal(ErrorCode.ConnectionLost, ex.ErrorCode);
                await server;
            }
            finally
            {
                listener.Stop();
            }
        }


        [Fact]
        public async Task ReadExact_RemoteStallsBeforeCount_ThrowsTimeout()
        {
            TcpListener listener = new(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;

            try
            {
                Task server = SendAndHoldAsync(listener, [0x01, 0x02], holdMs: 5000);
                await using TcpTransport transport = await ConnectAsync(
                    port, readTimeoutMs: 200);

                byte[] buffer = new byte[8];

                TransportException ex = await Assert.ThrowsAsync<TransportException>(
                    () => transport.ReadExactAsync(buffer, 8).AsTask());

                Assert.Equal(ErrorCode.Timeout, ex.ErrorCode);
            }
            finally
            {
                listener.Stop();
            }
        }


        [Fact]
        public async Task ReadExact_BufferLargerThanCount_DoesNotWriteBeyondCount()
        {
            TcpListener listener = new(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;

            try
            {
                Task server = SendAsync(listener, [0xAA, 0xBB, 0xCC]);
                await using TcpTransport transport = await ConnectAsync(port);

                byte[] pooled = new byte[64];
                Array.Fill(pooled, (byte)0xEE);

                int read = await transport.ReadExactAsync(pooled, 3);
                await server;

                Assert.Equal(3, read);
                Assert.Equal(0xAA, pooled[0]);
                Assert.Equal(0xBB, pooled[1]);
                Assert.Equal(0xCC, pooled[2]);
                for (int i = 3; i < pooled.Length; i++)
                {
                    Assert.True(pooled[i] == 0xEE, $"pooled[{i}] 被越界写为 0x{pooled[i]:X2}");
                }
            }
            finally
            {
                listener.Stop();
            }
        }


        [Fact]
        public async Task ReadExact_ComTransport_ChunkedArrival_ReadsUntilCountReached()
        {
            using FakeSerialPortContext port = new(
                new MemoryStream(new byte[] { 0x01, 0x02, 0x03, 0x04, 0x05 }));
            using ComTransport transport = new(port, NullLogger<ComTransport>.Instance);

            byte[] buffer = new byte[5];
            int read = await transport.ReadExactAsync(buffer, 5);

            Assert.Equal(5, read);
            Assert.Equal([0x01, 0x02, 0x03, 0x04, 0x05], buffer);
        }


        [Fact]
        public async Task ReadExact_Udp_DatagramExactlyCount_ReturnsCount()
        {
            (UdpTransport client, UdpClient peer) = await CreateUdpPairAsync();
            try
            {
                byte[] datagram = [0x11, 0x22, 0x33, 0x44];
                Task server = SendDatagramAfterProbeAsync(peer, client, datagram);

                byte[] buffer = new byte[4];
                int read = await client.ReadExactAsync(buffer, 4);
                await server;

                Assert.Equal(4, read);
                Assert.Equal(datagram, buffer);
            }
            finally
            {
                await client.DisposeAsync();
                peer.Dispose();
            }
        }

        [Fact]
        public async Task ReadExact_Udp_DatagramLongerThanCount_ThrowsInvalidFrame()
        {
            (UdpTransport client, UdpClient peer) = await CreateUdpPairAsync();
            try
            {
                Task server = SendDatagramAfterProbeAsync(peer, client, [0xAA, 0xBB, 0xCC, 0xDD, 0xEE, 0xFF]);

                byte[] buffer = new byte[3];

                TransportException ex = await Assert.ThrowsAsync<TransportException>(
                    () => client.ReadExactAsync(buffer, 3).AsTask());

                Assert.Equal(ErrorCode.InvalidFrame, ex.ErrorCode);
                await server;
            }
            finally
            {
                await client.DisposeAsync();
                peer.Dispose();
            }
        }

        [Fact]
        public async Task ReadExact_Udp_BufferAtCapacity_AcceptsLargestDatagram()
        {
            (UdpTransport client, UdpClient peer) = await CreateUdpPairAsync();
            try
            {
                byte[] datagram = new byte[4096];
                for (int i = 0; i < datagram.Length; i++)
                {
                    datagram[i] = (byte)(i & 0xFF);
                }

                Task server = SendDatagramAfterProbeAsync(peer, client, datagram);

                byte[] buffer = new byte[client.ReceiveCapacity];
                int read = await client.ReadExactAsync(buffer, 4096);
                await server;

                Assert.Equal(4096, read);
                Assert.Equal(datagram, buffer.AsSpan(0, 4096).ToArray());
            }
            finally
            {
                await client.DisposeAsync();
                peer.Dispose();
            }
        }

        [Fact]
        public async Task ReadExact_Udp_DatagramShorterThanCount_ThrowsInvalidFrame()
        {
            (UdpTransport client, UdpClient peer) = await CreateUdpPairAsync();
            try
            {
                Task server = SendDatagramAfterProbeAsync(peer, client, [0x01, 0x02]);

                byte[] buffer = new byte[8];

                TransportException ex = await Assert.ThrowsAsync<TransportException>(
                    () => client.ReadExactAsync(buffer, 8).AsTask());

                Assert.Equal(ErrorCode.InvalidFrame, ex.ErrorCode);
                await server;
            }
            finally
            {
                await client.DisposeAsync();
                peer.Dispose();
            }
        }

        [Fact]
        public async Task ReadExact_Udp_TwoDatagrams_AreNotStitchedTogether()
        {
            (UdpTransport client, UdpClient peer) = await CreateUdpPairAsync();
            try
            {
                Task server = SendTwoDatagramsAfterProbeAsync(peer, client, [0x01, 0x02, 0x03], [0x04, 0x05, 0x06]);

                byte[] buffer = new byte[6];

                TransportException ex = await Assert.ThrowsAsync<TransportException>(
                    () => client.ReadExactAsync(buffer, 6).AsTask());

                Assert.Equal(ErrorCode.InvalidFrame, ex.ErrorCode);
                Assert.NotEqual([0x01, 0x02, 0x03, 0x04, 0x05, 0x06], buffer);
                await server;
            }
            finally
            {
                await client.DisposeAsync();
                peer.Dispose();
            }
        }

        [Fact]
        public async Task ReadExact_Udp_ZeroCount_DoesNotConsumeDatagram()
        {
            (UdpTransport client, UdpClient peer) = await CreateUdpPairAsync();
            try
            {
                Assert.Equal(0, await client.ReadExactAsync(new byte[4], 0));

                Task server = SendDatagramAfterProbeAsync(peer, client, [0x77, 0x88]);
                byte[] buffer = new byte[2];
                int read = await client.ReadExactAsync(buffer, 2);
                await server;

                Assert.Equal(2, read);
                Assert.Equal([0x77, 0x88], buffer);
            }
            finally
            {
                await client.DisposeAsync();
                peer.Dispose();
            }
        }

        private static async Task<(UdpTransport Client, UdpClient Peer)> CreateUdpPairAsync()
        {
            UdpClient peer = new(new IPEndPoint(IPAddress.Loopback, 0));
            int peerPort = ((IPEndPoint)peer.Client.LocalEndPoint!).Port;
            UdpTransport client = new(
                new UdpTransportOptions
                {
                    Host = "127.0.0.1", Port = peerPort, ReadTimeoutMs = 2000, WriteTimeoutMs = 2000
                },
                NullLogger<UdpTransport>.Instance);
            await client.ConnectAsync();
            return (client, peer);
        }

        private static async Task SendDatagramAfterProbeAsync(UdpClient peer, UdpTransport client, byte[] datagram)
        {
            await client.SendAsync(new byte[] { 0x00 }.AsSpan());
            UdpReceiveResult probe = await peer.ReceiveAsync();
            await peer.SendAsync(datagram, datagram.Length, probe.RemoteEndPoint);
        }

        private static async Task SendTwoDatagramsAfterProbeAsync(
            UdpClient peer, UdpTransport client, byte[] first, byte[] second)
        {
            await client.SendAsync(new byte[] { 0x00 }.AsSpan());
            UdpReceiveResult probe = await peer.ReceiveAsync();
            await peer.SendAsync(first, first.Length, probe.RemoteEndPoint);
            await peer.SendAsync(second, second.Length, probe.RemoteEndPoint);
        }

        private static async Task<TcpTransport> ConnectAsync(int port, int readTimeoutMs = 3000)
        {
            TcpTransport transport = new(
                new TcpTransportOptions { Host = "127.0.0.1", Port = port, ReadTimeoutMs = readTimeoutMs },
                NullLogger<TcpTransport>.Instance);
            await transport.ConnectAsync();
            return transport;
        }

        private static async Task SendAsync(TcpListener listener, byte[] data)
        {
            using TcpClient client = await listener.AcceptTcpClientAsync();
            NetworkStream stream = client.GetStream();
            await stream.WriteAsync(data);
            await stream.FlushAsync();
            await Task.Delay(300);
        }

        private static async Task SendInChunksAsync(TcpListener listener, byte[][] chunks, int delayMs)
        {
            using TcpClient client = await listener.AcceptTcpClientAsync();
            NetworkStream stream = client.GetStream();
            foreach (byte[] chunk in chunks)
            {
                await stream.WriteAsync(chunk);
                await stream.FlushAsync();
                await Task.Delay(delayMs);
            }

            await Task.Delay(300);
        }

        private static async Task SendThenCloseAsync(TcpListener listener, byte[] data)
        {
            using TcpClient client = await listener.AcceptTcpClientAsync();
            NetworkStream stream = client.GetStream();
            await stream.WriteAsync(data);
            await stream.FlushAsync();
        }

        private static async Task SendAndHoldAsync(TcpListener listener, byte[] data, int holdMs)
        {
            using TcpClient client = await listener.AcceptTcpClientAsync();
            NetworkStream stream = client.GetStream();
            await stream.WriteAsync(data);
            await stream.FlushAsync();
            await Task.Delay(holdMs);
        }

        private sealed class FakeSerialPortContext(Stream stream) : ISerialPortContext
        {
            private bool _disposed;

            public string PortName => "COM_FAKE";
            public bool IsOpen => !_disposed;
            public void Open() { }
            public void Close() { }
            public void DiscardInBuffer() { }
            public int BytesToRead =>
                stream is MemoryStream memory ? (int)Math.Max(0, memory.Length - memory.Position) : 0;
            public int ReadTimeout { get; set; } = 3000;
            public int WriteTimeout { get; set; } = 3000;
            public Stream BaseStream => stream;

            public void Dispose()
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                stream.Dispose();
            }
        }
    }
}

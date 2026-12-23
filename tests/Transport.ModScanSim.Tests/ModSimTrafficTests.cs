using System.Net;
using System.Net.Sockets;
using ModCommon.Models;
using ModCommon.Services;
using ModSimSharp.ViewModels;

namespace Transport.ModScanSim.Tests
{
    /// <summary>
    ///     Display ▸ Show Traffic on the slave side (parity A11, 参考件实测):
    ///     the register grid is replaced by the received-request log — one row per request,
    ///     leading 3-digit row number, every byte as a bracketed 3-digit decimal.
    /// </summary>
    [Collection("modsim-tcp")]
    public class ModSimTrafficTests
    {
        [Fact]
        public void TrafficLine_MatchesTheReferenceForm()
        {
            byte[] frame = [0x00, 0x00, 0x00, 0x00, 0x00, 0x06, 0x01, 0x03, 0x00, 0x00, 0x00, 0x02];

            Assert.Equal(
                "000 [000] [000] [000] [000] [000] [006] [001] [003] [000] [000] [000] [002]",
                ModSimViewModel.FormatTrafficLine(0, frame));

            Assert.Equal("012 [255] [007]", ModSimViewModel.FormatTrafficLine(12, new byte[] { 0xFF, 0x07 }));
        }

        [Fact]
        public void ShowTraffic_ReplacesTheGrid_AndShowDataStaysIndependent()
        {
            ModSimViewModel document = new();

            Assert.True(document.ShowDataGrid);

            document.ShowTraffic = true;
            Assert.False(document.ShowDataGrid);

            document.ShowData = false;
            document.ShowTraffic = false;
            Assert.False(document.ShowDataGrid);

            document.ShowData = true;
            Assert.True(document.ShowDataGrid);
        }

        [Fact]
        public void ShowTraffic_IsPersistedWithTheDocument()
        {
            ModSimViewModel document = new() { ShowTraffic = true };

            ScanDocumentState state = document.ToDocumentState();
            Assert.True(state.ShowTraffic);

            ModSimViewModel restored = new();
            restored.ApplyDocumentState(state);
            Assert.True(restored.ShowTraffic);
            Assert.False(restored.ShowDataGrid);
        }

        /// <summary>
        ///     The slave must hand the **exact wire bytes** to the view for **both directions** —
        ///     request and response — not a re-encoded copy. A raw FC03 over a real TCP loopback
        ///     is the discriminator (参考件实测：同一次交换出两行)。
        /// </summary>
        [Fact]
        public async Task Engine_RaisesBothDirections_ForEveryExchange()
        {
            int port = FreePort();
            ModSimEngine engine = new(watchRows: 10);
            List<(bool IsTransmit, byte[] Frame)> captured = [];
            engine.FrameLogged += (_, e) =>
            {
                lock (captured) captured.Add((e.IsTransmit, e.Frame));
            };

            try
            {
                engine.PublishDocuments([new SlaveRange(PointType.HoldingRegister, 1, 0, 8)]);
                await engine.StartAsync(port);
                Assert.True(engine.IsRunning);

                byte[] request = [0x12, 0x34, 0x00, 0x00, 0x00, 0x06, 0x01, 0x03, 0x00, 0x00, 0x00, 0x02];
                using TcpClient client = new();
                using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
                await client.ConnectAsync(IPAddress.Loopback, port, timeout.Token);
                NetworkStream stream = client.GetStream();
                await stream.WriteAsync(request, timeout.Token);

                byte[] header = new byte[7];
                await stream.ReadExactlyAsync(header, timeout.Token);
                int bodyLength = (header[4] << 8) | header[5];
                byte[] body = new byte[bodyLength - 1];
                await stream.ReadExactlyAsync(body, timeout.Token);

                List<(bool IsTransmit, byte[] Frame)> frames;
                for (int i = 0; ; i++)
                {
                    lock (captured) frames = [.. captured];
                    if (frames.Count >= 2 || i >= 100) break;
                    await Task.Delay(20);
                }

                Assert.Equal(2, frames.Count);
                Assert.False(frames[0].IsTransmit);
                Assert.Equal(request, frames[0].Frame);
                Assert.True(frames[1].IsTransmit);

                Assert.Equal(
                    new byte[] { 0x12, 0x34, 0x00, 0x00, 0x00, 0x07, 0x01, 0x03, 0x04, 0x00, 0x00, 0x00, 0x00 },
                    frames[1].Frame);
            }
            finally
            {
                await engine.DisposeAsync();
            }
        }

        private static int FreePort()
        {
            TcpListener probe = new(IPAddress.Loopback, 0);
            probe.Start();
            int port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            return port;
        }
    }
}

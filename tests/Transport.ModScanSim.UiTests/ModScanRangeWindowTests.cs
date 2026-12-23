using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using ModCommon.Services;
using ModScanSharp.ViewModels;
using ModScanSharp.Views;
using ModSimSharp.ViewModels;
using ModSimSharp.Views;
using Xunit;

namespace Transport.ModScanSim.UiTests
{
    /// <summary>
    ///     P5 剩余项 1：区间边界的 **UI 级** e2e。字节级双承载探针（TCP/RTU）已有
    ///     `ModSimRangeBoundaryTests`；缺的是「在窗口里改 Address / Length 之后点出来」——
    ///     参考件的定义行是 EN_CHANGE 即时生效（parity §7），复刻侧必须同样把改后的窗口
    ///     真正送上链路，而不是只重画网格。
    /// </summary>
    public class ModScanRangeWindowTests
    {
        private static int FreePort()
        {
            TcpListener probe = new(IPAddress.Loopback, 0);
            probe.Start();
            int port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            return port;
        }

        private static ModScanViewModel ActiveDocumentOf(ModScanWindow window) =>
            Assert.IsType<ModScanShellViewModel>(window.DataContext).ActiveDocument
            ?? throw new InvalidOperationException("no active document");

        /// <summary>
        ///     Address 0600 / Length 5 = wire 599..603（parity §7 实测口径）。两边都按
        ///     参考件的方式**真键入**：从站用文档行，主站用定义行。
        /// </summary>
        [AvaloniaFact]
        public void TypedDefinition_DrivesTheGridAndTheWireWindow()
        {
            int port = FreePort();

            ModSimWindow sim = UiWindow.Show(new ModSimWindow());
            ModScanWindow scan = UiWindow.Show(ScopedWindows.NewModScanWindow());
            ModScanViewModel scanVm = ActiveDocumentOf(scan);
            ModSimShellViewModel simShell = Assert.IsType<ModSimShellViewModel>(sim.DataContext);
            ModSimViewModel simVm = simShell.ActiveDocument!;

            try
            {
                simVm.AddressText = "0600";
                simVm.LengthText = "5";
                simVm.Engine.SetHoldingRegister(599, 1111);
                simVm.Engine.SetHoldingRegister(600, 2222);
                simVm.Engine.SetHoldingRegister(601, 3333);
                simVm.Engine.SetHoldingRegister(602, 4444);
                simVm.Engine.SetHoldingRegister(603, 5555);

                _ = simVm.StartOnPortAsync(port);
                Assert.True(SmokeUi.PumpUntil(() => simVm.IsRunning, 10_000), "slave server never started");

                TextBox addressBox = PixelAssert.Flatten(scan).OfType<TextBox>()
                    .Single(b => b.Text == "0001");
                SmokeUi.TypeInto(scan, addressBox, "0600");

                TextBox lengthBox = PixelAssert.Flatten(scan).OfType<TextBox>()
                    .Single(b => b.Text == "100");
                SmokeUi.TypeInto(scan, lengthBox, "5");

                Assert.True(SmokeUi.PumpUntil(() => scanVm.Points.Count == 5, 5_000),
                    $"grid did not follow the typed Length (rows = {scanVm.Points.Count})");
                Assert.Equal("40600", scanVm.Points[0].Address);
                Assert.Equal("40604", scanVm.Points[4].Address);

                scanVm.Host = "127.0.0.1";
                scanVm.PortText = port.ToString();
                _ = scanVm.ConnectCommand.ExecuteAsync(null);
                Assert.True(SmokeUi.PumpUntil(() => scanVm.IsConnected || scanVm.LastError.Length > 0, 10_000),
                    "connect never settled");
                Assert.True(scanVm.IsConnected, "master failed to connect: " + scanVm.LastError);

                Assert.True(SmokeUi.PumpUntil(() => scanVm.Points[0].Value == "1111", 15_000),
                    $"no value at wire 599 (cell='{scanVm.Points[0].Text}', polls={scanVm.PollCount}, " +
                    $"resps={scanVm.ValidResponses}, err='{scanVm.LastError}')");
                Assert.Equal("40600: <01111>", scanVm.Points[0].Text);
                Assert.Equal("5555", scanVm.Points[4].Value);
                Assert.Equal("40604: <05555>", scanVm.Points[4].Text);

                scanVm.PollIntervalText = "100";
                TextBox addressBox2 = PixelAssert.Flatten(scan).OfType<TextBox>()
                    .Single(b => b.Text == "0600");
                long pollsAtChange = scanVm.PollCount;
                SmokeUi.TypeInto(scan, addressBox2, "0604");

                // 改定义瞬间可能有一次旧范围的在途应答。引擎事务串行 ⇒ 先等两轮新定义轮询落地，
                // 再拍 ValidResponses 基线，然后把「改后仍无有效应答」锁在两轮轮询上。
                Assert.True(SmokeUi.PumpUntil(() => scanVm.PollCount >= pollsAtChange + 2, 10_000),
                    "polling stopped after the definition change");
                long responsesBefore = scanVm.ValidResponses;
                long pollsBefore = scanVm.PollCount;
                Assert.True(SmokeUi.PumpUntil(() => scanVm.PollCount >= pollsBefore + 2, 10_000),
                    "polling stopped after the definition change");
                Assert.Equal(responsesBefore, scanVm.ValidResponses);
                Assert.Equal("0", scanVm.Points[0].Value);
            }
            finally
            {
                scanVm.DisconnectCommand.Execute(null);
                SmokeUi.DisposeEngines([() => simShell.DisposeAsync().AsTask()]);
                SmokeUi.CloseModScan(scan);
                SmokeUi.CloseModSim(sim);
            }
        }
    }
}

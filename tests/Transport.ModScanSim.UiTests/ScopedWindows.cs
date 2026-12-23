using System;
using System.IO;
using System.Threading;
using ModScanSharp.Views;

namespace Transport.ModScanSim.UiTests
{
    internal static class ScopedWindows
    {
        private static int _counter;

        public static ModScanWindow NewModScanWindow()
        {
            string dir = Path.Combine(
                Path.GetTempPath(),
                "modscan-ui-" + Environment.ProcessId + "-" + Interlocked.Increment(ref _counter));

            Directory.CreateDirectory(dir);

            return new ModScanWindow(
                recentFilePath: Path.Combine(dir, "recent.json"),
                settingsPath: Path.Combine(dir, "settings.json"));
        }
    }
}

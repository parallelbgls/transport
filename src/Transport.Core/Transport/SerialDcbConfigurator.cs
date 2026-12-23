using Microsoft.Extensions.Logging;
using Microsoft.Win32.SafeHandles;

namespace Transport
{

    internal static class SerialDcbConfigurator
    {
        /// <summary>按选项改写串口 DCB。</summary>
        /// <param name="source">提供原生句柄与 DCB 抽象的串口上下文。</param>
        /// <param name="waitForDsr">置 <c>fDsrSensitivity</c>（接收仅在 DSR 有效时发生）。</param>
        /// <param name="waitForCts">置 <c>fOutxCtsFlow</c>（发送等 CTS 有效）。</param>
        /// <param name="portName">仅用于日志的串口名。</param>
        /// <param name="logger">可空；跳过与失败都会记录。</param>
        public static void Apply(
            ISerialCommStateSource source,
            bool waitForDsr,
            bool waitForCts,
            string portName,
            ILogger? logger)
        {
            if (!waitForDsr && !waitForCts)
            {
                return;
            }

            ICommStateApi api = source.CommStateApi;
            if (!api.IsSupported)
            {
                logger?.LogDebug(
                    "WaitForDsr/WaitForCts ignored on {Port}: DCB access is Windows-only", portName);
                return;
            }

            SafeFileHandle? handle = source.Handle;
            if (handle is null || handle.IsInvalid)
            {
                logger?.LogDebug(
                    "WaitForDsr/WaitForCts ignored on {Port}: the port host exposes no native handle", portName);
                return;
            }

            if (!api.TryGetDcb(handle, out CommStateDcb dcb))
            {
                logger?.LogWarning(
                    "WaitForDsr/WaitForCts could not be applied on {Port}: GetCommState failed", portName);
                return;
            }

            uint desired = dcb.Flags;
            if (waitForDsr)
            {
                desired |= CommStateDcb.DsrSensitivityMask;
            }

            if (waitForCts)
            {
                desired |= CommStateDcb.OutxCtsFlowMask;
            }

            if (desired == dcb.Flags)
            {
                source.SynchronizeCachedDcbFlags(dcb.Flags);
                return;
            }

            dcb.Flags = desired;
            if (!api.TrySetDcb(handle, dcb))
            {
                logger?.LogWarning(
                    "WaitForDsr/WaitForCts could not be applied on {Port}: SetCommState failed", portName);
                return;
            }

            source.SynchronizeCachedDcbFlags(desired);

            logger?.LogDebug(
                "Applied modem line sensitivity on {Port}: WaitForDsr={WaitForDsr}, WaitForCts={WaitForCts}, DCB flags 0x{Flags:X8}",
                portName,
                waitForDsr,
                waitForCts,
                desired);
        }
    }
}

using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Transport
{

    internal sealed class Win32CommStateApi : ICommStateApi
    {
        /// <summary>无状态，可安全共享的唯一实例。</summary>
        public static Win32CommStateApi Instance { get; } = new Win32CommStateApi();

        /// <inheritdoc />
        public bool IsSupported => OperatingSystem.IsWindows();

        /// <inheritdoc />
        public bool TryGetDcb(SafeFileHandle handle, out CommStateDcb dcb)
        {
            dcb = default;
            if (!IsSupported || handle is null || handle.IsInvalid)
            {
                return false;
            }

            try
            {
                return GetCommState(handle, out dcb);
            }
            catch (DllNotFoundException)
            {
                return false;
            }
            catch (EntryPointNotFoundException)
            {
                return false;
            }
        }

        /// <inheritdoc />
        public bool TrySetDcb(SafeFileHandle handle, CommStateDcb dcb)
        {
            if (!IsSupported || handle is null || handle.IsInvalid)
            {
                return false;
            }

            CommStateDcb writable = dcb;
            try
            {
                return SetCommState(handle, ref writable);
            }
            catch (DllNotFoundException)
            {
                return false;
            }
            catch (EntryPointNotFoundException)
            {
                return false;
            }
        }

        [DllImport("kernel32.dll", EntryPoint = "GetCommState", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetCommState(SafeFileHandle hFile, out CommStateDcb lpDcb);

        [DllImport("kernel32.dll", EntryPoint = "SetCommState", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetCommState(SafeFileHandle hFile, ref CommStateDcb lpDcb);
    }
}

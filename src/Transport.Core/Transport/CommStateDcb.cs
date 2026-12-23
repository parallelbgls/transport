using System.Runtime.InteropServices;

namespace Transport
{

    [StructLayout(LayoutKind.Sequential)]
    internal struct CommStateDcb
    {
        /// <summary><c>fOutxCtsFlow</c>（bit 2）：置位后发送等 CTS 有效。</summary>
        public const uint OutxCtsFlowMask = 1u << 2;

        /// <summary><c>fDsrSensitivity</c>（bit 6）：置位后接收仅在 DSR 有效时发生。</summary>
        public const uint DsrSensitivityMask = 1u << 6;

        /// <summary><c>DCBlength</c>：结构体字节数，由 <c>GetCommState</c> 填。</summary>
        public uint Length;

        /// <summary><c>BaudRate</c>。</summary>
        public uint BaudRate;

        /// <summary>位域合成体（fBinary..fDummy2，见类型 <c>remarks</c>）。</summary>
        public uint Flags;

        /// <summary><c>wReserved</c>。</summary>
        public ushort Reserved;

        /// <summary><c>XonLim</c>。</summary>
        public ushort XonLim;

        /// <summary><c>XoffLim</c>。</summary>
        public ushort XoffLim;

        /// <summary><c>ByteSize</c>。</summary>
        public byte ByteSize;

        /// <summary><c>Parity</c>。</summary>
        public byte Parity;

        /// <summary><c>StopBits</c>。</summary>
        public byte StopBits;

        /// <summary><c>XonChar</c>。</summary>
        public byte XonChar;

        /// <summary><c>XoffChar</c>。</summary>
        public byte XoffChar;

        /// <summary><c>ErrorChar</c>。</summary>
        public byte ErrorChar;

        /// <summary><c>EofChar</c>。</summary>
        public byte EofChar;

        /// <summary><c>EvtChar</c>。</summary>
        public byte EvtChar;

        /// <summary><c>wReserved1</c>。</summary>
        public ushort Reserved1;

        /// <summary><c>fDsrSensitivity</c> 是否置位。</summary>
        public readonly bool DsrSensitivity => (Flags & DsrSensitivityMask) != 0;

        /// <summary><c>fOutxCtsFlow</c> 是否置位。</summary>
        public readonly bool OutxCtsFlow => (Flags & OutxCtsFlowMask) != 0;
    }
}

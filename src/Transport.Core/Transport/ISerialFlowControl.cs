using System.IO.Ports;

namespace Transport
{

    internal interface ISerialFlowControl
    {
        /// <summary>DTR 线状态。</summary>
        bool DtrEnable { get; set; }

        /// <summary>RTS 线状态。</summary>
        bool RtsEnable { get; set; }

        /// <summary>流控握手模式。</summary>
        Handshake Handshake { get; set; }
    }
}

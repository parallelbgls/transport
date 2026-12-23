using System.IO.Ports;
using System.Reflection;
using Microsoft.Win32.SafeHandles;

namespace Transport
{

    internal sealed class SystemSerialPortContext : ISerialPortContext, ISerialFlowControl, ISerialCommStateSource
    {
        private const string NativeHandleFieldName = "_handle";

        private const string CachedDcbFieldName = "_dcb";

        private const string DcbFlagsFieldName = "Flags";

        private readonly SerialPort _serialPort;

        private StreamMembers? _members;
        private Type? _membersType;

        public SystemSerialPortContext(SerialPort serialPort)
        {
            _serialPort = serialPort ?? throw new ArgumentNullException(nameof(serialPort));
        }

        public string PortName => _serialPort.PortName;

        public bool IsOpen => _serialPort.IsOpen;

        public bool DtrEnable
        {
            get => _serialPort.DtrEnable;
            set => _serialPort.DtrEnable = value;
        }

        public bool RtsEnable
        {
            get => _serialPort.RtsEnable;
            set => _serialPort.RtsEnable = value;
        }

        public Handshake Handshake
        {
            get => _serialPort.Handshake;
            set => _serialPort.Handshake = value;
        }

        public int BytesToRead => _serialPort.BytesToRead;

        public int ReadTimeout
        {
            get => _serialPort.ReadTimeout;
            set => _serialPort.ReadTimeout = value;
        }

        public int WriteTimeout
        {
            get => _serialPort.WriteTimeout;
            set => _serialPort.WriteTimeout = value;
        }

        public Stream BaseStream => _serialPort.BaseStream;

        /// <inheritdoc />
        /// <remarks>生产用 <see cref="Win32CommStateApi"/>；测试可替换成假实现（本装配内部可见）。</remarks>
        public ICommStateApi CommStateApi { get; set; } = Win32CommStateApi.Instance;

        /// <inheritdoc />
        public SafeFileHandle? Handle
        {
            get
            {
                Stream stream;
                try
                {
                    stream = _serialPort.BaseStream;
                }
                catch (InvalidOperationException)
                {
                    return null;
                }
                catch (PlatformNotSupportedException)
                {
                    return null;
                }

                FieldInfo? handleField = ProbeMembers(stream.GetType()).HandleField;
                if (handleField is null)
                {
                    return null;
                }

                try
                {
                    return handleField.GetValue(stream) as SafeFileHandle;
                }
                catch (FieldAccessException)
                {
                    return null;
                }
            }
        }

        /// <inheritdoc />
        public void SynchronizeCachedDcbFlags(uint flags)
        {
            Stream stream;
            try
            {
                stream = _serialPort.BaseStream;
            }
            catch (InvalidOperationException)
            {
                return;
            }
            catch (PlatformNotSupportedException)
            {
                return;
            }

            StreamMembers members = ProbeMembers(stream.GetType());
            if (members.CachedDcbField is null || members.CachedDcbFlagsField is null)
            {
                return;
            }

            try
            {
                object? boxedDcb = members.CachedDcbField.GetValue(stream);
                if (boxedDcb is null)
                {
                    return;
                }

                members.CachedDcbFlagsField.SetValue(boxedDcb, flags);
                members.CachedDcbField.SetValue(stream, boxedDcb);
            }
            catch (FieldAccessException)
            {
            }
            catch (ArgumentException)
            {
            }
            catch (NotSupportedException)
            {
            }
        }

        public void Open() => _serialPort.Open();

        public void Close() => _serialPort.Close();

        public void DiscardInBuffer() => _serialPort.DiscardInBuffer();

        public void Dispose() => _serialPort.Dispose();

        private StreamMembers ProbeMembers(Type streamType)
        {
            if (_members is not null && _membersType == streamType)
            {
                return _members;
            }

            FieldInfo? handleField = streamType.GetField(
                NativeHandleFieldName, BindingFlags.Instance | BindingFlags.NonPublic);
            FieldInfo? dcbField = streamType.GetField(
                CachedDcbFieldName, BindingFlags.Instance | BindingFlags.NonPublic);
            FieldInfo? dcbFlagsField = dcbField?.FieldType.GetField(
                DcbFlagsFieldName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

            _membersType = streamType;
            _members = new StreamMembers(handleField, dcbField, dcbFlagsField);
            return _members;
        }

        private sealed class StreamMembers(FieldInfo? handleField, FieldInfo? cachedDcbField, FieldInfo? cachedDcbFlagsField)
        {
            /// <summary>原生 <see cref="SafeFileHandle"/> 字段。</summary>
            public FieldInfo? HandleField { get; } = handleField;

            /// <summary>宿主流缓存的 DCB 字段。</summary>
            public FieldInfo? CachedDcbField { get; } = cachedDcbField;

            /// <summary>DCB 内的 <c>Flags</c> 字段。</summary>
            public FieldInfo? CachedDcbFlagsField { get; } = cachedDcbFlagsField;
        }
    }
}

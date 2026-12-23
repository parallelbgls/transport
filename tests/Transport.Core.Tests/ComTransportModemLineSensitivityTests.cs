using System.IO.Ports;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Win32.SafeHandles;
using Transport;
using Transport.Configuration;

namespace Transport.Core.Tests
{

    /// <summary>
    ///     DSR / CTS 敏感性两个选项落到 Win32 DCB 的行为：
    ///     <c>fDsrSensitivity</c> / <c>fOutxCtsFlow</c>。
    /// </summary>
    /// <remarks>
    ///     真串口对观测不到这两位（虚拟串口也不传递 modem 线），所以把 P/Invoke 包成
    ///     <see cref="ICommStateApi" /> 注入假实现，在这一层断言「改哪几位、调用几次、什么顺序」。
    /// </remarks>
    public class ComTransportModemLineSensitivityTests
    {
        private const uint UnrelatedFlags = 1u | (1u << 4) | (1u << 12);

        [Fact]
        public void DcbLayout_MatchesTheWin32Struct()
        {
            Assert.Equal(28, Marshal.SizeOf<CommStateDcb>());
            Assert.Equal(8, (int)Marshal.OffsetOf<CommStateDcb>(nameof(CommStateDcb.Flags)));

            Assert.Equal(0x00000004u, CommStateDcb.OutxCtsFlowMask);
            Assert.Equal(0x00000040u, CommStateDcb.DsrSensitivityMask);
        }

        [Fact]
        public async Task WaitForDsr_SetsOnlyDsrSensitivity()
        {
            List<string> journal = [];
            FakeCommStateApi api = new(journal, new CommStateDcb { BaudRate = 19200, ByteSize = 8, Flags = UnrelatedFlags });
            RecordingSerialPortContext port = new(api, journal);

            await using ComTransport transport = new(
                port, new ComTransportOptions { WaitForDsr = true }, NullLogger<ComTransport>.Instance);
            await transport.ConnectAsync();

            Assert.Equal(1, api.GetCalls);
            Assert.Equal(1, api.SetCalls);
            Assert.True(api.LastWritten.DsrSensitivity);
            Assert.False(api.LastWritten.OutxCtsFlow);
            Assert.Equal(UnrelatedFlags | CommStateDcb.DsrSensitivityMask, api.LastWritten.Flags);

            Assert.Equal(19200u, api.LastWritten.BaudRate);
            Assert.Equal((byte)8, api.LastWritten.ByteSize);
        }

        [Fact]
        public async Task WaitForCts_SetsOnlyOutxCtsFlow()
        {
            List<string> journal = [];
            FakeCommStateApi api = new(journal, new CommStateDcb { Flags = UnrelatedFlags });
            RecordingSerialPortContext port = new(api, journal);

            await using ComTransport transport = new(
                port, new ComTransportOptions { WaitForCts = true }, NullLogger<ComTransport>.Instance);
            await transport.ConnectAsync();

            Assert.Equal(1, api.SetCalls);
            Assert.True(api.LastWritten.OutxCtsFlow);
            Assert.False(api.LastWritten.DsrSensitivity);
            Assert.Equal(UnrelatedFlags | CommStateDcb.OutxCtsFlowMask, api.LastWritten.Flags);
        }

        [Fact]
        public async Task BothFlags_SetBothBits()
        {
            List<string> journal = [];
            FakeCommStateApi api = new(journal, new CommStateDcb { Flags = UnrelatedFlags });
            RecordingSerialPortContext port = new(api, journal);

            await using ComTransport transport = new(
                port, new ComTransportOptions { WaitForDsr = true, WaitForCts = true }, NullLogger<ComTransport>.Instance);
            await transport.ConnectAsync();

            Assert.Equal(1, api.SetCalls);
            Assert.Equal(
                UnrelatedFlags | CommStateDcb.DsrSensitivityMask | CommStateDcb.OutxCtsFlowMask,
                api.LastWritten.Flags);
        }

        [Fact]
        public async Task NoFlag_NeverTouchesTheDcb()
        {
            List<string> journal = [];
            FakeCommStateApi api = new(journal, new CommStateDcb { Flags = UnrelatedFlags });
            RecordingSerialPortContext port = new(api, journal);

            await using ComTransport transport = new(port, new ComTransportOptions(), NullLogger<ComTransport>.Instance);
            await transport.ConnectAsync();

            Assert.Equal(0, api.GetCalls);
            Assert.Equal(0, api.SetCalls);
            Assert.Equal(0, port.SyncCalls);
            Assert.Empty(journal);
        }

        [Fact]
        public async Task MissingHandle_SkipsSilently()
        {
            List<string> journal = [];
            FakeCommStateApi api = new(journal, new CommStateDcb { Flags = UnrelatedFlags });
            RecordingSerialPortContext port = new(api, journal) { Handle = null };

            await using ComTransport transport = new(
                port, new ComTransportOptions { WaitForDsr = true }, NullLogger<ComTransport>.Instance);

            await transport.ConnectAsync();

            Assert.Equal(0, api.GetCalls);
            Assert.Equal(0, api.SetCalls);
            Assert.Equal(0, port.SyncCalls);
        }

        [Fact]
        public async Task UnsupportedPlatform_SkipsSilently()
        {
            List<string> journal = [];
            FakeCommStateApi api = new(journal, new CommStateDcb { Flags = UnrelatedFlags }) { Supported = false };
            RecordingSerialPortContext port = new(api, journal);

            await using ComTransport transport = new(
                port, new ComTransportOptions { WaitForDsr = true, WaitForCts = true }, NullLogger<ComTransport>.Instance);

            await transport.ConnectAsync();

            Assert.Equal(0, api.GetCalls);
            Assert.Equal(0, api.SetCalls);
            Assert.Equal(0, port.SyncCalls);
        }

        [Fact]
        public async Task GetCommStateFailure_NeverCallsSetCommState()
        {
            List<string> journal = [];
            FakeCommStateApi api = new(journal, new CommStateDcb { Flags = UnrelatedFlags }) { FailGet = true };
            RecordingSerialPortContext port = new(api, journal);

            await using ComTransport transport = new(
                port, new ComTransportOptions { WaitForDsr = true }, NullLogger<ComTransport>.Instance);

            await transport.ConnectAsync();

            Assert.Equal(1, api.GetCalls);
            Assert.Equal(0, api.SetCalls);
            Assert.Equal(0, port.SyncCalls);
        }

        [Fact]
        public async Task SetCommStateFailure_DoesNotPretendTheFlagWasApplied()
        {
            List<string> journal = [];
            FakeCommStateApi api = new(journal, new CommStateDcb { Flags = UnrelatedFlags }) { FailSet = true };
            RecordingSerialPortContext port = new(api, journal);

            await using ComTransport transport = new(
                port, new ComTransportOptions { WaitForDsr = true }, NullLogger<ComTransport>.Instance);

            await transport.ConnectAsync();

            Assert.Equal(1, api.SetCalls);
            Assert.Equal(0, port.SyncCalls);
        }

        [Fact]
        public async Task AlreadySatisfiedDcb_IsNotRewritten()
        {
            List<string> journal = [];
            FakeCommStateApi api = new(journal, new CommStateDcb
            {
                Flags = UnrelatedFlags | CommStateDcb.DsrSensitivityMask,
            });
            RecordingSerialPortContext port = new(api, journal);

            await using ComTransport transport = new(
                port, new ComTransportOptions { WaitForDsr = true }, NullLogger<ComTransport>.Instance);
            await transport.ConnectAsync();

            Assert.Equal(1, api.GetCalls);
            Assert.Equal(0, api.SetCalls);
            Assert.Equal(1, port.SyncCalls);
            Assert.Equal(UnrelatedFlags | CommStateDcb.DsrSensitivityMask, port.SyncedFlags);
        }

        [Fact]
        public async Task DcbIsAppliedAfterTheDtrRtsAssignments()
        {
            List<string> journal = [];
            FakeCommStateApi api = new(journal, new CommStateDcb { Flags = UnrelatedFlags });
            RecordingSerialPortContext port = new(api, journal);

            ComTransportOptions options = new()
            {
                DtrControl = SerialDtrControl.Enable,
                RtsControl = SerialRtsControl.Enable,
                WaitForDsr = true,
            };

            await using ComTransport transport = new(port, options, NullLogger<ComTransport>.Instance);
            await transport.ConnectAsync();

            int dtrIndex = journal.IndexOf("DTR=1");
            int rtsIndex = journal.IndexOf("RTS=1");
            int handshakeIndex = journal.IndexOf("HS=None");
            int setIndex = journal.IndexOf("DCB_SET");

            Assert.True(dtrIndex >= 0 && rtsIndex >= 0 && handshakeIndex >= 0 && setIndex >= 0,
                $"journal missing an expected step: {string.Join(",", journal)}");
            Assert.True(setIndex > dtrIndex, $"DCB applied before DTR: {string.Join(",", journal)}");
            Assert.True(setIndex > rtsIndex, $"DCB applied before RTS: {string.Join(",", journal)}");
            Assert.True(setIndex > handshakeIndex, $"DCB applied before Handshake: {string.Join(",", journal)}");

            Assert.Equal(setIndex + 1, journal.IndexOf("DCB_SYNC"));
        }

        [Fact]
        public void UnopenedSerialPort_ExposesNoHandle_AndSyncIsSilent()
        {
            using SerialPort serialPort = new("COM_NO_SUCH_PORT");
            using SystemSerialPortContext context = new(serialPort);

            Assert.Null(context.Handle);
            context.SynchronizeCachedDcbFlags(CommStateDcb.DsrSensitivityMask);
        }

        [Fact]
        public void Win32Api_RejectsInvalidHandleInsteadOfThrowing()
        {
            using SafeFileHandle invalid = new(IntPtr.Zero, ownsHandle: false);

            Assert.False(Win32CommStateApi.Instance.TryGetDcb(invalid, out CommStateDcb dcb));
            Assert.Equal(0u, dcb.Flags);
            Assert.False(Win32CommStateApi.Instance.TrySetDcb(invalid, default));
        }

        private sealed class FakeCommStateApi(List<string> journal, CommStateDcb dcb) : ICommStateApi
        {
            public CommStateDcb Dcb { get; } = dcb;

            public bool Supported { get; init; } = true;

            public bool FailGet { get; init; }

            public bool FailSet { get; init; }

            public int GetCalls { get; private set; }

            public int SetCalls { get; private set; }

            public CommStateDcb LastWritten { get; private set; }

            public bool IsSupported => Supported;

            public bool TryGetDcb(SafeFileHandle handle, out CommStateDcb current)
            {
                GetCalls++;
                journal.Add("DCB_GET");
                if (FailGet)
                {
                    current = default;
                    return false;
                }

                current = Dcb;
                return true;
            }

            public bool TrySetDcb(SafeFileHandle handle, CommStateDcb updated)
            {
                SetCalls++;
                journal.Add("DCB_SET");
                LastWritten = updated;
                return !FailSet;
            }
        }

        private sealed class RecordingSerialPortContext : ISerialPortContext, ISerialFlowControl, ISerialCommStateSource
        {
            private readonly List<string> _journal;
            private readonly RecordingStream _stream;
            private bool _dtr;
            private bool _rts;
            private Handshake _handshake;

            public RecordingSerialPortContext(ICommStateApi api, List<string> journal)
            {
                CommStateApi = api;
                _journal = journal;
                _stream = new RecordingStream();
            }

            /// <summary>一个非零但不持有的句柄：DCB 调用本身由假实现接管，不碰真系统。</summary>
            public SafeFileHandle? Handle { get; set; } = new SafeFileHandle(new IntPtr(1), ownsHandle: false);

            public ICommStateApi CommStateApi { get; }

            public int SyncCalls { get; private set; }

            public uint SyncedFlags { get; private set; }

            public string PortName => "COM_TEST";

            public bool IsOpen { get; private set; }

            public int BytesToRead => 0;

            public int ReadTimeout { get; set; } = 1000;

            public int WriteTimeout { get; set; } = 1000;

            public Stream BaseStream => _stream;

            public bool DtrEnable
            {
                get => _dtr;
                set
                {
                    _dtr = value;
                    _journal.Add("DTR=" + (value ? "1" : "0"));
                }
            }

            public bool RtsEnable
            {
                get => _rts;
                set
                {
                    _rts = value;
                    _journal.Add("RTS=" + (value ? "1" : "0"));
                }
            }

            public Handshake Handshake
            {
                get => _handshake;
                set
                {
                    _handshake = value;
                    _journal.Add("HS=" + value);
                }
            }

            public void SynchronizeCachedDcbFlags(uint flags)
            {
                SyncCalls++;
                SyncedFlags = flags;
                _journal.Add("DCB_SYNC");
            }

            public void Open() => IsOpen = true;

            public void Close() => IsOpen = false;

            public void DiscardInBuffer()
            {
            }

            public void Dispose()
            {
                _stream.Dispose();
                Handle?.Dispose();
            }

            private sealed class RecordingStream : Stream
            {
                private readonly MemoryStream _inner = new();

                public override bool CanRead => _inner.CanRead;

                public override bool CanSeek => _inner.CanSeek;

                public override bool CanWrite => _inner.CanWrite;

                public override long Length => _inner.Length;

                public override long Position
                {
                    get => _inner.Position;
                    set => _inner.Position = value;
                }

                public override void Flush() => _inner.Flush();

                public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;

                public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);

                public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);

                public override void SetLength(long value) => _inner.SetLength(value);

                public override void Write(byte[] buffer, int offset, int count) => _inner.Write(buffer, offset, count);

                public override void Write(ReadOnlySpan<byte> buffer) => _inner.Write(buffer);

                public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
                {
                    _inner.Write(buffer, offset, count);
                    return Task.CompletedTask;
                }

                public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
                {
                    _inner.Write(buffer.Span);
                    return ValueTask.CompletedTask;
                }

                protected override void Dispose(bool disposing)
                {
                    if (disposing)
                    {
                        _inner.Dispose();
                    }

                    base.Dispose(disposing);
                }
            }
        }
    }
}

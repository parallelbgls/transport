namespace Transport
{
    /// <summary>
    ///     长度驱动成帧接收器—— 把 <see cref="IProtocolCodec.GetFrameLength" />
    ///     三态判定、<see cref="ITransport.ReadExactAsync" /> 精确读取、
    ///     <see cref="ITransport.ReceiveCapacity" /> 上界防护与 <see cref="FramingFailureMode" />
    ///     双模式串成可用的接收路径。
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         对标上游 <c>MessageCodecBase.processIncomingData()</c>（L128-212，22 个 codec 共用）：
    ///         ① 不足最小帧头 → 等 ② 取帧头 ③ 三态算整帧长 ④ 不可能的长度 → 失步处理
    ///         ⑤ 超容量 → 失步处理 ⑥ 读满整帧 ⑦ 交付。
    ///     </para>
    ///     <para>
    ///         与上游的结构差异（有意）：上游有 peek + ringBuffer + 独立读线程；
    ///         Transport 用"读满帧头 → 算总长 → <see cref="ITransport.ReadExactAsync" /> 读满剩余"，
    ///         无需 peek —— 长度字段总在帧头，帧头就是下一次读取的起点。
    ///         长度未知时（分隔符协议 NeedMoreData）逐字节增量读：多读会在超时窗口上
    ///         等一个可能永远不来的字节，1 字节步进是唯一语义安全的粒度。
    ///     </para>
    ///     <para>
    ///         取代的旧机制：<c>TcpTransport.ReadAllAvailableAsync</c> /
    ///         <c>ComTransport.ReadAllAvailableAsync</c> 的 50ms inter-byte 定时启发式
    ///         （慢链路大帧中途停顿 &gt;50ms → 半帧当整帧；快链路小帧密集 → 多帧粘连）。
    ///         上游权威立场（<c>TcpTransportInstance</c> L100-104）：帧边界只能由协议决定，
    ///         "Read timeouts are enforced at the protocol/driver layer, not by the transport"。
    ///     </para>
    ///     <para>
    ///         交付物是**精确长度的 owned <c>byte[]</c> 副本**：Device 层
    ///         <c>DataValue.RawValue</c> 保留引用不复制（逃逸分析结论），池化缓冲会
    ///         use-after-return；精确尺寸一次分配最简单最安全。粘包时 leftover 留在内部
    ///         缓冲，下一次调用直接切帧，不重复读传输。
    ///     </para>
    ///     <para>线程约定：实例持有接收缓冲状态，同一实例的调用必须串行
    ///     （与 <c>TcpTransport</c> 的 ioLock 同级的约定；并发接收本就不是合法用法）。</para>
    /// </remarks>
    public sealed class FrameReader : IDisposable
    {
        private const int MaxHexDumpBytes = 16;

        private const int InitialStreamBuffer = 256;

        private readonly ITransport _transport;
        private readonly IProtocolCodec _codec;
        private readonly FramingFailureMode _mode;
        private readonly int _capacity;

        private readonly SemaphoreSlim _transactionLock = new(1, 1);

        private byte[]? _buffer;
        private int _held;

        /// <param name="transport">传输层（提供 ReadExactAsync / ReceiveAsync / ReceiveCapacity）</param>
        /// <param name="codec">协议编解码器（提供三态 GetFrameLength / MinimumHeaderSize / ResyncMagicBytes）</param>
        /// <param name="mode">畸形处理模式，默认 <see cref="FramingFailureMode.Throw" />（Throw 为选定缺省）</param>
        public FrameReader(ITransport transport, IProtocolCodec codec, FramingFailureMode mode = FramingFailureMode.Throw)
        {
            _transport = transport ?? throw new ArgumentNullException(nameof(transport));
            _codec = codec ?? throw new ArgumentNullException(nameof(codec));
            _mode = mode;
            _capacity = transport.ReceiveCapacity;
            if (_capacity <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(transport),
                    $"ReceiveCapacity must be > 0 (got {_capacity}); a zero capacity would make read(0) a livelock");
            }
        }

        /// <summary>当前内部缓冲中已持有但未消费的字节数（诊断/测试用）。</summary>
        public int BufferedBytes => _held;

        /// <summary>
        ///     读取下一条完整帧，返回精确长度的 owned 副本。
        /// </summary>
        /// <exception cref="TransportException">
        ///     Throw 模式：畸形帧（<see cref="ErrorCode.InvalidFrame" />，消息含前导字节 hex）或
        ///     声明长度超容量（<see cref="ErrorCode.FrameTooLarge" />）；
        ///     任何模式下：EOF（<see cref="ErrorCode.ConnectionLost" />）与超时
        ///     （<see cref="ErrorCode.Timeout" />）由传输层原样传播。
        /// </exception>
        public async ValueTask<byte[]> ReadFrameAsync(CancellationToken ct = default)
        {
            await _transactionLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                return await ReadFrameCoreAsync(ct).ConfigureAwait(false);
            }
            finally
            {
                _transactionLock.Release();
            }
        }

        /// <summary>
        ///     原子收发事务：发送请求并等待完整响应帧，全程持事务锁。
        /// </summary>
        /// <remarks>
        ///     这是 Device 层 <c>SendReceiveAsync</c> 的迁移形态：旧路径靠传输 ioLock 原子收发，
        ///     本方法把"发+收帧"绑成一个事务，保证并发调用下请求-响应严格配对。
        ///     发送用 <c>SendAsync(ReadOnlySpan)</c> 零拷贝路径。
        ///     异常时锁必然释放（finally），后续事务不被卡死——有专项测试锁定。
        /// </remarks>
        /// <param name="request">请求帧（由 codec.Encode 产出）</param>
        /// <param name="ct">取消令牌</param>
        /// <returns>响应帧：精确长度 owned byte[]，可安全存入 DataValue.RawValue</returns>
        public async ValueTask<byte[]> SendAndReceiveFrameAsync(ReadOnlyMemory<byte> request, CancellationToken ct = default)
        {
            await _transactionLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                _codec.SetPendingRequest(request);
                await _transport.SendAsync(request.Span, ct).ConfigureAwait(false);
                return await ReadFrameCoreAsync(ct).ConfigureAwait(false);
            }
            finally
            {
                _transactionLock.Release();
            }
        }

        private async ValueTask<byte[]> ReadFrameCoreAsync(CancellationToken ct)
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();

                if (_held < _codec.MinimumHeaderSize)
                {
                    await FillMoreAsync(ct).ConfigureAwait(false);
                    continue;
                }

                int frameLength = _codec.GetFrameLength(BufferSpan, _held);

                if (frameLength == FrameFraming.NeedMoreData)
                {
                    if (_held >= _capacity)
                    {
                        HandleFramingFailure(ErrorCode.FrameTooLarge,
                            $"no frame boundary within receive capacity {_capacity} bytes");
                        continue;
                    }

                    await FillMoreAsync(ct).ConfigureAwait(false);
                    continue;
                }

                if (frameLength <= FrameFraming.Desynchronized || frameLength < _codec.MinimumHeaderSize)
                {
                    HandleFramingFailure(ErrorCode.InvalidFrame,
                        $"bytes do not begin a {_codec.ProtocolName} frame (length signal {frameLength})");
                    continue;
                }

                if (frameLength > _capacity)
                {
                    HandleFramingFailure(ErrorCode.FrameTooLarge,
                        $"declared frame length {frameLength} exceeds receive capacity {_capacity}");
                    continue;
                }

                if (_held < frameLength)
                {
                    await FillToAsync(frameLength, ct).ConfigureAwait(false);
                    continue;
                }

                byte[] frame = BufferSpan.Slice(0, frameLength).ToArray();
                Consume(frameLength);
                return frame;
            }
        }


        private ReadOnlySpan<byte> BufferSpan => (_buffer ??= []).AsSpan(0, _held);

        private async ValueTask FillMoreAsync(CancellationToken ct)
        {
            if (_transport.IsMessageOriented)
            {
                EnsureBuffer(_capacity);
                int n = await _transport.ReceiveAsync(_buffer.AsMemory(_held), ct).ConfigureAwait(false);
                if (n <= 0)
                {
                    throw new TransportException(ErrorCode.ConnectionLost,
                        $"no datagram received on {_transport.ConnectionToken}");
                }

                _held += n;
                return;
            }

            EnsureBuffer(Math.Min(_capacity, Math.Max(_held + 1, InitialStreamBuffer)));
            await _transport.ReadExactAsync(_buffer.AsMemory(_held, 1), 1, ct).ConfigureAwait(false);
            _held += 1;
        }

        private async ValueTask FillToAsync(int frameLength, CancellationToken ct)
        {
            if (_transport.IsMessageOriented)
            {
                while (_held < frameLength)
                {
                    await FillMoreAsync(ct).ConfigureAwait(false);
                }

                return;
            }

            EnsureBuffer(frameLength);
            int need = frameLength - _held;
            await _transport.ReadExactAsync(_buffer.AsMemory(_held, need), need, ct).ConfigureAwait(false);
            _held += need;
        }

        private void HandleFramingFailure(ErrorCode code, string reason)
        {
            if (_mode == FramingFailureMode.Throw)
            {
                throw new TransportException(code,
                    $"{reason} on {_transport.ConnectionToken}; leading bytes: {HexDump()}");
            }

            int discarded = Resynchronize();
            _ = discarded;
        }

        private int Resynchronize()
        {
            byte[]? magic = _codec.ResyncMagicBytes;
            if (magic is { Length: > 0 })
            {
                for (int i = 1; i + magic.Length <= _held; i++)
                {
                    if (MatchesAt(i, magic))
                    {
                        Consume(i);
                        return i;
                    }
                }

                int discard = Math.Max(1, _held - (magic.Length - 1));
                Consume(discard);
                return discard;
            }

            Consume(1);
            return 1;
        }

        private bool MatchesAt(int index, byte[] magic)
        {
            for (int j = 0; j < magic.Length; j++)
            {
                if (_buffer![index + j] != magic[j])
                {
                    return false;
                }
            }

            return true;
        }

        private void Consume(int n)
        {
            if (n <= 0)
            {
                return;
            }

            int remaining = _held - n;
            if (remaining > 0)
            {
                Array.Copy(_buffer!, n, _buffer!, 0, remaining);
            }

            _held = remaining;
        }

        private void EnsureBuffer(int size)
        {
            if (_buffer is not null && _buffer.Length >= size)
            {
                return;
            }

            int doubled = (_buffer?.Length ?? 0) * 2;
            int target = Math.Min(_capacity, Math.Max(size, Math.Max(doubled, InitialStreamBuffer)));
            if (target < size)
            {
                throw new TransportException(ErrorCode.FrameTooLarge,
                    $"cannot buffer {size} bytes within receive capacity {_capacity}");
            }

            byte[] grown = new byte[target];
            if (_buffer is not null && _held > 0)
            {
                Array.Copy(_buffer, grown, _held);
            }

            _buffer = grown;
        }

        private string HexDump()
        {
            int n = Math.Min(_held, MaxHexDumpBytes);
            if (n == 0)
            {
                return "(empty)";
            }

            return Convert.ToHexString(_buffer!.AsSpan(0, n));
        }

        /// <summary>
        ///     释放事务锁。Device 持有 FrameReader 时应在其 DisposeAsync 中调用
        ///     （<see cref="SemaphoreSlim" /> 是 IDisposable；不释放不会泄漏内核对象
        ///     直到 GC，但显式释放是正确做法，且能在锁被误持时尽早暴露）。
        /// </summary>
        public void Dispose() => _transactionLock.Dispose();
    }
}

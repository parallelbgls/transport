using System.Buffers;
using System.Buffers.Binary;
using Microsoft.Extensions.Logging;
using Transport.Configuration;
using Transport.Modbus.Configuration;

namespace Transport.Modbus
{

    /// <summary>
    ///     Modbus 设备实现
    /// </summary>
    public class ModbusDevice : IDevice
    {
        private readonly ITransport _transport;
        private readonly IProtocolCodec _codec;
        private readonly ILogger<ModbusDevice> _logger;
        private readonly IAddressMerger _addressMerger;
        private readonly byte _slaveAddress;
        private readonly ModbusDataFormat _dataFormat;

        private readonly bool _addressStartWithZero;

        private bool _disposed;

        private readonly FrameReader? _frameReader;

        private readonly bool _splitOversizedReads;

        private readonly int _registerReadBatchLength;

        /// <summary>
        ///     初始化 Modbus 设备
        /// </summary>
        /// <param name="deviceId">设备 ID</param>
        /// <param name="name">设备名称</param>
        /// <param name="transport">传输层</param>
        /// <param name="codec">协议编解码器</param>
        /// <param name="logger">日志</param>
        /// <param name="addressMerger">地址合并策略（默认 <see cref="AutoAddressMerger.Default" />）</param>
        /// <param name="slaveAddress">从站地址</param>
        /// <param name="endian">端格式</param>
        /// <param name="splitOversizedReads">
        ///     单次读取超协议上限时是否自动分片（默认 <c>false</c> = fail-fast 返回错误，不发非法帧）
        /// </param>
        /// <param name="registerReadBatchLength">
        ///     寄存器区读取分批长度（默认 <see cref="ModbusProtocolLimits.MaxRegisterReadQuantity" />）；
        ///     超出 [1, 125] 的部分会被 clamp —— 本旋钮只能收紧，不能把规范上限放宽
        /// </param>
        /// <param name="addressStartWithZero">
        ///     地址基址：<c>true</c>（默认）= 地址从 0 开始原样上线；<c>false</c> = 逻辑地址从 1 开始，下发前减 1
        /// </param>
        /// <remarks>
        ///     <paramref name="endian" /> 是遗留的两态参数（大端族 → ABCD，小端族 → DCBA）；
        ///     需要 BADC / CDAB 时用 <paramref name="dataFormat" /> 显式指定，它优先于 <paramref name="endian" />。
        ///     <paramref name="addressStartWithZero" /> 默认 <c>true</c>（地址从 0 开始，原样上线）；
        ///     置 <c>false</c> 时逻辑地址从 1 开始，下发前统一减 1（与 HSL <c>AddressStartWithZero = false</c> 同构）。
        /// </remarks>
        public ModbusDevice(
            string deviceId,
            string name,
            ITransport transport,
            IProtocolCodec codec,
            ILogger<ModbusDevice> logger,
            IAddressMerger? addressMerger = null,
            byte slaveAddress = 1,
            Endian endian = Endian.BigEndianLsb,
            bool splitOversizedReads = false,
            int registerReadBatchLength = ModbusProtocolLimits.MaxRegisterReadQuantity,
            ModbusDataFormat? dataFormat = null,
            bool addressStartWithZero = true)
        {
            ArgumentNullException.ThrowIfNull(deviceId);
            ArgumentNullException.ThrowIfNull(name);
            ArgumentNullException.ThrowIfNull(transport);
            ArgumentNullException.ThrowIfNull(codec);
            ArgumentNullException.ThrowIfNull(logger);

            DeviceId = deviceId;
            Name = name;
            _transport = transport;
            _codec = codec;
            _logger = logger;
            _addressMerger = addressMerger ?? AutoAddressMerger.Default;
            _slaveAddress = slaveAddress;
            _dataFormat = dataFormat ?? FromEndian(endian);
            _splitOversizedReads = splitOversizedReads;
            _registerReadBatchLength = Math.Clamp(registerReadBatchLength, 1, ModbusProtocolLimits.MaxRegisterReadQuantity);
            _addressStartWithZero = addressStartWithZero;
            _frameReader = codec.SupportsLengthDrivenFraming
                ? new FrameReader(transport, codec)
                : null;
        }

        /// <summary>
        ///     传输层 —— 供**协议变体**子类做自定义握手/事务用。
        /// </summary>
        protected ITransport Transport => _transport;

        /// <summary>从站地址 —— 协议变体的握手帧通常要回填站号。</summary>
        protected byte SlaveAddress => _slaveAddress;

        /// <summary>
        ///     长度驱动收发器；codec 无成帧能力（<see cref="IProtocolCodec.SupportsLengthDrivenFraming"/>
        ///     为 false）时为 <c>null</c>，此时 <see cref="TransceiveAsync"/> 走池化回退路径。
        /// </summary>
        protected FrameReader? FrameReader => _frameReader;

        /// <summary>已释放则抛 <see cref="ObjectDisposedException"/>。</summary>
        protected void EnsureNotDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

        /// <remarks>
        ///     <c>protected virtual</c>：南京自动化 DCS 是 Modbus TCP 的非标准变体 ——
        ///     应答前可能先到一帧 6 字节状态帧，子类需要「取到一帧后丢弃状态帧、补收数据帧」的钩子。
        ///     默认实现（发送 + 收一帧）与之前逐字节相同。
        /// </remarks>
        /// <summary>
        ///     发送请求并接收响应帧 —— 按 codec 能力标志分发：
        ///     有定帧能力走 <see cref="FrameReader.SendAndReceiveFrameAsync" />（原子事务 +
        ///     长度驱动精确成帧），否则走 <c>SendAsync</c>+<c>ReceiveAsync(Memory)</c> 池化单发单收
        ///     （50ms inter-byte 启发式，档2/档3 改造完成后自动切换）。
        /// </summary>
        protected virtual async ValueTask<byte[]> TransceiveAsync(byte[] encoded, CancellationToken ct)
        {
            if (_frameReader is not null)
            {
                return await _frameReader.SendAndReceiveFrameAsync(encoded, ct);
            }

            await _transport.SendAsync(encoded, ct).ConfigureAwait(false);
            byte[] buffer = ArrayPool<byte>.Shared.Rent(_transport.ReceiveCapacity);
            try
            {
                int count = await _transport.ReceiveAsync(buffer, ct).ConfigureAwait(false);
                return buffer.AsSpan(0, count).ToArray();
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        /// <inheritdoc />
        public string DeviceId { get; }

        /// <inheritdoc />
        public string Name { get; }

        /// <inheritdoc />
        public string ProtocolName => _codec.ProtocolName;

        /// <inheritdoc />
        public bool IsConnected => _transport.IsConnected;

        /// <inheritdoc />
        public virtual async Task ConnectAsync(CancellationToken ct = default)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            await _transport.ConnectAsync(ct);
            _logger.LogInformation("Modbus device {DeviceId} connected", DeviceId);
        }

        /// <inheritdoc />
        public async Task DisconnectAsync(CancellationToken ct = default)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            await _transport.DisconnectAsync(ct);
            _logger.LogInformation("Modbus device {DeviceId} disconnected", DeviceId);
        }

        /// <inheritdoc />
        public async Task<ReadResult> ReadAsync(IEnumerable<AddressDescriptor> addresses, CancellationToken ct = default)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            IReadOnlyList<AddressDescriptor> addressList = addresses as IReadOnlyList<AddressDescriptor>
                           ?? addresses.ToList();

            if (addressList.Count == 0)
                return ReadResult.CreateSuccess(new Dictionary<string, DataValue>());

            try
            {
                foreach (AddressDescriptor address in addressList)
                {
                    ValidateAddress(address);
                }

                IReadOnlyList<ReadPlan> plans = _addressMerger.Merge(addressList);

                Dictionary<string, DataValue> values = new Dictionary<string, DataValue>();
                foreach (ReadPlan plan in plans)
                {
                    ReadResult? planFailure = await ReadPlanIntoAsync(plan, values, ct).ConfigureAwait(false);
                    if (planFailure is not null)
                    {
                        return planFailure;
                    }
                }

                return ReadResult.CreateSuccess(values);
            }
            catch (TransportException tex)
            {
                _logger.LogError(tex, "Modbus read rejected for device {DeviceId}", DeviceId);
                return ReadResult.CreateFailure(
                    TransportError.Create(tex.ErrorCode, tex.Message, tex));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to read from device {DeviceId}", DeviceId);
                return ReadResult.CreateFailure(
                    TransportError.Create(ErrorCode.UnknownError, ex.Message, ex));
            }
        }

        private async Task<ReadResult?> ReadPlanIntoAsync(ReadPlan plan, Dictionary<string, DataValue> values, CancellationToken ct)
        {
            int protocolLimit = ModbusProtocolLimits.GetMaxReadQuantity(plan.Area);
            int batchLimit = ModbusProtocolLimits.IsBitArea(plan.Area) ? protocolLimit : _registerReadBatchLength;

            if (plan.Quantity > protocolLimit && !_splitOversizedReads)
            {
                string message = $"Modbus 单次读取数量超协议上限 (Area={plan.Area}, Start={plan.StartAddress}, " +
                                 $"Qty={plan.Quantity} > {protocolLimit})：规范不允许发出该请求帧。" +
                                 "请缩减 Count，或开启 ModbusDevice.SplitOversizedReads 自动分片。";
                _logger.LogError("{Message}", message);
                return ReadResult.CreateFailure(TransportError.Create(ErrorCode.InvalidParameter, message));
            }

            if (plan.Quantity > batchLimit)
            {
                return await ReadPlanInChunksAsync(plan, batchLimit, values, ct).ConfigureAwait(false);
            }

            ProtocolRequest request = new ProtocolRequest
            {
                FunctionCode = ModbusArea.ReadFunctionCode(plan.Area),
                SlaveAddress = _slaveAddress,
                StartAddress = ToWireAddress(plan.StartAddress),
                Quantity = plan.Quantity
            };

            byte[] encoded = _codec.Encode(request);
            byte[] response = await TransceiveAsync(encoded, ct);
            ProtocolResponse decoded = _codec.Decode(response);

            if (!decoded.IsSuccess)
            {
                _logger.LogError("Merged read failed for area {Area} start {Start} qty {Qty}: {Error}",
                    plan.Area, plan.StartAddress, plan.Quantity, decoded.ErrorCode);
                return ReadResult.CreateFailure(
                    TransportError.Create(ErrorCode.ProtocolError,
                        $"Modbus 合并读取失败 (Area={plan.Area}, Start={plan.StartAddress}, Qty={plan.Quantity}): {decoded.ErrorCode}"));
            }

            foreach (AddressDescriptor member in plan.Members)
            {
                object rawValue = SliceAndExtract(decoded.Data!.Value, member, plan.StartAddress);
                values[member.Id] = CreateDataValue(rawValue, member);
            }

            return null;
        }

        private async Task<ReadResult?> ReadPlanInChunksAsync(ReadPlan plan, int batchLimit, Dictionary<string, DataValue> values, CancellationToken ct)
        {
            bool isBitArea = ModbusProtocolLimits.IsBitArea(plan.Area);
            List<(int Start, int Quantity)> chunks = BuildReadChunks(plan.StartAddress, plan.Quantity, batchLimit);

            int totalBytes = 0;
            foreach ((int Start, int Quantity) chunk in chunks)
            {
                totalBytes += GetPayloadByteCount(isBitArea, chunk.Quantity);
            }

            byte[] combined = new byte[totalBytes];
            int written = 0;

            for (int i = 0; i < chunks.Count; i++)
            {
                (int start, int quantity) = chunks[i];
                string shardTag = $"分片 {i + 1}/{chunks.Count} (分片起址={start}, 分片数量={quantity})";

                ProtocolResponse decoded;
                try
                {
                    ProtocolRequest request = new ProtocolRequest
                    {
                        FunctionCode = ModbusArea.ReadFunctionCode(plan.Area),
                        SlaveAddress = _slaveAddress,
                        StartAddress = ToWireAddress(start),
                        Quantity = quantity
                    };

                    byte[] encoded = _codec.Encode(request);
                    byte[] response = await TransceiveAsync(encoded, ct).ConfigureAwait(false);
                    decoded = _codec.Decode(response);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    return CreateChunkFailure(plan, shardTag, $"收发异常: {ex.Message}", ex);
                }

                if (!decoded.IsSuccess)
                {
                    return CreateChunkFailure(plan, shardTag, $"解码失败: {decoded.ErrorCode}", null);
                }

                ReadOnlyMemory<byte> payload = decoded.Data is { } shardPayload
                    ? shardPayload
                    : ReadOnlyMemory<byte>.Empty;
                if (written + payload.Length > combined.Length)
                {
                    return CreateChunkFailure(plan, shardTag,
                        $"分片载荷超长 (实收 {payload.Length} 字节, 剩余容量 {combined.Length - written} 字节)", null);
                }

                payload.Span.CopyTo(combined.AsSpan(written));
                written += payload.Length;
            }

            if (written != combined.Length)
            {
                return CreateChunkFailure(plan, "拼接", $"分片载荷总长不符 (实收 {written} 字节, 期望 {combined.Length} 字节)", null);
            }

            foreach (AddressDescriptor member in plan.Members)
            {
                object rawValue = SliceAndExtract(combined, member, plan.StartAddress);
                values[member.Id] = CreateDataValue(rawValue, member);
            }

            return null;
        }

        private ReadResult CreateChunkFailure(ReadPlan plan, string shardTag, string detail, Exception? inner)
        {
            string message = $"Modbus 分片读取失败 (Area={plan.Area}, Start={plan.StartAddress}, Qty={plan.Quantity}) — " +
                             $"{shardTag}：{detail}";
            _logger.LogError(inner, "{Message}", message);
            ErrorCode code = inner is TransportException transportException
                ? transportException.ErrorCode
                : ErrorCode.ProtocolError;
            return ReadResult.CreateFailure(TransportError.Create(code, message, inner));
        }

        private static List<(int Start, int Quantity)> BuildReadChunks(int startAddress, int quantity, int batchLimit)
        {
            List<(int Start, int Quantity)> chunks = new List<(int Start, int Quantity)>();
            int address = startAddress;
            int remaining = quantity;

            while (remaining > 0)
            {
                int take = Math.Min(remaining, batchLimit);
                chunks.Add((address, take));
                address += take;
                remaining -= take;
            }

            return chunks;
        }

        private static int GetPayloadByteCount(bool isBitArea, int quantity) =>
            isBitArea ? (quantity + 7) / 8 : quantity * 2;


        /// <inheritdoc />
        public async Task<WriteResult> WriteAsync(IEnumerable<WriteRequest> writes, CancellationToken ct = default)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            IReadOnlyList<WriteRequest> writeList = writes as IReadOnlyList<WriteRequest> ?? writes.ToList();
            Dictionary<string, bool> itemResults = new Dictionary<string, bool>();

            try
            {
                foreach (WriteRequest write in writeList)
                {
                    ValidateAddress(write.Address);
                    ValidateWritable(write.Address);
                }

                foreach (WriteRequest write in writeList)
                {
                    if (IsRegisterBitWrite(write.Address))
                    {
                        itemResults[write.Address.Id] = await WriteRegisterBitAsync(write, ct).ConfigureAwait(false);
                        continue;
                    }

                    ProtocolRequest request = CreateWriteRequest(write);
                    byte[] encoded = _codec.Encode(request);
                    byte[] response = await TransceiveAsync(encoded, ct);
                    ProtocolResponse decoded = _codec.Decode(response);

                    itemResults[write.Address.Id] = decoded.IsSuccess;
                }

                return WriteResult.CreateSuccess(itemResults);
            }
            catch (TransportException tex)
            {
                _logger.LogError(tex, "Modbus write rejected for device {DeviceId}", DeviceId);
                return WriteResult.CreateFailure(
                    TransportError.Create(tex.ErrorCode, tex.Message, tex));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to write to device {DeviceId}", DeviceId);
                return WriteResult.CreateFailure(
                    TransportError.Create(ErrorCode.UnknownError, ex.Message, ex));
            }
        }

        /// <summary>
        ///     raw 通道：发送一条**原始 PDU**（功能码起始），返回校验过的响应 PDU 与完整 ADU。
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         6 个高频读/写功能码与 FC16/FC17 两个类型化方法之外，所有功能码
        ///         （FC07/08/0B/0C/11/12/17/20/21/24/2B…）都走这里：调用方自带 PDU 字节，框架层只做
        ///         ADU 包装（TCP MBAP / RTU CRC16 / ASCII LRC+hex）、收发，以及**帧层校验**
        ///         （从站地址与事务号配对、CRC/LRC、功能码回显）。
        ///     </para>
        ///     <para>
        ///         🔴 不做引擎解码 —— 响应 PDU 原样返回。引擎/上游语料尚未覆盖的响应形状（例如
        ///         FC21 写文件记录响应：上游语料的 <c>recordData</c> 长度表达式少一个 <c>*2</c>，
        ///         见证据目录 F-6 金帧报告的 R2）因此仍可用，代价是调用方自己解释 PDU 语义。
        ///     </para>
        /// </remarks>
        /// <param name="pdu">功能码起始的 PDU（1..253 字节）</param>
        /// <param name="ct">取消令牌</param>
        /// <returns>响应：<see cref="ModbusRawResponse.Pdu" /> 为剥壳后的 PDU，<see cref="ModbusRawResponse.Frame" /> 为线上原样 ADU</returns>
        /// <exception cref="TransportException">
        ///     <see cref="ErrorCode.InvalidParameter" />：PDU 长度非法；
        ///     <see cref="ErrorCode.InvalidFrame" />：响应帧结构/配对号/功能码不符；
        ///     <see cref="ErrorCode.ChecksumMismatch" />：CRC / LRC 失配；
        ///     <see cref="ErrorCode.UnsupportedFunction" />：codec 未实现 <see cref="IModbusRawFrameCodec" />
        /// </exception>
        public async Task<ModbusRawResponse> TransceiveRawAsync(ReadOnlyMemory<byte> pdu, CancellationToken ct = default)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            IModbusRawFrameCodec rawCodec = RawCodec;
            byte[] frame = rawCodec.WrapPdu(pdu.Span, _slaveAddress);
            byte[] response = await TransceiveAsync(frame, ct).ConfigureAwait(false);
            ModbusRawResponse raw = rawCodec.UnwrapPdu(frame, response);
            EnsureFunctionCodeMatches(pdu.Span, raw);
            return raw;
        }

        /// <summary>
        ///     FC16 掩码写保持寄存器：目标值 = (当前值 AND <paramref name="andMask" />) OR
        ///     (<paramref name="orMask" /> AND (NOT <paramref name="andMask" />))。
        /// </summary>
        /// <param name="address">目标寄存器地址</param>
        /// <param name="andMask">AND 掩码</param>
        /// <param name="orMask">OR 掩码</param>
        /// <param name="ct">取消令牌</param>
        /// <returns>true = 设备响应成功且回显的地址/掩码与请求逐字段相等</returns>
        /// <exception cref="TransportException">协议错误（异常响应）或回显不一致</exception>
        public async Task<bool> MaskWriteRegisterAsync(
            ushort address, ushort andMask, ushort orMask, CancellationToken ct = default)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            ProtocolRequest request = new()
            {
                FunctionCode = 0x16,
                SlaveAddress = _slaveAddress,
                StartAddress = ToWireAddress(address),
                Quantity = 1,
                Extensions = new Dictionary<string, object>
                {
                    ["referenceAddress"] = ToWireAddress(address),
                    ["andMask"] = (int)andMask,
                    ["orMask"] = (int)orMask
                }
            };

            ProtocolResponse decoded = await SendTypedRequestAsync(request, ct).ConfigureAwait(false);

            if (!EchoedValueEquals(decoded.Extensions, "referenceAddress", address)
                || !EchoedValueEquals(decoded.Extensions, "andMask", andMask)
                || !EchoedValueEquals(decoded.Extensions, "orMask", orMask))
            {
                throw new TransportException(ErrorCode.InvalidFrame,
                    $"Modbus FC16 response echo does not match the request (want address {address}, and 0x{andMask:X4}, or 0x{orMask:X4})");
            }

            return true;
        }

        /// <summary>
        ///     FC17（0x17）读写多个保持寄存器：一次事务内先写后读，返回读到的寄存器。
        /// </summary>
        /// <param name="readAddress">读起始地址</param>
        /// <param name="readQuantity">读寄存器数量（1..125）</param>
        /// <param name="writeAddress">写起始地址</param>
        /// <param name="writeValues">写入寄存器值（1..121 个）</param>
        /// <param name="ct">取消令牌</param>
        /// <returns>读到的寄存器值（按 <see cref="ModbusDataFormat" /> 折算回规范大端序后解码）</returns>
        /// <exception cref="TransportException">
        ///     <see cref="ErrorCode.InvalidParameter" />：数量越界；
        ///     <see cref="ErrorCode.ProtocolError" />：设备异常响应；
        ///     <see cref="ErrorCode.DataLengthMismatch" />：响应字节数与读数量不符
        /// </exception>
        public async Task<ushort[]> ReadWriteMultipleRegistersAsync(
            ushort readAddress, ushort readQuantity,
            ushort writeAddress, ReadOnlyMemory<ushort> writeValues,
            CancellationToken ct = default)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (readQuantity is 0 or > 0x7D)
            {
                throw new TransportException(ErrorCode.InvalidParameter,
                    $"FC23 read quantity must be 1..125 (got {readQuantity})");
            }

            if (writeValues.Length is 0 or > 0x79)
            {
                throw new TransportException(ErrorCode.InvalidParameter,
                    $"FC23 write quantity must be 1..121 (got {writeValues.Length})");
            }

            byte[] writeData = new byte[writeValues.Length * 2];
            Span<byte> canonicalRegister = stackalloc byte[2];
            for (int i = 0; i < writeValues.Length; i++)
            {
                BinaryPrimitives.WriteUInt16BigEndian(canonicalRegister, writeValues.Span[i]);
                ApplyDataFormat(canonicalRegister, writeData.AsSpan(i * 2, 2), _dataFormat);
            }

            ProtocolRequest request = new()
            {
                FunctionCode = 0x17,
                SlaveAddress = _slaveAddress,
                StartAddress = ToWireAddress(readAddress),
                Quantity = readQuantity,
                WriteData = writeData,
                Extensions = new Dictionary<string, object>
                {
                    ["readStartingAddress"] = ToWireAddress(readAddress),
                    ["writeStartingAddress"] = ToWireAddress(writeAddress),
                    ["writeQuantity"] = writeValues.Length
                }
            };

            ProtocolResponse decoded = await SendTypedRequestAsync(request, ct).ConfigureAwait(false);

            if (decoded.Data is not { } data)
            {
                throw new TransportException(ErrorCode.DataLengthMismatch,
                    "FC23 response carries no register data");
            }

            int expectedBytes = readQuantity * 2;
            if (data.Length != expectedBytes)
            {
                throw new TransportException(ErrorCode.DataLengthMismatch,
                    $"FC23 response carries {data.Length} data bytes, expected {expectedBytes} for {readQuantity} registers");
            }

            ushort[] registers = new ushort[readQuantity];
            Span<byte> canonicalRead = stackalloc byte[2];
            for (int i = 0; i < readQuantity; i++)
            {
                ApplyDataFormat(data.Span.Slice(i * 2, 2), canonicalRead, _dataFormat);
                registers[i] = BinaryPrimitives.ReadUInt16BigEndian(canonicalRead);
            }

            return registers;
        }

        private IModbusRawFrameCodec RawCodec =>
            _codec as IModbusRawFrameCodec
            ?? throw new TransportException(ErrorCode.UnsupportedFunction,
                $"codec '{_codec.ProtocolName}' ({_codec.GetType().Name}) does not implement {nameof(IModbusRawFrameCodec)}; raw transceive is available on the built-in Modbus TCP/RTU/ASCII codecs only");

        private static void EnsureFunctionCodeMatches(ReadOnlySpan<byte> requestPdu, ModbusRawResponse response)
        {
            if (requestPdu.Length == 0)
            {
                return;
            }

            byte requested = (byte)(requestPdu[0] & 0x7F);
            if (response.FunctionCode != requested)
            {
                throw new TransportException(ErrorCode.InvalidFrame,
                    $"Modbus response function code 0x{response.FunctionCode:X2} does not answer request 0x{requested:X2}");
            }
        }

        private async Task<ProtocolResponse> SendTypedRequestAsync(ProtocolRequest request, CancellationToken ct)
        {
            byte[] encoded = _codec.Encode(request);
            byte[] response = await TransceiveAsync(encoded, ct).ConfigureAwait(false);
            ProtocolResponse decoded = _codec.Decode(response);

            if (!decoded.IsSuccess)
            {
                throw new TransportException(ErrorCode.ProtocolError,
                    $"Modbus FC0x{request.FunctionCode:X2} request failed: error code {decoded.ErrorCode}");
            }

            return decoded;
        }

        private static bool EchoedValueEquals(Dictionary<string, object>? extensions, string key, ushort expected)
        {
            if (extensions is null || !extensions.TryGetValue(key, out object? value) || value is null)
            {
                return false;
            }

            return Convert.ToUInt32(value, System.Globalization.CultureInfo.InvariantCulture) == expected;
        }

        /// <inheritdoc />
        public async ValueTask DisposeAsync()
        {
            if (_disposed) return;
            _disposed = true;

            _frameReader?.Dispose();
            await _transport.DisposeAsync();
            _logger.LogInformation("Modbus device {DeviceId} disposed", DeviceId);
        }

        private object SliceAndExtract(ReadOnlyMemory<byte> blockData, AddressDescriptor member, int blockStartAddress)
        {
            if (ModbusArea.IsRegister(member.Area))
            {
                int byteOffset = (member.Address - blockStartAddress) * 2;
                if (member.DataType == DataType.Bool && member.Count == 1)
                {
                    Span<byte> canonicalRegister = stackalloc byte[2];
                    ApplyDataFormat(blockData.Span.Slice(byteOffset, 2), canonicalRegister, _dataFormat);
                    ushort registerValue = BinaryPrimitives.ReadUInt16BigEndian(canonicalRegister);
                    return ((registerValue >> member.BitAddress) & 1) != 0;
                }
                int byteSize = AddressMergerHelper.GetRegisterCount(member) * 2;

                ReadOnlyMemory<byte> slice = blockData.Slice(byteOffset, byteSize);
                return ExtractValue(slice, member);
            }
            else
            {
                int bitOffset = member.Address - blockStartAddress;

                if (member.Count == 1)
                {
                    int bytePosition = bitOffset / 8;
                    int bitInByte = bitOffset % 8;
                    return (blockData.Span[bytePosition] & (1 << bitInByte)) != 0;
                }

                bool[] result = new bool[member.Count];
                for (int i = 0; i < member.Count; i++)
                {
                    int bitPos = bitOffset + i;
                    int bp = bitPos / 8;
                    int bb = bitPos % 8;
                    result[i] = (blockData.Span[bp] & (1 << bb)) != 0;
                }
                return result;
            }
        }

        private static DataValue CreateDataValue(object rawValue, AddressDescriptor descriptor)
        {
            if (rawValue is string)
            {
                return new DataValue
                {
                    RawValue = rawValue,
                    ScaledValue = 0,
                    Descriptor = descriptor
                };
            }

            return DataValue.Create(rawValue, descriptor);
        }

        private void ValidateAddress(AddressDescriptor address)
        {
            ArgumentNullException.ThrowIfNull(address);

            string area = ModbusArea.Normalize(address.Area);

            if (address.Count < 1)
            {
                throw new TransportException(ErrorCode.InvalidParameter,
                    $"Address '{address.Id}' has Count={address.Count}; Modbus requires Count >= 1.");
            }

            int minAddress = _addressStartWithZero ? 0 : 1;
            int maxAddress = _addressStartWithZero ? 0xFFFF : 0x10000;

            if (address.Address < minAddress || address.Address > maxAddress)
            {
                throw new TransportException(ErrorCode.AddressOutOfRange,
                    $"Address '{address.Id}' = {address.Address} is out of the Modbus range " +
                    $"[{minAddress}, {maxAddress}] (addressStartWithZero={_addressStartWithZero}).");
            }

            if (address.BitAddress is < 0 or > 15)
            {
                throw new TransportException(ErrorCode.AddressOutOfRange,
                    $"Address '{address.Id}' has BitAddress={address.BitAddress}; a Modbus register carries bits 0..15.");
            }

            if (address.BitAddress == 0)
            {
                return;
            }

            if (ModbusArea.IsBitArea(area))
            {
                throw new TransportException(ErrorCode.InvalidParameter,
                    $"Address '{address.Id}' is in bit area '{area}' and must not set BitAddress=" +
                    $"{address.BitAddress}; the address itself already denotes one bit.");
            }

            if (address.DataType != DataType.Bool)
            {
                throw new TransportException(ErrorCode.DataTypeNotSupported,
                    $"Address '{address.Id}' sets BitAddress={address.BitAddress} but DataType={address.DataType}; " +
                    "bit addressing requires DataType.Bool.");
            }

            if (address.Count != 1)
            {
                throw new TransportException(ErrorCode.InvalidParameter,
                    $"Address '{address.Id}' sets BitAddress={address.BitAddress} with Count={address.Count}; " +
                    "bit addressing requires Count = 1.");
            }
        }

        private static void ValidateWritable(AddressDescriptor address)
        {
            if (!ModbusArea.IsWritable(address.Area))
            {
                throw new TransportException(ErrorCode.WriteNotAllowed,
                    $"Address '{address.Id}' is in area '{ModbusArea.Normalize(address.Area)}' which is read-only; " +
                    "writable areas are 0X (coils) and 4X (holding registers).");
            }
        }

        private int ToWireAddress(int logicalAddress)
        {
            return _addressStartWithZero ? logicalAddress : logicalAddress - 1;
        }

        private static bool IsRegisterBitWrite(AddressDescriptor address)
        {
            return ModbusArea.Normalize(address.Area) == ModbusArea.HoldingRegister
                && address.DataType == DataType.Bool
                && address.Count == 1;
        }

        private async Task<bool> WriteRegisterBitAsync(WriteRequest write, CancellationToken ct)
        {
            AddressDescriptor address = write.Address;
            int wireAddress = ToWireAddress(address.Address);
            bool desired = Convert.ToBoolean(write.Value);

            byte[] readFrame = await TransceiveAsync(
                _codec.Encode(new ProtocolRequest
                {
                    FunctionCode = 0x03,
                    SlaveAddress = _slaveAddress,
                    StartAddress = wireAddress,
                    Quantity = 1
                }), ct).ConfigureAwait(false);
            ProtocolResponse current = _codec.Decode(readFrame);

            if (!current.IsSuccess || current.Data is null || current.Data.Value.Length < 2)
            {
                _logger.LogError("Bit write read-back failed for address {AddressId}: {ErrorCode}",
                    address.Id, current.ErrorCode);
                return false;
            }

            Span<byte> canonicalRegister = stackalloc byte[2];
            ApplyDataFormat(current.Data.Value.Span[..2], canonicalRegister, _dataFormat);
            ushort registerValue = BinaryPrimitives.ReadUInt16BigEndian(canonicalRegister);
            ushort mask = (ushort)(1 << address.BitAddress);
            ushort updated = desired
                ? (ushort)(registerValue | mask)
                : (ushort)(registerValue & ~mask);

            Span<byte> canonicalPayload = stackalloc byte[2];
            BinaryPrimitives.WriteUInt16BigEndian(canonicalPayload, updated);
            byte[] payload = new byte[2];
            ApplyDataFormat(canonicalPayload, payload, _dataFormat);

            byte[] writeFrame = await TransceiveAsync(
                _codec.Encode(new ProtocolRequest
                {
                    FunctionCode = 0x10,
                    SlaveAddress = _slaveAddress,
                    StartAddress = wireAddress,
                    Quantity = 1,
                    WriteData = payload
                }), ct).ConfigureAwait(false);

            return _codec.Decode(writeFrame).IsSuccess;
        }

        private ProtocolRequest CreateWriteRequest(WriteRequest write)
        {
            AddressDescriptor address = write.Address;
            object value = write.Value;

            bool isCoil = ModbusArea.Normalize(address.Area) == ModbusArea.Coil;

            bool isArray = value is Array;
            byte[] writeData = ConvertToBytes(value, address.DataType);

            byte functionCode;

            if (isCoil)
            {
                functionCode = isArray ? (byte)0x0F : (byte)0x05;

                if (functionCode == 0x05 && writeData.Length == 1)
                {
                    writeData = writeData[0] != 0
                        ? new byte[] { 0xFF, 0x00 }
                        : new byte[] { 0x00, 0x00 };
                }
            }
            else
            {
                writeData = NormalizeRegisterWriteData(writeData);
                functionCode = (isArray || writeData.Length > 2) ? (byte)0x10 : (byte)0x06;
            }

            return new ProtocolRequest
            {
                FunctionCode = functionCode,
                SlaveAddress = _slaveAddress,
                StartAddress = ToWireAddress(address.Address),
                Quantity = isCoil
                    ? (isArray ? ((Array)value).Length : 1)
                    : Math.Max(1, writeData.Length / 2),
                WriteData = writeData
            };
        }

        private static byte[] NormalizeRegisterWriteData(byte[] writeData)
        {
            if (writeData.Length == 1)
            {
                return [writeData[0], 0x00];
            }

            if ((writeData.Length & 1) == 0)
            {
                return writeData;
            }

            byte[] padded = new byte[writeData.Length + 1];
            Array.Copy(writeData, padded, writeData.Length);
            return padded;
        }

        private object ExtractValue(ReadOnlyMemory<byte> data, AddressDescriptor address)
        {
            if (data.Length == 0)
            {
                return 0;
            }

            int count = Math.Max(1, address.Count);

            if (address.DataType == DataType.Bool)
            {
                if (count == 1)
                {
                    return data.Span[0] != 0;
                }

                int boolBytes = (count + 7) / 8;
                if (data.Length < boolBytes)
                {
                    throw new TransportException(ErrorCode.DataConversionFailed,
                        $"Insufficient data for {count} bool values: need {boolBytes} bytes, got {data.Length}");
                }

                bool[] bits = new bool[count];
                for (int i = 0; i < count; i++)
                {
                    bits[i] = (data.Span[i / 8] & (1 << (i % 8))) != 0;
                }
                return bits;
            }

            if (address.DataType == DataType.String)
            {
                return System.Text.Encoding.ASCII.GetString(data.Span);
            }

            if (address.DataType == DataType.Bytes)
            {
                return data.ToArray();
            }

            if (!address.DataType.IsFixedSize())
            {
                throw new TransportException(ErrorCode.DataConversionFailed,
                    $"Unsupported data type '{address.DataType}'");
            }

            int elementSize = address.DataType.GetByteSize();
            int requiredBytes = count * elementSize;
            if (data.Length < requiredBytes)
            {
                throw new TransportException(ErrorCode.DataConversionFailed,
                    $"Insufficient data for {count} {address.DataType} values: need {requiredBytes} bytes, got {data.Length}");
            }

            return address.DataType switch
            {
                DataType.Int8 => ExtractFixedValues(data, count, 1, static canonical => (sbyte)canonical[0]),
                DataType.UInt8 => ExtractFixedValues(data, count, 1, static canonical => canonical[0]),
                DataType.Int16 => ExtractFixedValues(data, count, 2, static canonical => BinaryPrimitives.ReadInt16BigEndian(canonical)),
                DataType.UInt16 => ExtractFixedValues(data, count, 2, static canonical => BinaryPrimitives.ReadUInt16BigEndian(canonical)),
                DataType.Int32 => ExtractFixedValues(data, count, 4, static canonical => BinaryPrimitives.ReadInt32BigEndian(canonical)),
                DataType.UInt32 => ExtractFixedValues(data, count, 4, static canonical => BinaryPrimitives.ReadUInt32BigEndian(canonical)),
                DataType.Float32 => ExtractFixedValues(data, count, 4, static canonical => BinaryPrimitives.ReadSingleBigEndian(canonical)),
                DataType.Int64 => ExtractFixedValues(data, count, 8, static canonical => BinaryPrimitives.ReadInt64BigEndian(canonical)),
                DataType.UInt64 => ExtractFixedValues(data, count, 8, static canonical => BinaryPrimitives.ReadUInt64BigEndian(canonical)),
                DataType.Float64 => ExtractFixedValues(data, count, 8, static canonical => BinaryPrimitives.ReadDoubleBigEndian(canonical)),
                _ => throw new TransportException(ErrorCode.DataConversionFailed,
                    $"Unsupported data type '{address.DataType}'")
            };
        }

        private const int MaxElementSize = 8;

        private delegate T CanonicalReader<T>(ReadOnlySpan<byte> canonical);

        private object ExtractFixedValues<T>(ReadOnlyMemory<byte> data, int count, int elementSize, CanonicalReader<T> reader)
            where T : struct
        {
            Span<byte> canonical = stackalloc byte[MaxElementSize];
            ReadOnlySpan<byte> source = data.Span;

            if (count == 1)
            {
                Span<byte> single = canonical[..elementSize];
                ApplyDataFormat(source[..elementSize], single, _dataFormat);
                return reader(single);
            }

            T[] values = new T[count];
            for (int i = 0; i < count; i++)
            {
                Span<byte> element = canonical[..elementSize];
                ApplyDataFormat(source.Slice(i * elementSize, elementSize), element, _dataFormat);
                values[i] = reader(element);
            }
            return values;
        }

        private byte[] ConvertToBytes(object value, DataType dataType)
        {
            if (dataType == DataType.Bytes && value is byte[] rawBytes)
            {
                return rawBytes;
            }

            if (dataType == DataType.String && value is string text)
            {
                return System.Text.Encoding.ASCII.GetBytes(text);
            }

            if (value is Array array)
            {
                if (dataType == DataType.Bool)
                {
                    int coilCount = array.Length;
                    int byteCount = (coilCount + 7) / 8;
                    byte[] result = new byte[byteCount];
                    for (int i = 0; i < coilCount; i++)
                    {
                        object? item = array.GetValue(i);
                        if (item is bool b && b)
                        {
                            result[i / 8] |= (byte)(1 << (i % 8));
                        }
                    }
                    return result;
                }

                List<byte> list = new List<byte>();
                for (int i = 0; i < array.Length; i++)
                {
                    list.AddRange(ConvertSingleToBytes(array.GetValue(i)!, dataType));
                }
                return list.ToArray();
            }

            return ConvertSingleToBytes(value, dataType);
        }

        private byte[] ConvertSingleToBytes(object value, DataType dataType)
        {
            byte[] canonical = dataType switch
            {
                DataType.Bool => [(byte)(Convert.ToBoolean(value) ? 1 : 0)],
                DataType.Int8 => [(byte)Convert.ToSByte(value)],
                DataType.UInt8 => [Convert.ToByte(value)],
                DataType.Int16 => WriteValue(Convert.ToInt16(value)),
                DataType.UInt16 => WriteValue(Convert.ToUInt16(value)),
                DataType.Int32 => WriteValue(Convert.ToInt32(value)),
                DataType.UInt32 => WriteValue(Convert.ToUInt32(value)),
                DataType.Float32 => WriteValue(Convert.ToSingle(value)),
                DataType.Int64 => WriteValue(Convert.ToInt64(value)),
                DataType.UInt64 => WriteValue(Convert.ToUInt64(value)),
                DataType.Float64 => WriteValue(Convert.ToDouble(value)),
                DataType.Bytes when value is byte[] bytes => bytes,
                _ => throw new TransportException(ErrorCode.DataConversionFailed,
                    $"Cannot convert value to data type '{dataType}'")
            };

            if (dataType == DataType.Bytes || canonical.Length <= 1)
            {
                return canonical;
            }

            byte[] wire = new byte[canonical.Length];
            ApplyDataFormat(canonical, wire, _dataFormat);
            return wire;
        }

        private static byte[] WriteValue(short value)
        {
            byte[] bytes = new byte[2];
            BinaryPrimitives.WriteInt16BigEndian(bytes, value);
            return bytes;
        }

        private static byte[] WriteValue(ushort value)
        {
            byte[] bytes = new byte[2];
            BinaryPrimitives.WriteUInt16BigEndian(bytes, value);
            return bytes;
        }

        private static byte[] WriteValue(int value)
        {
            byte[] bytes = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(bytes, value);
            return bytes;
        }

        private static byte[] WriteValue(uint value)
        {
            byte[] bytes = new byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
            return bytes;
        }

        private static byte[] WriteValue(float value)
        {
            byte[] bytes = new byte[4];
            BinaryPrimitives.WriteSingleBigEndian(bytes, value);
            return bytes;
        }

        private static byte[] WriteValue(long value)
        {
            byte[] bytes = new byte[8];
            BinaryPrimitives.WriteInt64BigEndian(bytes, value);
            return bytes;
        }

        private static byte[] WriteValue(ulong value)
        {
            byte[] bytes = new byte[8];
            BinaryPrimitives.WriteUInt64BigEndian(bytes, value);
            return bytes;
        }

        private static byte[] WriteValue(double value)
        {
            byte[] bytes = new byte[8];
            BinaryPrimitives.WriteDoubleBigEndian(bytes, value);
            return bytes;
        }

        private static void ApplyDataFormat(ReadOnlySpan<byte> source, Span<byte> destination, ModbusDataFormat format)
        {
            if (source.Length <= 1)
            {
                source.CopyTo(destination);
                return;
            }

            bool reverseWordOrder = format is ModbusDataFormat.MidLittleEndian or ModbusDataFormat.LittleEndian;
            bool swapBytesInWord = format is ModbusDataFormat.MidBigEndian or ModbusDataFormat.LittleEndian;
            int wordCount = source.Length / 2;

            for (int word = 0; word < wordCount; word++)
            {
                int sourceOffset = (reverseWordOrder ? wordCount - 1 - word : word) * 2;
                int destinationOffset = word * 2;

                if (swapBytesInWord)
                {
                    destination[destinationOffset] = source[sourceOffset + 1];
                    destination[destinationOffset + 1] = source[sourceOffset];
                }
                else
                {
                    destination[destinationOffset] = source[sourceOffset];
                    destination[destinationOffset + 1] = source[sourceOffset + 1];
                }
            }
        }

        private static ModbusDataFormat FromEndian(Endian endian)
        {
            return endian switch
            {
                Endian.LittleEndianLsb or Endian.LittleEndianMsb => ModbusDataFormat.LittleEndian,
                _ => ModbusDataFormat.BigEndian
            };
        }
    }
}

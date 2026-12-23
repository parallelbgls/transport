using Microsoft.Extensions.Logging;
using Transport.Modbus.Codec;
using Transport.MSpec.Runtime;
using Transport.MSpec.Server;

namespace Transport.Modbus.Server
{
    /// <summary>
    ///     Modbus PDU 处理器（**声明面单轨**：19 条命令全部由 <c>transport/modbus-server.mspec</c> 分派）。
    ///     请求 PDU 由 <c>ModbusCompiledCodec</c>（<c>modbus.mspec</c> 的生成代码）按
    ///     <c>ModbusPDU(response=false)</c> 判别类型解码，响应 PDU（含异常应答）由同一通道按
    ///     <c>ModbusPDU(response=true)</c> 编码 —— 与客户端 codec 共用同一份生成代码与同一份
    ///     STATIC_CALL 处理器（<see cref="ModbusCompiledChannel"/>），消除手写解析与
    ///     mspec 的分叉。
    ///     <para>
    ///         🔴 本类**没有命令分派**：没有「case 名 switch」、也没有按命令码查表的
    ///         C# 字典。「哪条命令归谁处理」只由语料决定 ——
    ///         <see cref="ModbusDeclarationGateway"/> 按 <c>commandMap</c> 归一出 op 名、按 op 的
    ///         <c>effect</c> 执行原语（区间读写 / 登记的宿主扩展点）。
    ///         未声明的判别值不属于声明面：按 profile 错误表的 <c>unknown-command</c> 拒绝（= ILLEGAL_FUNCTION），
    ///         没有第二套手写分支可以回落。
    ///     </para>
    ///     <para>
    ///         🔴 本类**不含任何手写报文拼装**：连 2 字节异常应答（<c>fc|0x80</c> + code）也由生成代码
    ///         编码 <c>ModbusPDUError</c>；`EncodeErrorPdu` 只剩「解不出 / 未声明的 PDU」这类**声明面之外**
    ///         的框架兜底（它们的请求树根本不足以走应答模板）。剩下的 <c>new byte[n]</c> 只出现在值转换
    ///         （寄存器 ⇄ 大端字节串，已随复合命令迁到 <see cref="ModbusCompositeEffects"/>）与框架缓冲
    ///         （socket/串口读缓冲），由 <c>ServerPduByteAssemblyLockTests</c> 静态把关。
    ///     </para>
    /// </summary>
    public class ModbusPduHandler
    {
        private readonly ILogger? _logger;

        private readonly ModbusDeclarationGateway _declaration;

        private readonly ModbusServerCompatibilityOptions? _compatibility;

        public ModbusPduHandler(
            IModbusDataStore dataStore,
            ILogger? logger = null,
            ModbusServerCompatibilityOptions? compatibility = null)
        {
            _logger = logger;
            _compatibility = compatibility;
            _declaration = new ModbusDeclarationGateway(dataStore, logger, compatibility);
        }

        internal ModbusDeclarationGateway Declaration => _declaration;

        internal void WarmUpDeclaration(string driverType) => _declaration.Prime(driverType);

        /// <summary>
        ///     处理 PDU 请求并返回响应 PDU 字节。
        /// </summary>
        /// <remarks>
        ///     纯 PDU 入口把帧补成一条 TCP ADU 再走与 <see cref="ProcessRequestAdu"/> 同一条声明路径
        ///     （外壳字节由编译式通道产出），应答 ADU 再拆回 PDU。
        /// </remarks>
        public byte[] HandlePdu(byte[] pdu)
        {
            if (pdu.Length < 1)
            {
                return EncodeErrorPdu(0, ModbusErrorCode.IllegalFunction);
            }

            byte functionCode = pdu[0];

            try
            {
                switch (_declaration.HandlePdu(pdu, out byte[] declaredPdu))
                {
                    case ModbusDeclarationGateway.PduHandleStatus.Handled:
                    case ModbusDeclarationGateway.PduHandleStatus.Undeclared:
                        return declaredPdu.Length > 0
                            ? declaredPdu
                            : EncodeErrorPdu(functionCode, ModbusErrorCode.IllegalFunction);
                    default:
                        return EncodeErrorPdu(functionCode, ModbusErrorCode.SlaveDeviceFailure);
                }
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Error handling function code 0x{FunctionCode:X2}", functionCode);
                return EncodeErrorPdu(functionCode, ModbusErrorCode.SlaveDeviceFailure);
            }
        }

        internal byte[] EncodeResponsePdu(Dictionary<string, object> values)
        {
            try
            {
                return ModbusCompiledChannel.EncodePdu(values);
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Error encoding response PDU for type {Type}", values.GetValueOrDefault("_type"));
                long fc = MSpecExpressionEvaluator.ToLong(values.GetValueOrDefault("functionFlag"));
                return EncodeErrorPdu((byte)fc, ModbusErrorCode.SlaveDeviceFailure);
            }
        }

        internal byte[] EncodeErrorPdu(byte functionCode, ModbusErrorCode errorCode)
        {
            return ModbusCompiledChannel.EncodePdu(ErrorValues(functionCode, errorCode));
        }

        private static Dictionary<string, object> ErrorValues(byte functionCode, ModbusErrorCode errorCode)
        {
            return new Dictionary<string, object>
            {
                ["_type"] = "ModbusPDUError",
                ["errorFlag"] = true,
                ["functionFlag"] = (int)(functionCode & 0x7F),
                ["exceptionCode"] = ErrorCodeName(errorCode)
            };
        }

        private static string ErrorCodeName(ModbusErrorCode code) =>
            ErrorCodeNames.TryGetValue(code, out string? name) ? name : "ILLEGAL_FUNCTION";

        private static readonly Dictionary<ModbusErrorCode, string> ErrorCodeNames = new()
        {
            [ModbusErrorCode.IllegalFunction] = "ILLEGAL_FUNCTION",
            [ModbusErrorCode.IllegalDataAddress] = "ILLEGAL_DATA_ADDRESS",
            [ModbusErrorCode.IllegalDataValue] = "ILLEGAL_DATA_VALUE",
            [ModbusErrorCode.SlaveDeviceFailure] = "SLAVE_DEVICE_FAILURE",
            [ModbusErrorCode.Acknowledge] = "ACKNOWLEDGE",
            [ModbusErrorCode.SlaveDeviceBusy] = "SLAVE_DEVICE_BUSY",
            [ModbusErrorCode.NegativeAcknowledge] = "NEGATIVE_ACKNOWLEDGE",
            [ModbusErrorCode.MemoryParityError] = "MEMORY_PARITY_ERROR",
            [ModbusErrorCode.GatewayPathUnavailable] = "GATEWAY_PATH_UNAVAILABLE",
            [ModbusErrorCode.GatewayTargetDeviceFailedToRespond] = "GATEWAY_TARGET_DEVICE_FAILED_TO_RESPOND"
        };

        private static long L(Dictionary<string, object?> dict, string key)
        {
            return dict.TryGetValue(key, out object? v) ? MSpecExpressionEvaluator.ToLong(v) : 0;
        }

        internal static (int startAddress, int quantity) ExtractRequestInfo(Dictionary<string, object?> pdu)
        {
            if (pdu is null || pdu.Count == 0) return (0, 0);

            string typeName = pdu.GetValueOrDefault("_type") as string ?? "";
            if (typeName.Length == 0 || !typeName.EndsWith("Request")) return (0, 0);

            int startAddress = (int)(
                pdu.TryGetValue("startingAddress", out object? sa) ? MSpecExpressionEvaluator.ToLong(sa) :
                pdu.TryGetValue("readStartingAddress", out object? rsa) ? MSpecExpressionEvaluator.ToLong(rsa) :
                pdu.TryGetValue("address", out object? a) ? MSpecExpressionEvaluator.ToLong(a) :
                pdu.TryGetValue("referenceAddress", out object? ra) ? MSpecExpressionEvaluator.ToLong(ra) :
                pdu.TryGetValue("fifoPointerAddress", out object? fa) ? MSpecExpressionEvaluator.ToLong(fa) : 0);

            int quantity = (int)(
                pdu.TryGetValue("quantity", out object? q) ? MSpecExpressionEvaluator.ToLong(q) :
                pdu.TryGetValue("readQuantity", out object? rq) ? MSpecExpressionEvaluator.ToLong(rq) :
                typeName is "ModbusPDUWriteSingleCoilRequest"
                    or "ModbusPDUWriteSingleRegisterRequest"
                    or "ModbusPDUMaskWriteHoldingRegisterRequest" ? 1 : 0);

            return (startAddress, quantity);
        }

        internal sealed class AduProcessingResult
        {
            public required byte UnitId { get; init; }
            public required byte FunctionCode { get; init; }
            public required int StartAddress { get; init; }
            public required int Quantity { get; init; }
            public required byte[] ResponseFrame { get; init; }
            public required bool IsErrorResponse { get; init; }
            public required byte ErrorCode { get; init; }
        }

        internal AduProcessingResult ProcessRequestAdu(string driverType, byte[] frame)
        {
            Dictionary<string, object?> adu = ModbusCompiledChannel.DecodeAdu(frame, driverType);

            bool isTcp = string.Equals(driverType, ModbusDeclarationGateway.TcpDriver, StringComparison.Ordinal);
            string? aduCaseName = adu.GetValueOrDefault("_type") as string;
            if (string.IsNullOrEmpty(aduCaseName))
            {
                throw new InvalidOperationException("ModbusADU decode produced no _type case name; modbus.mspec 与 Server 不一致。");
            }

            byte unitId = (byte)L(adu, isTcp ? "unitIdentifier" : "address");
            Dictionary<string, object?> pduDict = adu["pdu"] as Dictionary<string, object?> ?? new Dictionary<string, object?>();
            byte functionCode = (byte)(L(pduDict, "functionFlag") & 0x7F);
            if (pduDict.TryGetValue("errorFlag", out object? ef) && ef is bool errFlag && errFlag)
            {
                functionCode |= 0x80;
            }

            (int startAddress, int quantity) = ExtractRequestInfo(pduDict);

            if (_compatibility?.RequestGate is { } gate
                && !gate(unitId, functionCode, startAddress, quantity))
            {
                string gateReason = "请求闸门拒绝：unit " + unitId
                    + " FC" + functionCode.ToString("X2", System.Globalization.CultureInfo.InvariantCulture)
                    + " 起址 " + startAddress + " 数量 " + quantity + "。";
                _logger?.LogDebug("{Reason}", gateReason);
                MSpecServerResponse rejected = _declaration.RejectDecoded(
                    driverType, adu, MSpecServerErrorKeys.RangeUnavailable, gateReason);
                byte[] rejectedFrame = rejected.Frame.Length > 0
                    ? rejected.Frame
                    : EncodeErrorPdu((byte)(functionCode & 0x7F), ModbusErrorCode.IllegalDataAddress);
                return BuildResult(
                    unitId,
                    functionCode,
                    startAddress,
                    quantity,
                    rejectedFrame,
                    isError: true,
                    (byte)ModbusErrorCode.IllegalDataAddress);
            }

            if (_declaration.TryHandleDecoded(driverType, adu, out MSpecServerResponse declared))
            {
                if (declared.Frame.Length == 0)
                {
                    _logger?.LogError(
                        "声明面处理命令 0x{FunctionCode:X2} 未产出应答帧：{Reason}",
                        functionCode,
                        declared.RejectionReason);
                    return BuildResult(
                        unitId,
                        functionCode,
                        startAddress,
                        quantity,
                        EncodeErrorPdu((byte)(functionCode & 0x7F), ModbusErrorCode.SlaveDeviceFailure),
                        isError: true,
                        (byte)ModbusErrorCode.SlaveDeviceFailure);
                }

                bool isError = !declared.IsSuccess;
                byte errorCode = isError ? ResolveExceptionCode(driverType, declared.Frame) : (byte)0;
                return BuildResult(unitId, functionCode, startAddress, quantity, declared.Frame, isError, errorCode);
            }

            if (declared.Frame.Length == 0)
            {
                _logger?.LogInformation(
                    "命令 0x{FunctionCode:X2} 不在声明面内，且错误面产不出帧：按 ILLEGAL_FUNCTION 应答。",
                    functionCode);
                return BuildResult(
                    unitId,
                    functionCode,
                    startAddress,
                    quantity,
                    EncodeErrorPdu((byte)(functionCode & 0x7F), ModbusErrorCode.IllegalFunction),
                    isError: true,
                    (byte)ModbusErrorCode.IllegalFunction);
            }

            _logger?.LogInformation(
                "命令 0x{FunctionCode:X2} 不在声明面内：按错误表拒绝（{Reason}）。",
                functionCode,
                declared.RejectionReason);
            return BuildResult(
                unitId,
                functionCode,
                startAddress,
                quantity,
                declared.Frame,
                isError: true,
                ResolveExceptionCode(driverType, declared.Frame));
        }

        private static AduProcessingResult BuildResult(
            byte unitId,
            byte functionCode,
            int startAddress,
            int quantity,
            byte[] responseFrame,
            bool isError,
            byte errorCode) =>
            new()
            {
                UnitId = unitId,
                FunctionCode = functionCode,
                StartAddress = startAddress,
                Quantity = quantity,
                ResponseFrame = responseFrame,
                IsErrorResponse = isError,
                ErrorCode = errorCode
            };

        private byte ResolveExceptionCode(string driverType, byte[] responseFrame)
        {
            try
            {
                Dictionary<string, object?> responseAdu = ModbusCompiledChannel.DecodeResponseAdu(responseFrame, driverType);
                if (responseAdu.GetValueOrDefault("pdu") is Dictionary<string, object?> responsePdu
                    && responsePdu.GetValueOrDefault("exceptionCode") is string name)
                {
                    return (byte)ResolveErrorCodeName(name);
                }
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "异常应答帧读不回异常码（驱动 {DriverType}）：事件面按 0 记录。", driverType);
            }

            return 0;
        }

        private static ModbusErrorCode ResolveErrorCodeName(string name)
        {
            foreach (KeyValuePair<ModbusErrorCode, string> pair in ErrorCodeNames)
            {
                if (string.Equals(pair.Value, name, StringComparison.Ordinal))
                {
                    return pair.Key;
                }
            }

            return ModbusErrorCode.IllegalFunction;
        }

    }
}

using System;
using System.Collections.Generic;
using Microsoft.Extensions.Logging;
using Transport.Modbus.Codec;
using Transport.MSpec.Compiled;
using Transport.MSpec.Runtime;
using Transport.MSpec.Server;

namespace Transport.Modbus.Server
{
    internal sealed class ModbusDeclarationGateway
    {
        internal const string DeclarationFile = "modbus-server.mspec";

        internal const string HostCorpusFile = "modbus.mspec";

        internal const string TcpDriver = "MODBUS_TCP";

        internal const string RtuDriver = "MODBUS_RTU";

        internal const string AsciiDriver = "MODBUS_ASCII";

        private static readonly Dictionary<string, string> ProfileNames = new(StringComparer.Ordinal)
        {
            [TcpDriver] = "modbus-tcp",
            [RtuDriver] = "modbus-rtu",
            [AsciiDriver] = "modbus-ascii"
        };

        private static readonly Dictionary<string, Lazy<MSpecServerDeclaration>> Declarations = new(StringComparer.Ordinal);

        private static readonly object DeclarationGate = new();

        private readonly Dictionary<string, MSpecServerRuntime> _runtimes = new(StringComparer.Ordinal);

        private readonly ModbusServerCompatibilityOptions? _compatibility;

        private const string ReadHoldingRegistersOperation = "read-holding-registers";

        internal ModbusDeclarationGateway(
            IModbusDataStore dataStore,
            ILogger? logger,
            ModbusServerCompatibilityOptions? compatibility = null)
        {
            if (dataStore is null)
            {
                throw new ArgumentNullException(nameof(dataStore));
            }

            DataStore = dataStore;
            Logger = logger;
            _compatibility = compatibility;
        }

        private IModbusDataStore DataStore { get; }

        private ILogger? Logger { get; }

        internal enum PduHandleStatus
        {
            /// <summary>命令属于声明面，<c>responsePdu</c> 是成功应答 PDU。</summary>
            Handled,

            /// <summary>
            ///     PDU 解得出来，但命令不在命令表内（表外判别值 / 错误方向的 PDU）。
            ///     <c>responsePdu</c> 是错误表的拒绝 PDU（空 ⇒ 调用方按固定异常码兜底）。
            /// </summary>
            Undeclared,

            /// <summary>PDU 解不出（结构残缺 / 与语料的 <c>[const]</c> 不符）：调用方按 SLAVE_DEVICE_FAILURE 兜底。</summary>
            Undecodable
        }

        internal bool TryHandleDecoded(string driverType, Dictionary<string, object?> decodedAdu, out MSpecServerResponse response)
        {
            MSpecServerRuntime runtime = RequireRuntime(driverType);
            return runtime.TryHandleDecoded(decodedAdu, out response);
        }

        internal MSpecServerResponse RejectDecoded(
            string driverType,
            Dictionary<string, object?> decodedAdu,
            string errorKey,
            string reason) =>
            RequireRuntime(driverType).RejectDecoded(decodedAdu, errorKey, reason);

        internal bool TryHandleFrame(string driverType, byte[] frame, out MSpecServerResponse response) =>
            TryHandleDecoded(driverType, ModbusCompiledChannel.DecodeAdu(frame, driverType), out response);

        internal PduHandleStatus HandlePdu(byte[] pdu, out byte[] responsePdu)
        {
            responsePdu = [];

            Dictionary<string, object?> pduTree;
            try
            {
                pduTree = ModbusCompiledChannel.DecodePdu(pdu);
            }
            catch (Exception exception)
            {
                Logger?.LogDebug(exception, "PDU 解不出（不归声明面）：{Pdu}", Convert.ToHexString(pdu));
                return PduHandleStatus.Undecodable;
            }

            if (!pduTree.TryGetValue("_type", out object? caseName) || caseName is not string declaredCase || declaredCase.Length == 0)
            {
                return PduHandleStatus.Undeclared;
            }

            if (pduTree.TryGetValue("errorFlag", out object? errorFlag) && errorFlag is true)
            {
                return PduHandleStatus.Undeclared;
            }

            Dictionary<string, object> requestAdu = new(StringComparer.Ordinal)
            {
                ["_type"] = ModbusCompiledChannel.TcpAduCaseName,
                ["transactionIdentifier"] = 0,
                ["unitIdentifier"] = 1,
                ["pdu"] = pduTree
            };

            Dictionary<string, object?> decodedAdu;
            try
            {
                byte[] frame = ModbusCompiledChannel.EncodeRequestAdu(requestAdu, TcpDriver);
                decodedAdu = ModbusCompiledChannel.DecodeAdu(frame, TcpDriver);
            }
            catch (Exception exception)
            {
                Logger?.LogDebug(exception, "PDU 包成 TCP ADU 往返失败（不归声明面）：{Pdu}", Convert.ToHexString(pdu));
                return PduHandleStatus.Undeclared;
            }

            if (!TryHandleDecoded(TcpDriver, decodedAdu, out MSpecServerResponse response))
            {
                responsePdu = ExtractResponsePdu(response.Frame) ?? [];
                return PduHandleStatus.Undeclared;
            }

            if (response.Frame.Length == 0)
            {
                throw new InvalidOperationException(
                    "声明面认领了 PDU 0x" + pdu[0].ToString("X2", System.Globalization.CultureInfo.InvariantCulture)
                    + " 但产不出应答帧：" + response.RejectionReason);
            }

            responsePdu = ExtractResponsePdu(response.Frame)
                ?? throw new InvalidOperationException("声明面的应答 ADU 里没有 pdu 节点（语料与 Gateway 不一致）。");
            return PduHandleStatus.Handled;
        }

        private static byte[]? ExtractResponsePdu(byte[] responseFrame)
        {
            if (responseFrame.Length == 0)
            {
                return null;
            }

            Dictionary<string, object?> responseAdu = ModbusCompiledChannel.DecodeResponseAdu(responseFrame, TcpDriver);
            if (responseAdu.GetValueOrDefault("pdu") is not Dictionary<string, object?> responsePduTree)
            {
                return null;
            }

            return ModbusCompiledChannel.EncodePdu(ToEncodeTree(responsePduTree));
        }

        internal bool IsRuntimeCreated(string driverType) => _runtimes.ContainsKey(driverType);

        internal void Prime(string driverType) => _ = RequireRuntime(driverType);

        private MSpecServerRuntime RequireRuntime(string driverType)
        {
            if (_runtimes.TryGetValue(driverType, out MSpecServerRuntime? existing))
            {
                return existing;
            }

            MSpecServerDeclaration declaration = RequireDeclaration(driverType);
            MSpecServerRuntime runtime = new(
                declaration,
                new ModbusRangeDataSource(DataStore),
                log: message => Logger?.LogDebug("{Message}", message),
                staticCallHandler: ModbusCompiledChannel.StaticCallHandler,
                customEffects: ModbusCompositeEffects.Build(DataStore),
                rangeCountOverride: _compatibility?.UnboundedHoldingRegisterQuantity == true
                    ? name => string.Equals(name, ReadHoldingRegistersOperation, StringComparison.Ordinal)
                        ? (0, ushort.MaxValue)
                        : null
                    : null);

            _runtimes[driverType] = runtime;
            return runtime;
        }

        private static MSpecServerDeclaration RequireDeclaration(string driverType)
        {
            if (!ProfileNames.TryGetValue(driverType, out string? profileName))
            {
                throw new ArgumentOutOfRangeException(
                    nameof(driverType), driverType, "未知的 Modbus 驱动判别值（声明面只认 TCP/RTU/ASCII 三份 profile）。");
            }

            Lazy<MSpecServerDeclaration>? lazy;
            lock (DeclarationGate)
            {
                if (!Declarations.TryGetValue(driverType, out lazy))
                {
                    lazy = new Lazy<MSpecServerDeclaration>(
                        () => MSpecServerDeclaration.LoadEmbedded(DeclarationFile, HostCorpusFile, profileName!));
                    Declarations[driverType] = lazy;
                }
            }

            return lazy.Value;
        }

        private static Dictionary<string, object> ToEncodeTree(IReadOnlyDictionary<string, object?> source)
        {
            Dictionary<string, object> tree = new(StringComparer.Ordinal);
            foreach (KeyValuePair<string, object?> pair in source)
            {
                if (pair.Value is not null)
                {
                    tree[pair.Key] = pair.Value;
                }
            }

            return tree;
        }
    }
}

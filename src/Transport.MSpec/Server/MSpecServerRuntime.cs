using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Transport.MSpec.Compiled;
using Transport.MSpec.Runtime;

namespace Transport.MSpec.Server
{
    /// <summary>一次服务端处理的结果（字段语义与手写 handler 的返回元组一一对应）。</summary>
    public sealed class MSpecServerResponse
    {
        /// <summary>
        ///     应答帧原始字节。
        ///     <para>
        ///         二进制封套：**成功路径**按声明面的应答模板（<c>replyTemplate</c> / <c>replyCase</c> /
        ///         <c>outputPath</c>）组值树后由语料编码得到真帧。**拒绝路径**仍为空数组 ——
        ///         错误码落点与错误应答模板属 S-E，绝不拿请求树镜像编一帧「看起来成功」的应答
        ///         （静默错帧比空帧更难查）。拒绝语义见 <see cref="RejectionReason"/> / <see cref="ResponseCode"/>。
        ///     </para>
        /// </summary>
        public byte[] Frame { get; set; } = [];

        /// <summary>请求命令码（应答帧里的命令码另算，见声明面）。</summary>
        public string CommandCode { get; set; } = "";

        /// <summary>请求里的设备标识。</summary>
        public string DeviceId { get; set; } = "";

        /// <summary>请求里的系统编码。</summary>
        public string SystemType { get; set; } = "";

        /// <summary>应答码是否等于声明面的成功码。</summary>
        public bool IsSuccess { get; set; }

        /// <summary>应答码（文本封套 = 声明面 <c>responseCodeKey</c> 对应的值；二进制封套 = <c>successCode</c> 或空）。</summary>
        public string ResponseCode { get; set; } = "";

        /// <summary>拒绝原因（空 = 未被拒绝）。二进制封套的拒绝在这里可读。</summary>
        public string RejectionReason { get; set; } = "";

        /// <summary>
        ///     二进制封套的请求解码树（文本封套为 <c>null</c>）。后续应答值树模板与区间原语
        ///     的输入，也是「命令身份 / 起始地址 / 数量取自哪」的可核读数。
        /// </summary>
        public IReadOnlyDictionary<string, object?>? RequestTree { get; set; }

        /// <summary>点路径 → 归一化文本（二进制封套摊平后的读数；文本封套为空）。</summary>
        public IReadOnlyDictionary<string, string> RouteValues { get; set; } =
            new Dictionary<string, string>(StringComparer.Ordinal);
    }

    /// <summary>
    ///     区间原语的**协议级**失败（数据源没有该空间 / 地址越界 / 返回值个数不符）。
    /// </summary>
    /// <remarks>
    ///     用异常传递而不是返回码：区间原语在 <c>_effects</c> 字典里执行，处理器签名是 <c>void</c>；
    ///     而「数据源侧的失败」必须在同一层被转换成一帧声明的拒绝应答。它**只**在
    ///     <see cref="MSpecServerRuntime.HandleBinary"/> 内部被捕获并转成拒绝应答 —— 绝不冒泡到
    ///     调用方（那会让服务端的连接线程直接断，客户端只看到 socket 关闭）。
    /// </remarks>
    public sealed class MSpecServerRangeViolationException : Exception
    {
        /// <summary>Initializes a new instance of <see cref="MSpecServerRangeViolationException"/>.</summary>
        /// <param name="message">可点名的违反原因。</param>
        /// <param name="errorKey">
        ///     错误表的语义键：数据源/几何类失败缺省 <c>range-unavailable</c>，
        ///     值区内容类失败由抛出点给 <c>bad-value</c>。
        /// </param>
        public MSpecServerRangeViolationException(string message, string errorKey = MSpecServerErrorKeys.RangeUnavailable)
            : base(message)
        {
            ErrorKey = errorKey;
        }

        /// <summary>错误表的语义键（拒绝帧按它查表）。</summary>
        public string ErrorKey { get; }
    }

    /// <summary>
    ///     通用服务端运行时 —— 语义全部来自 <see cref="MSpecServerDeclaration"/>；编解码走
    ///     **编译式通道优先、运行期引擎兜底**（见 <see cref="DecodeRootFrame"/> 一族）。
    ///     本类不含任何协议名/命令码字面量。
    ///     <para>
    ///         处理的四步（与手写 handler 的等价基线一致）：
    ///         <list type="number">
    ///             <item>按声明面的请求根类型解封套（CRC/长度/终止符由语料执法）；</item>
    ///             <item>取路由成员得到数据段文本，按声明面的文本段类型解成 pair 序列；</item>
    ///             <item>用命令码查声明面的命令表 → 凭据校验 → 执行语义原语；</item>
    ///             <item>按应答模板组帧并通过语料序列化（长度/校验和/终止符由语料产出）。</item>
    ///         </list>
    ///         分派走字典（命令码 → 声明，effect → 原语），**不是**按命令码的 <c>switch</c>。
    ///     </para>
    /// </summary>
    public sealed class MSpecServerRuntime
    {
        private readonly MSpecServerDeclaration _declaration;
        private readonly Func<string, object?[], object?>? _staticCallHandler;
        private readonly IMSpecServerDataSource _dataSource;

        private readonly IMSpecServerRangeDataSource? _rangeSource;

        private readonly MSpecServerCustomEffects _customEffects;

        private readonly MSpecServerErrorPlan? _errorPlan;

        private readonly IReadOnlyList<MSpecServerReplyAssignment> _replyEnvelope;
        private readonly string? _expectedPassword;
        private readonly string? _expectedSystemType;
        private readonly Action<string>? _log;
        private readonly Dictionary<string, MSpecServerOperation> _operations;

        private readonly Dictionary<string, MSpecServerOperation> _operationsByName;

        private readonly Dictionary<string, string> _commandMap;

        private readonly bool _binary;

        private readonly Func<string, (int Min, int Max)?>? _rangeCountOverride;

        private readonly IReadOnlyList<MSpecServerPath>? _commandPaths;
        private readonly Dictionary<string, Action<RequestView, string>> _headSetters;
        private readonly Dictionary<MSpecServerEffect, Action<MSpecServerOperation, RequestView, ReplyDraft>> _effects;

        private readonly Dictionary<string, object>? _requestParameters;

        private readonly Dictionary<string, object>? _responseParameters;

        private readonly ByteOrder? _rootByteOrder;

        private MSpecCompiledCodecDescriptor? _compiled;

        private MSpecCompiledCodecDescriptor? _responseCompiled;

        private volatile bool _responseCompiledResolved;

        private volatile bool _compiledResolved;

        /// <summary>Initializes a new instance of <see cref="MSpecServerRuntime"/>.</summary>
        /// <param name="declaration">校验通过的服务端声明。</param>
        /// <param name="dataSource">数据源实现（协议侧唯一可自定义的部分）。</param>
        /// <param name="expectedPassword">逐帧校验的访问密码（null ⇒ 不校验）。</param>
        /// <param name="expectedSystemType">逐帧校验的系统编码（null ⇒ 不校验）。</param>
        /// <param name="log">可选日志回调。</param>
        /// <param name="staticCallHandler">
        ///     语料 <c>STATIC_CALL</c> 处理器（校验和 / 终止谓词）—— 编译式通道需要它与家族 codec
        ///     **同一份实现**，否则两侧校验和与文本段边界会分叉。
        /// </param>
        /// <param name="rangeCountOverride">
        ///     可选的数量闭区间覆盖（按命令名）；默认 <c>null</c> = 严格使用声明面的
        ///     <c>minCount</c>/<c>maxCount</c>（既有行为零变化）。
        /// </param>
        public MSpecServerRuntime(
            MSpecServerDeclaration declaration,
            IMSpecServerDataSource dataSource,
            string? expectedPassword = null,
            string? expectedSystemType = null,
            Action<string>? log = null,
            Func<string, object?[], object?>? staticCallHandler = null,
            MSpecServerCustomEffects? customEffects = null,
            Func<string, (int Min, int Max)?>? rangeCountOverride = null)
        {
            _declaration = declaration ?? throw new ArgumentNullException(nameof(declaration));
            _rangeCountOverride = rangeCountOverride;

            _declaration.VerifyOperationTable();

            _staticCallHandler = staticCallHandler;
            _dataSource = dataSource ?? throw new ArgumentNullException(nameof(dataSource));
            _rangeSource = dataSource as IMSpecServerRangeDataSource;
            _customEffects = customEffects ?? MSpecServerCustomEffects.Empty;
            _errorPlan = declaration.ErrorPlan;
            _replyEnvelope = declaration.ReplyEnvelope;
            _expectedPassword = expectedPassword;
            _expectedSystemType = expectedSystemType;
            _log = log;

            _requestParameters = CopyParameters(declaration.RequestTypeParams);
            _responseParameters = CopyParameters(declaration.ResponseTypeParams);
            _rootByteOrder = declaration.RootLittleEndian ? ByteOrder.LittleEndian : null;

            _operations = new Dictionary<string, MSpecServerOperation>(StringComparer.Ordinal);
            foreach (MSpecServerOperation operation in declaration.Operations)
            {
                _operations[MSpecServerDeclaration.NormalizeCommandCode(operation.CommandCode)] = operation;
            }

            _operationsByName = new Dictionary<string, MSpecServerOperation>(StringComparer.Ordinal);
            foreach (MSpecServerOperation operation in declaration.Operations)
            {
                if (!_operationsByName.ContainsKey(operation.Name))
                {
                    _operationsByName[operation.Name] = operation;
                }
            }

            _commandMap = new Dictionary<string, string>(declaration.CommandMap, StringComparer.Ordinal);
            _binary = declaration.Envelope == MSpecServerEnvelope.Binary;

            if (declaration.Envelope == MSpecServerEnvelope.Binary)
            {
                if (expectedPassword is not null || expectedSystemType is not null)
                {
                    throw new ArgumentException(
                        "声明面封套 'binary' 没有凭据来源（凭据面属 E-7）：传 expectedPassword / expectedSystemType "
                        + "只会让每一帧都按凭据不符被拒。请改为文本封套或等 E-7 落地。",
                        nameof(expectedPassword));
                }

                string identityPath = declaration.CommandIdentityIsCaseName
                    ? declaration.CommandCasePath
                    : declaration.CommandPath;
                if (identityPath.Length == 0)
                {
                    throw new InvalidOperationException(
                        "声明面封套 'binary' 缺命令身份路径（'" + MSpecServerDeclaration.CommandPathField + "' / '"
                        + MSpecServerDeclaration.CommandCasePathField + "'）—— 构建期校验应已拦下。");
                }

                _commandPaths = MSpecServerPath.ParseMany(identityPath);
            }

            _headSetters = new Dictionary<string, Action<RequestView, string>>(StringComparer.Ordinal);
            RegisterHeadSetter(declaration.RouteQueryKey, (view, value) => view.Query = value);
            RegisterHeadSetter(declaration.RouteSystemKey, (view, value) => view.SystemType = value);
            RegisterHeadSetter(declaration.RouteCommandKey, (view, value) => view.CommandCode = value);
            RegisterHeadSetter(declaration.RoutePasswordKey, (view, value) => view.Password = value);
            RegisterHeadSetter(declaration.RouteDeviceKey, (view, value) => view.DeviceId = value);
            RegisterHeadSetter(declaration.RouteFlagKey, (view, value) => view.Flag = value);

            _effects = new Dictionary<MSpecServerEffect, Action<MSpecServerOperation, RequestView, ReplyDraft>>
            {
                [MSpecServerEffect.Ack] = ApplyAck,
                [MSpecServerEffect.Put] = ApplyPut,
                [MSpecServerEffect.Lookup] = ApplyLookup,
                [MSpecServerEffect.LookupOrPut] = ApplyLookupOrPut,
                [MSpecServerEffect.Dump] = ApplyDump,
                [MSpecServerEffect.RangeRead] = ApplyRangeRead,
                [MSpecServerEffect.RangeWrite] = ApplyRangeWrite,
                [MSpecServerEffect.Custom] = ApplyCustom
            };

            ValidateEffectCapabilities(declaration);
        }

        private void ValidateEffectCapabilities(MSpecServerDeclaration declaration)
        {
            List<string> rangeOperations = [];
            List<string> unregisteredCustom = [];
            foreach (MSpecServerOperation operation in declaration.Operations)
            {
                if (operation.Effect == MSpecServerEffect.RangeRead || operation.Effect == MSpecServerEffect.RangeWrite)
                {
                    rangeOperations.Add("'" + operation.Name + "'");
                    continue;
                }

                if (operation.Effect == MSpecServerEffect.Custom
                    && !_customEffects.TryGetHandler(operation.CustomEffect, out MSpecServerCustomEffectHandler? _))
                {
                    unregisteredCustom.Add("'" + operation.Name + "' → '" + operation.CustomEffect + "'");
                }
            }

            if (rangeOperations.Count > 0 && _rangeSource is null)
            {
                throw new ArgumentException(
                    "声明面有区间原语命令（" + string.Join(", ", rangeOperations) + "），但数据源实现 '"
                    + _dataSource.GetType().Name + "' 没有实现 " + nameof(IMSpecServerRangeDataSource)
                    + " —— 寄存器/位数组装不进 string → string 的键值契约（E-4）。",
                    "dataSource");
            }

            if (unregisteredCustom.Count > 0)
            {
                throw new InvalidOperationException(
                    "声明面的 custom effect 未登记：" + string.Join("；", unregisteredCustom)
                    + "。已登记：" + (_customEffects.RegisteredNames.Count == 0
                        ? "（无）"
                        : string.Join(", ", _customEffects.RegisteredNames))
                    + "。登记是显式常量表（MSpecServerCustomEffects.Add），不按名字反射查找。");
            }
        }

        /// <summary>声明面（供诊断/测试读取；运行时不再改它）。</summary>
        public MSpecServerDeclaration Declaration => _declaration;

        /// <summary>
        ///     处理一帧请求并产出应答帧。协议级失败（解不出、命令表外、凭据不符）**不抛异常**，
        ///     而是按声明面的拒绝码产出一帧应答 —— 与手写 handler 的兜底行为一致。
        /// </summary>
        /// <param name="frame">收到的请求帧原始字节。</param>
        /// <returns>应答结果。</returns>
        public MSpecServerResponse Handle(byte[] frame)
        {
            if (frame is null)
            {
                throw new ArgumentNullException(nameof(frame));
            }

            if (_declaration.Envelope == MSpecServerEnvelope.Binary)
            {
                return HandleBinary(frame);
            }

            if (_declaration.Envelope != MSpecServerEnvelope.Text)
            {
                throw new InvalidOperationException(
                    "服务端封套 '" + _declaration.Envelope + "' 没有运行时路由：文本段解析只服务 'Text' 封套，"
                    + "不接受静默降级。");
            }

            RequestView? request = null;
            try
            {
                Dictionary<string, object?> decoded = DecodeRootFrame(frame);
                string segment = ReadMemberText(decoded, _declaration.RequestRouteMember);
                request = ParseRequest(segment);

                if (!_operations.TryGetValue(
                        MSpecServerDeclaration.NormalizeCommandCode(request.CommandCode),
                        out MSpecServerOperation? operation))
                {
                    _log?.Invoke("命令码 '" + request.CommandCode + "' 不在声明面的命令表内，按错误表 '"
                        + MSpecServerErrorKeys.UnknownCommand + "' 应答。");
                    return RejectText(request, MSpecServerErrorKeys.UnknownCommand, null);
                }

                string? rejectKey = ValidateCredentials(request);
                if (rejectKey is not null)
                {
                    _log?.Invoke("命令码 '" + request.CommandCode + "' 凭据校验失败，按错误表 '" + rejectKey + "' 应答。");
                    return RejectText(request, rejectKey, operation);
                }

                ReplyDraft draft = new();
                _effects[operation.Effect](operation, request, draft);
                return Reply(request, draft.CommandCode, _declaration.SuccessResponseCode, draft.Info, draft.Data);
            }
            catch (Exception exception)
            {
                _log?.Invoke("请求处理失败（" + exception.GetType().Name + "）：" + exception.Message);
                RequestView fallback = new()
                {
                    CommandCode = request?.CommandCode ?? "",
                    DeviceId = request?.DeviceId ?? "",
                    SystemType = request?.SystemType ?? ""
                };

                fallback.Query = DateTime.Now.ToString(_declaration.QueryStampFormat, CultureInfo.InvariantCulture);
                return RejectText(fallback, MSpecServerErrorKeys.DecodeError, null);
            }
        }

        private MSpecServerResponse HandleBinary(byte[] frame)
        {
            Dictionary<string, object?> decoded;
            try
            {
                decoded = DecodeRootFrame(frame);
            }
            catch (Exception exception)
            {
                _log?.Invoke("请求解码失败（" + exception.GetType().Name + "）：" + exception.Message);
                return BinaryReject(
                    MSpecServerErrorKeys.DecodeError,
                    "decode-failed: " + exception.GetType().Name + ": " + exception.Message,
                    string.Empty,
                    new Dictionary<string, string>(StringComparer.Ordinal),
                    null);
            }

            TryHandleDecoded(decoded, out MSpecServerResponse response);
            return response;
        }

        /// <summary>
        ///     按**已解码的请求树**处理一帧（二进制封套）；返回 <c>false</c> ⇔ 这帧的命令身份不在声明面。
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         「不在声明面」的判定点只有三个：身份路径取不到值、身份为空、判别值/命令码不在命令表内。
        ///         调用方（多权重服务端）据此**回落到自己的既有路径** —— 那是 「复合命令保留手写」形态：
        ///         声明面只承接它声明过的命令，未声明的命令不是错误，而是「不归我管」。
        ///     </para>
        ///     <para>
        ///         <paramref name="response"/> 恒为 <see cref="Handle"/> 会给出的结果：返回 <c>false</c> 时它是一帧
        ///         声明面的拒绝应答（诊断可读；调用方应改用自己那条路径的应答，别把它发出去）。
        ///     </para>
        ///     <para>
        ///         🔴 解码失败**不在**这里判定：调用方已经解过一帧。解不出帧不构成「命令不在声明面」，
        ///         必须由调用方按自己的既有语义处理（否则畸形帧会被静默换成一帧声明面的拒绝应答）。
        ///     </para>
        /// </remarks>
        /// <param name="decoded">已解码的请求树（根 = 请求根类型）。</param>
        /// <param name="response">处理结果（返回 <c>false</c> 时为拒绝应答）。</param>
        /// <returns>命令属于声明面 ⇔ <c>true</c>。</returns>
        public bool TryHandleDecoded(Dictionary<string, object?> decoded, out MSpecServerResponse response)
        {
            if (decoded is null)
            {
                throw new ArgumentNullException(nameof(decoded));
            }

            Dictionary<string, string> routeValues = MSpecServerPath.Flatten(decoded);

            if (!MSpecServerPath.TryResolveSegments(
                    decoded,
                    _commandPaths!,
                    _requestParameters,
                    out string[] identitySegments,
                    out bool identityEmpty,
                    out string? identityError))
            {
                _log?.Invoke("命令身份取不到：" + identityError);
                response = BinaryReject(
                    MSpecServerErrorKeys.UnknownCommand,
                    (identityEmpty ? "command-identity-empty: " : "command-identity-missing: ") + identityError,
                    string.Empty,
                    routeValues,
                    decoded);
                return false;
            }

            string identity = MSpecServerPath.BuildKey(identitySegments, identitySegments.Length);
            MSpecServerOperation? operation = null;
            string commandCode = identity;
            if (_commandMap.Count > 0)
            {
                if (!TryMatchCommand(identitySegments, out string matchedKey, out string mappedName))
                {
                    string reason = "unknown-command: 判别值 '" + identity + "' 不在 '"
                        + MSpecServerDeclaration.CommandMapField + "' 内（声明了映射表即无回落；已声明键："
                        + DescribeCommandMapKeys() + "）。";
                    _log?.Invoke(reason);
                    response = BinaryReject(MSpecServerErrorKeys.UnknownCommand, reason, identity, routeValues, decoded);
                    return false;
                }

                commandCode = mappedName;
                if (!_operationsByName.TryGetValue(mappedName, out operation))
                {
                    throw new InvalidOperationException(
                        "声明面 '" + MSpecServerDeclaration.CommandMapField + "' 的 op 名 '" + mappedName
                        + "' 不在命令表内（构建期校验应已拦下）。");
                }
            }
            else if (!_operations.TryGetValue(identity, out operation))
            {
                string reason = "unknown-command: 命令码 '" + identity + "' 不在声明面的命令表内。";
                _log?.Invoke(reason);
                response = BinaryReject(MSpecServerErrorKeys.UnknownCommand, reason, identity, routeValues, decoded);
                return false;
            }

            RequestView request = new()
            {
                CommandCode = commandCode,
                Tree = decoded
            };

            foreach (KeyValuePair<string, string> pair in routeValues)
            {
                AddOrReplace(request.Pairs, pair.Key, pair.Value);
            }

            string? violation = EvaluateConstraints(operation, decoded, out string violationKey);
            if (violation is not null)
            {
                _log?.Invoke("约束违反（命令 '" + operation.Name + "'，语义键 '" + violationKey + "'）：" + violation);
                response = ViolationReply(operation, request, decoded, routeValues, violationKey, violation);
                return true;
            }

            ReplyDraft draft = new();
            try
            {
                _effects[operation.Effect](operation, request, draft);
            }
            catch (MSpecServerRangeViolationException rangeViolation)
            {
                _log?.Invoke("区间操作失败（命令 '" + operation.Name + "'，语义键 '" + rangeViolation.ErrorKey
                    + "'）：" + rangeViolation.Message);
                response = ViolationReply(
                    operation, request, decoded, routeValues, rangeViolation.ErrorKey, rangeViolation.Message,
                    preferErrorTable: true);
                return true;
            }

            byte[] replyFrame;
            try
            {
                replyFrame = BuildBinaryFrame(operation, decoded, draft.Output);
            }
            catch (Exception exception)
            {
                _log?.Invoke("应答帧组装失败（" + exception.GetType().Name + "）：" + exception.Message);
                response = BinaryReject(
                    null,
                    "reply-frame-failed: " + exception.GetType().Name + ": " + exception.Message,
                    commandCode,
                    routeValues,
                    decoded);
                return true;
            }

            response = BinaryReply(request, _declaration.SuccessResponseCode, string.Empty, routeValues, decoded, replyFrame);
            return true;
        }

        private bool TryMatchCommand(string[] segments, out string matchedKey, out string operationName)
        {
            for (int length = segments.Length; length >= 1; length--)
            {
                string key = MSpecServerPath.BuildKey(segments, length);
                if (_commandMap.TryGetValue(key, out string? mapped))
                {
                    matchedKey = key;
                    operationName = mapped;
                    return true;
                }
            }

            matchedKey = string.Empty;
            operationName = string.Empty;
            return false;
        }

        private string DescribeCommandMapKeys()
        {
            List<string> keys = [.. _commandMap.Keys];
            keys.Sort(StringComparer.Ordinal);
            return keys.Count == 0 ? "（无）" : string.Join("; ", keys);
        }

        private byte[] BuildBinaryFrame(
            MSpecServerOperation operation,
            Dictionary<string, object?> requestTree,
            object? effectData)
        {
            MSpecServerReplyPlan plan = operation.Reply
                ?? throw new InvalidOperationException(
                    "声明面没有给命令 '" + operation.Name + "' 应答计划（构建期校验应已拦下）。");

            return BuildPlanFrame(operation.Name, plan, requestTree, effectData);
        }

        private byte[] BuildRejectFrame(
            MSpecServerOperation operation,
            Dictionary<string, object?> requestTree,
            string? violationCode)
        {
            MSpecServerReplyPlan plan = operation.Reject
                ?? throw new InvalidOperationException(
                    "命令 '" + operation.Name + "' 没有拒绝应答计划（构建期校验应已拦下）。");

            return BuildPlanFrame(operation.Name, plan, requestTree, violationCode);
        }

        private byte[] BuildPlanFrame(
            string operationName,
            MSpecServerReplyPlan plan,
            Dictionary<string, object?> requestTree,
            object? effectData)
        {
            Dictionary<string, object> tree = BuildPlanTree(operationName, plan, requestTree, effectData);
            return EncodeRootFrame(plan.RootType, tree);
        }

        private IEnumerable<MSpecServerReplyAssignment> EnumerateAssignments(MSpecServerReplyPlan plan)
        {
            foreach (MSpecServerReplyAssignment assignment in _replyEnvelope)
            {
                yield return assignment;
            }

            foreach (MSpecServerReplyAssignment assignment in plan.Assignments)
            {
                yield return assignment;
            }
        }
        private Dictionary<string, object> BuildPlanTree(
            string operationName,
            MSpecServerReplyPlan plan,
            Dictionary<string, object?> requestTree,
            object? effectData)
        {
            Dictionary<string, object> tree = new(StringComparer.Ordinal);

            if (plan.CaseNamePath is not null)
            {
                string replyCase = plan.CaseFromRequest
                    ? ResolveReplyCaseFromRequest(plan, requestTree)
                    : plan.CaseName ?? string.Empty;
                if (replyCase.Length == 0)
                {
                    throw new InvalidOperationException("应答 case 为空（声明面 '" + MSpecServerDeclaration.ReplyCaseField + "'）。");
                }

                AssignReplyValue(tree, plan.CaseNamePath, replyCase);
            }

            bool landed = false;
            foreach (MSpecServerReplyAssignment assignment in EnumerateAssignments(plan))
            {
                object? value;
                if (assignment.Expression == MSpecServerReplyExpression.Literal)
                {
                    value = assignment.Literal;
                }
                else if (assignment.Expression == MSpecServerReplyExpression.RequestValue)
                {
                    MSpecServerPath requestPath = assignment.RequestPath!;
                    if (!MSpecServerPath.TryResolveValue(requestTree, requestPath, out object? echoed, out string? echoError))
                    {
                        throw new InvalidOperationException("回显路径 '" + requestPath.Text + "' 取不到值：" + echoError);
                    }

                    if (echoed is null)
                    {
                        throw new InvalidOperationException(
                            "回显路径 '" + requestPath.Text + "' 解出 null（请求里没有该字段），不能按缺省值编应答。");
                    }

                    value = echoed;
                }
                else
                {
                    landed = true;
                    if (effectData is null || IsEmptyOutput(effectData))
                    {
                        continue;
                    }

                    value = assignment.EffectDataPath is null
                        ? effectData
                        : ResolveEffectDataMember(operationName, assignment.EffectDataPath, effectData);
                }

                if (assignment.Codec is MSpecValueCodec codec)
                {
                    value = ApplyReplyCodec(operationName, codec, assignment.CodecOutput, value);
                }

                AssignReplyValue(tree, assignment.Path, value);
            }

            if (!landed && effectData is not null && !IsEmptyOutput(effectData))
            {
                throw new InvalidOperationException(
                    "命令 '" + operationName + "' 的原语产出了值，但模板里没有 '$data' 项 —— 值会静默丢掉（声明面 '"
                    + MSpecServerDeclaration.ReplyTemplateField + "）。");
            }

            return tree;
        }

        private static object ApplyReplyCodec(
            string operationName,
            MSpecValueCodec codec,
            MSpecValueCodecOutputKind output,
            object? value)
        {
            try
            {
                return MSpecValueCodecs.Apply(codec, value, output);
            }
            catch (Exception exception) when (exception is MSpecValueCodecException)
            {
                throw new InvalidOperationException(
                    "命令 '" + operationName + "' 的应答模板用值变换 '" + MSpecValueCodecs.Name(codec)
                    + "' 失败：" + exception.Message, exception);
            }
        }

        private static object? ResolveEffectDataMember(string operationName, MSpecServerPath memberPath, object effectData)
        {
            if (effectData is not IReadOnlyDictionary<string, object?> outputTree)
            {
                throw new InvalidOperationException(
                    "命令 '" + operationName + "' 的模板用了 '$data." + memberPath.Text + "'，但原语输出是 "
                    + effectData.GetType().Name + "（成员寻址要求输出是 IReadOnlyDictionary<string, object?> 形状的树）。");
            }

            if (!MSpecServerPath.TryResolveValue(outputTree, memberPath, out object? value, out string? error))
            {
                throw new InvalidOperationException(
                    "命令 '" + operationName + "' 的 '$data." + memberPath.Text + "' 取不到：" + error);
            }

            if (value is null)
            {
                throw new InvalidOperationException(
                    "命令 '" + operationName + "' 的 '$data." + memberPath.Text + "' 解出 null（不按缺省值编应答）。");
            }

            return value;
        }

        private static MSpecServerReplyPlan SelectErrorReplyPlan(
            MSpecServerErrorPlan plan,
            MSpecServerReplyPlan basePlan,
            Dictionary<string, object?> requestTree)
        {
            MSpecServerPath selectorPath = plan.CaseSelectorPath!;
            if (!MSpecServerPath.TryResolveValue(requestTree, selectorPath, out object? selector, out string? error))
            {
                throw new InvalidOperationException(
                    "错误 case 选择器 '" + selectorPath.Text + "' 取不到值（请求里没有该字段）：" + error);
            }

            if (selector is null)
            {
                throw new InvalidOperationException(
                    "错误 case 选择器 '" + selectorPath.Text + "' 解出 null（不按缺省值猜 case）。");
            }

            string key = MSpecServerDeclaration.NormalizeCommandCode(MSpecServerPath.NormalizeValue(selector));
            if (key.Length == 0)
            {
                throw new InvalidOperationException(
                    "错误 case 选择器 '" + selectorPath.Text + "' 解出空值（不按缺省值猜 case）。");
            }

            if (!plan.CaseSelectorMap.TryGetValue(key, out MSpecServerReplyCaseChoice? choice))
            {
                System.Text.StringBuilder available = new();
                foreach (string candidate in plan.CaseSelectorMap.Keys)
                {
                    if (available.Length > 0)
                    {
                        available.Append(", ");
                    }

                    available.Append(candidate);
                }

                throw new InvalidOperationException(
                    "错误 case 选择器 '" + selectorPath.Text + "' 的值 '" + key + "' 没有映射（已映射："
                    + (available.Length == 0 ? "（无）" : available.ToString()) + "）⇒ 不产帧。");
            }

            return new MSpecServerReplyPlan
            {
                RootType = basePlan.RootType,
                CaseName = choice.CaseName,
                CaseNamePath = choice.Path,
                OutputPath = basePlan.OutputPath,
                Assignments = basePlan.Assignments
            };
        }

        private byte[] BuildErrorFrame(string key, MSpecServerOperation? operation, Dictionary<string, object?>? requestTree)
        {
            MSpecServerErrorPlan plan = _errorPlan ?? throw new InvalidOperationException(
                "声明面没有错误面（'" + MSpecServerDeclaration.ErrorTableField + "'）：拒绝路径无帧可产。");

            MSpecServerReplyPlan replyPlan = plan.Plan ?? throw new InvalidOperationException(
                "错误面缺 case/模板（构建期校验应已拦下）。");

            if (!plan.Table.TryGetValue(key, out IReadOnlyList<string>? found))
            {
                throw new InvalidOperationException(
                    "错误表没有语义键 '" + key + "'（构建期触达面校验应已拦下）。");
            }

            IReadOnlyList<string> values = found;

            Dictionary<string, object?> echoTree = requestTree ?? new Dictionary<string, object?>(StringComparer.Ordinal);

            MSpecServerReplyPlan selected = plan.CaseSelectorPath is null
                ? replyPlan
                : SelectErrorReplyPlan(plan, replyPlan, echoTree);

            Dictionary<string, object> tree = BuildPlanTree("error:" + key, selected, echoTree, null);

            for (int i = 0; i < plan.CodePaths.Count; i++)
            {
                string value = i < values.Count ? ResolveErrorValue(values[i], operation) : string.Empty;
                if (value.Length == 0)
                {
                    continue;
                }

                bool textual = i < plan.CodeTargetIsText.Count && plan.CodeTargetIsText[i];
                AssignReplyValue(tree, plan.CodePaths[i], ParseErrorCode(value, textual));
            }

            return EncodeRootFrame(plan.RootType, tree);
        }

        private static string ResolveErrorValue(string token, MSpecServerOperation? operation)
        {
            if (string.Equals(token, "$rejectInfo", StringComparison.Ordinal))
            {
                return operation?.RejectInfo ?? string.Empty;
            }

            return token;
        }

        private static object ParseErrorCode(string text, bool textual)
        {
            string trimmed = text.Trim();
            if (textual)
            {
                return trimmed;
            }

            if (string.Equals(trimmed, "true", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (string.Equals(trimmed, "false", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (trimmed.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                && long.TryParse(trimmed[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out long hex))
            {
                return hex;
            }

            if (long.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out long number))
            {
                return number;
            }

            return trimmed;
        }

        private static bool IsEmptyOutput(object value) =>
            value is System.Collections.ICollection collection && collection.Count == 0;

        private static void AssignReplyValue(Dictionary<string, object> tree, MSpecServerPath path, object? value)
        {
            if (!MSpecServerPath.TryAssign(tree, path, value, out string? error))
            {
                throw new InvalidOperationException(
                    error ?? ("应答落点 '" + path.Text + "' 写入失败。"));
            }
        }

        private static string ResolveReplyCaseFromRequest(
            MSpecServerReplyPlan plan,
            Dictionary<string, object?> requestTree)
        {
            if (!MSpecServerPath.TryResolveValue(requestTree, plan.CaseNamePath!, out object? caseValue, out string? error))
            {
                throw new InvalidOperationException("'=request' 读不到请求 case 名：" + error);
            }

            string? requestCase = MSpecServerPath.NormalizeValue(caseValue);
            if (string.IsNullOrEmpty(requestCase))
            {
                throw new InvalidOperationException("'=request' 解出的请求 case 名为空。");
            }

            if (!plan.RequestCaseMap.TryGetValue(requestCase!, out string? replyCase))
            {
                System.Text.StringBuilder available = new();
                foreach (KeyValuePair<string, string> pair in plan.RequestCaseMap)
                {
                    if (available.Length > 0)
                    {
                        available.Append(", ");
                    }

                    available.Append(pair.Key);
                }

                throw new InvalidOperationException(
                    "'=request' 的请求 case '" + requestCase + "' 没有应答配对（已配对："
                    + (available.Length == 0 ? "（无）" : available.ToString()) + "）。");
            }

            return replyCase;
        }

        private MSpecServerResponse BinaryReply(
            RequestView request,
            string responseCode,
            string rejectionReason,
            Dictionary<string, string> routeValues,
            Dictionary<string, object?>? decoded,
            byte[] frame)
        {
            bool rejected = rejectionReason.Length > 0;
            return new MSpecServerResponse
            {
                Frame = frame,
                CommandCode = request.CommandCode,
                DeviceId = request.DeviceId,
                SystemType = request.SystemType,
                IsSuccess = !rejected
                    && string.Equals(responseCode, _declaration.SuccessResponseCode, StringComparison.Ordinal),
                ResponseCode = rejected ? string.Empty : responseCode,
                RejectionReason = rejectionReason,
                RequestTree = decoded,
                RouteValues = routeValues
            };
        }

        private MSpecServerResponse BinaryReject(
            string? errorKey,
            string reason,
            string commandCode,
            Dictionary<string, string> routeValues,
            Dictionary<string, object?>? decoded)
        {
            RequestView request = new()
            {
                CommandCode = commandCode
            };

            byte[] frame = [];
            string rejection = errorKey is null ? reason : "[" + errorKey + "] " + reason;
            if (errorKey is not null && _errorPlan is not null)
            {
                try
                {
                    frame = BuildErrorFrame(errorKey, null, decoded);
                }
                catch (Exception exception)
                {
                    _log?.Invoke("错误帧组装失败（" + exception.GetType().Name + "）：" + exception.Message);
                    rejection += "；错误帧组装失败（语义键 '" + errorKey + "'）：" + exception.GetType().Name
                        + ": " + exception.Message;
                }
            }

            return BinaryReply(request, string.Empty, rejection, routeValues, decoded, frame);
        }

        private void RegisterHeadSetter(string keyName, Action<RequestView, string> setter)
        {
            if (keyName.Length > 0)
            {
                _headSetters[keyName] = setter;
            }
        }

        private RequestView ParseRequest(string segment)
        {
            if (string.IsNullOrEmpty(segment))
            {
                throw new ArgumentException("数据段为空。", nameof(segment));
            }

            ParseContext context = new(Encoding.UTF8.GetBytes(segment));
            Dictionary<string, object?> decoded = DecodeRouteText(context);
            if (context.Position != context.Buffer.Length)
            {
                throw new FormatException(
                    "数据段在第 " + context.Position.ToString(CultureInfo.InvariantCulture) + " 字节处停止但段长为 "
                    + context.Buffer.Length.ToString(CultureInfo.InvariantCulture) + "：尾部残留或缺失闭合符。");
            }

            RequestView view = new();
            foreach (KeyValuePair<string, string> pair in EnumeratePairs(decoded, _declaration.RoutePairArray))
            {
                if (_headSetters.TryGetValue(pair.Key, out Action<RequestView, string>? setter))
                {
                    setter(view, pair.Value);
                }
                else if (pair.Value.Length > 0)
                {
                    AddOrReplace(view.Pairs, pair.Key, pair.Value);
                }
            }

            if (_declaration.RouteRegionMember.Length == 0
                || !decoded.TryGetValue(_declaration.RouteRegionMember, out object? region)
                || region is not Dictionary<string, object?> regionPairs)
            {
                return view;
            }

            foreach (KeyValuePair<string, string> pair in EnumeratePairs(regionPairs, _declaration.RouteRegionPairs))
            {
                ApplyRegionPair(view, pair);
            }

            foreach (KeyValuePair<string, string> pair in EnumeratePairs(regionPairs, _declaration.RouteRegionTail))
            {
                ApplyRegionPair(view, pair);
            }

            return view;
        }

        private void ApplyRegionPair(RequestView view, KeyValuePair<string, string> pair)
        {
            if (_declaration.RegionTimeKey.Length > 0
                && string.Equals(pair.Key, _declaration.RegionTimeKey, StringComparison.Ordinal))
            {
                view.RegionTime = pair.Value;
                return;
            }

            AddOrReplace(view.Pairs, pair.Key, pair.Value);
        }

        private string? ValidateCredentials(RequestView request)
        {
            if (_expectedPassword is not null)
            {
                if (request.Password.Length == 0
                    || !string.Equals(request.Password, _expectedPassword, StringComparison.Ordinal))
                {
                    return MSpecServerErrorKeys.BadCredential;
                }
            }

            if (_expectedSystemType is not null
                && !string.Equals(request.SystemType, _expectedSystemType, StringComparison.Ordinal))
            {
                return MSpecServerErrorKeys.BadSystem;
            }

            return null;
        }

        private void ApplyAck(MSpecServerOperation operation, RequestView request, ReplyDraft draft)
        {
            draft.CommandCode = _declaration.AckResponseCommandCode;
            draft.Info = operation.ReplyInfo;
        }

        private void ApplyPut(MSpecServerOperation operation, RequestView request, ReplyDraft draft)
        {
            foreach (KeyValuePair<string, string> pair in request.Pairs)
            {
                if (!operation.PutSkipKeys.Contains(pair.Key, StringComparer.Ordinal))
                {
                    _dataSource.Set(pair.Key, pair.Value);
                }
            }

            ApplyAck(operation, request, draft);
        }

        private void ApplyLookup(MSpecServerOperation operation, RequestView request, ReplyDraft draft)
        {
            draft.CommandCode = operation.DataReplyCommandCode;
            draft.Info = operation.DataReplyInfo;

            if (operation.LookupKeyPath is not null)
            {
                ApplyLookupByPath(operation, request, draft);
                return;
            }

            List<object?>? output = _binary ? [] : null;
            foreach (KeyValuePair<string, string> pair in request.Pairs)
            {
                if (!pair.Key.StartsWith(operation.LookupKeyPrefix, StringComparison.Ordinal))
                {
                    continue;
                }

                string? value = _dataSource.Get(pair.Value);
                if (value is null)
                {
                    continue;
                }

                if (_binary)
                {
                    AppendBinaryOutput(output!, value);
                    continue;
                }

                AddOrReplace(draft.Data, pair.Value, value);
            }

            if (_binary && output!.Count > 0)
            {
                draft.Output = output;
            }
        }

        private static void AppendBinaryOutput(List<object?> output, string value)
        {
            foreach (string item in value.Split(','))
            {
                string trimmed = item.Trim();
                if (trimmed.Length > 0)
                {
                    output.Add(trimmed);
                }
            }
        }

        private void ApplyLookupOrPut(MSpecServerOperation operation, RequestView request, ReplyDraft draft)
        {
            bool isQuery = request.Pairs.Any(pair => pair.Key.StartsWith(operation.LookupKeyPrefix, StringComparison.Ordinal));
            if (isQuery)
            {
                ApplyLookup(operation, request, draft);
                return;
            }

            ApplyPut(operation, request, draft);
        }

        private void ApplyDump(MSpecServerOperation operation, RequestView request, ReplyDraft draft)
        {
            draft.CommandCode = operation.DataReplyCommandCode;
            draft.Info = operation.DataReplyInfo;
            List<object?>? output = _binary ? [] : null;
            List<string> keys = [];
            IReadOnlyDictionary<string, string> all = _dataSource.GetAll();
            foreach (string key in all.Keys)
            {
                keys.Add(key);
            }

            keys.Sort(StringComparer.Ordinal);
            foreach (string key in keys)
            {
                string value = all[key];
                if (_binary)
                {
                    AppendBinaryOutput(output!, value);
                    continue;
                }

                AddOrReplace(draft.Data, key, value);
            }

            if (_binary && output!.Count > 0)
            {
                draft.Output = output;
            }
        }

        private string? EvaluateConstraints(
            MSpecServerOperation operation,
            Dictionary<string, object?> tree,
            out string errorKey)
        {
            errorKey = MSpecServerErrorKeys.BadValue;
            MSpecServerRangePlan? plan = operation.Range;
            if (plan is null)
            {
                return EvaluateEnumConstraint(operation, tree);
            }

            if (!TryResolveLong(tree, plan.AddressPath!, out long address, out string? addressError))
            {
                errorKey = MSpecServerErrorKeys.BadAddress;
                return "起始地址取不到：" + addressError;
            }

            if (address < 0)
            {
                errorKey = MSpecServerErrorKeys.BadAddress;
                return "起始地址为负（" + address.ToString(CultureInfo.InvariantCulture) + "）。";
            }

            if (!TryResolveLong(tree, plan.QuantityPath!, out long count, out string? countError))
            {
                errorKey = MSpecServerErrorKeys.BadQuantity;
                return "数量取不到：" + countError;
            }

            (int minCount, int maxCount) = ResolveCountBounds(operation, plan);
            if (count < minCount || count > maxCount)
            {
                errorKey = MSpecServerErrorKeys.BadQuantity;
                return "数量 " + count.ToString(CultureInfo.InvariantCulture) + " 超出闭区间 ["
                    + minCount.ToString(CultureInfo.InvariantCulture) + ", "
                    + maxCount.ToString(CultureInfo.InvariantCulture) + "]（路径 '"
                    + plan.QuantityPath!.Text + "'）。";
            }

            if (plan.ByteCountPath is not null)
            {
                if (!TryResolveLong(tree, plan.ByteCountPath, out long declared, out string? byteCountError))
                {
                    errorKey = MSpecServerErrorKeys.BadByteCount;
                    return "字节数取不到：" + byteCountError;
                }

                long expected = plan.Packing == MSpecServerPacking.BitLsb
                    ? (count + 7) / 8
                    : count * plan.ElementWidth;
                if (declared != expected)
                {
                    errorKey = MSpecServerErrorKeys.BadByteCount;
                    return "byteCount " + declared.ToString(CultureInfo.InvariantCulture) + " 与数量 "
                        + count.ToString(CultureInfo.InvariantCulture) + " 推算的 "
                        + expected.ToString(CultureInfo.InvariantCulture) + " 不符（打包 '"
                        + (plan.Packing == MSpecServerPacking.BitLsb ? "bit-lsb" : "byte")
                        + "'、元素宽度 " + plan.ElementWidth.ToString(CultureInfo.InvariantCulture) + "）。";
                }
            }

            errorKey = MSpecServerErrorKeys.BadValue;
            return EvaluateEnumConstraint(operation, tree);
        }

        private (int Min, int Max) ResolveCountBounds(MSpecServerOperation operation, MSpecServerRangePlan plan) =>
            _rangeCountOverride is not null && _rangeCountOverride(operation.Name) is { } overridden
                ? overridden
                : (plan.MinCount, plan.MaxCount);

        /// <summary>
        ///     对一帧**已解码**的请求树产出声明的拒绝应答（错误码由 profile 错误表的语义键决定）。
        ///     宿主侧的可选请求闸门（例如从站按 unit id 拒答）用它复用同一条组帧路径。
        /// </summary>
        /// <param name="decoded">已解码的请求树。</param>
        /// <param name="errorKey">错误表语义键（如 <c>range-unavailable</c>）。</param>
        /// <param name="reason">可点名的拒绝原因（诊断面）。</param>
        /// <returns>拒绝应答（<c>IsSuccess=false</c>，帧来自错误表）。</returns>
        public MSpecServerResponse RejectDecoded(Dictionary<string, object?> decoded, string errorKey, string reason)
        {
            if (decoded is null)
            {
                throw new ArgumentNullException(nameof(decoded));
            }

            Dictionary<string, string> routeValues = MSpecServerPath.Flatten(decoded);
            return BinaryReject(errorKey, reason, string.Empty, routeValues, decoded);
        }

        private static string? EvaluateEnumConstraint(MSpecServerOperation operation, Dictionary<string, object?> tree)
        {
            if (operation.ConstraintPath is null)
            {
                return null;
            }

            if (!MSpecServerPath.TryResolveValue(tree, operation.ConstraintPath, out object? value, out string? enumError))
            {
                return "枚举约束字段取不到：" + enumError;
            }

            string normalized = MSpecServerDeclaration.NormalizeCommandCode(MSpecServerPath.NormalizeValue(value));
            foreach (string candidate in operation.ConstraintValues)
            {
                if (string.Equals(candidate, normalized, StringComparison.Ordinal))
                {
                    return null;
                }
            }

            return "字段值 '" + normalized + "' 不在 '" + operation.ConstraintText + "' 的允许集里。";
        }

        private static bool TryResolveLong(
            IReadOnlyDictionary<string, object?> tree,
            MSpecServerPath path,
            out long value,
            out string? error)
        {
            value = 0;
            if (!MSpecServerPath.TryResolveValue(tree, path, out object? raw, out error))
            {
                return false;
            }

            if (raw is null)
            {
                error = "路径 '" + path.Text + "' 解出 null（请求里没有该字段）。";
                return false;
            }

            try
            {
                value = MSpecExpressionEvaluator.ToLong(raw);
                return true;
            }
            catch (Exception exception)
            {
                error = "路径 '" + path.Text + "' 的值不是数值（" + exception.GetType().Name + "）。";
                return false;
            }
        }

        private MSpecServerResponse ViolationReply(
            MSpecServerOperation operation,
            RequestView request,
            Dictionary<string, object?> decoded,
            Dictionary<string, string> routeValues,
            string errorKey,
            string reason,
            bool preferErrorTable = false)
        {
            string rejection = "constraint-violated[" + errorKey + "]: " + reason;
            byte[] frame = [];
            try
            {
                bool keyResolvable = _errorPlan is not null && _errorPlan.Table.ContainsKey(errorKey);
                if (preferErrorTable && keyResolvable)
                {
                    frame = BuildErrorFrame(errorKey, operation, decoded);
                }
                else if (operation.Reject is not null && operation.ViolationCode.Length > 0)
                {
                    frame = BuildRejectFrame(operation, decoded, operation.ViolationCode);
                }
                else if (_errorPlan is not null)
                {
                    frame = BuildErrorFrame(errorKey, operation, decoded);
                }
                else if (operation.Reject is not null)
                {
                    frame = BuildRejectFrame(operation, decoded, operation.ViolationCode);
                }
            }
            catch (Exception exception)
            {
                _log?.Invoke("拒绝应答组帧失败（" + exception.GetType().Name + "）：" + exception.Message);
                rejection += "；拒绝应答组帧失败：" + exception.GetType().Name + ": " + exception.Message;
            }

            return BinaryReply(request, string.Empty, rejection, routeValues, decoded, frame);
        }

        private void ApplyRangeRead(MSpecServerOperation operation, RequestView request, ReplyDraft draft)
        {
            MSpecServerRangePlan plan = operation.Range
                ?? throw new InvalidOperationException(
                    "命令 '" + operation.Name + "' 声明为 range-read 却没有区间计划（构建期校验应已拦下）。");
            Dictionary<string, object?> tree = RequireTree(request, operation);
            int address = ToInt32(ResolveLong(tree, plan.AddressPath!), plan.AddressPath!);
            int count = ToInt32(ResolveLong(tree, plan.QuantityPath!), plan.QuantityPath!);

            if (count == 0)
            {
                draft.Output = new List<object?>();
                return;
            }

            IMSpecServerRangeDataSource source = RequireRangeSource(operation);
            if (!source.TryReadRange(plan.Space, address, count, out object[] values) || values is null)
            {
                throw new MSpecServerRangeViolationException(
                    "数据源在空间 '" + plan.Space + "' 的地址 " + address.ToString(CultureInfo.InvariantCulture)
                    + " 起没有 " + count.ToString(CultureInfo.InvariantCulture) + " 个元素。");
            }

            if (values.Length != count)
            {
                throw new MSpecServerRangeViolationException(
                    "数据源返回 " + values.Length.ToString(CultureInfo.InvariantCulture) + " 个元素，请求要 "
                    + count.ToString(CultureInfo.InvariantCulture) + " 个（不静默截断、也不静默补零）。");
            }

            draft.Output = PackRangeValues(plan, values);
        }

        private void ApplyRangeWrite(MSpecServerOperation operation, RequestView request, ReplyDraft draft)
        {
            MSpecServerRangePlan plan = operation.Range
                ?? throw new InvalidOperationException(
                    "命令 '" + operation.Name + "' 声明为 range-write 却没有区间计划（构建期校验应已拦下）。");
            Dictionary<string, object?> tree = RequireTree(request, operation);
            int address = ToInt32(ResolveLong(tree, plan.AddressPath!), plan.AddressPath!);
            int count = ToInt32(ResolveLong(tree, plan.QuantityPath!), plan.QuantityPath!);

            List<object?> wire = ResolveWireValues(tree, plan);
            int expectedBytes = plan.Packing == MSpecServerPacking.BitLsb
                ? (count + 7) / 8
                : count * plan.ElementWidth;
            if (wire.Count < expectedBytes)
            {
                throw new MSpecServerRangeViolationException(
                    "值区只有 " + wire.Count.ToString(CultureInfo.InvariantCulture) + " 个字节，按数量 "
                    + count.ToString(CultureInfo.InvariantCulture) + " 需要 " + expectedBytes.ToString(CultureInfo.InvariantCulture)
                    + " 个。", MSpecServerErrorKeys.BadValue);
            }

            IMSpecServerRangeDataSource source = RequireRangeSource(operation);
            source.WriteRange(plan.Space, address, UnpackRangeValues(plan, wire, count));
        }

        private void ApplyCustom(MSpecServerOperation operation, RequestView request, ReplyDraft draft)
        {
            if (!_customEffects.TryGetHandler(operation.CustomEffect, out MSpecServerCustomEffectHandler? handler)
                || handler is null)
            {
                throw new InvalidOperationException(
                    "命令 '" + operation.Name + "' 的 custom effect '" + operation.CustomEffect + "' 未登记。");
            }

            IReadOnlyDictionary<string, object?> tree = request.Tree
                ?? new Dictionary<string, object?>(StringComparer.Ordinal);
            draft.Output = handler(operation, tree);
        }

        private void ApplyLookupByPath(MSpecServerOperation operation, RequestView request, ReplyDraft draft)
        {
            draft.CommandCode = operation.DataReplyCommandCode;
            draft.Info = operation.DataReplyInfo;

            Dictionary<string, object?> tree = RequireTree(request, operation);
            if (!MSpecServerPath.TryResolveValue(tree, operation.LookupKeyPath!, out object? keyValue, out string? error))
            {
                throw new InvalidOperationException(
                    "lookupKeyPath '" + operation.LookupKeyPath!.Text + "' 取不到值：" + error);
            }

            string key = MSpecServerPath.NormalizeValue(keyValue) ?? string.Empty;
            if (key.Length == 0)
            {
                return;
            }

            string? value = _dataSource.Get(key);
            if (value is null)
            {
                return;
            }

            if (_binary)
            {
                List<object?> output = [];
                AppendBinaryOutput(output, value);
                if (output.Count > 0)
                {
                    draft.Output = output;
                }

                return;
            }

            AddOrReplace(draft.Data, key, value);
        }

        private static Dictionary<string, object?> RequireTree(RequestView request, MSpecServerOperation operation) =>
            request.Tree ?? throw new InvalidOperationException(
                "命令 '" + operation.Name + "' 需要请求解码树，但当前封套没有树（文本封套只有键值对）。");

        private IMSpecServerRangeDataSource RequireRangeSource(MSpecServerOperation operation) =>
            _rangeSource ?? throw new InvalidOperationException(
                "命令 '" + operation.Name + "' 需要 " + nameof(IMSpecServerRangeDataSource)
                + "，但数据源实现 '" + _dataSource.GetType().Name + "' 没有实现它（构造期闸应已拦下）。");

        private static long ResolveLong(Dictionary<string, object?> tree, MSpecServerPath path) =>
            TryResolveLong(tree, path, out long value, out string? error)
                ? value
                : throw new MSpecServerRangeViolationException("路径 '" + path.Text + "' 取不到数值：" + error);

        private static int ToInt32(long value, MSpecServerPath path)
        {
            if (value < 0 || value > int.MaxValue)
            {
                throw new MSpecServerRangeViolationException(
                    "路径 '" + path.Text + "' 的值 " + value.ToString(CultureInfo.InvariantCulture)
                    + " 超出可寻址范围 [0, " + int.MaxValue.ToString(CultureInfo.InvariantCulture) + "]。");
            }

            return (int)value;
        }

        private static List<object?> PackRangeValues(MSpecServerRangePlan plan, object[] values)
        {
            List<object?> packed = [];
            if (plan.Packing == MSpecServerPacking.BitLsb)
            {
                int byteCount = (values.Length + 7) / 8;
                byte[] bytes = new byte[byteCount];
                for (int i = 0; i < values.Length; i++)
                {
                    if (IsTruthy(values[i]))
                    {
                        bytes[i / 8] |= (byte)(1 << (i % 8));
                    }
                }

                for (int i = 0; i < byteCount; i++)
                {
                    packed.Add((int)bytes[i]);
                }

                return packed;
            }

            foreach (object? value in values)
            {
                long numeric = ToElementLong(value, plan);
                for (int k = 0; k < plan.ElementWidth; k++)
                {
                    int shift = plan.ElementLittleEndian ? 8 * k : 8 * (plan.ElementWidth - 1 - k);
                    packed.Add((int)((numeric >> shift) & 0xFF));
                }
            }

            return packed;
        }

        private static object[] UnpackRangeValues(MSpecServerRangePlan plan, List<object?> wire, int count)
        {
            object[] elements = new object[count];
            if (plan.Packing == MSpecServerPacking.BitLsb)
            {
                for (int i = 0; i < count; i++)
                {
                    int value = WireByte(wire, i / 8);
                    elements[i] = (value & (1 << (i % 8))) != 0;
                }

                return elements;
            }

            for (int i = 0; i < count; i++)
            {
                long numeric = 0;
                for (int k = 0; k < plan.ElementWidth; k++)
                {
                    int shift = plan.ElementLittleEndian ? 8 * k : 8 * (plan.ElementWidth - 1 - k);
                    numeric |= (long)WireByte(wire, (i * plan.ElementWidth) + k) << shift;
                }

                elements[i] = numeric;
            }

            return elements;
        }

        private static int WireByte(List<object?> wire, int index)
        {
            if (index < 0 || index >= wire.Count)
            {
                throw new MSpecServerRangeViolationException(
                    "值区越界读第 " + index.ToString(CultureInfo.InvariantCulture) + " 个字节（共 "
                    + wire.Count.ToString(CultureInfo.InvariantCulture) + " 个）。", MSpecServerErrorKeys.BadValue);
            }

            long value = MSpecExpressionEvaluator.ToLong(wire[index]);
            if (value < 0 || value > 0xFF)
            {
                throw new MSpecServerRangeViolationException(
                    "值区第 " + index.ToString(CultureInfo.InvariantCulture) + " 个元素 " + value.ToString(CultureInfo.InvariantCulture)
                    + " 不是字节（值域 [0, 255]）。", MSpecServerErrorKeys.BadValue);
            }

            return (int)value;
        }

        private static long ToElementLong(object? value, MSpecServerRangePlan plan)
        {
            if (value is string)
            {
                throw new MSpecServerRangeViolationException(
                    "数据源在空间 '" + plan.Space + "' 返回了文本元素（元素必须是整数；文本空间请用 lookup/put）。",
                    MSpecServerErrorKeys.BadValue);
            }

            try
            {
                return MSpecExpressionEvaluator.ToLong(value);
            }
            catch (Exception exception)
            {
                throw new MSpecServerRangeViolationException(
                    "数据源在空间 '" + plan.Space + "' 返回的元素不是整数（" + exception.GetType().Name + "）。",
                    MSpecServerErrorKeys.BadValue);
            }
        }

        private static bool IsTruthy(object? value)
        {
            if (value is null)
            {
                return false;
            }

            if (value is bool flag)
            {
                return flag;
            }

            if (value is string)
            {
                throw new MSpecServerRangeViolationException(
                    "数据源返回了文本元素给位空间（元素必须是 bool）。", MSpecServerErrorKeys.BadValue);
            }

            return MSpecExpressionEvaluator.ToLong(value) != 0;
        }

        private static List<object?> ResolveWireValues(Dictionary<string, object?> tree, MSpecServerRangePlan plan)
        {
            MSpecServerPath path = plan.ValuePath
                ?? throw new InvalidOperationException("range-write 没有值区路径（构建期校验应已拦下）。");
            if (!MSpecServerPath.TryResolveValue(tree, path, out object? raw, out string? error))
            {
                throw new MSpecServerRangeViolationException("值区路径 '" + path.Text + "' 取不到：" + error);
            }

            if (plan.ValueCodec is MSpecValueCodec codec)
            {
                try
                {
                    return MSpecValueCodecs.DecodeToValues(raw);
                }
                catch (Exception exception) when (exception is MSpecValueCodecException)
                {
                    throw new MSpecServerRangeViolationException(
                        "值区变换 '" + MSpecValueCodecs.Name(codec) + "' 失败：" + exception.Message,
                        MSpecServerErrorKeys.BadValue);
                }
            }

            if (raw is byte[] bytes)
            {
                List<object?> fromArray = [];
                foreach (byte item in bytes)
                {
                    fromArray.Add((int)item);
                }

                return fromArray;
            }

            if (raw is System.Collections.IEnumerable sequence && raw is not string)
            {
                List<object?> items = [];
                foreach (object? item in sequence)
                {
                    items.Add(item);
                }

                return items;
            }

            throw new MSpecServerRangeViolationException(
                "值区路径 '" + path.Text + "' 不是数组（实际 " + (raw is null ? "null" : raw.GetType().Name) + "）。",
                MSpecServerErrorKeys.BadValue);
        }

        private MSpecServerResponse Reply(
            RequestView request,
            string responseCommandCode,
            string responseCode,
            string responseInfo,
            List<KeyValuePair<string, string>> data)
        {
            List<KeyValuePair<string, string>> region = [];
            AddOrReplace(region, _declaration.ResponseCodeKey, responseCode);
            AddOrReplace(region, _declaration.ResponseInfoKey, responseInfo);
            foreach (KeyValuePair<string, string> pair in data)
            {
                AddOrReplace(region, pair.Key, pair.Value);
            }

            return ReplyCore(request, responseCommandCode, region, responseCode);
        }

        private MSpecServerResponse RejectText(RequestView request, string key, MSpecServerOperation? operation)
        {
            MSpecServerErrorPlan plan = _errorPlan ?? throw new InvalidOperationException(
                "声明面 envelope 'text' 没有错误表（'" + MSpecServerDeclaration.ErrorTableField
                + "'）：拒绝路径无码可回。构建期校验应已拦下。");

            if (!plan.Table.TryGetValue(key, out IReadOnlyList<string>? found))
            {
                throw new InvalidOperationException(
                    "错误表没有语义键 '" + key + "'（构建期触达面校验应已拦下）。已声明："
                    + (plan.Table.Count == 0 ? "（无）" : string.Join(", ", plan.Table.Keys)) + "。");
            }

            IReadOnlyList<string> values = found;

            List<KeyValuePair<string, string>> region = [];
            string code = string.Empty;
            for (int i = 0; i < plan.TextSlots.Count; i++)
            {
                string value = i < values.Count ? ResolveErrorValue(values[i], operation) : string.Empty;
                if (i == 0)
                {
                    code = value;
                }

                AddOrReplace(region, plan.TextSlots[i], value);
            }

            return ReplyCore(request, _declaration.AckResponseCommandCode, region, code);
        }

        private MSpecServerResponse ReplyCore(
            RequestView request,
            string responseCommandCode,
            List<KeyValuePair<string, string>> region,
            string responseCode)
        {
            List<KeyValuePair<string, string>> head = [];
            string query = request.Query.Length > 0
                ? request.Query
                : DateTime.Now.ToString(_declaration.QueryStampFormat, CultureInfo.InvariantCulture);
            head.Add(new KeyValuePair<string, string>(_declaration.RouteQueryKey, query));
            AppendIfPresent(head, _declaration.RouteSystemKey, request.SystemType);
            AppendIfPresent(head, _declaration.RouteCommandKey, responseCommandCode);
            AppendIfPresent(head, _declaration.RoutePasswordKey, _declaration.ResponsePassword);
            AppendIfPresent(head, _declaration.RouteDeviceKey, request.DeviceId);
            AppendIfPresent(head, _declaration.RouteFlagKey, _declaration.ResponseFlag);

            byte[] frame = BuildTextFrame(head, region);
            return new MSpecServerResponse
            {
                Frame = frame,
                CommandCode = request.CommandCode,
                DeviceId = request.DeviceId,
                SystemType = request.SystemType,
                IsSuccess = string.Equals(responseCode, _declaration.SuccessResponseCode, StringComparison.Ordinal),
                ResponseCode = responseCode
            };
        }

        private byte[] BuildTextFrame(List<KeyValuePair<string, string>> head, List<KeyValuePair<string, string>> region)
        {
            string segment = BuildSegment(head, region);
            Dictionary<string, object> envelope = new()
            {
                [_declaration.LengthMember] = segment.Length.ToString(_declaration.LengthFormat, CultureInfo.InvariantCulture),
                [_declaration.SegmentMember] = segment
            };
            return EncodeRootFrame(_declaration.ResponseRootType, envelope);
        }

        private string BuildSegment(List<KeyValuePair<string, string>> head, List<KeyValuePair<string, string>> region)
        {
            List<object> headPairs = [];
            foreach (KeyValuePair<string, string> pair in head)
            {
                headPairs.Add(PairValues(pair));
            }

            Dictionary<string, object> values = new()
            {
                [_declaration.RoutePairArray] = headPairs
            };

            if (_declaration.RouteRegionMember.Length > 0)
            {
                List<object> regionPairs = [];
                for (int i = 0; i < region.Count - 1; i++)
                {
                    regionPairs.Add(PairValues(region[i]));
                }

                List<object> regionTail = [];
                if (region.Count > 0)
                {
                    regionTail.Add(PairValues(region[region.Count - 1]));
                }

                values[_declaration.RouteRegionMember] = new Dictionary<string, object>
                {
                    [_declaration.RouteRegionPairs] = regionPairs,
                    [_declaration.RouteRegionTail] = regionTail
                };
            }

            return EncodeRouteText(values);
        }

        private MSpecCompiledCodecDescriptor? CompiledCodec
        {
            get
            {
                if (_compiledResolved)
                {
                    return _compiled;
                }

                MSpecCompiledCodecDescriptor? resolved = null;
                if (MSpecCompiledCodecs.TryGetCodec(_declaration.RequestRootType, out MSpecCompiledCodecDescriptor descriptor))
                {
                    resolved = descriptor;
                }

                _compiled = resolved;
                _compiledResolved = true;
                return resolved;
            }
        }

        private Dictionary<string, object?> DecodeRootFrame(byte[] frame)
        {
            return RequireCompiled().Decode(frame, _requestParameters, _staticCallHandler, _rootByteOrder)
                ?? throw CoverageGap("request root", _declaration.RequestRootType);
        }

        private byte[] EncodeRootFrame(string rootType, Dictionary<string, object> envelope)
        {
            if (string.Equals(rootType, _declaration.RequestRootType, StringComparison.Ordinal))
            {
                return RequireCompiled().Encode(envelope, _responseParameters, _staticCallHandler, _rootByteOrder)
                    ?? throw CoverageGap("response root", rootType);
            }

            if (string.Equals(rootType, _declaration.ResponseRootType, StringComparison.Ordinal))
            {
                MSpecCompiledCodecDescriptor? response = ResponseCompiled;
                if (response is not null)
                {
                    return response.Encode(envelope, _responseParameters, _staticCallHandler, _rootByteOrder)
                        ?? throw CoverageGap("response root", rootType);
                }
            }

            return RequireCompiled().EncodeType(rootType, envelope, _responseParameters, _staticCallHandler)
                ?? throw CoverageGap("response root", rootType);
        }

        private MSpecCompiledCodecDescriptor? ResponseCompiled
        {
            get
            {
                if (_responseCompiledResolved)
                {
                    return _responseCompiled;
                }

                MSpecCompiledCodecDescriptor? resolved = null;
                if (MSpecCompiledCodecs.TryGetCodec(_declaration.ResponseRootType, out MSpecCompiledCodecDescriptor descriptor))
                {
                    resolved = descriptor;
                }

                _responseCompiled = resolved;
                _responseCompiledResolved = true;
                return resolved;
            }
        }

        private static Dictionary<string, object>? CopyParameters(IReadOnlyDictionary<string, object> parameters) =>
            parameters.Count == 0 ? null : new Dictionary<string, object>(parameters, StringComparer.Ordinal);

        private Dictionary<string, object?> DecodeRouteText(ParseContext context)
        {
            return RequireCompiled().DecodeTypeAtContext(_declaration.RouteTextType, context, null, _staticCallHandler)
                ?? throw CoverageGap("text type", _declaration.RouteTextType);
        }

        private string EncodeRouteText(Dictionary<string, object> values)
        {
            byte[]? encoded = RequireCompiled().EncodeType(_declaration.RouteTextType, values, null, _staticCallHandler);
            return Encoding.UTF8.GetString(encoded ?? throw CoverageGap("text type", _declaration.RouteTextType));
        }

        private MSpecCompiledCodecDescriptor RequireCompiled() =>
            CompiledCodec ?? throw new InvalidOperationException(
                "no compiled codec is registered for request root '" + _declaration.RequestRootType
                + "' (slot 3 terminal state: the runtime engine is gone — the server project must declare "
                + "MSpecCompiledCodec in its csproj).");

        private InvalidOperationException CoverageGap(string channel, string typeName) =>
            new("the compiled codec does not cover the " + channel + " '" + typeName
                + "': this is a corpus/root wiring drift, not something to guess around.");

        private Dictionary<string, object> PairValues(KeyValuePair<string, string> pair)
        {
            return new Dictionary<string, object>
            {
                [_declaration.RouteKeyMember] = pair.Key,
                [_declaration.RouteValueMember] = pair.Value
            };
        }

        private static void AppendIfPresent(List<KeyValuePair<string, string>> pairs, string key, string value)
        {
            if (key.Length > 0 && value.Length > 0)
            {
                pairs.Add(new KeyValuePair<string, string>(key, value));
            }
        }

        private static void AddOrReplace(List<KeyValuePair<string, string>> pairs, string key, string value)
        {
            for (int i = 0; i < pairs.Count; i++)
            {
                if (string.Equals(pairs[i].Key, key, StringComparison.Ordinal))
                {
                    pairs[i] = new KeyValuePair<string, string>(key, value);
                    return;
                }
            }

            pairs.Add(new KeyValuePair<string, string>(key, value));
        }

        private static string ReadMemberText(Dictionary<string, object?> decoded, string member)
        {
            return decoded.TryGetValue(member, out object? value) ? value?.ToString() ?? string.Empty : string.Empty;
        }

        private IEnumerable<KeyValuePair<string, string>> EnumeratePairs(Dictionary<string, object?> source, string member)
        {
            if (!source.TryGetValue(member, out object? raw) || raw is null)
            {
                yield break;
            }

            if (raw is not System.Collections.IEnumerable items || raw is string)
            {
                throw new InvalidOperationException(
                    "声明面的 '" + member + "' 没有解码成数组（实际 " + raw.GetType().Name + "）。");
            }

            foreach (object? item in items)
            {
                if (item is not Dictionary<string, object?> pair)
                {
                    continue;
                }

                string key = pair.TryGetValue(_declaration.RouteKeyMember, out object? k) ? k?.ToString() ?? string.Empty : string.Empty;
                string value = pair.TryGetValue(_declaration.RouteValueMember, out object? v) ? v?.ToString() ?? string.Empty : string.Empty;
                yield return new KeyValuePair<string, string>(key.Trim(), value.Trim());
            }
        }

        private sealed class RequestView
        {
            public string Query { get; set; } = "";

            public string SystemType { get; set; } = "";

            public string CommandCode { get; set; } = "";

            public string Password { get; set; } = "";

            public string DeviceId { get; set; } = "";

            /// <summary>请求 Flag（仅记录：应答 Flag 一律取声明面的 <c>responseFlag</c>）。</summary>
            public string Flag { get; set; } = "";

            public string RegionTime { get; set; } = "";

            public List<KeyValuePair<string, string>> Pairs { get; } = [];

            /// <summary>
            ///     请求解码树（二进制封套；文本框套为 <c>null</c>）。区间原语、约束原语与
            ///     <c>lookupKeyPath</c> 都从这里按路径取值 —— 摊平后的 <see cref="Pairs"/> 只有文本，
            ///     装不下值数组/数值宽度。
            /// </summary>
            public Dictionary<string, object?>? Tree { get; set; }
        }

        private sealed class ReplyDraft
        {
            public string CommandCode { get; set; } = "";

            public string Info { get; set; } = "";

            public List<KeyValuePair<string, string>> Data { get; } = [];

            /// <summary>
            ///     原语输出（仅二进制封套使用）：<c>$data</c> 的取值面。<c>null</c> = 本命令没有数据输出。
            ///     <para>
            ///         形状与落点由语料决定：落点 <c>outputPath</c> 是 <c>[array byte]</c> 这类数组字段时给
            ///         <c>List&lt;object?&gt;</c>（元素文本按十进制解析，<c>MSpecExpressionEvaluator.ToLong</c> 的口径）。
            ///     </para>
            /// </summary>
            public object? Output { get; set; }
        }
    }
}

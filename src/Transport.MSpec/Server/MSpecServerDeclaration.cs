using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using Transport.MSpec.Ast;
using Transport.MSpec.Parser;
using Transport.MSpec.Runtime;

namespace Transport.MSpec.Server
{
    /// <summary>
    ///     mspec 服务端声明面（属性 + <c>[const]</c> 字段，零 <c>.g4</c> 改动）。
    ///     <para>
    ///         发现位用属性（<c>serverProfile</c> / <c>serverOp</c>，与 <c>jsonWire</c> / <c>htmlWire</c>
    ///         同一条「属性名位是任意 IDENTIFIER_LITERAL」的先例），取值位用 mspec 1.0 自带的
    ///         <c>[const]</c> 字段默认值文本（解析器已映射为 <see cref="ConstField.Expected"/>）。
    ///         因此本类只用既有 <see cref="MSpecParser"/>，不存在第二套手写 mspec 文本解析器。
    ///     </para>
    ///     <para>
    ///         校验是本类的唯一出口口径：<see cref="Build"/> 同时被 CodeGen（构建期 Error ⇒
    ///         <c>dotnet build</c> 失败）与运行期 <see cref="LoadEmbedded"/>（启动期抛异常）调用。
    ///         跨文件引用（本声明引用的类型定义在同族协议语料里）所以校验对象是**合并后**的 AST。
    ///     </para>
    /// </summary>
    public sealed class MSpecServerDeclaration
    {
        /// <summary>profile 类型的发现属性名。</summary>
        public const string ProfileAttributeName = "serverProfile";

        /// <summary>命令类型的发现属性名。</summary>
        public const string OperationAttributeName = "serverOp";

        /// <summary>封套请求根类型名字段。</summary>
        public const string RequestRootTypeField = "requestRootType";

        /// <summary>封套响应根类型名字段。</summary>
        public const string ResponseRootTypeField = "responseRootType";

        /// <summary>请求封套里承载数据段文本的成员名。</summary>
        public const string RequestRouteMemberField = "requestRouteMember";

        /// <summary>数据段文本的类型名（引擎按它解码/编码）。</summary>
        public const string RouteTextTypeField = "routeTextType";

        /// <summary>数据段头部 pair 数组的成员名。</summary>
        public const string RoutePairArrayField = "routePairArray";

        /// <summary>pair 的键成员名。</summary>
        public const string RouteKeyMemberField = "routeKeyMember";

        /// <summary>pair 的值成员名。</summary>
        public const string RouteValueMemberField = "routeValueMember";

        /// <summary>参数区成员名（可缺省）。</summary>
        public const string RouteRegionMemberField = "routeRegionMember";

        /// <summary>参数区内普通对数组的成员名。</summary>
        public const string RouteRegionPairsField = "routeRegionPairs";

        /// <summary>参数区内末对数组的成员名。</summary>
        public const string RouteRegionTailField = "routeRegionTail";

        /// <summary>请求编码键名。</summary>
        public const string RouteQueryKeyField = "routeQueryKey";

        /// <summary>系统编码键名。</summary>
        public const string RouteSystemKeyField = "routeSystemKey";

        /// <summary>命令编码键名。</summary>
        public const string RouteCommandKeyField = "routeCommandKey";

        /// <summary>访问密码键名。</summary>
        public const string RoutePasswordKeyField = "routePasswordKey";

        /// <summary>设备标识键名。</summary>
        public const string RouteDeviceKeyField = "routeDeviceKey";

        /// <summary>应答标志键名。</summary>
        public const string RouteFlagKeyField = "routeFlagKey";

        /// <summary>参数区时间键名（空 ⇒ 不做时间提升）。</summary>
        public const string RegionTimeKeyField = "regionTimeKey";

        /// <summary>参数区时间键的格式。</summary>
        public const string RegionTimeFormatField = "regionTimeFormat";

        /// <summary>应答帧的 Flag 值。</summary>
        public const string ResponseFlagField = "responseFlag";

        /// <summary>应答帧的 PW 值。</summary>
        public const string ResponsePasswordField = "responsePassword";

        /// <summary>应答码键名。</summary>
        public const string ResponseCodeKeyField = "responseCodeKey";

        /// <summary>应答信息键名。</summary>
        public const string ResponseInfoKeyField = "responseInfoKey";

        /// <summary>应答包的命令码（ack/put 用）。</summary>
        public const string AckResponseCnField = "ackResponseCn";

        /// <summary>成功应答码。</summary>
        public const string SuccessCodeField = "successCode";

        /// <summary>QN 为空时的补戳格式。</summary>
        public const string QueryStampFormatField = "queryStampFormat";

    /// <summary>
        ///     错误应答的根类型名（profile 级；缺省 = <see cref="ReplyRootTypeField"/>）。
        /// </summary>
        public const string ErrorReplyRootField = "errorReplyRoot";

        /// <summary>
        ///     错误应答的 case 名（profile 级；二进制封套必填 —— 空 ⇒ 编不出错误帧）。
        /// </summary>
        /// <remarks>
        ///     与 <see cref="ErrorReplyCasePathField"/> + <see cref="ErrorReplyCaseMapField"/> **互斥**：
        ///     前者是「一个固定 case」，后者是「按请求值选 case」。两个来源同时出现 ⇒ 构建期报错
        ///     （同一个身份不许有两个来源）。
        /// </remarks>
        public const string ErrorReplyCaseField = "errorReplyCase";

        /// <summary>
        ///     错误 case 的**选择器**路径（profile 级；请求根上的标量路径，例如 <c>commandCode</c>）。
        ///     与 <see cref="ErrorReplyCaseMapField"/> 成对出现 —— 有选择器没有映射 ⇒ 构建期报错。
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         为什么需要它：二进制协议的失败帧常常**回显请求的命令**（有的协议的应答根按
        ///         <c>commandEcho</c> 判别，读 / 写字 / 写位三个 case 的回显各不同）。而
        ///         <see cref="ErrorReplyCaseField"/> 是 profile 级单值 —— 三条命令的失败帧只能共用
        ///         一个回显。选择器把「选哪个 case」从常量变成**请求值**，宿主不必拼帧。
        ///     </para>
        ///     <para>
        ///         🔴 选不出（路径取不到 / 值不在映射里）⇒ 运行期**不猜 case**：组帧抛错，调用方降级成
        ///         「无帧 + 原因」。这条正是「表外命令码不回帧」的表达方式 —— 映射里没有那个命令码，
        ///         就没有帧；而表外**器件码**（同一条命令）落进映射 ⇒ 照常产帧。
        ///     </para>
        /// </remarks>
        public const string ErrorReplyCasePathField = "errorReplyCasePath";

        /// <summary>
        ///     错误 case 的选择映射（profile 级）：<c>选择器值=case 名;…</c>（值按
        ///     <see cref="NormalizeCommandCode"/> 归一，与 <c>commandMap</c> 同一口径）。
        /// </summary>
        public const string ErrorReplyCaseMapField = "errorReplyCaseMap";

        /// <summary>
        ///     错误码的落点路径（profile 级）：N 个落点 ↔ <see cref="ErrorTableField"/> 每条 N 个值。
        ///     二进制封套 = 错误应答根上的值树路径；文本封套 = 应答数据段的键名（第一项是应答码）。
        /// </summary>
        public const string ErrorCodePathsField = "errorCodePaths";

        /// <summary>
        ///     错误应答的**其余**值树项（profile 级，<c>path=expr</c>，右值只允许字面量与
        ///     <c>@&lt;请求路径&gt;</c> 回显 —— <c>$data</c> 属成功应答的原语输出，这里没有原语）。
        /// </summary>
        public const string ErrorReplyFieldsField = "errorReplyFields";

        /// <summary>
        ///     错误表（profile 级）：<c>语义键=码值[,码值...]</c>。值个数必须是 0（换帧型错误，
        ///     只换 case 不写码）或与 <see cref="ErrorCodePathsField"/> 的落点数相等。
        /// </summary>
        /// <remarks>
        ///     码值的写法跟着**落点字段的声明形状**走（见 <see cref="MSpecServerErrorPlan.CodeTargetIsText"/>）：
        ///     文本落点（<c>string</c>/<c>vstring</c>、枚举成员名）⇒ 按原文写（<c>"03"</c> 就是两位 ASCII）；
        ///     数值落点 ⇒ 十进制 / <c>0x</c> / <c>true|false</c> 归一。同一个表值落进两种落点会得到两种字节，
        ///     这是**形状**决定的，不是引号决定的。
        /// </remarks>
        public const string ErrorTableField = "errorTable";

        /// <summary>响应封套长度字段名。</summary>
        public const string LengthMemberField = "lengthMember";

        /// <summary>响应封套长度文本格式（.NET 数值格式串）。</summary>
        public const string LengthFormatField = "lengthFormat";

        /// <summary>响应封套数据段字段名（声明字段名；其值才是语料里的成员名）。</summary>
        public const string SegmentMemberField = "segmentMember";

        /// <summary>命令类型的 <c>requestCn</c> 字段。</summary>
        public const string OperationRequestCnField = "requestCn";

        /// <summary>命令类型的 <c>effect</c> 字段。</summary>
        public const string OperationEffectField = "effect";

        /// <summary>命令类型的 <c>replyInfo</c> 字段。</summary>
        public const string OperationReplyInfoField = "replyInfo";

        /// <summary>命令类型的 <c>rejectInfo</c> 字段。</summary>
        public const string OperationRejectInfoField = "rejectInfo";

        /// <summary>命令类型的 <c>lookupKeyPrefix</c> 字段。</summary>
        public const string OperationLookupKeyPrefixField = "lookupKeyPrefix";

        /// <summary>命令类型的 <c>putSkipKeys</c> 字段（逗号分隔）。</summary>
        public const string OperationPutSkipKeysField = "putSkipKeys";

        /// <summary>命令类型的 <c>dataReplyCn</c> 字段。</summary>
        public const string OperationDataReplyCnField = "dataReplyCn";

        /// <summary>命令类型的 <c>dataReplyInfo</c> 字段。</summary>
        public const string OperationDataReplyInfoField = "dataReplyInfo";

        /// <summary>
        ///     命令条目期望清单字段：逗号分隔的**命令码**清单。
        ///     <para>
        ///         身份取命令码而不是类型名，因为命令码才是线上的能力身份：运行时按它查
        ///         <see cref="MSpecServerRuntime"/> 的分派表，客户端发的也是它。实测：
        ///         改类型名**不会**让命令消失（发现位是 <c>serverOp</c> 属性、身份是 <c>requestCn</c> 值），
        ///         而删掉类型块 / 删掉 <c>serverOp</c> / 改 <c>requestCn</c> 都会 —— 三者都靠这份清单拦。
        ///     </para>
        /// </summary>
        public const string ExpectedOpsField = "expectedOps";

        /// <summary>
        ///     命令条目数下界字段（第二形态）：只关心「至少几条」时用它，
        ///     <see cref="ExpectedOpsField"/> 表达「恰好是这几条」。
        /// </summary>
        public const string MinOpsField = "minOps";

        /// <summary>
        ///     封套模型字段（<c>text</c> | <c>binary</c>；缺省 = <c>text</c>）。值域二值封闭，表外值构建期报错。
        ///     <para>
        ///         它是**必填集的分派开关**：模型定了才逐组校验（两类字段都缺的草稿态 profile 会同时收到
        ///         两组互相矛盾的缺项清单，根因被噪声淹没 —— 所以必须显式声明，不做隐式推断）。
        ///     </para>
        /// </summary>
        public const string EnvelopeField = "envelope";

        /// <summary>
        ///     请求根类型的类型参数（<c>k=v,k=v</c>）。键必须是根类型形参名的子集，且必须**覆盖全部**
        ///     标量/枚举形参 —— 判别类型缺参数时编译式通道按缺省值选分支（<c>GetBool</c>/<c>GetString</c>
        ///     的缺省），那是静默选错 case。
        /// </summary>
        public const string RequestTypeParamsField = "requestTypeParams";

        /// <summary>响应根类型的类型参数（语义同 <see cref="RequestTypeParamsField"/>）。</summary>
        public const string ResponseTypeParamsField = "responseTypeParams";

        /// <summary>二进制封套的命令身份种类（<c>field-path</c> | <c>case-name</c>）。</summary>
        public const string CommandIdentityField = "commandIdentity";

        /// <summary>命令身份的字段路径（<c>commandIdentity='field-path'</c> 时必填）。</summary>
        public const string CommandPathField = "commandPath";

        /// <summary>命令身份的 case 名路径（<c>commandIdentity='case-name'</c> 时必填）。</summary>
        public const string CommandCasePathField = "commandCasePath";

        /// <summary>
        ///     语料根的**默认字节序**（<c>big</c> | <c>little</c>；缺省 <c>big</c>）。
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         声明面此前没有这个字段，运行期一律按「根字节序 = null」（即大端）解码/编码。大端根因此从未暴露，
        ///         而**小端根**（封装头小端、语料只读、不带 <c>byteOrder</c> 属性）在声明面里根本服务不了 ——
        ///         解出来的命令判别值是 <c>0x0100</c> 而不是 <c>0x0001</c>，命令身份全错（实测：复合判别正例）。
        ///     </para>
        ///     <para>
        ///         取值只是「codec 级默认序」的声明面等价物（<c>MSpecProtocolCodec.RootByteOrder</c> 同一枚开关）：
        ///         语料里**逐字段**声明的 <c>byteOrder</c> 仍然优先。缺省保持大端 ⇒ 既有声明零改动。
        ///     </para>
        /// </remarks>
        public const string RootByteOrderField = "rootByteOrder";

        /// <summary>
        ///     命令映射表（<c>k=v;k=v</c>）：键 = 命令判别字段的取值（数值文本 / 枚举成员名 / case 名），
        ///     值 = 已声明的 <c>serverOp</c> 名。
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         为什么需要它：二进制封套的判别值（Modbus 的功能码 <c>3</c>）与命令表里的命令码
        ///         （<c>requestCn</c>）不必同形，也不能从路径反推 op 身份。没有映射表时运行期只能拿
        ///         裸判别值去查命令码表 —— 那等于把「命令是谁」写死在字节值上。
        ///     </para>
        ///     <para>
        ///         🔴 声明了映射表就**没有回落**：未命中的判别值一律走拒绝路径（不许拿裸值再查一次命令表）。
        ///         那正是「未命中的判别值必须有显式拒绝语义」的落地方式。
        ///     </para>
        /// </remarks>
        public const string CommandMapField = "commandMap";

        /// <summary>
        ///     应答根类型名（profile / 命令两级）。缺省 = <c>responseRootType</c>。
        ///     <para>
        ///         为什么允许与响应根不同：编码式应答（Ack/Error 是**另一个**根类型）不是同一棵树，
        ///         用响应根的判别参数去编它必然选错 case。
        ///     </para>
        /// </summary>
        public const string ReplyRootTypeField = "replyRootType";

        /// <summary>
        ///     应答值树模板（profile / 命令两级，命令级**整体覆盖**）：<c>;</c> 分隔的 <c>path=expr</c>。
        ///     <para>
        ///         <c>expr</c> 是封闭集（见 <see cref="MSpecServerReplyExpression"/>）：字面量 /
        ///         <c>@&lt;请求路径&gt;</c> 回显 / <c>$data</c>（原语输出，落点 = <see cref="OutputPathField"/>）。
        ///     </para>
        /// </summary>
        public const string ReplyTemplateField = "replyTemplate";

        /// <summary>
        ///     应答外壳固定项（仅二进制封套）：<c>;</c> 分隔的 <c>path=expr</c>，**在命令级模板之前**应用。
        ///     <para>
        ///         为什么需要它：应答外壳（ADU 层）的字段集**随传输变**，而命令级模板随 PDU 形状变 ——
        ///         两个正交维度。同一份命令表要服务三份 profile 时，命令级模板里写不了任何一个
        ///         driver 独有字段：TCP 要回显 <c>transactionIdentifier</c>/<c>unitIdentifier</c>，
        ///         RTU/ASCII 只有 <c>address</c>；把其中一种写进命令模板，另外两份的应答就编不出来
        ///         （回显路径取不到值 ⇒ 组帧失败）。所以外壳回显归 profile（它本来就与 driver 绑定），
        ///         命令模板只写 PDU 形状。
        ///     </para>
        ///     <para>
        ///         🔴 与 <see cref="ReplyTemplateField"/> 的分工：后者是**整份**应答模板（命令级整体覆盖），
        ///         本字段是**恒定追加**的外壳项。两者都允许 <c>@&lt;请求路径&gt;</c> 与字面量，
        ///         但本字段**不许出现 <c>$data</c>**（原语输出只属于命令级模板，落点由
        ///         <see cref="OutputPathField"/> 定义）—— 出现即报错，不做静默忽略。
        ///     </para>
        /// </summary>
        public const string ReplyEnvelopeFieldsField = "replyEnvelopeFields";

        /// <summary>
        ///     应答 case 名（profile / 命令两级，命令级覆盖）：显式 case 名，或 <see cref="ReplyCaseFromRequest"/>
        ///     （回显命令身份 ⇒ 请求/响应 case 按判别参数配对）。
        /// </summary>
        public const string ReplyCaseField = "replyCase";

        /// <summary>
        ///     原语输出的落点路径（profile / 命令两级，命令级覆盖）。模板里的 <c>$data</c> 项若存在，
        ///     其落点必须与它**逐字相同**（同一个值不许有两个落点）。
        /// </summary>
        public const string OutputPathField = "outputPath";

        /// <summary><c>replyCase</c> 的「回显命令身份」取值（= 文本封套里 <c>dataReplyCn</c> 留空的语义）。</summary>
        public const string ReplyCaseFromRequest = "=request";

        /// <summary>
        ///     拒绝应答的根类型名（profile / 命令两级，命令级覆盖）。缺省 = <see cref="ReplyRootTypeField"/>。
        /// </summary>
        /// <remarks>
        ///     为什么拒绝应答需要**独立的**根/case/模板：错误应答的形状与成功应答不同（Modbus 的
        ///     <c>ModbusPDUError</c> 只有 <c>exceptionCode</c>，没有 <c>byteCount</c>/<c>value</c>）。
        ///     拿成功模板去编错误帧只能靠「多写的键被忽略」，那是静默形态。
        /// </remarks>
        public const string RejectRootTypeField = "rejectRootType";

        /// <summary>
        ///     拒绝应答的 case 名（profile / 命令两级，命令级覆盖）。为空 ⇒ 拒绝路径**不产帧**
        ///     （只有拒绝原因），与之前的二进制行为一致。
        /// </summary>
        public const string RejectCaseField = "rejectCase";

        /// <summary>
        ///     拒绝应答的值树模板（profile / 命令两级，命令级**整体覆盖**）。文法与
        ///     <see cref="ReplyTemplateField"/> 相同；<c>$data</c> = 约束原语给出的
        ///     <c>violationCode</c>（例如 Modbus 的异常码枚举成员名）。
        ///     <para>
        ///         与 <see cref="OutputPathField"/> 的关系：拒绝模板的 <c>$data</c> 落点**从模板自身读出**
        ///         （不需要再声明一个落点字段 —— 错误码只有一个落点，写两遍就会有两个答案）。
        ///     </para>
        /// </summary>
        public const string RejectTemplateField = "rejectTemplate";

        /// <summary>
        ///     数据空间名（<c>range-read</c>/<c>range-write</c> 必填）：数据源侧的映射键，
        ///     例如 <c>holding-register</c> / <c>coil</c>。
        /// </summary>
        public const string OperationSpaceField = "space";

        /// <summary>区间原语的起始地址路径（必填；起点 = 请求根）。</summary>
        public const string OperationAddressPathField = "addressPath";

        /// <summary>区间原语的数量路径（必填；起点 = 请求根）。</summary>
        public const string OperationQuantityPathField = "quantityPath";

        /// <summary>区间写的值区路径（<c>range-write</c> 必填；<c>range-read</c> 出现即报错）。</summary>
        public const string OperationValuePathField = "valuePath";

        /// <summary>
        ///     值区的值变换名（可选；仅 <c>range-write</c>，名字取自 <see cref="MSpecValueCodecs.Names" /> 的封闭名单）。
        ///     <c>range-read</c> 出现即报错 —— 读的值来自数据源，没有请求侧载荷要变换。
        /// </summary>
        public const string OperationValueCodecField = "valueCodec";

        /// <summary>元素打包方式（<c>byte</c> | <c>bit-lsb</c>；区间原语必填）。</summary>
        public const string OperationElementPackingField = "elementPacking";

        /// <summary>多字节元素的字节序（<c>big</c> | <c>little</c>；缺省 <c>big</c>）。</summary>
        public const string OperationElementByteOrderField = "elementByteOrder";

        /// <summary>
        ///     请求里声明字节数的字段路径（可选；给了就做 <c>byteCount</c> 交叉校验 ——
        ///     与「数量 × 元素宽度」不符即约束违反）。
        /// </summary>
        public const string OperationByteCountPathField = "byteCountPath";

        /// <summary>约束违反时落进拒绝应答的值（区间原语必填；例如 <c>ILLEGAL_DATA_VALUE</c>）。</summary>
        public const string OperationViolationCodeField = "violationCode";

        /// <summary>
        ///     宿主扩展点名字（<c>effect='custom'</c> 必填）：必须是 <see cref="MSpecServerCustomEffects"/>
        ///     登记表里的名字（常量表登记，零反射）。
        /// </summary>
        public const string OperationCustomEffectField = "customEffect";

        /// <summary>
        ///     <c>lookup</c> 的取键方式参数：给了这个路径 ⇒ 用**该路径的值**当数据键（地址即键）；
        ///     不给 ⇒ 沿用「请求参数的值即键」（<see cref="OperationLookupKeyPrefixField"/> 过滤）。
        ///     <para>
        ///         这是「值即键 / 地址即键」的参数化，**不是**第三个原语：两者都是「按键读值」，
        ///         差别只在键从哪来。
        ///     </para>
        /// </summary>
        public const string OperationLookupKeyPathField = "lookupKeyPath";

        private const string PackingByte = "byte";

        private const string PackingBitLsb = "bit-lsb";

        private const string ByteOrderBig = "big";

        private const string ByteOrderLittle = "little";

        private const string CommandIdentityFieldPath = "field-path";

        private const string CommandIdentityCaseName = "case-name";

        private static readonly string[] TextRequiredFields =
        [
            RequestRouteMemberField,
            RouteTextTypeField,
            RoutePairArrayField,
            RouteKeyMemberField,
            RouteValueMemberField,
            RouteQueryKeyField,
            RouteSystemKeyField,
            RouteCommandKeyField,
            ResponseFlagField,
            ResponseCodeKeyField,
            ResponseInfoKeyField,
            AckResponseCnField,
            LengthMemberField,
            LengthFormatField,
            SegmentMemberField
        ];

        private static readonly string[] LegacyErrorScalarFields =
        [
            "unknownCommandCode",
            "passwordRejectCode",
            "systemTypeRejectCode",
            "errorRejectCode",
            "errorRejectInfo"
        ];

        private static readonly string[] TextOptionalFields =
        [
            RouteRegionMemberField,
            RouteRegionPairsField,
            RouteRegionTailField,
            RoutePasswordKeyField,
            RouteDeviceKeyField,
            RouteFlagKeyField,
            RegionTimeKeyField,
            RegionTimeFormatField,
            ResponsePasswordField,
            QueryStampFormatField
        ];

        private static readonly string[] BinaryRequiredFields =
        [
            RequestTypeParamsField,
            ResponseTypeParamsField,
            CommandIdentityField,
            ReplyTemplateField,
            ReplyCaseField,
            OutputPathField
        ];

        private static readonly string[] BinaryOnlyFields =
        [
            CommandIdentityField,
            CommandPathField,
            CommandCasePathField,
            RootByteOrderField,
            CommandMapField,
            ReplyRootTypeField,
            ReplyTemplateField,
            ReplyEnvelopeFieldsField,
            ReplyCaseField,
            OutputPathField,
            RejectRootTypeField,
            RejectCaseField,
            RejectTemplateField,
            ErrorReplyRootField,
            ErrorReplyCaseField,
            ErrorReplyFieldsField
        ];

        private static readonly string[] ErrorKeyVocabulary =
        [
            MSpecServerErrorKeys.UnknownCommand,
            MSpecServerErrorKeys.BadCredential,
            MSpecServerErrorKeys.BadSystem,
            MSpecServerErrorKeys.DecodeError,
            MSpecServerErrorKeys.BadAddress,
            MSpecServerErrorKeys.BadQuantity,
            MSpecServerErrorKeys.BadByteCount,
            MSpecServerErrorKeys.BadValue,
            MSpecServerErrorKeys.RangeUnavailable
        ];

        private static readonly Dictionary<string, MSpecServerEffect> EffectVocabulary = new(StringComparer.OrdinalIgnoreCase)
        {
            ["ack"] = MSpecServerEffect.Ack,
            ["put"] = MSpecServerEffect.Put,
            ["lookup"] = MSpecServerEffect.Lookup,
            ["lookup-or-put"] = MSpecServerEffect.LookupOrPut,
            ["dump"] = MSpecServerEffect.Dump,
            ["range-read"] = MSpecServerEffect.RangeRead,
            ["range-write"] = MSpecServerEffect.RangeWrite,
            ["custom"] = MSpecServerEffect.Custom
        };

        private static string EffectVocabularyText()
        {
            List<string> words = [.. EffectVocabulary.Keys];
            words.Sort(StringComparer.Ordinal);
            return string.Join("|", words);
        }

        private MSpecServerDeclaration()
        {
        }

        /// <summary>profile 名（<c>serverProfile</c> 属性值）。</summary>
        public string Name { get; private set; } = "";

        /// <summary>请求封套根类型名。</summary>
        public string RequestRootType { get; private set; } = "";

        /// <summary>响应封套根类型名。</summary>
        public string ResponseRootType { get; private set; } = "";

        /// <summary>请求封套里承载数据段文本的成员名。</summary>
        public string RequestRouteMember { get; private set; } = "";

        /// <summary>数据段文本类型名。</summary>
        public string RouteTextType { get; private set; } = "";

        /// <summary>数据段头部 pair 数组成员名。</summary>
        public string RoutePairArray { get; private set; } = "";

        /// <summary>pair 键成员名。</summary>
        public string RouteKeyMember { get; private set; } = "";

        /// <summary>pair 值成员名。</summary>
        public string RouteValueMember { get; private set; } = "";

        /// <summary>参数区成员名（空 ⇒ 无参数区）。</summary>
        public string RouteRegionMember { get; private set; } = "";

        /// <summary>参数区普通对数组成员名。</summary>
        public string RouteRegionPairs { get; private set; } = "";

        /// <summary>参数区末对数组成员名。</summary>
        public string RouteRegionTail { get; private set; } = "";

        /// <summary>请求编码键名。</summary>
        public string RouteQueryKey { get; private set; } = "";

        /// <summary>系统编码键名。</summary>
        public string RouteSystemKey { get; private set; } = "";

        /// <summary>命令编码键名。</summary>
        public string RouteCommandKey { get; private set; } = "";

        /// <summary>访问密码键名。</summary>
        public string RoutePasswordKey { get; private set; } = "";

        /// <summary>设备标识键名。</summary>
        public string RouteDeviceKey { get; private set; } = "";

        /// <summary>应答标志键名。</summary>
        public string RouteFlagKey { get; private set; } = "";

        /// <summary>参数区时间键名（空 ⇒ 无时间提升）。</summary>
        public string RegionTimeKey { get; private set; } = "";

        /// <summary>参数区时间键格式。</summary>
        public string RegionTimeFormat { get; private set; } = "";

        /// <summary>应答帧 Flag 值。</summary>
        public string ResponseFlag { get; private set; } = "";

        /// <summary>应答帧 PW 值。</summary>
        public string ResponsePassword { get; private set; } = "";

        /// <summary>应答码键名。</summary>
        public string ResponseCodeKey { get; private set; } = "";

        /// <summary>应答信息键名。</summary>
        public string ResponseInfoKey { get; private set; } = "";

        /// <summary>ack/put 应答包的命令码。</summary>
        public string AckResponseCommandCode { get; private set; } = "";

        /// <summary>成功应答码。</summary>
        public string SuccessResponseCode { get; private set; } = "";

        /// <summary>QN 为空时的补戳格式。</summary>
        public string QueryStampFormat { get; private set; } = "yyyyMMddHHmmssfff";

        /// <summary>响应封套长度字段名。</summary>
        public string LengthMember { get; private set; } = "";

        /// <summary>响应封套长度文本格式。</summary>
        public string LengthFormat { get; private set; } = "";

        /// <summary>响应封套数据段字段名。</summary>
        public string SegmentMember { get; private set; } = "";

        /// <summary>命令表（按声明顺序）。</summary>
        public IReadOnlyList<MSpecServerOperation> Operations { get; private set; } = [];

        /// <summary>profile 类型名（诊断标签用，与语料里的类型名一致）。</summary>
        public string ProfileTypeName { get; private set; } = "";

        /// <summary>
        ///     命令条目期望清单（<see cref="ExpectedOpsField"/>，按声明顺序；空 ⇒ 未声明精确集合）。
        /// </summary>
        public IReadOnlyList<string> ExpectedOps { get; private set; } = [];

        /// <summary>命令条目数下界（<see cref="MinOpsField"/>；0 ⇒ 未声明下界）。</summary>
        public int MinOps { get; private set; }

        /// <summary>封套模型（<see cref="EnvelopeField"/>；缺省 <see cref="MSpecServerEnvelope.Text"/>）。</summary>
        public MSpecServerEnvelope Envelope { get; private set; } = MSpecServerEnvelope.Text;

        /// <summary>
        ///     请求根类型的类型参数（键 = 形参名，值 = 已按形参类型转换的判别值）。
        ///     <para>
        ///         判别类型作根时**必须**传进编译式通道：探针实测 <c>parameters=null</c> 时
        ///         <c>ModbusADU</c> 解出 <c>null</c>（不是「解错」而是「解不出」）。
        ///     </para>
        /// </summary>
        public IReadOnlyDictionary<string, object> RequestTypeParams { get; private set; } =
            new Dictionary<string, object>(StringComparer.Ordinal);

        /// <summary>响应根类型的类型参数（语义同 <see cref="RequestTypeParams"/>）。</summary>
        public IReadOnlyDictionary<string, object> ResponseTypeParams { get; private set; } =
            new Dictionary<string, object>(StringComparer.Ordinal);

        /// <summary>二进制封套的命令身份种类（<c>field-path</c> | <c>case-name</c>；文本封套为空串）。</summary>
        public string CommandIdentity { get; private set; } = "";

        /// <summary>命令身份的字段路径原文（<c>commandIdentity='field-path'</c> 时非空）。</summary>
        /// <remarks>
        ///     保留**原文**是诊断需要（错误信息与证据要能逐字引用语料）；取值走
        ///     <see cref="CommandPaths"/>（已解析、已逐段走 AST）。
        /// </remarks>
        public string CommandPath { get; private set; } = "";

        /// <summary>
        ///     命令身份的**路径清单**（<c>commandPath</c> 按 <c>;</c> 切开后的逐条路径；单路径声明只有 1 条）。
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         多路径 = **复合判别键**：命令身份是各条路径取值组成的元组，命令映射表的键写成
        ///         <c>"4,true,0"</c>（如 <c>command,response,packetLength</c> 三段判别）。单路径时键就是那一个值，
        ///         与引入复合键之前的语义逐字节相同。
        ///     </para>
        ///     <para>
        ///         前缀匹配的合法性依据：语料 <c>typeSwitch</c> 的 case 允许只给前几段判别值
        ///         （<c>['0x0001','false' NullCommandRequest]</c> 这种只给两段的 case），所以「路径 3 条、键 2 段」
        ///         是那种 case 的声明形态，而不是漏写。
        ///     </para>
        /// </remarks>
        public IReadOnlyList<MSpecServerPath> CommandPaths { get; private set; } = [];

        /// <summary>命令身份的 case 名路径（<c>commandIdentity='case-name'</c> 时非空）。</summary>
        public string CommandCasePath { get; private set; } = "";

        /// <summary>
        ///     身份种类是否为 <c>case-name</c>（<c>field-path</c> 时 false）。运行期据此选
        ///     <see cref="CommandPath"/> 还是 <see cref="CommandCasePath"/> 作为取值路径。
        /// </summary>
        public bool CommandIdentityIsCaseName =>
            string.Equals(CommandIdentity, CommandIdentityCaseName, StringComparison.Ordinal);

        /// <summary>
        ///     语料根是否按**小端**解码/编码（<see cref="RootByteOrderField"/> = <c>little</c>；缺省 false = 大端）。
        /// </summary>
        /// <remarks>运行期把它翻成编译式通道的 <c>rootByteOrder</c> 实参（<c>null</c> = 大端，既有家族逐字节不变）。</remarks>
        public bool RootLittleEndian { get; private set; }

        /// <summary>
        ///     命令映射表（<see cref="CommandMapField"/>）：键 = 命令判别字段的取值文本，值 = <c>serverOp</c> 名。
        ///     <para>空表 ⇒ 运行期直接用判别值查命令码表（<c>requestCn</c>）；非空 ⇒ **只走映射表**，
        ///     未命中即拒绝（不回落到裸判别值）。</para>
        /// </summary>
        public IReadOnlyDictionary<string, string> CommandMap { get; private set; } =
            new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>应答根类型名（二进制封套；缺省 = <see cref="ResponseRootType"/>）。</summary>
        public string ReplyRootType { get; private set; } = "";

        /// <summary>profile 级应答模板原文（命令级可整体覆盖；文本封套为空）。</summary>
        public string ReplyTemplate { get; private set; } = "";

        /// <summary>profile 级应答 case 原文（显式 case 名或 <c>=request</c>）。</summary>
        public string ReplyCase { get; private set; } = "";

        /// <summary>profile 级原语输出落点原文（命令级可覆盖）。</summary>
        public string ReplyOutputPath { get; private set; } = "";

        /// <summary>profile 级的应答计划（没有命令级覆盖的命令直接复用它）。</summary>
        public MSpecServerReplyPlan? ProfileReply { get; private set; }

        /// <summary>profile 级应答**外壳**固定项原文（<c>replyEnvelopeFields</c>；文本封套为空）。</summary>
        public string ReplyEnvelopeFields { get; private set; } = "";

        /// <summary>
        ///     profile 级应答外壳固定项（已校验的 <c>path=expr</c> 列表）：**每条命令**的应答都先写这些项，
        ///     再写命令级模板。用于承载「随传输变」的 ADU 字段回显（TCP 的事务号/站号、RTU/ASCII 的地址）——
        ///     命令模板因此只需描述 PDU 形状，同一份命令表才能服务三份 profile。
        /// </summary>
        public IReadOnlyList<MSpecServerReplyAssignment> ReplyEnvelope { get; private set; } = [];

        /// <summary>拒绝应答的根类型名（缺省 = <see cref="ReplyRootType"/>）。</summary>
        public string RejectRootType { get; private set; } = "";

        /// <summary>profile 级拒绝应答模板原文（命令级可整体覆盖）。</summary>
        public string RejectTemplate { get; private set; } = "";

        /// <summary>profile 级拒绝 case 原文。</summary>
        public string RejectCase { get; private set; } = "";

        /// <summary>profile 级的拒绝计划（命令级没有覆盖时复用它）。</summary>
        public MSpecServerReplyPlan? ProfileReject { get; private set; }

        /// <summary>
        ///     profile 级的**错误应答计划**（<c>errorTable</c> 一组字段）。
        ///     <c>null</c> ⇒ 语料没声明错误面：拒绝路径保持「显式拒绝 + 空帧」。
        /// </summary>
        public MSpecServerErrorPlan? ErrorPlan { get; private set; }

        /// <summary>语料里声明的全部 profile 名（按声明顺序去重；重名由 <see cref="Build"/> 报错）。</summary>
        /// <param name="mergedFile">已合并的 AST。</param>
        /// <returns>profile 名清单。</returns>
        public static IReadOnlyList<string> EnumerateProfileNames(MSpecFile mergedFile)
        {
            if (mergedFile is null)
            {
                throw new ArgumentNullException(nameof(mergedFile));
            }

            List<string> names = [];
            foreach (TypeDefinition profile in ProfileTypes(mergedFile))
            {
                string name = AttributeText(profile.Attributes, ProfileAttributeName) ?? "";
                if (!names.Contains(name, StringComparer.Ordinal))
                {
                    names.Add(name);
                }
            }

            return names;
        }

        /// <summary>
        ///     从**合并后**的 AST 构建声明。任何一条校验失败都抛
        ///     <see cref="MSpecServerDeclarationException"/>（不返回「半成品声明」）。
        /// </summary>
        /// <remarks>
        ///     本重载要求语料里**恰好一个** profile（单 profile 语料的既有口径）。多 profile 语料
        ///     （同一工程的 TCP / RTU / ASCII 三份声明）必须点名加载：<see cref="Build(MSpecFile, string)"/>。
        /// </remarks>
        /// <param name="mergedFile">已合并同族协议语料的 AST。</param>
        /// <returns>校验通过的声明。</returns>
        public static MSpecServerDeclaration Build(MSpecFile mergedFile) => BuildCore(mergedFile, null);

        /// <summary>
        ///     点名构建语料里的某一份 profile（profile 名 = <c>serverProfile</c> 属性值）。
        /// </summary>
        /// <param name="mergedFile">已合并同族协议语料的 AST。</param>
        /// <param name="profileName">要加载的 profile 名（缺/重名都报错，错误信息列出已声明的名字）。</param>
        /// <returns>校验通过的声明。</returns>
        public static MSpecServerDeclaration Build(MSpecFile mergedFile, string profileName)
        {
            if (string.IsNullOrWhiteSpace(profileName))
            {
                throw new ArgumentException("profile 名不能为空。", nameof(profileName));
            }

            return BuildCore(mergedFile, profileName);
        }

        /// <summary>
        ///     构建并校验语料里的**每一份** profile。
        /// </summary>
        /// <remarks>
        ///     构建期闸（CodeGen 的 <c>MSPEC100</c>）必须走这个重载：一份文件里三份 profile 时，
        ///     只校验其中一份等于让另外两份的缺项/错键一路漂到启动期。
        /// </remarks>
        /// <param name="mergedFile">已合并同族协议语料的 AST。</param>
        /// <returns>按声明顺序的声明清单。</returns>
        public static IReadOnlyList<MSpecServerDeclaration> BuildAll(MSpecFile mergedFile)
        {
            if (mergedFile is null)
            {
                throw new ArgumentNullException(nameof(mergedFile));
            }

            List<string> names = [.. EnumerateProfileNames(mergedFile)];
            List<TypeDefinition> operationTypes = mergedFile.Types.OfType<TypeDefinition>()
                .Where(t => HasAttribute(t.Attributes, OperationAttributeName))
                .ToList();

            if (names.Count == 0 && operationTypes.Count == 0)
            {
                throw new MSpecServerDeclarationException(
                    ["语料里既没有 '" + ProfileAttributeName + "' 类型，也没有 '" + OperationAttributeName + "' 类型。"]);
            }

            if (names.Count == 0)
            {
                throw new MSpecServerDeclarationException(
                [
                    "必须恰好有一个类型带 '" + ProfileAttributeName + "' 属性，实际 0 个。"
                ]);
            }

            List<MSpecServerDeclaration> declarations = [];
            List<string> errors = [];
            foreach (string name in names)
            {
                try
                {
                    declarations.Add(BuildCore(mergedFile, name));
                }
                catch (MSpecServerDeclarationException exception)
                {
                    foreach (string error in exception.Errors)
                    {
                        if (!errors.Contains(error, StringComparer.Ordinal))
                        {
                            errors.Add(error);
                        }
                    }
                }
            }

            if (errors.Count > 0)
            {
                throw new MSpecServerDeclarationException(errors);
            }

            return declarations;
        }

        private static MSpecServerDeclaration BuildCore(MSpecFile mergedFile, string? profileName)
        {
            if (mergedFile is null)
            {
                throw new ArgumentNullException(nameof(mergedFile));
            }

            List<string> errors = [];
            Dictionary<string, ComplexTypeDefinition> types = new(StringComparer.Ordinal);
            foreach (ComplexTypeDefinition type in mergedFile.Types)
            {
                types[type.Name] = type;
            }

            List<TypeDefinition> profiles = ProfileTypes(mergedFile);
            List<TypeDefinition> operationTypes = mergedFile.Types.OfType<TypeDefinition>()
                .Where(t => HasAttribute(t.Attributes, OperationAttributeName))
                .ToList();

            if (profiles.Count == 0 && operationTypes.Count == 0)
            {
                throw new MSpecServerDeclarationException(
                    ["语料里既没有 '" + ProfileAttributeName + "' 类型，也没有 '" + OperationAttributeName + "' 类型。"]);
            }

            Dictionary<string, TypeDefinition> profilesByName = new(StringComparer.Ordinal);
            foreach (TypeDefinition candidate in profiles)
            {
                string candidateName = AttributeText(candidate.Attributes, ProfileAttributeName) ?? "";
                if (profilesByName.TryGetValue(candidateName, out TypeDefinition? existing))
                {
                    errors.Add("profile 名 '" + candidateName + "' 重复声明：type '" + existing.Name + "' 与 type '"
                        + candidate.Name + "'（profile 名是加载键，必须唯一）。");
                    continue;
                }

                profilesByName[candidateName] = candidate;
            }

            TypeDefinition? profile = null;
            if (profileName is null)
            {
                if (profiles.Count == 1)
                {
                    profile = profiles[0];
                }
                else
                {
                    errors.Add("必须恰好有一个类型带 '" + ProfileAttributeName + "' 属性，实际 "
                        + profiles.Count.ToString(CultureInfo.InvariantCulture) + " 个"
                        + (profiles.Count > 1
                            ? "（多 profile 语料必须点名加载：Build(merged, profileName) / "
                              + "LoadEmbedded(file, host, profileName)；已声明：" + DescribeProfileNames(profiles) + "）。"
                            : "。"));
                }
            }
            else if (profilesByName.TryGetValue(profileName, out TypeDefinition? named))
            {
                profile = named;
            }
            else
            {
                errors.Add("找不到 profile 名 '" + profileName + "'；语料声明的 profile 为："
                    + DescribeProfileNames(profiles) + "。");
            }

            if (operationTypes.Count == 0)
            {
                errors.Add("profile 存在但没有任何 '" + OperationAttributeName + "' 命令类型。");
            }

            if (errors.Count > 0)
            {
                throw new MSpecServerDeclarationException(errors);
            }

            TypeDefinition chosen = profile!;
            string label = "type '" + chosen.Name + "'";
            MSpecServerDeclaration declaration = new()
            {
                Name = AttributeText(chosen.Attributes, ProfileAttributeName) ?? "",
                ProfileTypeName = chosen.Name
            };

            declaration.Envelope = ParseEnvelope(chosen, label, errors);
            if (errors.Count > 0)
            {
                throw new MSpecServerDeclarationException(errors);
            }

            if (declaration.Envelope == MSpecServerEnvelope.Binary)
            {
                BuildBinaryEnvelope(declaration, chosen, label, types, errors);
            }
            else
            {
                BuildTextEnvelope(declaration, chosen, label, types, errors);
            }

            declaration.RequestTypeParams = ParseTypeParameters(
                types,
                declaration.RequestRootType,
                RequestTypeParamsField,
                ConstText(chosen, RequestTypeParamsField) ?? "",
                label,
                errors);
            declaration.ResponseTypeParams = ParseTypeParameters(
                types,
                declaration.ResponseRootType,
                ResponseTypeParamsField,
                ConstText(chosen, ResponseTypeParamsField) ?? "",
                label,
                errors);

            if (declaration.Envelope == MSpecServerEnvelope.Binary)
            {
                declaration.ProfileReply = BuildReplyPlan(
                    types,
                    label,
                    declaration.RequestRootType,
                    declaration.ResponseRootType,
                    declaration.RequestTypeParams,
                    declaration.ResponseTypeParams,
                    declaration.ReplyRootType,
                    declaration.ReplyTemplate,
                    declaration.ReplyCase,
                    declaration.ReplyOutputPath,
                    errors);

                if (declaration.ReplyEnvelopeFields.Length > 0)
                {
                    MSpecServerReplyPlan? envelope = BuildReplyPlan(
                        types,
                        label,
                        declaration.RequestRootType,
                        declaration.ResponseRootType,
                        declaration.RequestTypeParams,
                        declaration.ResponseTypeParams,
                        declaration.ReplyRootType,
                        declaration.ReplyEnvelopeFields,
                        "",
                        "",
                        errors,
                        ReplyEnvelopeFieldsField);

                    if (envelope is not null)
                    {
                        foreach (MSpecServerReplyAssignment assignment in envelope.Assignments)
                        {
                            if (assignment.Expression == MSpecServerReplyExpression.EffectData)
                            {
                                errors.Add(label + ": '" + ReplyEnvelopeFieldsField
                                    + "' 里不许出现 '$data'（原语输出只属于命令级 '" + ReplyTemplateField
                                    + "'；外壳固定项只有回显与字面量）。");
                            }
                        }

                        declaration.ReplyEnvelope = envelope.Assignments;
                    }
                }

                if (declaration.RejectCase.Trim().Length > 0 && declaration.RejectTemplate.Trim().Length > 0)
                {
                    declaration.ProfileReject = BuildReplyPlan(
                        types,
                        label,
                        declaration.RequestRootType,
                        declaration.ResponseRootType,
                        declaration.RequestTypeParams,
                        declaration.ResponseTypeParams,
                        declaration.RejectRootType,
                        declaration.RejectTemplate,
                        declaration.RejectCase,
                        ExtractEffectDataLanding(declaration.RejectTemplate),
                        errors);
                }
            }

            declaration.ErrorPlan = WireErrorPlan(declaration, chosen, label, types, errors);

            List<MSpecServerOperation> operations = [];
            HashSet<string> seenCommandCodes = new(StringComparer.Ordinal);
            HashSet<string> seenOperationNames = new(StringComparer.Ordinal);
            foreach (TypeDefinition operationType in operationTypes)
            {
                string opLabel = "type '" + operationType.Name + "'";
                string effectText = ConstText(operationType, OperationEffectField) ?? "";
                if (!TryParseEffect(effectText, out MSpecServerEffect effect))
                {
                    errors.Add(opLabel + ": effect '" + effectText + "' 不在词表 (" + EffectVocabularyText() + ") 内。");
                    continue;
                }

                MSpecServerOperation operation = new()
                {
                    Name = AttributeText(operationType.Attributes, OperationAttributeName) ?? operationType.Name,
                    CommandCode = ConstText(operationType, OperationRequestCnField) ?? "",
                    Effect = effect,
                    ReplyInfo = ConstText(operationType, OperationReplyInfoField) ?? "",
                    RejectInfo = ConstText(operationType, OperationRejectInfoField) ?? "",
                    LookupKeyPrefix = ConstText(operationType, OperationLookupKeyPrefixField) ?? "",
                    DataReplyCommandCode = ConstText(operationType, OperationDataReplyCnField) ?? "",
                    DataReplyInfo = ConstText(operationType, OperationDataReplyInfoField) ?? "Success"
                };

                string skip = ConstText(operationType, OperationPutSkipKeysField) ?? "";
                foreach (string key in skip.Split(','))
                {
                    string trimmed = key.Trim();
                    if (trimmed.Length > 0)
                    {
                        operation.PutSkipKeys.Add(trimmed);
                    }
                }

                if (operation.CommandCode.Length == 0)
                {
                    errors.Add(opLabel + ": 缺 '" + OperationRequestCnField + "'。");
                    continue;
                }

                if (!seenCommandCodes.Add(NormalizeCommandCode(operation.CommandCode)))
                {
                    errors.Add(opLabel + ": 命令码 '" + operation.CommandCode + "' 重复声明"
                        + "（归一后 '" + NormalizeCommandCode(operation.CommandCode) + "'）。");
                    continue;
                }

                if (!seenOperationNames.Add(operation.Name))
                {
                    errors.Add(opLabel + ": op 名 '" + operation.Name + "' 重复声明（'" + OperationAttributeName
                        + "' 是命令映射表的取值键，必须唯一）。");
                    continue;
                }

                if ((effect == MSpecServerEffect.Lookup || effect == MSpecServerEffect.LookupOrPut)
                    && operation.LookupKeyPrefix.Length == 0
                    && (ConstText(operationType, OperationLookupKeyPathField) ?? "").Trim().Length == 0)
                {
                    errors.Add(opLabel + ": effect '" + effectText + "' 必须给 '" + OperationLookupKeyPrefixField
                        + "'（值即键）或 '" + OperationLookupKeyPathField + "'（地址即键）。");
                    continue;
                }

                if (operation.DataReplyCommandCode.Length == 0)
                {
                    operation.DataReplyCommandCode = operation.CommandCode;
                }

                WireReplyPlan(declaration, operation, operationType, types, opLabel, errors);
                WireRejectPlan(declaration, operation, operationType, types, opLabel, errors);
                WireRangePlan(declaration, operation, operationType, types, opLabel, errors);
                WireOperationConstraints(declaration, operation, operationType, types, opLabel, errors);
                WireCustomEffect(operation, operationType, opLabel, errors);
                WireLookupKeyPath(declaration, operation, operationType, types, opLabel, errors);
                operations.Add(operation);
            }

            declaration.Operations = operations;
            ValidateCommandMapTargets(declaration, label, errors);
            ValidateErrorPlanCoverage(declaration, label, errors);

            string expectedOpsText = ConstText(chosen, ExpectedOpsField) ?? "";
            string minOpsText = ConstText(chosen, MinOpsField) ?? "";
            declaration.ExpectedOps = ParseExpectedOps(expectedOpsText, label, errors);
            declaration.MinOps = ParseMinOps(minOpsText, label, errors);

            if (expectedOpsText.Trim().Length == 0 && minOpsText.Trim().Length == 0)
            {
                errors.Add(label + ": 缺命令条目期望 —— 必须声明 '" + ExpectedOpsField + "'（命令码清单）或 '"
                    + MinOpsField + "'（条目数下界）；否则删掉一条服务端命令不会让构建失败（S6-b）。");
            }
            else if (errors.Count == 0)
            {
                CollectOperationExpectationErrors(label, declaration.ExpectedOps, declaration.MinOps, operations, errors);
            }

            if (errors.Count > 0)
            {
                throw new MSpecServerDeclarationException(DistinctErrors(errors));
            }

            return declaration;
        }

        private static List<string> DistinctErrors(List<string> errors)
        {
            List<string> distinct = [];
            foreach (string error in errors)
            {
                if (!distinct.Contains(error, StringComparer.Ordinal))
                {
                    distinct.Add(error);
                }
            }

            return distinct;
        }

        private static void BuildTextEnvelope(
            MSpecServerDeclaration declaration,
            TypeDefinition profile,
            string label,
            Dictionary<string, ComplexTypeDefinition> types,
            List<string> errors)
        {
            List<string> missing = [];
            declaration.RequestRootType = Require(profile, RequestRootTypeField, label, missing);
            declaration.ResponseRootType = Require(profile, ResponseRootTypeField, label, missing);
            declaration.SuccessResponseCode = Require(profile, SuccessCodeField, label, missing);

            foreach (string field in TextRequiredFields)
            {
                AssignTextField(declaration, field, Require(profile, field, label, missing));
            }

            _ = Require(profile, ErrorCodePathsField, label, missing);
            _ = Require(profile, ErrorTableField, label, missing);

            errors.AddRange(missing);

            foreach (string field in BinaryOnlyFields)
            {
                if (ConstText(profile, field) is not null)
                {
                    errors.Add(label + ": envelope 'text' 下不允许出现二进制封套字段 '" + field
                        + "'（两套模型不许并存；判别根/字段路径请改成 envelope 'binary'）。");
                }
            }

            declaration.RouteRegionMember = ConstText(profile, RouteRegionMemberField) ?? "";
            declaration.RouteRegionPairs = ConstText(profile, RouteRegionPairsField) ?? "";
            declaration.RouteRegionTail = ConstText(profile, RouteRegionTailField) ?? "";
            declaration.RoutePasswordKey = ConstText(profile, RoutePasswordKeyField) ?? "";
            declaration.RouteDeviceKey = ConstText(profile, RouteDeviceKeyField) ?? "";
            declaration.RouteFlagKey = ConstText(profile, RouteFlagKeyField) ?? "";
            declaration.RegionTimeKey = ConstText(profile, RegionTimeKeyField) ?? "";
            declaration.RegionTimeFormat = ConstText(profile, RegionTimeFormatField) ?? "";
            declaration.ResponsePassword = ConstText(profile, ResponsePasswordField) ?? "";
            declaration.QueryStampFormat = ConstText(profile, QueryStampFormatField) ?? "yyyyMMddHHmmssfff";

            if (declaration.RouteRegionMember.Length > 0
                && (declaration.RouteRegionPairs.Length == 0 || declaration.RouteRegionTail.Length == 0))
            {
                errors.Add(label + ": 声明了 '" + RouteRegionMemberField + "' 却没有同时给出 '"
                    + RouteRegionPairsField + "' / '" + RouteRegionTailField + "'。");
            }

            if (declaration.RegionTimeKey.Length > 0 && declaration.RegionTimeFormat.Length == 0)
            {
                errors.Add(label + ": 声明了 '" + RegionTimeKeyField + "' 却没有给出 '" + RegionTimeFormatField + "'。");
            }

            errors.AddRange(RequireType(types, declaration.RequestRootType, RequestRootTypeField, label));
            errors.AddRange(RequireType(types, declaration.ResponseRootType, ResponseRootTypeField, label));
            errors.AddRange(RequireType(types, declaration.RouteTextType, RouteTextTypeField, label));
            errors.AddRange(RequireRootTypeKind(types, declaration.RequestRootType, RequestRootTypeField, label));
            errors.AddRange(RequireRootTypeKind(types, declaration.ResponseRootType, ResponseRootTypeField, label));

            errors.AddRange(RequireMember(types, declaration.RequestRootType, declaration.RequestRouteMember, "请求根类型"));
            errors.AddRange(RequireMember(types, declaration.ResponseRootType, declaration.LengthMember, "响应根类型"));
            errors.AddRange(RequireMember(types, declaration.ResponseRootType, declaration.SegmentMember, "响应根类型"));
        }

        private static void BuildBinaryEnvelope(
            MSpecServerDeclaration declaration,
            TypeDefinition profile,
            string label,
            Dictionary<string, ComplexTypeDefinition> types,
            List<string> errors)
        {
            List<string> missing = [];
            declaration.RequestRootType = Require(profile, RequestRootTypeField, label, missing);
            declaration.ResponseRootType = Require(profile, ResponseRootTypeField, label, missing);
            declaration.SuccessResponseCode = Require(profile, SuccessCodeField, label, missing);

            foreach (string field in BinaryRequiredFields)
            {
                if (field == RequestTypeParamsField || field == ResponseTypeParamsField)
                {
                    continue;
                }

                string value = Require(profile, field, label, missing);
                if (field == CommandIdentityField)
                {
                    declaration.CommandIdentity = value;
                }
            }

            errors.AddRange(missing);

            declaration.CommandPath = ConstText(profile, CommandPathField) ?? "";
            declaration.CommandCasePath = ConstText(profile, CommandCasePathField) ?? "";

            if (declaration.CommandIdentity.Length > 0)
            {
                if (string.Equals(declaration.CommandIdentity, CommandIdentityFieldPath, StringComparison.OrdinalIgnoreCase))
                {
                    declaration.CommandIdentity = CommandIdentityFieldPath;
                    if (declaration.CommandPath.Length == 0)
                    {
                        errors.Add(label + ": '" + CommandIdentityField + "' = '" + CommandIdentityFieldPath
                            + "' 时必须给 '" + CommandPathField + "'（命令身份取自哪个字段）。");
                    }

                    if (declaration.CommandCasePath.Length > 0)
                    {
                        errors.Add(label + ": '" + CommandPathField + "' 与 '" + CommandCasePathField
                            + "' 互斥（同一个身份不能有两个来源）。");
                    }
                }
                else if (string.Equals(declaration.CommandIdentity, CommandIdentityCaseName, StringComparison.OrdinalIgnoreCase))
                {
                    declaration.CommandIdentity = CommandIdentityCaseName;
                    if (declaration.CommandCasePath.Length == 0)
                    {
                        errors.Add(label + ": '" + CommandIdentityField + "' = '" + CommandIdentityCaseName
                            + "' 时必须给 '" + CommandCasePathField + "'（case 名取自哪个字段）。");
                    }

                    if (declaration.CommandPath.Length > 0)
                    {
                        errors.Add(label + ": '" + CommandPathField + "' 与 '" + CommandCasePathField
                            + "' 互斥（同一个身份不能有两个来源）。");
                    }
                }
                else
                {
                    errors.Add(label + ": '" + CommandIdentityField + "' 的值 '" + declaration.CommandIdentity
                        + "' 不在词表 (" + CommandIdentityFieldPath + "|" + CommandIdentityCaseName + ") 内。");
                }
            }

            string byteOrderText = (ConstText(profile, RootByteOrderField) ?? "").Trim();
            if (byteOrderText.Length == 0 || string.Equals(byteOrderText, ByteOrderBig, StringComparison.OrdinalIgnoreCase))
            {
                declaration.RootLittleEndian = false;
            }
            else if (string.Equals(byteOrderText, ByteOrderLittle, StringComparison.OrdinalIgnoreCase))
            {
                declaration.RootLittleEndian = true;
            }
            else
            {
                errors.Add(label + ": '" + RootByteOrderField + "' 的值 '" + byteOrderText + "' 不在词表 ("
                    + ByteOrderBig + "|" + ByteOrderLittle + ") 内。");
            }

            foreach (string field in TextRequiredFields)
            {
                if (ConstText(profile, field) is not null)
                {
                    errors.Add(label + ": envelope 'binary' 下不允许出现文本封套字段 '" + field
                        + "'（两套模型不许并存；文本 profile 请把 '" + EnvelopeField + "' 设为 'text' 或删掉该字段）。");
                }
            }

            foreach (string field in TextOptionalFields)
            {
                if (ConstText(profile, field) is not null)
                {
                    errors.Add(label + ": envelope 'binary' 下不允许出现文本封套字段 '" + field
                        + "'（两套模型不许并存；文本 profile 请把 '" + EnvelopeField + "' 设为 'text' 或删掉该字段）。");
                }
            }

            errors.AddRange(RequireType(types, declaration.RequestRootType, RequestRootTypeField, label));
            errors.AddRange(RequireType(types, declaration.ResponseRootType, ResponseRootTypeField, label));
            errors.AddRange(RequireRootTypeKind(types, declaration.RequestRootType, RequestRootTypeField, label));
            errors.AddRange(RequireRootTypeKind(types, declaration.ResponseRootType, ResponseRootTypeField, label));

            IReadOnlyList<MSpecServerPathTarget>? identityTargets = ValidateCommandPaths(declaration, types, label, errors);
            ParseCommandMap(declaration, profile, label, identityTargets, errors);

            List<string> replyMissing = [];
            string replyRoot = ConstText(profile, ReplyRootTypeField) ?? "";
            declaration.ReplyRootType = replyRoot.Trim().Length == 0 ? declaration.ResponseRootType : replyRoot.Trim();
            declaration.ReplyTemplate = Require(profile, ReplyTemplateField, label, replyMissing);
            declaration.ReplyCase = Require(profile, ReplyCaseField, label, replyMissing);
            declaration.ReplyOutputPath = Require(profile, OutputPathField, label, replyMissing);
            errors.AddRange(replyMissing);

            declaration.ReplyEnvelopeFields = (ConstText(profile, ReplyEnvelopeFieldsField) ?? "").Trim();

            string rejectRoot = ConstText(profile, RejectRootTypeField) ?? "";
            declaration.RejectRootType = rejectRoot.Trim().Length == 0 ? declaration.ReplyRootType : rejectRoot.Trim();
            declaration.RejectTemplate = ConstText(profile, RejectTemplateField) ?? "";
            declaration.RejectCase = ConstText(profile, RejectCaseField) ?? "";
            if ((declaration.RejectTemplate.Trim().Length == 0) != (declaration.RejectCase.Trim().Length == 0))
            {
                errors.Add(label + ": '" + RejectCaseField + "' 与 '" + RejectTemplateField
                    + "' 必须成对声明（拒绝应答的 case 与值树缺一编不出帧）。");
            }
        }

        private static IReadOnlyList<MSpecServerPathTarget>? ValidateCommandPaths(
            MSpecServerDeclaration declaration,
            Dictionary<string, ComplexTypeDefinition> types,
            string label,
            List<string> errors)
        {
            if (declaration.CommandIdentity.Length == 0)
            {
                return null;
            }

            bool caseName = string.Equals(declaration.CommandIdentity, CommandIdentityCaseName, StringComparison.Ordinal);
            string fieldName = caseName ? CommandCasePathField : CommandPathField;
            string text = caseName ? declaration.CommandCasePath : declaration.CommandPath;
            if (text.Length == 0)
            {
                return null;
            }

            if (!types.TryGetValue(declaration.RequestRootType, out ComplexTypeDefinition? root))
            {
                return null;
            }

            IReadOnlyList<MSpecServerPath> paths;
            try
            {
                paths = MSpecServerPath.ParseMany(text);
            }
            catch (MSpecServerPathException exception)
            {
                errors.Add(label + ": '" + fieldName + "' 的路径 '" + text + "' 文法非法：" + exception.Message);
                return null;
            }

            declaration.CommandPaths = paths;

            if (caseName && paths.Count > 1)
            {
                errors.Add(label + ": '" + CommandCasePathField + "' 只接受**一条**路径（case 名是单值），实际声明了 "
                    + paths.Count.ToString(CultureInfo.InvariantCulture) + " 条：'" + text
                    + "'。复合判别键请用 '" + CommandPathField + "' + commandIdentity='field-path'。");
                return null;
            }

            List<Argument> rootParameters = ParametersOf(root);
            List<MSpecServerPathTarget> targets = [];
            bool failed = false;
            for (int i = 0; i < paths.Count; i++)
            {
                MSpecServerPath path = paths[i];
                string prefix = label + ": '" + fieldName + "' 的" + DescribePathIndex(paths.Count, i)
                    + " '" + path.Text + "'";
                MSpecServerPathTarget? target = path.Validate(types, root, out string? pathError, false, rootParameters);
                if (target is null)
                {
                    errors.Add(prefix + " 与语料不符：" + pathError);
                    failed = true;
                    continue;
                }

                if (caseName && target.Kind != MSpecServerPathValueKind.CaseName)
                {
                    errors.Add(prefix + " 取到的是 " + target.Describe()
                        + "，不是 case 名 —— 'case-name' 身份需要指向 typeSwitch 的 '_" + "type' 段。");
                    failed = true;
                    continue;
                }

                targets.Add(target);
            }

            return failed ? null : targets;
        }

        private static string DescribePathIndex(int count, int zeroBased) =>
            count <= 1 ? "路径" : "第 " + (zeroBased + 1).ToString(CultureInfo.InvariantCulture) + " 条路径";

        private static void ParseCommandMap(
            MSpecServerDeclaration declaration,
            TypeDefinition profile,
            string label,
            IReadOnlyList<MSpecServerPathTarget>? identityTargets,
            List<string> errors)
        {
            string? text = ConstText(profile, CommandMapField);
            if (text is null)
            {
                if (declaration.CommandPaths.Count > 1)
                {
                    errors.Add(label + ": '" + CommandPathField + "' 声明了 "
                        + declaration.CommandPaths.Count.ToString(CultureInfo.InvariantCulture)
                        + " 条路径（复合判别），但没有 '" + CommandMapField
                        + "' —— 复合键不是命令码，没有映射表就没有分派（要么只留一条路径，要么补上映射表）。");
                }

                return;
            }

            string trimmed = text.Trim();
            Dictionary<string, string> map = new(StringComparer.Ordinal);
            if (trimmed.Length == 0)
            {
                errors.Add(label + ": '" + CommandMapField + "' 为空（应为 k=v;k=v，键 = 判别值、值 = serverOp 名）。");
                declaration.CommandMap = map;
                return;
            }

            int pathCount = identityTargets?.Count ?? 0;
            foreach (string rawEntry in trimmed.Split(';'))
            {
                string entry = rawEntry.Trim();
                if (entry.Length == 0)
                {
                    errors.Add(label + ": '" + CommandMapField + "' 含空条目（应为 k=v;k=v）。");
                    continue;
                }

                int separator = entry.IndexOf('=');
                if (separator <= 0 || separator == entry.Length - 1)
                {
                    errors.Add(label + ": '" + CommandMapField + "' 的条目 '" + entry + "' 不是 k=v 形态。");
                    continue;
                }

                string key = entry[..separator].Trim();
                string value = entry[(separator + 1)..].Trim();
                if (key.Length == 0 || value.Length == 0)
                {
                    errors.Add(label + ": '" + CommandMapField + "' 的条目 '" + entry + "' 的键或值为空。");
                    continue;
                }

                string[] keySegments = key.Split(MSpecServerPath.KeySegmentSeparator);
                if (pathCount > 0 && keySegments.Length > pathCount)
                {
                    errors.Add(label + ": '" + CommandMapField + "' 的键 '" + key + "' 有 "
                        + keySegments.Length.ToString(CultureInfo.InvariantCulture)
                        + " 段，而 '" + CommandPathField + "' 只声明了 "
                        + pathCount.ToString(CultureInfo.InvariantCulture)
                        + " 条路径（键段数不能超过路径数：多出来的段没有取值来源）。");
                    continue;
                }

                List<string> normalizedSegments = [];
                bool keyFailed = false;
                for (int i = 0; i < keySegments.Length; i++)
                {
                    string segment = keySegments[i].Trim();
                    if (segment.Length == 0)
                    {
                        errors.Add(label + ": '" + CommandMapField + "' 的键 '" + key + "' 的第 "
                            + (i + 1).ToString(CultureInfo.InvariantCulture) + " 段为空。");
                        keyFailed = true;
                        break;
                    }

                    normalizedSegments.Add(NormalizeCommandCode(segment));

                    if (identityTargets is not null && i < identityTargets.Count)
                    {
                        ValidateCommandMapKey(
                            identityTargets[i],
                            segment,
                            key,
                            label,
                            keySegments.Length > 1 ? i + 1 : 0,
                            errors);
                    }
                }

                if (keyFailed)
                {
                    continue;
                }

                string normalizedKey = string.Join(MSpecServerPath.KeySegmentSeparator.ToString(), normalizedSegments);
                if (map.ContainsKey(normalizedKey))
                {
                    errors.Add(label + ": '" + CommandMapField + "' 重复声明判别值 '" + key + "'。");
                    continue;
                }

                map.Add(normalizedKey, value);
            }

            declaration.CommandMap = map;
        }

        private static void ValidateCommandMapKey(
            MSpecServerPathTarget target,
            string key,
            string fullKey,
            string label,
            int segmentPosition,
            List<string> errors)
        {
            string at = segmentPosition > 0
                ? " 的键 '" + fullKey + "' 的第 " + segmentPosition.ToString(CultureInfo.InvariantCulture) + " 段 '" + key + "'"
                : " 的键 '" + key + "'";

            if (target.Kind == MSpecServerPathValueKind.CaseName)
            {
                if (!target.CaseNames.Contains(key, StringComparer.Ordinal))
                {
                    errors.Add(label + ": '" + CommandMapField + "'" + at + " 不是 " + target.Describe()
                        + " 里的 case 名。");
                }

                return;
            }

            if (target.Kind == MSpecServerPathValueKind.Enumeration)
            {
                if (!target.EnumMembers.Contains(key, StringComparer.Ordinal))
                {
                    errors.Add(label + ": '" + CommandMapField + "'" + at + " 不是 " + target.Describe()
                        + " 的成员名（解码树里枚举是成员名，不是线上值）。");
                }

                return;
            }

            string baseType = target.ScalarBase ?? string.Empty;
            bool isBit = string.Equals(baseType, "bit", StringComparison.Ordinal);
            if (isBit
                && (string.Equals(key, "true", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(key, "false", StringComparison.OrdinalIgnoreCase)))
            {
                return;
            }

            bool numeric = isBit
                || string.Equals(baseType, "byte", StringComparison.Ordinal)
                || string.Equals(baseType, "uint", StringComparison.Ordinal)
                || string.Equals(baseType, "int", StringComparison.Ordinal);
            if (!numeric)
            {
                return;
            }

            if (!TryParseInteger(key, out long numericKey))
            {
                errors.Add(label + ": '" + CommandMapField + "'" + at + " 不是整数"
                    + (isBit ? "也不是 true/false" : string.Empty) + "，而判别字段是 " + target.Describe() + "。");
                return;
            }

            int? width = target.BitWidth;
            if (isBit)
            {
                width = 1;
            }
            else if (string.Equals(baseType, "byte", StringComparison.Ordinal))
            {
                width = 8;
            }

            if (width is not int bits || bits <= 0 || bits > 63)
            {
                return;
            }

            long upperBound = (1L << bits) - 1L;
            long lowerBound = string.Equals(baseType, "int", StringComparison.Ordinal) ? -(1L << (bits - 1)) : 0L;
            if (numericKey < lowerBound || numericKey > upperBound)
            {
                errors.Add(label + ": '" + CommandMapField + "'" + at + " 超出判别字段 "
                    + target.Describe() + " 的取值域 [" + lowerBound.ToString(CultureInfo.InvariantCulture)
                    + ", " + upperBound.ToString(CultureInfo.InvariantCulture) + "]。");
            }
        }

        private static void ValidateCommandMapTargets(
            MSpecServerDeclaration declaration,
            string label,
            List<string> errors)
        {
            if (declaration.CommandMap.Count == 0)
            {
                return;
            }

            List<string> declaredNames = [];
            foreach (MSpecServerOperation operation in declaration.Operations)
            {
                if (!declaredNames.Contains(operation.Name, StringComparer.Ordinal))
                {
                    declaredNames.Add(operation.Name);
                }
            }

            foreach (KeyValuePair<string, string> entry in declaration.CommandMap)
            {
                if (!declaredNames.Contains(entry.Value, StringComparer.Ordinal))
                {
                    errors.Add(label + ": '" + CommandMapField + "' 的条目 '" + entry.Key + "=" + entry.Value
                        + "' 指向未声明的 op 名（已声明：" + DescribeNames(declaredNames) + "）。");
                }
            }
        }

        /// <summary>
        ///     命令码归一：<c>0x03</c> / <c>3</c> / <c>3</c>（文本）三种字面量落到同一个键。
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         语料里 <c>requestCn "0x03"</c> 是合法取值（mspec 的 <c>[const string]</c> 原样回读），
        ///         而线上/解码树给出的命令身份是数值 <c>3</c>（<see cref="MSpecServerPath.NormalizeValue"/>）。
        ///         不归一就有两种失败形态：① 命令表键是 <c>0x03</c>、请求给 <c>3</c> ⇒ 全部命令「不支持」；
        ///         ② 同一命令写两种字面量 ⇒ 两条 op 各自只命中一半。两者都不报错（S-B 之前实测过 ①）。
        ///     </para>
        ///     <para>
        ///         归一规则：整数（十进制或 <c>0x</c> 十六进制）⇒ 十进制文本；其余（<c>2011</c> 之外的
        ///         <c>=request</c> / 枚举成员名 / 任意文本）⇒ 去空白后的原文。文本命令码本身就是
        ///         「按字面比」的语义，所以非数值项**不做**任何转换。
        ///     </para>
        /// </remarks>
        /// <param name="code">命令码原文（可为 <c>null</c>）。</param>
        /// <returns>归一后的命令码（空输入 ⇒ 空串）。</returns>
        public static string NormalizeCommandCode(string? code)
        {
            if (code is null)
            {
                return string.Empty;
            }

            string trimmed = code.Trim();
            if (trimmed.Length == 0)
            {
                return string.Empty;
            }

            if (TryParseInteger(trimmed, out long number))
            {
                return number.ToString(CultureInfo.InvariantCulture);
            }

            return trimmed;
        }

        private static MSpecServerErrorPlan? WireErrorPlan(
            MSpecServerDeclaration declaration,
            TypeDefinition profile,
            string label,
            Dictionary<string, ComplexTypeDefinition> types,
            List<string> errors)
        {
            bool text = declaration.Envelope != MSpecServerEnvelope.Binary;

            List<string> legacy = [];
            foreach (string field in LegacyErrorScalarFields)
            {
                if (ConstText(profile, field) is not null)
                {
                    legacy.Add(field);
                }
            }

            if (legacy.Count > 0)
            {
                errors.Add(label + ": 旧错误面标量 '" + string.Join("', '", legacy) + "' 已删除（D1 breaking）—— 改用 '"
                    + ErrorTableField + "'（语义键=码值）与 '" + ErrorCodePathsField + "'（落点）。");
            }

            string tableText = (ConstText(profile, ErrorTableField) ?? "").Trim();
            string codePathsText = (ConstText(profile, ErrorCodePathsField) ?? "").Trim();

            if (tableText.Length == 0)
            {
                foreach (string field in new[]
                {
                    ErrorCodePathsField, ErrorReplyRootField, ErrorReplyCaseField,
                    ErrorReplyCasePathField, ErrorReplyCaseMapField, ErrorReplyFieldsField
                })
                {
                    if (ConstText(profile, field) is not null)
                    {
                        errors.Add(label + ": 声明了 '" + field + "' 却没有 '" + ErrorTableField
                            + "'（错误面不完整：没有表就没有码值，拒绝路径仍会产空帧）。");
                    }
                }

                if (text)
                {
                    errors.Add(label + ": envelope 'text' 必须声明 '" + ErrorCodePathsField + "' 与 '" + ErrorTableField
                        + "' —— 拒绝码只能来自错误表（旧标量已删除，缺表 = 拒绝时无可应答）。");
                }

                return null;
            }

            List<string> slots = [];
            foreach (string raw in codePathsText.Split(','))
            {
                string trimmed = raw.Trim();
                if (trimmed.Length == 0)
                {
                    continue;
                }

                if (slots.Contains(trimmed, StringComparer.Ordinal))
                {
                    errors.Add(label + ": '" + ErrorCodePathsField + "' 重复声明落点 '" + trimmed + "'。");
                    continue;
                }

                slots.Add(trimmed);
            }


            MSpecServerErrorPlan plan = new() { IsText = text };

            if (text)
            {
                foreach (string field in new[]
                {
                    ErrorReplyRootField, ErrorReplyCaseField, ErrorReplyCasePathField,
                    ErrorReplyCaseMapField, ErrorReplyFieldsField
                })
                {
                    if (ConstText(profile, field) is not null)
                    {
                        errors.Add(label + ": envelope 'text' 下不允许出现 '" + field
                            + "'（文本应答没有值树与 case；错误码直接落进 '" + ErrorCodePathsField + "' 给的段键）。");
                    }
                }

                plan.TextSlots = slots;
            }
            else
            {
                string caseText = (ConstText(profile, ErrorReplyCaseField) ?? "").Trim();
                string casePathText = (ConstText(profile, ErrorReplyCasePathField) ?? "").Trim();
                string caseMapText = (ConstText(profile, ErrorReplyCaseMapField) ?? "").Trim();

                if (casePathText.Length == 0 && caseMapText.Length == 0)
                {
                    if (caseText.Length == 0)
                    {
                        errors.Add(label + ": envelope 'binary' 声明了 '" + ErrorTableField + "' 就必须给 '"
                            + ErrorReplyCaseField + "'（错误应答的 case 名），或 '"
                            + ErrorReplyCasePathField + "' + '" + ErrorReplyCaseMapField
                            + "'（按请求值选 case）。");
                    }
                }
                else
                {
                    if (caseText.Length > 0)
                    {
                        errors.Add(label + ": '" + ErrorReplyCaseField + "' 与 '" + ErrorReplyCasePathField
                            + "' / '" + ErrorReplyCaseMapField + "' 不能同时声明（错误 case 只能有一个来源）。");
                    }

                    if (casePathText.Length == 0)
                    {
                        errors.Add(label + ": 声明了 '" + ErrorReplyCaseMapField + "' 却没有 '"
                            + ErrorReplyCasePathField + "'（映射的值按哪个请求字段选？）。");
                    }

                    if (caseMapText.Length == 0)
                    {
                        errors.Add(label + ": 声明了 '" + ErrorReplyCasePathField + "' 却没有 '"
                            + ErrorReplyCaseMapField + "'（没有映射就选不出 case）。");
                    }
                }

                string rootText = (ConstText(profile, ErrorReplyRootField) ?? "").Trim();
                string rootType = rootText.Length > 0
                    ? rootText
                    : (declaration.ReplyRootType.Length > 0 ? declaration.ReplyRootType : declaration.ResponseRootType);
                plan.RootType = rootType;

                errors.AddRange(RequireType(types, rootType, ErrorReplyRootField, label));
                errors.AddRange(RequireRootTypeKind(types, rootType, ErrorReplyRootField, label));

                if (rootType.Length > 0 && types.TryGetValue(rootType, out ComplexTypeDefinition? root)
                    && root is TypeDefinition or DiscriminatedTypeDefinition)
                {
                    List<MSpecServerPath> codePaths = [];
                    List<bool> codeTargetIsText = [];
                    foreach (string slot in slots)
                    {
                        MSpecServerPath? path = ParseAndValidatePath(
                            slot, types, root, ErrorCodePathsField, label, false, errors);
                        if (path is null)
                        {
                            continue;
                        }

                        codePaths.Add(path);

                        MSpecServerPathTarget? target = path.Validate(types, root, out _, false);
                        codeTargetIsText.Add(target?.IsTextual ?? false);
                    }

                    plan.CodePaths = codePaths;
                    plan.CodeTargetIsText = codeTargetIsText;

                    string fieldsText = (ConstText(profile, ErrorReplyFieldsField) ?? "").Trim();
                    if (fieldsText.Length > 0)
                    {
                        foreach (string rawEntry in fieldsText.Split(';'))
                        {
                            int separator = rawEntry.IndexOf('=');
                            if (separator > 0
                                && string.Equals(rawEntry[(separator + 1)..].Trim(), "$data", StringComparison.Ordinal))
                            {
                                errors.Add(label + ": '" + ErrorReplyFieldsField + "' 里不许出现 '$data'（错误面没有原语输出；"
                                    + "码值由 '" + ErrorTableField + "' + '" + ErrorCodePathsField + "' 落到落点上）。");
                            }
                        }
                    }

                    plan.Plan = BuildReplyPlan(
                        types,
                        label,
                        declaration.RequestRootType,
                        declaration.ResponseRootType,
                        declaration.RequestTypeParams,
                        declaration.ResponseTypeParams,
                        rootType,
                        fieldsText,
                        casePathText.Length > 0 || caseMapText.Length > 0 ? string.Empty : caseText,
                        "",
                        errors);

                    if (casePathText.Length > 0 && caseMapText.Length > 0)
                    {
                        WireErrorCaseSelector(
                            declaration, types, root, plan, casePathText, caseMapText, label, errors);
                    }
                }
            }

            Dictionary<string, IReadOnlyList<string>> table = new(StringComparer.Ordinal);
            foreach (string rawEntry in tableText.Split(';'))
            {
                string entry = rawEntry.Trim();
                if (entry.Length == 0)
                {
                    errors.Add(label + ": '" + ErrorTableField + "' 含空条目（应为 语义键=码值[,码值]）。");
                    continue;
                }

                int separator = entry.IndexOf('=');
                if (separator <= 0)
                {
                    errors.Add(label + ": '" + ErrorTableField + "' 的条目 '" + entry + "' 不是 语义键=码值 形态。");
                    continue;
                }

                string key = entry[..separator].Trim();
                string valuesText = entry[(separator + 1)..].Trim();
                if (key.Length == 0)
                {
                    errors.Add(label + ": '" + ErrorTableField + "' 的条目 '" + entry + "' 的语义键为空。");
                    continue;
                }

                if (!IsKnownErrorKey(key))
                {
                    errors.Add(label + ": '" + ErrorTableField + "' 的语义键 '" + key + "' 不在封闭词表 ("
                        + ErrorKeyVocabularyText() + ") 内。");
                    continue;
                }

                if (table.ContainsKey(key))
                {
                    errors.Add(label + ": '" + ErrorTableField + "' 重复声明语义键 '" + key + "'。");
                    continue;
                }

                List<string> values = [];
                if (valuesText.Length > 0)
                {
                    foreach (string raw in valuesText.Split(','))
                    {
                        values.Add(raw.Trim());
                    }
                }

                if (values.Count != 0 && values.Count != slots.Count)
                {
                    errors.Add(label + ": '" + ErrorTableField + "' 的条目 '" + key + "' 有 "
                        + values.Count.ToString(CultureInfo.InvariantCulture) + " 个值，而 '"
                        + ErrorCodePathsField + "' 有 " + slots.Count.ToString(CultureInfo.InvariantCulture)
                        + " 个落点（要么 0 个值 = 换帧型错误，要么与落点一一对应）。");
                    continue;
                }

                if (slots.Count == 0 && values.Count > 0)
                {
                    errors.Add(label + ": '" + ErrorTableField + "' 的条目 '" + key + "' 有 "
                        + values.Count.ToString(CultureInfo.InvariantCulture) + " 个值，但没有 '"
                        + ErrorCodePathsField + "' 落点（值无处可落；换帧型错误必须把值留空）。");
                    continue;
                }

                table[key] = values;
            }

            plan.Table = table;
            return plan;
        }

        private static void WireErrorCaseSelector(
            MSpecServerDeclaration declaration,
            Dictionary<string, ComplexTypeDefinition> types,
            ComplexTypeDefinition root,
            MSpecServerErrorPlan plan,
            string casePathText,
            string caseMapText,
            string label,
            List<string> errors)
        {
            if (!types.TryGetValue(declaration.RequestRootType, out ComplexTypeDefinition? requestRoot))
            {
                errors.Add(label + ": '" + ErrorReplyCasePathField + "' = '" + casePathText + "' 指向请求根 '"
                    + declaration.RequestRootType + "'，但该类型不在语料里（选择器无根可挂）。");
                return;
            }

            plan.CaseSelectorPath = ParseAndValidatePath(
                casePathText, types, requestRoot, ErrorReplyCasePathField, label, false, errors);

            Dictionary<string, MSpecServerReplyCaseChoice> map = new(StringComparer.Ordinal);
            foreach (string rawEntry in caseMapText.Split(';'))
            {
                string entry = rawEntry.Trim();
                if (entry.Length == 0)
                {
                    errors.Add(label + ": '" + ErrorReplyCaseMapField + "' 含空条目（应为 选择器值=case 名）。");
                    continue;
                }

                int separator = entry.IndexOf('=');
                if (separator <= 0 || separator == entry.Length - 1)
                {
                    errors.Add(label + ": '" + ErrorReplyCaseMapField + "' 的条目 '" + entry
                        + "' 不是 选择器值=case 名 形态（'=' 两侧都必须有内容）。");
                    continue;
                }

                string valueText = NormalizeCommandCode(entry[..separator]);
                if (valueText.Length == 0)
                {
                    errors.Add(label + ": '" + ErrorReplyCaseMapField + "' 的条目 '" + entry + "' 的选择器值为空。");
                    continue;
                }

                if (map.ContainsKey(valueText))
                {
                    errors.Add(label + ": '" + ErrorReplyCaseMapField + "' 重复声明选择器值 '" + valueText + "'。");
                    continue;
                }

                string caseName = entry[(separator + 1)..].Trim();
                if (!TryResolveExplicitReplyCase(types, root, caseName, label, errors, out MSpecServerPath? casePath)
                    || casePath is null)
                {
                    continue;
                }

                map[valueText] = new MSpecServerReplyCaseChoice { CaseName = caseName, Path = casePath };
            }

            plan.CaseSelectorMap = map;
        }

        private static void ValidateErrorPlanCoverage(
            MSpecServerDeclaration declaration,
            string label,
            List<string> errors)
        {
            MSpecServerErrorPlan? plan = declaration.ErrorPlan;
            if (plan is null)
            {
                return;
            }

            HashSet<string> required = new(StringComparer.Ordinal) { MSpecServerErrorKeys.UnknownCommand };
            if (plan.IsText)
            {
                required.Add(MSpecServerErrorKeys.DecodeError);
                required.Add(MSpecServerErrorKeys.BadCredential);
                required.Add(MSpecServerErrorKeys.BadSystem);
            }

            bool anyRange = false;
            bool anyByteCount = false;
            bool anyEnum = false;
            foreach (MSpecServerOperation operation in declaration.Operations)
            {
                bool ownsRejectCode = operation.Reject is not null && operation.ViolationCode.Length > 0;

                if (operation.Range is not null && !ownsRejectCode)
                {
                    anyRange = true;
                    if (operation.Range.ByteCountPath is not null)
                    {
                        anyByteCount = true;
                    }
                }

                if (operation.ConstraintPath is not null && !ownsRejectCode)
                {
                    anyEnum = true;
                }
            }

            if (anyRange)
            {
                required.Add(MSpecServerErrorKeys.BadAddress);
                required.Add(MSpecServerErrorKeys.BadQuantity);
                required.Add(MSpecServerErrorKeys.RangeUnavailable);
            }

            if (anyByteCount)
            {
                required.Add(MSpecServerErrorKeys.BadByteCount);
            }

            if (anyEnum)
            {
                required.Add(MSpecServerErrorKeys.BadValue);
            }

            List<string> missing = [];
            foreach (string key in required)
            {
                if (!plan.Table.ContainsKey(key))
                {
                    missing.Add(key);
                }
            }

            if (missing.Count > 0)
            {
                missing.Sort(StringComparer.Ordinal);
                errors.Add(label + ": '" + ErrorTableField + "' 缺语义键 " + string.Join(", ", missing)
                    + "（声明面在这些失败点上会触达它们；缺一个就有一条拒绝路径产不出帧）。");
            }
        }

        private static bool IsKnownErrorKey(string key)
        {
            foreach (string candidate in ErrorKeyVocabulary)
            {
                if (string.Equals(candidate, key, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        private static string ErrorKeyVocabularyText() => string.Join("|", ErrorKeyVocabulary);

        private static void WireReplyPlan(
            MSpecServerDeclaration declaration,
            MSpecServerOperation operation,
            TypeDefinition operationType,
            Dictionary<string, ComplexTypeDefinition> types,
            string opLabel,
            List<string> errors)
        {
            string? opReplyRoot = ConstText(operationType, ReplyRootTypeField);
            string? opTemplate = ConstText(operationType, ReplyTemplateField);
            string? opCase = ConstText(operationType, ReplyCaseField);
            string? opOutput = ConstText(operationType, OutputPathField);

            if (declaration.Envelope != MSpecServerEnvelope.Binary)
            {
                foreach (KeyValuePair<string, string?> field in new[]
                {
                    new KeyValuePair<string, string?>(ReplyRootTypeField, opReplyRoot),
                    new KeyValuePair<string, string?>(ReplyTemplateField, opTemplate),
                    new KeyValuePair<string, string?>(ReplyCaseField, opCase),
                    new KeyValuePair<string, string?>(OutputPathField, opOutput)
                })
                {
                    if (field.Value is not null)
                    {
                        errors.Add(opLabel + ": envelope 'text' 下不允许出现二进制封套字段 '" + field.Key
                            + "'（两套模型不许并存；应答值树只对 envelope 'binary' 成立）。");
                    }
                }

                return;
            }

            if (opReplyRoot is null && opTemplate is null && opCase is null && opOutput is null)
            {
                operation.Reply = declaration.ProfileReply;
                return;
            }

            operation.Reply = BuildReplyPlan(
                types,
                opLabel,
                declaration.RequestRootType,
                declaration.ResponseRootType,
                declaration.RequestTypeParams,
                declaration.ResponseTypeParams,
                opReplyRoot ?? declaration.ReplyRootType,
                opTemplate ?? declaration.ReplyTemplate,
                opCase ?? declaration.ReplyCase,
                opOutput ?? declaration.ReplyOutputPath,
                errors);
        }

        private static string ExtractEffectDataLanding(string templateText)
        {
            foreach (string rawEntry in templateText.Split(';'))
            {
                int separator = rawEntry.IndexOf('=');
                if (separator <= 0)
                {
                    continue;
                }

                if (string.Equals(rawEntry[(separator + 1)..].Trim(), "$data", StringComparison.Ordinal))
                {
                    return rawEntry[..separator].Trim();
                }
            }

            return "";
        }

        private static void WireRejectPlan(
            MSpecServerDeclaration declaration,
            MSpecServerOperation operation,
            TypeDefinition operationType,
            Dictionary<string, ComplexTypeDefinition> types,
            string opLabel,
            List<string> errors)
        {
            string? opRoot = ConstText(operationType, RejectRootTypeField);
            string? opTemplate = ConstText(operationType, RejectTemplateField);
            string? opCase = ConstText(operationType, RejectCaseField);

            if (declaration.Envelope != MSpecServerEnvelope.Binary)
            {
                foreach (string field in new[] { RejectRootTypeField, RejectCaseField, RejectTemplateField })
                {
                    if (ConstText(operationType, field) is not null)
                    {
                        errors.Add(opLabel + ": envelope 'text' 下不允许出现拒绝应答字段 '" + field
                            + "'（拒绝应答是二进制值树模型；文本封套的错误面走 responseCodeKey）。");
                    }
                }

                return;
            }

            if (opRoot is null && opTemplate is null && opCase is null)
            {
                operation.Reject = declaration.ProfileReject;
                return;
            }

            if (opTemplate is null || opCase is null)
            {
                errors.Add(opLabel + ": '" + RejectCaseField + "' 与 '" + RejectTemplateField
                    + "' 必须成对声明（命令级覆盖是整体的：只给一半会让另一半悄悄沿用 profile 缺省）。");
                return;
            }

            operation.Reject = BuildReplyPlan(
                types,
                opLabel,
                declaration.RequestRootType,
                declaration.ResponseRootType,
                declaration.RequestTypeParams,
                declaration.ResponseTypeParams,
                opRoot ?? declaration.RejectRootType,
                opTemplate,
                opCase,
                ExtractEffectDataLanding(opTemplate),
                errors);
        }

        private static void WireRangePlan(
            MSpecServerDeclaration declaration,
            MSpecServerOperation operation,
            TypeDefinition operationType,
            Dictionary<string, ComplexTypeDefinition> types,
            string opLabel,
            List<string> errors)
        {
            bool isRange = operation.Effect == MSpecServerEffect.RangeRead
                || operation.Effect == MSpecServerEffect.RangeWrite;
            string[] rangeFields =
            [
                OperationSpaceField,
                OperationAddressPathField,
                OperationQuantityPathField,
                OperationValuePathField,
                OperationValueCodecField,
                OperationElementPackingField,
                OperationElementByteOrderField,
                OperationByteCountPathField,
                MSpecServerRangeConstraints.MinCountField,
                MSpecServerRangeConstraints.MaxCountField,
                MSpecServerRangeConstraints.ElementWidthField
            ];

            if (!isRange)
            {
                foreach (string field in rangeFields)
                {
                    if (ConstText(operationType, field) is not null)
                    {
                        errors.Add(opLabel + ": effect '" + operation.Effect + "' 不是区间原语，却声明了区间字段 '"
                            + field + "'（区间字段只对 range-read / range-write 成立）。");
                    }
                }

                return;
            }

            string effectText = operation.Effect == MSpecServerEffect.RangeRead ? "range-read" : "range-write";

            if (declaration.Envelope != MSpecServerEnvelope.Binary)
            {
                errors.Add(opLabel + ": effect '" + effectText
                    + "' 只对 envelope 'binary' 成立 —— 文本封套的数据源契约是 string → string 键值对，"
                    + "装不下区间值数组（E-4 的 fail-loud 边界，不做降级）。");
                return;
            }

            if (!types.TryGetValue(declaration.RequestRootType, out ComplexTypeDefinition? requestRoot))
            {
                return;
            }

            MSpecServerRangePlan plan = new();

            plan.Space = (ConstText(operationType, OperationSpaceField) ?? "").Trim();
            if (plan.Space.Length == 0)
            {
                errors.Add(opLabel + ": effect '" + effectText + "' 缺 '" + OperationSpaceField + "'（数据空间名）。");
            }

            plan.AddressPath = ParseRangePath(
                operationType, OperationAddressPathField, true, types, requestRoot, opLabel, errors);
            plan.QuantityPath = ParseRangePath(
                operationType, OperationQuantityPathField, true, types, requestRoot, opLabel, errors);

            string? valuePathText = ConstText(operationType, OperationValuePathField);
            if (operation.Effect == MSpecServerEffect.RangeWrite)
            {
                plan.ValuePath = ParseRangePath(
                    operationType, OperationValuePathField, true, types, requestRoot, opLabel, errors,
                    allowArrayTerminal: true);
            }
            else if (valuePathText is not null)
            {
                errors.Add(opLabel + ": effect 'range-read' 不允许声明 '" + OperationValuePathField
                    + "'（读没有输入值区；值来自数据源）。");
            }

            string? valueCodecText = ConstText(operationType, OperationValueCodecField);
            if (valueCodecText is not null)
            {
                string trimmedCodec = valueCodecText.Trim();
                if (operation.Effect != MSpecServerEffect.RangeWrite)
                {
                    errors.Add(opLabel + ": effect 'range-read' 不允许声明 '" + OperationValueCodecField
                        + "'（读的载荷来自数据源，没有线上文本要还原）。");
                }
                else if (trimmedCodec.Length == 0)
                {
                    errors.Add(opLabel + ": '" + OperationValueCodecField + "' 为空（要么不写，要么给名单内的变换名 "
                        + MSpecValueCodecs.ListNames() + "）。");
                }
                else if (!MSpecValueCodecs.TryResolve(trimmedCodec, out MSpecValueCodec resolvedValueCodec))
                {
                    errors.Add(opLabel + ": '" + OperationValueCodecField + "' 的值 '" + trimmedCodec
                        + "' 不在封闭名单 (" + MSpecValueCodecs.ListNames()
                        + ") 内（新增变换必须修订 ADR-0015 §2 并登记进 MSpecValueCodecs）。");
                }
                else
                {
                    plan.ValueCodec = resolvedValueCodec;
                    if (plan.ValuePath is not null)
                    {
                        MSpecServerPathTarget? valueTarget = plan.ValuePath.Validate(
                            types, requestRoot, out string? valuePathError, true);
                        if (valueTarget is null)
                        {
                            errors.Add(opLabel + ": '" + OperationValuePathField + "' 的落点无法判定形状：" + valuePathError);
                        }
                        else if (!valueTarget.IsArray
                            && !string.Equals(valueTarget.ScalarBase, "string", StringComparison.OrdinalIgnoreCase)
                            && !string.Equals(valueTarget.ScalarBase, "vstring", StringComparison.OrdinalIgnoreCase))
                        {
                            errors.Add(opLabel + ": '" + OperationValueCodecField + "' 要求 '" + OperationValuePathField
                                + "' 的值区是文本字段或 [array byte] 字段（实际 " + valueTarget.Describe()
                                + "）—— 变换消费的是 hexASCII 文本。");
                        }
                    }
                }
            }

            string packingText = (ConstText(operationType, OperationElementPackingField) ?? "").Trim();
            if (packingText.Length == 0)
            {
                errors.Add(opLabel + ": effect '" + effectText + "' 缺 '" + OperationElementPackingField
                    + "'（" + PackingByte + " | " + PackingBitLsb + "）。");
            }
            else if (string.Equals(packingText, PackingByte, StringComparison.OrdinalIgnoreCase))
            {
                plan.Packing = MSpecServerPacking.Byte;
            }
            else if (string.Equals(packingText, PackingBitLsb, StringComparison.OrdinalIgnoreCase))
            {
                plan.Packing = MSpecServerPacking.BitLsb;
            }
            else
            {
                errors.Add(opLabel + ": '" + OperationElementPackingField + "' 的值 '" + packingText
                    + "' 不在词表 (" + PackingByte + "|" + PackingBitLsb + ") 内。");
            }

            plan.ElementWidth = ParseRangeInt(
                operationType, MSpecServerRangeConstraints.ElementWidthField, true, 1, opLabel, errors);
            if (plan.ElementWidth < 1 || plan.ElementWidth > 8)
            {
                errors.Add(opLabel + ": '" + MSpecServerRangeConstraints.ElementWidthField + "' 必须在 [1, 8] 内（实际 "
                    + plan.ElementWidth.ToString(CultureInfo.InvariantCulture) + "）。");
                plan.ElementWidth = 1;
            }

            if (plan.Packing == MSpecServerPacking.BitLsb && plan.ElementWidth != 1)
            {
                errors.Add(opLabel + ": '" + OperationElementPackingField + "' = '" + PackingBitLsb
                    + "' 时 '" + MSpecServerRangeConstraints.ElementWidthField
                    + "' 必须是 1（一位一个元素；实际 " + plan.ElementWidth.ToString(CultureInfo.InvariantCulture) + "）。");
            }

            string byteOrderText = (ConstText(operationType, OperationElementByteOrderField) ?? "").Trim();
            if (byteOrderText.Length > 0)
            {
                if (string.Equals(byteOrderText, ByteOrderBig, StringComparison.OrdinalIgnoreCase))
                {
                    plan.ElementLittleEndian = false;
                }
                else if (string.Equals(byteOrderText, ByteOrderLittle, StringComparison.OrdinalIgnoreCase))
                {
                    plan.ElementLittleEndian = true;
                }
                else
                {
                    errors.Add(opLabel + ": '" + OperationElementByteOrderField + "' 的值 '" + byteOrderText
                        + "' 不在词表 (" + ByteOrderBig + "|" + ByteOrderLittle + ") 内。");
                }

                if (plan.Packing == MSpecServerPacking.BitLsb)
                {
                    errors.Add(opLabel + ": '" + OperationElementByteOrderField
                        + "' 对 bit-lsb 打包无意义（位没有字节序；字节内位序固定 LSB-first）。");
                }
            }

            plan.ByteCountPath = ParseRangePath(
                operationType, OperationByteCountPathField, false, types, requestRoot, opLabel, errors);

            plan.MinCount = ParseRangeInt(
                operationType, MSpecServerRangeConstraints.MinCountField, true, 1, opLabel, errors);
            plan.MaxCount = ParseRangeInt(
                operationType, MSpecServerRangeConstraints.MaxCountField, true, 1, opLabel, errors);
            if (plan.MinCount < 0)
            {
                errors.Add(opLabel + ": '" + MSpecServerRangeConstraints.MinCountField + "' 不能为负（实际 "
                    + plan.MinCount.ToString(CultureInfo.InvariantCulture) + "）。");
            }

            if (plan.MaxCount < plan.MinCount)
            {
                errors.Add(opLabel + ": '" + MSpecServerRangeConstraints.MaxCountField + "' ("
                    + plan.MaxCount.ToString(CultureInfo.InvariantCulture) + ") 小于 '"
                    + MSpecServerRangeConstraints.MinCountField + "' ("
                    + plan.MinCount.ToString(CultureInfo.InvariantCulture) + ")。");
            }

            operation.Range = plan;

            if (operation.Effect == MSpecServerEffect.RangeRead)
            {
                if (operation.Reply is null
                    || operation.Reply.Assignments.All(
                        assignment => assignment.Expression != MSpecServerReplyExpression.EffectData))
                {
                    errors.Add(opLabel + ": effect 'range-read' 的输出落点缺失 —— '" + ReplyTemplateField
                        + "' 必须有 '$data' 项（否则读到的值无处可落）。");
                }
            }
        }

        private static MSpecServerPath? ParseRangePath(
            TypeDefinition operationType,
            string fieldName,
            bool required,
            Dictionary<string, ComplexTypeDefinition> types,
            ComplexTypeDefinition requestRoot,
            string opLabel,
            List<string> errors,
            bool allowArrayTerminal = false)
        {
            string? text = ConstText(operationType, fieldName);
            if (text is null || text.Trim().Length == 0)
            {
                if (required)
                {
                    errors.Add(opLabel + ": 缺必填字段 '" + fieldName + "'（或值为空）。");
                }

                return null;
            }

            return ParseAndValidatePath(
                text.Trim(), types, requestRoot, fieldName, opLabel, allowArrayTerminal, errors);
        }

        private static int ParseRangeInt(
            TypeDefinition operationType,
            string fieldName,
            bool required,
            int fallback,
            string opLabel,
            List<string> errors)
        {
            string? text = ConstText(operationType, fieldName);
            if (text is null || text.Trim().Length == 0)
            {
                if (required)
                {
                    errors.Add(opLabel + ": 缺必填字段 '" + fieldName + "'（或值为空）。");
                }

                return fallback;
            }

            if (!int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value))
            {
                errors.Add(opLabel + ": '" + fieldName + "' 不是整数（实际 '" + text + "'）。");
                return fallback;
            }

            return value;
        }

        private static void ParseRequireEnum(
            string text,
            Dictionary<string, ComplexTypeDefinition> types,
            ComplexTypeDefinition requestRoot,
            string opLabel,
            MSpecServerOperation operation,
            List<string> errors)
        {
            int separator = text.IndexOf('=');
            if (separator <= 0 || separator == text.Length - 1)
            {
                errors.Add(opLabel + ": '" + MSpecServerRangeConstraints.RequireEnumField + "' 的取值 '" + text
                    + "' 不是 path=v1|v2 形态（'=' 两侧都必须有内容）。");
                return;
            }

            string pathText = text[..separator].Trim();
            string valuesText = text[(separator + 1)..].Trim();
            operation.ConstraintPath = ParseAndValidatePath(
                pathText, types, requestRoot, MSpecServerRangeConstraints.RequireEnumField, opLabel, false, errors);
            operation.ConstraintText = text;

            List<string> values = [];
            foreach (string raw in valuesText.Split('|'))
            {
                string trimmed = raw.Trim();
                if (trimmed.Length == 0)
                {
                    errors.Add(opLabel + ": '" + MSpecServerRangeConstraints.RequireEnumField + "' 的允许值集合含空项（'"
                        + text + "'）。");
                    continue;
                }

                values.Add(NormalizeCommandCode(trimmed));
            }

            if (values.Count == 0)
            {
                errors.Add(opLabel + ": '" + MSpecServerRangeConstraints.RequireEnumField + "' 没有给出任何允许值（'"
                    + text + "'）。");
            }

            operation.ConstraintValues = values;
        }

        private static void WireOperationConstraints(
            MSpecServerDeclaration declaration,
            MSpecServerOperation operation,
            TypeDefinition operationType,
            Dictionary<string, ComplexTypeDefinition> types,
            string opLabel,
            List<string> errors)
        {
            string? requireEnumText = ConstText(operationType, MSpecServerRangeConstraints.RequireEnumField);
            operation.ViolationCode = (ConstText(operationType, OperationViolationCodeField) ?? "").Trim();

            if (requireEnumText is not null)
            {
                if (declaration.Envelope != MSpecServerEnvelope.Binary)
                {
                    errors.Add(opLabel + ": '" + MSpecServerRangeConstraints.RequireEnumField
                        + "' 是二进制封套的字段路径；文本封套没有解码树。");
                }
                else if (types.TryGetValue(declaration.RequestRootType, out ComplexTypeDefinition? requestRoot))
                {
                    string trimmed = requireEnumText.Trim();
                    if (trimmed.Length == 0)
                    {
                        errors.Add(opLabel + ": '" + MSpecServerRangeConstraints.RequireEnumField + "' 为空。");
                    }
                    else
                    {
                        ParseRequireEnum(trimmed, types, requestRoot, opLabel, operation, errors);
                    }
                }
            }

            bool needsCode = operation.ConstraintPath is not null || operation.Range is not null;

            if (needsCode && operation.Reject is null && declaration.ErrorPlan is null)
            {
                errors.Add(opLabel + ": 约束违反需要拒绝应答 —— 命令级 '" + RejectCaseField + "'/'"
                    + RejectTemplateField + "' 与 profile 级 '" + ErrorTableField + "' 都没有声明（产不出拒绝帧）。");
                return;
            }

            if (!needsCode && operation.ViolationCode.Length > 0)
            {
                errors.Add(opLabel + ": '" + OperationViolationCodeField
                    + "' 只有在声明了约束（requireEnum 或 range-*）时才有意义。");
            }

            if (!needsCode || operation.Reject is null)
            {
                return;
            }

            if (operation.ViolationCode.Length == 0)
            {
                errors.Add(opLabel + ": 缺 '" + OperationViolationCodeField
                    + "'（命令级拒绝模板的 '$data' 取值；走 profile 错误表时这项不需要）。");
            }

            bool landsCode = false;
            foreach (MSpecServerReplyAssignment assignment in operation.Reject.Assignments)
            {
                if (assignment.Expression == MSpecServerReplyExpression.EffectData)
                {
                    landsCode = true;
                    break;
                }
            }

            if (!landsCode)
            {
                errors.Add(opLabel + ": '" + RejectTemplateField + "' 必须含 '$data' 项（约束违反的 '"
                    + OperationViolationCodeField + "' 没有落点就编不出错误帧）。");
            }
        }

        private static void WireCustomEffect(
            MSpecServerOperation operation,
            TypeDefinition operationType,
            string opLabel,
            List<string> errors)
        {
            string? custom = ConstText(operationType, OperationCustomEffectField);
            if (operation.Effect != MSpecServerEffect.Custom)
            {
                if (custom is not null)
                {
                    errors.Add(opLabel + ": '" + OperationCustomEffectField + "' 只对 effect='custom' 成立（实际 effect '"
                        + operation.Effect + "'）。");
                }

                return;
            }

            string trimmed = (custom ?? "").Trim();
            if (trimmed.Length == 0)
            {
                errors.Add(opLabel + ": effect 'custom' 必须给 '" + OperationCustomEffectField
                    + "'（已登记的宿主扩展点名；未登记的名字在运行期构造期抛）。");
                return;
            }

            operation.CustomEffect = trimmed;
        }

        private static void WireLookupKeyPath(
            MSpecServerDeclaration declaration,
            MSpecServerOperation operation,
            TypeDefinition operationType,
            Dictionary<string, ComplexTypeDefinition> types,
            string opLabel,
            List<string> errors)
        {
            string? text = ConstText(operationType, OperationLookupKeyPathField);
            if (text is null)
            {
                return;
            }

            if (operation.Effect != MSpecServerEffect.Lookup && operation.Effect != MSpecServerEffect.LookupOrPut)
            {
                errors.Add(opLabel + ": '" + OperationLookupKeyPathField + "' 只对 lookup / lookup-or-put 成立（实际 effect '"
                    + operation.Effect + "'）。");
                return;
            }

            if (operation.LookupKeyPrefix.Length > 0)
            {
                errors.Add(opLabel + ": '" + OperationLookupKeyPathField + "' 与 '" + OperationLookupKeyPrefixField
                    + "' 互斥（同一命令不能有两个取键来源）。");
            }

            if (declaration.Envelope != MSpecServerEnvelope.Binary)
            {
                errors.Add(opLabel + ": '" + OperationLookupKeyPathField
                    + "' 是二进制封套的字段路径；文本封套的取键走 '" + OperationLookupKeyPrefixField + "'。");
                return;
            }

            if (!types.TryGetValue(declaration.RequestRootType, out ComplexTypeDefinition? requestRoot))
            {
                return;
            }

            operation.LookupKeyPath = ParseAndValidatePath(
                text.Trim(), types, requestRoot, OperationLookupKeyPathField, opLabel, false, errors);
        }

        private static MSpecServerReplyPlan? BuildReplyPlan(
            Dictionary<string, ComplexTypeDefinition> types,
            string label,
            string requestRootTypeName,
            string responseRootTypeName,
            IReadOnlyDictionary<string, object> requestParameters,
            IReadOnlyDictionary<string, object> responseParameters,
            string replyRootTypeName,
            string templateText,
            string caseText,
            string outputText,
            List<string> errors,
            string templateFieldName = MSpecServerDeclaration.ReplyTemplateField)
        {
            int errorMark = errors.Count;
            string rootType = replyRootTypeName.Trim().Length == 0 ? responseRootTypeName : replyRootTypeName.Trim();
            MSpecServerReplyPlan plan = new() { RootType = rootType };
            errors.AddRange(RequireType(types, rootType, ReplyRootTypeField, label));
            errors.AddRange(RequireRootTypeKind(types, rootType, ReplyRootTypeField, label));
            if (!types.TryGetValue(rootType, out ComplexTypeDefinition? replyRoot))
            {
                return null;
            }

            types.TryGetValue(requestRootTypeName, out ComplexTypeDefinition? requestRoot);

            if (outputText.Trim().Length > 0)
            {
                MSpecServerPath? outputPath = ParseAndValidatePath(
                    outputText.Trim(), types, replyRoot, OutputPathField, label, true, errors);
                plan.OutputPath = outputPath;
            }

            List<MSpecServerReplyAssignment> assignments = [];
            bool sawData = false;
            bool hasTemplate = templateText.Trim().Length > 0;
            foreach (string rawEntry in hasTemplate ? templateText.Split(';') : [])
            {
                string entry = rawEntry.Trim();
                if (entry.Length == 0)
                {
                    errors.Add(label + ": '" + templateFieldName + "' 含空条目（应为 path=expr;path=expr）。");
                    continue;
                }

                int separator = entry.IndexOf('=');
                if (separator <= 0 || separator == entry.Length - 1)
                {
                    errors.Add(label + ": '" + templateFieldName + "' 的条目 '" + entry
                        + "' 不是 path=expr 形态（'=' 两侧都必须有内容）。");
                    continue;
                }

                string pathText = entry.Substring(0, separator).Trim();
                string exprText = entry.Substring(separator + 1).Trim();
                MSpecServerPath? target = ParseAndValidatePath(
                    pathText, types, replyRoot, templateFieldName, label, true, errors);
                if (target is null)
                {
                    continue;
                }

                MSpecServerReplyAssignment assignment = new() { Path = target, Text = entry };

                string rightText = exprText;
                MSpecValueCodec? valueCodec = null;
                MSpecValueCodecOutputKind codecOutput = MSpecValueCodecOutputKind.Text;
                if (TryParseReplyCodecCall(exprText, out string codecName, out string codecBaseText))
                {
                    if (!MSpecValueCodecs.TryResolve(codecName, out MSpecValueCodec resolvedCodec))
                    {
                        errors.Add(label + ": '" + templateFieldName + "' 的条目 '" + entry + "' 用了表外的值变换 '"
                            + codecName + "'（封闭名单：" + MSpecValueCodecs.ListNames()
                            + "；新增变换必须修订 ADR-0015 §2 并登记进 MSpecValueCodecs）。");
                        continue;
                    }

                    if (TryParseReplyCodecCall(codecBaseText, out _, out _))
                    {
                        errors.Add(label + ": '" + templateFieldName + "' 的条目 '" + entry
                            + "' 把值变换套了两层（变换不嵌套：一层包装足够，嵌套就开始长第二套表达式语言）。");
                        continue;
                    }

                    MSpecServerPathTarget? codecTarget = target.Validate(types, replyRoot, out string? codecTargetError, true);
                    if (codecTarget is null)
                    {
                        errors.Add(label + ": '" + templateFieldName + "' 的条目 '" + entry + "' 的落点 '"
                            + pathText + "' 无法判定形状：" + codecTargetError);
                        continue;
                    }

                    string? shapeError = ResolveCodecOutputShape(codecTarget, out codecOutput);
                    if (shapeError is not null)
                    {
                        errors.Add(label + ": '" + templateFieldName + "' 的条目 '" + entry + "' 的落点 '"
                            + pathText + "' " + shapeError);
                        continue;
                    }

                    valueCodec = resolvedCodec;
                    rightText = codecBaseText;
                }

                if (string.Equals(rightText, "$data", StringComparison.Ordinal))
                {
                    if (sawData)
                    {
                        errors.Add(label + ": '" + templateFieldName + "' 里 '$data' 出现多次"
                            + "（原语只有一个输出值）。");
                        continue;
                    }

                    sawData = true;
                    assignment.Expression = MSpecServerReplyExpression.EffectData;
                    if (plan.OutputPath is not null
                        && !string.Equals(pathText, outputText.Trim(), StringComparison.Ordinal))
                    {
                        errors.Add(label + ": '" + templateFieldName + "' 的 '$data' 落点 '" + pathText
                            + "' 与 '" + OutputPathField + "' = '" + outputText.Trim()
                            + "' 不一致（同一个值不许有两个落点）。");
                        continue;
                    }
                }
                else if (rightText.StartsWith("$data.", StringComparison.Ordinal))
                {
                    string memberText = rightText.Substring("$data".Length).Trim();
                    if (memberText.Length < 2 || memberText[0] != '.')
                    {
                        errors.Add(label + ": '" + templateFieldName + "' 的条目 '" + entry
                            + "' 的右值不是 '$data' 或 '$data.<成员路径>'（成员路径必须带 '.' 起头）。");
                        continue;
                    }

                    MSpecServerPath memberPath;
                    try
                    {
                        memberPath = MSpecServerPath.Parse(memberText.Substring(1));
                    }
                    catch (MSpecServerPathException exception)
                    {
                        errors.Add(label + ": '" + templateFieldName + "' 的 '$data" + memberText
                            + "' 成员路径文法非法：" + exception.Message);
                        continue;
                    }

                    bool touchesCaseName = false;
                    foreach (MSpecServerPathSegment segment in memberPath.Segments)
                    {
                        if (string.Equals(segment.Name, MSpecServerPath.CaseNameSegment, StringComparison.Ordinal))
                        {
                            touchesCaseName = true;
                            break;
                        }
                    }

                    if (touchesCaseName)
                    {
                        errors.Add(label + ": '" + templateFieldName + "' 的 '$data" + memberText
                            + "' 指向 case 名；case 名只由 '" + ReplyCaseField + "' 表达（同一个身份不许有两个来源）。");
                        continue;
                    }

                    assignment.Expression = MSpecServerReplyExpression.EffectData;
                    assignment.EffectDataPath = memberPath;
                }
                else if (rightText.StartsWith("@", StringComparison.Ordinal))
                {
                    string requestPathText = rightText.Substring(1).Trim();
                    if (requestRoot is null)
                    {
                        errors.Add(label + ": '" + templateFieldName + "' 的 '@" + requestPathText
                            + "' 无法校验：请求根类型 '" + requestRootTypeName + "' 不存在。");
                        continue;
                    }

                    MSpecServerPath? requestPath = ParseAndValidatePath(
                        requestPathText, types, requestRoot, templateFieldName, label, false, errors);
                    if (requestPath is null)
                    {
                        continue;
                    }

                    assignment.Expression = MSpecServerReplyExpression.RequestValue;
                    assignment.RequestPath = requestPath;
                }
                else if (TryParseReplyLiteral(rightText, out object? literal))
                {
                    assignment.Expression = MSpecServerReplyExpression.Literal;
                    assignment.Literal = literal;
                }
                else
                {
                    errors.Add(label + ": '" + templateFieldName + "' 的条目 '" + entry + "' 的右值 '" + rightText
                        + "' 不在封闭集内（只允许：字面量（数值含 0x / true|false / \"文本\"）、"
                        + "'@<请求路径>'、'$data'、'$data.<成员路径>'，以及这些右值外面套一层值变换 "
                        + "'<变换名>(<右值>)'，变换名取自 " + MSpecValueCodecs.ListNames() + "）。");
                    continue;
                }

                assignment.Codec = valueCodec;
                assignment.CodecOutput = codecOutput;
                assignments.Add(assignment);
            }

            plan.Assignments = assignments;

            string trimmedCase = caseText.Trim();
            if (trimmedCase.Length == 0)
            {
                return errors.Count > errorMark ? null : plan;
            }

            if (string.Equals(trimmedCase, ReplyCaseFromRequest, StringComparison.Ordinal))
            {
                plan.CaseFromRequest = true;
                if (!TryResolveRequestCasePairing(
                        types, replyRoot, requestParameters, responseParameters, label, errors, out MSpecServerPath? caseNamePath, out IReadOnlyDictionary<string, string>? map))
                {
                    return null;
                }

                plan.CaseNamePath = caseNamePath;
                plan.RequestCaseMap = map!;
            }
            else if (TryResolveExplicitReplyCase(types, replyRoot, trimmedCase, label, errors, out MSpecServerPath? explicitPath))
            {
                plan.CaseName = trimmedCase;
                plan.CaseNamePath = explicitPath;
            }
            else
            {
                return null;
            }

            return errors.Count > errorMark ? null : plan;
        }

        private static MSpecServerPath? ParseAndValidatePath(
            string text,
            Dictionary<string, ComplexTypeDefinition> types,
            ComplexTypeDefinition root,
            string fieldName,
            string label,
            bool allowArrayTerminal,
            List<string> errors)
        {
            MSpecServerPath path;
            try
            {
                path = MSpecServerPath.Parse(text);
            }
            catch (MSpecServerPathException exception)
            {
                errors.Add(label + ": '" + fieldName + "' 的路径 '" + text + "' 文法非法：" + exception.Message);
                return null;
            }

            MSpecServerPathTarget? target = path.Validate(types, root, out string? pathError, allowArrayTerminal);
            if (target is null)
            {
                errors.Add(label + ": '" + fieldName + "' = '" + text + "' 与语料不符：" + pathError);
                return null;
            }

            if (target.Kind == MSpecServerPathValueKind.CaseName)
            {
                errors.Add(label + ": '" + fieldName + "' = '" + text
                    + "' 指向 case 名；case 名只由 '" + ReplyCaseField + "' 表达（同一个身份不许有两个来源）。");
                return null;
            }

            return path;
        }

        private static bool TryParseReplyCodecCall(string text, out string codecName, out string innerText)
        {
            codecName = string.Empty;
            innerText = string.Empty;
            string trimmed = text.Trim();
            if (trimmed.Length < 4 || trimmed[trimmed.Length - 1] != ')' || trimmed[0] == '"')
            {
                return false;
            }

            int open = trimmed.IndexOf('(');
            if (open <= 0)
            {
                return false;
            }

            string name = trimmed.Substring(0, open).Trim();
            if (name.Length == 0)
            {
                return false;
            }

            for (int index = 0; index < name.Length; index++)
            {
                char ch = name[index];
                bool isLetter = (ch >= 'A' && ch <= 'Z') || (ch >= 'a' && ch <= 'z') || ch == '_';
                bool isDigit = ch >= '0' && ch <= '9';
                if (!isLetter && !(isDigit && index > 0))
                {
                    return false;
                }
            }

            string inner = trimmed.Substring(open + 1, trimmed.Length - open - 2).Trim();
            if (inner.Length == 0)
            {
                return false;
            }

            codecName = name;
            innerText = inner;
            return true;
        }

        private static string? ResolveCodecOutputShape(MSpecServerPathTarget target, out MSpecValueCodecOutputKind output)
        {
            output = MSpecValueCodecOutputKind.Text;
            if (target.IsArray)
            {
                if (!string.Equals(target.ArrayElementBase, "byte", StringComparison.OrdinalIgnoreCase))
                {
                    return "是数组字段，但元素类型是 '" + (target.ArrayElementBase ?? "?")
                        + "'（值变换产出的是 ASCII 字符码，只能落进 [array byte]）。";
                }

                output = MSpecValueCodecOutputKind.TextBytes;
                return null;
            }

            if (string.Equals(target.ScalarBase, "string", StringComparison.OrdinalIgnoreCase)
                || string.Equals(target.ScalarBase, "vstring", StringComparison.OrdinalIgnoreCase))
            {
                output = MSpecValueCodecOutputKind.Text;
                return null;
            }

            return "是 " + target.Describe() + "（值变换的落点必须是文本字段或 [array byte] 字段）。";
        }

        private static bool TryParseReplyLiteral(string text, out object? value)
        {
            value = null;
            if (text.Length == 0)
            {
                return false;
            }

            if (string.Equals(text, "true", StringComparison.OrdinalIgnoreCase))
            {
                value = true;
                return true;
            }

            if (string.Equals(text, "false", StringComparison.OrdinalIgnoreCase))
            {
                value = false;
                return true;
            }

            if (text.StartsWith("\"", StringComparison.Ordinal))
            {
                if (text.Length < 2 || !text.EndsWith("\"", StringComparison.Ordinal))
                {
                    return false;
                }

                value = text.Substring(1, text.Length - 2);
                return true;
            }

            if (TryParseInteger(text, out long integer))
            {
                value = integer;
                return true;
            }

            if (text.IndexOf('.') >= 0
                && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double number))
            {
                value = number;
                return true;
            }

            return false;
        }

        private static bool TryResolveExplicitReplyCase(
            Dictionary<string, ComplexTypeDefinition> types,
            ComplexTypeDefinition replyRoot,
            string caseName,
            string label,
            List<string> errors,
            out MSpecServerPath? caseNamePath)
        {
            caseNamePath = null;
            List<MSpecServerPathCaseSite> sites = MSpecServerPath.CollectCaseSites(types, replyRoot);
            List<MSpecServerPathCaseSite> hits = [];
            List<string> allCases = [];
            foreach (MSpecServerPathCaseSite site in sites)
            {
                foreach (TypeSwitchCase candidate in site.TypeSwitch.Cases)
                {
                    if (candidate.Name.Length > 0 && !allCases.Contains(candidate.Name, StringComparer.Ordinal))
                    {
                        allCases.Add(candidate.Name);
                    }

                    if (string.Equals(candidate.Name, caseName, StringComparison.Ordinal)
                        && !hits.Contains(site))
                    {
                        hits.Add(site);
                    }
                }
            }

            if (hits.Count == 0)
            {
                errors.Add(label + ": '" + ReplyCaseField + "' = '" + caseName + "' 在应答根 '" + replyRoot.Name
                    + "' 的可达类型里找不到（可达 case："
                    + (allCases.Count == 0 ? "（无）" : string.Join(", ", allCases)) + "）。");
                return false;
            }

            if (hits.Count > 1)
            {
                List<string> paths = [];
                foreach (MSpecServerPathCaseSite site in hits)
                {
                    paths.Add(site.Path.Length == 0 ? "（根）" : site.Path);
                }

                errors.Add(label + ": '" + ReplyCaseField + "' = '" + caseName + "' 在应答根里有多个落点（"
                    + string.Join(", ", paths) + "），无法判定写哪一个 '_type'。");
                return false;
            }

            caseNamePath = ComposeCaseNamePath(hits[0].Path);
            return true;
        }

        private static bool TryResolveRequestCasePairing(
            Dictionary<string, ComplexTypeDefinition> types,
            ComplexTypeDefinition replyRoot,
            IReadOnlyDictionary<string, object> requestParameters,
            IReadOnlyDictionary<string, object> responseParameters,
            string label,
            List<string> errors,
            out MSpecServerPath? caseNamePath,
            out IReadOnlyDictionary<string, string>? map)
        {
            caseNamePath = null;
            map = null;
            List<MSpecServerPathCaseSite> sites = MSpecServerPath.CollectCaseSites(types, replyRoot);
            List<MSpecServerPathCaseSite> usable = [];
            List<IReadOnlyDictionary<string, string>> maps = [];
            foreach (MSpecServerPathCaseSite site in sites)
            {
                Dictionary<string, string>? pairing = BuildCasePairing(
                    site.TypeSwitch, requestParameters, responseParameters, out bool anyNonIdentity);
                if (pairing is null || !anyNonIdentity)
                {
                    continue;
                }

                usable.Add(site);
                maps.Add(pairing);
            }

            if (usable.Count == 0)
            {
                errors.Add(label + ": '" + ReplyCaseField + "' = '" + ReplyCaseFromRequest
                    + "' 在应答根 '" + replyRoot.Name + "' 的可达类型里找不到「请求/响应 case 随判别参数翻转」的"
                    + " typeSwitch（检查 requestTypeParams / responseTypeParams 是否真的给出两侧不同的判别值；"
                    + "否则请改成显式 case 名）。");
                return false;
            }

            if (usable.Count > 1)
            {
                List<string> paths = [];
                foreach (MSpecServerPathCaseSite site in usable)
                {
                    paths.Add(site.Path.Length == 0 ? "（根）" : site.Path);
                }

                errors.Add(label + ": '" + ReplyCaseField + "' = '" + ReplyCaseFromRequest + "' 有多个候选落点（"
                    + string.Join(", ", paths) + "），无法判定 —— 请改成显式 case 名。");
                return false;
            }

            caseNamePath = ComposeCaseNamePath(usable[0].Path);
            map = maps[0];
            return true;
        }

        private static MSpecServerPath ComposeCaseNamePath(string containerPath) =>
            MSpecServerPath.Parse(containerPath.Length == 0
                ? MSpecServerPath.CaseNameSegment
                : containerPath + "." + MSpecServerPath.CaseNameSegment);

        private static Dictionary<string, string>? BuildCasePairing(
            TypeSwitchField typeSwitch,
            IReadOnlyDictionary<string, object> requestParameters,
            IReadOnlyDictionary<string, object> responseParameters,
            out bool anyNonIdentity)
        {
            anyNonIdentity = false;
            Dictionary<int, string> flips = new();
            for (int i = 0; i < typeSwitch.Discriminators.Count; i++)
            {
                string name = typeSwitch.Discriminators[i].Name;
                if (!requestParameters.TryGetValue(name, out object? requestValue)
                    || !responseParameters.TryGetValue(name, out object? responseValue))
                {
                    continue;
                }

                string? requestToken = NormalizeParameterToken(requestValue);
                string? responseToken = NormalizeParameterToken(responseValue);
                if (requestToken is null || responseToken is null
                    || string.Equals(requestToken, responseToken, StringComparison.Ordinal))
                {
                    continue;
                }

                flips[i] = responseToken;
            }

            Dictionary<string, string> pairing = new(StringComparer.Ordinal);
            foreach (TypeSwitchCase caseStatement in typeSwitch.Cases)
            {
                if (caseStatement.Name.Length == 0)
                {
                    continue;
                }

                List<string?> tokens = new();
                bool comparable = caseStatement.DiscriminatorValues.Count == typeSwitch.Discriminators.Count;
                foreach (Expression value in caseStatement.DiscriminatorValues)
                {
                    tokens.Add(value is WildcardExpression ? null : NormalizeDiscriminatorToken(value));
                    if (value is WildcardExpression)
                    {
                        comparable = false;
                    }
                }

                if (!comparable)
                {
                    pairing[caseStatement.Name] = caseStatement.Name;
                    continue;
                }

                List<string?> target = new(tokens);
                bool flipped = false;
                foreach (KeyValuePair<int, string> flip in flips)
                {
                    string name = typeSwitch.Discriminators[flip.Key].Name;
                    string? requestToken = NormalizeParameterToken(requestParameters[name]!);
                    if (!string.Equals(tokens[flip.Key], requestToken, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    target[flip.Key] = flip.Value;
                    flipped = true;
                }

                if (!flipped)
                {
                    pairing[caseStatement.Name] = caseStatement.Name;
                    continue;
                }

                string? matched = null;
                int matchCount = 0;
                foreach (TypeSwitchCase candidate in typeSwitch.Cases)
                {
                    if (candidate.DiscriminatorValues.Count != typeSwitch.Discriminators.Count)
                    {
                        continue;
                    }

                    bool equal = true;
                    for (int i = 0; i < target.Count; i++)
                    {
                        string? candidateToken = candidate.DiscriminatorValues[i] is WildcardExpression
                            ? null
                            : NormalizeDiscriminatorToken(candidate.DiscriminatorValues[i]);
                        if (!string.Equals(candidateToken, target[i], StringComparison.Ordinal))
                        {
                            equal = false;
                            break;
                        }
                    }

                    if (!equal)
                    {
                        continue;
                    }

                    matchCount++;
                    matched = candidate.Name;
                }

                if (matchCount != 1 || matched is null || matched.Length == 0)
                {
                    continue;
                }

                pairing[caseStatement.Name] = matched;
                if (!string.Equals(matched, caseStatement.Name, StringComparison.Ordinal))
                {
                    anyNonIdentity = true;
                }
            }

            return pairing;
        }

        private static string? NormalizeDiscriminatorToken(Expression? expression)
        {
            if (expression is LiteralExpression literal)
            {
                if (literal.Kind == LiteralKind.Boolean)
                {
                    return literal.Value is bool flag && flag ? "true" : "false";
                }

                if (literal.Kind == LiteralKind.Integer || literal.Kind == LiteralKind.Hex)
                {
                    return literal.Value is string text
                        ? (TryParseInteger(text, out long parsed) ? parsed.ToString(CultureInfo.InvariantCulture) : text)
                        : Convert.ToInt64(literal.Value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
                }

                if (literal.Kind == LiteralKind.Float)
                {
                    return Convert.ToDouble(literal.Value, CultureInfo.InvariantCulture).ToString("R", CultureInfo.InvariantCulture);
                }

                if (literal.Kind == LiteralKind.String)
                {
                    return literal.Value as string;
                }
            }

            if (expression is IdentifierExpression identifier)
            {
                return identifier.Name;
            }

            if (expression is StringWrappedExpression wrapped)
            {
                return NormalizeDiscriminatorToken(wrapped.Inner);
            }

            return null;
        }

        private static string? NormalizeParameterToken(object? value)
        {
            if (value is null)
            {
                return null;
            }

            if (value is bool flag)
            {
                return flag ? "true" : "false";
            }

            if (value is string text)
            {
                return text;
            }

            if (value is float single)
            {
                return single.ToString("R", CultureInfo.InvariantCulture);
            }

            if (value is double number)
            {
                return number.ToString("R", CultureInfo.InvariantCulture);
            }

            return Convert.ToString(value, CultureInfo.InvariantCulture);
        }


        private static string DescribeNames(List<string> names) =>
            names.Count == 0 ? "（无）" : string.Join(", ", names);

        private static MSpecServerEnvelope ParseEnvelope(TypeDefinition profile, string label, List<string> errors)
        {
            string? text = ConstText(profile, EnvelopeField);
            if (text is null || text.Trim().Length == 0)
            {
                return MSpecServerEnvelope.Text;
            }

            string trimmed = text.Trim();
            if (string.Equals(trimmed, "text", StringComparison.OrdinalIgnoreCase))
            {
                return MSpecServerEnvelope.Text;
            }

            if (string.Equals(trimmed, "binary", StringComparison.OrdinalIgnoreCase))
            {
                return MSpecServerEnvelope.Binary;
            }

            errors.Add(label + ": '" + EnvelopeField + "' 的值 '" + text + "' 不在词表 (text|binary) 内。");
            return MSpecServerEnvelope.Text;
        }

        private static readonly Dictionary<string, Action<MSpecServerDeclaration, string>> TextFieldAssignments =
            new(StringComparer.Ordinal)
            {
                [RequestRouteMemberField] = (declaration, value) => declaration.RequestRouteMember = value,
                [RouteTextTypeField] = (declaration, value) => declaration.RouteTextType = value,
                [RoutePairArrayField] = (declaration, value) => declaration.RoutePairArray = value,
                [RouteKeyMemberField] = (declaration, value) => declaration.RouteKeyMember = value,
                [RouteValueMemberField] = (declaration, value) => declaration.RouteValueMember = value,
                [RouteQueryKeyField] = (declaration, value) => declaration.RouteQueryKey = value,
                [RouteSystemKeyField] = (declaration, value) => declaration.RouteSystemKey = value,
                [RouteCommandKeyField] = (declaration, value) => declaration.RouteCommandKey = value,
                [ResponseFlagField] = (declaration, value) => declaration.ResponseFlag = value,
                [ResponseCodeKeyField] = (declaration, value) => declaration.ResponseCodeKey = value,
                [ResponseInfoKeyField] = (declaration, value) => declaration.ResponseInfoKey = value,
                [AckResponseCnField] = (declaration, value) => declaration.AckResponseCommandCode = value,
                [LengthMemberField] = (declaration, value) => declaration.LengthMember = value,
                [LengthFormatField] = (declaration, value) => declaration.LengthFormat = value,
                [SegmentMemberField] = (declaration, value) => declaration.SegmentMember = value
            };

        private static void AssignTextField(MSpecServerDeclaration declaration, string field, string value)
        {
            if (!TextFieldAssignments.TryGetValue(field, out Action<MSpecServerDeclaration, string>? assign))
            {
                throw new InvalidOperationException("文本封套必填集里登记了未接线的字段 '" + field + "'。");
            }

            assign(declaration, value);
        }

        private sealed class TypeParameter
        {
            public TypeParameter(EnumDefinition? enumType, string scalarKind)
            {
                EnumType = enumType;
                ScalarKind = scalarKind;
            }

            /// <summary>形参是枚举类型时给出枚举定义（值必须是成员名）；否则为 null。</summary>
            public EnumDefinition? EnumType { get; }

            /// <summary>标量种类（引擎口径：bit/byte/int/uint/float/string/vstring；结构形参为 <c>complex</c>）。</summary>
            public string ScalarKind { get; }
        }

        private static IReadOnlyDictionary<string, object> ParseTypeParameters(
            Dictionary<string, ComplexTypeDefinition> types,
            string rootTypeName,
            string fieldName,
            string text,
            string label,
            List<string> errors)
        {
            Dictionary<string, object> parsed = new(StringComparer.Ordinal);
            if (rootTypeName.Length == 0 || !types.TryGetValue(rootTypeName, out ComplexTypeDefinition? root))
            {
                return parsed;
            }

            List<Argument> arguments = ParametersOf(root);
            string trimmed = text.Trim();
            if (trimmed.Length == 0)
            {
                if (arguments.Count > 0)
                {
                    errors.Add(label + ": 缺必填字段 '" + fieldName + "' —— 根类型 '" + rootTypeName + "' 声明了形参（"
                        + DescribeParameterNames(arguments) + "），不给判别参数时编译式通道会按缺省值选错分支。");
                }

                return parsed;
            }

            Dictionary<string, TypeParameter> available = new(StringComparer.Ordinal);
            foreach (Argument argument in arguments)
            {
                if (argument.Type.IsComplex
                    && types.TryGetValue(argument.Type.ComplexTypeName!, out ComplexTypeDefinition? named)
                    && named is EnumDefinition enumType)
                {
                    available[argument.Name] = new TypeParameter(enumType, "");
                }
                else if (argument.Type.IsComplex)
                {
                    available[argument.Name] = new TypeParameter(null, "complex");
                }
                else
                {
                    available[argument.Name] = new TypeParameter(null, argument.Type.DataType!.Base);
                }
            }

            HashSet<string> declaredKeys = new(StringComparer.Ordinal);

            foreach (string rawPair in trimmed.Split(','))
            {
                string pair = rawPair.Trim();
                if (pair.Length == 0)
                {
                    errors.Add(label + ": '" + fieldName + "' 含空条目（应为 k=v,k=v）。");
                    continue;
                }

                int separator = pair.IndexOf('=');
                if (separator <= 0 || separator == pair.Length - 1)
                {
                    errors.Add(label + ": '" + fieldName + "' 的条目 '" + pair + "' 不是 k=v 形态。");
                    continue;
                }

                string key = pair[..separator].Trim();
                string value = pair[(separator + 1)..].Trim();
                if (!available.TryGetValue(key, out TypeParameter? parameter))
                {
                    errors.Add(label + ": '" + fieldName + "' 的键 '" + key + "' 不是根类型 '" + rootTypeName
                        + "' 的参数（可用：" + DescribeParameterNames(arguments) + "）。");
                    continue;
                }

                if (!declaredKeys.Add(key))
                {
                    errors.Add(label + ": '" + fieldName + "' 重复声明参数 '" + key + "'。");
                    continue;
                }

                if (parsed.ContainsKey(key))
                {
                    continue;
                }

                if (TryConvertTypeParameter(parameter, value, out object? converted))
                {
                    parsed[key] = converted!;
                }
                else
                {
                    errors.Add(label + ": '" + fieldName + "' 的参数 '" + key + "' 的值 '" + value + "' 与形参类型不匹配"
                        + "（" + DescribeParameterKind(parameter) + "）。");
                }
            }

            foreach (Argument argument in arguments)
            {
                if (parsed.ContainsKey(argument.Name) || declaredKeys.Contains(argument.Name))
                {
                    continue;
                }

                TypeParameter shape = available[argument.Name];
                if (shape.ScalarKind == "complex")
                {
                    errors.Add(label + ": 根类型 '" + rootTypeName + "' 的参数 '" + argument.Name
                        + "' 是结构类型，声明面无法以 k=v 提供（需要整棵子树）。");
                    continue;
                }

                errors.Add(label + ": '" + fieldName + "' 缺根类型 '" + rootTypeName + "' 的参数 '"
                    + argument.Name + "'（缺项会让判别参数取缺省值而静默选错分支）。");
            }

            return parsed;
        }

        private static bool TryConvertTypeParameter(
            TypeParameter parameter,
            string value,
            out object? converted)
        {
            converted = null;
            if (parameter.EnumType is not null)
            {
                if (parameter.EnumType.Values.Any(member => string.Equals(member.Name, value, StringComparison.Ordinal)))
                {
                    converted = value;
                    return true;
                }

                return false;
            }

            if (parameter.ScalarKind == "complex")
            {
                return false;
            }

            if (parameter.ScalarKind == "bit")
            {
                if (bool.TryParse(value, out bool flag))
                {
                    converted = flag;
                    return true;
                }

                if (value == "1" || value == "0")
                {
                    converted = value == "1";
                    return true;
                }

                return false;
            }

            if (parameter.ScalarKind is "string" or "vstring")
            {
                converted = value;
                return true;
            }

            if (parameter.ScalarKind == "float")
            {
                if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double number))
                {
                    converted = number;
                    return true;
                }

                return false;
            }

            if (TryParseInteger(value, out long integer))
            {
                converted = integer;
                return true;
            }

            return false;
        }

        private static bool TryParseInteger(string text, out long value)
        {
            value = 0;
            if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                && long.TryParse(text[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out long hex))
            {
                value = hex;
                return true;
            }

            return long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
        }

        private static string DescribeParameterKind(TypeParameter parameter)
        {
            if (parameter.EnumType is not null)
            {
                return "枚举 " + parameter.EnumType.Name + " 的成员名：" + string.Join(", ", parameter.EnumType.Values.Select(v => v.Name));
            }

            return "形参类型 " + parameter.ScalarKind;
        }

        private static string DescribeParameterNames(List<Argument> arguments) =>
            arguments.Count == 0 ? "（无参数）" : string.Join(", ", arguments.Select(a => a.Name));

        private static string DescribeProfileNames(List<TypeDefinition> profiles)
        {
            if (profiles.Count == 0)
            {
                return "（无）";
            }

            return string.Join(", ", profiles.Select(p => "'" + (AttributeText(p.Attributes, ProfileAttributeName) ?? "") + "'（type '" + p.Name + "'）"));
        }

        private static List<TypeDefinition> ProfileTypes(MSpecFile mergedFile) =>
            mergedFile.Types.OfType<TypeDefinition>()
                .Where(t => HasAttribute(t.Attributes, ProfileAttributeName))
                .ToList();

        private static List<Argument> ParametersOf(ComplexTypeDefinition type)
        {
            if (type is TypeDefinition plain)
            {
                return plain.Parameters;
            }

            if (type is DiscriminatedTypeDefinition discriminated)
            {
                return discriminated.Parameters;
            }

            return [];
        }

        /// <summary>
        ///     启动期二次闸：声明对象的命令表必须与它自己声明的期望一致。
        ///     <para>
        ///         <see cref="Build"/> 已经校验过一次，这里是**用点校验** —— 服务端拿到一个声明对象时
        ///         不假设它一定来自同批语料的 <see cref="Build"/>/<see cref="LoadEmbedded"/>。
        ///         无静默降级分支：不一致就抛。
        ///     </para>
        /// </summary>
        public void VerifyOperationTable()
        {
            List<string> errors = [];
            CollectOperationExpectationErrors(Label, ExpectedOps, MinOps, Operations, errors);
            if (errors.Count > 0)
            {
                throw new MSpecServerDeclarationException(errors);
            }
        }

        private string Label => "type '" + (ProfileTypeName.Length > 0 ? ProfileTypeName : Name) + "'";


        private static List<string> ParseExpectedOps(string text, string label, List<string> errors)
        {
            List<string> codes = [];
            if (text.Trim().Length == 0)
            {
                return codes;
            }

            HashSet<string> seen = new(StringComparer.Ordinal);
            foreach (string raw in text.Split(','))
            {
                string code = raw.Trim();
                if (code.Length == 0)
                {
                    errors.Add(label + ": '" + ExpectedOpsField + "' 含空条目（应为逗号分隔的命令码清单）。");
                    continue;
                }

                if (!seen.Add(code))
                {
                    errors.Add(label + ": '" + ExpectedOpsField + "' 重复声明命令码 '" + code + "'。");
                    continue;
                }

                codes.Add(code);
            }

            return codes;
        }

        private static int ParseMinOps(string text, string label, List<string> errors)
        {
            string trimmed = text.Trim();
            if (trimmed.Length == 0)
            {
                return 0;
            }

            if (!int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out int minOps) || minOps < 1)
            {
                errors.Add(label + ": '" + MinOpsField + "' 必须是 ≥1 的整数（实际 '" + text + "'）。");
                return 0;
            }

            return minOps;
        }

        private static void CollectOperationExpectationErrors(
            string label,
            IReadOnlyList<string> expected,
            int minOps,
            IReadOnlyList<MSpecServerOperation> operations,
            List<string> errors)
        {
            if (expected.Count > 0)
            {
                List<string> missing = [];
                foreach (string code in expected)
                {
                    bool found = false;
                    foreach (MSpecServerOperation operation in operations)
                    {
                        if (string.Equals(NormalizeCommandCode(operation.CommandCode), NormalizeCommandCode(code), StringComparison.Ordinal))
                        {
                            found = true;
                            break;
                        }
                    }

                    if (!found)
                    {
                        missing.Add(code);
                    }
                }

                List<string> undeclared = [];
                foreach (MSpecServerOperation operation in operations)
                {
                    if (!expected.Any(code => string.Equals(
                            NormalizeCommandCode(code), NormalizeCommandCode(operation.CommandCode), StringComparison.Ordinal)))
                    {
                        undeclared.Add(operation.CommandCode + "（" + operation.Name + "）");
                    }
                }

                if (missing.Count > 0 || undeclared.Count > 0)
                {
                    string message = label + ": '" + ExpectedOpsField + "' 期望 "
                        + expected.Count.ToString(CultureInfo.InvariantCulture)
                        + " 条命令（" + string.Join(", ", expected) + "），实际 "
                        + operations.Count.ToString(CultureInfo.InvariantCulture) + " 条";
                    if (missing.Count > 0)
                    {
                        message += "；缺失命令条目：" + string.Join(", ", missing);
                    }

                    if (undeclared.Count > 0)
                    {
                        message += "；语料里多出未声明的命令条目：" + string.Join(", ", undeclared);
                    }

                    errors.Add(message + "。");
                }
            }

            if (minOps > 0 && operations.Count < minOps)
            {
                errors.Add(label + ": '" + MinOpsField + "' 要求至少 " + minOps.ToString(CultureInfo.InvariantCulture)
                    + " 条命令，实际 " + operations.Count.ToString(CultureInfo.InvariantCulture) + " 条。");
            }
        }

        /// <summary>
        ///     解析「声明文件 + 同族协议语料」两份文本（<see cref="MSpecParser.ParseAndMerge"/>
        ///     合并成一份 AST）并构建声明。
        /// </summary>
        /// <param name="declarationSource">声明文件文本。</param>
        /// <param name="hostCorpusSource">被声明引用的同族协议语料文本。</param>
        /// <returns>校验通过的声明。</returns>
        public static MSpecServerDeclaration Parse(string declarationSource, string hostCorpusSource) =>
            ParseCore(declarationSource, hostCorpusSource, null);

        /// <summary>
        ///     解析并点名构建某一份 profile（多 profile 声明文件的显式入口）。
        /// </summary>
        /// <param name="declarationSource">声明文件文本。</param>
        /// <param name="hostCorpusSource">被声明引用的同族协议语料文本。</param>
        /// <param name="profileName">要加载的 profile 名（<c>serverProfile</c> 属性值）。</param>
        /// <returns>校验通过的声明。</returns>
        public static MSpecServerDeclaration Parse(string declarationSource, string hostCorpusSource, string profileName) =>
            ParseCore(declarationSource, hostCorpusSource, profileName);

        private static MSpecServerDeclaration ParseCore(string declarationSource, string hostCorpusSource, string? profileName)
        {
            if (string.IsNullOrWhiteSpace(declarationSource))
            {
                throw new ArgumentException("声明文本为空。", nameof(declarationSource));
            }

            if (string.IsNullOrWhiteSpace(hostCorpusSource))
            {
                throw new ArgumentException("同族语料文本为空。", nameof(hostCorpusSource));
            }

            MSpecParser parser = new();
            MSpecFile merged = parser.Parse(hostCorpusSource);
            merged = parser.ParseAndMerge(declarationSource, merged);
            return BuildCore(merged, profileName);
        }

        /// <summary>
        ///     从程序集嵌入资源加载声明（启动期 fail-fast：引用类型缺失即抛
        ///     <see cref="MSpecServerDeclarationException"/>，服务端不会带着空命令表起来）。
        /// </summary>
        /// <param name="declarationFile">声明语料文件名（例如 <c>modbus-server.mspec</c>）。</param>
        /// <param name="hostCorpusFile">同族协议语料文件名（例如 <c>modbus.mspec</c>）。</param>
        /// <param name="assembly">含资源的程序集（默认 <see cref="MSpecServerDeclaration"/> 所在程序集）。</param>
        /// <returns>校验通过的声明。</returns>
        public static MSpecServerDeclaration LoadEmbedded(string declarationFile, string hostCorpusFile, Assembly? assembly = null)
        {
            assembly ??= typeof(MSpecServerDeclaration).Assembly;
            string declarationSource = ReadEmbedded(assembly, declarationFile);
            string hostSource = ReadEmbedded(assembly, hostCorpusFile);
                        return Parse(declarationSource, hostSource);
                    }

        /// <summary>
        ///     从程序集嵌入资源加载指定 profile 的声明（同一工程多份声明：TCP / RTU / ASCII 各一份）。
        /// </summary>
        /// <param name="declarationFile">声明语料文件名（例如 <c>modbus-server.mspec</c>）。</param>
        /// <param name="hostCorpusFile">同族协议语料文件名（例如 <c>modbus.mspec</c>）。</param>
        /// <param name="profileName">要加载的 profile 名（<c>serverProfile</c> 属性值）。</param>
        /// <param name="assembly">含资源的程序集（默认 <see cref="MSpecServerDeclaration"/> 所在程序集）。</param>
        /// <returns>校验通过的声明。</returns>
        public static MSpecServerDeclaration LoadEmbedded(string declarationFile, string hostCorpusFile, string profileName, Assembly? assembly = null)
        {
            assembly ??= typeof(MSpecServerDeclaration).Assembly;
            string declarationSource = ReadEmbedded(assembly, declarationFile);
            string hostSource = ReadEmbedded(assembly, hostCorpusFile);
            return Parse(declarationSource, hostSource, profileName);
        }

        private static string ReadEmbedded(Assembly assembly, string fileName)
        {
            List<string> matches = [];
            foreach (string resourceName in assembly.GetManifestResourceNames())
            {
                if (resourceName.EndsWith("." + fileName, StringComparison.OrdinalIgnoreCase))
                {
                    matches.Add(resourceName);
                }
            }

            if (matches.Count != 1)
            {
                throw new FileNotFoundException(
                    "嵌入资源 '" + fileName + "' 命中 " + matches.Count.ToString(CultureInfo.InvariantCulture)
                    + " 次（要求恰好 1 次），程序集 '" + assembly.GetName().Name + "'。");
            }

            using Stream stream = assembly.GetManifestResourceStream(matches[0])
                ?? throw new FileNotFoundException("嵌入资源 '" + matches[0] + "' 打不开。");
            using StreamReader reader = new(stream);
            return reader.ReadToEnd();
        }

        private static List<string> RequireType(Dictionary<string, ComplexTypeDefinition> types, string typeName, string fieldName, string label)
        {
            List<string> errors = [];
            if (typeName.Length > 0 && !types.ContainsKey(typeName))
            {
                errors.Add(label + ": '" + fieldName + "' 引用的类型 '" + typeName + "' 在合并后的语料里不存在。");
            }

            return errors;
        }

        private static List<string> RequireRootTypeKind(Dictionary<string, ComplexTypeDefinition> types, string typeName, string fieldName, string label)
        {
            List<string> errors = [];
            if (typeName.Length == 0 || !types.TryGetValue(typeName, out ComplexTypeDefinition? type))
            {
                return errors;
            }

            if (type is TypeDefinition or DiscriminatedTypeDefinition)
            {
                return errors;
            }

            string kind = "未支持的类型（" + type.GetType().Name + "）";
            if (type is EnumDefinition)
            {
                kind = "枚举类型（enum）";
            }
            else if (type is DataIoDefinition)
            {
                kind = "dataIo 类型";
            }

            errors.Add(label + ": '" + fieldName + "' 的根类型 '" + typeName + "' 是" + kind
                + "，不能作封套根（只允许普通类型与判别类型 discriminatedType；判别类型的形参用 '"
                + RequestTypeParamsField + "' / '" + ResponseTypeParamsField + "' 给）。");
            return errors;
        }

        private static List<string> RequireMember(Dictionary<string, ComplexTypeDefinition> types, string typeName, string memberName, string role)
        {
            List<string> errors = [];
            if (typeName.Length == 0 || memberName.Length == 0 || !types.TryGetValue(typeName, out ComplexTypeDefinition? type))
            {
                return errors;
            }

            if (type is not (TypeDefinition or DiscriminatedTypeDefinition))
            {
                return errors;
            }

            if (!TypeHasMember(type, memberName))
            {
                errors.Add("type '" + typeName + "': " + role + "里没有字段 '" + memberName + "'（声明面与语料已漂移）。");
            }

            return errors;
        }

        private static bool TypeHasMember(ComplexTypeDefinition type, string memberName)
        {
            List<FieldDefinition> fields = [];
            if (type is TypeDefinition plain)
            {
                fields = plain.Fields;
            }
            else if (type is DiscriminatedTypeDefinition discriminated)
            {
                fields = discriminated.Fields;
            }

            return FieldsContainMember(fields, memberName);
        }

        private static bool FieldsContainMember(IEnumerable<FieldDefinition> fields, string memberName)
        {
            foreach (FieldDefinition field in fields)
            {
                if (string.Equals(FieldNameOf(field), memberName, StringComparison.Ordinal))
                {
                    return true;
                }

                if (field is TypeSwitchField typeSwitch)
                {
                    foreach (TypeSwitchCase caseStmt in typeSwitch.Cases)
                    {
                        if (FieldsContainMember(caseStmt.Fields, memberName))
                        {
                            return true;
                        }
                    }
                }
            }

            return false;
        }

        private static bool TryParseEffect(string text, out MSpecServerEffect effect)
        {
            return EffectVocabulary.TryGetValue(text.Trim(), out effect);
        }

        private static string? FieldNameOf(FieldDefinition field)
        {
            if (field is SimpleField simple)
            {
                return simple.Name;
            }

            if (field is ConstField constant)
            {
                return constant.Name;
            }

            if (field is ImplicitField implicitField)
            {
                return implicitField.Name;
            }

            if (field is OptionalField optional)
            {
                return optional.Name;
            }

            if (field is ArrayField array)
            {
                return array.Name;
            }

            if (field is VirtualField virtualField)
            {
                return virtualField.Name;
            }

            return null;
        }

        private static bool HasAttribute(List<Transport.MSpec.Ast.Attribute> attributes, string name)
        {
            foreach (Transport.MSpec.Ast.Attribute attribute in attributes)
            {
                if (string.Equals(attribute.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private static string? AttributeText(List<Transport.MSpec.Ast.Attribute> attributes, string name)
        {
            foreach (Transport.MSpec.Ast.Attribute attribute in attributes)
            {
                if (string.Equals(attribute.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    return ReadString(attribute.Value);
                }
            }

            return null;
        }

        private static string Require(TypeDefinition type, string fieldName, string label, List<string> missing)
        {
            string? text = ConstText(type, fieldName);
            if (string.IsNullOrEmpty(text))
            {
                missing.Add(label + ": 缺必填字段 '" + fieldName + "'（或值为空）。");
                return "";
            }

            return text!;
        }

        private static string? ConstText(ComplexTypeDefinition type, string fieldName)
        {
            List<FieldDefinition> fields = [];
            if (type is TypeDefinition plain)
            {
                fields = plain.Fields;
            }
            else if (type is DiscriminatedTypeDefinition discriminated)
            {
                fields = discriminated.Fields;
            }

            foreach (FieldDefinition field in fields)
            {
                if (field is ConstField constant && string.Equals(constant.Name, fieldName, StringComparison.Ordinal))
                {
                    return ReadString(constant.Expected);
                }
            }

            return null;
        }

        private static string? ReadString(Expression? expression)
        {
            if (expression is null)
            {
                return null;
            }

            if (expression is LiteralExpression literal && literal.Kind == LiteralKind.String)
            {
                return literal.Value as string;
            }

            if (expression is StringWrappedExpression wrapped)
            {
                return ReadString(wrapped.Inner);
            }

            if (expression is GroupedExpression grouped)
            {
                return ReadString(grouped.Inner);
            }

            if (expression is IdentifierExpression identifier)
            {
                return identifier.Name;
            }

            return null;
        }
    }
}

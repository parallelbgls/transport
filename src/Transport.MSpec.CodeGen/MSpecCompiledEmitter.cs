using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Transport.MSpec.Ast;
using MSpecAttribute = Transport.MSpec.Ast.Attribute;

namespace Transport.MSpec.CodeGen
{
    internal static partial class MSpecCompiledEmitter
    {
        public static MSpecCompiledEmission Emit(MSpecFile file, MSpecCompiledRequest request)
        {
            Emitter emitter = new Emitter(file, request);
            return emitter.Run();
        }


        private enum Flavor
        {
            Numeric,
            Bool,
            String,
            List,
            Dict,
            Object
        }


        private sealed partial class Emitter
        {
            private const string FrameFramingNeedMoreData = "Transport.FrameFraming.NeedMoreData";
            private const string FrameFramingDesynchronized = "Transport.FrameFraming.Desynchronized";

            private const string LastItemName = "_lastItem";

            private const string LastItemParamName = "p_lastItem";

            private readonly Dictionary<string, bool> _lastItemTypes = new(StringComparer.Ordinal);

            private readonly MSpecFile _file;
            private readonly MSpecCompiledRequest _request;
            private readonly Dictionary<string, ComplexTypeDefinition> _types = new(StringComparer.Ordinal);
            private readonly Dictionary<string, EnumDefinition> _enums = new(StringComparer.Ordinal);
            private readonly HashSet<string> _emittedTypes = new(StringComparer.Ordinal);
            private readonly HashSet<string> _emittedEnums = new(StringComparer.Ordinal);

            private readonly HashSet<string> _emittedEnumWires = new(StringComparer.Ordinal);

            private readonly HashSet<string> _emittedStringEnums = new(StringComparer.Ordinal);

            private readonly HashSet<string> _emittedStringEnumWires = new(StringComparer.Ordinal);

            private bool _staticCallArgMode;
            private readonly HashSet<string> _emittedArrayBytes = new(StringComparer.Ordinal);
            private readonly List<string> _notes = new();

            private readonly Stack<HashSet<string>> _virtualScopes = new();


            private StringBuilder _sb = new();
            private int _indent;
            private int _localId;
            private readonly List<Dictionary<string, FieldDefinition>> _fieldTypeFrames = new();
            private readonly List<string> _currentTypeFrames = new();

            private readonly List<string?> _currentByteOrderFrames = new();

            private readonly HashSet<string> _injectedImplicitDiscriminatorLocals = new(StringComparer.Ordinal);
            private List<string> _reachable = new();

            private readonly Dictionary<string, string> _rootSuffixes = new(StringComparer.Ordinal);

            private string? _manualContextVar;

            private string? _manualValueExpr;

            private string? _currentCaseName;

            private bool _writerInScope;

            private bool _probeMode;

            private bool _probeStaticCallScope;

            private bool _probeSegmentValueReferenced;

            private bool _virtualFieldEvaluation;

            private string? _frameSnapshotCode;

            private string? _frozenCurPosLocal;

            private string? _wireBytesCode;

            private readonly List<ByteOrderHelper> _pendingByteOrderHelpers = new();

            private readonly HashSet<string> _emittedEnumProperties = new(StringComparer.Ordinal);

            private readonly List<(string Method, EnumDefinition Enum, int Column)> _pendingEnumProperties = new();

            private readonly HashSet<string> _emittedEnumColumnDecoders = new(StringComparer.Ordinal);

            private readonly List<(string Method, EnumDefinition Enum, int Column)> _pendingEnumColumnDecoders = new();

            private readonly HashSet<string> _emittedDiscriminators = new(StringComparer.Ordinal);

            private readonly List<(string Method, TypeSwitchField TypeSwitch, int Index)> _pendingDiscriminators = new();

            public Emitter(MSpecFile file, MSpecCompiledRequest request)
            {
                _file = file;
                _request = request;
                foreach (ComplexTypeDefinition def in file.Types)
                {
                    _types[def.Name] = def;
                    if (def is EnumDefinition enumDef)
                    {
                        _enums[enumDef.Name] = enumDef;
                    }
                }

                RegisterFlattenedCaseTypes(file);
            }

            private static string? FieldName(FieldDefinition field) => field switch
            {
                SimpleField simple => simple.Name,
                ConstField constant => constant.Name,
                OptionalField optional => optional.Name,
                ArrayField array => array.Name,
                ImplicitField implicitField => implicitField.Name,
                VirtualField virtualField => virtualField.Name,
                ManualField manual => manual.Name,
                ManualArrayField manualArray => manualArray.Name,
                EnumField enumField => enumField.Name,
                DiscriminatorField discriminator => discriminator.Name,
                _ => null
            };

            private void RegisterFlattenedCaseTypes(MSpecFile file)
            {
                foreach (ComplexTypeDefinition type in file.Types)
                {
                    List<TypeSwitchField> switches = new();
                    List<FieldDefinition> typeFields;
                    if (type is DiscriminatedTypeDefinition discriminated)
                    {
                        typeFields = discriminated.Fields;
                        foreach (FieldDefinition field in discriminated.Fields)
                        {
                            if (field is TypeSwitchField typeSwitch)
                            {
                                switches.Add(typeSwitch);
                            }
                        }
                    }
                    else if (type is DataIoDefinition dataIo && dataIo.TypeSwitch is not null)
                    {
                        typeFields = new List<FieldDefinition>();
                        switches.Add(dataIo.TypeSwitch);
                    }
                    else
                    {
                        continue;
                    }

                    List<FieldDefinition> parentLeadingFields = typeFields
                        .Where(f => f is not TypeSwitchField)
                        .ToList();

                    foreach (TypeSwitchField typeSwitch in switches)
                    {
                        foreach (TypeSwitchCase caseStmt in typeSwitch.Cases)
                        {
                            if (string.IsNullOrEmpty(caseStmt.Name))
                            {
                                continue;
                            }

                            List<FieldDefinition> fields = new List<FieldDefinition>(parentLeadingFields);
                            fields.AddRange(caseStmt.Fields);

                            HashSet<string> leadingNames = new(StringComparer.Ordinal);
                            foreach (FieldDefinition leading in parentLeadingFields)
                            {
                                string? leadingName = FieldName(leading);
                                if (!string.IsNullOrEmpty(leadingName))
                                {
                                    leadingNames.Add(leadingName!);
                                }
                            }

                            List<Argument> caseParameters = new();
                            List<Argument>? parentParameters = type switch
                            {
                                DiscriminatedTypeDefinition flattenedParent => flattenedParent.Parameters,
                                DataIoDefinition flattenedDataIo => flattenedDataIo.Parameters,
                                _ => null
                            };
                            if (parentParameters is not null)
                            {
                                caseParameters.AddRange(parentParameters);
                            }

                            foreach (Argument caseParameter in caseStmt.Parameters ?? new List<Argument>())
                            {
                                if (leadingNames.Contains(caseParameter.Name)
                                    || caseParameters.Any(existing => existing.Name == caseParameter.Name))
                                {
                                    _notes.Add(
                                        $"flattened case type '{type.Name}{caseStmt.Name}': dropped case parameter "
                                        + $"'{caseParameter.Name}' (shadowed by a parent field/parameter; upstream "
                                        + "passes the parent's argument list)");
                                    continue;
                                }

                                caseParameters.Add(caseParameter);
                            }

                            TypeDefinition BuildFlattened(string name) => new TypeDefinition
                            {
                                Name = name,
                                Parameters = caseParameters,
                                Fields = fields
                            };

                            if (!_types.ContainsKey(caseStmt.Name))
                            {
                                _types[caseStmt.Name] = BuildFlattened(caseStmt.Name);
                            }

                            string prefixedName = type.Name + caseStmt.Name;
                            if (!_types.ContainsKey(prefixedName))
                            {
                                _types[prefixedName] = BuildFlattened(prefixedName);
                            }
                        }
                    }
                }
            }

            public MSpecCompiledEmission Run()
            {
                List<string> rootNames = _request.RootTypeNames.Count > 0
                    ? _request.RootTypeNames
                    : new List<string> { _request.RootTypeName };

                List<ComplexTypeDefinition> roots = new();
                foreach (string rootName in rootNames)
                {
                    if (!_types.TryGetValue(rootName, out ComplexTypeDefinition? root))
                    {
                        throw new NotSupportedException(
                            $"compiled codec root type '{rootName}' is not defined in the corpus");
                    }

                    if (root is EnumDefinition)
                    {
                        throw new NotSupportedException(
                            $"compiled codec root '{rootName}' is an enum; a codec root must be a complex type");
                    }

                    roots.Add(root);
                    if (_request.RootTypeName.Length == 0)
                    {
                        _request.RootTypeName = rootName;
                    }
                }

                bool multipleRoots = roots.Count > 1;

                List<string> reachable = new();
                HashSet<string> reachableSeen = new(StringComparer.Ordinal);
                foreach (ComplexTypeDefinition rootDef in roots)
                {
                    foreach (string typeName in ComputeReachable(rootDef.Name))
                    {
                        if (reachableSeen.Add(typeName))
                        {
                            reachable.Add(typeName);
                        }
                    }
                }

                _reachable = reachable;

                List<string> supportMethods = new();

                Line("// <auto-generated/>");
                Line("// MSpec → C# 编译期生成。生成物不入库：改语料即重新生成。");
                Line("#nullable enable");
                Line("#pragma warning disable CS0618");
                Line("using System;");
                Line("using System.Collections.Generic;");
                Line("using Transport.MSpec.Compiled;");
                Line("using Transport.MSpec.Runtime;");

                Line(string.Empty);
                Line($"namespace {_request.Namespace}");
                Open();
                Line($"internal static class {_request.ClassName}");
                Open();

                foreach (ComplexTypeDefinition rootDef in roots)
                {
                    string suffix = multipleRoots ? "_" + Sanitize(rootDef.Name) : string.Empty;
                    _rootSuffixes[rootDef.Name] = suffix;
                    List<FieldDefinition> rootFields = FieldsOf(rootDef);
                    EmitRootDecode(rootDef, rootFields, suffix);
                    Line(string.Empty);
                    EmitRootEncode(rootDef, rootFields, suffix);
                    Line(string.Empty);
                }

                foreach (string typeName in reachable)
                {
                    ComplexTypeDefinition def = _types[typeName];
                    if (def is EnumDefinition)
                    {
                        continue;
                    }

                    EmitDecodeMethod(def);
                    Line(string.Empty);
                    EmitEncodeMethod(def);
                    Line(string.Empty);
                    EmitLenMethod(def);
                    Line(string.Empty);
                }

                foreach (string enumName in _enums.Keys.OrderBy(n => n, StringComparer.Ordinal))
                {
                    if (_emittedEnums.Contains(enumName))
                    {
                        EmitEnumMethod(_enums[enumName]);
                        Line(string.Empty);
                    }

                    if (_emittedStringEnums.Contains(enumName))
                    {
                        EmitEnumStrMethod(_enums[enumName]);
                        Line(string.Empty);
                    }
                }

                foreach (string arrayBytes in _emittedArrayBytes)
                {
                    EmitArrayBytesMethod(arrayBytes);
                    Line(string.Empty);
                }

                EmitProbeTable();
                Line(string.Empty);
                foreach ((string discMethod, TypeSwitchField discSwitch, int discIndex) in _pendingDiscriminators)
                {
                    EmitDiscriminatorTable(discMethod, discSwitch, discIndex);
                    Line(string.Empty);
                }

                foreach ((string method, EnumDefinition enumDef, int column) in _pendingEnumProperties)
                {
                    EmitEnumPropertyMethod(method, enumDef, column);
                    Line(string.Empty);
                }

                foreach ((string method, EnumDefinition enumDef, int column) in _pendingEnumColumnDecoders)
                {
                    EmitEnumColumnDecoderMethod(method, enumDef, column);
                    Line(string.Empty);
                }

                foreach (ByteOrderHelper helper in _pendingByteOrderHelpers)
                {
                    EmitByteOrderHelper(helper);
                    Line(string.Empty);
                }

                EmitTypeEncoder();
                Line(string.Empty);
                EmitTypeDecoder();
                Line(string.Empty);
                EmitEnumResolver();
                Line(string.Empty);

                foreach (string enumName in _emittedEnumWires.OrderBy(n => n, StringComparer.Ordinal))
                {
                    EmitEnumWireMethod(_enums[enumName]);
                    Line(string.Empty);
                }

                foreach (string enumName in _emittedStringEnumWires.OrderBy(n => n, StringComparer.Ordinal))
                {
                    EmitEnumWireStrMethod(_enums[enumName]);
                    Line(string.Empty);
                }

                EmitDescriptor();

                Close();
                Close();

                return new MSpecCompiledEmission
                {
                    HintName = _request.ClassName + ".g.cs",
                    Code = _sb.ToString(),
                    Notes = _notes
                };
            }

            private static bool AnyLaterFieldMentions(List<FieldDefinition> fields, int start, string name)
            {
                for (int i = start; i < fields.Count; i++)
                {
                    if (FieldMentionsName(fields[i], name))
                    {
                        return true;
                    }
                }

                return false;
            }

            private void PushVirtualScope(List<FieldDefinition> bodyFields)
            {
                HashSet<string> unconsumed = new(StringComparer.Ordinal);
                for (int i = 0; i < bodyFields.Count; i++)
                {
                    if (bodyFields[i] is VirtualField virtualField
                        && !AnyLaterFieldMentions(bodyFields, i + 1, virtualField.Name))
                    {
                        unconsumed.Add(virtualField.Name);
                    }
                }

                _virtualScopes.Push(unconsumed);
            }

            private void PopVirtualScope() => _virtualScopes.Pop();

            private bool IsUnconsumedVirtual(string name) =>
                _virtualScopes.Count > 0 && _virtualScopes.Peek().Contains(name);


            private static bool FieldMentionsName(FieldDefinition field, string name)
            {
                if (field is TypeSwitchField typeSwitch)
                {
                    foreach (VariableLiteral literal in typeSwitch.Discriminators)
                    {
                        if (string.Equals(literal.Name, name, StringComparison.Ordinal))
                        {
                            return true;
                        }

                        foreach (string pathPart in literal.Path)
                        {
                            if (string.Equals(pathPart, name, StringComparison.Ordinal))
                            {
                                return true;
                            }
                        }
                    }
                }

                foreach (Expression expression in FieldExpressions(field))
                {
                    if (ProbeExpressionMentions(expression, name))
                    {
                        return true;
                    }
                }

                return false;
            }

            private static IEnumerable<Expression> FieldExpressions(FieldDefinition field)
            {
                foreach (MSpecAttribute attribute in field.Attributes)
                {
                    if (attribute.Value is not null)
                    {
                        yield return attribute.Value;
                    }
                }

                foreach (TypeReference reference in ReferencedTypes(field))
                {
                    foreach (Expression parameter in reference.Parameters)
                    {
                        yield return parameter;
                    }

                    if (reference.DataType?.LengthExpression is Expression lengthExpression)
                    {
                        yield return lengthExpression;
                    }
                }

                switch (field)
                {
                    case ConstField cf:
                        yield return cf.Expected;
                        break;
                    case ReservedField rf:
                        yield return rf.Expected;
                        break;
                    case ImplicitField imf:
                        yield return imf.SerializeExpression;
                        break;
                    case OptionalField opt when opt.Condition is not null:
                        yield return opt.Condition;
                        break;
                    case ArrayField af:
                        yield return af.LoopExpression;
                        break;
                    case ChecksumField chk:
                        yield return chk.ChecksumExpression;
                        break;
                    case VirtualField vf when vf.ValueExpression is not null:
                        yield return vf.ValueExpression;
                        break;
                    case ValidationField val:
                        yield return val.ValidationExpression;
                        break;
                    case PaddingField pad:
                        yield return pad.PaddingValue;
                        yield return pad.TimesPadding;
                        break;
                    case PeekField peek when peek.Offset is not null:
                        yield return peek.Offset;
                        break;
                    case ManualField manual:
                        yield return manual.ParseExpression;
                        yield return manual.SerializeExpression;
                        yield return manual.LengthExpression;
                        break;
                    case ManualArrayField manualArray:
                        yield return manualArray.LoopExpression;
                        yield return manualArray.ParseExpression;
                        yield return manualArray.SerializeExpression;
                        yield return manualArray.LengthExpression;
                        break;
                    case AssertField assertion:
                        yield return assertion.Condition;
                        break;
                    case TypeSwitchField typeSwitch:
                        foreach (TypeSwitchCase caseStmt in typeSwitch.Cases)
                        {
                            foreach (Expression discriminator in caseStmt.DiscriminatorValues)
                            {
                                yield return discriminator;
                            }

                            foreach (FieldDefinition caseField in caseStmt.Fields)
                            {
                                foreach (Expression nested in FieldExpressions(caseField))
                                {
                                    yield return nested;
                                }
                            }
                        }

                        break;
                }
            }

            private bool TypeNeedsLastItem(string? typeName)
            {
                if (typeName is null || !_types.TryGetValue(typeName, out ComplexTypeDefinition? def))
                {
                    return false;
                }

                if (_lastItemTypes.TryGetValue(typeName, out bool cached))
                {
                    return cached;
                }

                bool needs = false;
                foreach (FieldDefinition field in FieldsOf(def))
                {
                    foreach (Expression expression in FieldExpressions(field))
                    {
                        if (ExpressionMentionsName(expression, LastItemName))
                        {
                            needs = true;
                            break;
                        }
                    }

                    if (needs)
                    {
                        break;
                    }
                }

                _lastItemTypes[typeName] = needs;
                return needs;
            }

            private static bool ExpressionMentionsName(Expression expression, string name)
            {
                switch (expression)
                {
                    case IdentifierExpression id:
                        return string.Equals(id.Name, name, StringComparison.Ordinal);
                    case ArrayLoopTypeExpression loop:
                        return string.Equals(loop.Value, name, StringComparison.Ordinal);
                    case BinaryExpression bin:
                        return ExpressionMentionsName(bin.Left, name) || ExpressionMentionsName(bin.Right, name);
                    case UnaryExpression un:
                        return ExpressionMentionsName(un.Operand, name);
                    case ConditionalExpression cond:
                        return ExpressionMentionsName(cond.Condition, name)
                            || ExpressionMentionsName(cond.TrueExpression, name)
                            || ExpressionMentionsName(cond.FalseExpression, name);
                    case GroupedExpression grouped:
                        return ExpressionMentionsName(grouped.Inner, name);
                    case StringWrappedExpression wrapped:
                        return ExpressionMentionsName(wrapped.Inner, name);
                    case ArrayIndexExpression index:
                        return ExpressionMentionsName(index.Target, name) || ExpressionMentionsName(index.Index, name);
                    case FieldAccessExpression access:
                        return ExpressionMentionsName(access.Target, name);
                    case FunctionCallExpression call:
                        foreach (Expression argument in call.Arguments)
                        {
                            if (ExpressionMentionsName(argument, name))
                            {
                                return true;
                            }
                        }

                        return false;
                    default:
                        return false;
                }
            }

            private static string LastItemValue(Scope scope) =>
                scope.Lookup(LastItemName)?.Code ?? "false";

            private const string LastItemFromParameters =
                "MSpecCompiledOps.GetBool(parameters, \"" + LastItemName + "\")";

            private bool TryResolveEnum(TypeReference? reference, out EnumDefinition enumDefinition)
            {
                enumDefinition = null!;
                if (reference is null
                    || !reference.IsComplex
                    || reference.ComplexTypeName is not string typeName
                    || !_enums.TryGetValue(typeName, out EnumDefinition? resolved))
                {
                    return false;
                }

                enumDefinition = resolved;
                return true;
            }

            private string? ArrayElementTypeName(ArrayField af)
            {
                if (!af.Type.IsComplex || TryResolveEnum(af.Type, out _))
                {
                    return null;
                }

                return af.Type.ComplexTypeName;
            }


            private void EmitRootDecode(ComplexTypeDefinition root, List<FieldDefinition> fields, string suffix)
            {
                List<Argument> parameters = ParametersOf(root);
                Line("/// <summary>根类型解码入口（生成代码）。参数组合不受覆盖时返回 <c>null</c> ⇒ 调用方回落引擎。</summary>");
                Line("/// <param name=\"rootByteOrder\">codec 级默认字节序（<c>MSpecProtocolCodec.RootByteOrder</c>）；语料根类型声明了 <c>byteOrder</c> 时以语料为准，与引擎构造器默认序的优先级一致。</param>");
                Line($"internal static Dictionary<string, object?>? DecodeRoot{suffix}(ReadOnlyMemory<byte> data, Dictionary<string, object>? parameters, Func<string, object?[], object?>? staticCall, Transport.MSpec.Runtime.ByteOrder? rootByteOrder)");
                Open();
                EmitParameterExtraction(parameters, "parameters");
                string guard = BuildSupportGuard(root, parameters);
                if (guard.Length > 0)
                {
                    Line($"if (!({guard}))");
                    Open();
                    Line("return null;");
                    Close();
                    Line(string.Empty);
                }

                Line("MSpecCompiledReader r = new(data);");
                EmitEntryByteOrder("r", root);
                string args = ArgList(parameters, forDecode: true, TypeNeedsLastItem(root.Name), LastItemFromParameters);
                Line($"Dictionary<string, object?> result = Dec_{root.Name}(ref r{args}, staticCall);");
                Line("return result;");
                Close();
            }

            private void EmitRootEncode(ComplexTypeDefinition root, List<FieldDefinition> fields, string suffix)
            {
                List<Argument> parameters = ParametersOf(root);
                Line("/// <summary>根类型编码入口（生成代码）。参数组合不受覆盖时返回 <c>null</c> ⇒ 调用方回落引擎。</summary>");
                Line("/// <param name=\"rootByteOrder\">codec 级默认字节序；语料根类型声明了 <c>byteOrder</c> 时以语料为准。</param>");
                Line($"internal static byte[]? EncodeRoot{suffix}(Dictionary<string, object> values, Dictionary<string, object>? parameters, Func<string, object?[], object?>? staticCall, Transport.MSpec.Runtime.ByteOrder? rootByteOrder)");
                Open();
                EmitParameterExtraction(parameters, "parameters");
                string guard = BuildSupportGuard(root, parameters);
                if (guard.Length > 0)
                {
                    Line($"if (!({guard}))");
                    Open();
                    Line("return null;");
                    Close();
                    Line(string.Empty);
                }

                Line("MSpecCompiledWriter w = new(64);");
                EmitEntryByteOrder("w", root);
                string args = ArgList(parameters, forDecode: false, TypeNeedsLastItem(root.Name), LastItemFromParameters);
                Line($"Enc_{root.Name}(w, values{args});");
                Line("w.ApplyPendingChecksums();");
                Line("return w.ToArray();");
                Close();
            }

            private void EmitParameterExtraction(List<Argument> parameters, string source)
            {
                foreach (Argument arg in parameters)
                {
                    string cs = ParameterCsType(arg.Type);
                    if (cs == "bool")
                    {
                        Line($"bool {ParamName(arg.Name)} = MSpecCompiledOps.GetBool({source}, \"{arg.Name}\");");
                    }
                    else if (cs == "string")
                    {
                        Line($"string {ParamName(arg.Name)} = MSpecCompiledOps.GetString({source}, \"{arg.Name}\");");
                    }
                    else if (cs == "Dictionary<string, object>?")
                    {
                        Line($"Dictionary<string, object>? {ParamName(arg.Name)} = MSpecCompiledOps.GetDict({source} ?? new Dictionary<string, object>(), \"{arg.Name}\");");
                    }
                    else
                    {
                        string raw = $"MSpecCompiledOps.Get({source} ?? new Dictionary<string, object>(), \"{arg.Name}\")";
                        Line($"{cs} {ParamName(arg.Name)} = {CastToParameter(new ExResult(raw, Flavor.Object), arg.Type)};");
                    }
                }

                if (parameters.Count > 0)
                {
                    Line(string.Empty);
                }
            }

            private string BuildSupportGuard(ComplexTypeDefinition root, List<Argument> parameters)
            {
                List<string> conditions = new();
                foreach (FieldDefinition field in FieldsOf(root))
                {
                    if (field is not TypeSwitchField typeSwitch)
                    {
                        continue;
                    }

                    for (int i = 0; i < typeSwitch.Discriminators.Count; i++)
                    {
                        string name = typeSwitch.Discriminators[i].Name;
                        Argument? arg = parameters.FirstOrDefault(p => p.Name == name);
                        if (arg is null || ParameterCsType(arg.Type) != "string")
                        {
                            continue;
                        }

                        List<string> values = new();
                        foreach (TypeSwitchCase caseStmt in typeSwitch.Cases)
                        {
                            if (i >= caseStmt.DiscriminatorValues.Count)
                            {
                                continue;
                            }

                            if (caseStmt.DiscriminatorValues[i] is WildcardExpression)
                            {
                                continue;
                            }

                            ExResult? expected = TryEvalConst(caseStmt.DiscriminatorValues[i]);
                            if (expected is not null && expected.Flavor == Flavor.String)
                            {
                                values.Add(expected.Code);
                            }
                        }

                        if (values.Count > 0)
                        {
                            string local = ParamName(name);
                            conditions.Add(values.Select(v => $"{local} == {v}").Aggregate((a, b) => a + " || " + b));
                        }
                    }
                }

                return conditions.Count == 0 ? string.Empty : conditions.Aggregate((a, b) => a + " || " + b);
            }


            private void EmitDecodeMethod(ComplexTypeDefinition def)
            {
                List<Argument> parameters = ParametersOf(def);
                bool needsLastItem = TypeNeedsLastItem(def.Name);
                string sig = ParameterSignature(parameters, forDecode: true, needsLastItem);
                Line($"private static Dictionary<string, object?> Dec_{def.Name}(ref MSpecCompiledReader r{sig}, Func<string, object?[], object?>? staticCall)");
                Open();
                Line($"MSpecCompiledOps.EnterTypeDecode(\"{def.Name}\");");
                Line("try");
                Open();
                Scope scope = new Scope();
                DeclareParameters(scope, parameters, needsLastItem);
                PushFieldTypes(FieldsOf(def));
                PushByteOrderFrame(def);
                Line("Dictionary<string, object?> d = new();");
                string savedStart = Local("ts", def.Name);
                Line($"int {savedStart} = r.CurrentTypeStart;");
                Line("r.SetTypeStart(r.Position);");
                string? typeOrder = EmitByteOrderEnter("r", def);
                EmitDecodeBody(def, scope, "d");
                EmitByteOrderExit("r", typeOrder);
                Line($"r.SetTypeStart({savedStart});");
                _currentByteOrderFrames.RemoveAt(_currentByteOrderFrames.Count - 1);
                _fieldTypeFrames.RemoveAt(_fieldTypeFrames.Count - 1);
                Line("return d;");
                Close();
                Line("finally");
                Open();
                Line("MSpecCompiledOps.ExitTypeDecode();");
                Close();
                Close();
            }

            private void EmitDecodeBody(ComplexTypeDefinition def, Scope scope, string dictVar)
            {
                switch (def)
                {
                    case TypeDefinition td:
                        foreach (FieldDefinition field in td.Fields)
                        {
                            EmitDecodeField(field, scope, dictVar, insideCase: false, capture: true);
                        }

                        Line($"if (!{dictVar}.ContainsKey(\"_type\"))");
                        Open();
                        Line($"{dictVar}[\"_type\"] = \"{td.Name}\";");
                        Close();
                        return;

                    case DiscriminatedTypeDefinition dtd:
                        foreach (FieldDefinition field in dtd.Fields)
                        {
                            if (field is TypeSwitchField typeSwitch)
                            {
                                EmitDecodeTypeSwitch(typeSwitch, scope, dictVar, insideCase: false, capture: true);
                                continue;
                            }

                            EmitDecodeField(field, scope, dictVar, insideCase: false, capture: true);
                        }

                        return;

                    case DataIoDefinition dataIo when dataIo.TypeSwitch is not null:
                        EmitDecodeTypeSwitch(dataIo.TypeSwitch, scope, dictVar, insideCase: false, capture: true);
                        return;

                    default:
                        throw Unsupported($"type '{def.Name}' of kind {def.GetType().Name} cannot be decoded by the compiled emitter");
                }
            }

            private void EmitDecodeField(
                FieldDefinition field,
                Scope scope,
                string dictVar,
                bool insideCase,
                bool capture,
                bool declareIntoScope = true)
            {
                switch (field)
                {
                    case SimpleField sf:
                        EmitDecodeSimpleField(sf, scope, dictVar, capture, declareIntoScope);
                        return;

                    case ConstField cf:
                    {
                        string value = EmitReadScalar(cf.Type, scope, cf.Attributes, "r");
                        string local = Local("c", cf.Name);
                        Line($"{CsTypeForRead(cf.Type)} {local} = {value};");
                        if (cf.Type.IsComplex)
                        {
                            if (capture)
                            {
                                Line($"{dictVar}[\"{cf.Name}\"] = {EnumLookupCall(cf.Type.ComplexTypeName!, local)};");
                            }

                            Declare(scope, cf, new Sym(EnumLookupCall(cf.Type.ComplexTypeName!, local), Flavor.Object), declareIntoScope);
                            return;
                        }

                        ExResult? expected = TryEvalConst(cf.Expected);
                        if (expected is null)
                        {
                            throw Unsupported($"const field '{cf.Name}' expected value is not a compile-time constant");
                        }

                        string compare = expected.Flavor == Flavor.Numeric
                            ? $"{AsLong(new ExResult(local, Flavor.Numeric))} == {expected.Code}"
                            : $"MSpecCompiledOps.ValuesMatch({expected.Code}, {local})";
                        Line($"if (!({compare}))");
                        Open();
                        if (capture)
                        {
                            Line($"throw new InvalidOperationException(\"Const field '{cf.Name}' mismatch: expected \" + (((object?)({expected.Code}))?.ToString() ?? \"null\") + \", got \" + (((object?)({local}))?.ToString() ?? \"null\"));");
                        }
                        else
                        {
                            Line($"return {FrameFramingDesynchronized};");
                        }

                        Close();
                        if (capture)
                        {
                            Line($"{dictVar}[\"{cf.Name}\"] = {local};");
                        }

                        Declare(scope, cf, new Sym(local, FlavorOf(cf.Type), cf.Type.ComplexTypeName), declareIntoScope);
                        return;
                    }

                    case ImplicitField imf:
                    {
                        string value = EmitReadScalar(imf.Type, scope, imf.Attributes, "r");
                        string local = Local("i", imf.Name);
                        Line($"{CsTypeForRead(imf.Type)} {local} = {value};");
                        if (capture)
                        {
                            Line($"{dictVar}[\"{imf.Name}\"] = {local};");
                        }

                        Declare(scope, imf, new Sym(local, FlavorOf(imf.Type)), declareIntoScope);
                        return;
                    }

                    case DiscriminatorField df:
                    {
                        if (df.Type.IsComplex)
                        {
                            if (!_enums.TryGetValue(df.Type.ComplexTypeName!, out EnumDefinition? enumDef))
                            {
                                throw Unsupported($"discriminator '{df.Name}' references non-enum complex type '{df.Type.ComplexTypeName}'");
                            }

                            string rawLocal = Local("raw", df.Name);
                            Line($"object? {rawLocal} = {EmitReadScalarValue(enumDef.BaseType!, scope, df.Attributes, "r")};");
                            string local = Local("e", df.Name);
                            Line($"object? {local} = {EnumLookupCall(enumDef.Name, rawLocal)};");
                            if (capture)
                            {
                                Line($"{dictVar}[\"{df.Name}\"] = {local};");
                            }

                            Declare(scope, df, new Sym(local, Flavor.Object), declareIntoScope);
                            return;
                        }

                        string scalarValue = EmitReadScalar(df.Type, scope, df.Attributes, "r");
                        string scalarLocal = Local("e", df.Name);
                        Line($"{CsTypeForRead(df.Type)} {scalarLocal} = {scalarValue};");
                        if (capture)
                        {
                            Line($"{dictVar}[\"{df.Name}\"] = {scalarLocal};");
                        }

                        Declare(scope, df, new Sym(scalarLocal, FlavorOf(df.Type)), declareIntoScope);
                        return;
                    }

                    case VirtualField vf:
                    {
                        _virtualFieldEvaluation = capture;
                        ExResult value;
                        try
                        {
                            value = Eval(vf.ValueExpression, scope, "r");
                        }
                        finally
                        {
                            _virtualFieldEvaluation = false;
                        }

                        string local = Local("v", vf.Name);
                        if (capture)
                        {
                            Line($"object? {local} = {AsDeclaredBox(vf.Type, value)};");
                            Line($"{dictVar}[\"{vf.Name}\"] = {local};");
                            Declare(scope, vf, new Sym(local, Flavor.Object), declareIntoScope);
                            return;
                        }

                        Line($"long {local} = {AsLong(value)};");
                        Declare(scope, vf, new Sym(local, Flavor.Numeric), declareIntoScope);
                        return;
                    }

                    case ArrayField af:
                        EmitDecodeArrayField(af, scope, dictVar, capture, declareIntoScope);
                        return;

                    case ChecksumField chf:
                    {
                        if (!IsChecksumVerifiedAtGenerationTime(chf))
                        {
                            string uncheckedLocal = Local("ck", chf.Name);
                            Line($"object? {uncheckedLocal} = {EmitReadScalarValue(chf.Type, scope, chf.Attributes, "r")};");
                            if (capture)
                            {
                                Line($"{dictVar}[\"{chf.Name}\"] = {uncheckedLocal};");
                            }

                            Declare(scope, chf, new Sym(uncheckedLocal, Flavor.Object), declareIntoScope);
                            return;
                        }

                        int checksumWidth = DataTypeBytes(chf.Type);
                        string checksumOffset = Local("ckOff", chf.Name);
                        Line($"int {checksumOffset} = r.Position;");
                        string frozenCurPosLocal = Local("ckpos", chf.Name);
                        Line($"int {frozenCurPosLocal} = r.PositionInCurrentType;");
                        string value = EmitReadScalarValue(chf.Type, scope, chf.Attributes, "r");
                        string local = Local("ck", chf.Name);
                        Line($"object? {local} = {value};");
                        string? savedFrame = _frameSnapshotCode;
                        string? savedWire = _wireBytesCode;
                        string? savedCurPos = _frozenCurPosLocal;
                        _frozenCurPosLocal = frozenCurPosLocal;
                        _frameSnapshotCode = $"MSpecCompiledOps.ZeroedFrameSnapshot(r.Buffer, {checksumOffset}, {checksumWidth})";
                        _wireBytesCode = "MSpecCompiledOps.WireSnapshot(r.Buffer)";
                        ExResult expected;
                        try
                        {
                            expected = Eval(chf.ChecksumExpression, scope, "r");
                        }
                        finally
                        {
                            _frameSnapshotCode = savedFrame;
                            _wireBytesCode = savedWire;
                            _frozenCurPosLocal = savedCurPos;
                        }
                        Line($"if (!MSpecCompiledOps.ValuesMatch({AsObject(expected)}, {local}))");
                        Open();
                        Line($"throw new MSpecChecksumException(\"Checksum mismatch for field '{chf.Name}': expected \" + (({AsObject(expected)})?.ToString() ?? \"null\") + \", got \" + (({local})?.ToString() ?? \"null\"));");
                        Close();
                        if (capture)
                        {
                            Line($"{dictVar}[\"{chf.Name}\"] = {local};");
                        }

                        Declare(scope, chf, new Sym(local, Flavor.Object), declareIntoScope);
                        return;
                    }

                    case TypeSwitchField typeSwitch:
                        EmitDecodeTypeSwitch(typeSwitch, scope, dictVar, insideCase, capture);
                        return;

                    case EnumField ef:
                    {
                        if (ef.Type.IsComplex && ef.Type.ComplexTypeName is string enumName && _enums.TryGetValue(enumName, out EnumDefinition? enumDef))
                        {
                            string rawLocal = Local("raw", ef.Name);
                            Line($"object? {rawLocal} = {EmitReadScalarValue(enumDef.BaseType!, scope, ef.Attributes, "r")};");
                            string local = Local("e", ef.Name);
                            Line($"object? {local} = {EnumLookupCall(enumName, rawLocal, ef.FieldName)};");
                            if (capture)
                            {
                                Line($"{dictVar}[\"{ef.Name}\"] = {local};");
                                if (ef.FieldName.Length > 0)
                                {
                                    Line($"{dictVar}[\"{ef.FieldName}\"] = {rawLocal};");
                                }
                            }

                            Declare(scope, ef, new Sym(local, Flavor.Object), declareIntoScope);
                            return;
                        }

                        string scalar = EmitReadScalarValue(ef.Type, scope, ef.Attributes, "r");
                        string scalarLocal = Local("e", ef.Name);
                        Line($"object? {scalarLocal} = {scalar};");
                        if (capture)
                        {
                            Line($"{dictVar}[\"{ef.Name}\"] = {scalarLocal};");
                            if (ef.FieldName.Length > 0)
                            {
                                Line($"{dictVar}[\"{ef.FieldName}\"] = {scalarLocal};");
                            }
                        }

                        Declare(scope, ef, new Sym(scalarLocal, Flavor.Object), declareIntoScope);
                        return;
                    }

                    case PaddingField pf:
                    {
                        ExResult times = Eval(pf.TimesPadding, scope, "r");
                        string loopVar = Local("i", "pad");
                        Line($"for (long {loopVar} = 0; {loopVar} < {AsLong(times)}; {loopVar}++)");
                        Open();
                        Line($"_ = {ReadCall(pf.Type, scope, "r")};");
                        Close();
                        return;
                    }

                    case ValidationField valf:
                        EmitDecodeValidationField(valf, scope);
                        return;

                    case ReservedField rf:
                        Line($"_ = {ReadCall(rf.Type, scope, "r")};");
                        return;

                    case PeekField pkf:
                        EmitDecodePeekField(pkf, scope, dictVar, capture, declareIntoScope);
                        return;

                    case OptionalField of:
                        EmitDecodeOptionalField(of, scope, dictVar, capture, declareIntoScope);
                        return;

                    case ManualField mf:
                        EmitDecodeManualField(mf, scope, dictVar, capture, declareIntoScope);
                        return;

                    case ManualArrayField maf:
                        EmitDecodeManualArrayField(maf, scope, dictVar, capture, declareIntoScope);
                        return;

                    case UnknownField uf:
                        Line($"_ = {ReadCall(uf.Type, scope, "r")};");
                        return;

                    case AbstractField:
                    case StateField:
                        return;

                    default:
                        throw Unsupported($"field kind {field.GetType().Name} is not supported by the compiled emitter");
                }
            }

            private void EmitDecodeOptionalField(OptionalField of, Scope scope, string dictVar, bool capture, bool declareIntoScope)
            {
                string local = Local("opt", of.Name);
                bool isEnum = of.Type.IsComplex && of.Type.ComplexTypeName is string optEnumName && _enums.ContainsKey(optEnumName);
                string localType = of.Type.IsComplex && !isEnum ? "Dictionary<string, object?>?" : "object?";
                Line($"{localType} {local} = null;");

                string condition = of.Condition is null ? "true" : AsBool(Eval(of.Condition, scope, "r"));
                Line($"if ({condition})");
                Open();

                if (TryGetNullBytesHex(of.Attributes) is byte[] nullBytes)
                {
                    string markerLocal = Local("mark", of.Name);
                    Line($"if (MSpecCompiledOps.MatchesNullMarker(ref r, new byte[] {{ {string.Join(", ", nullBytes.Select(b => "0x" + b.ToString("X2", CultureInfo.InvariantCulture)))} }}))");
                    Open();
                    Line($"{local} = null;");
                    Close();
                    Line("else");
                    Open();
                    EmitOptionalValueRead(of, scope, local);
                    Close();
                }
                else
                {
                    string mark = Local("mark", of.Name);
                    Line($"var {mark} = r.Mark();");
                    Line("MSpecCompiledOps.EnterOptionalSubtree();");
                    Line("try");
                    Open();
                    EmitOptionalValueRead(of, scope, local);
                    Close();
                    Line($"catch (Transport.MSpec.Runtime.MSpecParseAssertException)");
                    Open();
                    Line($"r.Rewind({mark});");
                    Line($"{local} = null;");
                    Close();
                    Line($"catch (Transport.MSpec.Runtime.MSpecBufferUnderrunException)");
                    Open();
                    Line($"r.Rewind({mark});");
                    Line($"{local} = null;");
                    Close();
                    Line("finally");
                    Open();
                    Line("MSpecCompiledOps.ExitOptionalSubtree();");
                    Close();
                }

                Close();

                if (capture)
                {
                    Line($"{dictVar}[\"{of.Name}\"] = {local};");
                }

                Declare(
                    scope,
                    of,
                    new Sym(
                        local,
                        of.Type.IsComplex && !isEnum ? Flavor.Dict : Flavor.Object,
                        of.Type.IsComplex && !isEnum ? of.Type.ComplexTypeName : null),
                    declareIntoScope);
            }

            private void EmitOptionalValueRead(OptionalField of, Scope scope, string local)
            {
                if (of.Type.IsComplex && of.Type.ComplexTypeName is string enumName && _enums.TryGetValue(enumName, out EnumDefinition? enumDef))
                {
                    string raw = Local("oraw", of.Name);
                    Line($"object? {raw} = {EmitReadScalarValue(enumDef.BaseType!, scope, of.Attributes, "r")};");
                    Line($"{local} = {EnumLookupCall(enumName, raw)};");
                    return;
                }

                if (of.Type.IsComplex)
                {
                    string nested = Local("on", of.Name);
                    string args = NestedArgs(of.Type, scope, "r", forDecode: true);
                    Line($"Dictionary<string, object?> {nested} = Dec_{of.Type.ComplexTypeName}(ref r{args});");
                    Line($"{local} = {nested};");
                    return;
                }

                Line($"{local} = {EmitReadScalarValue(of.Type, scope, of.Attributes, "r")};");
            }

            private void EmitDecodeValidationField(ValidationField valf, Scope scope)
            {
                if (valf.ShouldFail != false)
                {
                    return;
                }

                Line("if (MSpecCompiledOps.OptionalValidationActive)");
                Open();

                bool needsBuffer = ReferencesReadBuffer(valf.ValidationExpression);
                string? contextVar = null;
                if (needsBuffer)
                {
                    contextVar = Local("vctx", "validation");
                    Line($"Transport.MSpec.Runtime.ParseContext {contextVar} = MSpecCompiledOps.CreateParseContext(r.Memory, r.Position, r.BitPosition, r.ByteOrder);");
                }

                string? savedContext = _manualContextVar;
                _manualContextVar = contextVar;
                string condition = AsBool(Eval(valf.ValidationExpression, scope, "r"));
                _manualContextVar = savedContext;

                string okLocal = Local("vok", "validation");
                Line($"bool {okLocal};");
                Line("try");
                Open();
                Line($"{okLocal} = {condition};");
                Close();
                Line("catch (Transport.MSpec.Runtime.MSpecBufferUnderrunException)");
                Open();
                Line("throw;");
                Close();
                Line("catch (Exception ex) when (ex is NotSupportedException or FormatException or InvalidOperationException or NullReferenceException)");
                Open();
                Line($"{okLocal} = false;");
                Close();
                Line($"if (!{okLocal})");
                Open();
                Line($"throw new Transport.MSpec.Runtime.MSpecParseAssertException(\"{Escape(valf.Description ?? "Validation failed")}\");");
                Close();

                if (contextVar is not null)
                {
                    Line($"r.Seek({contextVar}.Position, {contextVar}.BitPosition);");
                }

                Close();
            }

            private void EmitDecodePeekField(PeekField pkf, Scope scope, string dictVar, bool capture, bool declareIntoScope)
            {
                string offset = pkf.Offset is null ? "0" : AsLong(Eval(pkf.Offset, scope, "r"));
                string mark = Local("pmark", pkf.Name);
                Line($"var {mark} = r.Mark();");
                Line($"r.Seek({mark}.Position + (int)({offset}), {mark}.BitPosition);");

                bool isEnum = pkf.Type.IsComplex && pkf.Type.ComplexTypeName is string pkEnumName && _enums.ContainsKey(pkEnumName);
                string local = Local("peek", pkf.Name);
                if (isEnum)
                {
                    EnumDefinition enumDef = _enums[pkf.Type.ComplexTypeName!];
                    string raw = Local("praw", pkf.Name);
                    Line($"object? {raw} = {EmitReadScalarValue(enumDef.BaseType!, scope, pkf.Attributes, "r")};");
                    Line($"object? {local} = {EnumLookupCall(enumDef.Name, raw)};");
                }
                else if (pkf.Type.IsComplex)
                {
                    string args = NestedArgs(pkf.Type, scope, "r", forDecode: true);
                    Line($"Dictionary<string, object?> {local} = Dec_{pkf.Type.ComplexTypeName}(ref r{args});");
                }
                else
                {
                    Line($"{CsTypeForRead(pkf.Type)} {local} = {EmitReadScalarValue(pkf.Type, scope, pkf.Attributes, "r")};");
                }

                Line($"r.Rewind({mark});");

                if (capture)
                {
                    Line($"{dictVar}[\"{pkf.Name}\"] = {local};");
                }

                Declare(
                    scope,
                    pkf,
                    new Sym(
                        local,
                        isEnum ? Flavor.Object : FlavorOf(pkf.Type),
                        pkf.Type.IsComplex && !isEnum ? pkf.Type.ComplexTypeName : null),
                    declareIntoScope);
            }

            private void EmitDecodeManualField(ManualField mf, Scope scope, string dictVar, bool capture, bool declareIntoScope)
            {
                string contextVar = Local("mctx", mf.Name);
                Line("if (r.Memory.IsEmpty)");
                Open();
                Line($"throw new NotSupportedException(\"manual field '{Escape(mf.Name)}' needs a memory-backed reader\");");
                Close();
                Line("if (staticCall is null)");
                Open();
                Line($"throw new NotSupportedException(\"manual field '{Escape(mf.Name)}' requires a STATIC_CALL handler\");");
                Close();
                Line($"Transport.MSpec.Runtime.ParseContext {contextVar} = MSpecCompiledOps.CreateParseContext(r.Memory, r.Position, r.BitPosition, r.ByteOrder);");

                string? savedContext = _manualContextVar;
                _manualContextVar = contextVar;
                ExResult value = Eval(mf.ParseExpression, scope, "r");
                _manualContextVar = savedContext;

                string local = Local("man", mf.Name);
                Line($"object? {local} = {AsObject(value)};");
                Line($"r.Seek({contextVar}.Position, {contextVar}.BitPosition);");
                if (capture)
                {
                    Line($"{dictVar}[\"{mf.Name}\"] = {local};");
                }

                bool isComplex = mf.Type.IsComplex && !_enums.ContainsKey(mf.Type.ComplexTypeName!);
                Declare(
                    scope,
                    mf,
                    new Sym(local, isComplex ? Flavor.Dict : Flavor.Object, isComplex ? mf.Type.ComplexTypeName : null),
                    declareIntoScope);
            }

            private void EmitDecodeManualArrayField(ManualArrayField maf, Scope scope, string dictVar, bool capture, bool declareIntoScope)
            {
                string listLocal = Local("ma", maf.Name);
                Line($"List<object?> {listLocal} = new();");
                Line("if (r.Memory.IsEmpty)");
                Open();
                Line($"throw new NotSupportedException(\"manualArray '{Escape(maf.Name)}' needs a memory-backed reader\");");
                Close();

                bool terminatedLoop = maf.LoopType.Equals("terminated", StringComparison.OrdinalIgnoreCase);
                bool countLoop = maf.LoopType.Equals("count", StringComparison.OrdinalIgnoreCase);
                bool lengthLoop = maf.LoopType.Equals("length", StringComparison.OrdinalIgnoreCase);
                if (!terminatedLoop && !countLoop && !lengthLoop)
                {
                    throw Unsupported($"manualArray '{maf.Name}' loop type '{maf.LoopType}' is not supported (expected 'count', 'length' or 'terminated')");
                }

                string guardLocal = Local("guard", maf.Name);
                if (countLoop || lengthLoop)
                {
                    string? maCountContext = null;
                    string? savedMaContext = _manualContextVar;
                    if (_manualContextVar is null && ReferencesReadBuffer(maf.LoopExpression))
                    {
                        maCountContext = Local("mactx", maf.Name);
                        Line($"Transport.MSpec.Runtime.ParseContext {maCountContext} = MSpecCompiledOps.CreateParseContext(r.Memory, r.Position, r.BitPosition, r.ByteOrder);");
                        _manualContextVar = maCountContext;
                    }

                    ExResult maCountExpr;
                    try
                    {
                        maCountExpr = Eval(maf.LoopExpression, scope, "r");
                    }
                    finally
                    {
                        _manualContextVar = savedMaContext;
                    }

                    if (maCountContext is not null)
                    {
                        Line($"r.Seek({maCountContext}.Position, {maCountContext}.BitPosition);");
                    }

                    string countLocal = Local("mcount", maf.Name);
                    Line($"long {countLocal} = {AsLong(maCountExpr)};");
                    if (countLoop)
                    {
                        Line($"if ({countLocal} < 0)");
                        Open();
                        if (capture)
                        {
                            Line($"{dictVar}[\"{maf.Name}\"] = null;");
                        }

                        Close();
                        Line("else");
                        Open();
                    }

                    if (lengthLoop)
                    {
                        string startLocal = Local("mstart", maf.Name);
                        Line($"int {startLocal} = r.Position;");
                        Line($"while (r.Position - {startLocal} < {countLocal})");
                    }
                    else
                    {
                        string indexLocal = Local("mi", maf.Name);
                        Line($"for (long {indexLocal} = 0; {indexLocal} < {countLocal}; {indexLocal}++)");
                    }

                    Open();
                    EmitDecodeManualArrayElement(maf, listLocal, scope);
                    Close();
                    if (countLoop)
                    {
                        if (capture)
                        {
                            Line($"{dictVar}[\"{maf.Name}\"] = {listLocal};");
                        }

                        Close();
                    }
                    else if (capture)
                    {
                        Line($"{dictVar}[\"{maf.Name}\"] = {listLocal};");
                    }
                }
                else
                {
                    if (ReferencesReadBuffer(maf.LoopExpression))
                    {
                        Line("if (staticCall is null)");
                        Open();
                        Line($"throw new NotSupportedException(\"terminated array '{Escape(maf.Name)}' requires a STATIC_CALL handler\");");
                        Close();
                    }

                    Line($"int {guardLocal} = 0;");
                    string contextVar = Local("tctx", maf.Name);
                    Line($"Transport.MSpec.Runtime.ParseContext {contextVar} = MSpecCompiledOps.CreateParseContext(r.Memory, r.Position, r.BitPosition, r.ByteOrder);");
                    Line("while (true)");
                    Open();
                    Line($"{contextVar}.Seek(r.Position, r.BitPosition);");
                    string? savedContext = _manualContextVar;
                    _manualContextVar = contextVar;
                    string signal = AsObject(Eval(maf.LoopExpression, scope, "r"));
                    _manualContextVar = savedContext;
                    Line($"if (MSpecCompiledOps.IsTerminationSignal({signal}))");
                    Open();
                    Line("break;");
                    Close();
                    Line($"r.Seek({contextVar}.Position, {contextVar}.BitPosition);");
                    Line($"if (++{guardLocal} > 100000)");
                    Open();
                    Line($"throw new InvalidOperationException(\"manualArray '{Escape(maf.Name)}' did not terminate after 100000 elements\");");
                    Close();
                    EmitDecodeManualArrayElement(maf, listLocal, scope);
                    Close();
                    if (capture)
                    {
                        Line($"{dictVar}[\"{maf.Name}\"] = {listLocal};");
                    }
                }

                Declare(scope, maf, new Sym(listLocal, Flavor.List, maf.Type.IsComplex ? maf.Type.ComplexTypeName : null), declareIntoScope);
            }

            private void EmitDecodeManualArrayElement(ManualArrayField maf, string listLocal, Scope scope)
            {
                string contextVar = Local("ectx", maf.Name);
                Line($"Transport.MSpec.Runtime.ParseContext {contextVar} = MSpecCompiledOps.CreateParseContext(r.Memory, r.Position, r.BitPosition, r.ByteOrder);");
                string? savedContext = _manualContextVar;
                _manualContextVar = contextVar;
                ExResult value = Eval(maf.ParseExpression, scope, "r");
                _manualContextVar = savedContext;
                Line($"{listLocal}.Add({AsObject(value)});");
                Line($"r.Seek({contextVar}.Position, {contextVar}.BitPosition);");
            }

            private void EmitDecodeSimpleField(SimpleField sf, Scope scope, string dictVar, bool capture, bool declareIntoScope)
            {
                if (sf.Type.IsComplex)
                {
                    if (_enums.TryGetValue(sf.Type.ComplexTypeName!, out EnumDefinition? enumDef))
                    {
                        string rawLocal = Local("raw", sf.Name);
                        Line($"object? {rawLocal} = {EmitReadScalarValue(enumDef.BaseType!, scope, sf.Attributes, "r")};");
                        string local = Local("e", sf.Name);
                        Line($"object? {local} = {EnumLookupCall(enumDef.Name, rawLocal)};");
                        if (capture)
                        {
                            Line($"{dictVar}[\"{sf.Name}\"] = {local};");
                        }

                        Declare(scope, sf, new Sym(local, Flavor.Object), declareIntoScope);
                        return;
                    }

                    if (TryGetStuffedSegmentSpec(sf, out byte escape, out byte[] terminator))
                    {
                        EmitDecodeStuffedSegment(sf, escape, terminator, scope, dictVar, capture, declareIntoScope);
                        return;
                    }

                    if (_probeMode)
                    {
                        throw Unsupported(
                            $"type contains field '{sf.Name}' of complex type '{sf.Type.ComplexTypeName}'; the compiled frame probe "
                            + "cannot decode nested types (frame-plane `stuff` segments and scalar/array/terminated primitives are covered)");
                    }

                    string nested = Local("n", sf.Name);
                    string args = NestedArgs(sf.Type, scope, "r", forDecode: true);
                    string? dynamicOrder = DynamicByteOrder(sf.Attributes, scope, "r");
                    string? savedBO = dynamicOrder is null ? null : Local("bo", sf.Name);
                    if (savedBO is not null)
                    {
                        Line($"Transport.MSpec.Runtime.ByteOrder {savedBO} = r.ByteOrder;");
                        Line($"r.ByteOrder = MSpecCompiledOps.ParseByteOrder({dynamicOrder});");
                    }

                    Line($"Dictionary<string, object?> {nested} = Dec_{sf.Type.ComplexTypeName}(ref r{args});");
                    if (savedBO is not null)
                    {
                        Line($"r.ByteOrder = {savedBO};");
                    }
                    if (capture)
                    {
                        Line($"{dictVar}[\"{sf.Name}\"] = {nested};");
                    }

                    Declare(scope, sf, new Sym(nested, Flavor.Dict, sf.Type.ComplexTypeName), declareIntoScope);
                    return;
                }

                string read = EmitReadScalarValue(sf.Type, scope, sf.Attributes, "r");
                string value = Local("f", sf.Name);
                Line($"{CsTypeForRead(sf.Type)} {value} = {read};");
                if (capture)
                {
                    Line($"{dictVar}[\"{sf.Name}\"] = {value};");
                }

                Declare(scope, sf, new Sym(value, FlavorOf(sf.Type)), declareIntoScope);
            }

            private bool TryGetStuffedSegmentSpec(SimpleField sf, out byte escape, out byte[] terminator)
            {
                escape = 0;
                terminator = Array.Empty<byte>();
                Ast.Attribute? stuff = MSpecFramePlane.Find(sf.Attributes, MSpecFramePlane.StuffAttributeName);
                if (stuff is null)
                {
                    return false;
                }

                if (!MSpecFramePlane.TryGetEscapeByte(stuff.Value, out escape))
                {
                    throw Unsupported(
                        $"field '{sf.Name}': '{MSpecFramePlane.StuffAttributeName}' must be an integer/hex literal in 1..255 (e.g. stuff='0x10')");
                }

                Ast.Attribute? tail = MSpecFramePlane.Find(sf.Attributes, MSpecFramePlane.StuffTerminatorAttributeName);
                if (tail is null
                    || !MSpecFramePlane.TryGetStringLiteral(tail.Value, out string text)
                    || !MSpecFramePlane.TryParseHexBytes(text, out terminator))
                {
                    throw Unsupported(
                        $"field '{sf.Name}': a stuffed segment needs '{MSpecFramePlane.StuffTerminatorAttributeName}' as a hex byte "
                        + "string literal (e.g. stuffTerminator='\"10 03\"')");
                }

                if (!MSpecFramePlane.IsStuffedSegmentField(sf))
                {
                    throw Unsupported(
                        $"field '{sf.Name}': '{MSpecFramePlane.StuffAttributeName}' is only defined on a [simple] field of a complex type");
                }

                return true;
            }

            private static string ByteArrayLiteral(byte[] bytes)
            {
                StringBuilder sb = new("new byte[] { ");
                for (int i = 0; i < bytes.Length; i++)
                {
                    if (i > 0)
                    {
                        sb.Append(", ");
                    }

                    sb.Append("0x").Append(bytes[i].ToString("X2", CultureInfo.InvariantCulture));
                }

                sb.Append(" }");
                return sb.ToString();
            }

            private static string ToHex(byte[] bytes)
            {
                StringBuilder sb = new(bytes.Length * 2);
                for (int i = 0; i < bytes.Length; i++)
                {
                    sb.Append(bytes[i].ToString("X2", CultureInfo.InvariantCulture));
                }

                return sb.ToString();
            }

            private void EmitDecodeStuffedSegment(SimpleField sf, byte escape, byte[] terminator, Scope scope,
                string dictVar, bool capture, bool declareIntoScope)
            {
                if (_probeMode && _probeSegmentValueReferenced)
                {
                    throw Unsupported(
                        $"field '{sf.Name}': a later field references its segment bytes; the compiled frame probe does not "
                        + "materialise stuffed segments (only the wire scan that bounds the frame)");
                }

                string startLocal = Local("segStart", sf.Name);
                string stopLocal = Local("segStop", sf.Name);
                Line("if (r.BitPosition != 0)");
                Open();
                Line($"throw new InvalidOperationException(\"stuffed segment '{Escape(sf.Name)}' must start on a byte boundary\");");
                Close();
                Line($"int {startLocal} = r.Position;");
                Line($"int {stopLocal} = MSpecCompiledOps.IndexOfEscapedTerminator(r.Buffer, {startLocal}, 0x{escape:X2}, {ByteArrayLiteral(terminator)});");
                Line($"if ({stopLocal} < 0)");
                Open();
                Line($"throw new MSpecBufferUnderrunException(r.Buffer.Length, \"stuffed segment '{Escape(sf.Name)}' reached the end of the buffer without its terminator {ToHex(terminator)}: the frame is incomplete and more bytes are required.\");");
                Close();

                if (_probeMode)
                {
                    Line($"r.Seek({stopLocal});");
                    return;
                }

                string logical = Local("segBytes", sf.Name);
                Line($"byte[] {logical} = MSpecCompiledOps.UnstuffSegment(r.Buffer.Slice({startLocal}, {stopLocal} - {startLocal}), 0x{escape:X2});");
                string inner = Local("segReader", sf.Name);
                string nested = Local("n", sf.Name);
                Line($"MSpecCompiledReader {inner} = new MSpecCompiledReader(new ReadOnlyMemory<byte>({logical}));");
                if (_types.TryGetValue(sf.Type.ComplexTypeName!, out ComplexTypeDefinition? segmentType))
                {
                    EmitTypeByteOrder(inner, segmentType);
                }

                string args = NestedArgs(sf.Type, scope, "r", forDecode: true);
                Line($"Dictionary<string, object?> {nested} = Dec_{sf.Type.ComplexTypeName}(ref {inner}{args});");
                Line($"r.Seek({stopLocal});");
                if (capture)
                {
                    Line($"{dictVar}[\"{sf.Name}\"] = {nested};");
                    Line($"{dictVar}[\"{SegmentBytesSuffix(sf.Name)}\"] = {logical};");
                }

                Declare(scope, sf, new Sym(nested, Flavor.Dict, sf.Type.ComplexTypeName), declareIntoScope);
                if (declareIntoScope)
                {
                    scope.Declare(SegmentBytesSuffix(sf.Name), new Sym(logical, Flavor.Object));
                }
            }

            private static string SegmentBytesSuffix(string fieldName) => fieldName + "Bytes";

            private void EmitDecodeArrayField(ArrayField af, Scope scope, string dictVar, bool capture, bool declareIntoScope)
            {
                string listLocal = Local("a", af.Name);
                string countLocal = Local("n", af.Name);

                if (af.LoopType.Equals("terminated", StringComparison.OrdinalIgnoreCase))
                {
                    EmitDecodeTerminatedArrayField(af, scope, dictVar, capture, declareIntoScope);
                    return;
                }

                if (!af.LoopType.Equals("count", StringComparison.OrdinalIgnoreCase)
                    && !af.LoopType.Equals("length", StringComparison.OrdinalIgnoreCase))
                {
                    throw Unsupported($"array '{af.Name}' loop type '{af.LoopType}' is not supported");
                }

                string? countContextVar = null;
                string? savedCountContext = _manualContextVar;
                if (_manualContextVar is null && ReferencesReadBuffer(af.LoopExpression))
                {
                    countContextVar = Local("actx", af.Name);
                    Line($"Transport.MSpec.Runtime.ParseContext {countContextVar} = MSpecCompiledOps.CreateParseContext(r.Memory, r.Position, r.BitPosition, r.ByteOrder);");
                    _manualContextVar = countContextVar;
                }

                ExResult countExpr;
                try
                {
                    countExpr = Eval(af.LoopExpression, scope, "r");
                }
                finally
                {
                    _manualContextVar = savedCountContext;
                }

                if (countContextVar is not null)
                {
                    Line($"r.Seek({countContextVar}.Position, {countContextVar}.BitPosition);");
                }

                if (af.LoopType.Equals("count", StringComparison.OrdinalIgnoreCase))
                {
                    Line($"long {countLocal} = {AsLong(countExpr)};");
                    Line($"List<object?> {listLocal} = new();");
                    if (af.LoopType == "count")
                    {
                        Line($"if ({countLocal} < 0)");
                        Open();
                        if (capture)
                        {
                            Line($"{dictVar}[\"{af.Name}\"] = null;");
                        }

                        Close();
                        Line("else");
                        Open();
                    }

                    string indexLocal = Local("i", af.Name);
                    Line($"for (long {indexLocal} = 0; {indexLocal} < {countLocal}; {indexLocal}++)");
                    Open();
                    bool complexElement = af.Type.IsComplex;
                    if (complexElement)
                    {
                        string lastItemLocal = Local("lastItem", af.Name);
                        Line($"bool {lastItemLocal} = {indexLocal} == {countLocal} - 1;");
                        scope.Push();
                        scope.Declare("_lastItem", new Sym(lastItemLocal, Flavor.Bool));
                    }

                    EmitDecodeArrayElement(af, listLocal, scope);
                    if (complexElement)
                    {
                        scope.Pop();
                    }

                    Close();
                    if (af.LoopType == "count")
                    {
                        if (capture)
                        {
                            Line($"{dictVar}[\"{af.Name}\"] = {listLocal};");
                        }

                        Close();
                        if (capture)
                        {
                        }

                        Declare(
                            scope,
                            af,
                            new Sym(
                                listLocal,
                                Flavor.List,
                                ArrayElementTypeName(af)),
                            declareIntoScope);
                        return;
                    }
                }
                else
                {
                    string startLocal = Local("start", af.Name);
                    Line($"int {startLocal} = r.Position;");
                    Line($"long {countLocal} = {AsLong(countExpr)};");
                    Line($"List<object?> {listLocal} = new();");
                    Line($"while (r.Position - {startLocal} < {countLocal})");
                    Open();
                    EmitDecodeArrayElement(af, listLocal, scope);
                    Close();
                }

                if (capture)
                {
                    Line($"{dictVar}[\"{af.Name}\"] = {listLocal};");
                }

                Declare(
                    scope,
                    af,
                    new Sym(
                        listLocal,
                        Flavor.List,
                        ArrayElementTypeName(af)),
                    declareIntoScope);
            }

            private void EmitDecodeArrayElement(ArrayField af, string listLocal, Scope scope)
            {
                if (af.Type.IsComplex
                    && TryResolveEnum(af.Type, out EnumDefinition elementEnum)
                    && elementEnum.BaseType is not null)
                {
                    Line($"{listLocal}.Add({EnumLookupCall(elementEnum.Name, EmitReadScalarValue(elementEnum.BaseType, scope, af.Attributes, "r"))});");
                    return;
                }

                if (af.Type.IsComplex)
                {
                    string nested = Local("el", af.Name);
                    string args = NestedArgs(af.Type, scope, "r", forDecode: true);
                    Line($"Dictionary<string, object?> {nested} = Dec_{af.Type.ComplexTypeName}(ref r{args});");
                    Line($"{listLocal}.Add({nested});");
                    return;
                }

                Line($"{listLocal}.Add({EmitReadScalarValue(af.Type, scope, af.Attributes, "r")});");
            }

            private void EmitDecodeTerminatedArrayField(ArrayField af, Scope scope, string dictVar, bool capture, bool declareIntoScope)
            {
                string listLocal = Local("ta", af.Name);
                Line($"List<object?> {listLocal} = new();");
                Line("if (r.Memory.IsEmpty)");
                Open();
                Line($"throw new NotSupportedException(\"terminated array '{Escape(af.Name)}' needs a memory-backed reader\");");
                Close();
                if (ReferencesReadBuffer(af.LoopExpression))
                {
                    Line("if (staticCall is null)");
                    Open();
                    Line($"throw new NotSupportedException(\"terminated array '{Escape(af.Name)}' requires a STATIC_CALL handler\");");
                    Close();
                }

                string contextVar = Local("tctx", af.Name);
                Line($"Transport.MSpec.Runtime.ParseContext {contextVar} = MSpecCompiledOps.CreateParseContext(r.Memory, r.Position, r.BitPosition, r.ByteOrder);");
                string guardLocal = Local("guard", af.Name);
                Line($"int {guardLocal} = 0;");

                scope.Push();
                scope.Declare("items", new Sym(listLocal, Flavor.List, ArrayElementTypeName(af)));

                Line("while (true)");
                Open();
                Line($"{contextVar}.Seek(r.Position, r.BitPosition);");
                Line($"{contextVar}.ByteOrder = r.ByteOrder;");
                string? savedContext = _manualContextVar;
                _manualContextVar = contextVar;
                string signal = AsObject(Eval(af.LoopExpression, scope, "r"));
                _manualContextVar = savedContext;
                Line($"if (MSpecCompiledOps.IsTerminationSignal({signal}))");
                Open();
                Line("break;");
                Close();
                Line($"r.Seek({contextVar}.Position, {contextVar}.BitPosition);");
                Line($"if (++{guardLocal} > 100000)");
                Open();
                Line($"throw new InvalidOperationException(\"terminated array '{Escape(af.Name)}' did not terminate after 100000 elements\");");
                Close();
                Line("int before = r.Position;");
                EmitDecodeArrayElement(af, listLocal, scope);
                Line("if (r.Position <= before)");
                Open();
                Line($"throw new InvalidOperationException(\"terminated array '{Escape(af.Name)}' element read consumed no bytes\");");
                Close();
                Close();

                scope.Pop();

                if (capture)
                {
                    Line($"{dictVar}[\"{af.Name}\"] = {listLocal};");
                }

                Declare(
                    scope,
                    af,
                    new Sym(listLocal, Flavor.List, ArrayElementTypeName(af)),
                    declareIntoScope);
            }

            private void EmitDecodeTypeSwitch(TypeSwitchField typeSwitch, Scope scope, string dictVar, bool insideCase, bool capture)
            {
                if (!capture)
                {
                    throw Unsupported("typeSwitch inside a frame-probe type is not supported by the compiled emitter");
                }

                string key = insideCase
                    ? "_type." + string.Join(".", typeSwitch.Discriminators.Select(DiscriminatorKey))
                    : "_type";

                List<TypeSwitchCase> cases = new();
                List<string> conditions = new();
                foreach (TypeSwitchCase caseStmt in typeSwitch.Cases)
                {
                    if (caseStmt.DiscriminatorValues.Count > typeSwitch.Discriminators.Count)
                    {
                        continue;
                    }

                    cases.Add(caseStmt);
                    conditions.Add(BuildCaseCondition(caseStmt, typeSwitch, scope, "r"));
                }

                int dispatchIndent = _indent;
                CaseBodyBatch batch = new();
                for (int i = 0; i < cases.Count; i++)
                {
                    batch.AddCondition(conditions[i], cases[i]);
                }

                batch.Capture(captured => CaptureCaseBody(dispatchIndent + 1, () =>
                {
                    scope.Push();
                    _localId++;
                    Line($"{dictVar}[\"{key}\"] = \"{captured.Name}\";");
                    string? savedCase = _currentCaseName;
                    _currentCaseName = captured.Name;
                    foreach (FieldDefinition field in captured.Fields)
                    {
                        EmitDecodeField(field, scope, dictVar, insideCase: true, capture: true);
                    }

                    _currentCaseName = savedCase;
                    scope.Pop();
                }));

                EmitTypeSwitchDispatch(batch, dispatchIndent, "ref MSpecCompiledReader r", "ref r");
            }


            private void EmitEncodeMethod(ComplexTypeDefinition def)
            {
                List<Argument> parameters = ParametersOf(def);
                bool needsLastItem = TypeNeedsLastItem(def.Name);
                string sig = ParameterSignature(parameters, forDecode: false, needsLastItem);
                Line($"private static void Enc_{def.Name}(MSpecCompiledWriter w, Dictionary<string, object>? values{sig}, Func<string, object?[], object?>? staticCall)");
                Open();
                Line("values ??= new Dictionary<string, object>();");
                Scope scope = new Scope();
                DeclareParameters(scope, parameters, needsLastItem);
                PushFieldTypes(FieldsOf(def));
                _currentTypeFrames.Add(def.Name);
                PushByteOrderFrame(def);
                string savedStart = Local("wts", def.Name);
                Line($"int {savedStart} = w.CurrentTypeStart;");
                Line("w.SetTypeStart(w.LengthInBytes);");
                _writerInScope = true;
                string? typeOrder = EmitByteOrderEnter("w", def);

                if (def is DiscriminatedTypeDefinition dtd)
                {
                    InjectCaseDiscriminatorLocals(dtd, scope);
                    PushVirtualScope(dtd.Fields);
                    foreach (FieldDefinition field in dtd.Fields)
                    {
                        EmitEncodeField(field, scope);
                    }

                    PopVirtualScope();
                }
                else if (def is TypeDefinition td)
                {
                    PushVirtualScope(td.Fields);
                    foreach (FieldDefinition field in td.Fields)
                    {
                        EmitEncodeField(field, scope);
                    }

                    PopVirtualScope();
                }
                else if (def is DataIoDefinition dataIo && dataIo.TypeSwitch is not null)
                {
                    EmitEncodeField(dataIo.TypeSwitch, scope);
                }
                else
                {
                    throw Unsupported($"type '{def.Name}' of kind {def.GetType().Name} cannot be encoded by the compiled emitter");
                }

                EmitByteOrderExit("w", typeOrder);
                _currentTypeFrames.RemoveAt(_currentTypeFrames.Count - 1);
                _currentByteOrderFrames.RemoveAt(_currentByteOrderFrames.Count - 1);
                _fieldTypeFrames.RemoveAt(_fieldTypeFrames.Count - 1);
                _writerInScope = false;
                Line($"w.SetTypeStart({savedStart});");
                Close();
            }

            private void InjectCaseDiscriminatorLocals(DiscriminatedTypeDefinition def, Scope scope)
            {
                string typeName = Local("caseName", def.Name);
                Line($"string {typeName} = MSpecCompiledOps.GetString(values, \"_type\");");

                TypeSwitchField? typeSwitch = def.Fields.OfType<TypeSwitchField>().FirstOrDefault();
                if (typeSwitch is null)
                {
                    return;
                }

                List<(string Name, string Cs, string Local, Flavor Flavor)> discs = new();
                for (int i = 0; i < typeSwitch.Discriminators.Count; i++)
                {
                    string name = typeSwitch.Discriminators[i].Name;
                    if (scope.Lookup(name) is not null)
                    {
                        continue;
                    }

                    Flavor flavor = Flavor.Numeric;
                    string cs = "long";
                    bool sawBool = false;
                    bool sawString = false;
                    foreach (TypeSwitchCase caseStmt in typeSwitch.Cases)
                    {
                        if (i >= caseStmt.DiscriminatorValues.Count)
                        {
                            continue;
                        }

                        ExResult? expected = TryEvalConst(caseStmt.DiscriminatorValues[i]);
                        if (expected is null)
                        {
                            continue;
                        }

                        sawBool |= expected.Flavor == Flavor.Bool;
                        sawString |= expected.Flavor == Flavor.String;
                    }

                    if (sawBool && !sawString)
                    {
                        flavor = Flavor.Bool;
                        cs = "bool";
                    }
                    else if (sawString && !sawBool)
                    {
                        flavor = Flavor.String;
                        cs = "string";
                    }

                    string local = Local("inj", name);
                    string fromValues = flavor switch
                    {
                        Flavor.Bool => $"MSpecCompiledOps.ToBool(values[\"{name}\"])",
                        Flavor.String => $"MSpecCompiledOps.GetString(values, \"{name}\")",
                        _ => $"MSpecCompiledOps.ToLong(values[\"{name}\"])"
                    };
                    string fallback = flavor switch
                    {
                        Flavor.Bool => "false",
                        Flavor.String => "string.Empty",
                        _ => "0L"
                    };
                    Line($"{cs} {local} = values.ContainsKey(\"{name}\") ? {fromValues} : {fallback};");
                    discs.Add((name, cs, local, flavor));
                    scope.Declare(name, new Sym(local, flavor));
                    if (ResolveField(name) is ImplicitField)
                    {
                        _injectedImplicitDiscriminatorLocals.Add(local);
                    }
                }

                if (discs.Count == 0)
                {
                    return;
                }

                List<TypeSwitchCase> discriminatorCases = new(typeSwitch.Cases.Count);
                List<string> discriminatorConditions = new(typeSwitch.Cases.Count);
                foreach (TypeSwitchCase caseStmt in typeSwitch.Cases)
                {
                    discriminatorCases.Add(caseStmt);
                    discriminatorConditions.Add($"{typeName} == \"{caseStmt.Name}\"");
                }

                EmitCaseChain(discriminatorConditions, index =>
                {
                    TypeSwitchCase caseStmt = discriminatorCases[index];
                    for (int i = 0; i < typeSwitch.Discriminators.Count; i++)
                    {
                        string name = typeSwitch.Discriminators[i].Name;
                        (string Name, string Cs, string Local, Flavor Flavor)? disc = discs.Cast<(string, string, string, Flavor)?>().FirstOrDefault(d => d!.Value.Item1 == name);
                        if (disc is null)
                        {
                            continue;
                        }

                        if (i >= caseStmt.DiscriminatorValues.Count || caseStmt.DiscriminatorValues[i] is WildcardExpression)
                        {
                            continue;
                        }

                        ExResult? expected = TryEvalConst(caseStmt.DiscriminatorValues[i]);
                        if (expected is null)
                        {
                            throw Unsupported($"case '{caseStmt.Name}' discriminator '{name}' value is not a compile-time constant");
                        }

                        string literal = disc.Value.Flavor switch
                        {
                            Flavor.Bool => expected.Flavor == Flavor.Bool ? expected.Code : "MSpecExpressionEvaluator.ToBool(" + expected.Code + ")",
                            Flavor.String => expected.Flavor == Flavor.String ? expected.Code : "\"" + Escape(expected.Code.Trim('"')) + "\"",
                            _ => expected.Code
                        };
                        Line($"if (!values.ContainsKey(\"{name}\"))");
                        Open();
                        Line($"{disc.Value.Local} = {literal};");
                        Close();
                    }
                });
            }

            private void EmitEncodeField(FieldDefinition field, Scope scope)
            {
                switch (field)
                {
                    case SimpleField sf:
                        EmitEncodeSimpleField(sf, scope);
                        return;

                    case ConstField cf:
                    {
                        if (cf.Type.IsComplex)
                        {
                            return;
                        }

                        ExResult expected = TryEvalConst(cf.Expected)
                            ?? throw Unsupported($"const field '{cf.Name}' expected value is not a compile-time constant");
                        Line(WriteCall(cf.Type, expected.Code, cf.Attributes, scope: scope));
                        return;
                    }

                    case ImplicitField imf:
                    {
                        ExResult value = Eval(imf.SerializeExpression, scope, null);
                        string local = Local("imp", imf.Name);
                        Line($"long {local} = {AsLong(value)};");
                        scope.Declare(imf.Name, new Sym(local, Flavor.Numeric));
                        Line(WriteCall(imf.Type, local, imf.Attributes, scope: scope));
                        return;
                    }

                    case DiscriminatorField df:
                        EmitEncodeDiscriminatorField(df, scope);
                        return;

                    case VirtualField vf:
                    {
                        ExResult value = Eval(vf.ValueExpression, scope, null);
                        if (IsUnconsumedVirtual(vf.Name))
                        {
                            Line($"_ = (object?)({AsObject(value)});");
                            return;
                        }

                        string local = Local("virt", vf.Name);
                        Line($"object? {local} = {AsObject(value)};");
                        scope.Declare(vf.Name, new Sym(local, Flavor.Object));
                        return;
                    }

                    case ArrayField af:
                        EmitEncodeArrayField(af, scope);
                        return;

                    case ChecksumField chf:
                    {
                        int width = DataTypeBytes(chf.Type);
                        string? savedFrame = _frameSnapshotCode;
                        string? savedWire = _wireBytesCode;
                        string? savedCurPos = _frozenCurPosLocal;
                        _frameSnapshotCode = "w.ToArray()";
                        _wireBytesCode = "w.ToArray()";
                        string frozenCurPos = Local("chkpos", chf.Name);
                        Line($"int {frozenCurPos} = w.PositionInCurrentType;");
                        _frozenCurPosLocal = frozenCurPos;
                        ExResult expected;
                        try
                        {
                            expected = Eval(chf.ChecksumExpression, scope, null);
                        }
                        finally
                        {
                            _frameSnapshotCode = savedFrame;
                            _wireBytesCode = savedWire;
                            _frozenCurPosLocal = savedCurPos;
                        }
                        if (chf.Type.Base == "string")
                        {
                            Line($"w.AddPendingChecksum({width}, () => MSpecCompiledOps.ToFixedStringBytes(MSpecCompiledOps.AsString({AsObject(expected)}), {width}));");
                            return;
                        }

                        string? checksumOrder = FieldByteOrderOverride(chf.Attributes);
                        string orderExpr = checksumOrder is null
                            ? "w.ByteOrder"
                            : $"Transport.MSpec.Runtime.ByteOrder.{checksumOrder}";
                        Line($"w.AddPendingChecksum({width}, () => MSpecCompiledOps.ToFixedBytes(MSpecCompiledOps.ToLong({AsObject(expected)}), {width}, {orderExpr}));");
                        return;
                    }

                    case TypeSwitchField typeSwitch:
                        EmitEncodeTypeSwitch(typeSwitch, scope);
                        return;

                    case EnumField ef:
                    {
                        if (ef.Type.IsComplex && ef.Type.ComplexTypeName is string enumName && _enums.TryGetValue(enumName, out EnumDefinition? enumDef))
                        {
                            string code = ResolveEncodeValue(ef.Name, ef.Type, scope, ef.Attributes, ef.FieldName);
                            Line(code);
                            return;
                        }

                        string raw = ResolveEncodeValue(ef.Name, ef.Type, scope, ef.Attributes, ef.FieldName);
                        Line(raw);
                        return;
                    }

                    case PaddingField pf:
                    {
                        ExResult times = Eval(pf.TimesPadding, scope, null);
                        ExResult padValue = pf.PaddingValue is null ? new ExResult("0", Flavor.Numeric) : Eval(pf.PaddingValue, scope, null);
                        string loopVar = Local("i", "pad");
                        Line($"for (long {loopVar} = 0; {loopVar} < {AsLong(times)}; {loopVar}++)");
                        Open();
                        Line(WriteCall(pf.Type, AsLong(padValue), pf.Attributes, scope: scope));
                        Close();
                        return;
                    }

                    case ReservedField rf:
                    {
                        ExResult reservedValue = Eval(rf.Expected, scope, null);
                        Line(WriteCall(rf.Type, AsLong(reservedValue), rf.Attributes, scope: scope));
                        return;
                    }

                    case PeekField:
                        return;

                    case OptionalField of:
                        EmitEncodeOptionalField(of, scope);
                        return;

                    case ManualField mf:
                        EmitEncodeManualField(mf, scope);
                        return;

                    case ManualArrayField maf:
                        EmitEncodeManualArrayField(maf, scope);
                        return;

                    case ValidationField:
                    case AbstractField:
                    case StateField:
                        return;

                    default:
                        throw Unsupported($"field kind {field.GetType().Name} is not supported by the compiled emitter (encode)");
                }
            }

            private void EmitEncodeOptionalField(OptionalField of, Scope scope)
            {
                string valueLocal = Local("oval", of.Name);
                Line($"values.TryGetValue(\"{of.Name}\", out object? {valueLocal});");
                Line($"if ({valueLocal} is null)");
                Open();
                EmitNullMarkerWrite(of.Attributes);
                Close();
                bool unconditional = of.Condition is null;
                if (unconditional)
                {
                    Line("else");
                }
                else
                {
                    Line($"else if ({AsBool(Eval(of.Condition!, scope, null))})");
                }

                Open();
                if (of.Type.IsComplex && of.Type.ComplexTypeName is string enumName && _enums.TryGetValue(enumName, out EnumDefinition? enumDef))
                {
                    if (IsStringBaseEnum(enumDef))
                    {
                        string swire = Local("oswire", of.Name);
                        Line($"string {swire} = {valueLocal} is string {swire}s ? {EnumWireStrLookupCall(enumDef.Name, $"{swire}s")} : MSpecExpressionEvaluator.ToLong({valueLocal}).ToString(System.Globalization.CultureInfo.InvariantCulture);");
                        Line(WriteCall(enumDef.BaseType!, swire, of.Attributes, scope: scope));
                    }
                    else
                    {
                        string raw = Local("oraw", of.Name);
                        Line($"long {raw} = {valueLocal} is string {raw}s ? {EnumWireLookupCall(enumDef.Name, $"{raw}s")} : MSpecExpressionEvaluator.ToLong({valueLocal});");
                        Line(WriteCall(enumDef.BaseType!, raw, of.Attributes, scope: scope));
                    }
                }
                else if (of.Type.IsComplex)
                {
                    Line($"if ({valueLocal} is Dictionary<string, object> {valueLocal}d)");
                    Open();
                    string args = NestedArgs(of.Type, scope, null, forDecode: false);
                    Line($"Enc_{of.Type.ComplexTypeName}(w, {valueLocal}d{args});");
                    Close();
                }
                else
                {
                    Line(WriteCall(of.Type, valueLocal, of.Attributes, valueIsObject: true, scope: scope));
                }

                Close();
                if (!unconditional)
                {
                    Line("else");
                    Open();
                    EmitNullMarkerWrite(of.Attributes);
                    Close();
                }
            }

            private void EmitNullMarkerWrite(List<MSpecAttribute> attributes)
            {
                if (TryGetNullBytesHex(attributes) is not byte[] nullBytes)
                {
                    return;
                }

                Line($"w.WriteBytes(new byte[] {{ {string.Join(", ", nullBytes.Select(b => "0x" + b.ToString("X2", CultureInfo.InvariantCulture)))} }});");
            }

            private void EmitEncodeManualField(ManualField mf, Scope scope)
            {
                Line("if (staticCall is null)");
                Open();
                Line($"throw new NotSupportedException(\"manual field '{Escape(mf.Name)}' requires a STATIC_CALL handler\");");
                Close();
                string contextVar = Local("mwctx", mf.Name);
                Line($"Transport.MSpec.Runtime.SerializeContext {contextVar} = MSpecCompiledOps.CreateSerializeContext(w.ByteOrder);");

                if (mf.Type.IsComplex)
                {
                    Line($"MSpecCompiledOps.SetVariable({contextVar}, MSpecCompiledKeys.DeclaredEnumTypeVariable, \"{Escape(mf.Type.ComplexTypeName!)}\");");
                }

                string valueExpr = $"MSpecCompiledOps.Get(values, \"{mf.Name}\")";
                string? savedContext = _manualContextVar;
                string? savedValue = _manualValueExpr;
                _manualContextVar = contextVar;
                _manualValueExpr = valueExpr;
                ExResult result = Eval(mf.SerializeExpression, scope, null);
                _manualContextVar = savedContext;
                _manualValueExpr = savedValue;
                Line($"{AsObject(result)};");
                Line($"MSpecCompiledOps.WriteSerializeContext(w, {contextVar});");
            }

            private void EmitEncodeManualArrayField(ManualArrayField maf, Scope scope)
            {
                string arrayLocal = Local("marr", maf.Name);
                Line($"if (values.TryGetValue(\"{maf.Name}\", out object? {arrayLocal}Obj) && {arrayLocal}Obj is not null)");
                Open();
                string itemLocal = Local("mit", maf.Name);
                Line($"foreach (object? {itemLocal} in (System.Collections.IEnumerable){arrayLocal}Obj)");
                Open();
                string contextVar = Local("mwctx", maf.Name);
                Line($"Transport.MSpec.Runtime.SerializeContext {contextVar} = MSpecCompiledOps.CreateSerializeContext(w.ByteOrder);");
                string? savedContext = _manualContextVar;
                string? savedValue = _manualValueExpr;
                _manualContextVar = contextVar;
                _manualValueExpr = itemLocal;
                ExResult result = Eval(maf.SerializeExpression, scope, null);
                _manualContextVar = savedContext;
                _manualValueExpr = savedValue;
                Line($"{AsObject(result)};");
                Line($"MSpecCompiledOps.WriteSerializeContext(w, {contextVar});");
                Close();
                Close();
            }

            private void EmitEncodeDiscriminatorField(DiscriminatorField df, Scope scope)
            {
                TypeSwitchField? typeSwitch = null;
                string typeName = _currentTypeFrames.Count > 0 ? _currentTypeFrames[^1] : string.Empty;
                if (typeName.Length > 0
                    && _types.TryGetValue(typeName, out ComplexTypeDefinition? enclosing)
                    && enclosing is DiscriminatedTypeDefinition)
                {
                    foreach (FieldDefinition field in FieldsOf(enclosing))
                    {
                        if (field is TypeSwitchField candidate)
                        {
                            typeSwitch = candidate;
                            break;
                        }
                    }
                }

                int index = typeSwitch is null ? -1 : typeSwitch.Discriminators.FindIndex(d => d.Name == df.Name);
                if (typeSwitch is null || index < 0)
                {
                    string plain = ResolveEncodeValue(df.Name, df.Type, scope, df.Attributes);
                    if (plain.Length > 0)
                    {
                        Line(plain);
                    }

                    return;
                }

                string method = "Disc_" + Sanitize(typeName) + "_" + Sanitize(df.Name);
                if (_emittedDiscriminators.Add(method))
                {
                    _pendingDiscriminators.Add((method, typeSwitch, index));
                }

                string any = Local("discany", df.Name);
                string raw = Local("discraw", df.Name);
                Line($"object? {any} = values.TryGetValue(\"{df.Name}\", out object? {raw}) ? {raw} : {method}(MSpecCompiledOps.GetString(values, \"_type\"));");
                bool enumDiscriminator = df.Type.IsComplex
                    && df.Type.ComplexTypeName is string enumName
                    && _enums.TryGetValue(enumName, out EnumDefinition? enumDef);
                if (enumDiscriminator)
                {
                    Line($"if ({any} is not null)");
                    Open();
                    EnumDefinition discEnumDef = _enums[df.Type.ComplexTypeName!];
                    if (IsStringBaseEnum(discEnumDef))
                    {
                        string swire = Local("discswire", df.Name);
                        Line($"string {swire} = {any} is string {swire}s ? {EnumWireStrLookupCall(discEnumDef.Name, $"{swire}s")} : MSpecExpressionEvaluator.ToLong({any}).ToString(System.Globalization.CultureInfo.InvariantCulture);");
                        Line(WriteCall(discEnumDef.BaseType!, swire, df.Attributes, scope: scope));
                    }
                    else
                    {
                        string wire = Local("discwire", df.Name);
                        Line($"long {wire} = {any} is string {wire}s ? (long){EnumWireLookupCall(discEnumDef.Name, $"{wire}s")} : MSpecExpressionEvaluator.ToLong({any});");
                        Line(WriteCall(discEnumDef.BaseType!, wire, df.Attributes, scope: scope));
                    }
                    Close();
                }
                else
                {
                    if (df.Type.DataType is MSpecDataType stringDiscriminator
                        && stringDiscriminator.Base is "string" or "vstring")
                    {
                        string textLocal = Local("discstr", df.Name);
                        Line($"object? {textLocal} = {any} ?? (object?)0L;");
                        Line(WriteCall(stringDiscriminator, textLocal, df.Attributes, valueIsObject: true, scope: scope));
                    }
                    else
                    {
                        string valueLocal = Local("discval", df.Name);
                        Line($"long {valueLocal} = {any} is null ? 0L : MSpecExpressionEvaluator.ToLong({any});");
                        Line(WriteCall(df.Type.DataType!, valueLocal, df.Attributes, scope: scope));
                    }
                }

                string typed = Local("disc", df.Name);
                if (enumDiscriminator)
                {
                    Line($"string {typed} = MSpecCompiledOps.AsString({any});");
                    scope.Declare(df.Name, new Sym(typed, Flavor.String));
                }
                else
                {
                    string csType = CsTypeFor(df.Type).TrimEnd('?');
                    string conversion = csType switch
                    {
                        "bool" => $"MSpecExpressionEvaluator.ToBool({any})",
                        "string" => $"MSpecCompiledOps.AsString({any})",
                        _ => $"({csType})MSpecExpressionEvaluator.ToLong({any})"
                    };
                    Line($"{csType} {typed} = {conversion};");
                    scope.Declare(df.Name, new Sym(typed, FlavorOf(df.Type)));
                }
            }

            private void EmitDiscriminatorTable(string method, TypeSwitchField typeSwitch, int index)
            {
                Line($"private static object? {method}(string caseName)");
                Open();
                Line("switch (caseName)");
                Open();
                foreach (TypeSwitchCase caseStmt in typeSwitch.Cases)
                {
                    if (index >= caseStmt.DiscriminatorValues.Count
                        || caseStmt.DiscriminatorValues[index] is WildcardExpression)
                    {
                        continue;
                    }

                    ExResult? value = TryEvalConst(caseStmt.DiscriminatorValues[index]);
                    if (value is null)
                    {
                        continue;
                    }

                    Line($"case \"{caseStmt.Name}\": return {AsObject(value)};");
                }

                Line("default: return null;");
                Close();
                Close();
            }

            private string ResolveEncodeValue(
                string name,
                TypeReference type,
                Scope scope,
                List<MSpecAttribute> attributes,
                string? column = null)
            {
                if (type.IsComplex)
                {
                    if (_enums.TryGetValue(type.ComplexTypeName!, out EnumDefinition? enumDef))
                    {
                        string raw = Local("raw", name);
                        if (IsStringBaseEnum(enumDef))
                        {
                            string strBody = $"values.TryGetValue(\"{name}\", out object? {raw}) ? (object?)({raw} is string {raw}s ? {EnumWireStrLookupCall(enumDef.Name, $"{raw}s")} : MSpecExpressionEvaluator.ToLong({raw}).ToString(System.Globalization.CultureInfo.InvariantCulture)) : null";
                            string strLocal = Local("enums", name);
                            Line($"object? {strLocal} = {strBody};");
                            Line($"if ({strLocal} is not null)");
                            Open();
                            Line(WriteCall(enumDef.BaseType!, strLocal, attributes, valueIsObject: true, scope: scope));
                            Close();
                            return string.Empty;
                        }

                        int columnIndex = string.IsNullOrEmpty(column) ? -1 : enumDef.Parameters.FindIndex(p => p.Name == column);
                        string wireExpr;
                        if (columnIndex >= 0)
                        {
                            string propertyMethod = EnsureEnumProperty(enumDef, column!)
                                ?? throw Unsupported($"enum '{enumDef.Name}' has no column '{column}'");
                            string byValue = EnumWireLookupCall(enumDef.Name, $"{raw}s");
                            wireExpr = $"MSpecCompiledOps.ToLong({propertyMethod}({raw}s) ?? (object?){byValue})";
                        }
                        else
                        {
                            wireExpr = $"(long){EnumWireLookupCall(enumDef.Name, $"{raw}s")}";
                        }
                        string body = $"values.TryGetValue(\"{name}\", out object? {raw}) ? (object?)({raw} is string {raw}s ? {wireExpr} : MSpecExpressionEvaluator.ToLong({raw})) : null";
                        string local = Local("enum", name);
                        Line($"object? {local} = {body};");
                        Line($"if ({local} is not null)");
                        Open();
                        Line(WriteCall(enumDef.BaseType!, local, attributes, valueIsObject: true, scope: scope));
                        Close();
                        return string.Empty;
                    }

                    string dictLocal = Local("sub", name);
                    Line($"if (values.TryGetValue(\"{name}\", out object? {dictLocal}Obj) && {dictLocal}Obj is Dictionary<string, object> {dictLocal})");
                    Open();
                    if (scope.Lookup(name) is not null)
                    {
                        throw Unsupported($"nested field '{name}' shadows a scope variable");
                    }

                    string args = NestedArgs(type, scope, null, forDecode: false);
                    string? dynamicOrder = DynamicByteOrder(attributes, scope, null);
                    if (dynamicOrder is not null)
                    {
                        string savedOrder = Local("bo", name);
                        Line($"Transport.MSpec.Runtime.ByteOrder {savedOrder} = w.ByteOrder;");
                        Line($"w.ByteOrder = MSpecCompiledOps.ParseByteOrder({dynamicOrder});");
                        Line($"Enc_{type.ComplexTypeName}(w, {dictLocal}{args});");
                        Line($"w.ByteOrder = {savedOrder};");
                    }
                    else
                    {
                        Line($"Enc_{type.ComplexTypeName}(w, {dictLocal}{args});");
                    }
                    Close();
                    return string.Empty;
                }

                string scalarLocal = Local("val", name);
                Line($"if (values.TryGetValue(\"{name}\", out object? {scalarLocal}))");
                Open();
                Line(WriteCall(type.DataType!, scalarLocal, attributes, scope: scope));
                Close();
                return string.Empty;
            }

            private void EmitEncodeSimpleField(SimpleField sf, Scope scope)
            {
                if (sf.Type.IsComplex
                    && !(sf.Type.ComplexTypeName is string enumName && _enums.ContainsKey(enumName))
                    && MSpecFramePlane.HasAttribute(sf.Attributes, MSpecFramePlane.StuffAttributeName))
                {
                    if (!TryGetStuffedSegmentSpec(sf, out byte escape, out _))
                    {
                        return;
                    }

                    EmitEncodeStuffedSegment(sf, escape, scope);
                    return;
                }

                string code = ResolveEncodeValue(sf.Name, sf.Type, scope, sf.Attributes);
                if (code.Length > 0)
                {
                    Line(code);
                }
            }

            private void EmitEncodeStuffedSegment(SimpleField sf, byte escape, Scope scope)
            {
                string bytesLocal = Local("segBytes", sf.Name);
                string rawLocal = Local("segRaw", sf.Name);
                string dictLocal = Local("segDict", sf.Name);
                Line($"object? {bytesLocal} = \"{Escape(SegmentBytesSuffix(sf.Name))}\";");
                Line($"if (values.TryGetValue(\"{Escape(sf.Name)}\", out object? {rawLocal}) && {rawLocal} is Dictionary<string, object> {dictLocal})");
                Open();
                string childWriter = Local("segWriter", sf.Name);
                string logical = Local("segLogical", sf.Name);
                Line($"MSpecCompiledWriter {childWriter} = new(64);");
                Line($"{childWriter}.ByteOrder = w.ByteOrder;");
                string args = NestedArgs(sf.Type, scope, null, forDecode: false);
                Line($"Enc_{sf.Type.ComplexTypeName}({childWriter}, {dictLocal}{args});");
                Line($"{childWriter}.ApplyPendingChecksums();");
                Line($"byte[] {logical} = {childWriter}.ToArray();");
                Line($"MSpecCompiledOps.WriteEscapedSegment(w, {logical}, 0x{escape:X2});");
                Line($"{bytesLocal} = {logical};");
                Close();
                scope.Declare(SegmentBytesSuffix(sf.Name), new Sym(bytesLocal, Flavor.Object));
            }

            private void EmitEncodeArrayField(ArrayField af, Scope scope)
            {
                string arrayLocal = Local("arr", af.Name);
                Line($"if (values.TryGetValue(\"{af.Name}\", out object? {arrayLocal}Obj) && {arrayLocal}Obj is not null)");
                Open();
                if (af.Type.IsComplex
                    && TryResolveEnum(af.Type, out EnumDefinition elementEnum)
                    && elementEnum.BaseType is not null)
                {
                    string enumItemLocal = Local("eit", af.Name);
                    string enumSeqLocal = Local("eseq", af.Name);
                    Line($"if ({arrayLocal}Obj is System.Collections.IEnumerable {enumSeqLocal})");
                    Open();
                    Line($"foreach (object? {enumItemLocal} in {enumSeqLocal})");
                    Open();
                    if (IsStringBaseEnum(elementEnum))
                    {
                        string enumTextLocal = Local("ewire", af.Name);
                        Line($"string {enumTextLocal} = {enumItemLocal} is string {enumTextLocal}s ? {EnumWireStrLookupCall(elementEnum.Name, $"{enumTextLocal}s")} : MSpecExpressionEvaluator.ToLong({enumItemLocal}).ToString(System.Globalization.CultureInfo.InvariantCulture);");
                        Line(WriteCall(elementEnum.BaseType, enumTextLocal, af.Attributes, scope: scope));
                    }
                    else
                    {
                        string enumRawLocal = Local("ewire", af.Name);
                        Line($"long {enumRawLocal} = {enumItemLocal} is string {enumRawLocal}s ? {EnumWireLookupCall(elementEnum.Name, $"{enumRawLocal}s")} : MSpecExpressionEvaluator.ToLong({enumItemLocal});");
                        Line(WriteCall(elementEnum.BaseType, enumRawLocal, af.Attributes, scope: scope));
                    }

                    Close();
                    Close();
                    Close();
                    return;
                }

                if (af.Type.IsComplex)
                {
                    string itemLocal = Local("it", af.Name);
                    string indexLocal2 = Local("ei", af.Name);
                    string totalLocal = Local("ec", af.Name);
                    Line($"long {totalLocal} = MSpecCompiledOps.Count({arrayLocal}Obj);");
                    Line($"long {indexLocal2} = 0;");
                    Line($"foreach (object? {itemLocal} in (System.Collections.IEnumerable){arrayLocal}Obj)");
                    Open();
                    Line($"if ({itemLocal} is Dictionary<string, object> {itemLocal}d)");
                    Open();
                    string lastItemLocal = Local("lastItem", af.Name);
                    Line($"bool {lastItemLocal} = {indexLocal2} == {totalLocal} - 1;");
                    scope.Push();
                    scope.Declare("_lastItem", new Sym(lastItemLocal, Flavor.Bool));
                    string args = NestedArgs(af.Type, scope, null, forDecode: false);
                    scope.Pop();
                    Line($"Enc_{af.Type.ComplexTypeName}(w, {itemLocal}d{args});");
                    Close();
                    Line($"{indexLocal2}++;");
                    Close();
                    Close();
                    return;
                }

                string bytesLocal = Local("bytes", af.Name);
                string enumerableLocal = Local("seq", af.Name);
                string elementLocal = Local("b", af.Name);
                Line($"if ({arrayLocal}Obj is byte[] {bytesLocal})");
                Open();
                string indexLocal = Local("bi", af.Name);
                Line($"for (int {indexLocal} = 0; {indexLocal} < {bytesLocal}.Length; {indexLocal}++)");
                Open();
                Line(WriteCall(af.Type.DataType!, $"{bytesLocal}[{indexLocal}]", af.Attributes, scope: scope));
                Close();
                Close();
                Line($"else if ({arrayLocal}Obj is System.Collections.IEnumerable {enumerableLocal})");
                Open();
                Line($"foreach (object? {elementLocal} in {enumerableLocal})");
                Open();
                Line(WriteCall(af.Type.DataType!, elementLocal ?? "null", af.Attributes, scope: scope));
                Close();
                Close();
                Close();
            }

            private void EmitEncodeTypeSwitch(TypeSwitchField typeSwitch, Scope scope)
            {
                string caseNameLocal = Local("ts", typeSwitch.Discriminators.Count.ToString(CultureInfo.InvariantCulture));
                Line($"string {caseNameLocal} = MSpecCompiledOps.GetString(values, \"_type\");");
                string scopedKey = "_type." + string.Join(".", typeSwitch.Discriminators.Select(DiscriminatorKey));
                string scopedLocal = Local("scoped", typeSwitch.Discriminators.Count.ToString(CultureInfo.InvariantCulture));
                Line($"string {scopedLocal} = MSpecCompiledOps.GetString(values, \"{scopedKey}\");");

                int dispatchIndent = _indent;
                CaseBodyBatch batch = new();
                foreach (TypeSwitchCase caseStmt in typeSwitch.Cases)
                {
                    batch.AddCondition($"{caseNameLocal} == \"{caseStmt.Name}\"", caseStmt);
                }

                foreach (TypeSwitchCase caseStmt in typeSwitch.Cases)
                {
                    batch.AddCondition($"{scopedLocal} == \"{caseStmt.Name}\"", caseStmt);
                }

                foreach (TypeSwitchCase caseStmt in typeSwitch.Cases)
                {
                    batch.AddCondition(BuildCaseCondition(caseStmt, typeSwitch, scope, null), caseStmt);
                }

                batch.Capture(captured => CaptureCaseBody(dispatchIndent + 1, () =>
                {
                    scope.Push();
                    PushFieldTypes(captured.Fields);
                    PushVirtualScope(captured.Fields);
                    string? savedCase = _currentCaseName;
                    _currentCaseName = captured.Name;
                    foreach (FieldDefinition field in captured.Fields)
                    {
                        EmitEncodeField(field, scope);
                    }

                    PopVirtualScope();
                    _currentCaseName = savedCase;
                    _fieldTypeFrames.RemoveAt(_fieldTypeFrames.Count - 1);
                    scope.Pop();
                }));

                EmitTypeSwitchDispatch(batch, dispatchIndent, null, null);
            }


            private void EmitLenMethod(ComplexTypeDefinition def)
            {
                List<Argument> parameters = ParametersOf(def);
                bool needsLastItem = TypeNeedsLastItem(def.Name);
                string sig = ParameterSignature(parameters, forDecode: true, needsLastItem);
                Line($"private static long Len_{def.Name}(Dictionary<string, object>? values{sig}, Func<string, object?[], object?>? staticCall)");
                Open();

                int bodyMark = _sb.Length;
                int indentMark = _indent;
                int typeFrameMark = _currentTypeFrames.Count;
                int fieldTypeMark = _fieldTypeFrames.Count;
                try
                {
                    Line("values ??= new Dictionary<string, object>();");
                    Scope scope = new Scope();
                    DeclareParameters(scope, parameters, needsLastItem);
                    PushFieldTypes(FieldsOf(def));
                    _currentTypeFrames.Add(def.Name);
                    Line("long bits = 0;");

                    if (def is TypeDefinition td)
                    {
                        EmitLenFields(td.Fields, scope, injectImplicit: true);
                    }
                    else if (def is DiscriminatedTypeDefinition dtd)
                    {
                        foreach (FieldDefinition field in dtd.Fields)
                        {
                            if (field is TypeSwitchField typeSwitch)
                            {
                                EmitLenTypeSwitch(typeSwitch, scope, injectImplicit: true);
                                continue;
                            }

                            EmitLenField(field, scope, injectImplicit: true);
                        }
                    }
                    else if (def is DataIoDefinition dataIo && dataIo.TypeSwitch is not null)
                    {
                        EmitLenTypeSwitch(dataIo.TypeSwitch, scope, injectImplicit: true);
                    }
                    else
                    {
                        throw Unsupported($"type '{def.Name}' of kind {def.GetType().Name} cannot be measured by the compiled emitter");
                    }

                    Line("return bits;");
                }
                catch (NotSupportedException ex)
                {
                    _sb.Length = bodyMark;
                    _indent = indentMark;
                    if (_currentTypeFrames.Count > typeFrameMark)
                    {
                        _currentTypeFrames.RemoveRange(typeFrameMark, _currentTypeFrames.Count - typeFrameMark);
                    }

                    if (_fieldTypeFrames.Count > fieldTypeMark)
                    {
                        _fieldTypeFrames.RemoveRange(fieldTypeMark, _fieldTypeFrames.Count - fieldTypeMark);
                    }

                    _notes.Add($"structural length of '{def.Name}' is not modelled: {ex.Message}");
                    string lenMessage = $"type '{def.Name}': structural length is not modelled by the compiled emitter — {ex.Message}";
                    Line($"throw new NotSupportedException(\"{Escape(lenMessage)}\");");
                }

                if (_currentTypeFrames.Count > typeFrameMark)
                {
                    _currentTypeFrames.RemoveRange(typeFrameMark, _currentTypeFrames.Count - typeFrameMark);
                }

                if (_fieldTypeFrames.Count > fieldTypeMark)
                {
                    _fieldTypeFrames.RemoveRange(fieldTypeMark, _fieldTypeFrames.Count - fieldTypeMark);
                }

                Close();
            }

            private void EmitLenFields(List<FieldDefinition> fields, Scope scope, bool injectImplicit)
            {
                foreach (FieldDefinition field in fields)
                {
                    if (field is TypeSwitchField typeSwitch)
                    {
                        EmitLenTypeSwitch(typeSwitch, scope, injectImplicit);
                        continue;
                    }

                    EmitLenField(field, scope, injectImplicit);
                }
            }

            private void EmitLenTypeSwitch(TypeSwitchField typeSwitch, Scope scope, bool injectImplicit)
            {
                string caseNameLocal = Local("lts", typeSwitch.Discriminators.Count.ToString(CultureInfo.InvariantCulture));
                Line($"string {caseNameLocal} = MSpecCompiledOps.GetString(values, \"_type\");");
                string scopedKey = "_type." + string.Join(".", typeSwitch.Discriminators.Select(DiscriminatorKey));
                string scopedLocal = Local("lscoped", typeSwitch.Discriminators.Count.ToString(CultureInfo.InvariantCulture));
                Line($"string {scopedLocal} = MSpecCompiledOps.GetString(values, \"{scopedKey}\");");

                List<string> conditions = new();
                List<TypeSwitchCase> cases = new();
                foreach (TypeSwitchCase caseStmt in typeSwitch.Cases)
                {
                    conditions.Add($"{caseNameLocal} == \"{caseStmt.Name}\"");
                    cases.Add(caseStmt);
                }

                foreach (TypeSwitchCase caseStmt in typeSwitch.Cases)
                {
                    conditions.Add($"{scopedLocal} == \"{caseStmt.Name}\"");
                    cases.Add(caseStmt);
                }

                foreach (TypeSwitchCase caseStmt in typeSwitch.Cases)
                {
                    conditions.Add(BuildCaseCondition(caseStmt, typeSwitch, scope, null));
                    cases.Add(caseStmt);
                }

                int dispatchIndent = _indent;
                CaseBodyBatch batch = new();
                for (int i = 0; i < cases.Count; i++)
                {
                    batch.AddCondition(conditions[i], cases[i]);
                }

                batch.Capture(captured => CaptureCaseBody(dispatchIndent + 1, () =>
                {
                    scope.Push();
                    PushFieldTypes(captured.Fields);
                    EmitLenFields(captured.Fields, scope, injectImplicit);
                    _fieldTypeFrames.RemoveAt(_fieldTypeFrames.Count - 1);
                    scope.Pop();
                }));

                EmitTypeSwitchDispatch(batch, dispatchIndent, null, null);
            }

            private void EmitTypeSwitchDispatch(
                CaseBodyBatch batch,
                int dispatchIndent,
                string? refParameter,
                string? refArgument)
            {
                bool split = ShouldSplitCaseBodies(batch.Bodies, dispatchIndent);
                List<string> functions = new(batch.Cases.Count);
                for (int i = 0; i < batch.Cases.Count; i++)
                {
                    functions.Add(split
                        ? "Case" + (_localId++).ToString(CultureInfo.InvariantCulture) + "_" + Sanitize(batch.Cases[i].Name)
                        : string.Empty);
                }

                if (split)
                {
                    for (int i = 0; i < batch.Cases.Count; i++)
                    {
                        Line($"void {functions[i]}({refParameter})");
                        Open();
                        _sb.Append(batch.Bodies[i]);
                        Close();
                    }
                }

                EmitCaseChain(batch.Conditions, index =>
                {
                    int bodyIndex = batch.BranchToCase[index];
                    if (split)
                    {
                        Line(refArgument is null ? $"{functions[bodyIndex]}();" : $"{functions[bodyIndex]}({refArgument});");
                    }
                    else
                    {
                        AppendReindented(batch.Bodies[bodyIndex], dispatchIndent + 1);
                    }
                });
            }

            private const int CaseChainChunkSize = 32;

            private const int CaseChainChunkThreshold = 64;

            private void EmitCaseChain(IReadOnlyList<string> conditions, Action<int> emitBody, bool bareWildcard = false)
            {
                EmitCaseChainChunk(conditions, 0, emitBody, bareWildcard);
            }

            private void EmitCaseChainChunk(IReadOnlyList<string> conditions, int from, Action<int> emitBody, bool bareWildcard)
            {
                bool chunk = conditions.Count > CaseChainChunkThreshold;
                int end = chunk ? Math.Min(from + CaseChainChunkSize, conditions.Count) : conditions.Count;
                for (int i = from; i < end; i++)
                {
                    string condition = conditions[i];
                    bool alwaysMatches = bareWildcard && string.Equals(condition, "true", StringComparison.Ordinal);
                    Line(i == from ? $"if ({condition})" : alwaysMatches ? "else" : $"else if ({condition})");
                    Open();
                    emitBody(i);
                    Close();
                    if (alwaysMatches)
                    {
                        return;
                    }
                }

                if (end < conditions.Count)
                {
                    Line("else");
                    Open();
                    EmitCaseChainChunk(conditions, end, emitBody, bareWildcard);
                    Close();
                }
            }


            private const int CaseBodySplitLineThreshold = 200;

            private static bool ShouldSplitCaseBodies(List<string> bodies, int dispatchIndent)
            {
                int lines = 0;
                foreach (string body in bodies)
                {
                    foreach (char c in body)
                    {
                        if (c == '\n')
                        {
                            lines++;
                        }
                    }

                    if (lines > CaseBodySplitLineThreshold)
                    {
                        return !BodyNeedsEnclosingControlFlow(bodies, dispatchIndent);
                    }
                }

                return false;
            }

            private static bool BodyNeedsEnclosingControlFlow(List<string> bodies, int dispatchIndent)
            {
                string prefix = new(' ', (dispatchIndent + 1) * 4);
                foreach (string body in bodies)
                {
                    foreach (string line in body.Split('\n'))
                    {
                        if (line.Length <= prefix.Length || !line.StartsWith(prefix, StringComparison.Ordinal))
                        {
                            continue;
                        }

                        if (line.Length > prefix.Length && line[prefix.Length] == ' ')
                        {
                            continue;
                        }

                        string statement = line.Substring(prefix.Length);
                        if (statement == "break;" || statement == "continue;"
                            || statement.StartsWith("return", StringComparison.Ordinal)
                            || statement.StartsWith("goto", StringComparison.Ordinal)
                            || statement.Contains("yield ", StringComparison.Ordinal))
                        {
                            return true;
                        }
                    }
                }

                return false;
            }

            private string CaptureCaseBody(int indent, Action emit)
            {
                StringBuilder savedBuffer = _sb;
                int savedIndent = _indent;
                StringBuilder buffer = new();
                _sb = buffer;
                _indent = indent;
                try
                {
                    emit();
                }
                finally
                {
                    _sb = savedBuffer;
                    _indent = savedIndent;
                }

                return buffer.ToString();
            }

            private void EmitLenField(FieldDefinition field, Scope scope, bool injectImplicit)
            {
                switch (field)
                {
                    case SimpleField sf:
                        if (sf.Type.IsComplex)
                        {
                            if (_enums.TryGetValue(sf.Type.ComplexTypeName!, out EnumDefinition? enumDef))
                            {
                                Line($"bits += {DataTypeBits(enumDef.BaseType!)};");
                                return;
                            }

                            string nested = Local("ln", sf.Name);
                            Line($"if (values.TryGetValue(\"{sf.Name}\", out object? {nested}Obj) && {nested}Obj is Dictionary<string, object> {nested})");
                            Open();
                            Line($"bits += Len_{sf.Type.ComplexTypeName}({nested}{NestedArgs(sf.Type, scope, null, forDecode: true, forLen: true)}, staticCall);");
                            Close();
                            return;
                        }

                        if (DataTypeBits(sf.Type.DataType!) == 0
                            && sf.Type.DataType!.Base == "vstring"
                            && sf.Type.DataType.LengthExpression is not null)
                        {
                            Line($"bits += {AsLong(Eval(sf.Type.DataType.LengthExpression, scope, null))};");
                            return;
                        }

                        Line($"bits += {DataTypeBits(sf.Type.DataType!)};");
                        return;

                    case ConstField cf:
                        Line($"bits += {(cf.Type.IsComplex ? 0 : DataTypeBits(cf.Type.DataType!))};");
                        return;

                    case ReservedField rf:
                        Line($"bits += {DataTypeBits(rf.Type)};");
                        return;

                    case ImplicitField imf:
                        Line($"bits += {DataTypeBits(imf.Type)};");
                        if (injectImplicit && !ReferencesLengthInBytes(imf.SerializeExpression))
                        {
                            ExResult value = Eval(imf.SerializeExpression, scope, null);
                            string local = Local("limp", imf.Name);
                            Line($"long {local} = {AsLong(value)};");
                            Line($"_ = {local};");
                            scope.Declare(imf.Name, new Sym(local, Flavor.Numeric));
                        }

                        return;

                    case DiscriminatorField df:
                        if (df.Type.IsComplex && df.Type.ComplexTypeName is string discEnum && _enums.TryGetValue(discEnum, out EnumDefinition? discEnumDef))
                        {
                            Line($"bits += {DataTypeBits(discEnumDef.BaseType!)};");
                            return;
                        }

                        Line($"bits += {(df.Type.DataType is null ? 0 : DataTypeBits(df.Type.DataType))};");
                        return;

                    case ChecksumField chf:
                        Line($"bits += {DataTypeBits(chf.Type)};");
                        return;

                    case EnumField ef:
                        if (ef.Type.IsComplex && ef.Type.ComplexTypeName is string efEnum && _enums.TryGetValue(efEnum, out EnumDefinition? efEnumDef))
                        {
                            Line($"bits += {DataTypeBits(efEnumDef.BaseType!)};");
                            return;
                        }

                        Line($"bits += {(ef.Type.IsComplex ? 0 : DataTypeBits(ef.Type.DataType!))};");
                        return;

                    case VirtualField:
                    case PeekField:
                    case ValidationField:
                    case AbstractField:
                    case StateField:
                    case UnknownField:
                        return;

                    case OptionalField of:
                    {
                        string valueLocal = Local("lopt", of.Name);
                        Line($"if (values.TryGetValue(\"{of.Name}\", out object? {valueLocal}) && {valueLocal} is not null)");
                        Open();
                        long scalarBits = of.Type.IsComplex ? 0 : DataTypeBits(of.Type.DataType!);
                        bool isStringEnum = of.Type.IsComplex
                            && of.Type.ComplexTypeName is string optEnum
                            && _enums.TryGetValue(optEnum, out EnumDefinition? optEnumDef)
                            && optEnumDef.BaseType is not null
                            && optEnumDef.BaseType.Base == "string";
                        if (isStringEnum)
                        {
                            Line($"bits += {DataTypeBits(_enums[of.Type.ComplexTypeName!].BaseType!)};");
                        }
                        else if (of.Type.IsComplex && !_enums.ContainsKey(of.Type.ComplexTypeName!))
                        {
                            string dictLocal = Local("loptd", of.Name);
                            Line($"if ({valueLocal} is Dictionary<string, object> {dictLocal})");
                            Open();
                            Line($"bits += Len_{of.Type.ComplexTypeName}({dictLocal}{NestedArgs(of.Type, scope, null, forDecode: true, forLen: true)}, staticCall);");
                            Close();
                        }
                        else if (of.Type.IsComplex)
                        {
                        }
                        else if (scalarBits == 0 && of.Type.DataType!.Base == "vstring" && of.Type.DataType.LengthExpression is not null)
                        {
                            Line($"bits += {AsLong(Eval(of.Type.DataType.LengthExpression, scope, null))};");
                        }
                        else
                        {
                            Line($"bits += {scalarBits};");
                        }

                        Close();
                        Line("else");
                        Open();
                        if (!of.Type.IsComplex && TryGetNullBytesHex(of.Attributes) is not null)
                        {
                            Line($"bits += {DataTypeBits(of.Type.DataType!)};");
                        }

                        Close();
                        return;
                    }

                    case ManualField mf:
                        EmitManualLengthExpression(mf.LengthExpression, scope);
                        return;

                    case ManualArrayField maf:
                        EmitManualLengthExpression(maf.LengthExpression, scope, bytes: true);
                        return;

                    case ArrayField af:
                    {
                        string arrayLocal = Local("larr", af.Name);
                        Line($"if (values.TryGetValue(\"{af.Name}\", out object? {arrayLocal}) && {arrayLocal} is not null)");
                        Open();
                        if (af.Type.IsComplex
                            && TryResolveEnum(af.Type, out EnumDefinition lenElementEnum)
                            && lenElementEnum.BaseType is not null)
                        {
                            Line($"bits += MSpecCompiledOps.Count({arrayLocal}) * {DataTypeBits(lenElementEnum.BaseType)};");
                        }
                        else if (af.Type.IsComplex)
                        {
                            string itemLocal = Local("lel", af.Name);
                            string dictLocal = Local("lelD", af.Name);
                            bool lenNeedsLastItem = TypeNeedsLastItem(af.Type.ComplexTypeName);
                            string? lenIndex = null;
                            string? lenCount = null;
                            if (lenNeedsLastItem)
                            {
                                lenIndex = Local("lei", af.Name);
                                lenCount = Local("lec", af.Name);
                                Line($"long {lenCount} = MSpecCompiledOps.Count({arrayLocal});");
                                Line($"long {lenIndex} = 0;");
                            }

                            Line($"foreach (object? {itemLocal} in (System.Collections.IEnumerable){arrayLocal})");
                            Open();
                            Line($"if ({itemLocal} is Dictionary<string, object> {dictLocal})");
                            Open();
                            if (lenNeedsLastItem)
                            {
                                string lastItemLocal = Local("lastItem", af.Name);
                                Line($"bool {lastItemLocal} = {lenIndex} == {lenCount} - 1;");
                                scope.Push();
                                scope.Declare(LastItemName, new Sym(lastItemLocal, Flavor.Bool));
                            }

                            Line($"bits += Len_{af.Type.ComplexTypeName}({dictLocal}{NestedArgs(af.Type, scope, null, forDecode: true, forLen: true)}, staticCall);");
                            if (lenNeedsLastItem)
                            {
                                scope.Pop();
                            }

                            Close();
                            if (lenNeedsLastItem)
                            {
                                Line($"{lenIndex}++;");
                            }

                            Close();
                        }
                        else
                        {
                            Line($"bits += MSpecCompiledOps.Count({arrayLocal}) * {DataTypeBits(af.Type.DataType!)};");
                        }

                        Close();
                        return;
                    }

                    case TypeSwitchField typeSwitch:
                        EmitLenTypeSwitch(typeSwitch, scope, injectImplicit);
                        return;

                    case PaddingField pf:
                    {
                        ExResult times = Eval(pf.TimesPadding, scope, null);
                        Line($"bits += {AsLong(times)} * {DataTypeBits(pf.Type)};");
                        return;
                    }

                    default:
                        throw Unsupported($"field kind {field.GetType().Name} is not supported by the compiled length walk");
                }
            }

            private void EmitManualLengthExpression(Expression lengthExpression, Scope scope, bool bytes = false)
            {
                string? savedValue = _manualValueExpr;
                _manualValueExpr = "values";
                ExResult value = Eval(lengthExpression, scope, null);
                _manualValueExpr = savedValue;

                Line(bytes
                    ? $"bits += {AsLong(value)} * 8;"
                    : $"bits += {AsLong(value)};");
            }

            private string ArrayBytesCall(string elementType, string valueCode)
            {
                string key = elementType.Length == 0 ? "Scalar" : elementType;
                if (!_emittedArrayBytes.Contains(key))
                {
                    _emittedArrayBytes.Add(key);
                }

                return $"ArrayBytes_{key}({valueCode}, staticCall)";
            }

            private void EmitArrayBytesMethod(string key)
            {
                string elementType = key == "Scalar" ? string.Empty : key;
                Line($"private static long ArrayBytes_{key}(object? value, Func<string, object?[], object?>? staticCall)");
                Open();
                Line("if (value is null)");
                Open();
                Line("return 0L;");
                Close();
                Line(string.Empty);
                Line("if (value is byte[] bytes)");
                Open();
                Line("return bytes.Length;");
                Close();
                Line(string.Empty);
                Line("if (value is string)");
                Open();
                Line("return 0L;");
                Close();
                Line(string.Empty);
                Line("if (value is System.Collections.IEnumerable enumerable)");
                Open();
                Line("long total = 0;");
                Line("foreach (object? item in enumerable)");
                Open();
                Line("if (item is byte[] itemBytes)");
                Open();
                Line("total += itemBytes.Length;");
                Close();
                if (elementType.Length > 0)
                {
                    Line($"else if (item is Dictionary<string, object> itemDict)");
                    Open();
                    Line($"total += MSpecCompiledOps.ToBytes(Len_{elementType}(itemDict{LenArgsFor(elementType)}, staticCall));");
                    Close();
                }

                Line("else");
                Open();
                Line("total += 1L;");
                Close();
                Close();
                Line("return total;");
                Close();
                Line(string.Empty);
                Line("return 0L;");
                Close();
            }

            private string? EnsureEnumProperty(EnumDefinition enumDef, string member)
            {
                int column = enumDef.Parameters.FindIndex(p => p.Name == member);
                if (column < 0)
                {
                    return null;
                }

                string method = "EnumProp_" + enumDef.Name + "_" + Sanitize(member);
                if (_emittedEnumProperties.Add(method))
                {
                    _pendingEnumProperties.Add((method, enumDef, column));
                }

                return method;
            }

            private void EmitEnumPropertyMethod(string method, EnumDefinition enumDef, int column)
            {
                Line($"private static object? {method}(object? enumValue)");
                Open();
                Line("switch (MSpecCompiledOps.AsString(enumValue))");
                Open();
                HashSet<string> emittedMembers = new(StringComparer.Ordinal);
                foreach (EnumValue value in enumDef.Values)
                {
                    if (value.ConstantValueExpressions.Count <= column || !emittedMembers.Add(value.Name))
                    {
                        continue;
                    }

                    ExResult? constant = TryEvalConst(value.ConstantValueExpressions[column]);
                    if (constant is null)
                    {
                        throw Unsupported($"enum '{enumDef.Name}' member '{value.Name}' column constant is not a compile-time constant");
                    }

                    Line($"case \"{value.Name}\": return {AsObject(constant)};");
                }

                Line("default: return null;");
                Close();
                Close();
            }

            private string EnsureEnumColumnDecoder(EnumDefinition enumDef, int column)
            {
                string method = "EnumCol_" + enumDef.Name + "_" + Sanitize(enumDef.Parameters[column].Name);
                if (_emittedEnumColumnDecoders.Add(method))
                {
                    _pendingEnumColumnDecoders.Add((method, enumDef, column));
                }

                return method;
            }

            private void EmitEnumColumnDecoderMethod(string method, EnumDefinition enumDef, int column)
            {
                string columnName = enumDef.Parameters[column].Name;
                Line($"/// <summary>语料枚举 <c>{enumDef.Name}</c> 的 <c>{columnName}</c> 列：线上值 → 成员名（未命中 null）。</summary>");
                Line($"private static string? {method}(object? wire)");
                Open();
                Line("switch (MSpecExpressionEvaluator.ToLong(wire))");
                Open();
                HashSet<string> emittedColumnValues = new(StringComparer.Ordinal);
                foreach (EnumValue value in enumDef.Values)
                {
                    if (value.ConstantValueExpressions.Count <= column)
                    {
                        continue;
                    }

                    ExResult? constant = TryEvalConst(value.ConstantValueExpressions[column]);
                    if (constant is null)
                    {
                        throw Unsupported(
                            $"enum '{enumDef.Name}' member '{value.Name}' column '{columnName}' constant is not a compile-time constant");
                    }

                    if (constant.Flavor == Flavor.String)
                    {
                        throw Unsupported(
                            $"enum '{enumDef.Name}' column '{columnName}' (member '{value.Name}') is text; "
                            + "a column used as the wire value must be numeric");
                    }

                    string label = NumericEnumConst(constant);
                    if (!emittedColumnValues.Add(label))
                    {
                        continue;
                    }

                    Line($"case {label}: return \"{Escape(value.Name)}\";");
                }

                Line("default: return null;");
                Close();
                Close();
            }

            private void EmitEnumMethod(EnumDefinition def)
            {
                Line($"/// <summary>语料枚举 <c>{def.Name}</c> 的线上值 → 成员名（未命中返回原始值，与引擎同）。</summary>");
                Line($"private static object? Enum_{def.Name}(object? wire)");
                Open();
                Line("switch (MSpecExpressionEvaluator.ToLong(wire))");
                Open();
                HashSet<string> emittedWireValues = new(StringComparer.Ordinal);
                foreach (EnumValue value in def.Values)
                {
                    ExResult? raw = value.ValueExpression is null ? null : TryEvalConst(value.ValueExpression);
                    if (raw is null)
                    {
                        throw Unsupported($"enum '{def.Name}' member '{value.Name}' value is not a compile-time constant");
                    }

                    if (!emittedWireValues.Add(NumericEnumConst(raw)))
                    {
                        continue;
                    }

                    Line($"case {NumericEnumConst(raw)}: return \"{value.Name}\";");
                }

                Line("default: return wire;");
                Close();
                Close();
            }

            private void EmitProbeTable()
            {
                if (!_request.EmitFrameProbes)
                {
                    Line("private static readonly Dictionary<string, MSpecCompiledFrameProbe> _probes = new(StringComparer.Ordinal);");
                    return;
                }

                List<string> probeNames = new();
                foreach (ComplexTypeDefinition def in _file.Types)
                {
                    if (def is EnumDefinition)
                    {
                        continue;
                    }

                    bool isProbe = HasFrameLengthField(FieldsOf(def));
                    if (!isProbe)
                    {
                        continue;
                    }

                    int mark = _sb.Length;
                    int indentMark = _indent;
                    bool previousProbeMode = _probeMode;
                    int byteOrderDepth = _currentByteOrderFrames.Count;
                    _probeMode = true;
                    try
                    {
                        EmitProbeMethod(def);
                        probeNames.Add(def.Name);
                    }
                    catch (NotSupportedException ex)
                    {
                        _sb.Length = mark;
                        _indent = indentMark;
                        _notes.Add($"frame probe '{def.Name}' skipped: {ex.Message}");
                    }
                    finally
                    {
                        _probeMode = previousProbeMode;
                        while (_currentByteOrderFrames.Count > byteOrderDepth)
                        {
                            _currentByteOrderFrames.RemoveAt(_currentByteOrderFrames.Count - 1);
                        }
                    }
                }

                Line("private static readonly Dictionary<string, MSpecCompiledFrameProbe> _probes = new(StringComparer.Ordinal)");
                Open();
                foreach (string name in probeNames)
                {
                    Line($"[\"{name}\"] = Probe_{name},");
                }

                Close(";");
            }

            private static bool HasFrameLengthField(List<FieldDefinition> fields)
            {
                foreach (FieldDefinition field in fields)
                {
                    if (field is VirtualField vf && vf.Name == "totalFrameLength")
                    {
                        return true;
                    }

                    if (field is TypeSwitchField typeSwitch)
                    {
                        foreach (TypeSwitchCase caseStmt in typeSwitch.Cases)
                        {
                            if (HasFrameLengthField(caseStmt.Fields))
                            {
                                return true;
                            }
                        }
                    }
                }

                return false;
            }

            private void EmitProbeMethod(ComplexTypeDefinition def)
            {
                Line($"/// <summary>成帧探针：<c>{def.Name}</c> 的 <c>totalFrameLength</c>，三态直读（零分配）。</summary>");
                Line($"private static int Probe_{def.Name}(ReadOnlySpan<byte> buffer, int availableBytes, MSpecCompiledTerminator? terminator, Dictionary<string, object>? parameters, MSpecCompiledProbeStaticCall? staticCall, Transport.MSpec.Runtime.ByteOrder? rootByteOrder, MSpecCompiledTerminatorByte? terminatorByte, MSpecCompiledTerminatorByteLookahead? terminatorByteLookahead)");
                Open();
                Line("try");
                Open();
                Line("MSpecCompiledReader r = new(buffer.Slice(0, availableBytes));");
                EmitEntryByteOrder("r", def);
                Line("int typeStart = r.Position;");
                Line("r.SetTypeStart(typeStart);");
                Scope scope = new Scope();
                List<FieldDefinition> fields = FieldsOf(def);
                PushByteOrderFrame(def);

                EmitParameterExtraction(ParametersOf(def), "parameters");

                long neededBits = 0;
                long verifiedBits = 0;
                bool trackable = true;
                bool terminated = EmitProbeFields(fields, scope, ref neededBits, ref verifiedBits, ref trackable, "typeStart");

                if (!terminated)
                {
                    Sym? total = scope.Lookup("totalFrameLength");
                    if (total is null)
                    {
                        throw Unsupported("type declares no totalFrameLength virtual field");
                    }

                    Line($"long total = {AsLong(new ExResult(total.Code, total.Flavor, total.TypeName))};");
                    Line($"return total > 0 && total <= int.MaxValue ? (int)total : {FrameFramingDesynchronized};");
                }

                _currentByteOrderFrames.RemoveAt(_currentByteOrderFrames.Count - 1);
                Close();
                Line("catch (MSpecBufferUnderrunException)");
                Open();
                Line($"return {FrameFramingNeedMoreData};");
                Close();
                Line("catch (NotSupportedException)");
                Open();
                Line($"return {FrameFramingDesynchronized};");
                Close();
                Line("catch (FormatException)");
                Open();
                Line($"return {FrameFramingDesynchronized};");
                Close();
                Line("catch (InvalidOperationException)");
                Open();
                Line($"return {FrameFramingDesynchronized};");
                Close();
                Close();
            }

            private bool EmitProbeFields(List<FieldDefinition> fields, Scope scope, ref long neededBits, ref long verifiedBits, ref bool trackable, string? typeStartVar)
            {
                bool terminated = false;
                for (int i = 0; i < fields.Count; i++)
                {
                    FieldDefinition field = fields[i];
                    long hoistBits = trackable ? HoistableProbeBits(fields, i, neededBits) : 0;
                    if (trackable && field is ReservedField && hoistBits > 0)
                    {
                        int runLength = ReservedRunLength(fields, i, fields.Count);
                        long runBits = ReservedRunBits(fields, i, runLength);
                        if (runLength > 1 && hoistBits >= neededBits + runBits)
                        {
                            if (neededBits + runBits > verifiedBits)
                            {
                                Line($"if ((long)availableBytes * 8 < {hoistBits})");
                                Open();
                                Line($"return {FrameFramingNeedMoreData};");
                                Close();
                                verifiedBits = hoistBits;
                            }

                            Line($"r.Skip({runBits / 8});");
                            neededBits += runBits;
                            i += runLength - 1;
                            continue;
                        }
                    }

                    bool keepByteWindow = field is ArrayField windowProbeArray
                        && CanUseProbeByteWindow(windowProbeArray, fields, i + 1);
                    bool arrayValueUnused = field is ArrayField unusedProbeArray
                        && (!RemainingFieldsMention(fields, i + 1, unusedProbeArray.Name) || keepByteWindow);
                    bool previousSegmentReferenced = _probeSegmentValueReferenced;
                    _probeSegmentValueReferenced = field is SimpleField segmentField
                        && MSpecFramePlane.HasAttribute(segmentField.Attributes, MSpecFramePlane.StuffAttributeName)
                        && (ProbeReferencesSegmentBytes(fields, i + 1, segmentField.Name)
                            || ProbeReferencesSegmentBytes(fields, i + 1, SegmentBytesSuffix(segmentField.Name)));
                    try
                    {
                        terminated |= EmitProbeField(field, scope, ref neededBits, ref verifiedBits, ref trackable, typeStartVar, hoistBits, arrayValueUnused, keepByteWindow);
                    }
                    finally
                    {
                        _probeSegmentValueReferenced = previousSegmentReferenced;
                    }
                }

                return terminated;
            }

            private long HoistableProbeBits(List<FieldDefinition> fields, int start, long neededBefore)
            {
                if (!IsMergeableProbeField(fields[start]))
                {
                    return 0;
                }

                long acc = neededBefore;
                for (int i = start; i < fields.Count; i++)
                {
                    if (!IsMergeableProbeField(fields[i]))
                    {
                        break;
                    }

                    long bits = ProbeFieldBits(fields[i]);
                    if (bits <= 0)
                    {
                        break;
                    }

                    acc += bits;
                }

                return acc;
            }

            private bool IsMergeableProbeField(FieldDefinition field) => field switch
            {
                SimpleField => true,
                ReservedField => true,
                DiscriminatorField => true,
                EnumField => true,
                _ => false
            };

            private int ReservedRunLength(List<FieldDefinition> fields, int start, int limit)
            {
                int length = 0;
                for (int i = start; i < limit; i++)
                {
                    if (fields[i] is not ReservedField)
                    {
                        break;
                    }

                    long bits = ProbeFieldBits(fields[i]);
                    if (bits <= 0 || bits % 8 != 0)
                    {
                        break;
                    }

                    length++;
                }

                return length;
            }

            private long ReservedRunBits(List<FieldDefinition> fields, int start, int length)
            {
                long bits = 0;
                for (int i = start; i < start + length; i++)
                {
                    bits += ProbeFieldBits(fields[i]);
                }

                return bits;
            }

            private bool EmitProbeField(FieldDefinition field, Scope scope, ref long neededBits, ref long verifiedBits, ref bool trackable, string? typeStartVar, long hoistBits, bool arrayValueUnused, bool keepByteWindow)
            {
                if (field is TypeSwitchField typeSwitch)
                {
                    return EmitProbeTypeSwitch(typeSwitch, scope, ref neededBits, ref verifiedBits, ref trackable, typeStartVar);
                }

                if (field is ManualArrayField manualArray)
                {
                    EmitProbeManualArrayTerminated(manualArray, scope, typeStartVar);
                    trackable = false;
                    return false;
                }

                if (field is ArrayField { LoopType: var loopType } terminatedArray
                    && loopType.Equals("terminated", StringComparison.OrdinalIgnoreCase))
                {
                    EmitProbeTerminatedArray(terminatedArray, scope, typeStartVar);
                    trackable = false;
                    return false;
                }

                if (field is ArrayField countedArray)
                {
                    bool previousStaticCallScope = _probeStaticCallScope;
                    _probeStaticCallScope = true;
                    try
                    {
                        long elementWidth = TypeBits(countedArray.Type);
                        bool canSkip = arrayValueUnused
                            && countedArray.LoopType.Equals("count", StringComparison.OrdinalIgnoreCase)
                            && !countedArray.Type.IsComplex
                            && elementWidth > 0
                            && elementWidth % 8 == 0;
                        if (canSkip)
                        {
                            EmitProbeSkipCountedArray(countedArray, scope, (int)(elementWidth / 8), keepByteWindow);
                        }
                        else
                        {
                            EmitDecodeArrayField(countedArray, scope, "probeUnused", capture: false, declareIntoScope: true);
                        }
                    }
                    finally
                    {
                        _probeStaticCallScope = previousStaticCallScope;
                    }

                    trackable = false;
                    return false;
                }

                switch (field)
                {
                    case SimpleField:
                    case ConstField:
                    case ImplicitField:
                    case VirtualField:
                    case DiscriminatorField:
                    case ReservedField:
                    case EnumField:
                    case PaddingField:
                    case ChecksumField:
                    {
                        long bits = ProbeFieldBits(field);
                        if (bits < 0)
                        {
                            trackable = false;
                        }

                        if (trackable && bits > 0)
                        {
                            neededBits += bits;
                            if (neededBits > verifiedBits)
                            {
                                long gate = hoistBits > neededBits ? hoistBits : neededBits;
                                Line($"if ((long)availableBytes * 8 < {gate})");
                                Open();
                                Line($"return {FrameFramingNeedMoreData};");
                                Close();
                                verifiedBits = gate;
                            }
                        }

                        if (field is ReservedField reservedField)
                        {
                            long reservedBits = ProbeFieldBits(reservedField);
                            if (reservedBits > 0 && reservedBits % 8 == 0)
                            {
                                Line($"r.Skip({reservedBits / 8});");
                                return false;
                            }
                        }

                        if (field is ConstField constField
                            && TryAsciiConstLiteral(constField, out string constLiteral, out int constBytes))
                        {
                            Line($"if (!MSpecCompiledOps.MatchesAsciiLiteral(r.ReadBytesSpan({constBytes}), {constLiteral}))");
                            Open();
                            Line($"return {FrameFramingDesynchronized};");
                            Close();
                            Declare(scope, constField, new Sym(constLiteral, Flavor.String), true);
                            return false;
                        }

                        EmitDecodeField(field, scope, "probeUnused", insideCase: false, capture: false);

                        return false;
                    }

                    default:
                        throw Unsupported(
                            $"type contains a {field.GetType().Name} field; the compiled frame probe does not cover it");
                }
            }

            private bool EmitProbeTypeSwitch(TypeSwitchField typeSwitch, Scope scope, ref long neededBits, ref long verifiedBits, ref bool trackable, string? typeStartVar)
            {
                List<TypeSwitchCase> cases = new();
                List<string> conditions = new();
                bool anyWildcard = false;
                foreach (TypeSwitchCase caseStmt in typeSwitch.Cases)
                {
                    if (caseStmt.DiscriminatorValues.Count > typeSwitch.Discriminators.Count)
                    {
                        continue;
                    }

                    string condition = BuildCaseCondition(caseStmt, typeSwitch, scope, "r");
                    cases.Add(caseStmt);
                    conditions.Add(condition);
                    anyWildcard |= condition == "true";
                }

                if (cases.Count == 0)
                {
                    throw Unsupported("typeSwitch has no usable case in the compiled frame probe");
                }

                long baseNeededBits = neededBits;
                long baseVerifiedBits = verifiedBits;
                bool baseTrackable = trackable;
                EmitCaseChain(conditions, index => EmitProbeCaseBody(cases[index], scope, baseNeededBits, baseVerifiedBits, baseTrackable, typeStartVar), bareWildcard: true);

                if (!anyWildcard)
                {
                    Line($"return {FrameFramingDesynchronized};");
                }

                return true;
            }

            private void EmitProbeCaseBody(TypeSwitchCase caseStmt, Scope scope, long neededBits, long verifiedBits, bool trackable, string? typeStartVar)
            {
                scope.Push();
                long caseBits = neededBits;
                long caseVerified = verifiedBits;
                bool caseTrackable = trackable;
                bool terminated = EmitProbeFields(caseStmt.Fields, scope, ref caseBits, ref caseVerified, ref caseTrackable, typeStartVar);
                if (!terminated)
                {
                    Sym? total = scope.Lookup("totalFrameLength");
                    if (total is null)
                    {
                        Line($"return {FrameFramingDesynchronized};");
                    }
                    else
                    {
                        Line($"long total = {AsLong(new ExResult(total.Code, total.Flavor, total.TypeName))};");
                        Line($"return total > 0 && total <= int.MaxValue ? (int)total : {FrameFramingDesynchronized};");
                    }
                }

                scope.Pop();
            }

            private void EmitProbeTerminatedArray(ArrayField arrayField, Scope scope, string? typeStartVar)
            {
                if (arrayField.Type.IsComplex)
                {
                    throw Unsupported(
                        $"array '{arrayField.Name}': terminated arrays of complex elements are not supported by the compiled frame probe");
                }

                (string predicate, List<string> arguments) = ResolveProbeTerminator(arrayField.LoopExpression, arrayField.Name, scope);
                string argsName = "termArgs_" + Sanitize(arrayField.Name);

                Line("if (terminator is null)");
                Open();
                Line($"throw new NotSupportedException(\"terminated array '{arrayField.Name}' requires a compiled terminator handler\");");
                Close();

                if (arguments.Count > 0)
                {
                    Line($"Span<long> {argsName} = stackalloc long[{arguments.Count}];");
                }

                string? termRuleName = null;
                if (arguments.Count == 0)
                {
                    termRuleName = "termRule_" + Sanitize(arrayField.Name);
                    string aheadName = "termAhead_" + Sanitize(arrayField.Name);
                    string lookaheadName = "termLookahead_" + Sanitize(arrayField.Name);
                    Line($"int {termRuleName} = terminatorByte is null ? -1 : terminatorByte(\"{Escape(predicate)}\");");
                    Line($"int {aheadName} = 0;");
                    Line("if (terminatorByteLookahead is not null)");
                    Open();
                    Line($"int {lookaheadName} = terminatorByteLookahead(\"{Escape(predicate)}\");");
                    Line($"if ({lookaheadName} >= 0)");
                    Open();
                    Line($"{termRuleName} = {lookaheadName};");
                    Line($"{aheadName} = 1;");
                    Close();
                    Close();
                }

                string typeStartExpr = typeStartVar ?? "0";
                string argsExpr = arguments.Count > 0 ? ", " + argsName : ", default";
                string countName = "termCount_" + Sanitize(arrayField.Name);
                Line($"long {countName} = 0;");
                Line("int guard = 0;");
                Line("while (true)");
                Open();
                for (int i = 0; i < arguments.Count; i++)
                {
                    Line($"{argsName}[{i}] = {arguments[i]};");
                }

                if (termRuleName is not null)
                {
                    string aheadName = "termAhead_" + Sanitize(arrayField.Name);
                    Line($"if ({termRuleName} >= 0)");
                    Open();
                    Line($"if ((uint)(r.Position + {aheadName}) < (uint)r.Buffer.Length && r.Buffer[r.Position] == (byte){termRuleName})");
                    Open();
                    Line("break;");
                    Close();
                    Close();
                    Line($"else if (terminator(\"{predicate}\", r.Buffer, r.Position, {typeStartExpr}{argsExpr}))");
                    Open();
                    Line("break;");
                    Close();
                }
                else
                {
                    Line($"if (terminator(\"{predicate}\", r.Buffer, r.Position, {typeStartExpr}{argsExpr}))");
                    Open();
                    Line("break;");
                    Close();
                }
                Line("if (++guard > 100000)");
                Open();
                Line($"throw new InvalidOperationException(\"terminated array '{arrayField.Name}' did not terminate after 100000 elements\");");
                Close();
                Line("int beforePos = r.Position;");
                Line($"{ReadCall(arrayField.Type.DataType!, scope, "r")};");
                Line("if (r.Position <= beforePos)");
                Open();
                Line($"throw new InvalidOperationException(\"terminated array '{arrayField.Name}' element read consumed no bytes\");");
                Close();
                Line($"{countName}++;");
                Close();

                scope.Declare(arrayField.Name, new Sym($"MSpecCompiledOps.CountProxyOf({countName})", Flavor.Object));
            }

            private (string Predicate, List<string> Arguments) ResolveProbeTerminator(Expression loopExpression, string fieldName, Scope scope) =>
                ResolveProbeSpanCall(loopExpression, fieldName, "terminated 谓词", scope);

            private (string Name, List<string> Arguments) ResolveProbeSpanCall(Expression expression, string fieldName, string what, Scope scope)
            {
                if (expression is not FunctionCallExpression call
                    || !call.Name.Equals("STATIC_CALL", StringComparison.Ordinal)
                    || call.Arguments.Count < 2
                    || call.Arguments[1] is not IdentifierExpression { Name: "readBuffer" })
                {
                    throw Unsupported(
                        $"{what} of '{fieldName}' must be STATIC_CALL(name, readBuffer, …) for the compiled probe");
                }

                if (call.Arguments[0] is not LiteralExpression { Kind: LiteralKind.String, Value: string name })
                {
                    throw Unsupported($"{what} of '{fieldName}': function name must be a string literal");
                }

                List<string> arguments = new();
                for (int i = 2; i < call.Arguments.Count; i++)
                {
                    arguments.Add(AsLong(Eval(call.Arguments[i], scope, "r")));
                }

                return (name, arguments);
            }

            private void EmitProbeManualArrayTerminated(ManualArrayField manualArray, Scope scope, string? typeStartVar)
            {
                if (!manualArray.LoopType.Equals("terminated", StringComparison.OrdinalIgnoreCase))
                {
                    throw Unsupported(
                        $"manualArray '{manualArray.Name}' with loop '{manualArray.LoopType}' is not covered by the compiled frame probe "
                        + "(only 'terminated' has a span equivalent)");
                }

                (string predicate, List<string> predicateArgs) =
                    ResolveProbeSpanCall(manualArray.LoopExpression, manualArray.Name, "terminated 谓词", scope);
                (string elementRead, List<string> elementArgs) =
                    ResolveProbeSpanCall(manualArray.ParseExpression, manualArray.Name, "manualArray 元素读", scope);

                Line("if (terminator is null)");
                Open();
                Line($"throw new NotSupportedException(\"manualArray '{Escape(manualArray.Name)}' requires a compiled terminator handler\");");
                Close();
                Line("if (staticCall is null)");
                Open();
                Line($"throw new NotSupportedException(\"manualArray '{Escape(manualArray.Name)}' requires a compiled probe static-call handler for '{Escape(elementRead)}'\");");
                Close();

                string typeStartExpr = typeStartVar ?? "typeStart";
                string predicateArgsName = "maTermArgs_" + Sanitize(manualArray.Name);
                string elementArgsName = "maReadArgs_" + Sanitize(manualArray.Name);
                if (predicateArgs.Count > 0)
                {
                    Line($"Span<long> {predicateArgsName} = stackalloc long[{predicateArgs.Count}];");
                }

                if (elementArgs.Count > 0)
                {
                    Line($"Span<long> {elementArgsName} = stackalloc long[{elementArgs.Count}];");
                }

                string predicateArgsExpr = predicateArgs.Count > 0 ? ", " + predicateArgsName : ", default";
                string elementArgsExpr = elementArgs.Count > 0 ? ", " + elementArgsName : ", default";
                string countName = "maCount_" + Sanitize(manualArray.Name);
                string guardName = "maGuard_" + Sanitize(manualArray.Name);

                string? termRuleName = null;
                if (predicateArgs.Count == 0)
                {
                    termRuleName = "maTermRule_" + Sanitize(manualArray.Name);
                    string aheadName = "maTermAhead_" + Sanitize(manualArray.Name);
                    string lookaheadName = "maTermLookahead_" + Sanitize(manualArray.Name);
                    Line($"int {termRuleName} = terminatorByte is null ? -1 : terminatorByte(\"{Escape(predicate)}\");");
                    Line($"int {aheadName} = 0;");
                    Line("if (terminatorByteLookahead is not null)");
                    Open();
                    Line($"int {lookaheadName} = terminatorByteLookahead(\"{Escape(predicate)}\");");
                    Line($"if ({lookaheadName} >= 0)");
                    Open();
                    Line($"{termRuleName} = {lookaheadName};");
                    Line($"{aheadName} = 1;");
                    Close();
                    Close();
                }

                Line($"long {countName} = 0;");
                Line($"int {guardName} = 0;");
                Line("while (true)");
                Open();
                for (int i = 0; i < predicateArgs.Count; i++)
                {
                    Line($"{predicateArgsName}[{i}] = {predicateArgs[i]};");
                }

                if (termRuleName is not null)
                {
                    string aheadName = "maTermAhead_" + Sanitize(manualArray.Name);
                    Line($"if ({termRuleName} >= 0)");
                    Open();
                    Line($"if ((uint)(r.Position + {aheadName}) < (uint)r.Buffer.Length && r.Buffer[r.Position] == (byte){termRuleName})");
                    Open();
                    Line("break;");
                    Close();
                    Close();
                    Line($"else if (terminator(\"{Escape(predicate)}\", r.Buffer, r.Position, {typeStartExpr}{predicateArgsExpr}))");
                    Open();
                    Line("break;");
                    Close();
                }
                else
                {
                    Line($"if (terminator(\"{Escape(predicate)}\", r.Buffer, r.Position, {typeStartExpr}{predicateArgsExpr}))");
                    Open();
                    Line("break;");
                    Close();
                }
                for (int i = 0; i < elementArgs.Count; i++)
                {
                    Line($"{elementArgsName}[{i}] = {elementArgs[i]};");
                }

                Line($"long next = MSpecCompiledOps.ProbeStaticCall(staticCall, \"{Escape(elementRead)}\", r.Buffer, r.Position, {typeStartExpr}{elementArgsExpr});");
                Line("if (next <= r.Position)");
                Open();
                Line($"throw new InvalidOperationException(\"manualArray '{Escape(manualArray.Name)}' element read consumed no bytes\");");
                Close();
                Line("if (next > r.Buffer.Length)");
                Open();
                Line("throw new MSpecBufferUnderrunException(r.Buffer.Length);");
                Close();
                Line("r.Seek((int)next);");
                Line($"if (++{guardName} > 100000)");
                Open();
                Line($"throw new InvalidOperationException(\"manualArray '{Escape(manualArray.Name)}' did not terminate after 100000 elements\");");
                Close();
                Line($"{countName}++;");
                Close();

                scope.Declare(manualArray.Name, new Sym($"MSpecCompiledOps.CountProxyOf({countName})", Flavor.Object));
            }

            private ExResult EmitProbeStaticCall(FunctionCallExpression call, Scope scope, string? readerName)
            {
                if (call.Arguments[0] is not LiteralExpression { Kind: LiteralKind.String, Value: string name })
                {
                    throw Unsupported("probe STATIC_CALL name must be a string literal");
                }

                if (readerName is null)
                {
                    throw Unsupported($"probe STATIC_CALL '{name}' needs a read cursor");
                }

                if (call.Arguments.Count == 2
                    && call.Arguments[1] is IdentifierExpression windowId
                    && scope.Lookup(windowId.Name) is { Window: { } window })
                {
                    string windowCount = Local("wl", windowId.Name);
                    string windowSpan = Local("wd", windowId.Name);
                    string windowIndex = Local("wi", windowId.Name);
                    Line($"int {windowCount} = (int){window.CountCode};");
                    Line($"Span<long> {windowSpan} = stackalloc long[{windowCount}];");
                    Line($"for (int {windowIndex} = 0; {windowIndex} < {windowCount}; {windowIndex}++)");
                    Open();
                    Line($"{windowSpan}[{windowIndex}] = r.Buffer[{window.StartCode} + {windowIndex}];");
                    Close();
                    return new ExResult(
                        $"MSpecCompiledOps.ProbeStaticCall(staticCall, \"{name}\", r.Buffer, r.Position, typeStart, {windowSpan})",
                        Flavor.Numeric);
                }

                List<string> arguments = new();
                bool sawReadBuffer = false;
                for (int i = 1; i < call.Arguments.Count; i++)
                {
                    if (call.Arguments[i] is IdentifierExpression { Name: "readBuffer" })
                    {
                        if (sawReadBuffer)
                        {
                            throw Unsupported($"probe STATIC_CALL '{name}' passes 'readBuffer' more than once");
                        }

                        sawReadBuffer = true;
                        continue;
                    }

                    arguments.Add(AsLong(Eval(call.Arguments[i], scope, readerName)));
                }

                if (!sawReadBuffer)
                {
                    throw Unsupported(
                        $"probe STATIC_CALL '{name}' must take 'readBuffer' as one of its arguments " +
                        "(only the span-window form has a compiled probe equivalent)");
                }

                string argsExpr = arguments.Count > 0
                    ? "stackalloc long[] { " + string.Join(", ", arguments) + " }"
                    : "default(ReadOnlySpan<long>)";

                return new ExResult(
                    $"MSpecCompiledOps.ProbeStaticCall(staticCall, \"{name}\", r.Buffer, r.Position, typeStart, {argsExpr})",
                    Flavor.Numeric);
            }

            private void EmitProbeSkipCountedArray(ArrayField arrayField, Scope scope, int elementBytes, bool keepByteWindow)
            {
                ExResult countExpr = Eval(arrayField.LoopExpression, scope, "r");
                string countLocal = Local("n", arrayField.Name);
                Line($"long {countLocal} = {AsLong(countExpr)};");
                Line($"if ({countLocal} > r.Remaining)");
                Open();
                Line("throw new MSpecBufferUnderrunException(r.Position);");
                Close();
                string? startLocal = null;
                if (keepByteWindow)
                {
                    startLocal = Local("w", arrayField.Name);
                    Line($"int {startLocal} = r.Position;");
                }

                Line($"if ({countLocal} > 0)");
                Open();
                Line($"r.Skip((int)({countLocal} * {elementBytes}));");
                Close();
                scope.Declare(
                    arrayField.Name,
                    new Sym(
                        $"MSpecCompiledOps.CountProxyOf({countLocal})",
                        Flavor.Object,
                        window: startLocal is null ? null : new ByteWindow(startLocal, countLocal)));
            }

            private bool ProbeReferencesSegmentBytes(List<FieldDefinition> fields, int start, string name)
            {
                for (int i = start; i < fields.Count; i++)
                {
                    if (fields[i] is ChecksumField checksum && !IsChecksumVerifiedAtGenerationTime(checksum))
                    {
                        continue;
                    }

                    if (ProbeFieldMentions(fields[i], name))
                    {
                        return true;
                    }
                }

                return false;
            }

            private bool RemainingFieldsMention(List<FieldDefinition> fields, int start, string name)
            {
                for (int i = start; i < fields.Count; i++)
                {
                    if (ProbeFieldMentions(fields[i], name))
                    {
                        return true;
                    }
                }

                return false;
            }

            private bool ProbeFieldMentions(FieldDefinition field, string name) => field switch
            {
                SimpleField or ReservedField or DiscriminatorField or EnumField => false,
                ConstField cf => ProbeExpressionMentions(cf.Expected, name),
                ArrayField af => af.Type.IsComplex || ProbeExpressionMentions(af.LoopExpression, name),
                VirtualField vf => vf.ValueExpression is null || ProbeExpressionMentions(vf.ValueExpression, name),
                ImplicitField imf => ProbeExpressionMentions(imf.SerializeExpression, name),
                OptionalField opt => opt.Condition is null || ProbeExpressionMentions(opt.Condition, name),
                ChecksumField cf => ProbeExpressionMentions(cf.ChecksumExpression, name),
                ValidationField vf => ProbeExpressionMentions(vf.ValidationExpression, name),
                PaddingField pf => ProbeExpressionMentions(pf.PaddingValue, name)
                    || ProbeExpressionMentions(pf.TimesPadding, name),
                TypeSwitchField ts => ts.Cases.Exists(c => RemainingFieldsMention(c.Fields, 0, name)),
                _ => true
            };

            private static bool ProbeExpressionMentions(Expression expression, string name) => expression switch
            {
                IdentifierExpression id => id.Name == name,
                LiteralExpression => false,
                BinaryExpression bin => ProbeExpressionMentions(bin.Left, name) || ProbeExpressionMentions(bin.Right, name),
                UnaryExpression un => ProbeExpressionMentions(un.Operand, name),
                ConditionalExpression cond => ProbeExpressionMentions(cond.Condition, name)
                    || ProbeExpressionMentions(cond.TrueExpression, name)
                    || ProbeExpressionMentions(cond.FalseExpression, name),
                GroupedExpression grp => ProbeExpressionMentions(grp.Inner, name),
                StringWrappedExpression sw => ProbeExpressionMentions(sw.Inner, name),
                CastExpression cast => ProbeExpressionMentions(cast.Target, name),
                FieldAccessExpression fa => ProbeExpressionMentions(fa.Target, name),
                ArrayIndexExpression ai => ProbeExpressionMentions(ai.Target, name) || ProbeExpressionMentions(ai.Index, name),
                MemberCallExpression mc => ProbeExpressionMentions(mc.Target, name) || mc.Arguments.Exists(a => ProbeExpressionMentions(a, name)),
                FunctionCallExpression fc => fc.Arguments.Exists(a => ProbeExpressionMentions(a, name)),
                _ => true
            };

            private bool CanUseProbeByteWindow(ArrayField arrayField, List<FieldDefinition> fields, int start)
            {
                if (arrayField.Type.IsComplex
                    || !arrayField.LoopType.Equals("count", StringComparison.OrdinalIgnoreCase)
                    || TypeBits(arrayField.Type) != 8)
                {
                    return false;
                }

                return RemainingFieldsOnlyAsByteWindowArgument(fields, start, arrayField.Name);
            }

            private bool RemainingFieldsOnlyAsByteWindowArgument(List<FieldDefinition> fields, int start, string name)
            {
                bool mentioned = false;
                for (int i = start; i < fields.Count; i++)
                {
                    foreach (Expression expression in ProbeFieldExpressions(fields[i]))
                    {
                        if (!ProbeExpressionMentions(expression, name))
                        {
                            continue;
                        }

                        mentioned = true;
                        if (HasNonWindowMention(expression, name))
                        {
                            return false;
                        }
                    }
                }

                return mentioned;
            }

            private static IEnumerable<Expression> ProbeFieldExpressions(FieldDefinition field)
            {
                switch (field)
                {
                    case ConstField cf:
                        yield return cf.Expected;
                        break;

                    case ArrayField af:
                        yield return af.LoopExpression;
                        break;

                    case VirtualField vf when vf.ValueExpression is not null:
                        yield return vf.ValueExpression;
                        break;

                    case ImplicitField imf:
                        yield return imf.SerializeExpression;
                        break;

                    case OptionalField opt when opt.Condition is not null:
                        yield return opt.Condition;
                        break;

                    case ChecksumField chk:
                        yield return chk.ChecksumExpression;
                        break;

                    case ValidationField val:
                        yield return val.ValidationExpression;
                        break;

                    case PaddingField pad:
                        yield return pad.PaddingValue;
                        yield return pad.TimesPadding;
                        break;

                    case TypeSwitchField tsw:
                        foreach (TypeSwitchCase tswCase in tsw.Cases)
                        {
                            foreach (Expression nested in tswCase.Fields.SelectMany(ProbeFieldExpressions))
                            {
                                yield return nested;
                            }
                        }

                        break;

                    case OptionalField opt when opt.Condition is null:
                    case VirtualField vf when vf.ValueExpression is null:
                        yield break;

                    default:
                        yield break;
                }
            }

            private static bool HasNonWindowMention(Expression expression, string name, bool inWindowArgument = false)
            {
                switch (expression)
                {
                    case IdentifierExpression id:
                        return !inWindowArgument && string.Equals(id.Name, name, StringComparison.Ordinal);

                    case FunctionCallExpression call:
                    {
                        bool windowShape = string.Equals(call.Name, "STATIC_CALL", StringComparison.OrdinalIgnoreCase)
                            && call.Arguments.Count >= 2
                            && !call.Arguments.Exists(a => a is IdentifierExpression { Name: "readBuffer" });
                        for (int i = 0; i < call.Arguments.Count; i++)
                        {
                            bool direct = windowShape
                                && i >= 1
                                && call.Arguments[i] is IdentifierExpression argId
                                && string.Equals(argId.Name, name, StringComparison.Ordinal);
                            if (HasNonWindowMention(call.Arguments[i], name, direct))
                            {
                                return true;
                            }
                        }

                        return false;
                    }

                    case BinaryExpression binary:
                        return HasNonWindowMention(binary.Left, name)
                            || HasNonWindowMention(binary.Right, name);

                    case UnaryExpression unary:
                        return HasNonWindowMention(unary.Operand, name);

                    case ConditionalExpression conditional:
                        return HasNonWindowMention(conditional.Condition, name)
                            || HasNonWindowMention(conditional.TrueExpression, name)
                            || HasNonWindowMention(conditional.FalseExpression, name);

                    case GroupedExpression grouped:
                        return HasNonWindowMention(grouped.Inner, name, inWindowArgument);

                    case StringWrappedExpression wrapped:
                        return HasNonWindowMention(wrapped.Inner, name, inWindowArgument);

                    case CastExpression cast:
                        return HasNonWindowMention(cast.Target, name);

                    case FieldAccessExpression access:
                        return HasNonWindowMention(access.Target, name);

                    case ArrayIndexExpression indexed:
                        return HasNonWindowMention(indexed.Target, name)
                            || HasNonWindowMention(indexed.Index, name);

                    case MemberCallExpression memberCall:
                        return HasNonWindowMention(memberCall.Target, name)
                            || memberCall.Arguments.Exists(a => HasNonWindowMention(a, name));

                    case LiteralExpression:
                    case WildcardExpression:
                    case ArrayLoopTypeExpression:
                        return false;

                    default:
                        return true;
                }
            }

            private long ProbeFieldBits(FieldDefinition field)
            {
                switch (field)
                {
                    case VirtualField:
                        return 0;

                    case SimpleField sf:
                        return TypeBits(sf.Type);
                    case ConstField cf:
                        return TypeBits(cf.Type);
                    case ImplicitField imf:
                        return DataTypeBits(imf.Type);
                    case ReservedField rf:
                        return DataTypeBits(rf.Type);
                    case DiscriminatorField df:
                        return TypeBits(df.Type);
                    case EnumField ef:
                        return TypeBits(ef.Type);
                    default:
                        return -1;
                }
            }

            private static bool TryAsciiConstLiteral(ConstField field, out string literal, out int bytes)
            {
                literal = string.Empty;
                bytes = 0;
                if (field.Type.IsComplex
                    || field.Type.DataType is not { } dataType
                    || dataType.Base != "string"
                    || dataType.Size is not int size
                    || size <= 0
                    || size % 8 != 0)
                {
                    return false;
                }

                if (field.Expected is not LiteralExpression { Kind: LiteralKind.String, Value: string text }
                    || text.Length == 0
                    || text.Length != size / 8)
                {
                    return false;
                }

                foreach (char ch in text)
                {
                    if (ch >= 0x80 || ch == '\0')
                    {
                        return false;
                    }
                }

                literal = "\"" + Escape(text) + "\"";
                bytes = size / 8;
                return true;
            }

            private long TypeBits(TypeReference type)
            {
                if (!type.IsComplex)
                {
                    return DataTypeBits(type.DataType!);
                }

                return _enums.TryGetValue(type.ComplexTypeName!, out EnumDefinition? enumDef)
                    ? DataTypeBits(enumDef.BaseType!)
                    : -1;
            }

            private void EmitTypeEncoder()
            {
                Line("/// <summary>按语料类型名编码一个值（<c>STATIC_CALL</c> 处理器序列化子类型用）；未覆盖返回 <c>null</c>。</summary>");
                Line("internal static byte[]? EncodeType(string typeName, Dictionary<string, object> values, Dictionary<string, object>? parameters, Func<string, object?[], object?>? staticCall)");
                Open();
                Line("switch (typeName)");
                Open();
                foreach (string typeName in _reachable)
                {
                    ComplexTypeDefinition def = _types[typeName];
                    if (def is EnumDefinition)
                    {
                        continue;
                    }

                    List<Argument> parameters = ParametersOf(def);
                    Line($"case \"{def.Name}\":");
                    Open();
                    Line("if (values is null)");
                    Open();
                    Line("return null;");
                    Close();
                    EmitParameterExtraction(parameters, "parameters");
                    if (parameters.Count > 0)
                    {
                        Line(string.Empty);
                    }

                    string guard = BuildSupportGuard(def, parameters);
                    if (guard.Length > 0)
                    {
                        Line($"if (!({guard}))");
                        Open();
                        Line("return null;");
                        Close();
                        Line(string.Empty);
                    }

                    Line("MSpecCompiledWriter w = new(64);");
                    EmitTypeByteOrder("w", def);
                    string args = ArgList(
                        parameters, forDecode: false, TypeNeedsLastItem(def.Name), LastItemFromParameters);
                    Line($"Enc_{def.Name}(w, values{args});");
                    Line("w.ApplyPendingChecksums();");
                    Line("return w.ToArray();");
                    Close();
                }

                Line("default: return null;");
                Close();
                Close();

                Line("/// <summary>");
                Line("///     按语料类型名把一个值序列化并**追加**到引擎序列化上下文 —— <c>[manualArray]</c>");
                Line("///     的元素写通道（语义 = 引擎 <c>EncodeTypeWithContext</c>：写进同一个上下文，");
                Line("///     写出的字节序即最终帧的字节序）。未覆盖返回 <c>null</c>。");
                Line("/// </summary>");
                Line("internal static byte[]? EncodeTypeAtContext(string typeName, Transport.MSpec.Runtime.SerializeContext context, Dictionary<string, object> values, Dictionary<string, object>? parameters, Func<string, object?[], object?>? staticCall)");
                Open();
                Line("byte[]? encoded = EncodeType(typeName, values, parameters, staticCall);");
                Line("if (encoded is null)");
                Open();
                Line("return null;");
                Close();
                Line("context.WriteBytes(encoded);");
                Line("return encoded;");
                Close();

                EmitTypeLength();
            }

            private void EmitTypeLength()
            {
                Line("/// <summary>按语料类型名计算线上字节长（结构走查，不写字节）；未覆盖返回 <c>null</c>。</summary>");
                Line("internal static int? ComputeLength(string typeName, Dictionary<string, object> values, Dictionary<string, object>? parameters, Func<string, object?[], object?>? staticCall)");
                Open();
                Line("switch (typeName)");
                Open();
                foreach (string typeName in _reachable)
                {
                    ComplexTypeDefinition def = _types[typeName];
                    if (def is EnumDefinition)
                    {
                        continue;
                    }

                    List<Argument> parameters = ParametersOf(def);
                    Line($"case \"{def.Name}\":");
                    Open();
                    Line("if (values is null)");
                    Open();
                    Line("return null;");
                    Close();
                    EmitParameterExtraction(parameters, "parameters");
                    if (parameters.Count > 0)
                    {
                        Line(string.Empty);
                    }

                    string guard = BuildSupportGuard(def, parameters);
                    if (guard.Length > 0)
                    {
                        Line($"if (!({guard}))");
                        Open();
                        Line("return null;");
                        Close();
                        Line(string.Empty);
                    }

                    string args = ArgList(
                        parameters, forDecode: true, TypeNeedsLastItem(def.Name), LastItemFromParameters);
                    Line($"return (int)MSpecCompiledOps.ToBytes(Len_{def.Name}(values{args}, staticCall));");
                    Close();
                }

                Line("default: return null;");
                Close();
                Close();
            }

            private void EmitTypeDecoder()
            {
                Line("/// <summary>按语料类型名解码子类型（读游标由调用方持有并推进）；未覆盖返回 <c>null</c>。</summary>");
                Line("internal static Dictionary<string, object?>? DecodeTypeAt(string typeName, ref MSpecCompiledReader r, Dictionary<string, object>? parameters, Func<string, object?[], object?>? staticCall)");
                Open();
                Line("switch (typeName)");
                Open();
                foreach (string typeName in _reachable)
                {
                    ComplexTypeDefinition def = _types[typeName];
                    if (def is EnumDefinition)
                    {
                        continue;
                    }

                    List<Argument> parameters = ParametersOf(def);
                    Line($"case \"{def.Name}\":");
                    Open();
                    EmitParameterExtraction(parameters, "parameters");
                    if (parameters.Count > 0)
                    {
                        Line(string.Empty);
                    }

                    string guard = BuildSupportGuard(def, parameters);
                    if (guard.Length > 0)
                    {
                        Line($"if (!({guard}))");
                        Open();
                        Line("return null;");
                        Close();
                        Line(string.Empty);
                    }

                    EmitTypeByteOrder("r", def);
                    string args = ArgList(
                        parameters, forDecode: true, TypeNeedsLastItem(def.Name), LastItemFromParameters);
                    Line($"return Dec_{def.Name}(ref r{args}, staticCall);");
                    Close();
                }

                Line("default: return null;");
                Close();
                Close();

                Line("/// <summary>按语料类型名解码一段字节（子报文 / 嵌入 PDU 用）；未覆盖返回 <c>null</c>。</summary>");
                Line("internal static Dictionary<string, object?>? DecodeType(string typeName, ReadOnlyMemory<byte> data, Dictionary<string, object>? parameters, Func<string, object?[], object?>? staticCall)");
                Open();
                Line("MSpecCompiledReader reader = new(data);");
                Line("return DecodeTypeAt(typeName, ref reader, parameters, staticCall);");
                Close();

                Line("/// <summary>");
                Line("///     按语料类型名在引擎解析上下文上解码一个子类型，并把推进后的游标写回上下文 ——");
                Line("///     <c>[manualArray]</c> 的元素读通道（语义 = 引擎 <c>DecodeTypeWithContext</c>：");
                Line("///     按语料**声明**宽度消费，不按线上长度字段跳过剩余字节）。");
                Line("/// </summary>");
                Line("internal static Dictionary<string, object?>? DecodeTypeAtContext(string typeName, Transport.MSpec.Runtime.ParseContext context, Dictionary<string, object>? parameters, Func<string, object?[], object?>? staticCall)");
                Open();
                Line("MSpecCompiledReader reader = new(context.Buffer);");
                Line("reader.Seek(context.Position, context.BitPosition);");
                Line("reader.ByteOrder = context.ByteOrder;");
                Line("try");
                Open();
                Line("return DecodeTypeAt(typeName, ref reader, parameters, staticCall);");
                Close();
                Line("finally");
                Open();
                Line("// 失败也要写回（引擎 DecodeTypeWithContext 的游标是被解码过程就地推进的：");
                Line("// 半途失败时停在哪里就是哪里 —— 这里保持同一语义，不留下一个「悄悄回滚」的分叉）。");
                Line("context.Seek(reader.Position, reader.BitPosition);");
                Close();
                Close();
            }

            private void EmitEnumResolver()
            {
                Line("/// <summary>枚举成员名 → 线上值（未命中的成员 / 枚举名返回 <c>null</c>，调用方不得猜测）。</summary>");
                Line("internal static long? ResolveEnumMember(string enumName, string member)");
                Open();
                Line("switch (enumName)");
                Open();
                foreach (EnumDefinition enumDef in _enums.Values.OrderBy(e => e.Name, StringComparer.Ordinal))
                {
                    if (IsStringBaseEnum(enumDef))
                    {
                        _notes.Add($"enum resolver skipped '{enumDef.Name}': string-based enum has no numeric wire value");
                        continue;
                    }

                    Dictionary<string, string> memberValues = new(StringComparer.Ordinal);
                    bool complete = true;
                    foreach (EnumValue value in enumDef.Values)
                    {
                        ExResult? raw = value.ValueExpression is null ? null : TryEvalConst(value.ValueExpression);
                        if (raw is null)
                        {
                            complete = false;
                            break;
                        }

                        memberValues[value.Name] = NumericEnumConst(raw);
                    }

                    if (!complete || memberValues.Count == 0)
                    {
                        _notes.Add($"enum resolver skipped '{enumDef.Name}': members have no compile-time wire values");
                        continue;
                    }

                    Line($"case \"{enumDef.Name}\":");
                    Open();
                    Line("switch (member)");
                    Open();
                    foreach (KeyValuePair<string, string> member in memberValues)
                    {
                        Line($"case \"{member.Key}\": return {member.Value};");
                    }

                    Line("default: return null;");
                    Close();
                    Close();
                }

                Line("default: return null;");
                Close();
                Close();
            }

            private void EmitDescriptor()
            {
                List<string> rootNames = _request.RootTypeNames.Count > 0
                    ? _request.RootTypeNames
                    : new List<string> { _request.RootTypeName };

                string KeyOf(string rootName) =>
                    _request.RootKeys.TryGetValue(rootName, out string? explicitKey) ? explicitKey : rootName;

                foreach (string keyedRoot in _request.RootKeys.Keys)
                {
                    if (!rootNames.Contains(keyedRoot))
                    {
                        throw Unsupported(
                            $"MSpecCompiledCodec key targets root '{keyedRoot}', which is not one of the declared roots "
                            + $"({string.Join(", ", rootNames)})");
                    }
                }

                string key = KeyOf(rootNames[0]);

                Line("/// <summary>本 codec 的注册描述（<c>MSpecCompiledCodecs</c> 按注册键索引）。</summary>");
                if (rootNames.Count == 1)
                {
                    Line($"internal static readonly MSpecCompiledCodecDescriptor Descriptor = new(\"{rootNames[0]}\", DecodeRoot{_rootSuffixes[rootNames[0]]}, EncodeRoot{_rootSuffixes[rootNames[0]]}, EncodeType, DecodeType, DecodeTypeAtContext, EncodeTypeAtContext, ComputeLength, ResolveEnumMember, _probes, \"{key}\");");
                    Line(string.Empty);
                    Line("/// <summary>模块初始化即注册（编译式通道自注册；没有注册 = 该协议仍走运行期引擎）。</summary>");
                    Line("[System.Runtime.CompilerServices.ModuleInitializer]");
                    Line("internal static void RegisterCompiledCodec() => MSpecCompiledCodecs.Register(Descriptor);");
                    return;
                }

                Line("internal static readonly MSpecCompiledCodecDescriptor[] Descriptors =");
                Open();
                for (int i = 0; i < rootNames.Count; i++)
                {
                    string rootName = rootNames[i];
                    string rootKey = KeyOf(rootName);
                    Line($"new MSpecCompiledCodecDescriptor(\"{rootName}\", DecodeRoot{_rootSuffixes[rootName]}, EncodeRoot{_rootSuffixes[rootName]}, EncodeType, DecodeType, DecodeTypeAtContext, EncodeTypeAtContext, ComputeLength, ResolveEnumMember, _probes, \"{rootKey}\"),");
                }

                Close(";");
                Line(string.Empty);
                Line("/// <summary>模块初始化即注册（多根：每个根一个描述符，共享类型级通道与成帧探针）。</summary>");
                Line("[System.Runtime.CompilerServices.ModuleInitializer]");
                Line("internal static void RegisterCompiledCodec()");
                Open();
                Line("foreach (MSpecCompiledCodecDescriptor descriptor in Descriptors)");
                Open();
                Line("MSpecCompiledCodecs.Register(descriptor);");
                Close();
                Close();
            }


            private ExResult Eval(Expression expression, Scope scope, string? readerName)
            {
                switch (expression)
                {
                    case LiteralExpression lit:
                        return EvalLiteral(lit);

                    case ArrayIndexExpression index:
                    {
                        ExResult target = Eval(index.Target, scope, readerName);
                        ExResult position = Eval(index.Index, scope, readerName);
                        return new ExResult(
                            $"MSpecCompiledOps.Index({AsObject(target)}, {AsLong(position)})",
                            Flavor.Object);
                    }

                    case IdentifierExpression id:
                        return ResolveName(id.Name, scope, readerName);

                    case ArrayLoopTypeExpression alt:
                        return ResolveName(alt.Value, scope, readerName);

                    case GroupedExpression grp:
                        return Eval(grp.Inner, scope, readerName);

                    case StringWrappedExpression sw:
                        return Eval(sw.Inner, scope, readerName);

                    case BinaryExpression bin:
                        return EvalBinary(bin, scope, readerName);

                    case UnaryExpression un:
                        return EvalUnary(un, scope, readerName);

                    case ConditionalExpression cond:
                    {
                        ExResult condition = Eval(cond.Condition, scope, readerName);
                        ExResult whenTrue = Eval(cond.TrueExpression, scope, readerName);
                        ExResult whenFalse = Eval(cond.FalseExpression, scope, readerName);
                        if (whenTrue.Flavor == Flavor.Numeric && whenFalse.Flavor == Flavor.Numeric)
                        {
                            string numericCode = $"({AsBool(condition)} ? {Numeric(whenTrue, true)} : {Numeric(whenFalse, true)})";
                            return new ExResult(numericCode, Flavor.Numeric, null, true);
                        }

                        Flavor flavor = whenTrue.Flavor == whenFalse.Flavor ? whenTrue.Flavor : Flavor.Object;
                        return new ExResult($"({AsBool(condition)} ? {AsObject(whenTrue)} : {AsObject(whenFalse)})", flavor);
                    }

                    case FieldAccessExpression fa:
                        return EvalFieldAccess(fa, scope, readerName);

                    case FunctionCallExpression fc:
                        return EvalFunctionCall(fc, scope, readerName);

                    case WildcardExpression:
                        return new ExResult("\"*\"", Flavor.String);

                    case CastExpression cast:
                    {
                        ExResult target = Eval(cast.Target, scope, readerName);
                        return cast.TypeName.ToUpperInvariant() switch
                        {
                            "UINT" or "INT" or "LONG" => new ExResult(AsLong(target), Flavor.Numeric),
                            "FLOAT" or "DOUBLE" => new ExResult($"MSpecExpressionEvaluator.ToDouble({AsObject(target)})", Flavor.Numeric, null, true),
                            "STRING" => new ExResult($"({AsObject(target)}?.ToString() ?? string.Empty)", Flavor.String),
                            "BOOL" => new ExResult(AsBool(target), Flavor.Bool),
                            _ => target
                        };
                    }

                    default:
                        throw Unsupported($"expression node {expression.GetType().Name} is not supported by the compiled emitter");
                }
            }

            private ExResult ResolveName(string name, Scope scope, string? readerName)
            {
                if (name == "true")
                {
                    return new ExResult("true", Flavor.Bool);
                }

                if (name == "false")
                {
                    return new ExResult("false", Flavor.Bool);
                }

                if (name == "null")
                {
                    return new ExResult("null", Flavor.Object);
                }

                if (name == "curPos")
                {
                    if (_frozenCurPosLocal is string frozenPos)
                    {
                        return new ExResult($"(long){frozenPos}", Flavor.Numeric);
                    }

                    if (readerName is not null)
                    {
                        return new ExResult($"(long){readerName}.PositionInCurrentType", Flavor.Numeric);
                    }

                    if (_writerInScope)
                    {
                        return new ExResult("(long)w.PositionInCurrentType", Flavor.Numeric);
                    }

                    throw Unsupported("'curPos' is only resolvable on the decode/encode sides, not in a length walk");
                }

                if ((name == "readBuffer" || name == "writeBuffer") && _manualContextVar is string bufferVar)
                {
                    return new ExResult(bufferVar, Flavor.Object);
                }

                if (name == "_value" && _manualValueExpr is string manualValue)
                {
                    return new ExResult(manualValue, Flavor.Object);
                }

                if (name == "frame" && _frameSnapshotCode is string frameCode)
                {
                    return new ExResult(frameCode, Flavor.Object);
                }

                if (name == "wireBytes" && _wireBytesCode is string wireCode)
                {
                    return new ExResult(wireCode, Flavor.Object);
                }

                if (name == "lengthInBytes" && _currentTypeFrames.Count > 0)
                {
                    string currentType = _currentTypeFrames[^1];
                    return new ExResult(
                        $"MSpecCompiledOps.ToBytes(Len_{currentType}(values{NestedArgsForTypeName(currentType, scope)}, staticCall))",
                        Flavor.Numeric);
                }

                Sym? sym = scope.Lookup(name);
                if (sym is not null)
                {
                    string code = _virtualFieldEvaluation && !sym.IsParameter
                        && sym.Flavor is Flavor.Dict or Flavor.String or Flavor.Object
                        ? $"MSpecCompiledOps.NameFallback({sym.Code}, \"{name}\")"
                        : sym.Code;
                    return new ExResult(code, sym.Flavor, sym.TypeName);
                }

                if (_probeMode)
                {
                    return new ExResult(
                        $"MSpecCompiledOps.GetOrName(parameters, \"{name}\")",
                        Flavor.Object);
                }

                if (string.Equals(name, LastItemName, StringComparison.Ordinal))
                {
                    throw Unsupported(
                        $"'{LastItemName}' is referenced but not bound to a parameter: the emitter did not "
                        + "detect the consumer type (see TypeNeedsLastItem)");
                }

                if (readerName is not null)
                {
                    return new ExResult($"\"{name}\"", Flavor.String);
                }

                if (ResolveField(name) is ArrayField or ManualArrayField)
                {
                    TypeReference? elementRef = ResolveFieldType(name);
                    string? elementType = elementRef is { IsComplex: true }
                        && elementRef.ComplexTypeName is string elementName
                        && !_enums.ContainsKey(elementName)
                            ? elementName
                            : null;
                    return new ExResult(
                        $"MSpecCompiledOps.Get(values, \"{name}\")",
                        Flavor.List,
                        elementType);
                }

                TypeReference? declared = ResolveFieldType(name);
                if (declared is not null)
                {
                    if (declared.IsComplex && !_enums.ContainsKey(declared.ComplexTypeName!))
                    {
                        return new ExResult(
                            $"MSpecCompiledOps.GetDict(values, \"{name}\")",
                            Flavor.Dict,
                            declared.ComplexTypeName);
                    }

                    string accessor = _virtualFieldEvaluation ? "MSpecCompiledOps.GetOrName" : "MSpecCompiledOps.GetOrNameWhenMissing";
                    return new ExResult($"{accessor}(values, \"{name}\")", Flavor.Object);
                }

                return new ExResult($"\"{name}\"", Flavor.String);
            }

            private ExResult EvalLiteral(LiteralExpression lit)
            {
                switch (lit.Kind)
                {
                    case LiteralKind.Integer:
                    case LiteralKind.Hex:
                        return new ExResult(Convert.ToInt64(lit.Value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture) + "L", Flavor.Numeric);
                    case LiteralKind.Float:
                        return new ExResult(Convert.ToDouble(lit.Value, CultureInfo.InvariantCulture).ToString("R", CultureInfo.InvariantCulture) + "D", Flavor.Numeric, null, true);
                    case LiteralKind.Boolean:
                        return new ExResult((bool)lit.Value ? "true" : "false", Flavor.Bool);
                    case LiteralKind.String:
                        return new ExResult("\"" + Escape((string)lit.Value) + "\"", Flavor.String);
                    default:
                        throw Unsupported($"literal kind {lit.Kind} is not supported by the compiled emitter");
                }
            }

            private ExResult EvalBinary(BinaryExpression bin, Scope scope, string? readerName)
            {
                ExResult left = Eval(bin.Left, scope, readerName);
                ExResult right = Eval(bin.Right, scope, readerName);

                switch (bin.Operator)
                {
                    case "+":
                    case "-":
                    case "*":
                    case "/":
                    case "%":
                    {
                        string code = $"({Numeric(left, true)} {bin.Operator} {Numeric(right, true)})";
                        return new ExResult(code, Flavor.Numeric, null, true);
                    }

                    case "==":
                    case "!=":
                    case "<":
                    case "<=":
                    case ">":
                    case ">=":
                    {
                        if (bin.Operator is "==" or "!="
                            && (left.Flavor is Flavor.String or Flavor.Object || right.Flavor is Flavor.String or Flavor.Object))
                        {
                            string eq = $"MSpecCompiledOps.EqualsValue({AsObject(left)}, {AsObject(right)})";
                            return new ExResult(bin.Operator == "==" ? eq : $"(!{eq})", Flavor.Bool);
                        }

                        if (left.Flavor == Flavor.String || right.Flavor == Flavor.String)
                        {
                            throw Unsupported($"relational comparison on strings ('{bin.Operator}') is not supported");
                        }

                        if (right.Code == "null" || left.Code == "null")
                        {
                            string subject = right.Code == "null" ? AsObject(left) : AsObject(right);
                            string nullTest = $"({subject} is not null)";
                            return new ExResult(bin.Operator == "!=" ? nullTest : $"(!{nullTest})", Flavor.Bool);
                        }

                        if (IsInteger(left) && IsInteger(right))
                        {
                            return new ExResult($"({IntegerOperand(left)} {bin.Operator} {IntegerOperand(right)})", Flavor.Bool);
                        }

                        string code = $"({Numeric(left, true)} {bin.Operator} {Numeric(right, true)})";
                        return new ExResult(code, Flavor.Bool);
                    }

                    case "&&":
                    case "and":
                        return new ExResult($"({AsBool(left)} && {AsBool(right)})", Flavor.Bool);

                    case "||":
                    case "or":
                        return new ExResult($"({AsBool(left)} || {AsBool(right)})", Flavor.Bool);

                    case "&":
                    case "|":
                        if (left.Flavor == Flavor.Bool && right.Flavor == Flavor.Bool)
                        {
                            return new ExResult($"({AsBool(left)} {bin.Operator} {AsBool(right)})", Flavor.Bool);
                        }

                        if (IsInteger(left) && IsInteger(right))
                        {
                            return new ExResult($"({IntegerOperand(left)} {bin.Operator} {IntegerOperand(right)})", Flavor.Numeric);
                        }

                        return new ExResult($"((long){Numeric(left, true)} {bin.Operator} (long){Numeric(right, true)})", Flavor.Numeric);

                    case "^":
                        return new ExResult($"(Math.Pow({Numeric(left, true)}, {Numeric(right, true)}))", Flavor.Numeric, null, true);

                    case ">>":
                    case "<<":
                        return new ExResult($"((long){Numeric(left, true)} {bin.Operator} (int){Numeric(right, true)})", Flavor.Numeric);

                    default:
                        throw Unsupported($"binary operator '{bin.Operator}' is not supported by the compiled emitter");
                }
            }

            private ExResult EvalUnary(UnaryExpression un, Scope scope, string? readerName)
            {
                ExResult operand = Eval(un.Operand, scope, readerName);
                switch (un.Operator)
                {
                    case "!":
                    case "not":
                        return new ExResult($"(!{AsBool(operand)})", Flavor.Bool);
                    case "-":
                        return new ExResult($"(-{Numeric(operand, true)})", Flavor.Numeric, null, true);
                    case "+":
                        return new ExResult($"(+{Numeric(operand, true)})", Flavor.Numeric, null, true);
                    default:
                        throw Unsupported($"unary operator '{un.Operator}' is not supported by the compiled emitter");
                }
            }

            private ExResult EvalFieldAccess(FieldAccessExpression fa, Scope scope, string? readerName)
            {
                if (fa.Member != "lengthInBytes")
                {
                    if (fa.Target is IdentifierExpression enumTypeRef
                        && _enums.TryGetValue(enumTypeRef.Name, out EnumDefinition? referencedEnum)
                        && referencedEnum.Values.Any(v => v.Name == fa.Member))
                    {
                        string literal = _staticCallArgMode
                            ? enumTypeRef.Name + "." + fa.Member
                            : fa.Member;
                        return new ExResult($"\"{Escape(literal)}\"", Flavor.String);
                    }

                    if (_manualContextVar is string contextVar
                        && fa.Target is IdentifierExpression { Name: "_type" } contextTarget)
                    {
                        return new ExResult(
                            $"MSpecCompiledOps.GetVariable({contextVar}, \"{Escape(contextTarget.Name)}.{Escape(fa.Member)}\")",
                            Flavor.Object);
                    }

                    if (fa.Target is IdentifierExpression enumTarget
                        && ResolveFieldType(enumTarget.Name) is { IsComplex: true } enumRef
                        && _enums.TryGetValue(enumRef.ComplexTypeName!, out EnumDefinition? targetEnum))
                    {
                        string? propertyMethod = EnsureEnumProperty(enumDef: targetEnum, member: fa.Member);
                        if (propertyMethod is not null)
                        {
                            Sym? enumSym = scope.Lookup(enumTarget.Name);
                            string enumValue = enumSym?.Code ?? $"MSpecCompiledOps.Get(values, \"{enumTarget.Name}\")";
                            return new ExResult($"{propertyMethod}({AsObject(new ExResult(enumValue, Flavor.Object))})", Flavor.Object);
                        }
                    }

                    ExResult target = Eval(fa.Target, scope, readerName);
                    if (fa.Member == "length")
                    {
                        return new ExResult($"MSpecCompiledOps.MemberLength({AsObject(target)})", Flavor.Numeric);
                    }

                    return new ExResult(
                        $"MSpecCompiledOps.Member({AsObject(target)}, \"{Escape(fa.Member)}\")",
                        Flavor.Object);
                }

                if (fa.Target is not IdentifierExpression id)
                {
                    throw Unsupported("'.lengthInBytes' on a non-identifier target is not supported");
                }

                Sym? sym = scope.Lookup(id.Name);
                if (sym is null)
                {
                    TypeReference? declared = ResolveFieldType(id.Name);
                    if (declared is not null && declared.IsComplex && !_enums.ContainsKey(declared.ComplexTypeName!))
                    {
                        string absentLocal = Local("lbd", id.Name);
                        return new ExResult(
                            $"(MSpecCompiledOps.GetDict(values, \"{id.Name}\") is Dictionary<string, object> {absentLocal}"
                            + $" ? MSpecCompiledOps.ToBytes(Len_{declared.ComplexTypeName}({absentLocal}{NestedArgsForTypeName(declared.ComplexTypeName!, scope)}, staticCall))"
                            + " : 0L)",
                            Flavor.Numeric);
                    }
                }

                if (sym is null || sym.Flavor != Flavor.Dict || sym.TypeName is null)
                {
                    throw Unsupported($"'{id.Name}.lengthInBytes': '{id.Name}' is not a decoded/encoded complex field in scope");
                }

                string lenArgument = readerName is not null
                    ? $"MSpecCompiledOps.AsValues({sym.Code})"
                    : sym.Code;

                return new ExResult($"MSpecCompiledOps.ToBytes(Len_{sym.TypeName}({lenArgument}{NestedArgsForTypeName(sym.TypeName, scope)}, staticCall))", Flavor.Numeric);
            }

            private ExResult EvalFunctionCall(FunctionCallExpression fc, Scope scope, string? readerName)
            {
                switch (fc.Name.ToUpperInvariant())
                {
                    case "COUNT":
                    {
                        if (fc.Arguments.Count == 0)
                        {
                            return new ExResult("0L", Flavor.Numeric);
                        }

                        ExResult arg = Eval(fc.Arguments[0], scope, readerName);
                        return new ExResult($"MSpecCompiledOps.Count({AsObject(arg)})", Flavor.Numeric);
                    }

                    case "ARRAY_SIZE_IN_BYTES":
                    {
                        if (fc.Arguments.Count == 0 || fc.Arguments[0] is not IdentifierExpression id)
                        {
                            throw Unsupported("ARRAY_SIZE_IN_BYTES requires an array field identifier");
                        }

                        Sym? sym = scope.Lookup(id.Name);
                        FieldDefinition? declared = ResolveField(id.Name);

                        string valueCode;
                        string elementType = string.Empty;
                        if (sym is not null && sym.Flavor == Flavor.List)
                        {
                            valueCode = sym.Code;
                            elementType = sym.TypeName ?? string.Empty;
                        }
                        else if (declared is ArrayField declaredArray)
                        {
                            valueCode = $"MSpecCompiledOps.Get(values, \"{id.Name}\")";
                            if (declaredArray.Type.IsComplex
                                && declaredArray.Type.ComplexTypeName is string elementName
                                && !_enums.ContainsKey(elementName))
                            {
                                elementType = elementName;
                            }
                        }
                        else
                        {
                            throw Unsupported($"ARRAY_SIZE_IN_BYTES('{id.Name}'): not an array field in scope");
                        }

                        return new ExResult(ArrayBytesCall(elementType, valueCode), Flavor.Numeric);
                    }

                    case "STR_LEN":
                    {
                        ExResult arg = fc.Arguments.Count > 0 ? Eval(fc.Arguments[0], scope, readerName) : new ExResult("null", Flavor.Object);
                        return new ExResult($"MSpecCompiledOps.StrLen({AsObject(arg)})", Flavor.Numeric);
                    }

                    case "STATIC_CALL":
                    {
                        if (fc.Arguments.Count == 0)
                        {
                            throw Unsupported("STATIC_CALL requires a function name");
                        }

                        if (_probeMode)
                        {
                            bool byteWindowShape = fc.Arguments.Count == 2
                                && fc.Arguments[1] is IdentifierExpression windowArgument
                                && scope.Lookup(windowArgument.Name) is { Window: not null };
                            if (!_probeStaticCallScope && !byteWindowShape)
                            {
                                throw Unsupported(
                                    $"STATIC_CALL '{fc.Name}' outside a counted-array length expression (or a byte-window argument) is not supported by the compiled frame probe");
                            }

                            return EmitProbeStaticCall(fc, scope, readerName);
                        }

                        ExResult name = Eval(fc.Arguments[0], scope, readerName);
                        List<string> args = new();
                        bool previousArgMode = _staticCallArgMode;
                        _staticCallArgMode = true;
                        try
                        {
                            for (int i = 1; i < fc.Arguments.Count; i++)
                            {
                                args.Add(AsObject(Eval(fc.Arguments[i], scope, readerName)));
                            }
                        }
                        finally
                        {
                            _staticCallArgMode = previousArgMode;
                        }

                        return new ExResult(
                            $"MSpecCompiledOps.StaticCall(staticCall, {AsString(name)}, new object?[] {{ {string.Join(", ", args)} }})",
                            Flavor.Object);
                    }

                    case "CEIL":
                        return new ExResult($"(long)Math.Ceiling(MSpecExpressionEvaluator.ToDouble({AsObject(Eval(fc.Arguments[0], scope, readerName))}))", Flavor.Numeric);

                    case "FLOOR":
                        return new ExResult($"(long)Math.Floor(MSpecExpressionEvaluator.ToDouble({AsObject(Eval(fc.Arguments[0], scope, readerName))}))", Flavor.Numeric);

                    case "ABS":
                        return new ExResult($"Math.Abs(MSpecExpressionEvaluator.ToLong({AsObject(Eval(fc.Arguments[0], scope, readerName))}))", Flavor.Numeric);

                    default:
                        throw Unsupported($"function '{fc.Name}' is not supported by the compiled emitter");
                }
            }

            private ExResult? TryEvalConst(Expression expression)
            {
                switch (expression)
                {
                    case LiteralExpression lit:
                        return EvalLiteral(lit);
                    case GroupedExpression grp:
                        return TryEvalConst(grp.Inner);
                    case StringWrappedExpression sw:
                        return TryEvalConst(sw.Inner);
                    case IdentifierExpression id when id.Name is "true" or "false":
                        return new ExResult(id.Name, Flavor.Bool);
                    case IdentifierExpression id:
                        return new ExResult($"\"{id.Name}\"", Flavor.String);
                    case UnaryExpression un when un.Operator == "-":
                    {
                        ExResult? operand = TryEvalConst(un.Operand);
                        return operand is null || operand.Flavor != Flavor.Numeric
                            ? null
                            : new ExResult($"(-{operand.Code})", Flavor.Numeric, null, operand.IsDouble);
                    }

                    case BinaryExpression bin when bin.Operator is "+" or "-" or "*" or "/":
                    {
                        ExResult? left = TryEvalConst(bin.Left);
                        ExResult? right = TryEvalConst(bin.Right);
                        if (left is null || right is null || left.Flavor != Flavor.Numeric || right.Flavor != Flavor.Numeric)
                        {
                            return null;
                        }

                        return new ExResult($"({left.Code} {bin.Operator} {right.Code})", Flavor.Numeric, null, left.IsDouble || right.IsDouble);
                    }

                    default:
                        return null;
                }
            }


            private string BuildCaseCondition(TypeSwitchCase caseStmt, TypeSwitchField typeSwitch, Scope scope, string? readerName)
            {
                List<string> parts = new();
                for (int i = 0; i < caseStmt.DiscriminatorValues.Count && i < typeSwitch.Discriminators.Count; i++)
                {
                    if (caseStmt.DiscriminatorValues[i] is WildcardExpression)
                    {
                        continue;
                    }

                    VariableLiteral discriminator = typeSwitch.Discriminators[i];
                    string discName = discriminator.Name;
                    Sym actual = ResolveDiscriminatorSym(discName, scope, ignoreInjectedImplicitLocal: readerName is null);
                    if (discriminator.Path.Count > 0)
                    {
                        List<string> members = discriminator.Path[0] == discName
                            ? discriminator.Path.Skip(1).ToList()
                            : discriminator.Path.ToList();
                        foreach (string member in members)
                        {
                            actual = new Sym($"MSpecCompiledOps.Member({AsObject(new ExResult(actual.Code, actual.Flavor, actual.TypeName))}, \"{Escape(member)}\")", Flavor.Object);
                        }
                    }

                    ExResult? expected = TryEvalConst(caseStmt.DiscriminatorValues[i]);
                    if (expected is null)
                    {
                        throw Unsupported($"typeSwitch discriminator value for '{discName}' is not a compile-time constant");
                    }

                    parts.Add(BuildMatch(actual, expected));
                }

                return parts.Count == 0 ? "true" : parts.Aggregate((a, b) => a + " && " + b);
            }

            private Sym ResolveDiscriminatorSym(string name, Scope scope, bool ignoreInjectedImplicitLocal = false)
            {
                Sym? scoped = scope.Lookup(name);
                if (scoped is not null
                    && !(ignoreInjectedImplicitLocal && _injectedImplicitDiscriminatorLocals.Contains(scoped.Code)))
                {
                    return scoped;
                }

                FieldDefinition? field = ResolveField(name);
                TypeReference? declared = field is null ? null : TypeOf(field);
                if (declared is not null)
                {
                    if (field is ImplicitField)
                    {
                        return new Sym($"MSpecCompiledOps.Get(values, \"{name}\")", Flavor.Object);
                    }

                    if (declared.IsComplex)
                    {
                        return new Sym($"MSpecCompiledOps.Get(values, \"{name}\")", Flavor.Object);
                    }

                    return new Sym($"MSpecCompiledOps.Get(values, \"{name}\")", Flavor.Object);
                }

                throw Unsupported($"typeSwitch discriminator '{name}' is not resolvable at the switch site");
            }

            private string BuildMatch(Sym actual, ExResult expected)
            {
                if (actual.Flavor == Flavor.Bool && expected.Flavor == Flavor.String)
                {
                    if (string.Equals(expected.Code, "\"true\"", StringComparison.Ordinal))
                    {
                        return $"({actual.Code} == true)";
                    }

                    if (string.Equals(expected.Code, "\"false\"", StringComparison.Ordinal))
                    {
                        return $"({actual.Code} == false)";
                    }
                }

                if (actual.Flavor == Flavor.Bool && expected.Flavor == Flavor.Bool)
                {
                    return $"({actual.Code} == {expected.Code})";
                }

                if (actual.Flavor == Flavor.Numeric && expected.Flavor == Flavor.Numeric)
                {
                    return $"({AsLong(new ExResult(actual.Code, actual.Flavor, actual.TypeName))} == {expected.Code})";
                }

                if (actual.Flavor == Flavor.String && expected.Flavor == Flavor.String)
                {
                    return $"({actual.Code} == {expected.Code})";
                }

                return $"MSpecCompiledOps.ValuesMatch({expected.Code}, {actual.Code})";
            }

            private string AsLong(ExResult value) => value.Flavor switch
            {
                Flavor.Numeric => value.IsDouble ? $"(long)({value.Code})" : value.Code,
                _ => $"MSpecExpressionEvaluator.ToLong({AsObject(value)})"
            };

            private static bool IsInteger(ExResult value) => value.Flavor == Flavor.Numeric && !value.IsDouble;

            private static string IntegerOperand(ExResult value) => $"(long)({value.Code})";

            private string Numeric(ExResult value, bool asDouble)
            {
                if (asDouble)
                {
                    if (value.Flavor == Flavor.Numeric)
                    {
                        return value.IsDouble ? value.Code : $"(double)({value.Code})";
                    }

                    return $"MSpecExpressionEvaluator.ToDouble({AsObject(value)})";
                }

                return AsLong(value);
            }

            private string AsBool(ExResult value) => value.Flavor == Flavor.Bool ? value.Code : $"MSpecExpressionEvaluator.ToBool({AsObject(value)})";

            private string AsString(ExResult value) => value.Flavor == Flavor.String ? value.Code : $"({AsObject(value)}?.ToString() ?? string.Empty)";

            private string AsObject(ExResult value) => value.Flavor switch
            {
                Flavor.List or Flavor.Dict or Flavor.Object => value.Code,
                _ => $"((object?)({value.Code}))"
            };

            private string AsDeclaredBox(TypeReference type, ExResult value)
            {
                MSpecDataType? dataType = type.IsComplex ? null : type.DataType;
                if (dataType?.Size is not int bits || bits <= 0)
                {
                    return AsObject(value);
                }

                return dataType.Base switch
                {
                    "int" => $"MSpecCompiledOps.DeclareInteger({AsObject(value)}, {bits}, false)",
                    "uint" => $"MSpecCompiledOps.DeclareInteger({AsObject(value)}, {bits}, true)",
                    "float" when bits <= 64 => $"MSpecCompiledOps.DeclareFloat({AsObject(value)}, {bits})",
                    _ => AsObject(value)
                };
            }

            private string EnumLookupCall(string enumName, string rawExpr, string? column = null)
            {
                if (_enums.TryGetValue(enumName, out EnumDefinition? stringEnum) && IsStringBaseEnum(stringEnum))
                {
                    _emittedStringEnums.Add(enumName);
                    return $"EnumStr_{stringEnum.Name}({rawExpr})";
                }

                _emittedEnums.Add(enumName);
                if (!string.IsNullOrEmpty(column) && _enums.TryGetValue(enumName, out EnumDefinition? withColumns))
                {
                    int columnIndex = withColumns.Parameters.FindIndex(p => p.Name == column);
                    if (columnIndex >= 0)
                    {
                        string byColumn = EnsureEnumColumnDecoder(withColumns, columnIndex);
                        return $"({byColumn}({rawExpr}) ?? Enum_{enumName}({rawExpr}))";
                    }
                }

                return $"Enum_{enumName}({rawExpr})";
            }

            private static string NumericEnumConst(ExResult raw) =>
                raw.Flavor == Flavor.Bool
                    ? (string.Equals(raw.Code, "true", StringComparison.Ordinal) ? "1L" : "0L")
                    : raw.Code;

            private string EnumWireLookupCall(string enumName, string memberExpr)
            {
                if (!_enums.TryGetValue(enumName, out EnumDefinition? def))
                {
                    throw Unsupported($"enum '{enumName}' is not defined in the corpus");
                }

                if (IsStringBaseEnum(def))
                {
                    throw Unsupported(
                        $"enum '{def.Name}' is string-based (wire text); use EnumWireStrLookupCall, not the numeric EnumWire_ channel");
                }

                _emittedEnumWires.Add(enumName);
                return $"EnumWire_{def.Name}({memberExpr})";
            }

            private void EmitEnumWireMethod(EnumDefinition def)
            {
                Line($"/// <summary>语料枚举 <c>{def.Name}</c> 的成员名 → 线上常量（未命中 0，与编码侧的字符串回退同）。</summary>");
                Line($"private static long EnumWire_{def.Name}(string? member)");
                Open();
                Line("switch (member)");
                Open();
                HashSet<string> emittedMembers = new(StringComparer.Ordinal);
                foreach (EnumValue value in def.Values)
                {
                    ExResult? raw = value.ValueExpression is null ? null : TryEvalConst(value.ValueExpression);
                    if (raw is null)
                    {
                        throw Unsupported($"enum '{def.Name}' member '{value.Name}' value is not a compile-time constant");
                    }

                    if (!emittedMembers.Add(value.Name))
                    {
                        continue;
                    }

                    Line($"case \"{Escape(value.Name)}\": return {NumericEnumConst(raw)};");
                }

                Line("default: return 0L;");
                Close();
                Close();
            }

            private static bool IsStringBaseEnum(EnumDefinition def) =>
                def.BaseType is not null
                && (string.Equals(def.BaseType.Base, "string", StringComparison.Ordinal)
                    || string.Equals(def.BaseType.Base, "vstring", StringComparison.Ordinal));

            private void EmitEnumStrMethod(EnumDefinition def)
            {
                Line($"/// <summary>语料字符串基枚举 <c>{def.Name}</c> 的线上文本 → 成员名（未命中返回原始值，与引擎同）。</summary>");
                Line($"private static object? EnumStr_{def.Name}(object? wire)");
                Open();
                Line("string text = MSpecCompiledOps.AsString(wire);");
                Line("switch (text)");
                Open();
                HashSet<string> emittedWireValues = new(StringComparer.Ordinal);
                foreach (EnumValue value in def.Values)
                {
                    ExResult? raw = value.ValueExpression is null ? null : TryEvalConst(value.ValueExpression);
                    if (raw is null || raw.Flavor != Flavor.String)
                    {
                        throw Unsupported(
                            $"string-base enum '{def.Name}' member '{value.Name}' does not declare a text wire value "
                            + "(only string literals can ride the fixed-width text channel)");
                    }

                    if (!emittedWireValues.Add(raw.Code))
                    {
                        continue;
                    }

                    Line($"case {raw.Code}: return \"{Escape(value.Name)}\";");
                }

                Line("default: return wire;");
                Close();
                Close();
            }

            private void EmitEnumWireStrMethod(EnumDefinition def)
            {
                Line($"/// <summary>语料字符串基枚举 <c>{def.Name}</c> 的成员名 → 线上文本（未命中空串，与引擎同）。</summary>");
                Line($"private static string EnumWireStr_{def.Name}(string? member)");
                Open();
                Line("switch (member)");
                Open();
                HashSet<string> emittedMembers = new(StringComparer.Ordinal);
                foreach (EnumValue value in def.Values)
                {
                    ExResult? raw = value.ValueExpression is null ? null : TryEvalConst(value.ValueExpression);
                    if (raw is null || raw.Flavor != Flavor.String)
                    {
                        throw Unsupported(
                            $"string-base enum '{def.Name}' member '{value.Name}' does not declare a text wire value "
                            + "(only string literals can ride the fixed-width text channel)");
                    }

                    if (!emittedMembers.Add(value.Name))
                    {
                        continue;
                    }

                    Line($"case \"{Escape(value.Name)}\": return {raw.Code};");
                }

                Line("default: return string.Empty;");
                Close();
                Close();
            }

            private string EnumWireStrLookupCall(string enumName, string memberExpr)
            {
                if (!_enums.TryGetValue(enumName, out EnumDefinition? def))
                {
                    throw Unsupported($"enum '{enumName}' is not defined in the corpus");
                }

                _emittedStringEnumWires.Add(enumName);
                return $"EnumWireStr_{def.Name}({memberExpr})";
            }

            private string EmitReadScalar(MSpecDataType type, Scope scope, List<MSpecAttribute> attributes, string readerName) =>
                ApplyReadByteOrder(attributes, ReadCall(type, scope, readerName), readerName, CsTypeScalar(type), scope);

            private static string CsTypeForRead(MSpecDataType type) => CsTypeScalar(type);

            private string CsTypeForRead(TypeReference type) =>
                type.IsComplex ? CsTypeFor(type) : CsTypeForRead(type.DataType!);

            private string CsTypeFor(MSpecDataType type) => CsTypeScalar(type);

            private string EmitReadScalar(TypeReference type, Scope scope, List<MSpecAttribute> attributes, string readerName) =>
                type.IsComplex
                    ? throw Unsupported($"complex type '{type.ComplexTypeName}' cannot be read as a scalar")
                    : EmitReadScalar(type.DataType!, scope, attributes, readerName);

            private string EmitReadScalarValue(MSpecDataType type, Scope scope, List<MSpecAttribute> attributes, string readerName) =>
                EmitReadScalar(type, scope, attributes, readerName);

            private string EmitReadScalarValue(TypeReference type, Scope scope, List<MSpecAttribute> attributes, string readerName) =>
                type.IsComplex
                    ? throw Unsupported($"complex type '{type.ComplexTypeName}' cannot be read as a scalar")
                    : EmitReadScalarValue(type.DataType!, scope, attributes, readerName);

            private string ReadCall(MSpecDataType dataType, Scope scope, string readerName)
            {
                switch (dataType.Base)
                {
                    case "vstring":
                        if (dataType.LengthExpression is null)
                        {
                            return $"{readerName}.ReadString({readerName}.Remaining * 8)";
                        }

                        return $"{readerName}.ReadString((int)({AsLong(Eval(dataType.LengthExpression, scope, readerName))}))";
                    case "bit":
                        return $"{readerName}.ReadBit()";
                    case "byte":
                        return $"{readerName}.ReadByte()";
                    case "uint":
                        return dataType.Size is int unsignedBits
                            ? unsignedBits switch
                            {
                                8 => $"{readerName}.ReadByte()",
                                16 => $"(ushort){readerName}.ReadUnsigned(16)",
                                24 => $"(uint){readerName}.ReadUnsigned(24)",
                                32 => $"(uint){readerName}.ReadUnsigned(32)",
                                64 => $"(ulong){readerName}.ReadUnsigned(64)",
                                _ => $"({UnsignedScalar(unsignedBits)}){readerName}.ReadBits({unsignedBits})"
                            }
                            : $"{readerName}.ReadBits(0)";
                    case "int":
                        return dataType.Size is int signedBits
                            ? signedBits switch
                            {
                                8 => $"(sbyte){readerName}.ReadSigned(8)",
                                16 => $"(short){readerName}.ReadSigned(16)",
                                24 => $"(int){readerName}.ReadSigned(24)",
                                32 => $"(int){readerName}.ReadSigned(32)",
                                64 => $"{readerName}.ReadSigned(64)",
                                _ => $"({SignedScalar(signedBits)}){readerName}.ReadSigned({signedBits})"
                            }
                            : $"{readerName}.ReadSigned(0)";
                    case "float":
                        return dataType.Size == 32 ? $"{readerName}.ReadFloat32()" : $"{readerName}.ReadFloat64()";
                    case "string":
                        return $"{readerName}.ReadString({dataType.Size ?? 0})";
                    default:
                        throw Unsupported($"data type '{dataType.Base}' is not supported by the compiled emitter");
                }
            }

            private string WriteCall(TypeReference type, string valueExpr, List<MSpecAttribute> attributes, bool valueIsObject = false, Scope? scope = null)
            {
                MSpecDataType dataType = type.DataType
                    ?? throw Unsupported("complex types must be written through their nested encoder");
                return WriteCall(dataType, valueExpr, attributes, valueIsObject, scope);
            }

            private string WriteCall(MSpecDataType dataType, string valueExpr, List<MSpecAttribute> attributes, bool valueIsObject = false, Scope? scope = null)
            {
                string longExpr = valueIsObject || !IsNumericLiteral(valueExpr)
                    ? $"MSpecExpressionEvaluator.ToLong({valueExpr})"
                    : valueExpr;

                if (dataType.Base == "vstring")
                {
                    if (dataType.LengthExpression is null)
                    {
                        return $"w.WriteString(MSpecCompiledOps.AsString({valueExpr}), MSpecCompiledOps.UnboundedStringBits(MSpecCompiledOps.AsString({valueExpr})));";
                    }

                    if (scope is null)
                    {
                        throw Unsupported("vstring with a length expression needs a scope to evaluate it");
                    }

                    string bitsExpr = AsLong(Eval(dataType.LengthExpression, scope, null));
                    return $"w.WriteString(MSpecCompiledOps.AsString({valueExpr}), (int)({bitsExpr}));";
                }

                string? dynamicOrder = DynamicByteOrder(attributes, scope, null);
                if (dynamicOrder is not null)
                {
                    string dynamicMethod = "WriteBODyn" + _pendingByteOrderHelpers.Count.ToString(CultureInfo.InvariantCulture);
                    _pendingByteOrderHelpers.Add(new ByteOrderHelper(dynamicMethod, string.Empty, null, dataType, dynamicOrder));
                    return $"{dynamicMethod}(w, {longExpr}, {dynamicOrder});";
                }

                string? order = FieldByteOrderOverride(attributes);
                if (order is string overrideOrder)
                {
                    string method = "WriteBO" + _pendingByteOrderHelpers.Count.ToString(CultureInfo.InvariantCulture);
                    _pendingByteOrderHelpers.Add(new ByteOrderHelper(method, overrideOrder, null, dataType));
                    return $"{method}(w, {longExpr});";
                }

                return BuildWriteStatement(dataType, valueExpr, valueIsObject) + ";";
            }

            private string BuildWriteStatement(MSpecDataType dataType, string valueExpr, bool valueIsObject)
            {
                string longExpr = valueIsObject || !IsNumericLiteral(valueExpr)
                    ? $"MSpecExpressionEvaluator.ToLong({valueExpr})"
                    : valueExpr;
                return dataType.Base switch
                {
                    "bit" => $"w.WriteBit(MSpecExpressionEvaluator.ToBool({valueExpr}))",
                    "byte" => $"w.WriteByte((byte){longExpr})",
                    "string" => $"w.WriteString(MSpecCompiledOps.AsString({valueExpr}), {dataType.Size ?? 0})",
                    "uint" => (dataType.Size ?? 0) < 8
                        ? $"w.WriteBits({longExpr}, {dataType.Size})"
                        : $"w.WriteUnsigned({longExpr}, {dataType.Size})",
                    "int" => $"w.WriteSigned({longExpr}, {dataType.Size})",
                    "float" => dataType.Size == 32
                        ? $"w.WriteFloat32((float)MSpecExpressionEvaluator.ToDouble({valueExpr}))"
                        : $"w.WriteFloat64(MSpecExpressionEvaluator.ToDouble({valueExpr}))",
                    _ => throw Unsupported($"data type '{dataType.Base}' cannot be written by the compiled emitter")
                };
            }

            private static bool IsNumericLiteral(string expr) =>
                expr.Length > 0 && (char.IsDigit(expr[0]) || expr[0] == '-') && expr.TrimEnd('L', 'l').All(c => char.IsDigit(c));

            private string? FieldByteOrderOverride(List<MSpecAttribute> attributes)
            {
                string? order = TryGetByteOrder(attributes);
                if (order is null)
                {
                    return null;
                }

                string? current = _currentByteOrderFrames.Count == 0 ? null : _currentByteOrderFrames[^1];
                if (current is not null && order == current)
                {
                    return null;
                }

                return order;
            }

            private string? DynamicByteOrder(List<MSpecAttribute> attributes, Scope? scope, string? readerName)
            {
                foreach (MSpecAttribute attribute in attributes)
                {
                    if (attribute.Name != "byteOrder")
                    {
                        continue;
                    }

                    if (TryEvalConst(attribute.Value) is { Flavor: Flavor.String })
                    {
                        return null;
                    }

                    if (scope is null)
                    {
                        throw Unsupported(
                            "byteOrder expression requires the field scope to be resolvable at this emit site "
                            + $"(attribute value: {attribute.Value})");
                    }

                    return AsString(Eval(attribute.Value, scope, readerName));
                }

                return null;
            }

            private string ApplyReadByteOrder(List<MSpecAttribute> attributes, string readExpr, string readerName, string csType, Scope scope)
            {
                string? dynamicOrder = DynamicByteOrder(attributes, scope, readerName);
                if (dynamicOrder is not null)
                {
                    string dynamicMethod = "ReadBODyn" + _pendingByteOrderHelpers.Count.ToString(CultureInfo.InvariantCulture);
                    _pendingByteOrderHelpers.Add(new ByteOrderHelper(
                        dynamicMethod, string.Empty, new ByteOrderRead(csType, readExpr), null, dynamicOrder));
                    return $"{dynamicMethod}(ref {readerName}, {dynamicOrder})";
                }

                string? order = FieldByteOrderOverride(attributes);
                if (order is null)
                {
                    return readExpr;
                }

                string method = "ReadBO" + _pendingByteOrderHelpers.Count.ToString(CultureInfo.InvariantCulture);
                _pendingByteOrderHelpers.Add(new ByteOrderHelper(method, order, new ByteOrderRead(csType, readExpr), null));
                return $"{method}(ref {readerName})";
            }

            private void EmitByteOrderHelper(ByteOrderHelper helper)
            {
                string orderSource = helper.OrderExpr is null ? $"Transport.MSpec.Runtime.ByteOrder.{helper.Order}" : "MSpecCompiledOps.ParseByteOrder(order)";
                string extraParameter = helper.OrderExpr is null ? string.Empty : ", object? order";
                if (helper.Read is ByteOrderRead read)
                {
                    Line($"private static {read.CsType} {helper.MethodName}(ref MSpecCompiledReader r{extraParameter})");
                    Open();
                    Line("Transport.MSpec.Runtime.ByteOrder saved = r.ByteOrder;");
                    Line($"r.ByteOrder = {orderSource};");
                    Line($"{read.CsType} value = {read.ReadExpr};");
                    Line("r.ByteOrder = saved;");
                    Line("return value;");
                    Close();
                    return;
                }

                Line($"private static void {helper.MethodName}(MSpecCompiledWriter w, long value{extraParameter})");
                Open();
                Line("Transport.MSpec.Runtime.ByteOrder saved = w.ByteOrder;");
                Line($"w.ByteOrder = {orderSource};");
                Line(BuildWriteStatement(helper.WriteType!, "value", valueIsObject: false) + ";");
                Line("w.ByteOrder = saved;");
                Close();
            }

            private static string? TryGetByteOrder(List<MSpecAttribute> attributes)
            {
                foreach (MSpecAttribute attribute in attributes)
                {
                    if (attribute.Name != "byteOrder")
                    {
                        continue;
                    }

                    string text = attribute.Value is LiteralExpression lit && lit.Value is string s
                        ? s
                        : attribute.Value.ToString() ?? string.Empty;
                    if (text.Contains("LITTLE", StringComparison.OrdinalIgnoreCase))
                    {
                        return "LittleEndian";
                    }

                    if (text.Contains("BIG", StringComparison.OrdinalIgnoreCase))
                    {
                        return "BigEndian";
                    }
                }

                return null;
            }

            private static byte[]? TryGetNullBytesHex(List<MSpecAttribute> attributes)
            {
                foreach (MSpecAttribute attribute in attributes)
                {
                    if (attribute.Name != "nullBytesHex")
                    {
                        continue;
                    }

                    string text = LiteralToAttributeText(attribute.Value);
                    text = text.Trim();
                    if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                    {
                        text = text.Substring(2);
                    }

                    if (text.Length % 2 != 0)
                    {
                        text = "0" + text;
                    }

                    byte[] bytes = new byte[text.Length / 2];
                    for (int i = 0; i < bytes.Length; i++)
                    {
                        bytes[i] = Convert.ToByte(text.Substring(i * 2, 2), 16);
                    }

                    return bytes;
                }

                return null;
            }

            private static string LiteralToAttributeText(Expression expression)
            {
                if (expression is LiteralExpression lit)
                {
                    switch (lit.Kind)
                    {
                        case LiteralKind.Integer:
                        case LiteralKind.Hex:
                            return Convert.ToInt64(lit.Value, CultureInfo.InvariantCulture)
                                .ToString(CultureInfo.InvariantCulture);
                        case LiteralKind.Float:
                            return Convert.ToDouble(lit.Value, CultureInfo.InvariantCulture)
                                .ToString(CultureInfo.InvariantCulture);
                        case LiteralKind.Boolean:
                            return (bool)lit.Value ? "True" : "False";
                        case LiteralKind.String:
                            return lit.Value as string ?? string.Empty;
                        default:
                            return lit.Value?.ToString() ?? string.Empty;
                    }
                }

                return expression.ToString() ?? string.Empty;
            }

            private static bool ReferencesReadBuffer(Expression expression)
            {
                switch (expression)
                {
                    case IdentifierExpression id:
                        return id.Name == "readBuffer";
                    case FieldAccessExpression fa:
                        return ReferencesReadBuffer(fa.Target);
                    case BinaryExpression bin:
                        return ReferencesReadBuffer(bin.Left) || ReferencesReadBuffer(bin.Right);
                    case UnaryExpression un:
                        return ReferencesReadBuffer(un.Operand);
                    case ConditionalExpression cond:
                        return ReferencesReadBuffer(cond.Condition)
                               || ReferencesReadBuffer(cond.TrueExpression)
                               || ReferencesReadBuffer(cond.FalseExpression);
                    case FunctionCallExpression fc:
                        return fc.Arguments.Any(ReferencesReadBuffer);
                    case GroupedExpression grp:
                        return ReferencesReadBuffer(grp.Inner);
                    case StringWrappedExpression sw:
                        return ReferencesReadBuffer(sw.Inner);
                    default:
                        return false;
                }
            }

            private void EmitTypeByteOrder(string target, ComplexTypeDefinition def)
            {
                string? order = TryGetByteOrder(def.Attributes);
                Line($"{target}.ByteOrder = Transport.MSpec.Runtime.ByteOrder.{order ?? "BigEndian"};");
            }

            private string? EmitByteOrderEnter(string target, ComplexTypeDefinition def)
            {
                string? order = TryGetByteOrder(def.Attributes);
                if (order is null)
                {
                    return null;
                }

                string saved = Local("bo", def.Name);
                Line($"Transport.MSpec.Runtime.ByteOrder {saved} = {target}.ByteOrder;");
                Line($"{target}.ByteOrder = Transport.MSpec.Runtime.ByteOrder.{order};");
                return saved;
            }

            private void EmitByteOrderExit(string target, string? saved)
            {
                if (saved is not null)
                {
                    Line($"{target}.ByteOrder = {saved};");
                }
            }

            private void PushByteOrderFrame(ComplexTypeDefinition def)
            {
                string? parent = _currentByteOrderFrames.Count == 0 ? null : _currentByteOrderFrames[^1];
                _currentByteOrderFrames.Add(TryGetByteOrder(def.Attributes) ?? parent);
            }

            private void EmitEntryByteOrder(string target, ComplexTypeDefinition def)
            {
                string? order = TryGetByteOrder(def.Attributes);
                Line(order is null
                    ? $"{target}.ByteOrder = rootByteOrder ?? Transport.MSpec.Runtime.ByteOrder.BigEndian;"
                    : $"{target}.ByteOrder = Transport.MSpec.Runtime.ByteOrder.{order};");
            }

            private string NestedArgs(TypeReference reference, Scope scope, string? readerName, bool forDecode, bool forLen = false)
            {
                if (reference.ComplexTypeName is null || !_types.TryGetValue(reference.ComplexTypeName, out ComplexTypeDefinition? def))
                {
                    return forLen ? string.Empty : ", staticCall";
                }

                List<Argument> parameters = ParametersOf(def);
                List<string> args = new();
                for (int i = 0; i < parameters.Count; i++)
                {
                    string name = parameters[i].Name;
                    if (forLen)
                    {
                        if (i < reference.Parameters.Count && IsLengthScopeEvaluable(reference.Parameters[i], scope))
                        {
                            ExResult declaredArg = Eval(reference.Parameters[i], scope, null);
                            args.Add(CastToParameter(declaredArg, parameters[i].Type));
                            continue;
                        }

                        args.Add(LenArgumentFor(parameters[i], scope));
                        continue;
                    }

                    Expression? expr = i < reference.Parameters.Count ? reference.Parameters[i] : null;
                    if (expr is null)
                    {
                        args.Add(TypedDefault(parameters[i].Type));
                        continue;
                    }

                    ExResult value = Eval(expr, scope, readerName);
                    args.Add(CastToParameter(value, parameters[i].Type));
                }

                if (TypeNeedsLastItem(reference.ComplexTypeName))
                {
                    args.Add(LastItemValue(scope));
                }

                if (!forLen)
                {
                    args.Add("staticCall");
                }

                return args.Count == 0 ? string.Empty : ", " + string.Join(", ", args);
            }

            private bool IsLengthScopeEvaluable(Expression expression, Scope scope) => expression switch
            {
                LiteralExpression => true,
                IdentifierExpression id => scope.Lookup(id.Name) is not null,
                ArrayLoopTypeExpression loop => scope.Lookup(loop.Value) is not null,
                BinaryExpression bin => IsLengthScopeEvaluable(bin.Left, scope)
                    && IsLengthScopeEvaluable(bin.Right, scope),
                UnaryExpression un => IsLengthScopeEvaluable(un.Operand, scope),
                ConditionalExpression cond => IsLengthScopeEvaluable(cond.Condition, scope)
                    && IsLengthScopeEvaluable(cond.TrueExpression, scope)
                    && IsLengthScopeEvaluable(cond.FalseExpression, scope),
                GroupedExpression grp => IsLengthScopeEvaluable(grp.Inner, scope),
                StringWrappedExpression wrapped => IsLengthScopeEvaluable(wrapped.Inner, scope),
                CastExpression cast => IsLengthScopeEvaluable(cast.Target, scope),
                _ => false
            };

            private string NestedArgsForTypeName(string typeName, Scope scope)
            {
                if (!_types.TryGetValue(typeName, out ComplexTypeDefinition? def))
                {
                    return string.Empty;
                }

                List<Argument> parameters = ParametersOf(def);
                bool needsLastItem = TypeNeedsLastItem(typeName);
                if (parameters.Count == 0 && !needsLastItem)
                {
                    return string.Empty;
                }

                List<string> args = new();
                foreach (Argument arg in parameters)
                {
                    args.Add(LenArgumentFor(arg, scope));
                }

                if (needsLastItem)
                {
                    args.Add(LastItemValue(scope));
                }

                return args.Count == 0 ? string.Empty : ", " + string.Join(", ", args);
            }

            private string LenArgumentFor(Argument arg, Scope scope)
            {
                TypeReference? declared = ResolveFieldType(arg.Name);
                if (declared is null && scope.Lookup(arg.Name) is { IsParameter: true })
                {
                    return ParamName(arg.Name);
                }

                if (declared is not null)
                {
                    bool complexDict = declared.IsComplex && !_enums.ContainsKey(declared.ComplexTypeName!);
                    string raw = complexDict
                        ? $"MSpecCompiledOps.GetDict(values, \"{arg.Name}\")"
                        : $"MSpecCompiledOps.Get(values, \"{arg.Name}\")";
                    return CastToParameter(new ExResult(raw, complexDict ? Flavor.Dict : Flavor.Object, declared.ComplexTypeName), arg.Type);
                }

                return TypedDefault(arg.Type);
            }

            private string TypedDefault(TypeReference type)
            {
                if (type.IsComplex)
                {
                    return _enums.ContainsKey(type.ComplexTypeName!) ? "string.Empty" : "null";
                }

                MSpecDataType dataType = type.DataType!;
                if (dataType.Base is "string" or "vstring")
                {
                    return "string.Empty";
                }

                if (dataType.Base == "bit")
                {
                    return "false";
                }

                string cs = CsTypeScalar(dataType);
                return cs switch
                {
                    "byte" => "(byte)0",
                    "ushort" => "(ushort)0",
                    "uint" => "(uint)0",
                    "ulong" => "(ulong)0",
                    "sbyte" => "(sbyte)0",
                    "short" => "(short)0",
                    "int" => "(int)0",
                    "float" => "0f",
                    "double" => "0d",
                    _ => "0L"
                };
            }

            private string LenArgsFor(string typeName)
            {
                if (!_types.TryGetValue(typeName, out ComplexTypeDefinition? def))
                {
                    return string.Empty;
                }

                List<Argument> parameters = ParametersOf(def);
                if (parameters.Count == 0)
                {
                    return TypeNeedsLastItem(typeName) ? ", false" : string.Empty;
                }

                throw Unsupported(
                    $"type '{typeName}' declares parameters and is used as an ARRAY_SIZE_IN_BYTES element; "
                    + "parameter threading through the length sum is not implemented (pilot surface)");
            }

            private string CastToParameter(ExResult value, TypeReference parameterType)
            {
                if (parameterType.IsComplex && _enums.ContainsKey(parameterType.ComplexTypeName!))
                {
                    return AsString(value);
                }

                if (parameterType.IsComplex)
                {
                    return $"({AsObject(value)} as Dictionary<string, object>)";
                }

                if (parameterType.DataType is not null && parameterType.DataType.Base == "string")
                {
                    return AsString(value);
                }

                if (parameterType.DataType is not null && parameterType.DataType.Base == "bit")
                {
                    return AsBool(value);
                }

                string cs = ParameterCsType(parameterType);
                return cs switch
                {
                    "byte" => $"(byte){AsLong(value)}",
                    "ushort" => $"(ushort){AsLong(value)}",
                    "uint" => $"(uint){AsLong(value)}",
                    "ulong" => $"(ulong){AsLong(value)}",
                    "sbyte" => $"(sbyte){AsLong(value)}",
                    "short" => $"(short){AsLong(value)}",
                    "int" => $"(int){AsLong(value)}",
                    "float" => $"(float)MSpecExpressionEvaluator.ToDouble({AsObject(value)})",
                    "double" => $"MSpecExpressionEvaluator.ToDouble({AsObject(value)})",
                    _ => AsLong(value)
                };
            }

            private string ParameterSignature(List<Argument> parameters, bool forDecode, bool needsLastItem = false)
            {
                List<string> parts = new();
                foreach (Argument arg in parameters)
                {
                    string cs = ParameterCsType(arg.Type);
                    string name = ParamName(arg.Name);
                    parts.Add($"{cs} {name}");
                }

                if (needsLastItem)
                {
                    parts.Add("bool " + LastItemParamName);
                }

                return parts.Count == 0 ? string.Empty : ", " + string.Join(", ", parts);
            }

            private static string DecStaticCallParameter(string signature) =>
                signature + ", Func<string, object?[], object?>? staticCall";

            private string ArgList(List<Argument> parameters, bool forDecode, bool needsLastItem = false, string lastItem = "false")
            {
                List<string> parts = new();
                foreach (Argument arg in parameters)
                {
                    parts.Add(ParamName(arg.Name));
                }

                if (needsLastItem)
                {
                    parts.Add(lastItem);
                }

                string args = parts.Count == 0 ? string.Empty : ", " + string.Join(", ", parts);
                return forDecode ? args : args + ", staticCall";
            }

            private void DeclareParameters(Scope scope, List<Argument> parameters, bool needsLastItem = false)
            {
                foreach (Argument arg in parameters)
                {
                    string cs = ParameterCsType(arg.Type);
                    Flavor flavor = cs switch
                    {
                        "bool" => Flavor.Bool,
                        "string" => Flavor.String,
                        "Dictionary<string, object>?" => Flavor.Dict,
                        _ => Flavor.Numeric
                    };
                    scope.Declare(arg.Name, new Sym(ParamName(arg.Name), flavor, arg.Type.IsComplex && flavor == Flavor.Dict ? arg.Type.ComplexTypeName : null, isParameter: true));
                }

                if (needsLastItem)
                {
                    scope.Declare(LastItemName, new Sym(LastItemParamName, Flavor.Bool, isParameter: true));
                }
            }

            private string ParameterCsType(TypeReference type)
            {
                if (type.IsComplex)
                {
                    if (_enums.ContainsKey(type.ComplexTypeName!))
                    {
                        return "string";
                    }

                    return "Dictionary<string, object>?";
                }

                MSpecDataType dataType = type.DataType!;
                return CsTypeScalar(dataType);
            }

            private string CsTypeFor(TypeReference type)
            {
                if (!type.IsComplex)
                {
                    return CsTypeScalar(type.DataType!);
                }

                return _enums.ContainsKey(type.ComplexTypeName!) ? "object?" : "Dictionary<string, object?>";
            }

            private string CsTypeScalar(TypeReference type) => CsTypeScalar(type.DataType!);

            private static string CsTypeScalar(MSpecDataType dataType) => dataType.Base switch
            {
                "bit" => "bool",
                "byte" => "byte",
                "uint" => dataType.Size is int unsignedBits ? UnsignedScalar(unsignedBits) : "long",
                "int" => dataType.Size is int signedBits ? SignedScalar(signedBits) : "long",
                "float" => dataType.Size == 32 ? "float" : "double",
                "string" => "string",
                "vstring" => "string",
                "uint8" => "byte",
                _ => throw new NotSupportedException($"data type '{dataType.Base}' has no C# scalar mapping")
            };

            private static string UnsignedScalar(int bits) => bits switch
            {
                <= 8 => "byte",
                <= 16 => "ushort",
                <= 32 => "uint",
                _ => "ulong"
            };

            private static string SignedScalar(int bits) => bits switch
            {
                <= 8 => "sbyte",
                <= 16 => "short",
                <= 32 => "int",
                _ => "long"
            };

            private static Flavor FlavorOf(MSpecDataType type) => type.Base switch
            {
                "bit" => Flavor.Bool,
                "string" => Flavor.String,
                "vstring" => Flavor.String,
                _ => Flavor.Numeric
            };

            private static Flavor FlavorOf(TypeReference type)
            {
                if (type.IsComplex)
                {
                    return Flavor.Dict;
                }

                return type.DataType!.Base switch
                {
                    "bit" => Flavor.Bool,
                    "string" => Flavor.String,
                    _ => Flavor.Numeric
                };
            }

            private static long DataTypeBits(MSpecDataType dataType) => dataType.Base switch
            {
                "bit" => 1,
                "byte" => 8,
                "int" or "uint" or "float" or "string" => dataType.Size ?? 0,
                _ => 0
            };

            private static int DataTypeBytes(MSpecDataType dataType)
            {
                long bits = DataTypeBits(dataType);
                if (bits <= 0 || bits % 8 != 0)
                {
                    throw new NotSupportedException(
                        $"checksum field width {bits} bit(s) is not byte aligned; deferred backfill needs whole bytes");
                }

                return (int)(bits / 8);
            }

            private static bool ReferencesLengthInBytes(Expression expression)
            {
                switch (expression)
                {
                    case IdentifierExpression id:
                        return id.Name == "lengthInBytes";
                    case FieldAccessExpression fa:
                        return fa.Member == "lengthInBytes" || ReferencesLengthInBytes(fa.Target);
                    case BinaryExpression bin:
                        return ReferencesLengthInBytes(bin.Left) || ReferencesLengthInBytes(bin.Right);
                    case UnaryExpression un:
                        return ReferencesLengthInBytes(un.Operand);
                    case ConditionalExpression cond:
                        return ReferencesLengthInBytes(cond.Condition)
                               || ReferencesLengthInBytes(cond.TrueExpression)
                               || ReferencesLengthInBytes(cond.FalseExpression);
                    case FunctionCallExpression fc:
                        return fc.Arguments.Any(ReferencesLengthInBytes);
                    case GroupedExpression grp:
                        return ReferencesLengthInBytes(grp.Inner);
                    case StringWrappedExpression sw:
                        return ReferencesLengthInBytes(sw.Inner);
                    default:
                        return false;
                }
            }

            private static List<Argument> ParametersOf(ComplexTypeDefinition def) => def switch
            {
                TypeDefinition td => td.Parameters,
                DiscriminatedTypeDefinition dtd => dtd.Parameters,
                DataIoDefinition dio => dio.Parameters,
                _ => new List<Argument>()
            };

            private static List<FieldDefinition> FieldsOf(ComplexTypeDefinition def) => def switch
            {
                TypeDefinition td => td.Fields,
                DiscriminatedTypeDefinition dtd => dtd.Fields,
                _ => new List<FieldDefinition>()
            };

            private static string DiscriminatorKey(VariableLiteral literal) =>
                literal.Path.Count > 0 ? literal.Path[^1] : literal.Name;

            private List<string> ComputeReachable(string rootTypeName)
            {
                List<string> ordered = new();
                HashSet<string> seen = new(StringComparer.Ordinal);
                Queue<string> queue = new();
                queue.Enqueue(rootTypeName);
                seen.Add(rootTypeName);

                while (queue.Count > 0)
                {
                    string name = queue.Dequeue();
                    if (!_types.TryGetValue(name, out ComplexTypeDefinition? def))
                    {
                        throw Unsupported($"type reference '{name}' is not defined in the corpus");
                    }

                    ordered.Add(name);
                    foreach (FieldDefinition field in AllFields(def))
                    {
                        foreach (TypeReference reference in ReferencedTypes(field))
                        {
                            if (reference.ComplexTypeName is string complex
                                && !seen.Contains(complex)
                                && _types.ContainsKey(complex)
                                && !_enums.ContainsKey(complex))
                            {
                                seen.Add(complex);
                                queue.Enqueue(complex);
                            }
                        }
                    }
                }

                return ordered;
            }

            private static IEnumerable<FieldDefinition> AllFields(ComplexTypeDefinition def)
            {
                foreach (FieldDefinition field in FieldsOf(def))
                {
                    foreach (FieldDefinition nested in AllFieldsOf(field))
                    {
                        yield return nested;
                    }
                }
            }

            private static IEnumerable<FieldDefinition> AllFieldsOf(FieldDefinition field)
            {
                yield return field;
                if (field is not TypeSwitchField typeSwitch)
                {
                    yield break;
                }

                foreach (TypeSwitchCase caseStmt in typeSwitch.Cases)
                {
                    foreach (FieldDefinition caseField in caseStmt.Fields)
                    {
                        foreach (FieldDefinition nested in AllFieldsOf(caseField))
                        {
                            yield return nested;
                        }
                    }
                }
            }

            private static IEnumerable<TypeReference> ReferencedTypes(FieldDefinition field)
            {
                switch (field)
                {
                    case SimpleField sf:
                        yield return sf.Type;
                        break;
                    case ConstField cf:
                        yield return cf.Type;
                        break;
                    case OptionalField of:
                        yield return of.Type;
                        break;
                    case ArrayField af:
                        yield return af.Type;
                        break;
                    case DiscriminatorField df:
                        yield return df.Type;
                        break;
                    case EnumField ef:
                        yield return ef.Type;
                        break;
                    case VirtualField vf:
                        yield return vf.Type;
                        break;
                    case PeekField pf:
                        yield return pf.Type;
                        break;
                    case ManualField mf:
                        yield return mf.Type;
                        break;
                    case ManualArrayField maf:
                        yield return maf.Type;
                        break;
                    case AssertField assf:
                        yield return assf.Type;
                        break;
                    case AbstractField abs:
                        yield return abs.Type;
                        break;
                }
            }

            private void Declare(Scope scope, FieldDefinition field, Sym sym, bool enabled)
            {
                if (!enabled)
                {
                    return;
                }

                string name = FieldNameOf(field) ?? string.Empty;
                if (name.Length > 0)
                {
                    scope.Declare(name, sym);
                }
            }

            private static string Describe(FieldDefinition field) => field.GetType().Name;

            private void PushFieldTypes(List<FieldDefinition> fields)
            {
                Dictionary<string, FieldDefinition> map = new(StringComparer.Ordinal);
                CollectFieldTypes(fields, map);
                _fieldTypeFrames.Add(map);
            }

            private void CollectFieldTypes(List<FieldDefinition> fields, Dictionary<string, FieldDefinition> map)
            {
                foreach (FieldDefinition field in fields)
                {
                    if (field is TypeSwitchField typeSwitch)
                    {
                        foreach (TypeSwitchCase caseStmt in typeSwitch.Cases)
                        {
                            CollectFieldTypes(caseStmt.Fields, map);
                        }

                        continue;
                    }

                    string? name = FieldNameOf(field);
                    if (name is not null && !map.ContainsKey(name))
                    {
                        map[name] = field;
                    }
                }
            }

            private static string? FieldNameOf(FieldDefinition field) => field switch
            {
                SimpleField sf => sf.Name,
                ConstField cf => cf.Name,
                ImplicitField imf => imf.Name,
                DiscriminatorField df => df.Name,
                VirtualField vf => vf.Name,
                ArrayField af => af.Name,
                ChecksumField chf => chf.Name,
                EnumField ef => ef.Name,
                OptionalField of => of.Name,
                PeekField pf => pf.Name,
                ManualField mf => mf.Name,
                ManualArrayField maf => maf.Name,
                _ => null
            };

            private static TypeReference? TypeOf(FieldDefinition field) => field switch
            {
                SimpleField sf => sf.Type,
                ConstField cf => cf.Type,
                DiscriminatorField df => df.Type,
                ImplicitField imf => new TypeReference { DataType = imf.Type },
                VirtualField vf => vf.Type,
                ArrayField af => af.Type,
                EnumField ef => ef.Type,
                OptionalField of => of.Type,
                PeekField pf => pf.Type,
                ManualField mf => mf.Type,
                ManualArrayField maf => maf.Type,
                _ => null
            };

            private FieldDefinition? ResolveField(string name)
            {
                for (int i = _fieldTypeFrames.Count - 1; i >= 0; i--)
                {
                    if (_fieldTypeFrames[i].TryGetValue(name, out FieldDefinition? field))
                    {
                        return field;
                    }
                }

                return null;
            }

            private TypeReference? ResolveFieldType(string name) =>
                ResolveField(name) is FieldDefinition field ? TypeOf(field) : null;

            private static string Escape(string text) => text.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "\\r").Replace("\n", "\\n");

            private static string ParamName(string name) => "p_" + Sanitize(name);

            private static bool IsChecksumVerifiedAtGenerationTime(ChecksumField field)
            {
                Ast.Attribute? verify = MSpecFramePlane.Find(field.Attributes, MSpecFramePlane.VerifyAttributeName);
                if (verify is null)
                {
                    return true;
                }

                return !MSpecFramePlane.TryGetBooleanLiteral(verify.Value, out bool value) || value;
            }

            private string Local(string prefix, string hint)
            {
                _localId++;
                return prefix + _localId.ToString(CultureInfo.InvariantCulture) + "_" + Sanitize(hint);
            }

            private static string Sanitize(string text)
            {
                StringBuilder sb = new(text.Length);
                foreach (char c in text)
                {
                    sb.Append(char.IsLetterOrDigit(c) || c == '_' ? c : '_');
                }

                string result = sb.ToString();
                return result.Length == 0 ? "v" : result;
            }

            private NotSupportedException Unsupported(string message) =>
                new($"{_request.ClassName} (root '{_request.RootTypeName}'): {message}");


            private void Line(string text)
            {
                if (text.Length == 0)
                {
                    _sb.Append('\n');
                    return;
                }

                _sb.Append(' ', _indent * 4);
                _sb.Append(text);
                _sb.Append('\n');
            }

            private void Open()
            {
                Line("{");
                _indent++;
            }

            private void AppendReindented(string text, int renderedIndent)
            {
                if (renderedIndent == _indent || text.Length == 0)
                {
                    _sb.Append(text);
                    return;
                }

                int from = renderedIndent * 4;
                int to = _indent * 4;
                int start = 0;
                while (start < text.Length)
                {
                    int end = text.IndexOf('\n', start);
                    int length = (end < 0 ? text.Length : end) - start;
                    if (length > 0)
                    {
                        _sb.Append(' ', to);
                        string line = text.Substring(start, length);
                        _sb.Append(length > from ? line.Substring(from) : line.TrimStart(' '));
                        _sb.Append('\n');
                    }
                    else
                    {
                        _sb.Append('\n');
                    }

                    if (end < 0)
                    {
                        return;
                    }

                    start = end + 1;
                }
            }

            private void Close(string suffix = "")
            {
                _indent--;
                Line("}" + suffix);
            }
        }
    }

}

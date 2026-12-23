using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using Transport.MSpec.Ast;
using Transport.MSpec.Parser;

namespace Transport.MSpec.CodeGen
{
    /// <summary>
    ///     "编译式 codec" 生成通道的接线：把语料编译成**逐字段展开的 C# 代码**，
    ///     产出 <c>Dec_/Enc_/Len_</c> 方法 + 成帧探针 + 自注册描述符。
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         与另两条通道并存的第三条：
    ///         <list type="bullet">
    ///             <item>Manual —— 只在协议工程里产出 Resources 类；</item>
    ///             <item>MspecProtocolCodec —— 产出 <c>Generated{Name}Codec</c> 包装（仍走运行期引擎）；</item>
    ///             <item><b>Compiled</b> —— 产出真正的 codec 实现（运行期**不进**引擎）。</item>
    ///         </list>
    ///         切换靠 msbuild 可见属性 <c>MSpecCompiledCodec</c>（<c>"命名空间|类名|根类型名"</c>），
    ///         因此既有 88 条生成路径零改动。
    ///     </para>
    ///     <para>
    ///         netstandard2.0 分析器里能不能跑 ANTLR？**能** —— 本工程早已链入
    ///         <c>MSpecParser</c> + <c>Antlr4.Runtime.Standard</c>，并从同一批 <c>.g4</c> 现生成词法/语法分析器
    ///         （W1 强类型通道就用它）。
    ///     </para>
    /// </remarks>
    public partial class MSpecCodeGenerator
    {
        internal const string CompiledOptionName = "MSpecCompiledCodec";

        private static readonly DiagnosticDescriptor CompiledParseError = new(
            "MSPEC020",
            "MSpec compiled mode: parse failed",
            "MSpecCompiledCodec is enabled but the corpus failed to parse: {0}",
            "MSpecCodeGen",
            DiagnosticSeverity.Error,
            isEnabledByDefault: true);

        private static readonly DiagnosticDescriptor CompiledEmitError = new(
            "MSPEC021",
            "MSpec compiled mode: emission failed",
            "Compiled codec emission aborted: {0}",
            "MSpecCodeGen",
            DiagnosticSeverity.Error,
            isEnabledByDefault: true);

        private static readonly DiagnosticDescriptor CompiledSummary = new(
            "MSPEC022",
            "MSpec compiled mode: codec emitted",
            "Compiled codec: {0}",
            "MSpecCodeGen",
            DiagnosticSeverity.Info,
            isEnabledByDefault: true);

        private static readonly DiagnosticDescriptor CompiledNote = new(
            "MSPEC023",
            "MSpec compiled mode: skipped construct",
            "{0}",
            "MSpecCodeGen",
            DiagnosticSeverity.Info,
            isEnabledByDefault: true);

        internal static bool TryGetCompiledOptions(AnalyzerConfigOptions options, out MSpecCompiledRequest request)
        {
            request = new MSpecCompiledRequest();
            if (options is null
                || !options.TryGetValue("build_property." + CompiledOptionName, out string? raw)
                || string.IsNullOrWhiteSpace(raw))
            {
                return false;
            }

            string[] parts = raw.Split('|');
            if (parts.Length < 3)
            {
                return false;
            }

            request.Namespace = parts[0].Trim();
            request.ClassName = parts[1].Trim();

            foreach (string rootName in parts[2].Split(','))
            {
                string trimmed = rootName.Trim();
                if (trimmed.Length > 0)
                {
                    request.RootTypeNames.Add(trimmed);
                }
            }

            request.RootTypeName = request.RootTypeNames.Count > 0 ? request.RootTypeNames[0] : string.Empty;
            request.EmitFrameProbes = true;
            for (int i = 3; i < parts.Length; i++)
            {
                string option = parts[i].Trim();
                if (option.Length == 0)
                {
                    continue;
                }

                if (string.Equals(option, "noprobes", StringComparison.OrdinalIgnoreCase))
                {
                    request.EmitFrameProbes = false;
                }
                else if (option.StartsWith("key=", StringComparison.OrdinalIgnoreCase))
                {
                    string[] keyParts = option.Substring("key=".Length).Split('=');
                    if (keyParts.Length != 2
                        || keyParts[0].Trim().Length == 0
                        || keyParts[1].Trim().Length == 0)
                    {
                        request.OptionError =
                            $"MSpecCompiledCodec option '{option}' must be 'key=<rootType>=<codecKey>'";
                        continue;
                    }

                    request.RootKeys[keyParts[0].Trim()] = keyParts[1].Trim();
                }
            }

            return request.Namespace.Length > 0
                && request.ClassName.Length > 0
                && request.RootTypeNames.Count > 0;
        }

        private static bool GenerateCompiled(
            GeneratorExecutionContext context,
            List<AdditionalText> mspecFiles,
            MSpecCompiledRequest request)
        {
            if (request.OptionError is { Length: > 0 } optionError)
            {
                context.ReportDiagnostic(Diagnostic.Create(CompiledEmitError, Location.None, optionError));
                return false;
            }

            List<(string Path, string Text)> sources = new();
            foreach (AdditionalText file in mspecFiles.OrderBy(f => f.Path, StringComparer.Ordinal))
            {
                string? text = file.GetText()?.ToString();
                if (text is { Length: > 0 })
                {
                    sources.Add((file.Path, text));
                }
            }

            if (sources.Count == 0)
            {
                context.ReportDiagnostic(Diagnostic.Create(CompiledEmitError, Location.None,
                    "no mspec AdditionalFiles were supplied to the project"));
                return false;
            }

            List<(string Path, MSpecFile File)> corpora = new();
            List<MSpecCorpusTypeDuplicate> mergedDuplicates = new();
            if (sources.Count > 1)
            {
                foreach ((string path, string text) in sources)
                {
                    MSpecFile single;
                    try
                    {
                        single = new MSpecParser().ParseAll(new[] { text });
                    }
                    catch (Exception ex)
                    {
                        context.ReportDiagnostic(Diagnostic.Create(CompiledParseError, Location.None,
                            $"{System.IO.Path.GetFileName(path)}: {ex.Message}"));
                        return false;
                    }

                    corpora.Add((path, single));
                }

                foreach (MSpecCorpusTypeDuplicate duplicate in MSpecCorpusTypeDuplicates.Scan(corpora))
                {
                    if (!duplicate.IsEquivalent)
                    {
                        context.ReportDiagnostic(Diagnostic.Create(CompiledEmitError, Location.None,
                            $"type '{duplicate.Duplicate.Name}' is defined by two corpora of this project "
                            + $"({System.IO.Path.GetFileName(duplicate.KeptPath)} and {System.IO.Path.GetFileName(duplicate.DuplicatePath)}) "
                            + "with different shapes; the compiled channel refuses silently picking one (ADR-0012 multi-corpus rule)"));
                        return false;
                    }

                    mergedDuplicates.Add(duplicate);
                }
            }

            MSpecFile merged;
            try
            {
                merged = new MSpecParser().ParseAll(
                    sources.Select(s => s.Text).ToList(),
                    (kept, duplicate) => MSpecTypeShapeComparer.AreEquivalent(kept, duplicate));
            }
            catch (Exception ex)
            {
                context.ReportDiagnostic(Diagnostic.Create(CompiledParseError, Location.None, ex.Message));
                return false;
            }

            foreach (MSpecCorpusTypeDuplicate duplicate in mergedDuplicates)
            {
                context.ReportDiagnostic(Diagnostic.Create(CompiledNote, Location.None,
                    $"type '{duplicate.Duplicate.Name}' is defined identically by "
                    + $"{System.IO.Path.GetFileName(duplicate.KeptPath)} and "
                    + $"{System.IO.Path.GetFileName(duplicate.DuplicatePath)}; the compiled channel emits one definition"));
            }

            try
            {
                MSpecCompiledEmission emission = MSpecCompiledEmitter.Emit(merged, request);

                if (emission.Findings.Count > 0)
                {
                    foreach (string note in emission.Notes)
                    {
                        context.ReportDiagnostic(Diagnostic.Create(CompiledNote, Location.None, note));
                    }

                    const int MaxFindings = 50;
                    for (int i = 0; i < emission.Findings.Count && i < MaxFindings; i++)
                    {
                        context.ReportDiagnostic(Diagnostic.Create(CompiledEmitError, Location.None, emission.Findings[i]));
                    }

                    if (emission.Findings.Count > MaxFindings)
                    {
                        context.ReportDiagnostic(Diagnostic.Create(CompiledEmitError, Location.None,
                            $"{request.ClassName}: {emission.Findings.Count - MaxFindings} more unsupported construct(s) "
                            + $"not listed (first {MaxFindings} of {emission.Findings.Count} are above)"));
                    }

                    return false;
                }

                context.AddSource(emission.HintName, SourceText.From(emission.Code, Encoding.UTF8));

                foreach (string note in emission.Notes)
                {
                    context.ReportDiagnostic(Diagnostic.Create(CompiledNote, Location.None, note));
                }

                context.ReportDiagnostic(Diagnostic.Create(CompiledSummary, Location.None,
                    $"{request.ClassName} for root '{request.RootTypeName}' ({emission.Code.Length} chars)"));
                return true;
            }
            catch (NotSupportedException ex)
            {
                context.ReportDiagnostic(Diagnostic.Create(CompiledEmitError, Location.None, ex.Message));
                return false;
            }
            catch (Exception ex)
            {
                context.ReportDiagnostic(Diagnostic.Create(CompiledEmitError, Location.None, ex.ToString()));
                return false;
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.CodeAnalysis;
using Transport.MSpec.Ast;
using Transport.MSpec.Parser;
using Transport.MSpec.Server;

namespace Transport.MSpec.CodeGen
{
    /// <summary>
    ///     服务端声明面的**构建期**闸（第三条生成式判据：删掉语料里的类型 ⇒ 构建 fail-fast）。
    ///     <para>
    ///         做法与 <c>jsonWire</c> / <c>htmlWire</c> 的解析期闸同源：语料里的属性名位是泛化面，
    ///         文法不拒绝任何拼错/错位/悬空引用，所以「声明引用的类型不存在」「字段改名」
    ///         「effect 不在词表」必须在编译期报错，而不是等到运行期解不出帧。
    ///     </para>
    ///     <para>
    ///         校验本身不另写一套解析器：走链进本工程的 <see cref="MSpecParser"/>（与引擎同一份源码），
    ///         与运行期 <see cref="MSpecServerDeclaration.LoadEmbedded"/> 共用
    ///         <see cref="MSpecServerDeclaration.BuildAll"/>（= 每个 profile 各跑一次 <c>Build</c>），
    ///         两边口径不可能漂移。
    ///     </para>
    ///     <para>
    ///         跨文件引用（声明文件引用同族协议语料的类型）要求工程把**两份** mspec 都设为
    ///         <c>AdditionalFiles</c>；本闸把工程内所有 mspec 合并成一份 AST 再校验。
    ///     </para>
    /// </summary>
    public partial class MSpecCodeGenerator
    {
        private static readonly DiagnosticDescriptor ServerDeclarationError = new(
            "MSPEC100",
            "MSpec server declaration error",
            "{0}",
            "MSpecCodeGen",
            DiagnosticSeverity.Error,
            isEnabledByDefault: true);

        private static HashSet<string> ValidateServerDeclarations(GeneratorExecutionContext context, List<AdditionalText> mspecFiles)
        {
            HashSet<string> declarationPaths = new(StringComparer.OrdinalIgnoreCase);
            List<KeyValuePair<string, string>> corpus = new();

            foreach (AdditionalText mspecFile in mspecFiles)
            {
                string? content = mspecFile.GetText()?.ToString();
                if (string.IsNullOrWhiteSpace(content))
                {
                    continue;
                }

                corpus.Add(new KeyValuePair<string, string>(Path.GetFileName(mspecFile.Path), content!));
                if (DeclaresServerProfileTextually(content!))
                {
                    declarationPaths.Add(mspecFile.Path);
                }
            }

            if (declarationPaths.Count == 0)
            {
                return declarationPaths;
            }

            MSpecParser parser = new();
            MSpecFile? merged = null;
            try
            {
                foreach (KeyValuePair<string, string> file in corpus)
                {
                    merged = parser.ParseAndMerge(file.Value, merged);
                }
            }
            catch (Exception exception)
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    ServerDeclarationError,
                    Location.None,
                    "服务端声明与语料合并解析失败：" + exception.Message));
                return declarationPaths;
            }

            try
            {
                MSpecServerDeclaration.BuildAll(merged!);
            }
            catch (MSpecServerDeclarationException exception)
            {
                foreach (string error in exception.Errors)
                {
                    context.ReportDiagnostic(Diagnostic.Create(ServerDeclarationError, Location.None, error));
                }
            }

            return declarationPaths;
        }

        private static bool DeclaresServerProfileTextually(string content)
        {
            string[] lines = content.Split('\n');
            foreach (string rawLine in lines)
            {
                string line = rawLine.Trim();
                if (!line.StartsWith(MSpecServerDeclaration.ProfileAttributeName, StringComparison.Ordinal))
                {
                    continue;
                }

                string rest = line[MSpecServerDeclaration.ProfileAttributeName.Length..].TrimStart();
                if (rest.StartsWith("=", StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }
    }
}

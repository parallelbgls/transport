using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Transport.MSpec.Compiled;
using Xunit;

namespace Transport.MSpec.Tests.CodeGen
{
    internal static class EmittedCodeHarness
    {
        private static int _counter;

        /// <summary>把生成源码编成程序集（0 错误才返回；否则异常里带全部错误诊断）。</summary>
        /// <remarks>
        ///     <para>
        ///         🔴 必须在**两条**上同时约束，缺一条都会进程级 <c>Stack overflow</c>（整个 testhost 直接死，
        ///         套件剩下的用例全部丢失，输出还显示「0 失败」）：
        ///         ① 编译跑在**大栈线程**上；
        ///         ② 该编译必须**单线程**（<c>concurrentBuild: false</c>）。
        ///     </para>
        ///     <para>
        ///         ② 的理由：Roslyn 的 <c>concurrentBuild</c> **默认为 true**，它把每个方法体分派给**线程池**
        ///         线程编译，而线程池线程的栈是运行时默认的 1 MB —— 与①给本线程多大的栈**完全无关**。
        ///     </para>
        ///     <para>
        ///         为什么 1 MB 不够：发射器把一个 <c>typeSwitch</c> 的 case 表发成一条 **<c>else if</c> 链**
        ///         （每个 case 一层），而 Roslyn 对 <c>else if</c> 链的**绑定**与**闭包转换**都按**链长**递归 ——
        ///         递归深度 = 层数，不是语法嵌套深度。64 MB 是实测需求的 32× 余量。
        ///     </para>
        /// </remarks>
        public static Assembly Compile(string code, string className)
        {
            Assembly? assembly = null;
            Exception? failure = null;
            Thread worker = new(
                () =>
                {
                    try
                    {
                        assembly = CompileOnCurrentThread(code, className);
                    }
                    catch (Exception ex)
                    {
                        failure = ex;
                    }
                },
                64 * 1024 * 1024);
            worker.IsBackground = true;
            worker.Start();
            worker.Join();
            if (failure is not null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
            }

            return assembly!;
        }

        private static Assembly CompileOnCurrentThread(string code, string className)
        {
            string assemblyName = "EmittedProbe_"
                + Sanitize(className)
                + "_"
                + Interlocked.Increment(ref _counter).ToString(CultureInfo.InvariantCulture);

            code = code.Replace("#nullable enable", "#nullable disable", StringComparison.Ordinal);
            SyntaxTree tree = CSharpSyntaxTree.ParseText(code, new CSharpParseOptions(LanguageVersion.Latest));

            CSharpCompilation compilation = CSharpCompilation.Create(
                assemblyName,
                new[] { tree },
                References(),
                new CSharpCompilationOptions(
                    OutputKind.DynamicallyLinkedLibrary,
                    nullableContextOptions: NullableContextOptions.Disable,
                    concurrentBuild: false));

            using MemoryStream pe = new();
            Microsoft.CodeAnalysis.Emit.EmitResult result = compilation.Emit(pe);
            if (!result.Success)
            {
                string errors = string.Join(
                    Environment.NewLine,
                    result.Diagnostics
                        .Where(d => d.Severity == DiagnosticSeverity.Error)
                        .Select(d => d.ToString()));
                throw new InvalidOperationException(
                    "生成的编译式产物编译不过：" + Environment.NewLine + errors);
            }

            return Assembly.Load(pe.ToArray());
        }

        /// <summary>取生成类的 <c>Descriptor</c>（<c>internal static readonly</c>）。</summary>
        public static MSpecCompiledCodecDescriptor Descriptor(Assembly assembly, string className)
        {
            Type? type = assembly.GetType(className, throwOnError: false);
            Assert.NotNull(type);
            FieldInfo? field = type!.GetField("Descriptor", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            Assert.NotNull(field);
            MSpecCompiledCodecDescriptor? descriptor = field!.GetValue(null) as MSpecCompiledCodecDescriptor;
            Assert.NotNull(descriptor);
            return descriptor!;
        }

        private static string Sanitize(string text) =>
            new(text.Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray());

        private static List<MetadataReference> References()
        {
            Dictionary<string, string> byName = new(StringComparer.OrdinalIgnoreCase);
            if (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is string tpa)
            {
                foreach (string path in tpa.Split(Path.PathSeparator))
                {
                    if (path.Length == 0)
                    {
                        continue;
                    }

                    string name = Path.GetFileNameWithoutExtension(path);
                    if (!byName.ContainsKey(name))
                    {
                        byName[name] = path;
                    }
                }
            }

            byName["Transport.MSpec"] = typeof(MSpecCompiledOps).Assembly.Location;
            byName["Transport.Core"] = typeof(Transport.FrameFraming).Assembly.Location;

            List<MetadataReference> references = new();
            foreach (string path in byName.Values)
            {
                references.Add(MetadataReference.CreateFromFile(path));
            }

            return references;
        }
    }
}

using System.IO;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace Transport.MSpec.CodeGen
{
    public partial class MSpecCodeGenerator
    {
        private enum CodecGenerationType
        {
            /// <summary>手动编写 codec（在协议项目中），生成器只生成 Resources。</summary>
            Manual,

            /// <summary>通过 MSpecProtocolCodec 运行时驱动，生成器生成包装类 + Resources + DI 扩展。</summary>
            MspecProtocolCodec
        }

        private sealed class ProtocolCodecMetadata
        {
            /// <summary>生成类型</summary>
            public CodecGenerationType GenerationType { get; set; }

            /// <summary>Resources 类的命名空间</summary>
            public string? ResourceNamespace { get; set; }
            /// <summary>Resources 类名</summary>
            public string? ResourceClassName { get; set; }
            /// <summary>Resources 常量名</summary>
            public string? ResourceConstName { get; set; }

            /// <summary>MSpecProtocolRegistry 中的注册名</summary>
            public string? RegistryName { get; set; }
            /// <summary>MSpec 根类型名</summary>
            public string? RootType { get; set; }
            /// <summary>生成 codec 的目标命名空间</summary>
            public string? CodecNamespace { get; set; }
            /// <summary>协议标识名（驼峰，用于生成类名）</summary>
            public string? ProtocolName { get; set; }
        }

        private static bool TryGetProtocolMetadata(string mspecFileName, out ProtocolCodecMetadata metadata)
        {
            string key = Path.GetFileName(mspecFileName).ToLowerInvariant();
            return ProtocolMetadataMap.TryGetValue(key, out metadata);
        }

        private static readonly Dictionary<string, ProtocolCodecMetadata> ProtocolMetadataMap = new(StringComparer.OrdinalIgnoreCase)
        {

            ["modbus.mspec"] = new ProtocolCodecMetadata
            {
                GenerationType = CodecGenerationType.Manual,
                ResourceNamespace = "Transport.Modbus.Codec",
                ResourceClassName = "MSpecResources",
                ResourceConstName = "ModbusMspec"
            },
        };

        private static void GenerateProtocolCodec(
            GeneratorExecutionContext context,
            string content,
            string mspecPath,
            ProtocolCodecMetadata meta)
        {
            string ns = meta.CodecNamespace!;
            string protocolName = meta.ProtocolName!;
            string rootType = meta.RootType!;
            string registryName = meta.RegistryName!;

            string resourcesSource = GenerateResourcesClass(content, ns, $"MSpec{protocolName}Resources", $"{protocolName}Mspec");
            context.AddSource($"MSpec_{protocolName}Resources.g.cs", SourceText.From(resourcesSource, System.Text.Encoding.UTF8));

            string codec = GenerateMspecProtocolCodecWrapper(ns, protocolName, rootType, registryName);
            context.AddSource($"MSpec_{protocolName}Codec.g.cs", SourceText.From(codec, System.Text.Encoding.UTF8));

            string ext = GenerateMspecProtocolCodecDiExtensions(ns, protocolName);
            context.AddSource($"MSpec_{protocolName}Extensions.g.cs", SourceText.From(ext, System.Text.Encoding.UTF8));
        }

        private static string GenerateMspecProtocolCodecWrapper(string ns, string protocolName, string rootType, string registryName)
        {
            return $@"using Transport.MSpec;

namespace {ns}
{{
    /// <summary>
    ///     Auto-generated MSpec protocol codec for {protocolName}.
    /// </summary>
    public class Generated{protocolName}Codec : MSpecProtocolCodec
    {{
        public const int DefaultPort = 0;

        public Generated{protocolName}Codec()
            : base(
                MSpecProtocolRegistry.CreateCodec(""{registryName}"").GetMSpecFile(),
                ""{rootType}"",
                ""{ns}"")
        {{
        }}
    }}
}}
";
        }

        private static string GenerateMspecProtocolCodecDiExtensions(string ns, string protocolName)
        {
            return $@"using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace {ns}
{{
    /// <summary>
    ///     Auto-generated DI extensions for {protocolName}.
    /// </summary>
    public static class Generated{protocolName}ServiceCollectionExtensions
    {{
        public static IServiceCollection AddGenerated{protocolName}(this IServiceCollection services)
        {{
            services.TryAddSingleton<IProtocolCodec, Generated{protocolName}Codec>();
            return services;
        }}
    }}
}}
";
        }
    }
}

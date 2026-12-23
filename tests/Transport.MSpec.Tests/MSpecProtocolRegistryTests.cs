using System.IO;
using System.Reflection;
using Transport.MSpec;
using Transport.MSpec.Server;

namespace Transport.MSpec.Tests
{
    /// <summary>
    /// 审计回归测试：MSpecProtocolRegistry 的内置注册必须与本仓
    /// 实际嵌入的 mspec 资源一致——注册了资源不存在的协议会让 CreateCodec
    /// 在运行时抛 FileNotFoundException（重组后语料精简为
    /// modbus-only，但注册表仍残留 23 个无资源协议）。
    /// </summary>
    public class MSpecProtocolRegistryTests
    {
        private static IEnumerable<string> EmbeddedMspecResources()
        {
            Assembly assembly = typeof(MSpecProtocolRegistry).Assembly;
            return assembly.GetManifestResourceNames()
                .Where(name => name.EndsWith(".mspec", StringComparison.Ordinal));
        }

        [Fact]
        public void BuiltInProtocolNames_ContainsExactlyModbus()
        {
            IReadOnlyCollection<string> names = MSpecProtocolRegistry.BuiltInProtocolNames;

            Assert.Equal(["modbus"], names.OrderBy(n => n, StringComparer.Ordinal));
        }

        [Fact]
        public void BuiltInProtocolNames_AllHaveEmbeddedResources()
        {
            HashSet<string> embedded = EmbeddedMspecResources().ToHashSet(StringComparer.Ordinal);

            foreach (string protocol in MSpecProtocolRegistry.BuiltInProtocolNames)
            {
                bool found = MSpecProtocolRegistry.TryGet(protocol, out string[] resourceNames, out _);
                Assert.True(found, $"BuiltIn protocol '{protocol}' must be resolvable via TryGet");
                foreach (string resource in resourceNames)
                {
                    Assert.Contains(resource, embedded);
                }
            }
        }

        [Fact]
        public void EmbeddedResources_AllAreRegistered()
        {
            HashSet<string> registeredResources = [];
            foreach (string protocol in MSpecProtocolRegistry.BuiltInProtocolNames)
            {
                if (MSpecProtocolRegistry.TryGet(protocol, out string[] resourceNames, out _))
                {
                    registeredResources.UnionWith(resourceNames);
                }
            }

            foreach (string embedded in EmbeddedMspecResources())
            {
                if (IsServerDeclarationResource(embedded))
                {
                    continue;
                }

                Assert.Contains(embedded, registeredResources);
            }
        }

        private static bool IsServerDeclarationResource(string resourceName)
        {
            Assembly assembly = typeof(MSpecProtocolRegistry).Assembly;
            using Stream stream = assembly.GetManifestResourceStream(resourceName)
                ?? throw new InvalidOperationException($"嵌入资源 '{resourceName}' 打不开。");
            using StreamReader reader = new(stream);
            string content = reader.ReadToEnd();

            foreach (string rawLine in content.Split((char)10))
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

        [Fact]
        public void CreateCodec_Modbus_ReturnsCodecWithModbusAduRoot()
        {
            MSpecProtocolCodec codec = MSpecProtocolRegistry.CreateCodec("modbus");

            Assert.NotNull(codec);
            Assert.Equal("modbus", codec.ProtocolName);
            Assert.NotNull(codec.GetMSpecFile());
            Assert.Contains(codec.GetMSpecFile().Types, t => t.Name == "ModbusADU");
        }

        [Fact]
        public void CreateCodec_UnregisteredProtocol_ThrowsArgumentException()
        {
            ArgumentException ex = Assert.Throws<ArgumentException>(() => MSpecProtocolRegistry.CreateCodec("ghostproto"));
            Assert.Contains("not registered", ex.Message, StringComparison.Ordinal);
            Assert.Contains("modbus", ex.Message, StringComparison.Ordinal);
        }

        [Fact]
        public void CreateCodecFromContent_InlineMspec_BuildsCodec()
        {
            string mspec = """
                [type ProbePacket
                    [simple  uint 16   header]
                    [simple  uint 8    flag]
                ]
                """;

            MSpecProtocolCodec codec = MSpecProtocolRegistry.CreateCodecFromContent("probe", mspec, "ProbePacket");

            Assert.Equal("probe", codec.ProtocolName);
            Assert.Contains(codec.GetMSpecFile().Types, t => t.Name == "ProbePacket");
        }
    }
}

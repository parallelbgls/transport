using System.Reflection;
using Transport.MSpec.Parser;

namespace Transport.MSpec.Tests
{

    internal static class MspecResourceProvider
    {
        internal const string ModbusResourceName = "Transport.MSpec.Protocols.plc4x.modbus.mspec";

        internal static string ReadModbusMspec()
        {
            return ReadEmbedded(ModbusResourceName);
        }

        internal static string ReadEmbedded(string resourceName)
        {
            Assembly assembly = typeof(MSpecParser).Assembly;
            using Stream? stream = assembly.GetManifestResourceStream(resourceName);
            Assert.True(stream is not null,
                $"嵌入资源 {resourceName} 不在 {assembly.GetName().Name} 中——检查 Transport.MSpec.csproj 的 EmbeddedResource 与 LogicalName。");
            using StreamReader reader = new StreamReader(stream!);
            return reader.ReadToEnd();
        }
    }
}

using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Transport;
using Transport.Configuration;

namespace Transport.Core.Tests.Configuration
{
    /// <summary>
    /// 回归测试：ConfigurationValidator 的协议白名单必须来自
    /// 协议白名单实时读取 IDeviceFactory 的运行时注册状态，不再硬编码协议清单
    /// （旧行为：未注册协议配置校验通过，但 DeviceFactory 无 creator，
    /// 创建设备时抛 NotSupportedException——校验器给了假承诺）。
    /// </summary>
    public class ConfigurationValidatorTests
    {
        private sealed class StubDeviceFactory(params string[] protocols) : IDeviceFactory
        {
            public IReadOnlyCollection<string> RegisteredProtocols => protocols;

            public Task<IDevice> CreateDeviceAsync(IDeviceParameters parameters, CancellationToken ct = default)
                => throw new NotSupportedException();

            public void RegisterCreator(string protocolName, Func<IDeviceParameters, CancellationToken, Task<IDevice>> creator)
                => throw new NotSupportedException();

            public void RegisterParameterParser(string protocolName, Func<JsonElement, IDeviceParameters> parser)
                => throw new NotSupportedException();

            public IDeviceParameters ParseParameters(string protocolName, JsonElement parameters)
                => throw new NotSupportedException();
        }

        private static TransportConfiguration MakeConfig(string protocol)
        {
            return new TransportConfiguration
            {
                Devices =
                {
                    ["dev-1"] = new DeviceConfigurationEntry
                    {
                        Protocol = protocol,
                        Parameters = JsonSerializer.SerializeToElement(new { DeviceId = "dev-1", Name = "n" })
                    }
                }
            };
        }

        [Fact]
        public void Validate_RegisteredProtocol_Succeeds()
        {
            ConfigurationValidator validator = new(new StubDeviceFactory("Modbus"));

            ValidationResult result = validator.Validate(MakeConfig("Modbus"));

            Assert.True(result.IsValid);
        }

        [Fact]
        public void Validate_UnregisteredProtocol_FailsWithRegisteredList()
        {
            ConfigurationValidator validator = new(new StubDeviceFactory("Modbus"));

            ValidationResult result = validator.Validate(MakeConfig("Ghost"));

            Assert.False(result.IsValid);
            Assert.Contains(result.Errors, e => e.Contains("Unsupported protocol 'Ghost'", StringComparison.Ordinal));
            Assert.Contains(result.Errors, e => e.Contains("Modbus", StringComparison.Ordinal));
        }

        [Fact]
        public void Validate_ProtocolMatchIsCaseInsensitive()
        {
            ConfigurationValidator validator = new(new StubDeviceFactory("Modbus"));

            ValidationResult result = validator.Validate(MakeConfig("modbus"));

            Assert.True(result.IsValid);
        }

        [Fact]
        public void Validate_NoProtocolsRegistered_SkipsWhitelistCheck()
        {
            ConfigurationValidator validator = new(new StubDeviceFactory());

            ValidationResult result = validator.Validate(MakeConfig("Anything"));

            Assert.True(result.IsValid);
        }

        [Fact]
        public void Validate_WhitelistFollowsFactoryRegistrations()
        {
            StubDeviceFactory factory = new("Modbus", "Ghost");
            ConfigurationValidator validator = new(factory);

            Assert.True(validator.Validate(MakeConfig("Ghost")).IsValid);
            Assert.False(validator.Validate(MakeConfig("Phantom")).IsValid);
        }
    }

    /// <summary>
    /// DeviceFactory.RegisteredProtocols 快照测试（白名单数据源）。
    /// </summary>
    public class DeviceFactoryTests
    {
        private static DeviceFactory MakeFactory()
            => new(
                NullServiceProvider.Instance,
                new TransportFactory(NullServiceProvider.Instance),
                NullLogger<DeviceFactory>.Instance);

        private sealed class NullServiceProvider : IServiceProvider
        {
            public static readonly NullServiceProvider Instance = new();
            public object? GetService(Type serviceType) => null;
        }

        [Fact]
        public void RegisteredProtocols_EmptyBeforeRegistration()
        {
            DeviceFactory factory = MakeFactory();

            Assert.Empty(factory.RegisteredProtocols);
        }

        [Fact]
        public void RegisteredProtocols_ReflectsRegisterCreator()
        {
            DeviceFactory factory = MakeFactory();

            factory.RegisterCreator("Modbus", (_, _) => throw new NotSupportedException());

            Assert.Equal(["Modbus"], factory.RegisteredProtocols);
        }

        [Fact]
        public void RegisteredProtocols_IsSnapshot_NotLiveView()
        {
            DeviceFactory factory = MakeFactory();
            factory.RegisterCreator("Modbus", (_, _) => throw new NotSupportedException());

            IReadOnlyCollection<string> snapshot = factory.RegisteredProtocols;
            factory.RegisterCreator("Ghost", (_, _) => throw new NotSupportedException());

            Assert.Equal(["Modbus"], snapshot);
            Assert.Equal(2, factory.RegisteredProtocols.Count);
        }
    }
}

using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Transport.Configuration;
using Transport.Modbus.Codec;
using Transport.Modbus.Configuration;

namespace Transport.Modbus
{

    /// <summary>
    ///     Modbus 服务集合扩展方法
    /// </summary>
    /// <remarks>
    ///     注册语义（本族约定）：
    ///     <list type="bullet">
    ///         <item>
    ///             <see cref="AddModbus" /> = 设备管线 + **默认** TCP/MBAP codec；默认注册用 <c>TryAdd</c>，
    ///             绝不覆盖调用方已显式选择的 codec。
    ///         </item>
    ///         <item>
    ///             <see cref="AddModbusTcp" /> / <see cref="AddModbusRtu" /> / <see cref="AddModbusAscii" /> =
    ///             设备管线 + **显式** codec；显式选择用 <c>RemoveAll + Add</c> 落地「后调用的显式变体赢」，
    ///             且每个变体单独调用即可用（不依赖先调 <see cref="AddModbus" />）。
    ///         </item>
    ///     </list>
    ///     codec 形态与设备 <c>ConnectionType</c> 的一致性由设备创建入口 fail-fast 校验，
    ///     见 <c>ModbusDeviceProtocolRegistrar.CreateDeviceAsync</c> 的 <c>EnsureCodecMatchesConnectionType</c>。
    /// </remarks>
    public static partial class ModbusServiceCollectionExtensions
    {
        /// <summary>
        ///     添加 Modbus TCP 协议支持 (默认)：设备管线 + 默认 TCP/MBAP codec。
        /// </summary>
        public static IServiceCollection AddModbus(this IServiceCollection services)
        {
            services.AddModbusPipeline();
            services.TryAddSingleton<IProtocolCodec, ModbusTcpMSpecCodec>();
            return services;
        }

        /// <summary>
        ///     添加 Modbus TCP codec（显式选择，覆盖容器内已注册的 codec）
        /// </summary>
        public static IServiceCollection AddModbusTcp(this IServiceCollection services)
        {
            services.AddModbusPipeline();
            services.UseModbusCodec<ModbusTcpMSpecCodec>();
            return services;
        }

        /// <summary>
        ///     添加 Modbus RTU codec（显式选择，覆盖容器内已注册的 codec）
        /// </summary>
        public static IServiceCollection AddModbusRtu(this IServiceCollection services)
        {
            services.AddModbusPipeline();
            services.UseModbusCodec<ModbusRtuMSpecCodec>();
            return services;
        }

        /// <summary>
        ///     添加 Modbus ASCII codec（显式选择，覆盖容器内已注册的 codec）
        /// </summary>
        public static IServiceCollection AddModbusAscii(this IServiceCollection services)
        {
            services.AddModbusPipeline();
            services.UseModbusCodec<ModbusAsciiMSpecCodec>();
            return services;
        }

        private static void AddModbusPipeline(this IServiceCollection services)
        {
            services.AddAutoAddressMerger();
            services.TryAddTransient<ModbusDevice>();
            services.TryAddEnumerable(ServiceDescriptor.Singleton<IDeviceProtocolRegistrar, ModbusDeviceProtocolRegistrar>());
        }

        private static void UseModbusCodec<TCodec>(this IServiceCollection services)
            where TCodec : class, IProtocolCodec
        {
            services.RemoveAll<IProtocolCodec>();
            services.AddSingleton<IProtocolCodec, TCodec>();
        }
    }

    internal class ModbusDeviceProtocolRegistrar : IDeviceProtocolRegistrar
    {
        private readonly IServiceProvider _serviceProvider;

        public ModbusDeviceProtocolRegistrar(IServiceProvider serviceProvider)
        {
            _serviceProvider = serviceProvider;
        }

        public void Register(IDeviceFactory factory)
        {
            factory.RegisterParameterParser("Modbus", ParseParameters);
            factory.RegisterCreator("Modbus", CreateDeviceAsync);

            _serviceProvider.GetService<IDeviceParameterBinder>()?
                .RegisterParameterType("Modbus", typeof(ModbusDeviceParameters));
        }

        private static IDeviceParameters ParseParameters(JsonElement json)
        {
            return json.Deserialize<ModbusDeviceParameters>(DeviceParameterJson.Options)
                ?? throw new InvalidOperationException("Failed to deserialize Modbus device parameters");
        }

        private Task<IDevice> CreateDeviceAsync(IDeviceParameters parameters, CancellationToken ct)
        {
            ModbusDeviceParameters modbusParams = (ModbusDeviceParameters)parameters;
            ITransportFactory transportFactory = _serviceProvider.GetRequiredService<ITransportFactory>();
            IProtocolCodec codec = _serviceProvider.GetRequiredService<IProtocolCodec>();
            IAddressMerger? addressMerger = _serviceProvider.GetService<IAddressMerger>();
            ILogger<ModbusDevice> logger = _serviceProvider.GetRequiredService<ILogger<ModbusDevice>>();

            EnsureCodecMatchesConnectionType(codec, modbusParams);

            ITransport transport = modbusParams.ConnectionType switch
            {
                ModbusConnectionType.Tcp => transportFactory.CreateTcpTransport(
                    modbusParams.TcpOptions ?? new TcpTransportOptions()),
                ModbusConnectionType.Udp => transportFactory.CreateUdpTransport(
                    modbusParams.UdpOptions ?? new UdpTransportOptions()),
                ModbusConnectionType.Rtu or ModbusConnectionType.Ascii => transportFactory.CreateComTransport(
                    modbusParams.ComOptions ?? throw new InvalidOperationException(
                        $"COM options are required for {modbusParams.ConnectionType} connection type")),
                _ => throw new NotSupportedException($"Unsupported connection type: {modbusParams.ConnectionType}")
            };

            IDevice device = new ModbusDevice(
                modbusParams.DeviceId,
                modbusParams.Name,
                transport,
                codec,
                logger,
                addressMerger,
                modbusParams.SlaveAddress,
                modbusParams.Endian,
                modbusParams.SplitOversizedReads,
                modbusParams.RegisterReadBatchLength,
                modbusParams.DataFormat,
                modbusParams.AddressStartWithZero);

            return Task.FromResult(device);
        }

        private static void EnsureCodecMatchesConnectionType(IProtocolCodec codec, ModbusDeviceParameters parameters)
        {
            if (codec is not ModbusRtuMSpecCodec modbusCodec
                || modbusCodec.SupportsConnectionType(parameters.ConnectionType))
            {
                return;
            }

            throw new InvalidOperationException(
                $"Modbus codec '{codec.GetType().Name}' cannot serve ConnectionType={parameters.ConnectionType}; " +
                $"it supports {DescribeSupportedConnectionTypes(modbusCodec)}. " +
                "Register the matching codec — AddModbusRtu() for Rtu, AddModbusAscii() for Ascii, " +
                "AddModbusTcp() for Tcp/Udp. An explicit variant registration replaces the default from AddModbus().");
        }

        private static string DescribeSupportedConnectionTypes(ModbusRtuMSpecCodec codec)
        {
            List<string> supported = new();
            foreach (ModbusConnectionType connectionType in Enum.GetValues<ModbusConnectionType>())
            {
                if (codec.SupportsConnectionType(connectionType))
                {
                    supported.Add(connectionType.ToString());
                }
            }

            return supported.Count == 0 ? "none" : string.Join("/", supported);
        }
    }
}

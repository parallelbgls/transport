using System.Net;
using Microsoft.Extensions.Logging;
using Transport.Modbus.Server;

namespace ModbusUtils
{
    /// <summary>
    ///     Modbus 从站服务器 (复刻 modbus_server)
    ///     输出格式与 C 原始项目完全一致
    /// </summary>
    public class MbServer
    {
        public static async Task<int> RunAsync(string[] args)
        {
            CliParser parser = new();
            parser.Parse(args);

            if (parser.HasFlag("help") || parser.HasFlag("h"))
            {
                PrintUsage();
                return 0;
            }

            bool debug = parser.HasFlag("debug");

            if (!parser.HasFlag("m"))
            {
                Console.Error.WriteLine("No connection type was specified!");
                PrintUsage();
                return 1;
            }
            string mode = (parser.GetString("m") ?? "").ToLower();
            if (mode != "tcp" && mode != "rtu" && mode != "ascii")
            {
                Console.Error.WriteLine("Unrecognized connection type {0}", mode);
                PrintUsage();
                return 1;
            }

            byte slaveAddress = (byte)parser.GetInt("a", 1);

            int coCount = parser.GetInt("co", 100);
            int diCount = parser.GetInt("di", 100);
            int irCount = parser.GetInt("ir", 100);
            int hrCount = parser.GetInt("hr", 100);

            int port = 502;
            string parity = "even"; // C default for RTU: 'E'
            int baudRate = parser.GetInt("b", 9600);
            int dataBits = parser.GetInt("d", 8); // C uses -d for data bits
            int stopBits = parser.GetInt("s", 1);

            if (mode == "tcp")
            {
                port = parser.GetInt("p", 502);
            }
            else
            {
                string? pValue = parser.GetString("p");
                if (pValue != null)
                {
                    parity = pValue.ToLower();
                }
            }

            string? listenIp = parser.GetPositional(0);

            using ILoggerFactory loggerFactory = LoggerFactory.Create(builder =>
            {
                builder.AddConsole();
                builder.SetMinimumLevel(debug ? LogLevel.Debug : LogLevel.Warning);
            });

            ILogger<MbServer> logger = loggerFactory.CreateLogger<MbServer>();

            DataStore dataStore = new();

            InitializeDataStore(dataStore, coCount, diCount, irCount, hrCount);

            if (debug)
            {
                Console.WriteLine("Ranges: ");
                Console.WriteLine(" \tCoils: 0-0x{0:x4}", coCount);
                Console.WriteLine(" \tDigital inputs: 0-0x{0:x4}", diCount);
                Console.WriteLine(" \tHolding registers: 0-0x{0:x4}", hrCount);
                Console.WriteLine(" \tInput registers: 0-0x{0:x4}", irCount);
            }

            IModbusServer? server = null;
            CancellationTokenSource cts = new();

            Console.CancelKeyPress += (sender, e) =>
            {
                Console.WriteLine("\nReceived SIGINT, shutting down...");
                e.Cancel = true;
                cts.Cancel();
            };

            try
            {
                if (mode == "tcp")
                {
                    ModbusTcpServerOptions options = new()
                    {
                        Port = port,
                        UnitId = slaveAddress
                    };

                    if (!string.IsNullOrEmpty(listenIp))
                    {
                        if (IPAddress.TryParse(listenIp, out IPAddress? addr))
                        {
                            options.ListenAddress = addr;
                        }
                    }

                    server = new ModbusTcpServer(dataStore, options, loggerFactory.CreateLogger<ModbusTcpServer>());
                    Console.WriteLine("Starting Modbus TCP server on port {0}", port);
                }
                else if (mode == "rtu")
                {
                    string portName = !string.IsNullOrEmpty(listenIp) ? listenIp :
                        (OperatingSystem.IsWindows() ? "COM1" : "/dev/ttyS0");

                    ModbusRtuServerOptions options = new()
                    {
                        PortName = portName,
                        BaudRate = baudRate,
                        DataBits = dataBits,
                        StopBits = stopBits == 1 ? System.IO.Ports.StopBits.One : System.IO.Ports.StopBits.Two,
                        Parity = parity switch
                        {
                            "even" => System.IO.Ports.Parity.Even,
                            "odd" => System.IO.Ports.Parity.Odd,
                            _ => System.IO.Ports.Parity.None
                        },
                        UnitId = slaveAddress
                    };

                    server = new ModbusRtuServer(dataStore, options, loggerFactory.CreateLogger<ModbusRtuServer>());
                    Console.WriteLine("Starting Modbus RTU server on {0}", portName);
                }
                else if (mode == "ascii")
                {
                    string portName = !string.IsNullOrEmpty(listenIp) ? listenIp :
                        (OperatingSystem.IsWindows() ? "COM1" : "/dev/ttyS0");

                    ModbusAsciiServerOptions options = new()
                    {
                        PortName = portName,
                        BaudRate = baudRate,
                        DataBits = dataBits == 8 ? 7 : dataBits,
                        StopBits = stopBits == 1 ? System.IO.Ports.StopBits.One : System.IO.Ports.StopBits.Two,
                        Parity = parity switch
                        {
                            "even" => System.IO.Ports.Parity.Even,
                            "odd" => System.IO.Ports.Parity.Odd,
                            _ => System.IO.Ports.Parity.Even
                        },
                        UnitId = slaveAddress
                    };

                    server = new ModbusAsciiServer(dataStore, options, loggerFactory.CreateLogger<ModbusAsciiServer>());
                    Console.WriteLine("Starting Modbus ASCII server on {0}", portName);
                }
                else
                {
                    Console.Error.WriteLine("Unrecognized connection type {0}", mode);
                    return 1;
                }

                server.RequestReceived += (sender, e) =>
                {
                    if (debug)
                    {
                        Console.WriteLine("Request: FC=0x{0:X2}, StartAddr={1}, Qty={2}",
                            e.FunctionCode, e.StartAddress, e.Quantity);
                    }
                };

                server.ResponseSent += (sender, e) =>
                {
                    if (debug)
                    {
                        if (e.IsError)
                        {
                            Console.WriteLine("Response: Error 0x{0:X2}", e.ErrorCode);
                        }
                        else
                        {
                            Console.WriteLine("Response: OK");
                        }
                    }
                };

                server.ClientConnected += (sender, e) =>
                {
                    Console.WriteLine("New connection from {0}", e.ClientId);
                };

                server.ClientDisconnected += (sender, e) =>
                {
                    Console.WriteLine("Connection closed on {0}", e.ClientId);
                };

                await server.StartAsync(cts.Token);
                Console.WriteLine("Server started. Waiting for connections...");

                try
                {
                    await Task.Delay(Timeout.Infinite, cts.Token);
                }
                catch (OperationCanceledException)
                {
                }

                await server.StopAsync();
                Console.WriteLine("Server stopped.");

                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("Server error: {0}", ex.Message);
                return 1;
            }
            finally
            {
                if (server != null)
                {
                    await server.DisposeAsync();
                }
                cts.Dispose();
            }
        }

        private static void InitializeDataStore(DataStore dataStore, int coCount, int diCount, int irCount, int hrCount)
        {
            for (int i = 0; i < coCount; i++)
            {
                dataStore.WriteCoil(i, false);
            }

            for (int i = 0; i < diCount; i++)
            {
                dataStore.SetDiscreteInput(i, false);
            }

            for (int i = 0; i < irCount; i++)
            {
                dataStore.SetInputRegister(i, 0);
            }

            for (int i = 0; i < hrCount; i++)
            {
                dataStore.WriteHoldingRegister(i, 0);
            }
        }

        private static void PrintUsage()
        {
            Console.WriteLine("ModbusUtils server [--debug] -m{tcp|rtu}");
            Console.WriteLine("\t[-a<slave-addr=1>] --di<discrete-inputs-no>=100 --co<coils-no>=100 --ir<input-registers-no>=100 --hr<holding-registers-no>=100");
            Console.WriteLine("\t[{rtu-params|tcp-params}] [serialport|ip]");
            Console.WriteLine("rtu-params:");
            Console.WriteLine("\tb<baud-rate>=9600");
            Console.WriteLine("\td{7|8}<data-bits>=8");
            Console.WriteLine("\ts{1|2}<stop-bits>=1");
            Console.WriteLine("\tp{none|even|odd}=even");
            Console.WriteLine("tcp-params:");
            Console.WriteLine("\tp<port>=502");
        }
    }
}

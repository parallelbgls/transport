using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;

namespace Transport.Modbus.Server
{

    /// <summary>
    ///     Modbus TCP 从站服务器配置
    /// </summary>
    public class ModbusTcpServerOptions
    {
        /// <summary>
        ///     监听端口（默认 502）
        /// </summary>
        public int Port { get; set; } = 502;

        /// <summary>
        ///     监听地址（默认 Any）
        /// </summary>
        public IPAddress ListenAddress { get; set; } = IPAddress.Any;

        /// <summary>
        ///     最大并发连接数
        /// </summary>
        public int MaxConnections { get; set; } = 32;

        /// <summary>
        ///     从站 ID（0 表示响应所有 ID）
        /// </summary>
        public byte UnitId { get; set; } = 0;

        /// <summary>
        ///     Optional replica-host compatibility switches (null = strict Modbus semantics).
        /// </summary>
        public ModbusServerCompatibilityOptions? Compatibility { get; set; }
    }

    /// <summary>
    ///     Modbus TCP 从站服务器
    /// </summary>
    public class ModbusTcpServer : IModbusServer
    {
        private readonly ModbusTcpServerOptions _options;
        private readonly ILogger<ModbusTcpServer>? _logger;
        private readonly ModbusPduHandler _pduHandler;

        internal ModbusPduHandler PduHandler => _pduHandler;
        private TcpListener? _listener;
        private CancellationTokenSource? _cts;
        private Task? _acceptTask;
        private readonly ConcurrentDictionary<string, TcpClient> _clients = new();
        private readonly ConcurrentDictionary<string, Task> _clientTasks = new();
        private bool _disposed;

        /// <summary>
        ///     初始化 Modbus TCP 服务器
        /// </summary>
        public ModbusTcpServer(IModbusDataStore dataStore, ModbusTcpServerOptions? options = null, ILogger<ModbusTcpServer>? logger = null)
        {
            DataStore = dataStore;
            _options = options ?? new ModbusTcpServerOptions();
            _logger = logger;
            _pduHandler = new ModbusPduHandler(dataStore, logger, _options.Compatibility);
        }

        /// <inheritdoc />
        public bool IsRunning => _listener is not null;

        /// <inheritdoc />
        public IModbusDataStore DataStore { get; }

        /// <inheritdoc />
        public event EventHandler<ModbusRequestEventArgs>? RequestReceived;

        /// <inheritdoc />
        public event EventHandler<ModbusResponseEventArgs>? ResponseSent;

        /// <inheritdoc />
        public event EventHandler<ClientConnectionEventArgs>? ClientConnected;

        /// <inheritdoc />
        public event EventHandler<ClientConnectionEventArgs>? ClientDisconnected;

        /// <inheritdoc />
        public Task StartAsync(CancellationToken ct = default)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (IsRunning)
            {
                throw new InvalidOperationException("Server is already running");
            }

            _pduHandler.WarmUpDeclaration(ModbusDeclarationGateway.TcpDriver);

            _cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            _listener = new TcpListener(_options.ListenAddress, _options.Port);
            _listener.Start();

            _logger?.LogInformation("Modbus TCP server started on {Address}:{Port}", _options.ListenAddress, _options.Port);

            _acceptTask = AcceptClientsAsync(_cts.Token);
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public async Task StopAsync(CancellationToken ct = default)
        {
            if (!IsRunning) return;

            _cts?.Cancel();

            _listener?.Stop();
            _listener?.Dispose();
            _listener = null;

            foreach (KeyValuePair<string, TcpClient> kvp in _clients)
            {
                try
                {
                    kvp.Value.Dispose();
                }
                catch (Exception ex)
                {
                    _logger?.LogWarning(ex, "Error closing client {ClientId}", kvp.Key);
                }
            }

            _clients.Clear();

            Task[] pendingTasks = _clientTasks.Values.ToArray();
            if (pendingTasks.Length > 0)
            {
                try
                {
                    await Task.WhenAll(pendingTasks).WaitAsync(TimeSpan.FromSeconds(5));
                }
                catch (TimeoutException)
                {
                }
            }

            if (_acceptTask is not null)
            {
                try
                {
                    await _acceptTask;
                }
                catch (OperationCanceledException)
                {
                }
            }

            _cts?.Dispose();
            _cts = null;

            _logger?.LogInformation("Modbus TCP server stopped");
        }

        /// <inheritdoc />
        public async ValueTask DisposeAsync()
        {
            if (_disposed) return;
            _disposed = true;

            await StopAsync();
            GC.SuppressFinalize(this);
        }

        private async Task AcceptClientsAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested && _listener is not null)
            {
                try
                {
                    TcpClient client = await _listener.AcceptTcpClientAsync(ct);
                    string clientId = client.Client.RemoteEndPoint?.ToString() ?? "unknown";

                    if (_clients.Count >= _options.MaxConnections)
                    {
                        _logger?.LogWarning("Max connections reached, rejecting {ClientId}", clientId);
                        client.Dispose();
                        continue;
                    }

                    _clients[clientId] = client;
                    _logger?.LogInformation("Client connected: {ClientId}", clientId);
                    ClientConnected?.Invoke(this, new ClientConnectionEventArgs(clientId));

                    Task handlerTask = HandleClientAsync(client, clientId, ct);
                    _clientTasks[clientId] = handlerTask;
                    _ = handlerTask.ContinueWith(t => { _clientTasks.TryRemove(clientId, out _); }, TaskScheduler.Default);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger?.LogError(ex, "Error accepting client");
                }
            }
        }

        private const int MbapHeaderBytes = 6;

        private const int MaxMbapLengthBytes = 253;

        private async Task HandleClientAsync(TcpClient client, string clientId, CancellationToken ct)
        {
            NetworkStream stream = client.GetStream();
            byte[] buffer = ArrayPool<byte>.Shared.Rent(MbapHeaderBytes + MaxMbapLengthBytes);

            try
            {
                while (!ct.IsCancellationRequested && client.Connected)
                {
                    int headerRead = 0;
                    while (headerRead < MbapHeaderBytes)
                    {
                        int read = await stream.ReadAsync(buffer.AsMemory(headerRead, MbapHeaderBytes - headerRead), ct);
                        if (read == 0)
                        {
                            if (headerRead == 0)
                            {
                                break;
                            }
                            _logger?.LogWarning("Client {ClientId} closed mid-MBAP-header ({Bytes} of 6 bytes)", clientId, headerRead);
                            return;
                        }
                        headerRead += read;
                    }
                    if (headerRead < MbapHeaderBytes) break;

                    ushort length = BinaryPrimitives.ReadUInt16BigEndian(buffer.AsSpan(4));
                    if (length < 1 || length > MaxMbapLengthBytes)
                    {
                        _logger?.LogWarning("Invalid MBAP length {Length} from {ClientId}", length, clientId);
                        break;
                    }

                    int totalRead = 0;
                    while (totalRead < length)
                    {
                        int read = await stream.ReadAsync(buffer.AsMemory(MbapHeaderBytes + totalRead, length - totalRead), ct);
                        if (read == 0) break;
                        totalRead += read;
                    }

                    if (totalRead < length) break;

                    byte[] fullFrame = buffer.AsSpan(0, MbapHeaderBytes + length).ToArray();

                    ModbusPduHandler.AduProcessingResult? processed = ProcessRequest(fullFrame, clientId);
                    if (processed is null) continue;

                    await stream.WriteAsync(processed.ResponseFrame.AsMemory(), ct);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (IOException ex)
            {
                _logger?.LogDebug(ex, "Client {ClientId} disconnected", clientId);
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Error handling client {ClientId}", clientId);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
                _clients.TryRemove(clientId, out _);
                client.Dispose();
                _logger?.LogInformation("Client disconnected: {ClientId}", clientId);
                ClientDisconnected?.Invoke(this, new ClientConnectionEventArgs(clientId));
            }
        }

        private ModbusPduHandler.AduProcessingResult? ProcessRequest(byte[] frame, string clientId)
        {
            ModbusPduHandler.AduProcessingResult processed;
            try
            {
                processed = _pduHandler.ProcessRequestAdu("MODBUS_TCP", frame);
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Invalid Modbus TCP frame from {ClientId}", clientId);
                return null;
            }

            if (_options.UnitId != 0 && _options.UnitId != processed.UnitId)
            {
                return null;
            }

            RequestReceived?.Invoke(this, new ModbusRequestEventArgs(frame, processed.UnitId, processed.FunctionCode, processed.StartAddress, processed.Quantity, clientId));
            ResponseSent?.Invoke(this, new ModbusResponseEventArgs(processed.ResponseFrame, processed.UnitId, processed.FunctionCode, processed.IsErrorResponse, processed.ErrorCode, clientId));

            return processed;
        }
    }
}

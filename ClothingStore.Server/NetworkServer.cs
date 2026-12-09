using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using UrbanWear.Shared;

namespace ClothingStore.Server
{
    /// <summary>Read-only snapshot of one connected client (safe to hand to the UI).</summary>
    public sealed record ClientInfo(string Name, string Endpoint, DateTime ConnectedAt);

    /// <summary>One connected client on the server side.</summary>
    public sealed class ClientSession
    {
        public int Id { get; init; }
        public string Name { get; set; }
        public string Endpoint { get; init; }
        public DateTime ConnectedAt { get; init; }
        public TcpClient Tcp { get; init; }
        public NetworkStream Stream { get; init; }

        /// <summary>Only one task at a time may write to this client's stream (prevents interleaved/corrupt frames).</summary>
        public SemaphoreSlim WriteLock { get; } = new SemaphoreSlim(1, 1);

        public string DisplayName => string.IsNullOrWhiteSpace(Name) ? "(unnamed)" : Name;
    }

    /// <summary>
    /// The TCP server: TcpListener + AcceptTcpClientAsync, one independent Task per client,
    /// a lock-protected list of connected clients, replies / notifications / broadcast.
    /// It has no UI code: it only raises events (from background tasks) that the form marshals to the UI thread.
    /// </summary>
    public sealed class NetworkServer
    {
        private readonly object _clientsLock = new object();     // protects _clients
        private readonly object _statsLock = new object();       // protects _orders / _revenue
        private readonly List<ClientSession> _clients = new List<ClientSession>();

        private TcpListener _listener;
        private CancellationTokenSource _cts;
        private CancellationToken _token;
        private Task _acceptTask;
        private volatile bool _running;
        private int _nextId;
        private int _orders;
        private decimal _revenue;

        public bool IsRunning => _running;
        public int Port { get; private set; }

        public event Action<string> LogMessage;                  // raised on background threads
        public event Action ClientsChanged;
        public event Action StatsChanged;
        public event Action<string, NetMessage> OrderReceived;   // cashier name, order message

        // ------------------------------------------------------------------ start / stop
        public void Start(int port)
        {
            if (_running) throw new InvalidOperationException("The server is already running.");

            var listener = new TcpListener(IPAddress.Any, port);
            try
            {
                listener.Start();                                // SocketException when the port is already in use
            }
            catch
            {
                listener.Stop();
                throw;
            }

            lock (_statsLock) { _orders = 0; _revenue = 0; }
            _listener = listener;
            _cts = new CancellationTokenSource();
            _token = _cts.Token;
            Port = port;
            _running = true;

            Log($"Server started. Listening on port {port}.");
            StatsChanged?.Invoke();
            _acceptTask = Task.Run(() => AcceptLoopAsync(listener, _token));
        }

        public async Task StopAsync()
        {
            if (!_running) return;
            _running = false;
            Log("Stopping the server...");

            ClientSession[] snapshot = SnapshotClients();

            // 1) tell every client (best effort, max 2 seconds) so they do not see an "unexpected" disconnection
            using (var shutdownTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(2)))
            {
                var bye = new NetMessage { Type = MsgType.Shutdown, Sender = "Server", Text = "The server is shutting down." };
                await Task.WhenAll(snapshot.Select(c => SendSafeAsync(c, bye, shutdownTimeout.Token)));
            }

            // 2) cancel every pending accept / receive operation and stop listening
            _cts.Cancel();
            try { _listener.Stop(); }
            catch (SocketException ex) { Log("Warning while stopping the listener: " + ex.Message); }

            // 3) close every connection
            foreach (ClientSession c in SnapshotClients())
                RemoveClient(c, "server stopped");

            // 4) wait for the accept loop to finish, then release the token source
            try { await _acceptTask; }
            catch (Exception ex) { Log("Accept loop ended with: " + ex.Message); }
            _cts.Dispose();
            _cts = null;
            _listener = null;

            Log("Server stopped.");
        }

        // ------------------------------------------------------------------ accept loop
        private async Task AcceptLoopAsync(TcpListener listener, CancellationToken token)
        {
            Log("Waiting for clients...");
            try
            {
                while (!token.IsCancellationRequested)
                {
                    TcpClient tcp;
                    try
                    {
                        tcp = await listener.AcceptTcpClientAsync(token);
                    }
                    catch (OperationCanceledException) { break; }
                    catch (ObjectDisposedException) { break; }
                    catch (SocketException ex)
                    {
                        if (token.IsCancellationRequested) break;
                        Log("Network error while accepting a client: " + ex.Message);
                        try { await Task.Delay(200, token); }
                        catch (OperationCanceledException) { break; }
                        continue;
                    }

                    var session = new ClientSession
                    {
                        Id = Interlocked.Increment(ref _nextId),
                        Endpoint = tcp.Client.RemoteEndPoint?.ToString() ?? "unknown",
                        ConnectedAt = DateTime.Now,
                        Tcp = tcp,
                        Stream = tcp.GetStream()
                    };

                    lock (_clientsLock) { _clients.Add(session); }       // safe add
                    Log($"Client connected: {session.Endpoint}");
                    ClientsChanged?.Invoke();

                    // every client is served by its own independent Task
                    _ = Task.Run(() => HandleClientAsync(session, token));
                }
            }
            catch (Exception ex)
            {
                Log("Accept loop failed: " + ex.Message);
            }
        }

        // ------------------------------------------------------------------ one client
        private async Task HandleClientAsync(ClientSession session, CancellationToken token)
        {
            string reason = "client disconnected";
            try
            {
                while (!token.IsCancellationRequested)
                {
                    NetMessage message = await Protocol.ReadMessageAsync(session.Stream, token);
                    if (message == null) break;                           // the client closed the connection
                    if (message.Type == MsgType.Bye) { reason = "client said goodbye"; break; }
                    await ProcessAsync(session, message, token);
                }
            }
            catch (OperationCanceledException) { reason = "server stopping"; }
            catch (IOException ex) { reason = "connection lost (" + ex.Message + ")"; }
            catch (SocketException ex) { reason = "network error (" + ex.Message + ")"; }
            catch (ObjectDisposedException) { reason = "connection closed"; }
            catch (InvalidDataException ex) { reason = "protocol error (" + ex.Message + ")"; }
            catch (JsonException ex) { reason = "invalid message (" + ex.Message + ")"; }
            finally
            {
                RemoveClient(session, reason);                            // other clients keep running
            }
        }

        private async Task ProcessAsync(ClientSession session, NetMessage message, CancellationToken token)
        {
            switch (message.Type)
            {
                case MsgType.Hello:
                    session.Name = Clean(message.Sender, 40);
                    Log($"Message received: HELLO from {session.DisplayName} ({session.Endpoint})");
                    ClientsChanged?.Invoke();
                    await SendAsync(session, new NetMessage
                    {
                        Type = MsgType.Ack,
                        Sender = "Server",
                        Text = $"Welcome {session.DisplayName}! {ClientCount} client(s) connected."
                    }, token);
                    break;

                case MsgType.Order:
                    lock (_statsLock) { _orders++; _revenue += message.Total; }      // shared counters
                    Log($"Message received: ORDER #{message.OrderId} from {session.DisplayName} - {Protocol.Money(message.Total)}");
                    OrderReceived?.Invoke(session.DisplayName, message);
                    StatsChanged?.Invoke();
                    await SendAsync(session, new NetMessage     // confirmation (request / reply)
                    {
                        Type = MsgType.Ack,
                        Sender = "Server",
                        OrderId = message.OrderId,
                        Text = $"Order #{message.OrderId} received ({Protocol.Money(message.Total)})."
                    }, token);
                    await BroadcastAsync(new NetMessage         // notification to the OTHER cashiers
                    {
                        Type = MsgType.Notify,
                        Sender = "Server",
                        Text = $"{session.DisplayName} completed order #{message.OrderId} ({Protocol.Money(message.Total)})."
                    }, session, token);
                    break;

                case MsgType.LowStock:
                    string item = Clean(message.Text, 200);
                    Log($"Message received: LOW STOCK from {session.DisplayName} - {item}");
                    await BroadcastAsync(new NetMessage         // broadcast to ALL cashiers
                    {
                        Type = MsgType.LowStock,
                        Sender = session.DisplayName,
                        Text = item
                    }, null, token);
                    break;

                case MsgType.Chat:
                    string text = Clean(message.Text, 500);
                    Log($"Message received: {session.DisplayName}: {text}");
                    await BroadcastAsync(new NetMessage         // echo to the sender + broadcast to the others
                    {
                        Type = MsgType.Chat,
                        Sender = session.DisplayName,
                        Text = text
                    }, null, token);
                    break;

                default:
                    Log($"Unknown message type '{message.Type}' from {session.DisplayName} ignored.");
                    break;
            }
        }

        // ------------------------------------------------------------------ sending
        public async Task SendAsync(ClientSession session, NetMessage message, CancellationToken token)
        {
            await session.WriteLock.WaitAsync(token);
            try
            {
                await Protocol.WriteMessageAsync(session.Stream, message, token);
            }
            finally
            {
                session.WriteLock.Release();
            }
            Log($"Message sent: {message.Type} to {session.DisplayName}");     // network activity log
        }

        private async Task SendSafeAsync(ClientSession session, NetMessage message, CancellationToken token)
        {
            try
            {
                await SendAsync(session, message, token);
            }
            catch (Exception ex) when (ex is IOException || ex is SocketException || ex is ObjectDisposedException)
            {
                Log($"Could not send to {session.DisplayName}: {ex.Message}");
                RemoveClient(session, "send failed");
            }
            catch (OperationCanceledException)
            {
                Log($"Sending to {session.DisplayName} was cancelled.");
            }
        }

        private Task BroadcastAsync(NetMessage message, ClientSession except, CancellationToken token)
        {
            ClientSession[] targets;
            lock (_clientsLock) { targets = _clients.Where(c => c != except).ToArray(); }   // copy, then send OUTSIDE the lock
            return Task.WhenAll(targets.Select(c => SendSafeAsync(c, message, token)));
        }

        /// <summary>Manager typed a message in the server window: send it to every connected client.</summary>
        public Task BroadcastFromServerAsync(string text)
        {
            if (!_running) throw new InvalidOperationException("The server is not running.");
            Log($"Broadcast sent: {text}");
            return BroadcastAsync(new NetMessage { Type = MsgType.Chat, Sender = "Manager", Text = text }, null, _token);
        }

        // ------------------------------------------------------------------ shared state (always through the locks)
        private ClientSession[] SnapshotClients()
        {
            lock (_clientsLock) { return _clients.ToArray(); }
        }

        public int ClientCount
        {
            get { lock (_clientsLock) { return _clients.Count; } }
        }

        public List<ClientInfo> GetClients()
        {
            lock (_clientsLock)
            {
                return _clients.Select(c => new ClientInfo(c.DisplayName, c.Endpoint, c.ConnectedAt)).ToList();
            }
        }

        public (int Orders, decimal Revenue) GetStats()
        {
            lock (_statsLock) { return (_orders, _revenue); }
        }

        private void RemoveClient(ClientSession session, string reason)
        {
            bool removed;
            lock (_clientsLock) { removed = _clients.Remove(session); }          // safe remove
            if (!removed) return;                                                // already removed by another task

            try { session.Tcp.Dispose(); }                                       // closes the socket and the stream
            catch (Exception ex) { Debug.WriteLine("Closing the connection failed: " + ex.Message); }

            Log($"Client disconnected: {session.DisplayName} ({session.Endpoint}) - {reason}");
            ClientsChanged?.Invoke();
        }

        private static string Clean(string value, int maxLength)
        {
            value = (value ?? "").Trim();
            return value.Length <= maxLength ? value : value.Substring(0, maxLength);
        }

        private void Log(string text) => LogMessage?.Invoke(text);
    }
}

using System.Net.Sockets;
using System.Text.Json;
using UrbanWear.Shared;

namespace ClothingStore.Networking
{
    /// <summary>
    /// The cashier's TCP client: TcpClient + ConnectAsync + NetworkStream, one asynchronous receive loop
    /// that runs while the connection is open, and a lock-protected connection state.
    /// There is ONE connection per application (singleton): the Sales screen uses it to send orders and the
    /// Network window uses it to show the conversation. No UI code here: it raises events from background tasks.
    /// </summary>
    internal sealed class NetworkClient
    {
        public static NetworkClient Instance { get; } = new NetworkClient();
        private NetworkClient() { }

        private readonly object _stateLock = new object();            // protects the connection fields below
        private readonly SemaphoreSlim _writeLock = new SemaphoreSlim(1, 1);   // one writer at a time
        private readonly List<string> _history = new List<string>();  // communication history (own lock)

        private TcpClient _tcp;
        private NetworkStream _stream;
        private CancellationTokenSource _cts;
        private Task _receiveTask;
        private bool _connecting;

        public string Name { get; private set; } = "Cashier";
        public string ServerEndpoint { get; private set; } = "";

        public event Action<string> HistoryAdded;          // raised on background threads
        public event Action<bool, string> StatusChanged;   // (connected, text)

        public bool IsConnected
        {
            get { lock (_stateLock) { return _stream != null; } }
        }

        // ------------------------------------------------------------------ connect
        public async Task ConnectAsync(string host, int port, string name)
        {
            lock (_stateLock)
            {
                if (_stream != null || _connecting)
                    throw new InvalidOperationException("The client is already connected (or connecting).");
                _connecting = true;
            }

            var tcp = new TcpClient();
            try
            {
                using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
                    await tcp.ConnectAsync(host, port, timeout.Token);      // never blocks the UI thread

                NetworkStream stream = tcp.GetStream();
                var cts = new CancellationTokenSource();
                lock (_stateLock)
                {
                    _tcp = tcp;
                    _stream = stream;
                    _cts = cts;
                    _connecting = false;
                    Name = name;
                    ServerEndpoint = host + ":" + port;
                }

                _receiveTask = Task.Run(() => ReceiveLoopAsync(stream, cts.Token));
                AddHistory($"Connected to {host}:{port} as '{name}'.");
                StatusChanged?.Invoke(true, $"Connected to {host}:{port}");

                await SendAsync(new NetMessage { Type = MsgType.Hello, Sender = name, Text = "hello" });
            }
            catch
            {
                lock (_stateLock) { _connecting = false; }
                await DisconnectAsync();       // no-op when the connection was never established
                tcp.Dispose();
                throw;                         // the window shows a friendly message
            }
        }

        // ------------------------------------------------------------------ disconnect
        public async Task DisconnectAsync()
        {
            TcpClient tcp;
            NetworkStream stream;
            CancellationTokenSource cts;
            Task receive;
            lock (_stateLock)
            {
                if (_stream == null) return;
                tcp = _tcp; stream = _stream; cts = _cts; receive = _receiveTask;
                _tcp = null; _stream = null; _cts = null; _receiveTask = null;
            }

            try
            {
                using (var t = new CancellationTokenSource(TimeSpan.FromSeconds(1)))
                    await SendOnStreamAsync(stream, new NetMessage { Type = MsgType.Bye, Sender = Name, Text = "bye" }, t.Token);
            }
            catch (Exception ex) when (ex is IOException || ex is SocketException || ex is ObjectDisposedException || ex is OperationCanceledException)
            {
                AddHistory("Goodbye message was not delivered: " + ex.Message);
            }

            cts.Cancel();                      // stops the receive loop
            tcp.Dispose();                     // closes the socket
            if (receive != null) await receive;
            cts.Dispose();

            AddHistory("Disconnected from the server.");
            StatusChanged?.Invoke(false, "Disconnected");
        }

        // ------------------------------------------------------------------ receive loop (continuous)
        private async Task ReceiveLoopAsync(NetworkStream stream, CancellationToken token)
        {
            string reason = "Disconnected.";
            try
            {
                while (!token.IsCancellationRequested)
                {
                    NetMessage message = await Protocol.ReadMessageAsync(stream, token);
                    if (message == null)
                    {
                        reason = "The server closed the connection.";      // remote disconnect detected
                        break;
                    }
                    HandleIncoming(message);
                    if (message.Type == MsgType.Shutdown)
                    {
                        reason = "The server is shutting down.";
                        break;
                    }
                }
            }
            catch (OperationCanceledException) { reason = "Disconnected."; }
            catch (IOException ex) { reason = "Connection lost: " + ex.Message; }
            catch (SocketException ex) { reason = "Network error: " + ex.Message; }
            catch (ObjectDisposedException) { reason = "Disconnected."; }
            catch (InvalidDataException ex) { reason = "Protocol error: " + ex.Message; }
            catch (JsonException ex) { reason = "Invalid message received: " + ex.Message; }
            catch (Exception ex) { reason = "Unexpected error: " + ex.Message; }
            finally
            {
                OnConnectionEnded(stream, reason);
            }
        }

        private void OnConnectionEnded(NetworkStream stream, string reason)
        {
            TcpClient tcp = null;
            CancellationTokenSource cts = null;
            bool current;
            lock (_stateLock)
            {
                current = ReferenceEquals(_stream, stream);
                if (current)
                {
                    tcp = _tcp; cts = _cts;
                    _tcp = null; _stream = null; _cts = null; _receiveTask = null;
                }
            }
            if (!current) return;              // the user already disconnected: DisconnectAsync reports it

            tcp?.Dispose();
            cts?.Dispose();
            AddHistory(reason);
            StatusChanged?.Invoke(false, reason);
        }

        private void HandleIncoming(NetMessage m)
        {
            switch (m.Type)
            {
                case MsgType.Ack: AddHistory("Server: " + m.Text); break;
                case MsgType.Notify: AddHistory("Notification: " + m.Text); break;
                case MsgType.LowStock: AddHistory($"LOW STOCK ({m.Sender}): {m.Text}"); break;
                case MsgType.Chat: AddHistory($"{m.Sender}: {m.Text}"); break;
                case MsgType.Shutdown: AddHistory("Server: " + m.Text); break;
                default: AddHistory($"Unknown message '{m.Type}' ignored."); break;
            }
        }

        // ------------------------------------------------------------------ send
        public async Task SendAsync(NetMessage message)
        {
            NetworkStream stream;
            CancellationToken token;
            lock (_stateLock)
            {
                if (_stream == null || _cts == null)
                    throw new InvalidOperationException("You are not connected to a server.");
                stream = _stream;
                token = _cts.Token;
            }
            await SendOnStreamAsync(stream, message, token);
        }

        private async Task SendOnStreamAsync(NetworkStream stream, NetMessage message, CancellationToken token)
        {
            await _writeLock.WaitAsync(token);          // the Sales screen and the Network window may send at the same time
            try
            {
                await Protocol.WriteMessageAsync(stream, message, token);
            }
            finally
            {
                _writeLock.Release();
            }

            AddHistory(message.Type switch                       // communication history: what was sent
            {
                MsgType.Order => $"Message sent: ORDER #{message.OrderId} ({Protocol.Money(message.Total)})",
                MsgType.Chat => "Message sent: " + message.Text,
                _ => "Message sent: " + message.Type
            });
        }

        // ------------------------------------------------------------------ history
        public void Log(string line) => AddHistory(line);

        public string[] GetHistory()
        {
            lock (_history) { return _history.ToArray(); }
        }

        private void AddHistory(string line)
        {
            string stamped = $"[{DateTime.Now:HH:mm:ss}] {line}";
            lock (_history)
            {
                _history.Add(stamped);
                if (_history.Count > 500) _history.RemoveAt(0);
            }
            HistoryAdded?.Invoke(stamped);
        }
    }
}

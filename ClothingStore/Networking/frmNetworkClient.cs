using System.Diagnostics;
using System.Net.Sockets;
using UrbanWear.Shared;

namespace ClothingStore.Networking
{
    /// <summary>
    /// Cashier network window (TCP client GUI): server address, port, cashier name, Connect / Disconnect,
    /// send a message to the manager, and the conversation history. Everything is asynchronous.
    /// The connection itself lives in NetworkClient.Instance, so it stays open while this window is closed
    /// and the Sales screen keeps sending orders.
    /// </summary>
    internal sealed class frmNetworkClient : Form
    {
        private readonly NetworkClient _client = NetworkClient.Instance;

        private readonly TextBox _txtHost = new TextBox();
        private readonly TextBox _txtPort = new TextBox();
        private readonly TextBox _txtName = new TextBox();
        private readonly Button _btnConnect = new Button();
        private readonly Button _btnDisconnect = new Button();
        private readonly Label _lblStatus = new Label();
        private readonly ListBox _lstHistory = new ListBox();
        private readonly TextBox _txtMessage = new TextBox();
        private readonly Button _btnSend = new Button();
        private bool _connecting;

        public frmNetworkClient()
        {
            BuildUi();

            foreach (string line in _client.GetHistory()) _lstHistory.Items.Add(line);   // history of earlier sessions
            _lstHistory.TopIndex = Math.Max(0, _lstHistory.Items.Count - 1);

            _client.HistoryAdded += OnHistoryAdded;
            _client.StatusChanged += OnStatusChanged;
            FormClosed += (s, e) =>
            {
                _client.HistoryAdded -= OnHistoryAdded;      // the connection stays open, only the window goes away
                _client.StatusChanged -= OnStatusChanged;
            };

            UpdateState(_client.IsConnected, _client.IsConnected ? "Connected to " + _client.ServerEndpoint : "Not connected");
        }

        // ------------------------------------------------------------------ UI
        private void BuildUi()
        {
            Text = "Urban Wear - Cashier network (TCP client)";
            ClientSize = new Size(660, 520);
            MinimumSize = new Size(600, 420);
            StartPosition = FormStartPosition.CenterParent;
            Font = new Font("Segoe UI", 10F);

            Controls.Add(new Label { Text = "Server address", AutoSize = true, Location = new Point(15, 15) });
            _txtHost.Text = "127.0.0.1";
            _txtHost.Location = new Point(15, 38);
            _txtHost.Size = new Size(160, 27);
            Controls.Add(_txtHost);

            Controls.Add(new Label { Text = "Port", AutoSize = true, Location = new Point(190, 15) });
            _txtPort.Text = Protocol.DefaultPort.ToString();
            _txtPort.Location = new Point(190, 38);
            _txtPort.Size = new Size(80, 27);
            _txtPort.MaxLength = 5;
            Controls.Add(_txtPort);

            Controls.Add(new Label { Text = "Cashier name", AutoSize = true, Location = new Point(285, 15) });
            _txtName.Text = string.IsNullOrWhiteSpace(frmLogin.CurrentUsername) ? "Cashier" : frmLogin.CurrentUsername;
            _txtName.Location = new Point(285, 38);
            _txtName.Size = new Size(150, 27);
            _txtName.MaxLength = 40;
            Controls.Add(_txtName);

            StyleButton(_btnConnect, "Connect", new Point(445, 34), Color.FromArgb(22, 163, 74));
            StyleButton(_btnDisconnect, "Disconnect", new Point(535, 34), Color.FromArgb(220, 38, 38));
            _btnConnect.Size = new Size(85, 34);
            _btnDisconnect.Size = new Size(110, 34);
            _btnConnect.Click += BtnConnect_Click;
            _btnDisconnect.Click += BtnDisconnect_Click;
            Controls.Add(_btnConnect);
            Controls.Add(_btnDisconnect);

            _lblStatus.AutoSize = true;
            _lblStatus.Location = new Point(15, 78);
            _lblStatus.Font = new Font("Segoe UI", 10F, FontStyle.Bold);
            Controls.Add(_lblStatus);

            _lstHistory.Location = new Point(15, 108);
            _lstHistory.Size = new Size(630, 330);
            _lstHistory.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Bottom;
            _lstHistory.HorizontalScrollbar = true;
            _lstHistory.IntegralHeight = false;
            Controls.Add(_lstHistory);

            _txtMessage.Location = new Point(15, 455);
            _txtMessage.Size = new Size(520, 27);
            _txtMessage.Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            _txtMessage.MaxLength = 500;
            _txtMessage.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; _btnSend.PerformClick(); }
            };
            Controls.Add(_txtMessage);

            StyleButton(_btnSend, "Send", new Point(545, 451), Color.FromArgb(37, 99, 235));
            _btnSend.Size = new Size(100, 34);
            _btnSend.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
            _btnSend.Click += BtnSend_Click;
            Controls.Add(_btnSend);
        }

        private static void StyleButton(Button b, string text, Point location, Color back)
        {
            b.Text = text;
            b.Location = location;
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderSize = 0;
            b.BackColor = back;
            b.ForeColor = Color.White;
            b.Cursor = Cursors.Hand;
            b.UseVisualStyleBackColor = false;
        }

        // ------------------------------------------------------------------ thread-safe updates
        private void OnHistoryAdded(string line) => RunOnUi(() =>
        {
            _lstHistory.Items.Add(line);
            if (_lstHistory.Items.Count > 500) _lstHistory.Items.RemoveAt(0);
            _lstHistory.TopIndex = _lstHistory.Items.Count - 1;
        });

        private void OnStatusChanged(bool connected, string text) => RunOnUi(() => UpdateState(connected, text));

        /// <summary>Events come from the background receive loop: InvokeRequired + BeginInvoke bring them to the UI thread.</summary>
        private void RunOnUi(Action action)
        {
            if (IsDisposed || Disposing) return;
            if (InvokeRequired)
            {
                try { BeginInvoke(action); }
                catch (InvalidOperationException ex)
                {
                    Debug.WriteLine("UI update skipped: " + ex.Message);
                }
            }
            else
            {
                action();
            }
        }

        private void UpdateState(bool connected, string text)
        {
            _lblStatus.Text = text;
            _lblStatus.ForeColor = connected ? Color.FromArgb(22, 163, 74) : Color.FromArgb(220, 38, 38);
            _btnConnect.Enabled = !connected && !_connecting;
            _btnDisconnect.Enabled = connected;
            _btnSend.Enabled = connected;
            _txtMessage.Enabled = connected;
            _txtHost.ReadOnly = _txtPort.ReadOnly = _txtName.ReadOnly = connected || _connecting;
        }

        // ------------------------------------------------------------------ buttons
        private async void BtnConnect_Click(object sender, EventArgs e)
        {
            if (_client.IsConnected)
            {
                MessageBox.Show("You are already connected.", "Connect", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            string host = _txtHost.Text.Trim();
            string name = _txtName.Text.Trim();
            if (host.Length == 0)
            {
                MessageBox.Show("Enter the server address (for example 127.0.0.1).", "Invalid address", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                _txtHost.Focus();
                return;
            }
            if (!int.TryParse(_txtPort.Text.Trim(), out int port) || port < 1 || port > 65535)
            {
                MessageBox.Show("Enter a valid port number between 1 and 65535.", "Invalid port", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                _txtPort.Focus();
                _txtPort.SelectAll();
                return;
            }
            if (name.Length == 0)
            {
                MessageBox.Show("Enter the cashier name.", "Invalid name", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                _txtName.Focus();
                return;
            }

            _connecting = true;
            UpdateState(false, $"Connecting to {host}:{port}...");
            try
            {
                await _client.ConnectAsync(host, port, name);
            }
            catch (SocketException ex)
            {
                string why = ex.SocketErrorCode switch
                {
                    SocketError.ConnectionRefused => "The server is not running, or the port number is wrong.",
                    SocketError.HostNotFound or SocketError.TryAgain => "The server address is incorrect (host not found).",
                    SocketError.TimedOut => "The connection timed out. Check the address and the network.",
                    _ => ex.Message
                };
                Fail("Connection failed: " + why);
            }
            catch (OperationCanceledException)
            {
                Fail("Connection failed: the server did not answer within 5 seconds.");
            }
            catch (IOException ex)
            {
                Fail("Network error: " + ex.Message);
            }
            catch (ArgumentException ex)
            {
                Fail("The server address is not valid: " + ex.Message);
            }
            catch (InvalidOperationException ex)
            {
                Fail(ex.Message);
            }
            finally
            {
                _connecting = false;
                UpdateState(_client.IsConnected, _client.IsConnected ? "Connected to " + _client.ServerEndpoint : "Not connected");
            }
        }

        private void Fail(string message)
        {
            _connecting = false;
            UpdateState(false, "Not connected");      // fix the status text before the message box appears
            _client.Log(message);
            MessageBox.Show(message, "Connection", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        private async void BtnDisconnect_Click(object sender, EventArgs e)
        {
            if (!_client.IsConnected)
            {
                MessageBox.Show("You are not connected.", "Disconnect", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            _btnDisconnect.Enabled = false;
            try
            {
                await _client.DisconnectAsync();
            }
            catch (Exception ex)
            {
                MessageBox.Show("Error while disconnecting: " + ex.Message, "Disconnect", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                UpdateState(_client.IsConnected, _client.IsConnected ? "Connected to " + _client.ServerEndpoint : "Disconnected");
            }
        }

        private async void BtnSend_Click(object sender, EventArgs e)
        {
            if (!_client.IsConnected)
            {
                MessageBox.Show("Connect to the server first.", "Send", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            string text = _txtMessage.Text.Trim();
            if (text.Length == 0)
            {
                MessageBox.Show("Type a message first.", "Send", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                _txtMessage.Focus();
                return;
            }

            try
            {
                await _client.SendAsync(new NetMessage { Type = MsgType.Chat, Sender = _client.Name, Text = text });
                _txtMessage.Clear();
                _txtMessage.Focus();
            }
            catch (Exception ex) when (ex is IOException || ex is SocketException || ex is InvalidOperationException || ex is OperationCanceledException)
            {
                _client.Log("Send failed: " + ex.Message);
                MessageBox.Show("The message could not be sent: " + ex.Message, "Network error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }
}

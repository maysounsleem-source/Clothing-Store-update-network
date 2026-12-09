using System.Data;
using System.Diagnostics;
using System.Net.Sockets;
using UrbanWear.Shared;

namespace ClothingStore.Server
{
    /// <summary>
    /// Manager window (TCP server GUI): Start / Stop, port, status, connected clients, received orders,
    /// server log and broadcast. All network work is asynchronous, so this window never freezes.
    /// The window is built in code (no designer file) so the whole layout is visible in one place.
    /// </summary>
    public sealed class frmServer : Form
    {
        private readonly NetworkServer _server = new NetworkServer();

        private readonly TextBox _txtPort = new TextBox();
        private readonly Button _btnStart = new Button();
        private readonly Button _btnStop = new Button();
        private readonly Label _lblStatus = new Label();
        private readonly ListView _lvClients = new ListView();
        private readonly DataGridView _dgvOrders = new DataGridView();
        private readonly DataTable _orders = new DataTable();
        private readonly ListBox _lstLog = new ListBox();
        private readonly TextBox _txtBroadcast = new TextBox();
        private readonly Button _btnBroadcast = new Button();
        private readonly Label _lblStats = new Label();

        private bool _closeAfterStop;

        public frmServer()
        {
            BuildUi();
            WireServerEvents();
            SetRunning(false);
        }

        // ------------------------------------------------------------------ UI construction
        private void BuildUi()
        {
            Text = "Urban Wear - Manager Server";
            ClientSize = new Size(980, 620);
            MinimumSize = new Size(860, 520);
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Segoe UI", 10F);

            // ---- top bar
            var top = new Panel { Dock = DockStyle.Top, Height = 56, BackColor = Color.FromArgb(235, 243, 255) };
            top.Controls.Add(new Label { Text = "Port:", AutoSize = true, Location = new Point(15, 18) });
            _txtPort.Text = Protocol.DefaultPort.ToString();
            _txtPort.Location = new Point(60, 14);
            _txtPort.Size = new Size(80, 27);
            _txtPort.MaxLength = 5;
            top.Controls.Add(_txtPort);

            StyleButton(_btnStart, "Start server", new Point(155, 11), Color.FromArgb(22, 163, 74), Color.White);
            StyleButton(_btnStop, "Stop server", new Point(285, 11), Color.FromArgb(220, 38, 38), Color.White);
            _btnStart.Click += BtnStart_Click;
            _btnStop.Click += BtnStop_Click;
            top.Controls.Add(_btnStart);
            top.Controls.Add(_btnStop);

            _lblStatus.AutoSize = true;
            _lblStatus.Location = new Point(425, 18);
            _lblStatus.Font = new Font("Segoe UI", 10F, FontStyle.Bold);
            top.Controls.Add(_lblStatus);

            // ---- bottom bar (broadcast + statistics)
            var bottom = new Panel { Dock = DockStyle.Bottom, Height = 90 };
            bottom.Controls.Add(new Label { Text = "Broadcast to all cashiers:", AutoSize = true, Location = new Point(15, 10) });
            _txtBroadcast.Location = new Point(15, 34);
            _txtBroadcast.Size = new Size(700, 27);
            _txtBroadcast.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            _txtBroadcast.MaxLength = 500;
            _txtBroadcast.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; _btnBroadcast.PerformClick(); }
            };
            bottom.Controls.Add(_txtBroadcast);
            StyleButton(_btnBroadcast, "Broadcast", new Point(730, 31), Color.FromArgb(37, 99, 235), Color.White);
            _btnBroadcast.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _btnBroadcast.Click += BtnBroadcast_Click;
            bottom.Controls.Add(_btnBroadcast);
            _lblStats.AutoSize = true;
            _lblStats.Location = new Point(15, 64);
            _lblStats.ForeColor = Color.FromArgb(30, 64, 175);
            bottom.Controls.Add(_lblStats);

            // ---- left: connected clients
            var gbClients = new GroupBox { Text = "Connected clients", Dock = DockStyle.Left, Width = 310, Padding = new Padding(8) };
            _lvClients.Dock = DockStyle.Fill;
            _lvClients.View = View.Details;
            _lvClients.FullRowSelect = true;
            _lvClients.GridLines = true;
            _lvClients.Columns.Add("Cashier", 100);
            _lvClients.Columns.Add("Address", 130);
            _lvClients.Columns.Add("Since", 60);
            gbClients.Controls.Add(_lvClients);

            // ---- centre: orders (top) + log (bottom)
            var centre = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
            centre.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            centre.RowStyles.Add(new RowStyle(SizeType.Percent, 50));

            var gbOrders = new GroupBox { Text = "Orders received from the cashiers", Dock = DockStyle.Fill, Padding = new Padding(8) };
            _orders.Columns.Add("Time", typeof(string));
            _orders.Columns.Add("Cashier", typeof(string));
            _orders.Columns.Add("Order", typeof(int));
            _orders.Columns.Add("Total", typeof(decimal));
            _orders.Columns.Add("Details", typeof(string));
            _dgvOrders.Dock = DockStyle.Fill;
            _dgvOrders.AutoGenerateColumns = false;
            _dgvOrders.AllowUserToAddRows = false;
            _dgvOrders.AllowUserToDeleteRows = false;
            _dgvOrders.ReadOnly = true;
            _dgvOrders.RowHeadersVisible = false;
            _dgvOrders.BackgroundColor = Color.White;
            _dgvOrders.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            _dgvOrders.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            AddColumn("Time", "Time", 12);
            AddColumn("Cashier", "Cashier", 18);
            AddColumn("Order", "Order #", 12);
            var total = AddColumn("Total", "Total", 16);
            total.DefaultCellStyle.Format = "C2";
            total.DefaultCellStyle.FormatProvider = System.Globalization.CultureInfo.GetCultureInfo("en-US");
            AddColumn("Details", "Details", 42);
            _dgvOrders.DataSource = _orders;
            gbOrders.Controls.Add(_dgvOrders);

            var gbLog = new GroupBox { Text = "Server log", Dock = DockStyle.Fill, Padding = new Padding(8) };
            _lstLog.Dock = DockStyle.Fill;
            _lstLog.HorizontalScrollbar = true;
            _lstLog.IntegralHeight = false;
            gbLog.Controls.Add(_lstLog);

            centre.Controls.Add(gbOrders, 0, 0);
            centre.Controls.Add(gbLog, 0, 1);

            // docking order: the Fill control first, then the edges
            Controls.Add(centre);
            Controls.Add(gbClients);
            Controls.Add(bottom);
            Controls.Add(top);
        }

        private DataGridViewTextBoxColumn AddColumn(string property, string header, float weight)
        {
            var col = new DataGridViewTextBoxColumn { DataPropertyName = property, HeaderText = header, FillWeight = weight };
            _dgvOrders.Columns.Add(col);
            return col;
        }

        private static void StyleButton(Button b, string text, Point location, Color back, Color fore)
        {
            b.Text = text;
            b.Location = location;
            b.Size = new Size(120, 34);
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderSize = 0;
            b.BackColor = back;
            b.ForeColor = fore;
            b.Cursor = Cursors.Hand;
            b.UseVisualStyleBackColor = false;
        }

        // ------------------------------------------------------------------ server events -> UI thread
        private void WireServerEvents()
        {
            // These events are raised from BACKGROUND tasks. RunOnUi marshals every update to the UI thread.
            _server.LogMessage += text => RunOnUi(() => AppendLog(text));
            _server.ClientsChanged += () => RunOnUi(RefreshClients);
            _server.StatsChanged += () => RunOnUi(RefreshStats);
            _server.OrderReceived += (cashier, m) => RunOnUi(() => AddOrderRow(cashier, m));
        }

        /// <summary>Thread-safe UI update: InvokeRequired + BeginInvoke.</summary>
        private void RunOnUi(Action action)
        {
            if (IsDisposed || Disposing) return;
            if (InvokeRequired)
            {
                try { BeginInvoke(action); }
                catch (InvalidOperationException ex)       // the window handle is gone (form closing)
                {
                    Debug.WriteLine("UI update skipped: " + ex.Message);
                }
            }
            else
            {
                action();
            }
        }

        private void AppendLog(string text)
        {
            _lstLog.Items.Add($"[{DateTime.Now:HH:mm:ss}] {text}");
            if (_lstLog.Items.Count > 1000) _lstLog.Items.RemoveAt(0);
            _lstLog.TopIndex = _lstLog.Items.Count - 1;
        }

        private void RefreshClients()
        {
            List<ClientInfo> clients = _server.GetClients();           // snapshot taken under the server's lock
            _lvClients.BeginUpdate();
            _lvClients.Items.Clear();
            foreach (ClientInfo c in clients)
                _lvClients.Items.Add(new ListViewItem(new[] { c.Name, c.Endpoint, c.ConnectedAt.ToString("HH:mm:ss") }));
            _lvClients.EndUpdate();
            RefreshStats();
        }

        private void RefreshStats()
        {
            var (orders, revenue) = _server.GetStats();
            _lblStats.Text = $"Clients: {_server.ClientCount}   |   Orders received: {orders}   |   Revenue reported: {Protocol.Money(revenue)}";
        }

        private void AddOrderRow(string cashier, NetMessage m)
        {
            _orders.Rows.Add(DateTime.Now.ToString("HH:mm:ss"), cashier, m.OrderId, m.Total, m.Text);
            if (_dgvOrders.RowCount > 0) _dgvOrders.FirstDisplayedScrollingRowIndex = _dgvOrders.RowCount - 1;
        }

        // ------------------------------------------------------------------ buttons
        private void BtnStart_Click(object sender, EventArgs e)
        {
            if (_server.IsRunning)
            {
                MessageBox.Show("The server is already running.", "Start server", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (!int.TryParse(_txtPort.Text.Trim(), out int port) || port < 1 || port > 65535)
            {
                MessageBox.Show("Enter a valid port number between 1 and 65535.", "Invalid port", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                _txtPort.Focus();
                _txtPort.SelectAll();
                return;
            }

            try
            {
                _server.Start(port);
                SetRunning(true);
            }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.AddressAlreadyInUse)
            {
                AppendLog($"Network error: port {port} is already in use.");
                MessageBox.Show($"Port {port} is already in use by another program. Choose a different port.",
                    "Port in use", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            catch (SocketException ex)
            {
                AppendLog("Network error: " + ex.Message);
                MessageBox.Show("The server could not start: " + ex.Message, "Network error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            catch (InvalidOperationException ex)
            {
                MessageBox.Show(ex.Message, "Start server", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private async void BtnStop_Click(object sender, EventArgs e)
        {
            if (!_server.IsRunning)
            {
                MessageBox.Show("The server is not running.", "Stop server", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            _btnStop.Enabled = false;
            _lblStatus.Text = "Stopping...";
            _lblStatus.ForeColor = Color.DarkOrange;
            try
            {
                await _server.StopAsync();
            }
            catch (Exception ex)
            {
                AppendLog("Error while stopping: " + ex.Message);
                MessageBox.Show("Error while stopping the server: " + ex.Message, "Stop server", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                SetRunning(_server.IsRunning);          // restores the buttons (the server can be started again)
                RefreshClients();
            }
        }

        private async void BtnBroadcast_Click(object sender, EventArgs e)
        {
            if (!_server.IsRunning)
            {
                MessageBox.Show("Start the server first.", "Broadcast", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            string text = _txtBroadcast.Text.Trim();
            if (text.Length == 0)
            {
                MessageBox.Show("Type a message to broadcast.", "Broadcast", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                _txtBroadcast.Focus();
                return;
            }
            if (_server.ClientCount == 0)
            {
                MessageBox.Show("No cashier is connected yet.", "Broadcast", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            try
            {
                await _server.BroadcastFromServerAsync(text);
                _txtBroadcast.Clear();
                _txtBroadcast.Focus();
            }
            catch (Exception ex) when (ex is InvalidOperationException || ex is OperationCanceledException)
            {
                MessageBox.Show("The message could not be sent: " + ex.Message, "Broadcast", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void SetRunning(bool running)
        {
            _btnStart.Enabled = !running;
            _btnStop.Enabled = running;
            _txtPort.ReadOnly = running;
            _btnBroadcast.Enabled = running;
            _txtBroadcast.Enabled = running;
            _lblStatus.Text = running ? $"Listening on port {_server.Port}" : "Server stopped";
            _lblStatus.ForeColor = running ? Color.FromArgb(22, 163, 74) : Color.FromArgb(220, 38, 38);
            RefreshStats();
        }

        // ------------------------------------------------------------------ graceful shutdown
        protected override async void OnFormClosing(FormClosingEventArgs e)
        {
            if (_server.IsRunning && !_closeAfterStop)
            {
                // do not close yet: stop the listener and every connection first (without blocking the UI thread)
                e.Cancel = true;
                _closeAfterStop = true;
                try
                {
                    await _server.StopAsync();
                }
                catch (Exception ex)
                {
                    Debug.WriteLine("Error while stopping at exit: " + ex.Message);
                }
                finally
                {
                    Close();
                }
                return;
            }
            base.OnFormClosing(e);
        }
    }
}

using ClothingStore.Networking;

namespace ClothingStore
{
    public partial class frmMain : Form
    {
        private readonly frmLogin _login;
        private bool _loggingOut;
        private bool _networkClosed;
        private frmNetworkClient _networkForm;

        public frmMain() : this(null) { }

        public frmMain(frmLogin login)
        {
            InitializeComponent();
            _login = login;
            btnDashboard.Click += (s, e) => ShowPage(new ucDashboard(), btnDashboard);
            btnProducts.Click += (s, e) => ShowPage(new ucProducts(), btnProducts);
            btnSizesColors.Click += (s, e) => ShowPage(new ucSizesColors(), btnSizesColors);
            btnInventory.Click += (s, e) => ShowPage(new ucInventory(), btnInventory);
            btnSales.Click += (s, e) => ShowPage(new ucSales(), btnSales);
            btnReports.Click += (s, e) => ShowPage(new ucReports(), btnReports);
            btnNetwork.Click += (s, e) => OpenNetworkWindow();
            // closing / logging out must not leave the TCP connection open: disconnect first (asynchronously), then close
            FormClosing += async (s, e) =>
            {
                if (NetworkClient.Instance.IsConnected && !_networkClosed)
                {
                    e.Cancel = true;
                    _networkClosed = true;
                    try { await NetworkClient.Instance.DisconnectAsync(); }
                    catch (Exception ex) { System.Diagnostics.Debug.WriteLine("Disconnect at exit failed: " + ex.Message); }
                    finally { Close(); }
                }
            };
            btnLogout.Click += (s, e) => { _loggingOut = true; _login?.Show(); Close(); };
            FormClosed += (s, e) => { if (!_loggingOut) Application.Exit(); };
            ShowPage(new ucDashboard(), btnDashboard);
        }

        private void OpenNetworkWindow()
        {
            if (_networkForm == null || _networkForm.IsDisposed)
            {
                _networkForm = new frmNetworkClient();
                _networkForm.Show(this);
            }
            else
            {
                _networkForm.Activate();
            }
        }

        private void ShowPage(UserControl page, Button active)
        {
            pnlContent.Controls.Clear();
            page.Dock = DockStyle.Fill;
            pnlContent.Controls.Add(page);
            foreach (Control c in pnlSidebar.Controls)
                if (c is Button b && b != btnLogout)
                    b.BackColor = (b == active) ? Color.White : Color.FromArgb(235, 243, 255);
        }
    }
}

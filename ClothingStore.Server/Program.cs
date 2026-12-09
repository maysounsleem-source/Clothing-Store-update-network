namespace ClothingStore.Server
{
    internal static class Program
    {
        [STAThread]
        static void Main()
        {
            ApplicationConfiguration.Initialize();

            // last line of defence: show unexpected UI-thread errors instead of crashing the server window
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (s, e) =>
                MessageBox.Show("Unexpected error: " + e.Exception.Message, "Urban Wear Server",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);

            Application.Run(new frmServer());
        }
    }
}

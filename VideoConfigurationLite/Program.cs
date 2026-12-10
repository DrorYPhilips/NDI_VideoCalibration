namespace VideoConfigurationLite;

static class Program
{
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool TerminateProcess(IntPtr process, uint exitCode);

    [STAThread]
    static void Main()
    {
        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm());

        // The form has already stopped discovery, video and the grabber client. After the NDI library
        // has been used, normal process teardown can block forever, leaving a windowless process.
        TerminateProcess(GetCurrentProcess(), 0);
    }
}
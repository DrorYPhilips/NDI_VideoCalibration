using System.Diagnostics;
using System.Reflection;
using VideoConfigurationLite;

internal static class ShutdownTests
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length != 0)
        {
            RunChild(args[0], args[1]);
            return 0;
        }

        foreach (string operation in new[] { "discovery", "video" })
        {
            string marker = Path.GetTempFileName();
            try
            {
                var start = new ProcessStartInfo(Environment.ProcessPath!)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                start.ArgumentList.Add(operation);
                start.ArgumentList.Add(marker);
                using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start shutdown test.");
                if (!process.WaitForExit(10000))
                {
                    process.Kill();
                    throw new Exception($"{operation} shutdown left the process running.");
                }
                string result = File.ReadAllText(marker);
                if (process.ExitCode != 0 || result != "finished")
                    throw new Exception($"{operation} shutdown exited with code {process.ExitCode}, marker '{result}'.");
                Console.WriteLine($"{operation} shutdown completed before process exit.");
            }
            finally { File.Delete(marker); }
        }
        return 0;
    }

    private static void RunChild(string operation, string marker)
    {
        ApplicationConfiguration.Initialize();
        using var form = new MainForm { ShowInTaskbar = false, Opacity = 0 };
        var type = typeof(MainForm);
        FieldInfo Field(string name) => type.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new MissingFieldException(type.Name, name);

        ((TextBox)Field("address").GetValue(form)!).Text = "127.0.0.1:1";
        var cancellation = operation == "discovery"
            ? (CancellationTokenSource)Field("discoveryCancellation").GetValue(form)!
            : new CancellationTokenSource();
        if (operation == "video") Field("videoCancellation").SetValue(form, cancellation);
        using var started = new ManualResetEventSlim();
        Task work = Task.Run(() =>
        {
            started.Set();
            cancellation.Token.WaitHandle.WaitOne();
            Thread.Sleep(400);
            File.WriteAllText(marker, "finished");
        });
        started.Wait();
        Field(operation == "discovery" ? "videoDiscoveryTask" : "videoTask").SetValue(form, work);
        using var timer = new System.Windows.Forms.Timer { Interval = 200 };
        timer.Tick += (_, _) => { timer.Stop(); form.Close(); };
        form.Shown += (_, _) => timer.Start();
        Application.Run(form);
    }
}

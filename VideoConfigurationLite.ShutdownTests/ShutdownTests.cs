using System.Diagnostics;
using System.Drawing.Imaging;
using System.Reflection;
using System.Runtime.InteropServices;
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

        TestMonochromeBitmap();
        TestPickingFeedback();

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

    private static void TestMonochromeBitmap()
    {
        byte[] pixels = [0, 128, 255, 254, 129, 1];
        using var bitmap = MainForm.CreateMonochromeBitmap(new GrayFrame(3, 2, pixels, 0));
        using var stream = new MemoryStream();
        bitmap.Save(stream, ImageFormat.Bmp);
        byte[] file = stream.ToArray();
        if (BitConverter.ToUInt16(file, 28) != 8 || BitConverter.ToUInt32(file, 30) != 0)
            throw new Exception("Saved BMP must be uncompressed and 8 bits per pixel.");

        stream.Position = 0;
        using var saved = new Bitmap(stream);
        if (saved.PixelFormat != PixelFormat.Format8bppIndexed)
            throw new Exception("Saved BMP is not 8-bit indexed.");
        for (int i = 0; i < 256; i++)
        {
            Color color = saved.Palette.Entries[i];
            if (color.R != i || color.G != i || color.B != i)
                throw new Exception("Saved BMP palette is not grayscale.");
        }
        var data = saved.LockBits(new Rectangle(0, 0, 3, 2), ImageLockMode.ReadOnly, PixelFormat.Format8bppIndexed);
        try
        {
            var row = new byte[3];
            for (int y = 0; y < 2; y++)
            {
                Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), row, 0, row.Length);
                if (!row.SequenceEqual(pixels.Skip(y * 3).Take(3)))
                    throw new Exception("Saved BMP pixel values or row order differ from the displayed frame.");
            }
        }
        finally { saved.UnlockBits(data); }
        Console.WriteLine("8-bit monochrome BMP checks passed.");
    }

    private static void TestPickingFeedback()
    {
        using var form = new MainForm();
        var type = typeof(MainForm);
        FieldInfo Field(string name) => type.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new MissingFieldException(type.Name, name);
        object? Call(string name, params object[] args) =>
            (type.GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new MissingMethodException(type.Name, name)).Invoke(form, args);
        var black = (Button)Field("pickBlack").GetValue(form)!;
        var white = (Button)Field("pickWhite").GetValue(form)!;
        var manual = (Button)Field("autoCal").GetValue(form)!;
        var instruction = (Label)Field("pickInstruction").GetValue(form)!;
        var points = (Label)Field("pointStatus").GetValue(form)!;
        var preview = (Control)Field("preview").GetValue(form)!;
        var modeType = type.GetNestedType("PickMode", BindingFlags.NonPublic)!;
        Point ViewPoint(float x, float y) => Point.Round((PointF)preview.GetType().GetMethod("ImageToView")!
            .Invoke(preview, [new PointF(x, y)])!);
        preview.Size = new Size(100, 100);
        preview.GetType().GetProperty("Image")!.SetValue(preview, new Bitmap(8, 8));
        Field("displayedFrame").SetValue(form, new GrayFrame(8, 8, Enumerable.Range(0, 64).Select(i => (byte)i).ToArray(), 0));
        Field("connected").SetValue(form, true);
        Call("SetBusy", false);
        Color normalBlack = black.BackColor, normalWhite = white.BackColor, normalManual = manual.BackColor;

        Call("StartPicking", Enum.Parse(modeType, "Black"));
        if (black.BackColor == normalBlack || white.BackColor != normalWhite || preview.Cursor != Cursors.Cross
            || !instruction.Text.Contains("black pixel"))
            throw new Exception("Black picking must highlight its button and show crosshair guidance.");
        Call("SelectPixel", new Point(-1, -1));
        if (black.BackColor == normalBlack)
            throw new Exception("Clicking outside the image must not finish picking.");
        Call("SelectPixel", ViewPoint(2.5f, 2.5f));
        if (black.BackColor != normalBlack || preview.Cursor != Cursors.Default
            || !instruction.Text.Contains("Pick white point") || !points.Text.Contains("Black (2, 2): 18"))
            throw new Exception($"Selecting black must show its value and guide the user to white: {points.Text}; {instruction.Text}; cursor {preview.Cursor}.");

        Call("StartPicking", Enum.Parse(modeType, "White"));
        if (white.BackColor == normalWhite || preview.Cursor != Cursors.Cross
            || !instruction.Text.Contains("white pixel"))
            throw new Exception("White picking must highlight its button and show crosshair guidance.");
        Call("SelectPixel", ViewPoint(6.5f, 6.5f));
        if (white.BackColor != normalWhite || manual.BackColor == normalManual
            || !instruction.Text.Contains("Manual calibration") || !points.Text.Contains("White (6, 6): 54"))
            throw new Exception("Selecting both points must highlight manual calibration and show their values.");

        Call("SetBusy", true);
        if (manual.BackColor != normalManual)
            throw new Exception("Manual calibration must not be highlighted while unavailable.");
        Call("SetBusy", false);
        if (manual.BackColor == normalManual)
            throw new Exception("Manual calibration highlight must return when available.");
        Call("ClearPreview", true);
        if (manual.BackColor != normalManual || !instruction.Text.Contains("Waiting for live video"))
            throw new Exception("Temporary video loss must hide the highlight and explain the wait.");
        preview.GetType().GetProperty("Image")!.SetValue(preview, new Bitmap(8, 8));
        Field("displayedFrame").SetValue(form, new GrayFrame(8, 8, new byte[64], 0));
        Call("UpdatePixel");
        if (manual.BackColor == normalManual)
            throw new Exception("Manual calibration highlight must return when video resumes.");
        Call("ClearPreview", false);
        if (manual.BackColor != normalManual || preview.Cursor != Cursors.Default)
            throw new Exception("Clearing the video must reset picking feedback.");
        Console.WriteLine("Manual calibration guidance checks passed.");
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

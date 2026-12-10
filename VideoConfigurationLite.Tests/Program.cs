using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Drawing;
using VideoConfigurationLite;

using var listener = new HttpListener();
using var socket = new TcpListener(IPAddress.Loopback, 0);
socket.Start();
int port = ((IPEndPoint)socket.LocalEndpoint).Port;
socket.Stop();
listener.Prefixes.Add($"http://127.0.0.1:{port}/");
listener.Start();

int brightness = 0;
int contrast = 100;
bool mismatch = false;
bool missingSession = false;
const string session = "abc123";
using var stop = new CancellationTokenSource();
var server = Task.Run(async () =>
{
    while (!stop.IsCancellationRequested)
    {
        HttpListenerContext context;
        try { context = await listener.GetContextAsync(); }
        catch (HttpListenerException) when (stop.IsCancellationRequested) { break; }

        var q = context.Request.QueryString;
        string reply;
        if (q["method"] == "login")
        {
            reply = q["id"] == "Admin" && q["pass"] == "5f4dcc3b5aa765d61d8327deb882cf99"
                ? (missingSession ? """{"status":0}""" : """{"status":0,"sid":"abc123"}""")
                : """{"status":36}""";
        }
        else if (context.Request.Headers["Cookie"] != "sid=" + session)
            reply = """{"status":37}""";
        else if (q["method"] == "get-video-config")
            reply = $$"""{"status":0,"brightness":{{brightness}},"contrast":{{contrast}}}""";
        else if (q["method"] == "set-video-config")
        {
            if (!mismatch)
            {
                brightness = int.Parse(q["brightness"]!);
                contrast = int.Parse(q["contrast"]!);
            }
            reply = """{"status":0}""";
        }
        else reply = """{"status":5}""";

        byte[] body = Encoding.UTF8.GetBytes(reply);
        context.Response.ContentType = "application/json";
        context.Response.ContentLength64 = body.Length;
        await context.Response.OutputStream.WriteAsync(body);
        context.Response.Close();
    }
});

static void Check(bool condition, string message)
{
    if (!condition) throw new Exception(message);
}

static async Task ExpectFailure<T>(Func<Task> action) where T : Exception
{
    try { await action(); }
    catch (T) { return; }
    throw new Exception($"Expected {typeof(T).Name}.");
}

try
{
    byte[] packed = [12, 0, 34, 128, 99, 99, 56, 129, 78, 254, 99, 99];
    var luminance = VideoPixels.ExtractUyvy(packed, 2, 2, 6);
    Check(luminance.SequenceEqual(new byte[] { 0, 128, 129, 254 }), "UYVY luminance or stride is incorrect.");
    Check(VideoPixels.CorrectValue(128) == 128 && VideoPixels.CorrectValue(129) == 130
        && VideoPixels.CorrectValue(254) == 255 && VideoPixels.CorrectValue(255) == 255,
        "Original pixel-value correction differs.");
    var histogram = VideoPixels.Histogram(new byte[] { 0, 128, 129, 129, 255 });
    Check(histogram.Sum() == 5 && histogram[0] == 1 && histogram[128] == 1
        && histogram[129] == 2 && histogram[130] == 0 && histogram[255] == 1,
        "Histogram must count raw luminance values, without display correction.");
    Check(VideoPixels.MapPoint(new Point(0, 49), new Size(200, 200), new Size(200, 100)) is null,
        "Letterboxing must not select a pixel.");
    Check(VideoPixels.MapPoint(new Point(199, 149), new Size(200, 200), new Size(200, 100)) == new Point(199, 99),
        "Image coordinates must account for scaling and letterboxing.");
    Check(VideoPixels.PixelCenter(new Point(0, 0), new Size(400, 400), new Size(200, 100)) == new PointF(1, 101)
        && VideoPixels.PixelCenter(new Point(199, 99), new Size(400, 400), new Size(200, 100)) == new PointF(399, 299),
        "Selection marker must be centered on the measured pixel, accounting for letterboxing.");
    try { VideoPixels.ExtractUyvy(new byte[8], 2, 2, 3); throw new Exception("Invalid stride accepted."); }
    catch (ArgumentException) { }
    using (var cancelled = new CancellationTokenSource())
    {
        cancelled.Cancel();
        try { NdiVideo.Find("", "", cancelled.Token); throw new Exception("Cancelled discovery started."); }
        catch (OperationCanceledException) when (cancelled.IsCancellationRequested) { }
    }
    int searchCalls = 0;
    Check(await CalibrationSearch.FindHighestAtOrBelow(-100, 100, 0, b => { searchCalls++; return Task.FromResult(Math.Max(0, b + 40)); }) == -40
        && searchCalls < 14, "Black search must find the highest brightness that still reads 0.");
    Check(await CalibrationSearch.FindLowestAtOrAbove(50, 200, 255, c => Task.FromResult(Math.Min(255, (c - 50) * 2))) == 178,
        "White search must find the lowest contrast that reaches 255.");
    Check(await CalibrationSearch.FindHighestAtOrBelow(-100, 100, 0, b => Task.FromResult(b + 150)) is null
        && await CalibrationSearch.FindLowestAtOrAbove(50, 200, 255, c => Task.FromResult(c)) is null,
        "Unreachable targets must be reported.");
    Console.WriteLine("UYVY conversion and coordinate checks passed.");
    if (Environment.GetEnvironmentVariable("LITE_NDI_TEST") == "1")
        await NdiLoopback.Run();

    using var client = new MagewellClient();
    string address = $"127.0.0.1:{port}";
    await ExpectFailure<ArgumentException>(() => client.ConnectAsync(address, "other", "password"));
    await ExpectFailure<InvalidOperationException>(() => client.ConnectAsync(address, "Admin", "wrong"));
    missingSession = true;
    await ExpectFailure<InvalidOperationException>(() => client.ConnectAsync(address, "Admin", "password"));
    missingSession = false;
    Check(await client.ConnectAsync(address, "Admin", "password") == (0, 100), "Initial settings differ.");
    Check(await client.ApplyAsync(-15, 140) == (-15, 140), "Applied settings were not read back.");
    await ExpectFailure<ArgumentOutOfRangeException>(() => client.ApplyAsync(101, 100));
    mismatch = true;
    await ExpectFailure<InvalidOperationException>(() => client.ApplyAsync(10, 100));
    client.Disconnect();
    await ExpectFailure<InvalidOperationException>(() => client.ReadSettingsAsync());
    Console.WriteLine("Magewell client integration checks passed.");
}
finally
{
    stop.Cancel();
    listener.Stop();
    await server;
}

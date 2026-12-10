using System.Runtime.InteropServices;
using VideoConfigurationLite;

internal static class NdiLoopback
{
    [StructLayout(LayoutKind.Sequential)]
    private struct SendSettings
    {
        public IntPtr Name;
        public IntPtr Groups;
        [MarshalAs(UnmanagedType.I1)] public bool ClockVideo;
        [MarshalAs(UnmanagedType.I1)] public bool ClockAudio;
    }

    [DllImport("Processing.NDI.Lib.x64.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr NDIlib_send_create(ref SendSettings settings);
    [DllImport("Processing.NDI.Lib.x64.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern void NDIlib_send_send_video_v2(IntPtr sender, ref NdiNative.VideoFrame frame);
    [DllImport("Processing.NDI.Lib.x64.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern void NDIlib_send_destroy(IntPtr sender);

    public static async Task Run()
    {
        if (!NdiNative.NDIlib_initialize()) throw new Exception("NDI initialize failed.");
        string sourceName = "VideoConfigurationLiteTest-" + Guid.NewGuid().ToString("N");
        IntPtr name = Marshal.StringToCoTaskMemUTF8(sourceName);
        IntPtr group = Marshal.StringToCoTaskMemUTF8("IntraSight");
        var settings = new SendSettings { Name = name, Groups = group };
        IntPtr sender = NDIlib_send_create(ref settings);
        if (sender == IntPtr.Zero) throw new Exception("NDI sender creation failed.");
        using var stop = new CancellationTokenSource();
        const int width = 640, height = 360;
        var pixels = new byte[width * height * 2];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x += 2)
            {
                int offset = (y * width + x) * 2;
                pixels[offset] = pixels[offset + 2] = 128;
                pixels[offset + 1] = pixels[offset + 3] = x < width / 2 ? (byte)0 : (byte)255;
            }
        var pin = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        var sendTask = Task.Run(async () =>
        {
            var frame = new NdiNative.VideoFrame
            {
                Width = width, Height = height, FourCC = NdiNative.Uyvy,
                FrameRateN = 30, FrameRateD = 1, AspectRatio = (float)width / height,
                FrameFormat = 1, Timecode = long.MaxValue, Data = pin.AddrOfPinnedObject(),
                Stride = width * 2
            };
            while (!stop.IsCancellationRequested)
            {
                NDIlib_send_send_video_v2(sender, ref frame);
                await Task.Delay(33);
            }
        });
        try
        {
            var sources = await Task.Run(() => NdiVideo.Find("IntraSight", "127.0.0.1"));
            var source = sources.SingleOrDefault(s => s.Name.Contains(sourceName, StringComparison.Ordinal))
                ?? throw new Exception("Test NDI source was not discovered.");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            GrayFrame? received = null;
            await Task.Run(() => NdiVideo.Receive(source, timeout.Token, frame =>
            {
                received = frame;
                timeout.Cancel();
            }));
            if (received is null || received.Width != width || received.Height != height)
                throw new Exception("NDI receiver did not get the expected frame.");
            if (received.Pixels[height / 2 * width + width / 4] > 4
                || received.Pixels[height / 2 * width + width * 3 / 4] < 251)
                throw new Exception("NDI black/white luminance did not survive the pipeline.");
            Console.WriteLine("NDI discovery, receive, and pixel measurements passed.");
        }
        finally
        {
            stop.Cancel();
            await sendTask;
            pin.Free();
            NDIlib_send_destroy(sender);
            Marshal.FreeCoTaskMem(name);
            Marshal.FreeCoTaskMem(group);
        }
    }
}

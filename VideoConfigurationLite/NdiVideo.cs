using System.Drawing;
using System.Runtime.InteropServices;

namespace VideoConfigurationLite;

internal sealed record NdiSource(string Name, string Address)
{
    public override string ToString() => $"{Name} ({Address})";
}

internal sealed record GrayFrame(int Width, int Height, byte[] Pixels, long ReceivedAt);

internal static class VideoPixels
{
    public static byte[] ExtractUyvy(ReadOnlySpan<byte> data, int width, int height, int stride)
    {
        if (width <= 0 || height <= 0 || width % 2 != 0 || width > 8192 || height > 8192
            || stride < width * 2 || (long)stride * height > data.Length)
            throw new ArgumentException("Invalid UYVY frame dimensions or stride.");

        var result = new byte[width * height];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
                result[y * width + x] = data[y * stride + x * 2 + 1];
        return result;
    }

    public static int CorrectValue(byte value) => value > 128 && value < 255 ? value + 1 : value;

    public static int[] Histogram(ReadOnlySpan<byte> pixels)
    {
        var counts = new int[256];
        foreach (byte value in pixels) counts[value]++;
        return counts;
    }

    public static PointF PixelCenter(Point pixel, Size viewport, Size image)
    {
        double scale = Math.Min((double)viewport.Width / image.Width, (double)viewport.Height / image.Height);
        return new PointF(
            (float)((viewport.Width - image.Width * scale) / 2 + (pixel.X + 0.5) * scale),
            (float)((viewport.Height - image.Height * scale) / 2 + (pixel.Y + 0.5) * scale));
    }

    public static Point? MapPoint(Point point, Size viewport, Size image)
    {
        if (viewport.Width <= 0 || viewport.Height <= 0 || image.Width <= 0 || image.Height <= 0)
            return null;
        double scale = Math.Min((double)viewport.Width / image.Width, (double)viewport.Height / image.Height);
        double left = (viewport.Width - image.Width * scale) / 2;
        double top = (viewport.Height - image.Height * scale) / 2;
        double x = (point.X - left) / scale;
        double y = (point.Y - top) / scale;
        if (x < 0 || y < 0 || x >= image.Width || y >= image.Height) return null;
        return new Point((int)x, (int)y);
    }
}

internal static class NdiNative
{
    private const string Library = "Processing.NDI.Lib.x64.dll";
    public const int Uyvy = 0x59565955;

    [StructLayout(LayoutKind.Sequential)]
    public struct Source
    {
        public IntPtr Name;
        public IntPtr Address;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct FindSettings
    {
        [MarshalAs(UnmanagedType.I1)] public bool ShowLocal;
        public IntPtr Groups;
        public IntPtr ExtraIps;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ReceiveSettings
    {
        public Source Source;
        public int ColorFormat;
        public int Bandwidth;
        [MarshalAs(UnmanagedType.I1)] public bool AllowFields;
        public IntPtr Name;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct VideoFrame
    {
        public int Width, Height, FourCC, FrameRateN, FrameRateD;
        public float AspectRatio;
        public int FrameFormat;
        public long Timecode;
        public IntPtr Data;
        public int Stride;
        public IntPtr Metadata;
        public long Timestamp;
    }

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    public static extern bool NDIlib_initialize();
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr NDIlib_find_create_v2(ref FindSettings settings);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    public static extern bool NDIlib_find_wait_for_sources(IntPtr finder, uint timeout);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr NDIlib_find_get_current_sources(IntPtr finder, out uint count);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern void NDIlib_find_destroy(IntPtr finder);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr NDIlib_recv_create_v3(ref ReceiveSettings settings);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern int NDIlib_recv_capture_v3(IntPtr receiver, out VideoFrame frame,
        IntPtr audio, IntPtr metadata, uint timeout);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern void NDIlib_recv_free_video_v2(IntPtr receiver, ref VideoFrame frame);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    public static extern void NDIlib_recv_destroy(IntPtr receiver);
}

internal static class NdiVideo
{
    private static void Initialize()
    {
        if (!Environment.Is64BitProcess)
            throw new InvalidOperationException("NDI video requires the Windows x64 build.");
        if (!NdiNative.NDIlib_initialize())
            throw new InvalidOperationException("NDI initialization failed; this CPU may not be supported.");
    }

    public static List<NdiSource> Find(string groups, string extraIp, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        Initialize();
        IntPtr group = string.IsNullOrWhiteSpace(groups) ? IntPtr.Zero : Marshal.StringToCoTaskMemUTF8(groups.Trim());
        IntPtr ip = string.IsNullOrWhiteSpace(extraIp) ? IntPtr.Zero : Marshal.StringToCoTaskMemUTF8(extraIp.Trim());
        try
        {
            var settings = new NdiNative.FindSettings { ShowLocal = true, Groups = group, ExtraIps = ip };
            IntPtr finder = NdiNative.NDIlib_find_create_v2(ref settings);
            if (finder == IntPtr.Zero) throw new InvalidOperationException("NDI source discovery could not start.");
            try
            {
                var until = Environment.TickCount64 + 4000;
                while (Environment.TickCount64 < until)
                {
                    token.ThrowIfCancellationRequested();
                    NdiNative.NDIlib_find_wait_for_sources(finder, 250);
                }
                token.ThrowIfCancellationRequested();
                IntPtr sources = NdiNative.NDIlib_find_get_current_sources(finder, out uint count);
                var result = new List<NdiSource>();
                int size = Marshal.SizeOf<NdiNative.Source>();
                for (int i = 0; i < count; i++)
                {
                    var source = Marshal.PtrToStructure<NdiNative.Source>(IntPtr.Add(sources, checked(i * size)));
                    string? name = Marshal.PtrToStringUTF8(source.Name);
                    string? address = Marshal.PtrToStringUTF8(source.Address);
                    if (!string.IsNullOrEmpty(name))
                        result.Add(new NdiSource(name, address ?? ""));
                }
                return result;
            }
            finally { NdiNative.NDIlib_find_destroy(finder); }
        }
        finally
        {
            Marshal.FreeCoTaskMem(group);
            Marshal.FreeCoTaskMem(ip);
        }
    }

    public static void Receive(NdiSource source, CancellationToken token, Action<GrayFrame> onFrame)
    {
        Initialize();
        IntPtr name = Marshal.StringToCoTaskMemUTF8(source.Name);
        IntPtr address = string.IsNullOrEmpty(source.Address) ? IntPtr.Zero : Marshal.StringToCoTaskMemUTF8(source.Address);
        try
        {
            var settings = new NdiNative.ReceiveSettings
            {
                Source = new NdiNative.Source { Name = name, Address = address },
                ColorFormat = 1,
                Bandwidth = 100,
                AllowFields = false
            };
            IntPtr receiver = NdiNative.NDIlib_recv_create_v3(ref settings);
            if (receiver == IntPtr.Zero) throw new InvalidOperationException("NDI receiver could not be created.");
            try
            {
                long lastFrameAt = 0;
                while (!token.IsCancellationRequested)
                {
                    int kind = NdiNative.NDIlib_recv_capture_v3(receiver, out var frame, IntPtr.Zero, IntPtr.Zero, 250);
                    if (kind == 4) throw new InvalidOperationException("NDI video connection was lost.");
                    if (kind != 1) continue;
                    try
                    {
                        if (Environment.TickCount64 - lastFrameAt < 66) continue;
                        if (frame.FourCC != NdiNative.Uyvy)
                            throw new InvalidOperationException("Unsupported NDI frame format; UYVY is required for measurement.");
                        int stride = frame.Stride == 0 ? checked(frame.Width * 2) : frame.Stride;
                        if (frame.Data == IntPtr.Zero || frame.Width <= 0 || frame.Height <= 0
                            || frame.Width > 8192 || frame.Height > 8192 || stride < frame.Width * 2
                            || (long)stride * frame.Height > 128 * 1024 * 1024)
                            throw new InvalidOperationException("NDI returned an invalid video frame.");
                        var packed = new byte[stride * frame.Height];
                        Marshal.Copy(frame.Data, packed, 0, packed.Length);
                        var pixels = VideoPixels.ExtractUyvy(packed, frame.Width, frame.Height, stride);
                        lastFrameAt = Environment.TickCount64;
                        onFrame(new GrayFrame(frame.Width, frame.Height, pixels, lastFrameAt));
                    }
                    finally { NdiNative.NDIlib_recv_free_video_v2(receiver, ref frame); }
                }
            }
            finally { NdiNative.NDIlib_recv_destroy(receiver); }
        }
        finally
        {
            Marshal.FreeCoTaskMem(name);
            Marshal.FreeCoTaskMem(address);
        }
    }
}

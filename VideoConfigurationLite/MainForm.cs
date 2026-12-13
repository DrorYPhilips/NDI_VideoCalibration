using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace VideoConfigurationLite;

internal sealed class MainForm : Form
{
    private readonly MagewellClient client = new();
    private readonly TextBox address = new() { Text = "172.22.2.2", Dock = DockStyle.Fill };
    private readonly TextBox username = new() { Text = "Admin", Dock = DockStyle.Fill };
    private readonly TextBox password = new() { Text = "Admin", UseSystemPasswordChar = true, Dock = DockStyle.Fill };
    private readonly Button fullAuto = new() { Text = "Auto calibration", AutoSize = true, Enabled = false };
    private readonly Button saveBmp = new() { Text = "Save frame (BMP)", AutoSize = true };
    private readonly NumericUpDown brightness = new() { Minimum = -100, Maximum = 100, Width = 70 };
    private readonly NumericUpDown contrast = new() { Minimum = 50, Maximum = 200, Value = 100, Width = 70 };
    private readonly TrackBar brightnessSlider = new() { Minimum = -100, Maximum = 100, TickStyle = TickStyle.None, Dock = DockStyle.Fill };
    private readonly TrackBar contrastSlider = new() { Minimum = 50, Maximum = 200, Value = 100, TickStyle = TickStyle.None, Dock = DockStyle.Fill };
    private readonly Button brightnessRevert = new() { Text = "Revert", AutoSize = true };
    private readonly Button contrastRevert = new() { Text = "Revert", AutoSize = true };
    private readonly Button connect = new() { Text = "Connect", AutoSize = true };
    private readonly Button refresh = new() { Text = "Read settings", AutoSize = true, Enabled = false };
    private readonly Button apply = new() { Text = "Apply to grabber", AutoSize = true, Enabled = false };
    private readonly Label status = new() { Text = "Not connected.", AutoSize = true, MaximumSize = new Size(440, 0) };
    private readonly TextBox groups = new() { Text = "Public,Intrasight_Plus,IntraSight", Width = 260 };
    private readonly ComboBox sources = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 290 };
    private readonly Button findVideo = new() { Text = "Find NDI sources", AutoSize = true };
    private readonly Button videoButton = new() { Text = "Start video", AutoSize = true };
    private readonly ZoomView preview = new() { Dock = DockStyle.Fill, BackColor = Color.Black };
    private readonly Label videoStatus = new() { Text = "No video. Discover and select the grabber's NDI source.", AutoSize = true, MaximumSize = new Size(440, 0) };
    private readonly Label pixelStatus = new() { Text = "Click the image to measure a pixel.", AutoSize = true, MaximumSize = new Size(440, 0) };
    private readonly BufferedPanel histogram = new() { Dock = DockStyle.Fill, BackColor = Color.FromArgb(0, 70, 45) };
    private int[]? histogramCounts;
    private int lastBrightness;
    private int lastContrast = 100;
    private readonly System.Windows.Forms.Timer videoTimer = new() { Interval = 100 };
    private readonly object frameLock = new();
    private GrayFrame? latestFrame;
    private GrayFrame? displayedFrame;
    private Point? selectedPixel;
    private CancellationTokenSource? videoCancellation;
    private Task? videoTask;
    private readonly CancellationTokenSource discoveryCancellation = new();
    private Task? videoDiscoveryTask;
    private bool shuttingDown;
    private bool shutdownComplete;
    private string? videoError;
    private bool connected;
    private enum PickMode { None, Black, White }
    private readonly CheckBox live = new() { Text = "Apply changes live", Checked = true, AutoSize = true };
    private readonly Button resetDefaults = new() { Text = "Reset to defaults (brightness 0, contrast 100)", AutoSize = true, Enabled = false };
    private readonly Button pickBlack = new() { Text = "Pick black point", AutoSize = true };
    private readonly Button pickWhite = new() { Text = "Pick white point", AutoSize = true };
    private readonly Button autoCal = new() { Text = "Manual calibration", AutoSize = true, Enabled = false };
    private readonly Label pointStatus = new() { Text = "Pick a black and a white point on the image.", AutoSize = true, MaximumSize = new Size(440, 0) };
    private readonly Label pickInstruction = new() { AutoSize = true, MaximumSize = new Size(410, 0), ForeColor = CyanColor };
    private readonly System.Windows.Forms.Timer liveTimer = new() { Interval = 250 };
    private readonly SemaphoreSlim deviceLock = new(1, 1);
    private const int SettleMilliseconds = 700;
    private PickMode pickMode;
    private Point? blackPoint;
    private Point? whitePoint;
    private bool manualCalibrationReady;
    private bool suppressLive;
    private bool calibrating;
    private string? calibrationOutcome;
    private bool calibrationSucceeded;
    private long calibrationOutcomeAt;
    private CancellationTokenSource? calibrationCancellation;

    public MainForm()
    {
        Text = "Image Calibration - Video Configuration Lite";
        ClientSize = new Size(1400, 900);
        MinimumSize = new Size(1250, 800);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(10, 10, 10);
        ForeColor = Color.FromArgb(230, 230, 230);
        Font = new Font("Segoe UI", 11F);

        BuildLayout();

        brightness.Enabled = false;
        contrast.Enabled = false;
        brightnessSlider.Enabled = contrastSlider.Enabled = false;
        brightnessRevert.Enabled = contrastRevert.Enabled = resetDefaults.Enabled = false;
        brightness.ValueChanged += (_, _) => { brightnessSlider.Value = (int)brightness.Value; ShowPendingStatus(); QueueLiveApply(); };
        contrast.ValueChanged += (_, _) => { contrastSlider.Value = (int)contrast.Value; ShowPendingStatus(); QueueLiveApply(); };
        liveTimer.Tick += async (_, _) => { liveTimer.Stop(); await LiveApplyAsync(); };
        pickBlack.Click += (_, _) => StartPicking(PickMode.Black);
        pickWhite.Click += (_, _) => StartPicking(PickMode.White);
        autoCal.Click += async (_, _) => await AutoCalibrateAsync();
        fullAuto.Click += async (_, _) => await FullAutoAsync();
        saveBmp.Click += (_, _) => SaveFrameBmp();
        brightnessSlider.ValueChanged += (_, _) => brightness.Value = brightnessSlider.Value;
        contrastSlider.ValueChanged += (_, _) => contrast.Value = contrastSlider.Value;
        brightnessRevert.Click += (_, _) => brightness.Value = lastBrightness;
        contrastRevert.Click += (_, _) => contrast.Value = lastContrast;
        resetDefaults.Click += (_, _) => { brightness.Value = 0; contrast.Value = 100; };
        connect.Click += async (_, _) => await ConnectAsync();
        refresh.Click += async (_, _) => await ReadAsync();
        apply.Click += async (_, _) => await ApplyAsync();
        findVideo.Click += async (_, _) => await FindVideoAsync();
        videoButton.Click += async (_, _) => await ToggleVideoAsync();
        preview.MouseClick += (_, e) => { if (!preview.Dragged) SelectPixel(e.Location); };
        preview.Paint += PaintSelectedPixel;
        videoTimer.Tick += (_, _) => { UpdatePreview(); UpdateHeader(); };
        videoTimer.Start();
        address.TextChanged += (_, _) => DisconnectForEdit();
        username.TextChanged += (_, _) => DisconnectForEdit();
    }

    private void ShowGuidance()
    {
        string guide = Path.Combine(AppContext.BaseDirectory, "Help", "UserGuide.html");
        if (!File.Exists(guide))
        {
            MessageBox.Show(this, "The user guide was not found:\r\n" + guide, "Help",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(guide) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            MessageBox.Show(this, "The user guide could not be opened:\r\n" + ex.Message, "Help",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        await ConnectAsync();
        await AutoStartVideoAsync();
    }

    // Video should normally always be running: find the source and start it without a manual step.
    private async Task AutoStartVideoAsync()
    {
        if (videoCancellation is not null || IsDisposed || shuttingDown) return;
        await FindVideoAsync();
        if (!IsDisposed && !shuttingDown && videoCancellation is null && sources.SelectedItem is NdiSource)
            await ToggleVideoAsync();
    }

    private Task FindVideoAsync()
    {
        if (shuttingDown) return Task.CompletedTask;
        if (videoDiscoveryTask is { IsCompleted: false }) return videoDiscoveryTask;
        return videoDiscoveryTask = FindVideoCoreAsync();
    }

    private async Task FindVideoCoreAsync()
    {
        findVideo.Enabled = false;
        videoButton.Enabled = false;
        sources.Items.Clear();
        videoStatus.Text = "Searching for NDI sources...";
        try
        {
            string ip = address.Text.Trim();
            if (Uri.TryCreate("http://" + ip, UriKind.Absolute, out var host))
                ip = host.Host;
            string group = groups.Text;
            var found = await Task.Run(() => NdiVideo.Find(group, ip, discoveryCancellation.Token));
            if (IsDisposed || shuttingDown) return;
            sources.Items.AddRange(found.ToArray());
            if (found.Count > 0) sources.SelectedIndex = 0;
            videoStatus.Text = found.Count == 0
                ? "No NDI sources found. Check group, source address, and network."
                : "Select the correct grabber source, then start video.";
        }
        catch (OperationCanceledException) when (discoveryCancellation.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException or
                                   EntryPointNotFoundException or InvalidOperationException)
        {
            videoStatus.Text = "NDI discovery failed: " + ex.Message;
        }
        finally
        {
            if (!IsDisposed && !shuttingDown) { findVideo.Enabled = true; videoButton.Enabled = true; }
        }
    }

    private async Task ToggleVideoAsync()
    {
        if (videoCancellation is not null)
        {
            await StopVideoAsync();
            return;
        }
        if (sources.SelectedItem is not NdiSource source)
        {
            videoStatus.Text = "Find and select an NDI source first.";
            return;
        }
        videoCancellation = new CancellationTokenSource();
        var token = videoCancellation.Token;
        videoError = null;
        selectedPixel = null;
        videoButton.Text = "Stop video";
        findVideo.Enabled = false;
        sources.Enabled = false;
        groups.Enabled = false;
        videoStatus.Text = "Waiting for video from " + source.Name;
        videoTask = Task.Run(() =>
        {
            try
            {
                NdiVideo.Receive(source, token, frame =>
                {
                    lock (frameLock) latestFrame = frame;
                });
            }
            catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException or
                                       EntryPointNotFoundException or InvalidOperationException or ArgumentException or OverflowException)
            {
                lock (frameLock) videoError = ex.Message;
            }
        });
    }

    private async Task StopVideoAsync()
    {
        videoButton.Enabled = false;
        videoCancellation?.Cancel();
        if (videoTask is not null) await videoTask;
        if (shuttingDown) return;
        videoCancellation?.Dispose();
        videoCancellation = null;
        videoTask = null;
        lock (frameLock) { latestFrame = null; videoError = null; }
        ClearPreview();
        videoStatus.Text = "Video stopped.";
        videoButton.Text = "Start video";
        videoButton.Enabled = true;
        findVideo.Enabled = true;
        sources.Enabled = true;
        groups.Enabled = true;
    }

    private void UpdatePreview()
    {
        GrayFrame? frame;
        string? error;
        lock (frameLock) { frame = latestFrame; error = videoError; }
        if (error is not null)
        {
            ClearPreview();
            videoStatus.Text = "Video error: " + error + " Stop video to retry.";
            return;
        }
        if (frame is null || Environment.TickCount64 - frame.ReceivedAt > (calibrating ? 5000 : 1500))
        {
            if (displayedFrame is not null)
            {
                ClearPreview(keepSelection: true);
                videoStatus.Text = "No recent video frames; waiting for source.";
            }
            return;
        }
        if (ReferenceEquals(frame, displayedFrame)) return;
        var bitmap = new Bitmap(frame.Width, frame.Height, PixelFormat.Format32bppRgb);
        var data = bitmap.LockBits(new Rectangle(0, 0, frame.Width, frame.Height),
            ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
        try
        {
            var bgra = new byte[data.Stride * frame.Height];
            for (int y = 0; y < frame.Height; y++)
                for (int x = 0; x < frame.Width; x++)
                {
                    byte value = frame.Pixels[y * frame.Width + x];
                    int offset = y * data.Stride + x * 4;
                    bgra[offset] = bgra[offset + 1] = bgra[offset + 2] = value;
                    bgra[offset + 3] = 255;
                }
            Marshal.Copy(bgra, 0, data.Scan0, bgra.Length);
        }
        finally { bitmap.UnlockBits(data); }
        var previous = preview.Image;
        preview.Image = bitmap;
        previous?.Dispose();
        displayedFrame = frame;
        histogramCounts = VideoPixels.Histogram(frame.Pixels);
        histogram.Invalidate();
        videoStatus.Text = $"Live: {frame.Width} x {frame.Height}. Verify source matches the grabber.";
        UpdatePixel();
    }

    private void SelectPixel(Point point)
    {
        if (displayedFrame is null) return;
        var pixel = preview.ViewToImage(point);
        if (pickMode == PickMode.None) selectedPixel = pixel;
        else if (pixel is not null)
        {
            if (pickMode == PickMode.Black) blackPoint = pixel; else whitePoint = pixel;
            pickMode = PickMode.None;
            manualCalibrationReady = blackPoint is not null && whitePoint is not null;
        }
        preview.Invalidate();
        UpdatePixel();
    }

    private void StartPicking(PickMode mode)
    {
        pickMode = mode;
        UpdatePickingFeedback();
    }

    private void UpdatePickingFeedback()
    {
        bool pickingBlack = pickMode == PickMode.Black;
        bool pickingWhite = pickMode == PickMode.White;
        bool ready = manualCalibrationReady && pickMode == PickMode.None && displayedFrame is not null
            && ValueAt(blackPoint) is not null && ValueAt(whitePoint) is not null && autoCal.Enabled && !calibrating;
        SetHighlight(pickBlack, pickingBlack, false);
        SetHighlight(pickWhite, pickingWhite, false);
        SetHighlight(autoCal, ready, true);
        preview.Cursor = pickMode == PickMode.None ? Cursors.Default : Cursors.Cross;
        pickInstruction.Text = calibrating ? "Calibration in progress. Select Cancel calibration to stop."
            : pickMode != PickMode.None
            ? (displayedFrame is null ? "Start live video, then click " : "Click ")
                + (pickingBlack ? "a black pixel in the image." : "a white pixel in the image.")
            : ready ? "Both points selected. Select Manual calibration."
            : manualCalibrationReady && displayedFrame is null ? "Waiting for live video."
            : manualCalibrationReady && !connected ? "Connect to the grabber to use Manual calibration."
            : manualCalibrationReady && (ValueAt(blackPoint) is null || ValueAt(whitePoint) is null)
                ? "Select both points inside the current image again."
            : manualCalibrationReady ? "Wait for the current operation to finish."
            : blackPoint is not null && whitePoint is null ? "Select Pick white point."
            : whitePoint is not null && blackPoint is null ? "Select Pick black point."
            : blackPoint is null && whitePoint is null
                ? "Start live video, then select Pick black point."
            : "Select points to recalibrate, or use Auto calibration.";
    }

    private static void SetHighlight(Button button, bool highlighted, bool primary)
    {
        button.BackColor = highlighted ? GreenColor : primary ? SelectedColor : Color.FromArgb(58, 58, 58);
        button.ForeColor = highlighted ? Color.Black : Color.White;
        button.FlatAppearance.BorderColor = highlighted ? GreenColor
            : primary ? Color.FromArgb(42, 122, 146) : Color.FromArgb(51, 51, 51);
    }

    private void PaintSelectedPixel(object? sender, PaintEventArgs e)
    {
        if (displayedFrame is not null)
        {
            var image = new Size(displayedFrame.Width, displayedFrame.Height);
            DrawMarker(e.Graphics, selectedPixel, Color.Yellow, null, image);
            DrawMarker(e.Graphics, blackPoint, Color.Orange, "B", image);
            DrawMarker(e.Graphics, whitePoint, Color.LimeGreen, "W", image);
        }
        DrawCalibrationOverlay(e.Graphics);
    }

    private void DrawMarker(Graphics g, Point? pixel, Color color, string? label, Size image)
    {
        if (pixel is not Point p || p.X >= image.Width || p.Y >= image.Height) return;
        var center = preview.ImageToView(new PointF(p.X + 0.5f, p.Y + 0.5f));
        if (center.X < -10 || center.Y < -10 || center.X > preview.ClientSize.Width + 10 || center.Y > preview.ClientSize.Height + 10) return;
        using var outline = new Pen(Color.Black, 3);
        using var marker = new Pen(color);
        g.DrawLine(outline, center.X - 8, center.Y, center.X + 8, center.Y);
        g.DrawLine(outline, center.X, center.Y - 8, center.X, center.Y + 8);
        g.DrawLine(marker, center.X - 8, center.Y, center.X + 8, center.Y);
        g.DrawLine(marker, center.X, center.Y - 8, center.X, center.Y + 8);
        if (label is not null)
            using (var brush = new SolidBrush(color)) g.DrawString(label, Font, brush, center.X + 6, center.Y + 4);
    }

    private int? ValueAt(Point? pixel)
    {
        if (displayedFrame is null || pixel is not Point p
            || p.X >= displayedFrame.Width || p.Y >= displayedFrame.Height) return null;
        return VideoPixels.CorrectValue(displayedFrame.Pixels[p.Y * displayedFrame.Width + p.X]);
    }

    private void UpdatePixel()
    {
        string black = blackPoint is Point b ? $"Black ({b.X}, {b.Y}): {ValueAt(b)?.ToString() ?? "-"}" : "Black: not set";
        string white = whitePoint is Point w ? $"White ({w.X}, {w.Y}): {ValueAt(w)?.ToString() ?? "-"}" : "White: not set";
        pointStatus.Text = black + "   " + white;
        UpdatePickingFeedback();
        if (displayedFrame is null || selectedPixel is not Point p
            || p.X >= displayedFrame.Width || p.Y >= displayedFrame.Height)
        {
            pixelStatus.Text = "Click the image to measure a pixel.";
            return;
        }
        byte raw = displayedFrame.Pixels[p.Y * displayedFrame.Width + p.X];
        pixelStatus.Text = $"Pixel ({p.X}, {p.Y}): {VideoPixels.CorrectValue(raw)} (raw Y: {raw})";
    }

    private void ClearPreview(bool keepSelection = false)
    {
        displayedFrame = null;
        if (!keepSelection)
        {
            selectedPixel = null; blackPoint = null; whitePoint = null;
            pickMode = PickMode.None;
            manualCalibrationReady = false;
        }
        var previous = preview.Image;
        preview.Image = null;
        previous?.Dispose();
        histogramCounts = null;
        histogram.Invalidate();
        UpdatePixel();
    }

    private static readonly Color RailColor = Color.FromArgb(46, 46, 46);
    private static readonly Color HeaderColor = Color.FromArgb(58, 58, 58);
    private static readonly Color CardColor = Color.FromArgb(28, 28, 28);
    private static readonly Color FieldColor = Color.FromArgb(17, 17, 17);
    private static readonly Color MutedColor = Color.FromArgb(153, 153, 153);
    private static readonly Color GreenColor = Color.FromArgb(30, 200, 90);
    private static readonly Color CyanColor = Color.FromArgb(79, 195, 247);
    private static readonly Color SelectedColor = Color.FromArgb(15, 58, 71);
    private const int CardWidth = 440;

    private Panel calibratePage = null!;
    private Panel settingsPage = null!;
    private RailButton calibrateTab = null!;
    private RailButton settingsTab = null!;
    private readonly Label sourceTitle = new() { AutoSize = true, ForeColor = CyanColor, Margin = new Padding(16, 0, 0, 0) };
    private readonly Label sourceIp = new() { AutoSize = true, ForeColor = MutedColor, Margin = new Padding(16, 0, 0, 0) };
    private readonly Label clock = new() { AutoSize = true, ForeColor = MutedColor, Dock = DockStyle.Right, TextAlign = ContentAlignment.MiddleRight };
    private readonly Label badge = new() { AutoSize = false, Size = new Size(240, 26), TextAlign = ContentAlignment.MiddleCenter, ForeColor = Color.Black };

    private void BuildLayout()
    {
        status.AutoSize = false;
        status.MaximumSize = Size.Empty;
        status.Dock = DockStyle.Fill;
        status.TextAlign = ContentAlignment.MiddleLeft;
        foreach (var label in new[] { videoStatus, pixelStatus, pointStatus })
            label.MaximumSize = new Size(CardWidth - 30, 0);

        var shell = new Panel { Dock = DockStyle.Fill };
        Controls.Add(shell);

        var pages = new Panel { Dock = DockStyle.Fill, Padding = new Padding(16, 18, 16, 8) };
        shell.Controls.Add(pages);

        var statusBar = new Panel { Dock = DockStyle.Bottom, Height = 44, BackColor = Color.FromArgb(18, 18, 18), Padding = new Padding(12, 0, 12, 0) };
        shell.Controls.Add(statusBar);
        statusBar.Controls.Add(status);
        statusBar.Controls.Add(new Label { Text = "i", Dock = DockStyle.Left, Width = 32, TextAlign = ContentAlignment.MiddleCenter, ForeColor = CyanColor, Font = new Font("Segoe UI", 12F, FontStyle.Bold) });

        shell.Controls.Add(new Panel { Dock = DockStyle.Top, Height = 3, BackColor = GreenColor });

        var header = new Panel { Dock = DockStyle.Top, Height = 58, BackColor = HeaderColor, Padding = new Padding(16, 0, 20, 0) };
        shell.Controls.Add(header);
        var titleRow = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Padding = new Padding(0, 14, 0, 0) };
        titleRow.Controls.Add(new Label { Text = "Image Calibration", AutoSize = true, ForeColor = Color.White });
        titleRow.Controls.Add(sourceTitle);
        titleRow.Controls.Add(sourceIp);
        header.Controls.Add(titleRow);
        clock.Padding = new Padding(0, 18, 0, 0);
        header.Controls.Add(clock);
        header.Controls.Add(badge);
        badge.Font = new Font("Segoe UI", 10F, FontStyle.Bold);
        badge.BringToFront();
        header.Resize += (_, _) => badge.Location = new Point((header.Width - badge.Width) / 2, header.Height - badge.Height);

        var rail = new Panel { Dock = DockStyle.Left, Width = 96, BackColor = RailColor };
        Controls.Add(rail);
        var helpTab = new RailButton("Help", "?") { Dock = DockStyle.Bottom, Height = 90 };
        settingsTab = new RailButton("Settings", "\u2699") { Dock = DockStyle.Top, Height = 90 };
        calibrateTab = new RailButton("Calibrate", "\u25D0") { Dock = DockStyle.Top, Height = 90 };
        rail.Controls.Add(helpTab);
        rail.Controls.Add(settingsTab);
        rail.Controls.Add(calibrateTab);
        calibrateTab.Click += (_, _) => ShowPage(true);
        settingsTab.Click += (_, _) => ShowPage(false);
        helpTab.Click += (_, _) => ShowGuidance();

        calibratePage = BuildCalibratePage();
        settingsPage = BuildSettingsPage();
        pages.Controls.Add(calibratePage);
        pages.Controls.Add(settingsPage);
        StyleControls(pages);
        UpdatePickingFeedback();
        ShowPage(true);
        UpdateHeader();
    }

    private void ShowPage(bool calibrate)
    {
        calibratePage.Visible = calibrate;
        settingsPage.Visible = !calibrate;
        calibrateTab.Selected = calibrate;
        settingsTab.Selected = !calibrate;
    }

    private void UpdateHeader()
    {
        string now = DateTime.Now.ToString("yyyy-MM-dd  HH:mm");
        if (clock.Text != now) clock.Text = now;
        sourceTitle.Text = videoCancellation is not null && sources.SelectedItem is NdiSource s ? s.Name : "No video source";
        sourceIp.Text = address.Text.Trim();
        (string text, Color color) = calibrating ? ("CALIBRATING", Color.FromArgb(255, 179, 0))
            : calibrationOutcome is not null ? (calibrationOutcome, calibrationSucceeded ? GreenColor : Color.FromArgb(255, 179, 0))
            : connected ? ("READY", GreenColor) : ("NOT CONNECTED", Color.FromArgb(198, 40, 40));
        if (badge.Text != text)
        {
            badge.Text = text;
            badge.BackColor = color;
            badge.ForeColor = connected || calibrating || calibrationOutcome is not null ? Color.Black : Color.White;
        }
    }

    private void FinishCalibration(string outcome, bool succeeded)
    {
        calibrationOutcome = outcome;
        calibrationSucceeded = succeeded;
        calibrationOutcomeAt = Environment.TickCount64;
        preview.Invalidate();
        UpdateHeader();
    }

    private void DrawCalibrationOverlay(Graphics g)
    {
        string? text = calibrating ? "Calibrating..."
            : calibrationOutcome is not null && Environment.TickCount64 - calibrationOutcomeAt < 6000 ? calibrationOutcome
            : null;
        if (text is null) return;
        using var font = new Font("Segoe UI", 16F, FontStyle.Bold);
        var size = g.MeasureString(text, font);
        var box = new RectangleF(12, 12, size.Width + 20, size.Height + 8);
        Color color = calibrating || !calibrationSucceeded ? Color.FromArgb(255, 179, 0) : GreenColor;
        using (var back = new SolidBrush(Color.FromArgb(200, 0, 0, 0))) g.FillRectangle(back, box);
        using (var brush = new SolidBrush(color)) g.DrawString(text, font, brush, box.X + 10, box.Y + 4);
    }

    private Panel BuildCalibratePage()
    {
        var page = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        page.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        page.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, CardWidth + 30));

        var left = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(0, 0, 12, 0) };
        left.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        left.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        left.RowStyles.Add(new RowStyle(SizeType.Absolute, 150));
        left.Controls.Add(preview);
        left.Controls.Add(new Label { Text = "Wheel zooms \u00B7 drag pans \u00B7 double-click resets \u00B7 click picks a pixel", Dock = DockStyle.Fill, ForeColor = MutedColor, TextAlign = ContentAlignment.MiddleLeft, Font = new Font("Segoe UI", 9.5F) });
        left.Controls.Add(histogram);
        histogram.Paint += PaintHistogram;
        page.Controls.Add(left);

        var right = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true };
        page.Controls.Add(right);

        var brightnessCard = Card("Brightness");
        AddAdjustment(brightnessCard, brightness, brightnessSlider, brightnessRevert);
        right.Controls.Add(brightnessCard);
        var contrastCard = Card("Contrast");
        AddAdjustment(contrastCard, contrast, contrastSlider, contrastRevert);
        right.Controls.Add(contrastCard);

        var calibration = Card("Calibration");
        calibration.Controls.Add(live);
        calibration.Controls.Add(Row(resetDefaults));
        calibration.Controls.Add(new Label
        {
            Text = "Manual calibration:\n1. Select Pick black point, then click a black pixel.\n"
                + "2. Select Pick white point, then click a white pixel.\n3. Select Manual calibration and confirm.\n"
                + "Auto calibration selects both points for you.",
            AutoSize = true, MaximumSize = new Size(CardWidth - 30, 0), ForeColor = MutedColor
        });
        calibration.Controls.Add(Row(pickBlack, pickWhite));
        calibration.Controls.Add(Row(autoCal, fullAuto));
        calibration.Controls.Add(pickInstruction);
        calibration.Controls.Add(pointStatus);
        calibration.Controls.Add(pixelStatus);
        right.Controls.Add(calibration);

        var device = Card("Grabber");
        device.Controls.Add(Row(refresh, apply, saveBmp));
        right.Controls.Add(device);

        right.Controls.Add(new Label
        {
            Text = "Verify video matches the grabber. Apply writes directly to the device. Not validated for clinical use. Use an isolated trusted network.",
            AutoSize = true, MaximumSize = new Size(CardWidth, 0), ForeColor = Color.FromArgb(255, 179, 0), Font = new Font("Segoe UI", 9.5F)
        });
        return page;
    }

    private Panel BuildSettingsPage()
    {
        var page = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true };

        address.Dock = username.Dock = password.Dock = groups.Dock = sources.Dock = DockStyle.None;
        foreach (Control field in new Control[] { address, username, password, groups, sources })
            field.Width = CardWidth - 30;

        var device = Card("Grabber connection");
        AddField(device, "Grabber address", address);
        AddField(device, "Username", username);
        AddField(device, "Password", password);
        device.Controls.Add(Row(connect));
        page.Controls.Add(device);

        var ndi = Card("NDI video source");
        AddField(ndi, "NDI groups", groups);
        ndi.Controls.Add(Row(findVideo, videoButton));
        AddField(ndi, "Source", sources);
        ndi.Controls.Add(videoStatus);
        page.Controls.Add(ndi);
        return page;
    }

    private static FlowLayoutPanel Card(string title)
    {
        var card = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink, MinimumSize = new Size(CardWidth, 0), MaximumSize = new Size(CardWidth, 0),
            BackColor = CardColor, Padding = new Padding(14, 10, 14, 12), Margin = new Padding(0, 0, 0, 12)
        };
        card.Controls.Add(new Label
        {
            Text = title.ToUpperInvariant(), AutoSize = true, ForeColor = MutedColor,
            Font = new Font("Segoe UI", 9F, FontStyle.Bold), Margin = new Padding(0, 0, 0, 8)
        });
        return card;
    }

    private static FlowLayoutPanel Row(params Control[] controls)
    {
        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = true, MaximumSize = new Size(CardWidth - 28, 0), Margin = new Padding(0, 0, 0, 4) };
        row.Controls.AddRange(controls);
        return row;
    }

    private static void AddField(FlowLayoutPanel card, string label, Control control)
    {
        card.Controls.Add(new Label { Text = label, AutoSize = true, ForeColor = MutedColor, Font = new Font("Segoe UI", 9.5F), Margin = new Padding(0, 4, 0, 2) });
        card.Controls.Add(control);
    }

    private static void AddAdjustment(FlowLayoutPanel card, NumericUpDown value, TrackBar slider, Button revert)
    {
        card.Controls.Add(Row(value, revert));
        var sliderRow = new TableLayoutPanel { Width = CardWidth - 30, Height = 46, ColumnCount = 3, Margin = new Padding(0) };
        sliderRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 42));
        sliderRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        sliderRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 42));
        var minus = new Button { Text = "-", Dock = DockStyle.Fill };
        var plus = new Button { Text = "+", Dock = DockStyle.Fill };
        minus.Click += (_, _) => value.Value = Math.Max(value.Minimum, value.Value - 1);
        plus.Click += (_, _) => value.Value = Math.Min(value.Maximum, value.Value + 1);
        slider.EnabledChanged += (_, _) => minus.Enabled = plus.Enabled = slider.Enabled;
        minus.Enabled = plus.Enabled = slider.Enabled;
        sliderRow.Controls.Add(minus);
        sliderRow.Controls.Add(slider);
        sliderRow.Controls.Add(plus);
        card.Controls.Add(sliderRow);
    }

    private static readonly HashSet<string> PrimaryButtons = new() { "Apply to grabber", "Manual calibration", "Auto calibration", "Connect" };

    private sealed class RailButton : Control
    {
        private readonly string glyph;
        private bool selected;

        public RailButton(string text, string glyph)
        {
            Text = text;
            this.glyph = glyph;
            DoubleBuffered = true;
            Cursor = Cursors.Hand;
        }

        public bool Selected
        {
            get => selected;
            set { selected = value; Invalidate(); }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(selected ? Color.FromArgb(26, 26, 26) : Color.FromArgb(46, 46, 46));
            if (selected)
                using (var accent = new SolidBrush(Color.FromArgb(30, 200, 90))) g.FillRectangle(accent, 0, 4, 4, Height - 8);
            var color = selected ? Color.White : Color.FromArgb(170, 170, 170);
            using var brush = new SolidBrush(color);
            using var glyphFont = new Font("Segoe UI Symbol", 26F);
            using var textFont = new Font("Segoe UI", 10.5F, FontStyle.Bold);
            using var center = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString(glyph, glyphFont, brush, new RectangleF(0, 4, Width, Height - 30), center);
            g.DrawString(Text, textFont, brush, new RectangleF(0, Height - 30, Width, 24), center);
        }
    }

    private static void StyleControls(Control parent)
    {
        foreach (Control control in parent.Controls)
        {
            if (control is Button button)
            {
                bool primary = PrimaryButtons.Contains(button.Text);
                button.FlatStyle = FlatStyle.Flat;
                button.BackColor = primary ? SelectedColor : Color.FromArgb(58, 58, 58);
                button.ForeColor = Color.White;
                button.FlatAppearance.BorderColor = primary ? Color.FromArgb(42, 122, 146) : Color.FromArgb(51, 51, 51);
                button.Padding = new Padding(8, 3, 8, 3);
                button.MinimumSize = new Size(0, 36);
                button.UseVisualStyleBackColor = false;
            }
            else if (control is TextBox or NumericUpDown or ComboBox)
            {
                control.BackColor = FieldColor;
                control.ForeColor = Color.White;
            }
            else if (control is TrackBar)
            {
                control.BackColor = CardColor;
            }
            StyleControls(control);
        }
    }

    private void PaintHistogram(object? sender, PaintEventArgs e)
    {
        int width = histogram.ClientSize.Width;
        int height = histogram.ClientSize.Height;
        if (width <= 0 || height <= 20) return;
        int bottom = height - 20;
        using var grid = new Pen(Color.FromArgb(0, 105, 70));
        using var bars = new Pen(Color.White);
        using var titleBrush = new SolidBrush(Color.Yellow);
        using var titleFont = new Font(Font, FontStyle.Bold);
        for (int i = 0; i <= 5; i++)
        {
            int x = i * (width - 1) / 5;
            e.Graphics.DrawLine(grid, x, 0, x, bottom);
            string label = i == 5 ? "255" : (i * 50).ToString();
            e.Graphics.DrawString(label, Font, Brushes.White, Math.Max(0, x - (i == 5 ? 30 : 0)), bottom);
        }
        if (histogramCounts is null) return;
        int max = histogramCounts.Max();
        if (max == 0) return;
        for (int i = 0; i < histogramCounts.Length; i++)
        {
            int x = i * (width - 1) / 255;
            int barHeight = (int)((long)histogramCounts[i] * bottom / max);
            if (barHeight > 0) e.Graphics.DrawLine(bars, x, bottom, x, bottom - barHeight);
        }
        var size = e.Graphics.MeasureString("Histogram", titleFont);
        e.Graphics.DrawString("Histogram", titleFont, titleBrush, (width - size.Width) / 2, 2);
    }

    private void SetBusy(bool busy)
    {
        connect.Enabled = !busy;
        address.Enabled = !busy;
        username.Enabled = !busy;
        password.Enabled = !busy;
        brightness.Enabled = !busy && connected;
        contrast.Enabled = !busy && connected;
        brightnessSlider.Enabled = contrastSlider.Enabled = !busy && connected;
        brightnessRevert.Enabled = contrastRevert.Enabled = resetDefaults.Enabled = !busy && connected;
        refresh.Enabled = !busy && connected;
        apply.Enabled = !busy && connected;
        autoCal.Enabled = connected && (!busy || calibrating);
        fullAuto.Enabled = connected && !busy;
        pickBlack.Enabled = pickWhite.Enabled = live.Enabled = !busy;
        if (calibrating) videoButton.Enabled = false;
        UpdatePickingFeedback();
    }

    private void QueueLiveApply()
    {
        if (suppressLive || !connected || calibrating || !live.Checked) return;
        liveTimer.Stop();
        liveTimer.Start();
    }

    private async Task LiveApplyAsync()
    {
        if (!connected || calibrating || IsDisposed) return;
        int b = (int)brightness.Value, c = (int)contrast.Value;
        await deviceLock.WaitAsync();
        try
        {
            if (!connected || calibrating) return;
            await client.ApplyAsync(b, c);
            status.Text = $"Live: applied brightness {b}, contrast {c}.";
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or
                                   System.Text.Json.JsonException or InvalidOperationException or ArgumentException)
        {
            connected = false;
            client.Disconnect();
            status.Text = "Live apply failed; device state is unknown. Reconnect and read settings: " + ex.Message;
            SetBusy(false);
        }
        finally { deviceLock.Release(); }
        if (connected && !IsDisposed && (brightness.Value != b || contrast.Value != c)) QueueLiveApply();
    }

    private async Task AutoCalibrateAsync()
    {
        if (calibrating)
        {
            calibrationCancellation?.Cancel();
            return;
        }
        if (blackPoint is not Point black || whitePoint is not Point white)
        {
            status.Text = "Pick both a black point and a white point on the image first.";
            return;
        }
        GrayFrame? frame;
        lock (frameLock) frame = latestFrame;
        if (videoCancellation is null || frame is null || Environment.TickCount64 - frame.ReceivedAt > 1500
            || black.X >= frame.Width || black.Y >= frame.Height || white.X >= frame.Width || white.Y >= frame.Height)
        {
            status.Text = "Start live video from the grabber and pick points inside the image first.";
            return;
        }
        if (MessageBox.Show(this, "Calibration changes the grabber's brightness and contrast repeatedly "
                + "and the video will change during the process. Continue?",
                "Confirm calibration", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
            return;

        liveTimer.Stop();
        calibrating = true;
        manualCalibrationReady = false;
        pickMode = PickMode.None;
        calibrationOutcome = null;
        autoCal.Text = "Cancel calibration";
        SetBusy(true);
        preview.Invalidate();
        UpdateHeader();
        calibrationCancellation = new CancellationTokenSource();
        var token = calibrationCancellation.Token;
        await deviceLock.WaitAsync();
        int curB = (int)brightness.Value, curC = (int)contrast.Value;
        try
        {
            async Task<(int Black, int White)> Try(int b, int c)
            {
                token.ThrowIfCancellationRequested();
                await client.ApplyAsync(b, c);
                curB = b; curC = c;
                SetValues(b, c);
                return await MeasureFreshAsync(black, white, Environment.TickCount64 + SettleMilliseconds, token);
            }

            (int Black, int White) last = (-1, -1);
            bool done = false;
            for (int round = 1; round <= 5 && !done; round++)
            {
                status.Text = $"Calibrating, round {round}: black point...";
                int? b = await CalibrationSearch.FindHighestAtOrBelow(-100, 100, 0, async v => (await Try(v, curC)).Black);
                if (b is null)
                    throw new InvalidOperationException("The black point cannot reach 0 even at minimum brightness. Pick a darker pixel.");
                curB = b.Value;
                status.Text = $"Calibrating, round {round}: white point...";
                int? c = await CalibrationSearch.FindLowestAtOrAbove(50, 200, 255, async v => (await Try(curB, v)).White);
                if (c is null)
                    throw new InvalidOperationException("The white point cannot reach 255 even at maximum contrast. Pick a brighter pixel.");
                last = await Try(b.Value, c.Value);
                done = last.Black == 0 && last.White == 255;
            }
            calibrating = false;
            FinishCalibration(done ? "CALIBRATION FINISHED" : "CALIBRATION INCOMPLETE", done);
            status.Text = done
                ? $"Calibration finished: brightness {curB}, contrast {curC}. Black = {last.Black}, white = {last.White}."
                : $"Calibration stopped at brightness {curB}, contrast {curC}: black = {last.Black}, white = {last.White}. "
                    + "The two targets may not be reachable together; try other points.";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            calibrating = false;
            FinishCalibration("CALIBRATION CANCELLED", false);
            status.Text = $"Calibration cancelled. The grabber keeps brightness {curB}, contrast {curC}; use Revert to restore.";
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or
                                   System.Text.Json.JsonException or InvalidOperationException or ArgumentException)
        {
            if (ex is not InvalidOperationException { Message: var m } || !m.StartsWith("The black") && !m.StartsWith("The white") && !m.StartsWith("No fresh"))
            {
                connected = false;
                client.Disconnect();
            }
            calibrating = false;
            FinishCalibration("CALIBRATION FAILED", false);
            status.Text = $"Calibration failed (grabber at brightness {curB}, contrast {curC}): " + ex.Message;
        }
        finally
        {
            deviceLock.Release();
            calibrating = false;
            calibrationCancellation.Dispose();
            calibrationCancellation = null;
            autoCal.Text = "Manual calibration";
            SetBusy(false);
            videoButton.Enabled = true;
        }
    }

    private async Task<(int Black, int White)> MeasureFreshAsync(Point black, Point white, long notBefore, CancellationToken token)
    {
        var blacks = new List<int>();
        var whites = new List<int>();
        long lastSeen = 0;
        long deadline = notBefore + 5000;
        while (blacks.Count < 3)
        {
            token.ThrowIfCancellationRequested();
            if (Environment.TickCount64 > deadline)
                throw new InvalidOperationException("No fresh video frames arrived; check the video source.");
            GrayFrame? f;
            lock (frameLock) f = latestFrame;
            if (f is not null && f.ReceivedAt >= notBefore && f.ReceivedAt != lastSeen)
            {
                if (black.X >= f.Width || black.Y >= f.Height || white.X >= f.Width || white.Y >= f.Height)
                    throw new InvalidOperationException("No fresh video frames arrived; the picked points are outside the image.");
                lastSeen = f.ReceivedAt;
                blacks.Add(VideoPixels.CorrectValue(f.Pixels[black.Y * f.Width + black.X]));
                whites.Add(VideoPixels.CorrectValue(f.Pixels[white.Y * f.Width + white.X]));
            }
            await Task.Delay(30, token);
        }
        blacks.Sort();
        whites.Sort();
        return (blacks[1], whites[1]);
    }

    private void SetValues(int b, int c)
    {
        suppressLive = true;
        try { brightness.Value = b; contrast.Value = c; }
        finally { suppressLive = false; }
    }

    private void ShowPendingStatus()
    {
        if (!connected || !brightness.Enabled || live.Checked) return;
        status.Text = brightness.Value != lastBrightness || contrast.Value != lastContrast
            ? "Pending changes. Select Apply to grabber and confirm."
            : "Values match the last settings read from the grabber.";
    }

    private void DisconnectForEdit()
    {
        if (!connected) return;
        connected = false;
        calibrationOutcome = null;
        client.Disconnect();
        status.Text = "Address or username changed. Connect again.";
        SetBusy(false);
    }

    private async Task ConnectAsync()
    {
        connected = false;
        SetBusy(true);
        status.Text = "Connecting...";
        try
        {
            var settings = await client.ConnectAsync(address.Text, username.Text, password.Text);
            ShowSettings(settings);
            connected = true;
            status.Text = "Connected. Settings read from grabber.";
            if (videoCancellation is null) _ = AutoStartVideoAsync();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or
                                   System.Text.Json.JsonException or InvalidOperationException or ArgumentException)
        {
            status.Text = "Connection failed: " + ex.Message;
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void SaveFrameBmp()
    {
        var frame = displayedFrame;
        if (preview.Image is null || frame is null)
        {
            status.Text = "No live frame to save. Start live video first.";
            return;
        }
        using var dialog = new SaveFileDialog
        {
            Filter = "Bitmap (*.bmp)|*.bmp",
            FileName = $"frame_{DateTime.Now:yyyyMMdd_HHmmss}.bmp",
            DefaultExt = "bmp"
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            using var bitmap = CreateMonochromeBitmap(frame);
            bitmap.Save(dialog.FileName, ImageFormat.Bmp);
            status.Text = $"Saved 8-bit monochrome BMP ({frame.Width} x {frame.Height}): {dialog.FileName}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.ExternalException)
        {
            status.Text = "Saving failed: " + ex.Message;
        }
    }

    internal static Bitmap CreateMonochromeBitmap(GrayFrame frame)
    {
        var bitmap = new Bitmap(frame.Width, frame.Height, PixelFormat.Format8bppIndexed);
        try
        {
            var palette = bitmap.Palette;
            for (int i = 0; i < palette.Entries.Length; i++)
                palette.Entries[i] = Color.FromArgb(i, i, i);
            bitmap.Palette = palette;

            var data = bitmap.LockBits(new Rectangle(0, 0, frame.Width, frame.Height),
                ImageLockMode.WriteOnly, PixelFormat.Format8bppIndexed);
            try
            {
                for (int y = 0; y < frame.Height; y++)
                    Marshal.Copy(frame.Pixels, y * frame.Width, IntPtr.Add(data.Scan0, y * data.Stride), frame.Width);
            }
            finally { bitmap.UnlockBits(data); }
            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }

    private async Task FullAutoAsync()
    {
        GrayFrame? frame;
        lock (frameLock) frame = latestFrame;
        if (videoCancellation is null || frame is null || Environment.TickCount64 - frame.ReceivedAt > 1500)
        {
            status.Text = "Start live video from the grabber first.";
            return;
        }
        int w = frame.Width, h = frame.Height;
        const int R = 2, N = (2 * R + 1) * (2 * R + 1);
        if (w < 2 * R + 1 || h < 2 * R + 1) return;
        var pixels = frame.Pixels;
        // Integral images give the 5x5 mean and variance of every pixel in O(1).
        var sum = new long[(w + 1) * (h + 1)];
        var sq = new long[(w + 1) * (h + 1)];
        for (int y = 0; y < h; y++)
        {
            long rs = 0, rq = 0;
            for (int x = 0; x < w; x++)
            {
                int v = pixels[y * w + x];
                rs += v; rq += v * v;
                sum[(y + 1) * (w + 1) + x + 1] = sum[y * (w + 1) + x + 1] + rs;
                sq[(y + 1) * (w + 1) + x + 1] = sq[y * (w + 1) + x + 1] + rq;
            }
        }
        long Box(long[] a, int x, int y) =>
            a[(y + R + 1) * (w + 1) + x + R + 1] - a[(y - R) * (w + 1) + x + R + 1]
            - a[(y + R + 1) * (w + 1) + x - R] + a[(y - R) * (w + 1) + x - R];
        var sums = new long[w * h];
        var flat = new bool[w * h];
        long minSum = long.MaxValue, maxSum = -1;
        for (int y = R; y < h - R; y++)
            for (int x = R; x < w - R; x++)
            {
                long s = Box(sum, x, y), q = Box(sq, x, y);
                sums[y * w + x] = s;
                // Variance below 4 means a flat area, not an edge or noise spike.
                flat[y * w + x] = q * N - s * s < 4L * N * N;
                if (!flat[y * w + x]) continue;
                if (s < minSum) minSum = s;
                if (s > maxSum) maxSum = s;
            }
        if (maxSum < 0) { status.Text = "Auto calibration: no flat area found in the image."; return; }

        // Among flat areas within one level of the extreme, take the one nearest the centre of that group.
        Point Pick(Func<long, bool> accept)
        {
            double cx = 0, cy = 0; int n = 0;
            for (int y = R; y < h - R; y++)
                for (int x = R; x < w - R; x++)
                    if (flat[y * w + x] && accept(sums[y * w + x])) { cx += x; cy += y; n++; }
            cx /= n; cy /= n;
            Point best = default; double bestD = double.MaxValue;
            for (int y = R; y < h - R; y++)
                for (int x = R; x < w - R; x++)
                    if (flat[y * w + x] && accept(sums[y * w + x]))
                    {
                        double d = (x - cx) * (x - cx) + (y - cy) * (y - cy);
                        if (d < bestD) { bestD = d; best = new Point(x, y); }
                    }
            return best;
        }
        var minPoint = Pick(s => s <= minSum + N);
        var maxPoint = Pick(s => s >= maxSum - N);
        pickMode = PickMode.None;
        manualCalibrationReady = false;
        blackPoint = minPoint;
        whitePoint = maxPoint;
        preview.Invalidate();
        UpdatePixel();
        status.Text = $"Auto calibration: darkest area at ({minPoint.X}, {minPoint.Y}), brightest at ({maxPoint.X}, {maxPoint.Y}).";
        await AutoCalibrateAsync();
    }

    private async Task ReadAsync()
    {
        SetBusy(true);
        try
        {
            ShowSettings(await client.ReadSettingsAsync());
            status.Text = "Settings read from grabber.";
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or
                                   System.Text.Json.JsonException or InvalidOperationException)
        {
            connected = false;
            client.Disconnect();
            status.Text = "Read failed: " + ex.Message;
        }
        finally { SetBusy(false); }
    }

    private async Task ApplyAsync()
    {
        if (MessageBox.Show(this, "Apply these settings to the connected grabber now?",
                "Confirm device change", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
            return;

        SetBusy(true);
        try
        {
            ShowSettings(await client.ApplyAsync((int)brightness.Value, (int)contrast.Value));
            status.Text = "Settings applied and read back from grabber.";
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or
                                   System.Text.Json.JsonException or InvalidOperationException or ArgumentException)
        {
            connected = false;
            client.Disconnect();
            status.Text = "Apply failed; device state is unknown. Reconnect and read settings: " + ex.Message;
        }
        finally { SetBusy(false); }
    }

    private void ShowSettings((int Brightness, int Contrast) settings)
    {
        lastBrightness = settings.Brightness;
        lastContrast = settings.Contrast;
        suppressLive = true;
        try
        {
            brightness.Value = settings.Brightness;
            contrast.Value = settings.Contrast;
        }
        finally { suppressLive = false; }
    }

    protected override async void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (e.Cancel || shutdownComplete) return;
        e.Cancel = true;
        if (shuttingDown) return;

        shuttingDown = true;
        Enabled = false;
        videoStatus.Text = "Stopping video...";
        liveTimer.Stop();
        calibrationCancellation?.Cancel();
        discoveryCancellation.Cancel();
        videoCancellation?.Cancel();
        if (videoDiscoveryTask is not null) await videoDiscoveryTask;
        if (videoTask is not null) await videoTask;
        videoCancellation?.Dispose();
        videoCancellation = null;
        shutdownComplete = true;
        Close();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !IsDisposed)
        {
            liveTimer.Dispose();
            calibrationCancellation?.Cancel();
            videoTimer.Stop();
            videoTimer.Dispose();
            videoCancellation?.Cancel();
            discoveryCancellation.Cancel();
            discoveryCancellation.Dispose();
            preview.Image?.Dispose();
            client.Dispose();
        }
        base.Dispose(disposing);
    }

    private sealed class BufferedPanel : Panel
    {
        public BufferedPanel() => DoubleBuffered = true;
    }

    // Image view with mouse-wheel zoom (around the cursor) and drag to pan; double-click resets.
    private sealed class ZoomView : Panel
    {
        private const float MaxZoom = 40f;
        private Image? image;
        private float zoom = 1f;
        private PointF center;
        private Point dragStart;
        private PointF dragCenter;
        private bool mouseDown;

        public bool Dragged { get; private set; }

        public ZoomView()
        {
            DoubleBuffered = true;
            ResizeRedraw = true;
        }

        public Image? Image
        {
            get => image;
            set
            {
                bool sizeChanged = image is null || value is null || image.Size != value.Size;
                image = value;
                if (sizeChanged) ResetView();
                Invalidate();
            }
        }

        public void ResetView()
        {
            zoom = 1f;
            center = image is null ? PointF.Empty : new PointF(image.Width / 2f, image.Height / 2f);
        }

        private float ViewScale => image is null || ClientSize.Width <= 0 || ClientSize.Height <= 0 ? 1f
            : Math.Min((float)ClientSize.Width / image.Width, (float)ClientSize.Height / image.Height) * zoom;

        public PointF ImageToView(PointF p)
        {
            float s = ViewScale;
            return new PointF(ClientSize.Width / 2f + (p.X - center.X) * s, ClientSize.Height / 2f + (p.Y - center.Y) * s);
        }

        public Point? ViewToImage(Point p)
        {
            if (image is null) return null;
            float s = ViewScale;
            float x = center.X + (p.X - ClientSize.Width / 2f) / s;
            float y = center.Y + (p.Y - ClientSize.Height / 2f) / s;
            if (x < 0 || y < 0 || x >= image.Width || y >= image.Height) return null;
            return new Point((int)x, (int)y);
        }

        private void ClampCenter()
        {
            if (image is null) return;
            center.X = Math.Clamp(center.X, 0, image.Width);
            center.Y = Math.Clamp(center.Y, 0, image.Height);
            if (zoom <= 1f) center = new PointF(image.Width / 2f, image.Height / 2f);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Color.Black);
            if (image is not null)
            {
                var g = e.Graphics;
                g.InterpolationMode = zoom > 1f ? System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor
                                                : System.Drawing.Drawing2D.InterpolationMode.HighQualityBilinear;
                g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
                var topLeft = ImageToView(PointF.Empty);
                float s = ViewScale;
                g.DrawImage(image, new RectangleF(topLeft.X, topLeft.Y, image.Width * s, image.Height * s));
            }
            base.OnPaint(e);
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            Focus();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (image is null) return;
            var anchor = new PointF(center.X + (e.X - ClientSize.Width / 2f) / ViewScale, center.Y + (e.Y - ClientSize.Height / 2f) / ViewScale);
            zoom = Math.Clamp(zoom * (e.Delta > 0 ? 1.25f : 0.8f), 1f, MaxZoom);
            float s = ViewScale;
            center = new PointF(anchor.X - (e.X - ClientSize.Width / 2f) / s, anchor.Y - (e.Y - ClientSize.Height / 2f) / s);
            ClampCenter();
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            mouseDown = true;
            Dragged = false;
            dragStart = e.Location;
            dragCenter = center;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!mouseDown || zoom <= 1f) return;
            int dx = e.X - dragStart.X, dy = e.Y - dragStart.Y;
            if (!Dragged && Math.Abs(dx) + Math.Abs(dy) < 5) return;
            Dragged = true;
            center = new PointF(dragCenter.X - dx / ViewScale, dragCenter.Y - dy / ViewScale);
            ClampCenter();
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            mouseDown = false;
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            ResetView();
            Invalidate();
        }
    }
}

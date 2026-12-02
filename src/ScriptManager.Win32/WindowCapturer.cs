using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;

namespace ScriptManager.Win32;

/// <summary>
/// Screenshots top-level windows of the current session with PrintWindow (works while the window is
/// covered; DirectX games need PW_RENDERFULLCONTENT), falling back to copying the screen area.
/// </summary>
public sealed class WindowCapturer : IWindowCapturer
{
    private const int MaxImageWidth = 1280;
    private const long JpegQuality = 72;
    private const int MinWindowSide = 120;

    private static readonly ImageCodecInfo? JpegCodec =
        ImageCodecInfo.GetImageEncoders().FirstOrDefault(c => c.FormatID == ImageFormat.Jpeg.Guid);

    public WindowCaptureResult? CaptureProcessWindow(IReadOnlyCollection<int> processIds, GameWindowSpec? exclude, string jpegPath)
    {
        if (processIds.Count == 0) return null;
        var ids = processIds as ISet<int> ?? new HashSet<int>(processIds);
        var window = FindLargestWindow(w => ids.Contains(w.ProcessId) && !(exclude?.Matches(w.ProcessName, w.Title) ?? false));
        return window is null ? null : Capture(window, jpegPath);
    }

    public WindowCaptureResult? CaptureMatchingWindow(GameWindowSpec spec, string jpegPath)
    {
        var window = FindLargestWindow(w => spec.Matches(w.ProcessName, w.Title));
        return window is null ? null : Capture(window, jpegPath);
    }

    private sealed record WindowInfo(IntPtr Handle, int ProcessId, string Title, int Width, int Height)
    {
        private string? _processName;
        public string? ProcessName => _processName ??= GetProcessName(ProcessId);
    }

    private static WindowInfo? FindLargestWindow(Func<WindowInfo, bool> predicate)
    {
        var previous = SetThreadDpiAwarenessContext(DpiAwarenessPerMonitorV2);
        try
        {
            WindowInfo? best = null;
            EnumWindows((hwnd, _) =>
            {
                if (!IsWindowVisible(hwnd) || IsIconic(hwnd) || IsCloaked(hwnd)) return true;
                if (!GetClientRect(hwnd, out var rect)) return true;
                var width = rect.Right - rect.Left;
                var height = rect.Bottom - rect.Top;
                if (width < MinWindowSide || height < MinWindowSide) return true;

                GetWindowThreadProcessId(hwnd, out var pid);
                var info = new WindowInfo(hwnd, (int)pid, GetTitle(hwnd), width, height);
                if (predicate(info) && (best is null || width * height > best.Width * best.Height))
                    best = info;
                return true;
            }, IntPtr.Zero);
            return best;
        }
        finally
        {
            if (previous != IntPtr.Zero) SetThreadDpiAwarenessContext(previous);
        }
    }

    private static WindowCaptureResult? Capture(WindowInfo window, string jpegPath)
    {
        var previous = SetThreadDpiAwarenessContext(DpiAwarenessPerMonitorV2);
        try
        {
            if (!GetClientRect(window.Handle, out var rect)) return null;
            var width = rect.Right - rect.Left;
            var height = rect.Bottom - rect.Top;
            if (width < MinWindowSide || height < MinWindowSide) return null;

            using var bitmap = new Bitmap(width, height, PixelFormat.Format32bppRgb);
            var fingerprint = PrintClient(window.Handle, bitmap);
            if (FrameFingerprint.IsBlank(fingerprint))
            {
                // Some windows draw nothing through PrintWindow; copy what is on screen instead.
                // In a headless/hidden Child Session or during desktop transitions, CopyFromScreen
                // can throw Win32Exception ("The handle is invalid"); fall back to the PrintWindow bitmap.
                try
                {
                    var origin = new POINT();
                    if (ClientToScreen(window.Handle, ref origin))
                    {
                        using (var g = Graphics.FromImage(bitmap))
                            g.CopyFromScreen(origin.X, origin.Y, 0, 0, new Size(width, height));
                        fingerprint = ComputeFingerprint(bitmap);
                    }
                }
                catch
                {
                    // Keep the PrintWindow bitmap and fingerprint.
                }
            }

            SaveJpeg(bitmap, jpegPath);
            return new WindowCaptureResult(window.Title, width, height, fingerprint);
        }
        finally
        {
            if (previous != IntPtr.Zero) SetThreadDpiAwarenessContext(previous);
        }
    }

    private static byte[] PrintClient(IntPtr hwnd, Bitmap bitmap)
    {
        using (var g = Graphics.FromImage(bitmap))
        {
            var hdc = g.GetHdc();
            try
            {
                if (!PrintWindow(hwnd, hdc, PW_CLIENTONLY | PW_RENDERFULLCONTENT))
                    PrintWindow(hwnd, hdc, PW_CLIENTONLY);
            }
            finally
            {
                g.ReleaseHdc(hdc);
            }
        }
        return ComputeFingerprint(bitmap);
    }

    private static byte[] ComputeFingerprint(Bitmap source)
    {
        using var small = new Bitmap(FrameFingerprint.Width, FrameFingerprint.Height, PixelFormat.Format32bppRgb);
        using (var g = Graphics.FromImage(small))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBilinear;
            g.DrawImage(source, 0, 0, FrameFingerprint.Width, FrameFingerprint.Height);
        }

        var data = small.LockBits(new Rectangle(0, 0, small.Width, small.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
        try
        {
            var bytes = new byte[data.Stride * data.Height];
            Marshal.Copy(data.Scan0, bytes, 0, bytes.Length);
            var result = new byte[FrameFingerprint.Width * FrameFingerprint.Height];
            for (var y = 0; y < FrameFingerprint.Height; y++)
            {
                for (var x = 0; x < FrameFingerprint.Width; x++)
                {
                    var i = y * data.Stride + x * 4;
                    // BGRA → luma
                    result[y * FrameFingerprint.Width + x] = (byte)((bytes[i + 2] * 299 + bytes[i + 1] * 587 + bytes[i] * 114) / 1000);
                }
            }
            return result;
        }
        finally
        {
            small.UnlockBits(data);
        }
    }

    private static void SaveJpeg(Bitmap bitmap, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var scale = Math.Min(1.0, (double)MaxImageWidth / bitmap.Width);
        using var output = scale < 1.0
            ? new Bitmap(bitmap, new Size((int)(bitmap.Width * scale), (int)(bitmap.Height * scale)))
            : (Bitmap)bitmap.Clone();

        if (JpegCodec is null)
        {
            output.Save(path, ImageFormat.Jpeg);
            return;
        }

        using var parameters = new EncoderParameters(1);
        parameters.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, JpegQuality);
        output.Save(path, JpegCodec, parameters);
    }

    private static string GetTitle(IntPtr hwnd)
    {
        var length = GetWindowTextLengthW(hwnd);
        if (length <= 0) return string.Empty;
        var sb = new StringBuilder(length + 1);
        GetWindowTextW(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    private static string? GetProcessName(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return process.ProcessName + ".exe";
        }
        catch
        {
            return null;
        }
    }

    private static bool IsCloaked(IntPtr hwnd)
        => DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out var cloaked, sizeof(int)) == 0 && cloaked != 0;

    private const uint PW_CLIENTONLY = 0x1;
    private const uint PW_RENDERFULLCONTENT = 0x2;
    private const int DWMWA_CLOAKED = 14;
    private static readonly IntPtr DpiAwarenessPerMonitorV2 = new(-4);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(IntPtr hwnd, out RECT rect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ClientToScreen(IntPtr hwnd, ref POINT point);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLengthW(IntPtr hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextW(IntPtr hwnd, StringBuilder text, int maxCount);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr dpiContext);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);
}

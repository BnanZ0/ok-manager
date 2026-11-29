using ScriptManager.Core.Models;

namespace ScriptManager.Core.Services;

/// <summary>A captured window: its title, size and a small grayscale fingerprint used to detect change.</summary>
public sealed record WindowCaptureResult(string Title, int Width, int Height, byte[] Fingerprint);

/// <summary>Captures windows of the current desktop session to JPEG files.</summary>
public interface IWindowCapturer
{
    /// <summary>
    /// Saves the largest visible window owned by <paramref name="processIds"/> (windows matching
    /// <paramref name="exclude"/> are skipped). Returns null when there is no such window.
    /// </summary>
    WindowCaptureResult? CaptureProcessWindow(IReadOnlyCollection<int> processIds, GameWindowSpec? exclude, string jpegPath);

    /// <summary>Saves the largest visible window matching <paramref name="spec"/>; null when none is open.</summary>
    WindowCaptureResult? CaptureMatchingWindow(GameWindowSpec spec, string jpegPath);
}

/// <summary>Grayscale fingerprints (<see cref="Width"/>×<see cref="Height"/> bytes) and their difference.</summary>
public static class FrameFingerprint
{
    public const int Width = 64;
    public const int Height = 36;

    /// <summary>Per-pixel brightness change that counts as "changed" (0–255).</summary>
    private const int PixelThreshold = 18;

    /// <summary>Share of pixels that changed between two fingerprints (0–1); -1 when there is no previous one.</summary>
    public static double Difference(byte[]? previous, byte[] current)
    {
        if (previous is null || previous.Length != current.Length || current.Length == 0)
            return -1;

        var changed = 0;
        for (var i = 0; i < current.Length; i++)
        {
            if (Math.Abs(previous[i] - current[i]) > PixelThreshold)
                changed++;
        }
        return (double)changed / current.Length;
    }

    /// <summary>True for an (almost) black picture, e.g. a window that could not be captured.</summary>
    public static bool IsBlank(byte[] fingerprint)
        => fingerprint.Length == 0 || fingerprint.All(b => b < 8);
}

/// <summary>
/// Screenshots a running project's own window and its game window every <see cref="RunCapture.Interval"/>
/// (and on request) into the run's frames folder. Runs where the project runs: the main desktop runner, or
/// the agent inside the child session.
/// </summary>
public sealed class RunFrameRecorder : IAsyncDisposable
{
    private static readonly TimeSpan FirstCaptureDelay = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan MinGapBetweenCaptures = TimeSpan.FromSeconds(2);

    private readonly IWindowCapturer _capturer;
    private readonly RunCapture _capture;
    private readonly Func<IReadOnlyCollection<int>> _processIds;
    private readonly Action<string>? _warn;
    private readonly CancellationTokenSource _cts = new();
    private readonly SemaphoreSlim _captureLock = new(1, 1);
    private readonly SemaphoreSlim _wake = new(0, int.MaxValue);
    private Task? _loop;
    private int _sequence;
    private byte[]? _lastApp;
    private byte[]? _lastGame;
    private DateTimeOffset _lastCaptureAt = DateTimeOffset.MinValue;
    private bool _warnedFailure;

    public RunFrameRecorder(IWindowCapturer capturer, RunCapture capture, Func<IReadOnlyCollection<int>> processIds, Action<string>? warn = null)
    {
        _capturer = capturer;
        _capture = capture;
        _processIds = processIds;
        _warn = warn;
    }

    public void Start()
    {
        Directory.CreateDirectory(_capture.FramesDirectory);
        _capture.CaptureNow = () =>
        {
            try { _wake.Release(); } catch (ObjectDisposedException) { }
        };
        _loop = Task.Run(() => LoopAsync(_cts.Token));
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        var wait = FirstCaptureDelay;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await _wake.WaitAsync(wait, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (DateTimeOffset.Now - _lastCaptureAt < MinGapBetweenCaptures)
            {
                wait = _capture.Interval;
                continue;
            }

            await CaptureOnceAsync(ct).ConfigureAwait(false);
            wait = _capture.Interval;
        }
    }

    /// <summary>Takes one app frame and one game frame now (each skipped when its window is not open).</summary>
    public async Task CaptureOnceAsync(CancellationToken ct = default)
    {
        await _captureLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            _lastCaptureAt = DateTimeOffset.Now;
            var sequence = ++_sequence;
            var game = _capture.GameWindow is { IsEmpty: false } spec ? spec : null;

            Capture(sequence, RunFrameKinds.App, ref _lastApp,
                path => _capturer.CaptureProcessWindow(_processIds(), game, path));
            if (game is not null)
            {
                Capture(sequence, RunFrameKinds.Game, ref _lastGame,
                    path => _capturer.CaptureMatchingWindow(game, path));
            }
        }
        finally
        {
            _captureLock.Release();
        }
    }

    private void Capture(int sequence, string kind, ref byte[]? previous, Func<string, WindowCaptureResult?> capture)
    {
        var fileName = $"{sequence:D5}-{kind}.jpg";
        var path = Path.Combine(_capture.FramesDirectory, fileName);
        try
        {
            var result = capture(path);
            if (result is null) return;

            var change = FrameFingerprint.Difference(previous, result.Fingerprint);
            previous = result.Fingerprint;
            _capture.OnFrame?.Invoke(new RunFrame(
                sequence, DateTimeOffset.Now, kind, fileName, result.Width, result.Height, change, result.Title));
        }
        catch (Exception ex)
        {
            try { File.Delete(path); } catch { }
            if (!_warnedFailure)
            {
                _warnedFailure = true;
                _warn?.Invoke($"截图失败（之后的失败不再提示）: {ex.Message}");
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        _capture.CaptureNow = null;
        _cts.Cancel();
        if (_loop is not null)
        {
            try { await _loop.ConfigureAwait(false); } catch { }
        }
        // Wait for a capture in progress before releasing.
        try { await _captureLock.WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false); } catch { }
        _cts.Dispose();
        _wake.Dispose();
    }
}

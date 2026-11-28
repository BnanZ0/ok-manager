using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Windows.Forms;
using Microsoft.Win32;
using ScriptManager.Core.Models;

namespace ScriptManager.Win32;

/// <summary>
/// Hosts a local loopback RDP Child Session (ConnectToChildSession = true via MSTSCLib / mstscax.dll)
/// inside a dedicated native WinForms window running on its own STA UI thread.
/// Supports Show/Hide preview without throttling DWM rendering in the child session.
/// </summary>
public sealed class RdpChildSessionHost : IDisposable
{
    // MsTscAx.MsTscAx.10 (MsRdpClient9NotSafeForScripting) is universally present on Win10/11
    // and supports IMsRdpExtendedSettings.set_Property("ConnectToChildSession", true).
    private const string FallbackRdpClsid = "8B918B82-7985-4C24-89DF-C33AD2BBFBCD";

    private Thread? _staThread;
    private RdpHostForm? _form;
    private readonly ManualResetEventSlim _formReady = new(false);
    private bool _disposed;
    private bool _isDisconnecting;

    public ChildSessionConnectionState State { get; private set; } = ChildSessionConnectionState.Disconnected;
    public bool IsPreviewVisible { get; private set; }

    public event Action<ChildSessionConnectionState, string>? StateChanged;
    public event Action<bool>? PreviewVisibilityChanged;

    public Task ConnectAsync(int width, int height, bool matchPrimary, bool showPreview = false, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        EnsureHostThread();

        _form!.BeginInvoke(() =>
        {
            try
            {
                _isDisconnecting = false;
                UpdateState(ChildSessionConnectionState.Connecting, "正在连接本地回环 RDP 子会话...");

                var targetWidth = width;
                var targetHeight = height;
                if (matchPrimary || targetWidth <= 0 || targetHeight <= 0)
                {
                    var bounds = Screen.PrimaryScreen?.Bounds ?? new System.Drawing.Rectangle(0, 0, 1920, 1080);
                    targetWidth = bounds.Width;
                    targetHeight = bounds.Height;
                }

                _form.ConnectChildSession(targetWidth, targetHeight, showPreview);
                IsPreviewVisible = showPreview;
                PreviewVisibilityChanged?.Invoke(showPreview);
                tcs.TrySetResult();
            }
            catch (Exception ex)
            {
                UpdateState(ChildSessionConnectionState.Error, $"RDP 连接错误: {ex.Message}");
                tcs.TrySetException(ex);
            }
        });

        return tcs.Task.WaitAsync(cancellationToken);
    }

    public Task DisconnectAsync()
    {
        if (_form is null || _form.IsDisposed)
        {
            UpdateState(ChildSessionConnectionState.Disconnected, "Disconnected.");
            return Task.CompletedTask;
        }

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            _form.BeginInvoke(() =>
            {
                try
                {
                    _isDisconnecting = true;
                    _form.DisconnectChildSession();
                    IsPreviewVisible = false;
                    PreviewVisibilityChanged?.Invoke(false);
                    UpdateState(ChildSessionConnectionState.Disconnected, "Child Session disconnected.");
                }
                catch (Exception ex)
                {
                    UpdateState(ChildSessionConnectionState.Error, $"Disconnect error: {ex.Message}");
                }
                finally
                {
                    tcs.TrySetResult();
                }
            });
        }
        catch
        {
            tcs.TrySetResult();
        }

        return tcs.Task;
    }

    public void SetPreviewVisible(bool visible)
    {
        if (_form is null || _form.IsDisposed)
            return;

        _form.BeginInvoke(() =>
        {
            _form.SetPreviewVisible(visible);
            IsPreviewVisible = visible;
            PreviewVisibilityChanged?.Invoke(visible);
        });
    }

    private void EnsureHostThread()
    {
        if (_staThread is { IsAlive: true } && _form is { IsDisposed: false })
            return;

        _formReady.Reset();
        _staThread = new Thread(() =>
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            var clsid = ResolveBestRdpClsid();
            _form = new RdpHostForm(clsid);
            _form.RdpConnected += () => UpdateState(ChildSessionConnectionState.Connected, "本地回环 RDP 子会话已连接。");
            _form.RdpLoginComplete += () => UpdateState(ChildSessionConnectionState.Connected, "子会话桌面已就绪。");
            _form.RdpDisconnected += reason =>
            {
                IsPreviewVisible = false;
                PreviewVisibilityChanged?.Invoke(false);
                var msg = _isDisconnecting
                    ? "子会话已断开连接。"
                    : $"子会话已断开（错误码 {reason}）。";
                UpdateState(ChildSessionConnectionState.Disconnected, msg);
            };
            _form.RdpFatalError += code =>
            {
                UpdateState(ChildSessionConnectionState.Error, $"RDP 严重错误（错误码 {code}）。");
            };
            _form.UserHidPreview += () =>
            {
                IsPreviewVisible = false;
                PreviewVisibilityChanged?.Invoke(false);
            };

            // Force handle creation before signaling ready
            _ = _form.Handle;
            _formReady.Set();

            Application.Run(_form);
        })
        {
            IsBackground = true,
            Name = "ChildSession-RDP-STA"
        };

        _staThread.SetApartmentState(ApartmentState.STA);
        _staThread.Start();
        _formReady.Wait(TimeSpan.FromSeconds(10));
    }

    private void UpdateState(ChildSessionConnectionState state, string message)
    {
        State = state;
        StateChanged?.Invoke(state, message);
    }

    private static string ResolveBestRdpClsid()
    {
        // Prefer MsTscAx.MsTscAx.10 / 11 / 12 (MsRdpClient9..11 NotSafeForScripting)
        string[] progIds = ["MsTscAx.MsTscAx.10", "MsTscAx.MsTscAx.11", "MsTscAx.MsTscAx.12", "MsTscAx.MsTscAx.9"];
        foreach (var progId in progIds)
        {
            try
            {
                using var key = Registry.ClassesRoot.OpenSubKey($@"{progId}\CLSID");
                if (key?.GetValue(null) is string clsid && !string.IsNullOrWhiteSpace(clsid))
                {
                    return clsid.Trim('{', '}');
                }
            }
            catch
            {
                // Continue probing.
            }
        }
        return FallbackRdpClsid;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        try
        {
            if (_form is { IsDisposed: false })
            {
                _form.BeginInvoke(() =>
                {
                    _isDisconnecting = true;
                    _form.ForceCloseAndExit();
                });
            }
        }
        catch
        {
            // Ignore shutdown races.
        }

        _formReady.Dispose();
    }

    [ComImport]
    [Guid("302D8188-0052-4807-806A-362B628F9AC5")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMsRdpExtendedSettings
    {
        void set_Property([In, MarshalAs(UnmanagedType.BStr)] string bstrPropertyName, [In] ref object pVariant);
        object get_Property([In, MarshalAs(UnmanagedType.BStr)] string bstrPropertyName);
    }

    [ComImport]
    [Guid("336D5562-EFA8-482E-8CB3-C5C0FC7A7DB6")]
    [InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
    private interface IMsTscAxEvents
    {
        [DispId(2)] void OnConnected();
        [DispId(3)] void OnLoginComplete();
        [DispId(4)] void OnDisconnected(int discReason);
        [DispId(10)] void OnFatalError(int errorCode);
    }

    [ClassInterface(ClassInterfaceType.None)]
    private sealed class RdpEventSink : IMsTscAxEvents
    {
        private readonly Action _onConnected;
        private readonly Action _onLoginComplete;
        private readonly Action<int> _onDisconnected;
        private readonly Action<int> _onFatalError;

        public RdpEventSink(Action onConnected, Action onLoginComplete, Action<int> onDisconnected, Action<int> onFatalError)
        {
            _onConnected = onConnected;
            _onLoginComplete = onLoginComplete;
            _onDisconnected = onDisconnected;
            _onFatalError = onFatalError;
        }

        public void OnConnected() => _onConnected();
        public void OnLoginComplete() => _onLoginComplete();
        public void OnDisconnected(int discReason) => _onDisconnected(discReason);
        public void OnFatalError(int errorCode) => _onFatalError(errorCode);
    }

    private sealed class RdpAxHost : AxHost
    {
        private IConnectionPoint? _connectionPoint;
        private int _cookie;

        public RdpAxHost(string clsid) : base(clsid)
        {
        }

        public object Ocx => GetOcx() ?? throw new InvalidOperationException("RDP ActiveX control is not initialized.");

        public void AttachEvents(RdpEventSink sink)
        {
            DetachEvents();
            if (GetOcx() is IConnectionPointContainer cpc)
            {
                var eventsGuid = typeof(IMsTscAxEvents).GUID;
                cpc.FindConnectionPoint(ref eventsGuid, out _connectionPoint);
                _connectionPoint?.Advise(sink, out _cookie);
            }
        }

        public void DetachEvents()
        {
            if (_connectionPoint is not null && _cookie != 0)
            {
                try { _connectionPoint.Unadvise(_cookie); } catch { }
                _cookie = 0;
                _connectionPoint = null;
            }
        }

        protected override void Dispose(bool disposing)
        {
            DetachEvents();
            base.Dispose(disposing);
        }
    }

    private sealed class RdpHostForm : Form
    {
        private readonly RdpAxHost _axHost;
        private readonly RdpEventSink _eventSink;
        private bool _allowClose;
        private System.Drawing.Point _lastVisibleLocation = new(80, 80);
        private System.Drawing.Size _lastVisibleSize = new(1280, 760);

        public event Action? RdpConnected;
        public event Action? RdpLoginComplete;
        public event Action<int>? RdpDisconnected;
        public event Action<int>? RdpFatalError;
        public event Action? UserHidPreview;

        public RdpHostForm(string clsid)
        {
            Text = "OK-Manager — Windows 子会话预览";
            StartPosition = FormStartPosition.Manual;
            Size = _lastVisibleSize;
            Location = new System.Drawing.Point(-32000, -32000);
            ShowInTaskbar = false;
            Opacity = 0;

            _axHost = new RdpAxHost(clsid)
            {
                Dock = DockStyle.Fill
            };

            ((System.ComponentModel.ISupportInitialize)_axHost).BeginInit();
            Controls.Add(_axHost);
            ((System.ComponentModel.ISupportInitialize)_axHost).EndInit();

            _eventSink = new RdpEventSink(
                () => RdpConnected?.Invoke(),
                () => RdpLoginComplete?.Invoke(),
                reason => RdpDisconnected?.Invoke(reason),
                code => RdpFatalError?.Invoke(code));

            FormClosing += (_, e) =>
            {
                if (!_allowClose && e.CloseReason == CloseReason.UserClosing)
                {
                    e.Cancel = true;
                    SetPreviewVisible(false);
                    UserHidPreview?.Invoke();
                }
            };
        }

        public void ConnectChildSession(int width, int height, bool showPreview)
        {
            // Keep the host window active (not minimized) so DWM continues rendering in the Child Session.
            Show();
            SetPreviewVisible(showPreview);

            _axHost.CreateControl();
            _axHost.AttachEvents(_eventSink);

            dynamic rdp = _axHost.Ocx;

            // Enable Child Session loopback mode via official IMsRdpExtendedSettings interface.
            if (rdp is IMsRdpExtendedSettings extended)
            {
                object enableChild = true;
                extended.set_Property("ConnectToChildSession", ref enableChild);
            }

            rdp.Server = "localhost";
            rdp.DesktopWidth = width;
            rdp.DesktopHeight = height;
            rdp.ColorDepth = 32;

            try
            {
                dynamic adv = rdp.AdvancedSettings9;
                adv.EnableCredSspSupport = true;
                adv.NegotiateSecurityLayer = true;
                adv.SmartSizing = true;
                adv.RedirectDrives = false;
                adv.RedirectPrinters = false;
                adv.AudioRedirectionMode = 2; // Do not play audio
            }
            catch
            {
                // Fallback to AdvancedSettings2 if older mstscax version.
                try
                {
                    dynamic adv2 = rdp.AdvancedSettings2;
                    adv2.SmartSizing = true;
                }
                catch { }
            }

            rdp.Connect();
        }

        public void DisconnectChildSession()
        {
            try
            {
                dynamic rdp = _axHost.Ocx;
                if ((short)rdp.Connected != 0)
                {
                    rdp.Disconnect();
                }
            }
            catch
            {
                // Ignore if already disconnected.
            }

            SetPreviewVisible(false);
        }

        public void SetPreviewVisible(bool visible)
        {
            if (visible)
            {
                ShowInTaskbar = true;
                WindowState = FormWindowState.Normal;
                Size = _lastVisibleSize;
                Location = _lastVisibleLocation;
                Opacity = 1.0;
                Show();
                Activate();
            }
            else
            {
                if (Opacity > 0.5 && Location.X > -10000)
                {
                    _lastVisibleLocation = Location;
                    _lastVisibleSize = Size;
                }

                // Keep the window shown off-screen with Opacity=0 rather than minimized
                // so Windows does not suspend Child Session desktop rendering.
                Opacity = 0.0;
                ShowInTaskbar = false;
                WindowState = FormWindowState.Normal;
                Location = new System.Drawing.Point(-32000, -32000);
            }
        }

        public void ForceCloseAndExit()
        {
            _allowClose = true;
            DisconnectChildSession();
            Close();
            Application.ExitThread();
        }
    }
}

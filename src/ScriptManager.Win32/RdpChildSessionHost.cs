using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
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
            _form.DiagnosticLog += msg => UpdateState(State, msg);
            _form.RdpConnected += () => UpdateState(ChildSessionConnectionState.Connected, "本地回环 RDP 子会话已连接。");
            _form.RdpLoginComplete += () => UpdateState(ChildSessionConnectionState.Connected, "子会话桌面已就绪。");
            _form.RdpDisconnected += (reason, extReason, desc) =>
            {
                IsPreviewVisible = false;
                PreviewVisibilityChanged?.Invoke(false);
                var detail = string.IsNullOrWhiteSpace(desc)
                    ? $"错误码 {reason} / 扩展码 {extReason}"
                    : $"错误码 {reason} / 扩展码 {extReason}: {desc}";
                var msg = _isDisconnecting
                    ? "子会话已断开连接。"
                    : $"子会话已断开（{detail}）。";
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
        [DispId(1)] void OnConnecting();
        [DispId(2)] void OnConnected();
        [DispId(3)] void OnLoginComplete();
        [DispId(4)] void OnDisconnected(int discReason);
        [DispId(10)] void OnFatalError(int errorCode);
        [DispId(18)] void OnAuthenticationWarningDisplayed();
    }

    [ClassInterface(ClassInterfaceType.None)]
    private sealed class RdpEventSink : IMsTscAxEvents
    {
        private readonly Action _onConnecting;
        private readonly Action _onConnected;
        private readonly Action _onLoginComplete;
        private readonly Action<int> _onDisconnected;
        private readonly Action<int> _onFatalError;
        private readonly Action _onAuthWarning;

        public RdpEventSink(Action onConnecting, Action onConnected, Action onLoginComplete, Action<int> onDisconnected, Action<int> onFatalError, Action onAuthWarning)
        {
            _onConnecting = onConnecting;
            _onConnected = onConnected;
            _onLoginComplete = onLoginComplete;
            _onDisconnected = onDisconnected;
            _onFatalError = onFatalError;
            _onAuthWarning = onAuthWarning;
        }

        public void OnConnecting() => _onConnecting();
        public void OnConnected() => _onConnected();
        public void OnLoginComplete() => _onLoginComplete();
        public void OnDisconnected(int discReason) => _onDisconnected(discReason);
        public void OnFatalError(int errorCode) => _onFatalError(errorCode);
        public void OnAuthenticationWarningDisplayed() => _onAuthWarning();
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

        public event Action<string>? DiagnosticLog;
        public event Action? RdpConnected;
        public event Action? RdpLoginComplete;
        public event Action<int, int, string>? RdpDisconnected;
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
                () => DiagnosticLog?.Invoke("RDP 事件: OnConnecting"),
                () => RdpConnected?.Invoke(),
                () => RdpLoginComplete?.Invoke(),
                reason =>
                {
                    int extReason = 0;
                    string desc = string.Empty;
                    try
                    {
                        dynamic rdp = _axHost.Ocx;
                        extReason = (int)rdp.ExtendedDisconnectReason;
                        desc = (string)rdp.GetErrorDescription((uint)reason, (uint)extReason);
                    }
                    catch { }
                    RdpDisconnected?.Invoke(reason, extReason, desc);
                },
                code => RdpFatalError?.Invoke(code),
                () => DiagnosticLog?.Invoke("RDP 事件: OnAuthenticationWarningDisplayed"));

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

            EnsureLocalhostRdpCertificateTrusted();

            // Enable Child Session loopback mode via official IMsRdpExtendedSettings interface.
            if (rdp is IMsRdpExtendedSettings extended)
            {
                object enableChild = true;
                extended.set_Property("ConnectToChildSession", ref enableChild);
                DiagnosticLog?.Invoke("已设置 ConnectToChildSession = true。");
            }
            else
            {
                DiagnosticLog?.Invoke("警告: RDP 控件未实现 IMsRdpExtendedSettings。");
            }

            rdp.Server = "localhost";
            rdp.DesktopWidth = width;
            rdp.DesktopHeight = height;
            rdp.ColorDepth = 32;

            TryApplySavedLoopbackCredentials(rdp);

            try
            {
                dynamic adv = rdp.AdvancedSettings9;
                adv.EnableCredSspSupport = true;
                adv.AuthenticationLevel = 0u;
                adv.SmartSizing = true;
                adv.RedirectDrives = false;
                adv.RedirectPrinters = false;
                adv.AudioRedirectionMode = 2; // Do not play audio
            }
            catch (Exception ex)
            {
                DiagnosticLog?.Invoke($"配置 AdvancedSettings9 失败: {ex.Message}");
                // Fallback to AdvancedSettings7/2 if older mstscax version.
                try
                {
                    dynamic adv2 = rdp.AdvancedSettings2;
                    adv2.SmartSizing = true;
                }
                catch { }
            }

            rdp.Connect();
        }

        /// <summary>
        /// Reads saved local RDP credentials from Windows Credential Manager (if present) so
        /// accounts signed in with Windows Hello / PIN can connect to the Child Session unattended.
        /// </summary>
        private void TryApplySavedLoopbackCredentials(dynamic rdp)
        {
            string[] targets = ["TERMSRV/localhost", "ok-script/child-session/localhost"];
            foreach (var target in targets)
            {
                if (!TryReadGenericCredential(target, out var userName, out var password))
                    continue;

                if (string.IsNullOrWhiteSpace(userName) || string.IsNullOrEmpty(password))
                    continue;

                try
                {
                    var sep = userName.IndexOf('\\');
                    if (sep > 0 && sep < userName.Length - 1)
                    {
                        rdp.Domain = userName[..sep];
                        rdp.UserName = userName[(sep + 1)..];
                    }
                    else
                    {
                        rdp.UserName = userName;
                    }

                    dynamic adv2 = rdp.AdvancedSettings2;
                    adv2.ClearTextPassword = password;
                    DiagnosticLog?.Invoke($"已从 Windows 凭据管理器加载本地子会话凭据（{target}）。");
                    return;
                }
                catch (Exception ex)
                {
                    DiagnosticLog?.Invoke($"应用已保存凭据失败（忽略）: {ex.Message}");
                }
            }
        }

        private static bool TryReadGenericCredential(string target, out string userName, out string password)
        {
            userName = string.Empty;
            password = string.Empty;

            const uint CRED_TYPE_GENERIC = 1;
            const uint CRED_TYPE_DOMAIN_PASSWORD = 2;

            foreach (var credType in new[] { CRED_TYPE_GENERIC, CRED_TYPE_DOMAIN_PASSWORD })
            {
                if (!CredReadW(target, credType, 0, out var credPtr) || credPtr == IntPtr.Zero)
                    continue;

                try
                {
                    var cred = Marshal.PtrToStructure<CREDENTIAL>(credPtr);
                    userName = cred.UserName ?? string.Empty;
                    if (cred.CredentialBlob != IntPtr.Zero && cred.CredentialBlobSize > 0)
                    {
                        var bytes = new byte[cred.CredentialBlobSize];
                        Marshal.Copy(cred.CredentialBlob, bytes, 0, bytes.Length);
                        // Windows Credential Manager stores Generic/Domain passwords as UTF-16LE (or UTF-8 if odd length).
                        password = (bytes.Length % 2 == 0)
                            ? System.Text.Encoding.Unicode.GetString(bytes).TrimEnd('\0')
                            : System.Text.Encoding.UTF8.GetString(bytes).TrimEnd('\0');
                    }
                    return !string.IsNullOrWhiteSpace(userName) && !string.IsNullOrEmpty(password);
                }
                finally
                {
                    CredFree(credPtr);
                }
            }

            return false;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct CREDENTIAL
        {
            public uint Flags;
            public uint Type;
            public string? TargetName;
            public string? Comment;
            public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
            public uint CredentialBlobSize;
            public IntPtr CredentialBlob;
            public uint Persist;
            public uint AttributeCount;
            public IntPtr Attributes;
            public string? TargetAlias;
            public string? UserName;
        }

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CredReadW(string target, uint type, uint reservedFlag, out IntPtr credentialPtr);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern void CredFree(IntPtr buffer);

        /// <summary>
        /// Pre-trusts this machine's own Remote Desktop TLS certificate for loopback "localhost"
        /// so CredSSP does not block unattended Child Session startup with a hidden cert warning.
        /// </summary>
        private void EnsureLocalhostRdpCertificateTrusted()
        {
            try
            {
                using var store = new X509Store("Remote Desktop", StoreLocation.LocalMachine);
                store.Open(OpenFlags.ReadOnly);
                var cert = store.Certificates
                    .Cast<X509Certificate2>()
                    .OrderByDescending(c => c.NotAfter)
                    .FirstOrDefault();
                if (cert is null) return;

                var hash = cert.GetCertHash(HashAlgorithmName.SHA256);
                using var key = Registry.CurrentUser.CreateSubKey(
                    @"Software\Microsoft\Terminal Server Client\Servers\localhost");
                if (key is null) return;

                if (key.GetValue("CertHash") is byte[] existing && existing.SequenceEqual(hash))
                    return;

                key.SetValue("CertHash", hash, RegistryValueKind.Binary);
                DiagnosticLog?.Invoke("已为本机回环 RDP 信任本地远程桌面证书。");
            }
            catch (Exception ex)
            {
                DiagnosticLog?.Invoke($"预信任本地 RDP 证书失败（忽略）: {ex.Message}");
            }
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

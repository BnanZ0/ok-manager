using Microsoft.Win32;
using ScriptManager.Win32;

namespace ScriptManager.Tests;

public sealed class StartupAppsLogonGuardTests : IDisposable
{
    private readonly string _root = $@"Software\OK-Manager.Tests\{Guid.NewGuid():N}";
    private string Target => _root + @"\Target";
    private string Backup => _root + @"\Backup";

    private StartupAppsLogonGuard.Override Set(string name, object value)
        => new(RegistryHive.CurrentUser, Target, name, value);

    private readonly FakeTasks _tasks = new();

    private StartupAppsLogonGuard Create(StartupAppsLogonGuard.Override[] overrides, TimeSpan hold, params string[] tasks)
        => new(overrides, Backup, hold, RegistryHive.CurrentUser, tasks, _tasks);

    private sealed class FakeTasks : ILogonTaskStore
    {
        public Dictionary<string, bool> Enabled { get; } = new();
        public bool Fail { get; set; }
        public bool? IsEnabled(string path) => Enabled.TryGetValue(path, out var e) ? e : null;
        public void SetEnabled(string path, bool enabled)
        {
            if (Fail) throw new UnauthorizedAccessException();
            Enabled[path] = enabled;
        }
    }

    [Fact]
    public void Tasks_AreDisabledThenRestored_ButUserDisabledOnesStayDisabled()
    {
        _tasks.Enabled[@"\A"] = true;
        _tasks.Enabled[@"\Off"] = false;
        var guard = Create([], TimeSpan.FromMinutes(1), @"\A", @"\Off", @"\Missing");
        Assert.False(_tasks.Enabled[@"\A"]);

        guard.Dispose();

        Assert.True(_tasks.Enabled[@"\A"]);
        Assert.False(_tasks.Enabled[@"\Off"]);
        Assert.Empty(guard.FailedTasks);
    }

    [Fact]
    public void Tasks_FailedRestoreIsKeptAndRetried()
    {
        _tasks.Enabled[@"\A"] = true;
        var guard = Create([], TimeSpan.FromMinutes(1), @"\A");
        _tasks.Fail = true;
        guard.Dispose();
        Assert.False(_tasks.Enabled[@"\A"]);

        _tasks.Fail = false;
        Assert.True(StartupAppsLogonGuard.RestorePending(Backup, RegistryHive.CurrentUser, _tasks));
        Assert.True(_tasks.Enabled[@"\A"]);
    }

    private object? Read(string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(Target);
        return key?.GetValue(name);
    }

    private void Write(string name, object value)
    {
        using var key = Registry.CurrentUser.CreateSubKey(Target);
        key.SetValue(name, value);
    }

    [Fact]
    public void Dispose_RestoresPreviousAndRemovesNewValues()
    {
        Write("existing", new byte[] { 2, 0, 0 });
        var guard = Create([Set("existing", new byte[] { 3, 0, 0 }), Set("added", 1)], TimeSpan.FromMinutes(1));

        Assert.Equal(new byte[] { 3, 0, 0 }, Read("existing"));
        Assert.Equal(1, Read("added"));

        guard.Dispose();

        Assert.Equal(new byte[] { 2, 0, 0 }, Read("existing"));
        Assert.Null(Read("added"));
        using var backups = Registry.CurrentUser.OpenSubKey(Backup);
        Assert.Equal(0, backups?.SubKeyCount ?? 0);
    }

    [Fact]
    public void RestorePending_RecoversAfterCrash()
    {
        Write("existing", 0);
        // Never disposed within the test body, like a crashed process.
        var crashed = Create([Set("existing", 1), Set("added", 1)], TimeSpan.FromMinutes(1));

        StartupAppsLogonGuard.RestorePending(Backup, RegistryHive.CurrentUser, _tasks);

        Assert.Equal(0, Read("existing"));
        Assert.Null(Read("added"));
        crashed.Dispose();
    }

    [Fact]
    public void Dispose_KeepsValuesChangedByTheUser()
    {
        var guard = Create([Set("value", 1)], TimeSpan.FromMinutes(1));
        Write("value", 5);

        guard.Dispose();

        Assert.Equal(5, Read("value"));
    }

    [Fact]
    public void Guard_RestoresByItselfWhenHoldExpires()
    {
        using var guard = Create([Set("value", 1)], TimeSpan.FromMilliseconds(200));

        Assert.True(SpinWait.SpinUntil(() => Read("value") is null, TimeSpan.FromSeconds(5)));
    }

    public void Dispose() => Registry.CurrentUser.DeleteSubKeyTree(_root, throwOnMissingSubKey: false);
}

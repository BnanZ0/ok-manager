using ScriptManager.Core.Services;

namespace ScriptManager.Tests;

public sealed class UninstallTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly AppPaths _paths;

    public UninstallTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "ScriptManagerTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
        _paths = new AppPaths(Path.Combine(_tempRoot, "app"));
        _paths.EnsureDirectoriesExist();
    }

    [Fact]
    public async Task DeleteDirectory_RemovesNestedAndReadOnlyFiles()
    {
        var dir = Path.Combine(_paths.InstalledRootDirectory, "okww");
        Directory.CreateDirectory(Path.Combine(dir, "data", "python"));
        var readOnly = Path.Combine(dir, "data", "python", "lib.pyd");
        File.WriteAllText(readOnly, "x");
        File.SetAttributes(readOnly, FileAttributes.ReadOnly);
        File.WriteAllText(Path.Combine(dir, "ok-ww.cmd"), "@echo off");

        Assert.Null(UninstallService.GetUnsafeReason(dir, _paths));
        await UninstallService.DeleteDirectoryAsync(dir);

        Assert.False(Directory.Exists(dir));
    }

    [Fact]
    public void UnsafeFolders_AreRefused()
    {
        Assert.NotNull(UninstallService.GetUnsafeReason(Path.GetPathRoot(_tempRoot)!, _paths));
        Assert.NotNull(UninstallService.GetUnsafeReason(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), _paths));
        Assert.NotNull(UninstallService.GetUnsafeReason(_paths.BaseDirectory, _paths));
        Assert.NotNull(UninstallService.GetUnsafeReason(_tempRoot, _paths)); // parent of the app folder
        Assert.NotNull(UninstallService.GetUnsafeReason(_paths.InstalledRootDirectory, _paths));
    }

    [Fact]
    public void LocalInstallOutsideApp_IsAllowed()
    {
        var local = Path.Combine(_tempRoot, "games", "ok-ww");
        Assert.Null(UninstallService.GetUnsafeReason(local, _paths));
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempRoot, recursive: true); } catch { }
    }
}

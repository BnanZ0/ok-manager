using System.Text.Json.Nodes;
using ScriptManager.Core.Models;

namespace ScriptManager.Core.Services.RunAdapters;

/// <summary>
/// General run adapter for MaaFramework applications (MaaPiCli, MFAAvalonia, etc.).
/// Reads <c>interface.json</c> to resolve matching Adb / Win32 controller names, patches
/// <c>config/maa_pi_config.json</c> when present for unattended runs, expands target placeholders
/// in command-line arguments, and restores touched config keys after the run.
/// </summary>
public sealed class MaaFrameworkRunAdapter : IScriptRunAdapter
{
    private const string LogSource = "MaaFramework 适配";

    public ScriptAppAdapter AdapterKind => ScriptAppAdapter.MaaFramework;

    public Task<PreparedScriptRun> PrepareAsync(
        ScriptManifest manifest,
        string installDirectory,
        ExecutionTarget target,
        string? argumentsOverride,
        bool isQueueRun,
        LogHubService? logs = null,
        CancellationToken cancellationToken = default)
    {
        var baseArgs = argumentsOverride ?? manifest.Arguments;
        var expandedArgs = ScriptRunAdapterRegistry.SubstituteTargetPlaceholders(baseArgs, target);
        var finalArgs = string.Equals(expandedArgs, manifest.Arguments, StringComparison.Ordinal)
            ? argumentsOverride
            : expandedArgs;

        if (!isQueueRun)
        {
            return Task.FromResult(new PreparedScriptRun(manifest, finalArgs));
        }

        var piConfigPath = Path.Combine(installDirectory, "config", "maa_pi_config.json");
        var hasPiConfig = File.Exists(piConfigPath);
        if (!hasPiConfig)
        {
            return Task.FromResult(new PreparedScriptRun(manifest, finalArgs));
        }

        var iface = MaaFrameworkInterfaceReader.TryRead(installDirectory);
        var desiredType = target.Kind == ExecutionTargetKind.Emulator ? "Adb" : "Win32";
        var controllerName = iface?.FindControllerName(desiredType);

        if (target.Kind == ExecutionTargetKind.Emulator && target.EmulatorInstance is not null)
        {
            var instance = target.EmulatorInstance;
            if (string.IsNullOrWhiteSpace(instance.AdbAddress) || string.Equals(instance.AdbAddress, "未知", StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"模拟器「{instance.BrandName} #{instance.Index}」没有有效的 ADB 地址，无法运行 {manifest.Name}。");
            }

            var adbPath = EmulatorManagerService.ResolveAdbPath(instance);
            var session = JsonKeyPatchSession.Apply(
                piConfigPath,
                (root, set) =>
                {
                    set(["controller", "type"], JsonValue.Create("Adb"));
                    if (!string.IsNullOrWhiteSpace(controllerName))
                        set(["controller", "name"], JsonValue.Create(controllerName));

                    set(["adb", "address"], JsonValue.Create(instance.AdbAddress));
                    if (!string.IsNullOrWhiteSpace(adbPath))
                        set(["adb", "adb_path"], JsonValue.Create(adbPath));
                });

            logs?.LogInfo(
                manifest.Id,
                $"已为 MaaFramework 项目配置模拟器目标（控制器: {controllerName ?? "Adb"}，ADB: {instance.AdbAddress}）。",
                LogSource);

            return Task.FromResult(new PreparedScriptRun(
                manifest,
                finalArgs,
                cleanup: () =>
                {
                    session?.Dispose();
                    logs?.LogInfo(manifest.Id, "已还原 MaaFramework 临时运行配置。", LogSource);
                }));
        }

        // Desktop (Win32) target
        if (!string.IsNullOrWhiteSpace(controllerName))
        {
            var session = JsonKeyPatchSession.Apply(
                piConfigPath,
                (root, set) =>
                {
                    set(["controller", "type"], JsonValue.Create("Win32"));
                    set(["controller", "name"], JsonValue.Create(controllerName));
                });

            logs?.LogInfo(
                manifest.Id,
                $"已为 MaaFramework 项目配置 PC 桌面目标（控制器: {controllerName}）。",
                LogSource);

            return Task.FromResult(new PreparedScriptRun(
                manifest,
                finalArgs,
                cleanup: () =>
                {
                    session?.Dispose();
                    logs?.LogInfo(manifest.Id, "已还原 MaaFramework 临时运行配置。", LogSource);
                }));
        }

        return Task.FromResult(new PreparedScriptRun(manifest, finalArgs));
    }
}

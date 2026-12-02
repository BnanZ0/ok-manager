using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ScriptManager.Core.Models;

namespace ScriptManager.Core.Services.RunAdapters;

/// <summary>
/// Run adapter for MaaAssistantArknights (MAA).
/// Mirrors AUTO-MAS's dual-config injection for both <c>config/gui.json</c> and <c>config/gui.new.json</c>:
/// injects the target emulator's ADB address, enables <c>RunDirectly</c>, disables MAA's own emulator
/// auto-launch, and sets <c>PostActions = 8</c> (exit MAA after completion), then restores the touched
/// keys when the run finishes so manual GUI launches remain unaffected.
/// </summary>
public sealed class MaaRunAdapter : IScriptRunAdapter
{
    private const string LogSource = "MAA 适配";
    private const int PostActionExitSoftware = 8;

    public ScriptAppAdapter AdapterKind => ScriptAppAdapter.Maa;

    public Task<PreparedScriptRun> PrepareAsync(
        ScriptManifest manifest,
        string installDirectory,
        ExecutionTarget target,
        string? argumentsOverride,
        bool isQueueRun,
        LogHubService? logs = null,
        CancellationToken cancellationToken = default)
    {
        // Manual "启动" opens MAA's GUI untouched so the user can configure tasks and settings.
        if (!isQueueRun || target.Kind != ExecutionTargetKind.Emulator || target.EmulatorInstance is null)
        {
            return Task.FromResult(new PreparedScriptRun(manifest, argumentsOverride));
        }

        var instance = target.EmulatorInstance;
        var adbAddress = instance.AdbAddress;
        if (string.IsNullOrWhiteSpace(adbAddress) || string.Equals(adbAddress, "未知", StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"模拟器「{instance.BrandName} #{instance.Index}」没有有效的 ADB 地址，无法运行 MAA。");
        }

        var configDir = Path.Combine(installDirectory, "config");
        var guiJsonPath = Path.Combine(configDir, "gui.json");
        var guiNewJsonPath = Path.Combine(configDir, "gui.new.json");

        var hasGuiJson = File.Exists(guiJsonPath);
        var hasGuiNewJson = File.Exists(guiNewJsonPath);
        var activeConfigName = ResolveActiveConfigurationName(guiJsonPath, guiNewJsonPath);

        var sessions = new List<IDisposable>();
        try
        {
            if (hasGuiJson || !hasGuiNewJson)
            {
                var session = JsonKeyPatchSession.Apply(
                    guiJsonPath,
                    (root, set) =>
                    {
                        if (!hasGuiJson)
                        {
                            set(["Global", "Current"], JsonValue.Create(activeConfigName));
                        }

                        set(["Configurations", activeConfigName, "Connect.Address"], JsonValue.Create(adbAddress));
                        set(["Configurations", activeConfigName, "Start.RunDirectly"], JsonValue.Create("True"));
                        set(["Configurations", activeConfigName, "Start.OpenEmulatorAfterLaunch"], JsonValue.Create("False"));
                        set(["Configurations", activeConfigName, "Start.StartGame"], JsonValue.Create("True"));
                        set(["Configurations", activeConfigName, "MainFunction.PostActions"], JsonValue.Create(PostActionExitSoftware.ToString()));
                        set(["Global", "Announcement.DoNotShowAnnouncement"], JsonValue.Create("True"));
                        set(["Global", "VersionUpdate.doNotShowUpdate"], JsonValue.Create("True"));
                    },
                    createIfMissing: !hasGuiNewJson);

                if (session is not null)
                    sessions.Add(session);
            }

            if (hasGuiNewJson)
            {
                var session = JsonKeyPatchSession.Apply(
                    guiNewJsonPath,
                    (root, set) =>
                    {
                        set(["Configurations", activeConfigName, "Gui", "ConnectSettings", "Address"], JsonValue.Create(adbAddress));
                        set(["Configurations", activeConfigName, "Gui", "StartUpSettings", "RunDirectly"], JsonValue.Create(true));
                        set(["Configurations", activeConfigName, "Gui", "StartUpSettings", "StartEmulator"], JsonValue.Create(false));
                        set(["Configurations", activeConfigName, "Gui", "RuntimeSettings", "StartGame"], JsonValue.Create(true));
                        set(["Configurations", activeConfigName, "Gui", "PostActions"], JsonValue.Create(PostActionExitSoftware));
                        set(["AnnouncementInfo", "DoNotShow"], JsonValue.Create(true));
                        set(["Update", "DoNotShowUpdate"], JsonValue.Create(true));
                    });

                if (session is not null)
                    sessions.Add(session);
            }
        }
        catch
        {
            foreach (var s in sessions) s.Dispose();
            throw;
        }

        logs?.LogInfo(
            manifest.Id,
            $"已为 MAA 注入模拟器连接配置（方案: {activeConfigName}，ADB: {adbAddress}，完成后自动退出）。",
            LogSource);

        return Task.FromResult(new PreparedScriptRun(
            manifest,
            argumentsOverride,
            cleanup: () =>
            {
                foreach (var s in sessions)
                    s.Dispose();
                logs?.LogInfo(manifest.Id, "已还原 MAA 临时运行配置。", LogSource);
            }));
    }

    internal static string ResolveActiveConfigurationName(string guiJsonPath, string guiNewJsonPath)
    {
        // Prefer gui.new.json's "Current" if present, then gui.json's "Global.Current", else "Default".
        if (File.Exists(guiNewJsonPath))
        {
            try
            {
                var root = JsonNode.Parse(File.ReadAllText(guiNewJsonPath, Encoding.UTF8)) as JsonObject;
                var current = root?["Current"]?.GetValue<string>();
                if (!string.IsNullOrWhiteSpace(current))
                    return current;
            }
            catch
            {
                // Fall back to gui.json / Default.
            }
        }

        if (File.Exists(guiJsonPath))
        {
            try
            {
                var root = JsonNode.Parse(File.ReadAllText(guiJsonPath, Encoding.UTF8)) as JsonObject;
                var current = root?["Global"]?["Current"]?.GetValue<string>();
                if (!string.IsNullOrWhiteSpace(current))
                    return current;
            }
            catch
            {
                // Fall back to Default.
            }
        }

        return "Default";
    }
}

using ScriptManager.Core.Services;

namespace ScriptManager.Tests;

public sealed class OkScriptTaskTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "ScriptManagerTests_" + Guid.NewGuid().ToString("N"));

    private const string Config = """
        config = {
            "debug": False,
            "gui_icon": "icons/icon.png",  # [not a task]
            "onetime_tasks": [  # 用户点击触发的任务
                ["src.tasks.LauncherTask", "LauncherTask"],
                ["src.tasks.DailyTask", "DailyTask"],
                # ["src.tasks.ShopSpecialTask", "ShopSpecialTask"],
                ['src.tasks.FishingTask', 'FishingTask'],
                ["ok", "DiagnosisTask"],
            ],
            "trigger_tasks": [
                ["src.tasks.AutoCombatTask", "AutoCombatTask"],
            ],
        }
        """;

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot)) Directory.Delete(_tempRoot, recursive: true);
    }

    [Fact]
    public void Parse_SkipsCommentedEntriesAndStopsAtListEnd()
    {
        var tasks = OkScriptTaskService.ParseOnetimeTasks(Config);

        Assert.Equal(new[] { "LauncherTask", "DailyTask", "FishingTask", "DiagnosisTask" }, tasks.Select(t => t.ClassName));
        Assert.Equal(new[] { 1, 2, 3, 4 }, tasks.Select(t => t.Index));
        Assert.Equal("ok", tasks[3].Module);
    }

    [Fact]
    public void Parse_NoOnetimeTasks_ReturnsEmpty()
    {
        Assert.Empty(OkScriptTaskService.ParseOnetimeTasks("config = {'debug': True}"));
    }

    [Fact]
    public void TaskArguments_RunTaskHeadlessAndExit()
    {
        var task = new OkScriptTask(2, "src.tasks.DailyTask", "DailyTask");
        Assert.Equal("-t 2 -e -h", OkScriptTaskService.AppendTaskArguments("", task));
        Assert.Equal("-X utf8 -u \"main.py\" -t 2 -e -h", OkScriptTaskService.AppendTaskArguments("-X utf8 -u \"main.py\"", task));
    }

    [Fact]
    public void LoadTasks_FindsGitCloneAndPyAppifyLayouts()
    {
        var clone = Path.Combine(_tempRoot, "clone");
        Directory.CreateDirectory(Path.Combine(clone, "src"));
        File.WriteAllText(Path.Combine(clone, "src", "config.py"), Config);
        Assert.Equal(4, OkScriptTaskService.LoadTasks(clone).Count);

        var package = Path.Combine(_tempRoot, "package");
        var app = Path.Combine(package, "data", "apps", "ok-ww");
        Directory.CreateDirectory(Path.Combine(app, "working", "src"));
        File.WriteAllText(Path.Combine(app, "app.json"), "{}");
        File.WriteAllText(Path.Combine(app, "working", "src", "config.py"), Config);
        Assert.Equal("LauncherTask", OkScriptTaskService.LoadTasks(package)[0].ClassName);

        Assert.Empty(OkScriptTaskService.LoadTasks(Path.Combine(_tempRoot, "missing")));
    }
}

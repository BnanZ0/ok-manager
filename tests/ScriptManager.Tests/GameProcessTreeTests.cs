using System.Diagnostics;
using ScriptManager.Core.Services;
using ScriptManager.Win32;

namespace ScriptManager.Tests;

public class GameProcessTreeTests
{
    private const string GameRoot = @"D:\Games\Wuthering Waves\Wuthering Waves Game";

    private static JobProcessInfo P(int id, int parent, string? path) => new(id, parent, path);

    [Fact]
    public void Finds_game_its_launcher_and_their_children()
    {
        var processes = new[]
        {
            P(10, 1, $@"{GameRoot}\Wuthering Waves.exe"),
            P(11, 10, $@"{GameRoot}\Client\Binaries\Win64\Client-Win64-Shipping.exe"),
            P(12, 10, $@"{GameRoot}\Client\Binaries\Win64\ThirdParty\KRWebClient.exe"),
        };

        var game = GameProcessTree.Find(processes, "Client-Win64-Shipping.exe");

        Assert.Equal(new[] { 10, 11, 12 }, game.Order());
    }

    [Fact]
    public void Script_that_started_the_game_is_not_part_of_it()
    {
        var processes = new[]
        {
            P(5, 1, @"E:\projects\ok-wuthering-waves\.venv\Scripts\python.exe"),
            P(6, 5, @"E:\Python312\python.exe"),
            P(10, 6, $@"{GameRoot}\Wuthering Waves.exe"),
            P(11, 10, $@"{GameRoot}\Client\Binaries\Win64\Client-Win64-Shipping.exe"),
        };

        var game = GameProcessTree.Find(processes, "Client-Win64-Shipping");

        Assert.Equal(new[] { 10, 11 }, game.Order());
    }

    [Fact]
    public void Game_started_directly_by_the_script()
    {
        var processes = new[]
        {
            P(5, 1, @"E:\ok-manager\installed\m7a\March7th Assistant.exe"),
            P(7, 5, @"D:\Star Rail\Game\StarRail.exe"),
        };

        Assert.Equal(new[] { 7 }, GameProcessTree.Find(processes, "StarRail.exe").Order());
    }

    [Fact]
    public void No_game_name_or_no_game_process_finds_nothing()
    {
        var processes = new[] { P(5, 1, @"C:\a\script.exe"), P(6, 5, null) };

        Assert.Empty(GameProcessTree.Find(processes, null));
        Assert.Empty(GameProcessTree.Find(processes, "Client-Win64-Shipping.exe"));
    }

    [Fact]
    public void Released_job_leaves_processes_running_when_closed()
    {
        using var process = Process.Start(new ProcessStartInfo("cmd.exe", "/c ping -n 30 127.0.0.1 >nul")
        {
            UseShellExecute = false,
            CreateNoWindow = true
        })!;
        try
        {
            var job = new JobObject();
            job.AssignProcess(process);
            job.KeepProcessesOnClose();
            job.Dispose();

            Assert.False(process.WaitForExit(500));
        }
        finally
        {
            process.Kill(entireProcessTree: true);
        }
    }

    [Fact]
    public void Job_lists_processes_with_parent_and_path()
    {
        using var job = new JobObject();
        using var process = Process.Start(new ProcessStartInfo("cmd.exe", "/c ping -n 30 127.0.0.1 >nul")
        {
            UseShellExecute = false,
            CreateNoWindow = true
        })!;
        try
        {
            job.AssignProcess(process);
            var self = job.GetProcesses().Single(p => p.Id == process.Id);
            Assert.Equal(Environment.ProcessId, self.ParentId);
            Assert.EndsWith("cmd.exe", self.ExecutablePath, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            job.Terminate();
        }
    }
}

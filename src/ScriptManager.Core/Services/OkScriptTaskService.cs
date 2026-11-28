using System.Text.RegularExpressions;

namespace ScriptManager.Core.Services;

/// <summary>A one-time task listed in an ok-script project's <c>config.py</c>.</summary>
/// <param name="Index">1-based position in <c>onetime_tasks</c>, the value ok-script's <c>-t</c> expects.</param>
public sealed record OkScriptTask(int Index, string Module, string ClassName)
{
    public override string ToString() => ClassName;
}

/// <summary>
/// Reads the <c>onetime_tasks</c> of an ok-script project (<c>src/config.py</c>) so a queue item can
/// pick one, and builds the command line that runs it: <c>-t &lt;index&gt; -e -h</c>
/// (run that task, exit when it is done, headless console mode instead of the Qt window).
/// </summary>
public static partial class OkScriptTaskService
{
    /// <summary>Arguments added to the launch arguments to run <paramref name="task"/> in console mode.</summary>
    public static string BuildTaskArguments(OkScriptTask task) => $"-t {task.Index} -e -h";

    public static string AppendTaskArguments(string? baseArguments, OkScriptTask task)
    {
        var extra = BuildTaskArguments(task);
        return string.IsNullOrWhiteSpace(baseArguments) ? extra : $"{baseArguments.TrimEnd()} {extra}";
    }

    /// <summary>
    /// config.py of the project installed in <paramref name="installDirectory"/>: a git clone has it at
    /// <c>src/config.py</c>, a pyappify package under <c>data/apps/&lt;name&gt;/working/src/config.py</c>.
    /// </summary>
    public static string? FindConfigFile(string installDirectory)
    {
        if (string.IsNullOrWhiteSpace(installDirectory) || !Directory.Exists(installDirectory))
            return null;

        var direct = Path.Combine(installDirectory, "src", "config.py");
        if (File.Exists(direct))
            return direct;

        var app = PyAppifyUpdateService.FindApp(installDirectory);
        if (app is not null)
        {
            var packaged = Path.Combine(app.WorkingDir, "src", "config.py");
            if (File.Exists(packaged))
                return packaged;
        }

        return null;
    }

    /// <summary>One-time tasks of the project in <paramref name="installDirectory"/>; empty when it is not an ok-script project.</summary>
    public static IReadOnlyList<OkScriptTask> LoadTasks(string installDirectory)
    {
        var config = FindConfigFile(installDirectory);
        if (config is null)
            return Array.Empty<OkScriptTask>();

        try
        {
            return ParseOnetimeTasks(File.ReadAllText(config));
        }
        catch (IOException)
        {
            return Array.Empty<OkScriptTask>();
        }
        catch (UnauthorizedAccessException)
        {
            return Array.Empty<OkScriptTask>();
        }
    }

    /// <summary>
    /// Parses the <c>"onetime_tasks": [ ["module", "Class"], ... ]</c> entry of config.py.
    /// Commented-out entries are skipped, so indices match the list ok-script builds.
    /// </summary>
    public static IReadOnlyList<OkScriptTask> ParseOnetimeTasks(string configText)
    {
        var start = OnetimeTasksKey().Match(configText);
        if (!start.Success)
            return Array.Empty<OkScriptTask>();

        var body = ExtractBracketed(configText, start.Index + start.Length - 1);
        if (body is null)
            return Array.Empty<OkScriptTask>();

        var tasks = new List<OkScriptTask>();
        foreach (Match m in TaskEntry().Matches(StripComments(body)))
        {
            tasks.Add(new OkScriptTask(tasks.Count + 1, m.Groups["module"].Value, m.Groups["cls"].Value));
        }
        return tasks;
    }

    /// <summary>Text between the '[' at <paramref name="openIndex"/> and its matching ']', or null.</summary>
    private static string? ExtractBracketed(string text, int openIndex)
    {
        var depth = 0;
        char? quote = null;
        for (var i = openIndex; i < text.Length; i++)
        {
            var c = text[i];
            if (quote is not null)
            {
                if (c == '\\') i++;
                else if (c == quote) quote = null;
                continue;
            }

            switch (c)
            {
                case '"' or '\'':
                    quote = c;
                    break;
                case '#':
                    while (i < text.Length && text[i] != '\n') i++;
                    break;
                case '[':
                    depth++;
                    break;
                case ']':
                    if (--depth == 0)
                        return text.Substring(openIndex + 1, i - openIndex - 1);
                    break;
            }
        }
        return null;
    }

    /// <summary>Removes <c>#</c> comments that are not inside a string literal.</summary>
    private static string StripComments(string text)
    {
        var lines = text.Split('\n');
        for (var l = 0; l < lines.Length; l++)
        {
            var line = lines[l];
            char? quote = null;
            for (var i = 0; i < line.Length; i++)
            {
                var c = line[i];
                if (quote is not null)
                {
                    if (c == '\\') i++;
                    else if (c == quote) quote = null;
                }
                else if (c is '"' or '\'') quote = c;
                else if (c == '#')
                {
                    lines[l] = line[..i];
                    break;
                }
            }
        }
        return string.Join('\n', lines);
    }

    [GeneratedRegex(@"[""']onetime_tasks[""']\s*:\s*\[")]
    private static partial Regex OnetimeTasksKey();

    [GeneratedRegex(@"[\[(]\s*[""'](?<module>[^""']+)[""']\s*,\s*[""'](?<cls>[^""']+)[""']")]
    private static partial Regex TaskEntry();
}

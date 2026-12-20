using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace CcxShell.Core;

/// <summary>
/// The handoff note as the session's own agent writes it, the way /compact sums a session up
/// (docs/HANDOFF.md, H1b). The agent runs hidden on a copy of the session that is never
/// saved, so the session itself gets no extra turn and no new row shows in the sidebar.
/// When it fails, is at its limit or takes too long, Clayo writes the note itself (HandoffNote).
/// </summary>
public static class HandoffSummary
{
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(90);

    // One line and no double quotes: Windows PowerShell hands either to a program wrongly.
    public const string Prompt =
        "Another agent will continue this session and sees nothing of it but your answer. "
        + "Write that agent a summary in markdown with these parts: "
        + "1. What I asked for, in my own words where they matter. "
        + "2. Every message of mine, in order, a line each. "
        + "3. Files and code: each file read or changed, why it matters and what changed. "
        + "4. Errors, and how each was fixed. "
        + "5. What is still to do. "
        + "6. What you were doing when this stopped, in detail. "
        + "7. The next step, only if it follows from my last message. "
        + "This request is not part of the session, so leave it out. "
        + "Do not use any tools and do not change anything.";

    /// <summary>Not in the project, so git has nothing to pick up. Notes are kept 30 days.</summary>
    public static readonly string Dir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Clayo", "handoffs");

    public static readonly TimeSpan KeepFor = TimeSpan.FromDays(30);

    /// <summary>Writes the note into the folder and returns its path.</summary>
    public static string Save(string note, string dir, DateTime at)
    {
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, $"{at:yyyy-MM-dd_HHmmss}_{Guid.NewGuid().ToString("N")[..6]}.md");
        File.WriteAllText(file, note);
        return file;
    }

    public static void Prune(string dir, DateTime before)
    {
        if (!Directory.Exists(dir)) return;
        foreach (var file in Directory.EnumerateFiles(dir, "*.md"))
        {
            try { if (File.GetLastWriteTimeUtc(file) < before) File.Delete(file); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>
    /// The note for a handoff: the agent's summary when it can write one, else Clayo's own.
    /// Takes up to the limit, so never on the UI thread.
    /// </summary>
    public static string Note(AgentKind agent, string exe, string sessionId, string transcript, string folder,
        DateTime at, TimeSpan? limit = null)
    {
        var git = GitInfo.Describe(folder);
        var file = Path.Combine(Path.GetTempPath(), $"clayo-summary-{Guid.NewGuid():N}.md");
        return Run(Command(agent, exe, sessionId, file), folder, file, limit ?? Limit) is { } summary
            ? HandoffNote.Around(summary, agent, sessionId, folder, git, at)
            : HandoffNote.Build(transcript, agent, sessionId, folder, git, at);
    }

    /// <summary>
    /// A PowerShell command line. Claude prints its answer; Codex prints its progress too, so
    /// its answer is taken from the file -o writes.
    /// </summary>
    public static string Command(AgentKind agent, string exe, string sessionId, string file) => agent == AgentKind.Claude
        ? $"& {AgentHelper.Quote(exe)} -p --resume {AgentHelper.Quote(sessionId)} --fork-session --no-session-persistence {AgentHelper.Quote(Prompt)}"
        : $"& {AgentHelper.Quote(exe)} exec fork {AgentHelper.Quote(sessionId)} --ephemeral --skip-git-repo-check -o {AgentHelper.Quote(file)} {AgentHelper.Quote(Prompt)}";

    /// <summary>What the command wrote to the file, or else printed. Null when it failed, said nothing or ran past the limit.</summary>
    public static string? Run(string command, string folder, string file, TimeSpan limit)
    {
        var psi = new ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            WorkingDirectory = folder,
            ArgumentList = { "-NoProfile", "-ExecutionPolicy", "Bypass", "-Command", command }
        };

        try
        {
            using var p = Process.Start(psi)!;
            // Closed at once: codex exec waits for the end of its input before it starts.
            p.StandardInput.Close();
            // Drain both, or a full pipe keeps the agent from ever exiting.
            var stdout = p.StandardOutput.ReadToEndAsync();
            _ = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(limit))
            {
                try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                return null;
            }
            if (p.ExitCode != 0) return null;
            var text = File.Exists(file) ? File.ReadAllText(file) : stdout.Result;
            return text.Trim() is { Length: > 0 } summary ? summary : null;
        }
        catch (Exception e) when (e is Win32Exception or IOException or UnauthorizedAccessException) { return null; }
        finally
        {
            try { File.Delete(file); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}

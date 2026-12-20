using System.IO;

namespace CcxShell.Core;

public enum LaunchMode
{
    /// <summary>Fresh session in the folder.</summary>
    New,

    /// <summary>Continue an existing session. Never open the same id twice — transcripts interleave.</summary>
    Resume,

    /// <summary>Copy the conversation and diverge. The original is untouched.</summary>
    Fork
}

public sealed record LaunchPlan(
    string ShellCommandLine,
    string WorkingDirectory,
    string AgentCommand,
    string? ExpectedSessionId,
    AgentKind Agent);

public static class SessionLauncher
{
    /// <summary>
    /// We spawn a shell and type the claude command into it, rather than spawning claude
    /// directly. When claude exits you land on a prompt instead of the pane dying.
    /// </summary>
    private static string ResolveShell()
    {
        return FindOnPath("pwsh.exe") is { } pwsh
            ? $"\"{pwsh}\" -NoLogo"
            : "powershell.exe -NoLogo";
    }

    /// <summary>
    /// Claude Code marks its child processes with session-scoped variables. Panes inherit
    /// our environment (ConPty passes a null environment block), so if clayo was itself
    /// started from inside a Claude Code session those markers reach the claude we spawn.
    /// CLAUDE_CODE_CHILD_SESSION alone switches transcript saving off, which leaves the new
    /// session invisible to both the sidebar and --resume.
    ///
    /// ponytail: clearing them in our own process is the whole fix. Windows hands a child a
    /// copy of the current block, so there is no environment block to marshal. Configuration
    /// variables (ANTHROPIC_*, CLAUDE_EFFORT) are deliberately left alone.
    /// </summary>
    public static void ScrubInheritedSession()
    {
        foreach (var name in new[]
                 {
                     "CLAUDECODE",
                     "CLAUDE_CODE_CHILD_SESSION",
                     "CLAUDE_CODE_ENTRYPOINT",
                     "CLAUDE_CODE_SESSION_ID",
                     "CLAUDE_CODE_MESSAGING_SOCKET",
                     "CLAUDE_CODE_MESSAGING_TOKEN",
                     "CLAUDE_PID"
                 })
        {
            Environment.SetEnvironmentVariable(name, null);
        }
    }

    public static LaunchPlan Plan(IAgent agent, LaunchMode mode, string workingDirectory, string? sessionId = null)
    {
        if (mode != LaunchMode.New && string.IsNullOrWhiteSpace(sessionId))
            throw new ArgumentException($"{mode} needs a session id.", nameof(sessionId));

        // Allocate the id up front when the agent lets us, rather than letting it pick one.
        // Without it a brand-new pane has nothing to key on until its transcript appears on
        // disk, so it cannot be renamed, tracked, or told apart from another new pane. For a
        // fork it is the whole trick: we can draw the branch in the sidebar immediately
        // instead of scraping stdout for the new id.
        var newId = agent.KnowsIdUpfront && mode != LaunchMode.Resume ? Guid.NewGuid().ToString() : null;

        var command = mode switch
        {
            LaunchMode.New => agent.NewCommand(newId),
            LaunchMode.Resume => agent.ResumeCommand(sessionId!),
            LaunchMode.Fork => agent.ForkCommand(sessionId!, newId),
            _ => throw new ArgumentOutOfRangeException(nameof(mode))
        };

        // Resume allocates nothing — the id already exists, and it is the one the pane
        // has to be keyed on, or the sidebar row for it never learns it is open.
        return new LaunchPlan(ResolveShell(), workingDirectory, command,
            mode == LaunchMode.Resume ? sessionId : newId, agent.Kind);
    }

    /// <summary>
    /// A new session of this agent that starts by reading the note of a session of the other
    /// one (docs/HANDOFF.md). --add-dir lets it read the note's folder without asking, and --
    /// ends the options, since Claude's --add-dir takes every word after it as a folder.
    /// </summary>
    public static LaunchPlan Handoff(IAgent to, string workingDirectory, string noteFile, AgentKind from)
    {
        var plan = Plan(to, LaunchMode.New, workingDirectory);
        return plan with
        {
            AgentCommand = $"{plan.AgentCommand} --add-dir {AgentHelper.Quote(Path.GetDirectoryName(noteFile)!)}"
                           + $" -- {AgentHelper.Quote(HandoffPrompt(noteFile, from))}"
        };
    }

    // One line and no double quotes: Windows PowerShell hands either to a program wrongly.
    public static string HandoffPrompt(string noteFile, AgentKind from) =>
        $"This continues a session started in {SetupScreen.Name(from)}. Read {noteFile}: it has the goal, "
        + "the conversation so far, the files changed and where the work stopped. Then tell me in two or "
        + "three lines where things stand, and wait for me before changing anything.";

    /// <summary>The first PATH folder holding exe. AgentDetector passes its own PATH.</summary>
    internal static string? FindOnPath(string exe, string? path = null)
    {
        path ??= Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(path)) return null;

        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(dir.Trim('"'), exe);
                if (File.Exists(candidate)) return candidate;
            }
            catch (ArgumentException) { /* malformed PATH entry */ }
        }

        return null;
    }
}

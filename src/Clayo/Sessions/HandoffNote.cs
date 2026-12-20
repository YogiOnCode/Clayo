using System.IO;
using System.Text;
using System.Text.Json;

namespace CcxShell.Core;

/// <summary>
/// What another agent needs to pick a session up: the goal, what was said, what was done,
/// where it stopped (docs/HANDOFF.md, H1a). Written from the transcript with no model, so the
/// same transcript always gives the same note and nothing is sent anywhere.
///
/// Both transcript formats are undocumented and change, so a line this does not know is
/// skipped, never an error. Thinking, reasoning and tool output are left out, apart from the
/// end of the last command that failed.
/// </summary>
public sealed class HandoffNote
{
    /// <summary>About 10K tokens. Past it, the oldest of the conversation goes first.</summary>
    public const int MaxChars = 40_000;

    private const int MessageChars = 2_000;
    private const int FailTailLines = 40;

    private enum Kind { You, Agent, Did }

    private sealed class Entry(Kind kind, string text)
    {
        public Kind Kind = kind;
        public string Text = text;
    }

    private readonly string _folder;
    private readonly List<Entry> _entries = [];
    private readonly List<string> _files = [];
    // Claude's tool calls by id, so a failed result finds the line it belongs to.
    private readonly Dictionary<string, (Entry Entry, string? Command)> _calls = [];
    private List<string>? _plan;
    private (string Command, string Tail)? _failed;

    private HandoffNote(string folder) =>
        _folder = Path.GetFullPath(folder).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;

    /// <param name="git">The folder's branch and changes as text (GitInfo.Describe), or null outside a repo.</param>
    /// <param name="at">When the note is written, local time.</param>
    public static string Build(string transcript, AgentKind agent, string sessionId, string folder, string? git, DateTime at)
    {
        var note = new HandoffNote(folder);
        try
        {
            using var stream = new FileStream(transcript, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            while (reader.ReadLine() is { } line)
            {
                using var json = SessionStore.TryParse(line);
                if (json is null) continue;
                if (agent == AgentKind.Codex) note.Codex(json.RootElement);
                else note.Claude(json.RootElement);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }

        return note.Write(SetupScreen.Name(agent), sessionId, folder, git, at);
    }

    // ------------------------------------------------------------------ reading

    private void Claude(JsonElement el)
    {
        // Claude's own lines, a subagent's, and the summary a /compact left: none is yours.
        if (Flag(el, "isMeta") || Flag(el, "isSidechain") || Flag(el, "isCompactSummary")) return;
        bool user = SessionStore.GetString(el, "type") == "user";
        if (!user && SessionStore.GetString(el, "type") != "assistant") return;
        if (!el.TryGetProperty("message", out var msg) || msg.ValueKind != JsonValueKind.Object
            || !msg.TryGetProperty("content", out var content)) return;

        if (content.ValueKind == JsonValueKind.String)
        {
            if (user) Say(Kind.You, SessionStore.Clean(content.GetString() ?? ""));
            return;
        }
        if (content.ValueKind != JsonValueKind.Array) return;

        foreach (var block in content.EnumerateArray())
            switch (SessionStore.GetString(block, "type"))
            {
                case "text" when user:
                    Say(Kind.You, SessionStore.Clean(SessionStore.GetString(block, "text") ?? ""));
                    break;
                case "text":
                    Say(Kind.Agent, SessionStore.GetString(block, "text"));
                    break;
                case "tool_use" when !user:
                    ClaudeTool(block);
                    break;
                case "tool_result" when Flag(block, "is_error")
                                        && SessionStore.GetString(block, "tool_use_id") is { } id
                                        && _calls.TryGetValue(id, out var call):
                    call.Entry.Text += " (failed)";
                    if (call.Command is not null && block.TryGetProperty("content", out var output))
                        _failed = (call.Command, Tail(Texts(output)));
                    break;
            }
    }

    private void ClaudeTool(JsonElement block)
    {
        if (SessionStore.GetString(block, "name") is not { } name) return;
        block.TryGetProperty("input", out var input);
        string? command = null;
        Entry? entry;
        switch (name)
        {
            case "Bash" or "PowerShell" when SessionStore.GetString(input, "command") is { } c:
                entry = Did($"ran: {SessionStore.Shorten(command = c, 200)}");
                break;
            case "Edit" or "Write" or "MultiEdit" or "NotebookEdit"
                when (SessionStore.GetString(input, "file_path") ?? SessionStore.GetString(input, "notebook_path")) is { } path:
                entry = Edited(path);
                break;
            case "Read" when SessionStore.GetString(input, "file_path") is { } path:
                entry = Did($"read: {Relative(path)}");
                break;
            case "TodoWrite":
                Plan(input, "todos", "content");
                return;
            default:
                entry = Did($"used: {name}");
                break;
        }
        if (SessionStore.GetString(block, "id") is { } id) _calls[id] = (entry, command);
    }

    private void Codex(JsonElement el)
    {
        if (!el.TryGetProperty("payload", out var p) || p.ValueKind != JsonValueKind.Object) return;
        var type = SessionStore.GetString(p, "type");

        switch (SessionStore.GetString(el, "type"))
        {
            case "response_item" when type == "message" && p.TryGetProperty("content", out var content):
                // Codex sends its own context as user messages wrapped in tags; Clean drops those.
                if (SessionStore.GetString(p, "role") == "user") Say(Kind.You, SessionStore.Clean(Texts(content)));
                else if (SessionStore.GetString(p, "role") == "assistant") Say(Kind.Agent, Texts(content));
                break;

            case "response_item" when type == "function_call" && SessionStore.GetString(p, "name") == "update_plan"
                                      && SessionStore.GetString(p, "arguments") is { } arguments:
                using (var args = SessionStore.TryParse(arguments))
                    if (args is not null) Plan(args.RootElement, "plan", "step");
                break;

            case "event_msg" when type == "item_completed" && p.TryGetProperty("item", out var item)
                                  && item.ValueKind == JsonValueKind.Object:
                CodexItem(item);
                break;
        }
    }

    /// <summary>What Codex reports once a command or a patch has run, whichever tool ran it.</summary>
    private void CodexItem(JsonElement item)
    {
        switch (SessionStore.GetString(item, "type"))
        {
            case "CommandExecution":
                var command = item.TryGetProperty("parsed_cmd", out var parsed) && parsed.ValueKind == JsonValueKind.Array
                              && parsed.GetArrayLength() > 0 && SessionStore.GetString(parsed[0], "cmd") is { } cmd
                    ? cmd
                    : item.TryGetProperty("command", out var argv) && argv.ValueKind == JsonValueKind.Array
                        ? string.Join(' ', argv.EnumerateArray().Select(a => a.ToString()))
                        : "";
                if (command.Length == 0) break;
                int exit = item.TryGetProperty("exit_code", out var code) && code.TryGetInt32(out var n) ? n : 0;
                Did($"ran: {SessionStore.Shorten(command, 200)}{(exit != 0 ? $" (exit {exit})" : "")}");
                if (exit != 0) _failed = (command, Tail(SessionStore.GetString(item, "aggregated_output") ?? ""));
                break;

            case "FileChange" when item.TryGetProperty("changes", out var changes) && changes.ValueKind == JsonValueKind.Object:
                foreach (var change in changes.EnumerateObject()) Edited(change.Name);
                break;
        }
    }

    /// <summary>Claude's todos and Codex's plan are the same list under different names. The last one wins.</summary>
    private void Plan(JsonElement input, string list, string text)
    {
        if (input.ValueKind != JsonValueKind.Object || !input.TryGetProperty(list, out var steps)
            || steps.ValueKind != JsonValueKind.Array) return;
        _plan = [];
        foreach (var step in steps.EnumerateArray())
            if (SessionStore.GetString(step, text) is { } what)
                _plan.Add(SessionStore.GetString(step, "status") switch
                {
                    "completed" => $"- [x] {what}",
                    "in_progress" => $"- [ ] {what} (in progress)",
                    _ => $"- [ ] {what}"
                });
    }

    private void Say(Kind kind, string? text)
    {
        if (text?.Trim() is { Length: > 0 } said) _entries.Add(new Entry(kind, said));
    }

    private Entry Did(string what)
    {
        var entry = new Entry(Kind.Did, what);
        _entries.Add(entry);
        return entry;
    }

    private Entry Edited(string path)
    {
        var file = Relative(path);
        if (!_files.Contains(file, StringComparer.OrdinalIgnoreCase)) _files.Add(file);
        return Did($"edited: {file}");
    }

    /// <summary>Inside the session's folder a path is shown from there; anywhere else, in full.</summary>
    private string Relative(string path)
    {
        try
        {
            var full = Path.GetFullPath(Path.Combine(_folder, path));
            if (full.StartsWith(_folder, StringComparison.OrdinalIgnoreCase)) return full[_folder.Length..].Replace('\\', '/');
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { }
        return path;
    }

    private static bool Flag(JsonElement el, string name) =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    /// <summary>Content is a plain string or a list of blocks; the text of either.</summary>
    private static string Texts(JsonElement content)
    {
        if (content.ValueKind == JsonValueKind.String) return content.GetString() ?? "";
        if (content.ValueKind != JsonValueKind.Array) return "";
        return string.Join("\n", content.EnumerateArray()
            .Select(b => SessionStore.GetString(b, "text"))
            .Where(t => !string.IsNullOrWhiteSpace(t)));
    }

    private static string Tail(string output)
    {
        var lines = output.ReplaceLineEndings("\n").TrimEnd().Split('\n');
        return string.Join("\n", lines.Skip(Math.Max(0, lines.Length - FailTailLines)));
    }

    // ------------------------------------------------------------------ writing

    /// <summary>The note when the session's own agent wrote the summary (HandoffSummary): where, its summary, git now.</summary>
    public static string Around(string summary, AgentKind agent, string sessionId, string folder, string? git, DateTime at) =>
        Where(SetupScreen.Name(agent), sessionId, folder, at)
        + $"## The session, summed up by {SetupScreen.Name(agent)}\n\n{summary.ReplaceLineEndings("\n").Trim()}\n\n"
        + Now(git).TrimEnd() + "\n";

    private static string Where(string agent, string sessionId, string folder, DateTime at) =>
        $"# Handoff: a session started in {agent}\n\n"
        + $"- Folder: {folder}\n- Session: {sessionId} ({agent})\n- Written: {at:yyyy-MM-dd HH:mm}\n\n";

    private static string Now(string? git) =>
        "## Now\n\n" + (git is { Length: > 0 } ? $"```\n{git.TrimEnd()}\n```" : "Not a git repository.") + "\n\n";

    private string Write(string agent, string sessionId, string folder, string? git, DateTime at)
    {
        // The goal and the last reply are kept in full in parts of their own, so they are
        // what stays when a long session's conversation is cut.
        int first = _entries.FindIndex(e => e.Kind == Kind.You);
        string goal = first >= 0 ? _entries[first].Text : "";
        if (first >= 0) _entries.RemoveAt(first);
        string stopped = _entries.FindLast(e => e.Kind == Kind.Agent)?.Text ?? "";
        if (_entries.Count > 0 && _entries[^1].Kind == Kind.Agent) _entries.RemoveAt(_entries.Count - 1);

        var head = new StringBuilder(Where(agent, sessionId, folder, at));
        head.Append("## The goal\n\n").Append(goal.Length > 0 ? goal : "(no message of yours in this session)").Append("\n\n");

        var tail = new StringBuilder();
        if (_failed is { } failed)
            tail.Append($"## The last command that failed\n\n```\n{failed.Command}\n\n{failed.Tail}\n```\n\n");
        if (_files.Count > 0)
            tail.Append("## Files changed\n\n").Append(string.Join("\n", _files.Select(f => $"- {f}"))).Append("\n\n");
        if (_plan is { Count: > 0 })
            tail.Append("## The plan\n\n").Append(string.Join("\n", _plan)).Append("\n\n");
        tail.Append(Now(git));
        tail.Append("## Where it stopped\n\n").Append(stopped.Length > 0 ? stopped : $"({agent} had not replied yet)").Append('\n');

        var said = _entries.Select(e => e.Kind switch
        {
            Kind.You => $"**You:** {Cut(e.Text)}\n\n",
            Kind.Agent => $"**{agent}:** {Cut(e.Text)}\n\n",
            _ => $"- {e.Text}\n"
        }).ToList();

        // D4: the oldest of the conversation goes first.
        int room = MaxChars - head.Length - tail.Length, used = said.Sum(s => s.Length), cut = 0;
        while (used > room && cut < said.Count) used -= said[cut++].Length;

        var note = new StringBuilder().Append(head).Append("## The conversation\n\n");
        if (cut > 0) note.Append($"… {cut} earlier messages and steps left out …\n\n");
        for (int i = cut; i < said.Count; i++)
        {
            note.Append(said[i]);
            // A blank line closes a run of steps before the next message.
            if (_entries[i].Kind == Kind.Did && (i + 1 == said.Count || _entries[i + 1].Kind != Kind.Did)) note.Append('\n');
        }
        return note.Append(tail).ToString();
    }

    private static string Cut(string text) =>
        text.Length <= MessageChars ? text : text[..MessageChars].TrimEnd() + " …";
}

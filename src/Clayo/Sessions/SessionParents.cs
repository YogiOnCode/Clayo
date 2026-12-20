using System.IO;
using System.Text.Json;

namespace CcxShell.Core;

/// <summary>
/// Which session each branch came from, keyed by the child's id.
///
/// This has to be stored because it cannot be recovered: `--fork-session` copies the parent's
/// messages into the child and rewrites `sessionId` on every copied line, so a forked
/// transcript holds no reference to its origin. Nothing on disk knows the two are related.
/// A link is therefore only ever written at the moment we fork, which means branches made
/// outside Clayo, or before this existed, read as ordinary top-level sessions.
///
/// A link is a branch (a real copy, the same agent) or a handoff (a new session in the other
/// agent that was given a note of this one, docs/HANDOFF.md). A file from before handoffs
/// holds the parent's id alone, and reads as branches.
///
/// Same home as the names file: %LOCALAPPDATA%\Clayo, never ~/.claude/projects.
/// </summary>
public sealed class SessionParents
{
    private readonly string _path;
    private sealed record Link(string Parent, string Kind);

    private const string Branch = "branch", Handoff = "handoff";

    private readonly Dictionary<string, Link> _parents = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="path">For the checks; the app's own file when null.</param>
    public SessionParents(string? path = null)
    {
        _path = path ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Clayo", "parents.json");
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        Load();
    }

    public string? Get(string sessionId) =>
        _parents.TryGetValue(sessionId, out var p) && p.Parent.Length > 0 ? p.Parent : null;

    /// <summary>True when the session was handed over from its parent, not branched from it.</summary>
    public bool IsHandoff(string sessionId) =>
        _parents.TryGetValue(sessionId, out var p) && p.Kind == Handoff;

    public void Set(string childId, string parentId, bool handoff = false)
    {
        if (string.IsNullOrWhiteSpace(childId) || string.IsNullOrWhiteSpace(parentId)) return;

        // A session cannot branch from itself, and allowing it would put a cycle in the
        // chain walk that draws the indents.
        if (childId.Equals(parentId, StringComparison.OrdinalIgnoreCase)) return;

        _parents[childId] = new Link(parentId, handoff ? Handoff : Branch);
        Save();
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(_path)) return;
            var json = File.ReadAllText(_path);
            // Read and written by hand: the checks run with the serializer's reflection off.
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return;
            foreach (var link in doc.RootElement.EnumerateObject())
                if (link.Value.ValueKind == JsonValueKind.String)
                    _parents[link.Name] = new Link(link.Value.GetString()!, Branch);
                else if (SessionStore.GetString(link.Value, "parent") is { } parent)
                    _parents[link.Name] = new Link(parent, SessionStore.GetString(link.Value, "kind") ?? Branch);
        }
        catch (IOException) { }
        catch (JsonException) { /* corrupt file — start clean rather than refuse to launch */ }
        catch (UnauthorizedAccessException) { }
    }

    private void Save()
    {
        try
        {
            // Write beside the target then swap, so a crash mid-write cannot leave a
            // truncated file that loses every link.
            var tmp = _path + ".tmp";
            using (var stream = File.Create(tmp))
            using (var w = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
            {
                w.WriteStartObject();
                foreach (var (child, link) in _parents)
                {
                    w.WriteStartObject(child);
                    w.WriteString("parent", link.Parent);
                    w.WriteString("kind", link.Kind);
                    w.WriteEndObject();
                }
                w.WriteEndObject();
            }
            File.Move(tmp, _path, overwrite: true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

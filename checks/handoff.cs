#:property TargetFramework=net10.0-windows
#:project ../src/Clayo/CcxShell.csproj
using CcxShell.Core;

// The handoff note (docs/HANDOFF.md, H1a): what another agent is given to carry a session on.
// The transcripts are small hand-written fixtures, never a real session.
int fail = 0;
void Check<T>(string name, T got, T want)
{
    var ok = EqualityComparer<T>.Default.Equals(got, want);
    if (!ok) fail++;
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name}{(ok ? "" : $"  got={got} want={want}")}");
}

var fixtures = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "checks", "fixtures");
if (!Directory.Exists(fixtures)) fixtures = Path.Combine(Environment.CurrentDirectory, "fixtures");
string Fixture(string name) => Path.Combine(fixtures, name);
string Lf(string s) => s.ReplaceLineEndings("\n");

var at = new DateTime(2026, 12, 20, 14, 5, 0);
const string git = "branch: feature/retry\n M src/app.ts\n?? docs/RETRY.md\n src/app.ts | 9 ++++++---";

// A session that reads a file, edits it, fails a test, is told more, and writes a doc.
foreach (var (agent, name) in new[] { (AgentKind.Claude, "claude"), (AgentKind.Codex, "codex") })
{
    var note = HandoffNote.Build(Fixture($"handoff-{name}.jsonl"), agent, $"id-{name}", @"C:\proj", git, at);
    // CLAYO_WRITE_EXPECTED=1 stores what it wrote, to read through and commit.
    if (Environment.GetEnvironmentVariable("CLAYO_WRITE_EXPECTED") == "1") File.WriteAllText(Fixture($"handoff-{name}.md"), note);
    Check($"{name}: the note is the stored one", note, Lf(File.ReadAllText(Fixture($"handoff-{name}.md"))));
    Check($"{name}: no thinking, tool output or context of the agent's own",
        new[] { "SECRET", "TOOL-OUTPUT", "DEVELOPER-TEXT", "environment_context", "COMPACT-SUMMARY", "subagent", "DUPLICATE" }.Any(note.Contains), false);
    Check($"{name}: the failed command's last 40 lines, and no more",
        note.Contains("line 60") && note.Contains("line 21\n") && !note.Contains("line 20\n"), true);
}

var dir = Directory.CreateTempSubdirectory("clayo-handoff").FullName;
try
{
    // A long session: the goal and the last reply stay, the oldest of the middle goes.
    string Line(string role, string text) =>
        $"{{\"type\":\"{role}\",\"message\":{{\"role\":\"{role}\",\"content\":[{{\"type\":\"text\",\"text\":\"{text}\"}}]}}}}";
    var lines = new List<string> { Line("user", "FIRST the goal") };
    for (int i = 1; i <= 60; i++)
    {
        lines.Add(Line("assistant", $"reply {i} " + new string('a', 3000)));
        lines.Add(Line("user", $"prompt {i}"));
    }
    lines.Add(Line("assistant", "LAST where it stopped"));
    var file = Path.Combine(dir, "long.jsonl");
    File.WriteAllLines(file, lines);

    var note = HandoffNote.Build(file, AgentKind.Claude, "id-long", dir, null, at);
    Check("long: within the limit", note.Length <= HandoffNote.MaxChars + 200, true);
    Check("long: the goal and the last reply are there", note.Contains("FIRST the goal") && note.Contains("LAST where it stopped"), true);
    Check("long: the newest stays, the oldest goes, and it says so",
        note.Contains("prompt 60") && !note.Contains("prompt 1\n") && note.Contains("earlier messages and steps left out"), true);
    Check("long: a reply is cut to 2,000 characters", note.Contains(new string('a', 2001)), false);
    Check("no git repo: it says so", note.Contains("Not a git repository."), true);

    Check("a transcript that is gone: still a note", HandoffNote.Build(Path.Combine(dir, "none.jsonl"), AgentKind.Codex, "id", dir, null, at).Contains("## The goal"), true);
}
finally { Directory.Delete(dir, recursive: true); }

Console.WriteLine(fail == 0 ? "\nall checks passed" : $"\n{fail} FAILED");
return fail;

#:property TargetFramework=net10.0-windows
#:project ../src/Clayo/CcxShell.csproj
using CcxShell.Core;

// The commands a pane types, for new / resume / fork. Nothing is run; the relay settings
// path is fixed so the real one in %LOCALAPPDATA%\Clayo is never rewritten from here.
var claude = new ClaudeAgent(() => @"C:\Users\O'Neil\.local\bin\claude.exe", new NoSessions(), () => @"C:\s\relay.json");
var bare = new ClaudeAgent(() => "claude", new NoSessions(), () => null);
var picksOwnId = new PicksOwnId();

int fail = 0;
void Check<T>(string name, T got, T want)
{
    var ok = EqualityComparer<T>.Default.Equals(got, want);
    if (!ok) fail++;
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name}  got={got} want={want}");
}

const string exe = "& 'C:\\Users\\O''Neil\\.local\\bin\\claude.exe'";
const string relay = " --settings 'C:\\s\\relay.json'";

var plan = SessionLauncher.Plan(claude, LaunchMode.New, @"C:\work");
Check("new: picks an id", Guid.TryParse(plan.ExpectedSessionId, out _), true);
Check("new: passes it to claude", plan.AgentCommand, $"{exe} --session-id '{plan.ExpectedSessionId}'{relay}");
Check("new: in the folder", plan.WorkingDirectory, @"C:\work");
Check("new: a fresh id each time", SessionLauncher.Plan(claude, LaunchMode.New, @"C:\work").ExpectedSessionId != plan.ExpectedSessionId, true);

plan = SessionLauncher.Plan(claude, LaunchMode.Resume, @"C:\work", "abc");
Check("resume: keyed on the existing id", plan.ExpectedSessionId, "abc");
Check("resume: command", plan.AgentCommand, $"{exe} --resume 'abc'{relay}");

plan = SessionLauncher.Plan(claude, LaunchMode.Fork, @"C:\work", "abc");
Check("fork: a new id for the child", Guid.TryParse(plan.ExpectedSessionId, out _), true);
Check("fork: command", plan.AgentCommand, $"{exe} --resume 'abc' --fork-session --session-id '{plan.ExpectedSessionId}'{relay}");

Check("no relay settings: no --settings", SessionLauncher.Plan(bare, LaunchMode.Resume, @"C:\work", "abc").AgentCommand, "& 'claude' --resume 'abc'");
Check("an id is quoted, so a crafted transcript types no command",
    SessionLauncher.Plan(bare, LaunchMode.Resume, @"C:\work", "x'; calc; '").AgentCommand, "& 'claude' --resume 'x''; calc; '''");
Check("typographic quotes are doubled, as PowerShell reads them as quotes",
    AgentHelper.Quote(@"C:\Users\O’Brien‘‚‛"), @"'C:\Users\O’’Brien‘‘‚‚‛‛'");

// An agent that picks its own ids (Codex): Clayo expects none, and never the parent's.
Check("own ids, new: none expected", SessionLauncher.Plan(picksOwnId, LaunchMode.New, @"C:\work").ExpectedSessionId, null);
Check("own ids, new: no id passed", picksOwnId.LastNewId, null);
Check("own ids, fork: not the parent's id", SessionLauncher.Plan(picksOwnId, LaunchMode.Fork, @"C:\work", "abc").ExpectedSessionId, null);
Check("own ids, resume: the existing id", SessionLauncher.Plan(picksOwnId, LaunchMode.Resume, @"C:\work", "abc").ExpectedSessionId, "abc");

// Codex: the full path, no id of ours, the pane's shell already in the folder.
var codex = new CodexAgent(() => @"C:\Users\O'Neil\AppData\Roaming\npm\codex.cmd", new NoSessions());
const string cx = "& 'C:\\Users\\O''Neil\\AppData\\Roaming\\npm\\codex.cmd'";
plan = SessionLauncher.Plan(codex, LaunchMode.New, @"C:\work");
Check("codex new: command", plan.AgentCommand, cx);
Check("codex new: no id yet", plan.ExpectedSessionId, null);
Check("codex new: says whose pane", plan.Agent, AgentKind.Codex);
Check("codex resume: command", SessionLauncher.Plan(codex, LaunchMode.Resume, @"C:\work", "abc").AgentCommand, $"{cx} resume 'abc'");
plan = SessionLauncher.Plan(codex, LaunchMode.Fork, @"C:\work", "abc");
Check("codex fork: command", plan.AgentCommand, $"{cx} fork 'abc'");
Check("codex fork: no id yet", plan.ExpectedSessionId, null);
Check("claude: says whose pane", SessionLauncher.Plan(claude, LaunchMode.New, @"C:\work").Agent, AgentKind.Claude);

// A handoff: a new session of the other agent that starts by reading the note.
const string note = @"C:\Users\O'Neil\AppData\Local\Clayo\handoffs\n.md";
var said = AgentHelper.Quote(SessionLauncher.HandoffPrompt(note, AgentKind.Claude));
plan = SessionLauncher.Handoff(codex, @"C:\work", note, AgentKind.Claude);
Check("claude to codex: command", plan.AgentCommand, $@"{cx} --add-dir 'C:\Users\O''Neil\AppData\Local\Clayo\handoffs' -- {said}");
Check("claude to codex: no id yet, in the same folder", (plan.ExpectedSessionId, plan.WorkingDirectory, plan.Agent), (null, @"C:\work", AgentKind.Codex));
plan = SessionLauncher.Handoff(claude, @"C:\work", note, AgentKind.Codex);
Check("codex to claude: command, the prompt after -- so --add-dir does not take it",
    plan.AgentCommand, $@"{exe} --session-id '{plan.ExpectedSessionId}'{relay} --add-dir 'C:\Users\O''Neil\AppData\Local\Clayo\handoffs' -- {AgentHelper.Quote(SessionLauncher.HandoffPrompt(note, AgentKind.Codex))}");
Check("the prompt says where it came from and names the note",
    SessionLauncher.HandoffPrompt(note, AgentKind.Codex).StartsWith($"This continues a session started in Codex. Read {note}:"), true);
Check("  and survives Windows PowerShell: one line, no double quotes", said.Contains('"') || said.Contains('\n'), false);

// parents.json: which session each branch or handoff came from.
var parentsDir = Directory.CreateTempSubdirectory("clayo-parents").FullName;
try
{
    var parentsFile = Path.Combine(parentsDir, "parents.json");
    File.WriteAllText(parentsFile, "{ \"child-1\": \"parent-1\" }");
    var parents = new SessionParents(parentsFile);
    Check("a file from before handoffs: its links are branches", (parents.Get("child-1"), parents.IsHandoff("child-1")), ("parent-1", false));
    parents.Set("child-2", "parent-1", handoff: true);
    parents.Set("child-3", "child-2");
    parents = new SessionParents(parentsFile);
    Check("a handoff is kept as one", (parents.Get("child-2"), parents.IsHandoff("child-2")), ("parent-1", true));
    Check("a branch beside it stays a branch", (parents.Get("child-3"), parents.IsHandoff("child-3")), ("child-2", false));
    Check("the old link is still there", parents.Get("child-1"), "parent-1");
    Check("a session nobody linked: none", (parents.Get("child-9"), parents.IsHandoff("child-9")), ((string?)null, false));
}
finally { Directory.Delete(parentsDir, recursive: true); }

bool threw;
try { SessionLauncher.Plan(claude, LaunchMode.Fork, @"C:\work"); threw = false; }
catch (ArgumentException) { threw = true; }
Check("fork without a parent is refused", threw, true);

Console.WriteLine(fail == 0 ? "\nall checks passed" : $"\n{fail} FAILED");
return fail;

sealed class NoSessions : ISessionSource
{
    public event Action? Changed { add { } remove { } }
    public bool RootExists => false;
    public IReadOnlyList<SessionInfo> Scan() => [];
    public void StartWatching() { }
    public void StopWatching() { }
}

sealed class PicksOwnId : IAgent
{
    public string? LastNewId = "unset";
    public AgentKind Kind => AgentKind.Codex;
    public bool KnowsIdUpfront => false;
    public ISessionSource Sessions { get; } = new NoSessions();
    public string NewCommand(string? newId) { LastNewId = newId; return "new"; }
    public string ResumeCommand(string id) => $"resume {id}";
    public string ForkCommand(string parentId, string? newId) => $"fork {parentId}";
}

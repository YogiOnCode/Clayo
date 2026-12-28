#:property TargetFramework=net10.0-windows
#:project ../src/Clayo/CcxShell.csproj
using CcxShell.Core;

// Never the real settings file: a throwaway folder, removed at the end.
var dir = Path.Combine(Path.GetTempPath(), "clayo-check-settings-" + Guid.NewGuid().ToString("N"));
var path = Path.Combine(dir, "settings.json");

int fail = 0;
void Check<T>(string name, T got, T want)
{
    var ok = EqualityComparer<T>.Default.Equals(got, want);
    if (!ok) fail++;
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name}  got={got} want={want}");
}

var defaults = new ClayoSettings();
try
{
    Check("no file is the defaults", ClayoSettings.Load(path), defaults);
    Check("every field shows by default", defaults with { }, new ClayoSettings(true, true, true, true, true, true, true, true));

    var changed = defaults with { StatusHeader = false, StatusEffort = false, StatusSevenDay = false };
    changed.Save(path);
    Check("saved settings load back", ClayoSettings.Load(path), changed);
    Check("no temp file left behind", Directory.GetFiles(dir).Length, 1);

    File.WriteAllText(path, """{"statusHeader":false,"someLaterSetting":{"x":1}}""");
    Check("unknown keys are ignored", ClayoSettings.Load(path), defaults with { StatusHeader = false });

    File.WriteAllText(path, """{"statusModel":false}""");
    Check("missing keys fall back to defaults", ClayoSettings.Load(path), defaults with { StatusModel = false });

    File.WriteAllText(path, """{"statusModel":"no","statusBranch":false}""");
    Check("a key of the wrong type falls back, the others still count",
        ClayoSettings.Load(path), defaults with { StatusBranch = false });

    // Screenshot picker (docs/SCREENSHOT.md D1): the hotkey on, the automatic offer off.
    Check("screenshot hotkey is on by default", defaults.ScreenshotHotkey, true);
    Check("offering every screenshot is off by default", defaults.ScreenshotOffer, false);
    var shots = defaults with { ScreenshotHotkey = false, ScreenshotOffer = true };
    shots.Save(path);
    Check("screenshot settings load back", ClayoSettings.Load(path), shots);

    // Voice (src/Clayo/Voice): off until you turn it on, its hotkey ready for when you do.
    Check("voice is off by default", defaults.Voice, false);
    Check("its hotkey is on by default", defaults.VoiceHotkey, true);
    var voice = defaults with { Voice = true, VoiceHotkey = false };
    voice.Save(path);
    Check("voice settings load back", ClayoSettings.Load(path), voice);

    // Update checks (docs/VERSION.md D3): on by default, off kept.
    // The page theme (docs/PAGES.md, D21): one of the shipped ones, else the default.
    File.WriteAllText(path, """{"pageTheme":"swiss"}""");
    Check("a page theme is kept", ClayoSettings.Load(path).PageThemeId, "swiss");
    (defaults with { PageThemeId = "aurora" }).Save(path);
    Check("  and loads back", ClayoSettings.Load(path).PageThemeId, "aurora");
    File.WriteAllText(path, """{"pageTheme":"../x"}""");
    Check("a name that is not a theme is the default", ClayoSettings.Load(path).PageThemeId, PageTheme.Default);

    // The Pages view's filters and sort (docs/PAGES.md, P5).
    var pagesView = defaults with { PagesSort = PageSort.Name, PagesProject = @"C:\a\web", PagesAgent = "Codex", PagesSlides = true };
    pagesView.Save(path);
    Check("the Pages view's filters load back", ClayoSettings.Load(path), pagesView);
    File.WriteAllText(path, """{"pagesAgent":"gpt","pagesSort":"2"}""");
    Check("  an agent that isn't one is any, a sort that isn't one newest",
        (ClayoSettings.Load(path).PagesAgent, ClayoSettings.Load(path).PagesSort), ((string?)null, PageSort.Newest));

    Check("update checks are on by default", defaults.UpdateCheck, true);
    File.WriteAllText(path, """{"statusHeader":false}""");
    Check("no updateCheck key is on", ClayoSettings.Load(path).UpdateCheck, true);
    File.WriteAllText(path, """{"updateCheck":false}""");
    Check("updateCheck off is kept", ClayoSettings.Load(path), defaults with { UpdateCheck = false });
    (defaults with { UpdateCheck = false }).Save(path);
    Check("updateCheck off loads back", ClayoSettings.Load(path).UpdateCheck, false);

    // Reserve (step 6): off by default, one of the offered thresholds, else off.
    Check("reserve is off by default", defaults.ReserveAt, 0);
    Check("the offer of another agent near a limit is on by default", defaults.OfferOtherAgent, true);
    var noOffer = defaults with { OfferOtherAgent = false };
    noOffer.Save(path);
    Check("  and switched off loads back", ClayoSettings.Load(path), noOffer);
    var reserve = defaults with { ReserveAt = 80, ReserveSevenDay = false };
    reserve.Save(path);
    Check("a reserve loads back", ClayoSettings.Load(path), reserve);
    File.WriteAllText(path, """{"reserveAt":55}""");
    Check("a threshold not offered is off", ClayoSettings.Load(path).ReserveAt, 0);
    File.WriteAllText(path, """{"reserveAt":"90"}""");
    Check("a threshold of the wrong type is off", ClayoSettings.Load(path).ReserveAt, 0);

    // Theme: Numbers by default (D1), saved by name, anything unknown is Numbers.
    Check("numbers by default", defaults.Theme, StatusTheme.Numbers);
    var rings = defaults with { Theme = StatusTheme.Rings };
    rings.Save(path);
    Check("a theme loads back", ClayoSettings.Load(path).Theme, StatusTheme.Rings);
    Check("saved by its name", File.ReadAllText(path).Contains("\"theme\": \"rings\""), true);
    File.WriteAllText(path, """{"theme":"voxel"}""");
    Check("a theme not offered is numbers", ClayoSettings.Load(path).Theme, StatusTheme.Numbers);
    File.WriteAllText(path, """{"theme":"2"}""");
    Check("a number is not a theme", ClayoSettings.Load(path).Theme, StatusTheme.Numbers);

    // Setup (docs/SETUP.md): not done, both agents in use and Claude for New session by default;
    // paths only when Locate… picked one.
    Check("setup not done by default", defaults.SetupDone, false);
    Check("both agents in use by default", defaults.UseClaude && defaults.UseCodex, true);
    Check("claude starts new sessions by default", defaults.DefaultAgent, NewSessionAgent.Claude);
    var setup = defaults with
    {
        SetupDone = true, UseCodex = false, DefaultAgent = NewSessionAgent.Ask,
        ClaudePath = @"C:\tools\claude.exe", CodexPath = null
    };
    setup.Save(path);
    Check("setup choices load back", ClayoSettings.Load(path), setup);
    Check("no path saved is no key", File.ReadAllText(path).Contains("codexPath"), false);
    Check("new session: claude by default", defaults.NewSessionKind, AgentKind.Claude);
    Check("new session: codex when chosen", (defaults with { DefaultAgent = NewSessionAgent.Codex }).NewSessionKind, AgentKind.Codex);
    Check("new session: ask each time", (defaults with { DefaultAgent = NewSessionAgent.Ask }).NewSessionKind, null);
    Check("new session: never asks with one agent in use", setup.NewSessionKind, AgentKind.Claude);
    Check("new session: never an agent not in use", (defaults with { UseClaude = false }).NewSessionKind, AgentKind.Codex);
    Check("an agent saved by its name", File.ReadAllText(path).Contains("\"defaultAgent\": \"ask\""), true);
    File.WriteAllText(path, """{"defaultAgent":"gemini","claudePath":"","codexPath":3}""");
    Check("an agent not offered is claude", ClayoSettings.Load(path).DefaultAgent, NewSessionAgent.Claude);
    Check("an empty path is none", ClayoSettings.Load(path).ClaudePath, null);
    Check("a path of the wrong type is none", ClayoSettings.Load(path).CodexPath, null);
    var withStatus = setup with { StatusHeader = false };
    withStatus.Save(path);
    Check("a status option saved later keeps the setup choices", ClayoSettings.Load(path), withStatus);

    File.WriteAllText(path, """{"statusModel":fal""");
    Check("a half-written file is the defaults", ClayoSettings.Load(path), defaults);
    File.WriteAllText(path, "[true]");
    Check("not an object is the defaults", ClayoSettings.Load(path), defaults);
    File.WriteAllText(path, "");
    Check("an empty file is the defaults", ClayoSettings.Load(path), defaults);

    // Held open without sharing, the way another program might: saving must not throw.
    using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
    {
        changed.Save(path);
        Check("a file that cannot be read is the defaults", ClayoSettings.Load(path), defaults);
    }
}
finally
{
    if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
}

Console.WriteLine(fail == 0 ? "\nall checks passed" : $"\n{fail} FAILED");
return fail;

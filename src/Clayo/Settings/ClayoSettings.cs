using System.IO;
using System.Text.Json;

namespace CcxShell.Core;

/// <summary>How the status strip and footer draw their numbers.</summary>
public enum StatusTheme { Numbers, Bars, Rings, Chips }

/// <summary>Which agent New session starts when both are in use (the setup window).</summary>
public enum NewSessionAgent { Claude, Codex, Ask }

/// <summary>
/// What you chose in Settings, kept in %LOCALAPPDATA%\Clayo\settings.json. Start at login is
/// not here: it lives in the Run key (LoginStartup). The rest is what the setup window chose;
/// until SetupDone, setup shows before the window. Voice is dictation
/// (src/Clayo/Voice): off until you turn it on, as it needs a model downloaded once.
/// VoiceLanguage is the Compact model's; null is Windows' own.
/// </summary>
public sealed record ClayoSettings(
    bool StatusHeader = true,
    bool StatusFooter = true,
    bool StatusModel = true,
    bool StatusBranch = true,
    bool StatusContext = true,
    bool StatusEffort = true,
    bool StatusFiveHour = true,
    bool StatusSevenDay = true,
    int ReserveAt = 0,
    bool ReserveFiveHour = true,
    bool ReserveSevenDay = true,
    StatusTheme Theme = StatusTheme.Numbers,
    bool SetupDone = false,
    bool UseClaude = true,
    bool UseCodex = true,
    NewSessionAgent DefaultAgent = NewSessionAgent.Claude,
    string? ClaudePath = null,
    string? CodexPath = null,
    bool ScreenshotHotkey = true,
    bool ScreenshotOffer = false,
    bool UpdateCheck = true,
    string AskGroupsOn = "",
    string AskOff = "",
    bool AlsoForCodex = false,
    string PageThemeId = PageTheme.Default,
    PageSort PagesSort = PageSort.Newest,
    string? PagesProject = null,
    string? PagesAgent = null,
    bool PagesSlides = false,
    bool PagesShared = false,
    bool Voice = false,
    bool VoiceHotkey = true,
    VoiceModelKind VoiceModel = VoiceModelKind.Accurate,
    string? VoiceLanguage = null,
    bool OfferOtherAgent = true)
{
    /// <summary>
    /// Ask before: AskGroupsOn lists the groups you
    /// turned on and AskOff the rules you unticked, comma separated, so a group added later
    /// arrives off and a rule added later arrives ticked. A string keeps the record comparable.
    /// </summary>
    public bool IsGroupOff(string id) => !AskGroupsOn.Split(',').Contains(id);

    public bool IsAskOff(string id) => AskOff.Split(',').Contains(id);

    /// <summary>The reserve thresholds Settings offers, in percent. 0 is off.</summary>
    public static readonly int[] ReserveSteps = [0, 70, 80, 90];

    /// <summary>Who starts a New session; null asks. Never an agent whose Use is off, so one in use never asks.</summary>
    public AgentKind? NewSessionKind =>
        !UseCodex ? AgentKind.Claude
        : !UseClaude ? AgentKind.Codex
        : DefaultAgent switch
        {
            NewSessionAgent.Codex => AgentKind.Codex,
            NewSessionAgent.Ask => null,
            _ => AgentKind.Claude
        };

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Clayo", "settings.json");

    /// <summary>
    /// Key by key, so one odd value costs only that setting. A missing, unreadable or broken
    /// file is the defaults: settings are never a reason for Clayo not to start.
    /// </summary>
    public static ClayoSettings Load(string path)
    {
        var d = new ClayoSettings();
        JsonElement root;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            root = doc.RootElement.Clone();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return d; }
        if (root.ValueKind != JsonValueKind.Object) return d;

        bool B(string name, bool fallback) =>
            root.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False
                ? v.GetBoolean()
                : fallback;

        string? S(string name) =>
            root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } text
                ? text
                : null;

        // A list of ids, kept as a sorted comma string; anything that isn't a plain id is skipped.
        string L(string name, string fallback) =>
            root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array
                ? string.Join(",", v.EnumerateArray()
                    .Where(x => x.ValueKind == JsonValueKind.String && x.GetString() is { Length: > 0 } id && !id.Contains(','))
                    .Select(x => x.GetString()!).Distinct().Order())
                : fallback;

        // By name only: Enum.TryParse would also take "2".
        T E<T>(string name, T fallback) where T : struct, Enum =>
            S(name) is { } text && Enum.GetNames<T>().FirstOrDefault(n => n.Equals(text, StringComparison.OrdinalIgnoreCase)) is { } found
                ? Enum.Parse<T>(found)
                : fallback;

        return new ClayoSettings(
            B("statusHeader", d.StatusHeader),
            B("statusFooter", d.StatusFooter),
            B("statusModel", d.StatusModel),
            B("statusBranch", d.StatusBranch),
            B("statusContext", d.StatusContext),
            B("statusEffort", d.StatusEffort),
            B("statusFiveHour", d.StatusFiveHour),
            B("statusSevenDay", d.StatusSevenDay),
            root.TryGetProperty("reserveAt", out var r) && r.ValueKind == JsonValueKind.Number
                && r.TryGetInt32(out var at) && ReserveSteps.Contains(at) ? at : d.ReserveAt,
            B("reserveFiveHour", d.ReserveFiveHour),
            B("reserveSevenDay", d.ReserveSevenDay),
            E("theme", d.Theme),
            B("setupDone", d.SetupDone),
            B("useClaude", d.UseClaude),
            B("useCodex", d.UseCodex),
            E("defaultAgent", d.DefaultAgent),
            S("claudePath"),
            S("codexPath"),
            B("screenshotHotkey", d.ScreenshotHotkey),
            B("screenshotOffer", d.ScreenshotOffer),
            B("updateCheck", d.UpdateCheck),
            L("askGroupsOn", d.AskGroupsOn),
            L("askOff", d.AskOff),
            B("alsoForCodex", d.AlsoForCodex),
            S("pageTheme") is { } theme && PageTheme.All.Any(t => t.Id == theme) ? theme : d.PageThemeId,
            E("pagesSort", d.PagesSort),
            S("pagesProject"),
            S("pagesAgent") is { } agent && Enum.GetNames<AgentKind>().Contains(agent) ? agent : null,
            B("pagesSlides", d.PagesSlides),
            B("pagesShared", d.PagesShared),
            B("voice", d.Voice),
            B("voiceHotkey", d.VoiceHotkey),
            E("voiceModel", d.VoiceModel),
            S("voiceLanguage"),
            B("offerOtherAgent", d.OfferOtherAgent));
    }

    /// <summary>Written beside the file then swapped in, so a crash mid-write loses nothing. Best effort.</summary>
    public void Save(string path)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var tmp = path + ".tmp";
            using (var file = File.Create(tmp))
            using (var w = new Utf8JsonWriter(file, new JsonWriterOptions { Indented = true }))
            {
                // By hand, the same keys Load reads, rather than through reflection.
                w.WriteStartObject();
                w.WriteBoolean("statusHeader", StatusHeader);
                w.WriteBoolean("statusFooter", StatusFooter);
                w.WriteBoolean("statusModel", StatusModel);
                w.WriteBoolean("statusBranch", StatusBranch);
                w.WriteBoolean("statusContext", StatusContext);
                w.WriteBoolean("statusEffort", StatusEffort);
                w.WriteBoolean("statusFiveHour", StatusFiveHour);
                w.WriteBoolean("statusSevenDay", StatusSevenDay);
                w.WriteNumber("reserveAt", ReserveAt);
                w.WriteBoolean("reserveFiveHour", ReserveFiveHour);
                w.WriteBoolean("reserveSevenDay", ReserveSevenDay);
                w.WriteString("theme", Theme.ToString().ToLowerInvariant());
                w.WriteBoolean("setupDone", SetupDone);
                w.WriteBoolean("useClaude", UseClaude);
                w.WriteBoolean("useCodex", UseCodex);
                w.WriteString("defaultAgent", DefaultAgent.ToString().ToLowerInvariant());
                if (ClaudePath is not null) w.WriteString("claudePath", ClaudePath);
                if (CodexPath is not null) w.WriteString("codexPath", CodexPath);
                w.WriteBoolean("screenshotHotkey", ScreenshotHotkey);
                w.WriteBoolean("screenshotOffer", ScreenshotOffer);
                w.WriteBoolean("updateCheck", UpdateCheck);
                w.WriteStartArray("askGroupsOn");
                foreach (var id in AskGroupsOn.Split(',', StringSplitOptions.RemoveEmptyEntries)) w.WriteStringValue(id);
                w.WriteEndArray();
                w.WriteStartArray("askOff");
                foreach (var id in AskOff.Split(',', StringSplitOptions.RemoveEmptyEntries)) w.WriteStringValue(id);
                w.WriteEndArray();
                w.WriteBoolean("alsoForCodex", AlsoForCodex);
                w.WriteString("pageTheme", PageThemeId);
                w.WriteString("pagesSort", PagesSort.ToString().ToLowerInvariant());
                if (PagesProject is not null) w.WriteString("pagesProject", PagesProject);
                if (PagesAgent is not null) w.WriteString("pagesAgent", PagesAgent);
                w.WriteBoolean("pagesSlides", PagesSlides);
                w.WriteBoolean("pagesShared", PagesShared);
                w.WriteBoolean("voice", Voice);
                w.WriteBoolean("voiceHotkey", VoiceHotkey);
                w.WriteString("voiceModel", VoiceModel.ToString().ToLowerInvariant());
                if (VoiceLanguage is not null) w.WriteString("voiceLanguage", VoiceLanguage);
                w.WriteBoolean("offerOtherAgent", OfferOtherAgent);
                w.WriteEndObject();
            }
            File.Move(tmp, path, overwrite: true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

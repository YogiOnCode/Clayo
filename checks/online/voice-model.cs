#:property TargetFramework=net10.0-windows
#:project ../../src/Clayo/CcxShell.csproj
using System.Diagnostics;
using CcxShell.Core;

// Are the speech models still where Settings › Voice downloads them from, and still the bytes
// Clayo expects? The real downloads, hashes checked, into %LOCALAPPDATA%\Clayo\models unless
// they are there, then each model loaded once. Too much network for the checks in checks\ that
// run on every pull request: .github/workflows/voice-model.yml runs it once a week, and whenever
// the source or the hashes change. Compact needs native/tinyasr built first.
int fail = 0;
void Check<T>(string name, T got, T want)
{
    var ok = EqualityComparer<T>.Default.Equals(got, want);
    if (!ok) fail++;
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name}  got={got} want={want}");
}

var english = CompactModel.Language("en");
await Loads(new VoiceChoice(VoiceModel.Accurate));
await Loads(new VoiceChoice(english.Pack, english.Code), async transcriber =>
{
    // TinyASR's process dies under a take: that take says so, the next one works.
    foreach (var process in Process.GetProcessesByName("clayo-tinyasr").Where(p => p.MainModule?.FileName == Path.Combine(AppContext.BaseDirectory, "clayo-tinyasr.exe")))
    {
        process.Kill();
        process.WaitForExit();
    }
    Check("  its process dies: the take says so", await Hear(transcriber), "VoiceModelException: the speech model stopped. Try again");
    Check("  and the next take works", await Hear(transcriber), "");
});

// Every other language's file, without fetching it: Hugging Face names its size and SHA-256.
using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
foreach (var pack in CompactModel.Languages.Select(l => l.Pack).Distinct())
{
    var file = pack.Files[0];
    using var response = await http.SendAsync(new HttpRequestMessage(HttpMethod.Head, pack.Source + file.Name));
    string Header(string name) => response.Headers.TryGetValues(name, out var v) ? v.First().Trim('"') : "";
    Check(file.Name, (Header("X-Linked-Size"), Header("X-Linked-ETag")), (file.Size.ToString(), file.Sha256));
}

Console.WriteLine(fail == 0 ? "\nall checks passed" : $"\n{fail} FAILED");
return fail;

async Task Loads(VoiceChoice model, Func<VoiceTranscriber, Task>? then = null)
{
    var (dir, files) = (model.Pack.Dir, model.Pack.Files);
    Console.WriteLine($"From {model.Pack.Source}");
    var clock = Stopwatch.StartNew();
    string error = "";
    try { await VoiceModel.DownloadAsync(dir, VoiceModel.FromWeb(model.Pack.Source), null, CancellationToken.None, files); }
    catch (VoiceModelException e) { error = e.Message; }
    Check($"{model.Pack.Name}: every file downloads and matches its hash ({clock.Elapsed.TotalSeconds:0} s)", error, "");
    if (error != "") return;

    // A second of silence: the files are a model that loads and runs.
    using var transcriber = new VoiceTranscriber(model);
    Check("  it loads, and hears nothing in silence", await Hear(transcriber), "");
    if (then is not null) await then(transcriber);
}

static async Task<string> Hear(VoiceTranscriber transcriber)
{
    try { return VoiceFlow.Clean(await transcriber.Transcribe(new float[VoiceRecorder.Rate])); }
    catch (Exception e) { return $"{e.GetType().Name}: {e.Message}"; }
}

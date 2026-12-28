#:property TargetFramework=net10.0-windows
#:project ../src/Clayo/CcxShell.csproj
// A file-based app is set up for native AOT, which turns COM off; WebView2 is COM.
#:property PublishAot=false
using CcxShell.Core;
using Microsoft.Web.WebView2.Core;

// clayo-page: what the report says for a given finding, and what the check finds in three small
// pages shown off-screen. The second half needs the WebView2 runtime and is skipped without it.
int fail = 0;
void Check<T>(string name, T got, T want)
{
    var ok = EqualityComparer<T>.Default.Equals(got, want);
    if (!ok) fail++;
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name}  got={got} want={want}");
}

// The report
var clean = PageReport.Format(new PageCheckResult("test-results.html", 48 * 1024, 0, [], [], [], ["a-1280.png", "a-390.png"]));
Check("a clean page: every line ok", clean.Text,
    "test-results.html  48 KB  page\nok   no console errors\nok   no blocked requests\nok   fits at 1280px and 390px\nscreenshots: a-1280.png, a-390.png");
Check("  exit 0", clean.Exit, 0);

var broken = PageReport.Format(new PageCheckResult("b.html", 300, 6,
    ["x is not defined (line 12)"], ["blocked: https://example.com/a.png (img-src)"], ["overflow at 390px: table.table is 612px wide"], []));
Check("a broken deck: a FAIL per finding, ok for none", broken.Text,
    "b.html  1 KB  deck, 6 slides\nFAIL x is not defined (line 12)\nFAIL blocked: https://example.com/a.png (img-src)\nFAIL overflow at 390px: table.table is 612px wide");
Check("  exit 1", broken.Exit, 1);

var many = PageReport.Format(new PageCheckResult("m.html", 2048, 1, [.. Enumerable.Range(1, 8).Select(i => $"error {i}")], [], [], []));
Check("many errors: the first five and a count", many.Text,
    "m.html  2 KB  deck, 1 slide\nFAIL error 1\nFAIL error 2\nFAIL error 3\nFAIL error 4\nFAIL error 5\n     and 3 more like these\nok   no blocked requests\nok   fits at 1280px and 390px");

// The pages, shown for real
try { CoreWebView2Environment.GetAvailableBrowserVersionString(); }
catch (WebView2RuntimeNotFoundException)
{
    Console.WriteLine("SKIP  no WebView2 runtime here: the pages were not shown");
    Console.WriteLine(fail == 0 ? "\nall checks passed" : $"\n{fail} FAILED");
    return fail;
}

var fixtures = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "checks", "fixtures");
if (!Directory.Exists(fixtures)) fixtures = Path.Combine(Environment.CurrentDirectory, "fixtures");
var dir = Directory.CreateTempSubdirectory("clayo-pagecheck").FullName;
try
{
    PageCheckResult Run(string name, string themeCss = "")
    {
        var (result, failure) = PageCheck.Check(Path.Combine(fixtures, name), dir, themeCss);
        Check($"{name}: checked", failure, null);
        return result ?? new PageCheckResult(name, 0, 0, [], [], [], []);
    }

    // The browser's first start on a fresh CI machine can take longer than the 15 s a check gets,
    // so it is started once here, with longer to do it.
    var (_, cold) = PageCheck.OnOwnThread(
        () => PageExport.Run(Path.Combine(fixtures, "page-clean.html"), Path.Combine(dir, "warm-up.png"), PageExportKind.Thumb, themeCss: ""), TimeSpan.FromSeconds(60));
    Check("the browser starts", cold, null);

    var good = Run("page-clean.html");
    Check("a clean page: nothing found", $"{good.Errors.Count} {good.Blocked.Count} {good.Overflow.Count} {good.Slides}", "0 0 0 0");
    Check("  two screenshots, written", good.Shots.Count == 2 && Directory.GetFiles(dir, "page-clean-*.png").All(f => new FileInfo(f).Length > 1000), true);

    var bad = Run("page-broken.html");
    Check("a script error, with the file's own line", bad.Errors.Any(e => e.Contains("notDefined") && e.Contains("(line 11)")), true);
    Check("a blocked request", bad.Blocked.Any(b => b.Contains("https://example.com/chart.png") && b.Contains("img-src")), true);
    Check("overflow at the phone width only", string.Join("|", bad.Overflow), "overflow at 390px: div.card is 620px wide");

    var deck = Run("page-deck.html");
    Check("a deck: its slides counted", deck.Slides, 2);
    Check("  and the slide that is too full named", string.Join("|", deck.Overflow), "slide 2: its content doesn't fit the slide");

    // Themes (P12): every layout of a deck fits and loads nothing it may not, in each of them.
    foreach (var theme in PageTheme.All)
    {
        var css = PageTheme.Css(theme.Id);
        Check($"{theme.Id}: its file is there", css.Length > 0, theme.Id != PageTheme.Default);
        var layouts = Run("page-deck-layouts.html", css);
        Check($"  a deck in it: nothing found", $"{layouts.Errors.Count} {layouts.Blocked.Count} {layouts.Overflow.Count} {layouts.Slides}", "0 0 0 6");
    }

    // Export (P6): a deck one slide per 16:9 PDF page or one PNG per slide, a page on A4 or as one image.
    string[] Export(string name, string to, PageExportKind kind)
    {
        var (files, failure) = PageCheck.OnOwnThread(
            () => PageExport.Run(Path.Combine(fixtures, name), Path.Combine(dir, to), kind, themeCss: ""), TimeSpan.FromSeconds(40));
        Check($"{name} to {to}: exported", failure, null);
        return [.. files ?? []];
    }
    // A PDF's pages and their size in points, read from its text: enough for a count.
    (int Pages, string Box) Pdf(string file)
    {
        var text = System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(file));
        var box = System.Text.RegularExpressions.Regex.Match(text, @"/MediaBox\s*\[\s*0 0 (\d+)[.\d]* (\d+)");
        return (System.Text.RegularExpressions.Regex.Matches(text, @"/Type\s*/Page\b(?!s)").Count, $"{box.Groups[1].Value}x{box.Groups[2].Value}");
    }
    Check("a deck as PDF: a 16:9 page per slide", Pdf(Export("page-deck.html", "deck.pdf", PageExportKind.Pdf)[0]), (2, "960x540"));
    Check("a page as PDF: A4", Pdf(Export("page-clean.html", "clean.pdf", PageExportKind.Pdf)[0]).Box, "594x841");
    var slidePngs = Export("page-deck.html", "deck.png", PageExportKind.Png);
    Check("a deck as PNG: one per slide, in a folder",
        string.Join(",", slidePngs.Select(f => Path.GetRelativePath(dir, f).Replace('\\', '/'))), "deck/slide-01.png,deck/slide-02.png");
    Check("  each one written", slidePngs.All(f => new FileInfo(f).Length > 1000), true);
    Check("  and not the same picture twice", File.ReadAllBytes(slidePngs[0]).SequenceEqual(File.ReadAllBytes(slidePngs[1])), false);
    var pagePng = Export("page-clean.html", "clean.png", PageExportKind.Png);
    Check("a page as PNG: one file", pagePng.Length == 1 && new FileInfo(pagePng[0]).Length > 1000, true);

    // Save a copy (P7): the dashboard template as one file still draws its charts with nothing
    // linked, so it loads nothing and says nothing in the console.
    var assets = Path.Combine(AppContext.BaseDirectory, "Assets", "pages");
    foreach (var template in new[] { "dashboard", "report", "slides" })
    {
        var copy = Path.Combine(dir, $"copy-{template}.html");
        File.WriteAllText(copy, PageBundle.Make(File.ReadAllText(Path.Combine(assets, "templates", template + ".html")),
            PageTheme.Css("swiss"), assets, _ => Task.FromResult<string?>(null)).Result);
        var (copied, why) = PageCheck.Check(copy, dir);
        Check($"a saved copy of {template}: checked", why, null);
        Check($"  no errors, nothing blocked", copied is { Errors.Count: 0, Blocked.Count: 0 }, true);
    }

    // The Pages view's picture (P5): the first screen, 400 px wide, 16:9.
    var thumb = Export("page-deck.html", "thumb.png", PageExportKind.Thumb);
    var png = File.ReadAllBytes(thumb[0]);
    int Be(int at) => png[at] << 24 | png[at + 1] << 16 | png[at + 2] << 8 | png[at + 3];
    Check("a thumbnail: one 400 x 225 PNG", (thumb.Length, Be(16), Be(20)), (1, PageThumbs.Width, 225));
}
finally { Directory.Delete(dir, recursive: true); }

Console.WriteLine(fail == 0 ? "\nall checks passed" : $"\n{fail} FAILED");
return fail;

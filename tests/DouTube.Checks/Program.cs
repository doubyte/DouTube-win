using DouTube.Services;
using System.Text.Json;

var passed = 0;
void Check(string name, bool condition)
{
    if (!condition) throw new InvalidOperationException("FAIL: " + name);
    Console.WriteLine("PASS: " + name);
    passed++;
}

var legacyExtension = JsonSerializer.Deserialize<AdGuardRegistration>("{\"Id\":\"existing\",\"Folder\":\"persistent-folder\"}")!;
Check("Existing extension registrations skip repeated first-run initialization", legacyExtension.FirstRunComplete);
var incompleteExtension = new AdGuardRegistration("new", "persistent-folder", FirstRunComplete: false);
var pendingExtension = JsonSerializer.Deserialize<AdGuardRegistration>(JsonSerializer.Serialize(incompleteExtension))!;
Check("An interrupted first run remains pending after restart", !pendingExtension.FirstRunComplete);
var completeExtension = JsonSerializer.Deserialize<AdGuardRegistration>(JsonSerializer.Serialize(pendingExtension with { FirstRunComplete = true }))!;
Check("A completed first run is persisted without changing extension identity", completeExtension.FirstRunComplete && completeExtension.Id == pendingExtension.Id && completeExtension.Folder == pendingExtension.Folder);

foreach (var url in new[] { "https://www.youtube.com/watch?v=test", "https://youtube.com/", "https://m.youtube.com/", "https://youtu.be/test" })
    Check("Allow YouTube: " + url, UrlPolicy.IsYouTubePage(url));
foreach (var url in new[] { "https://youtube.com.evil.example/", "https://fakeyoutube.com/", "https://youtube.com@evil.example/", "https://evil.example@youtube.com/", "javascript:alert(1)", "file:///C:/test", "http://youtube.com/", "https://youtube.com:8443/" })
    Check("Reject unsafe in-app URL: " + url, !UrlPolicy.IsInAppPage(url));
Check("Allow Google account navigation", UrlPolicy.IsInAppPage("https://accounts.google.com/v3/signin/identifier"));
Check("Do not trust arbitrary Google subdomains", !UrlPolicy.IsInAppPage("https://untrusted.google.com/"));
Check("Reject script as external link", !UrlPolicy.IsExternalWebPage("javascript:alert(1)"));
Check("Reject local file as external link", !UrlPolicy.IsExternalWebPage("file:///C:/test"));
Check("Allow ordinary external web link", UrlPolicy.IsExternalWebPage("https://support.google.com/youtube/"));
Check("Encode search delimiters", UrlPolicy.SearchOrNavigate("猫 & dog #1") == "https://www.youtube.com/results?search_query=%E7%8C%AB%20%26%20dog%20%231");
Check("Recognize pasted YouTube link", UrlPolicy.SearchOrNavigate("youtu.be/test") == "https://youtu.be/test");
Check("Treat arbitrary URL as search text", UrlPolicy.SearchOrNavigate("https://evil.example/").StartsWith("https://www.youtube.com/results?"));

var outputDirectory = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "settings-check-" + Guid.NewGuid().ToString("N")));
Directory.CreateDirectory(outputDirectory);
var settingsPath = Path.Combine(outputDirectory, "settings.json");
try
{
    Check("Missing settings recover", AppSettings.Load(settingsPath).Theme == "Dark");
    File.WriteAllText(settingsPath, "{broken");
    Check("Corrupt settings recover", AppSettings.Load(settingsPath).LastUrl == UrlPolicy.Home);
    File.WriteAllText(settingsPath, "{\"Theme\":\"Light\"}");
    var migrated = AppSettings.Load(settingsPath);
    Check("Existing profiles default to highest quality and theater", migrated.PreferredQuality == "highest" && migrated.DefaultTheaterMode);
    Check("Existing profiles enable AdGuard by default", migrated.AdGuardEnabled);
    var settings = new AppSettings { Theme = "Light", LastUrl = "https://www.youtube.com/watch?v=example", AlwaysOnTop = true, Width = 1200, Height = 800 };
    settings.Save(settingsPath);
    var restored = AppSettings.Load(settingsPath);
    Check("Persist appearance and pin", restored.Theme == "Light" && restored.AlwaysOnTop);
    Check("Persist page and geometry", restored.LastUrl == settings.LastUrl && restored.Width == 1200 && restored.Height == 800);
    settings.PreferredQuality = "hd1080";
    settings.DefaultTheaterMode = false;
    settings.AdGuardEnabled = false;
    settings.Save(settingsPath);
    restored = AppSettings.Load(settingsPath);
    Check("Persist player quality and disabled theater preference", restored.PreferredQuality == "hd1080" && !restored.DefaultTheaterMode);
    Check("Persist disabled AdGuard preference", !restored.AdGuardEnabled);
    File.WriteAllText(settingsPath, "{\"PreferredQuality\":\"invalid\",\"DefaultTheaterMode\":false}");
    restored = AppSettings.Load(settingsPath);
    Check("Invalid player quality recovers without overriding view preference", restored.PreferredQuality == "highest" && !restored.DefaultTheaterMode);
    settings.LastUrl = "https://accounts.google.com/v3/signin/identifier?authuser=private";
    settings.Save(settingsPath);
    Check("Never restore an authentication URL", AppSettings.Load(settingsPath).LastUrl == UrlPolicy.Home);
    File.WriteAllText(settingsPath, "{\"Theme\":\"Unknown\",\"Width\":-5,\"Height\":999999}");
    restored = AppSettings.Load(settingsPath);
    Check("Validate invalid persisted values", restored.Theme == "Dark" && restored.Width == 900 && restored.Height == 4320);
    Check("Startup preference respected", UrlPolicy.StartupUrl(new AppSettings { RestoreLastPage = false, LastUrl = settings.LastUrl }) == UrlPolicy.Home);
    foreach (var unsafePath in new[] { "../escape.js", "..\\escape.js", Path.GetFullPath(settingsPath) })
    {
        var rejected = false;
        try { AdGuardPackage.ResolveFile(outputDirectory, unsafePath); }
        catch (InvalidDataException) { rejected = true; }
        Check("Confine extension files: " + unsafePath, rejected);
    }
    var fixture = Path.Combine(outputDirectory, "bundle", "Extensions", "AdGuard", AdGuardPackage.ReleaseVersion);
    Directory.CreateDirectory(Path.Combine(fixture, "pages"));
    File.WriteAllText(Path.Combine(fixture, "manifest.json"), $$"""{"manifest_version":3,"version":"{{AdGuardPackage.ManifestVersion}}","options_page":"pages/options.html"}""");
    File.WriteAllText(Path.Combine(fixture, "pages", "options.html"), "original");
    var prepared = AdGuardPackage.Prepare(Path.Combine(outputDirectory, "bundle"), Path.Combine(outputDirectory, "data"));
    Check("Prepare complete extension under persistent data directory", File.ReadAllText(Path.Combine(prepared, "pages", "options.html")) == "original");
    File.WriteAllText(Path.Combine(fixture, "pages", "options.html"), "changed source");
    Check("Never mutate an already installed extension", AdGuardPackage.Prepare(Path.Combine(outputDirectory, "bundle"), Path.Combine(outputDirectory, "data")) == prepared && File.ReadAllText(Path.Combine(prepared, "pages", "options.html")) == "original");

    // Web playback enhancements: settings persistence, video ID extraction & SponsorBlock
    settings.DefaultZenMode = true;
    settings.SponsorBlockEnabled = false;
    settings.CleanFeedEnabled = false;
    settings.Save(settingsPath);
    restored = AppSettings.Load(settingsPath);
    Check("Persist default zen, SponsorBlock, and clean feed preferences", restored.DefaultZenMode && !restored.SponsorBlockEnabled && !restored.CleanFeedEnabled);
    Check("Extract video ID from standard watch URL", UrlPolicy.TryExtractVideoId("https://www.youtube.com/watch?v=aqz-KE-bpKQ&t=12s", out var vid1) && vid1 == "aqz-KE-bpKQ");
    Check("Extract video ID from youtu.be URL", UrlPolicy.TryExtractVideoId("https://youtu.be/aqz-KE-bpKQ", out var vid2) && vid2 == "aqz-KE-bpKQ");
    Check("Reject Shorts from watch video ID extraction", !UrlPolicy.TryExtractVideoId("https://www.youtube.com/shorts/aqz-KE-bpKQ", out _));
    Check("Reject non-YouTube URL from video ID extraction", !UrlPolicy.TryExtractVideoId("https://evil.example/watch?v=aqz-KE-bpKQ", out _));
    Check("SponsorBlock SHA-256 prefix has 4 lowercase hex chars", SponsorBlockService.ComputeHashPrefix("aqz-KE-bpKQ").Length == 4);
    var sbJson = """[{"videoID":"aqz-KE-bpKQ","segments":[{"UUID":"seg-1","category":"sponsor","segment":[30.0,65.0]}]}]""";
    var sbSegments = SponsorBlockService.ParseResponse(sbJson, "aqz-KE-bpKQ");
    Check("Parse SponsorBlock segments for matching video", sbSegments.Count == 1 && sbSegments[0].DisplayCategory == "赞助商广告");
    var skipped = new HashSet<string>(StringComparer.Ordinal);
    var hit = SponsorBlockService.FindSegmentToSkip(sbSegments, 35.0, skipped);
    Check("Detect active SponsorBlock segment", hit?.Uuid == "seg-1");
    skipped.Add("seg-1");
    Check("Do not re-skip already skipped segment", SponsorBlockService.FindSegmentToSkip(sbSegments, 35.0, skipped) is null);

    // Hard subtitle OCR tracker & settings persistence
    settings.AutoDisableCcOnHardSub = false;
    settings.Save(settingsPath);
    Check("Persist auto-disable CC on hard subtitle preference", !AppSettings.Load(settingsPath).AutoDisableCcOnHardSub);
    Check("Reject short logo or timestamp noise from subtitle candidates", HardSubtitleTracker.NormalizeSubtitleCandidate("4K 12:34") is null && HardSubtitleTracker.NormalizeSubtitleCandidate("你好") is null);
    Check("Accept Chinese and English subtitle candidates", HardSubtitleTracker.NormalizeSubtitleCandidate("欢迎来到频道") is not null && HardSubtitleTracker.NormalizeSubtitleCandidate("Welcome back everyone") is not null);
    var hsTracker = new HardSubtitleTracker();
    Check("Single frame is not enough to confirm hard subtitle", !hsTracker.RecordSample("vid1", "大家好欢迎来到我的频道"));
    Check("Static watermark repeated across frames does not confirm", !hsTracker.RecordSample("vid1", "大家好欢迎来到我的频道"));
    Check("Changing subtitle text across frames confirms hard subtitle", hsTracker.RecordSample("vid1", "今天我们来评测一款新设备"));
    Check("Already confirmed video does not trigger twice", !hsTracker.RecordSample("vid1", "接下来看屏幕表现"));

    // Account switching URLs & OCR language filtering (synced with doutube-macos)
    Check("Allow Google AccountChooser and ServiceLogin in-app", UrlPolicy.IsInAppPage(UrlPolicy.SwitchAccount) && UrlPolicy.IsInAppPage(UrlPolicy.SignIn));
    settings.HardSubLanguage = "ja";
    settings.Save(settingsPath);
    Check("Persist hard subtitle language preference", AppSettings.Load(settingsPath).HardSubLanguage == "ja");
    File.WriteAllText(settingsPath, """{"HardSubLanguage":"invalid-lang"}""");
    Check("Recover invalid hard subtitle language to auto", AppSettings.Load(settingsPath).HardSubLanguage == "auto");
    Check("Language zh filters out pure English text", HardSubtitleTracker.NormalizeSubtitleCandidate("Hello world today", "zh") is null && HardSubtitleTracker.NormalizeSubtitleCandidate("欢迎来到这里", "zh") is not null);
    Check("Language en filters out pure Chinese text", HardSubtitleTracker.NormalizeSubtitleCandidate("欢迎来到这里", "en") is null && HardSubtitleTracker.NormalizeSubtitleCandidate("Welcome back everyone", "en") is not null);
    Check("Language all accepts non-Latin non-CJK scripts", HardSubtitleTracker.NormalizeSubtitleCandidate("Добро пожаловать", "all") is not null);
}
finally
{
    File.Delete(settingsPath);
    // Only this test's unique directory under the build output is removed.
    if (!outputDirectory.StartsWith(Path.GetFullPath(AppContext.BaseDirectory), StringComparison.OrdinalIgnoreCase))
        throw new InvalidOperationException("Unexpected check directory.");
    Directory.Delete(outputDirectory, recursive: true);
}
Console.WriteLine($"{passed} checks passed.");

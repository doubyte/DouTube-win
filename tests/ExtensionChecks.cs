using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using System.Text.Json;
using DouTube.Services;

namespace DouTube;

// Compiled only with -p:RunExtensionChecks=true, never included in the distributed application.
internal static class ExtensionChecks
{
    public static async Task RunAsync(CoreWebView2Environment environment, CoreWebView2Profile profile, AdGuardExtensionManager manager)
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DOUTUBE_DATA_ROOT")))
            throw new InvalidOperationException("Extension checks require an isolated DOUTUBE_DATA_ROOT.");
        var browser = new WebView2();
        var window = new Window { Title = "AdGuard integration checks", Content = browser };
        var loaded = new TaskCompletionSource();
        browser.Loaded += (_, _) => loaded.TrySetResult();
        window.Activate();
        var results = new List<object>();
        var originalEnabled = (await profile.GetBrowserExtensionsAsync()).Single(item => item.Id == manager.Id).IsEnabled;
        try
        {
            await loaded.Task.WaitAsync(TimeSpan.FromSeconds(20));
            await browser.EnsureCoreWebView2Async(environment);
            var core = browser.CoreWebView2;
            await manager.SetEnabledAsync(true);
            if (!manager.NeedsBootstrap) await CheckWarmStartAsync(core, results);
            await manager.WaitUntilReadyAsync(core);
            var rules = new TaskCompletionSource<string>();
            core.WebMessageReceived += (_, e) =>
            {
                if (manager.IsExtensionPage(e.Source)) rules.TrySetResult(e.TryGetWebMessageAsString());
            };
            await NavigateAsync(core, () => core.Navigate(manager.OptionsUrl!));
            await core.ExecuteScriptAsync("(async()=>{const r=await chrome.declarativeNetRequest.getEnabledRulesets();let scripts;try{scripts=chrome.userScripts?await chrome.userScripts.getScripts():'API unavailable';}catch(e){scripts=String(e);}chrome.webview.postMessage(JSON.stringify({rules:r,userScripts:scripts,registeredContentScripts:await chrome.scripting.getRegisteredContentScripts()}));})()");
            var diagnostics = await rules.Task.WaitAsync(TimeSpan.FromSeconds(20));
            using var diagnosticsJson = JsonDocument.Parse(diagnostics);
            var enabledRules = diagnosticsJson.RootElement.GetProperty("rules").EnumerateArray().Select(item => item.GetString()).ToArray();
            if (enabledRules.Length == 0) throw new InvalidOperationException("No enabled DNR rulesets.");
            results.Add(new { Check = "Enabled official static rulesets", Rules = enabledRules });
            results.Add(new { Check = "Extension script APIs", Diagnostics = diagnosticsJson.RootElement.Clone() });

            var fixture = Path.Combine(AppPaths.DataDirectory, "network-check");
            Directory.CreateDirectory(fixture);
            File.WriteAllText(Path.Combine(fixture, "probe.js"), "window.probeLoaded=true;");
            File.WriteAllText(Path.Combine(fixture, "index.html"), "<html><body><script src='https://ad.doubleclick.net/probe.js'></script></body></html>");
            core.SetVirtualHostNameToFolderMapping("ytdesktop-check.example", fixture, CoreWebView2HostResourceAccessKind.Allow);
            core.SetVirtualHostNameToFolderMapping("ad.doubleclick.net", fixture, CoreWebView2HostResourceAccessKind.Allow);
            await core.CallDevToolsProtocolMethodAsync("Network.enable", "{}");
            string? errorText = null;
            var receiver = core.GetDevToolsProtocolEventReceiver("Network.loadingFailed");
            receiver.DevToolsProtocolEventReceived += (_, e) =>
            {
                using var json = JsonDocument.Parse(e.ParameterObjectAsJson);
                errorText = json.RootElement.GetProperty("errorText").GetString();
            };
            await manager.SetEnabledAsync(true);
            await NavigateAsync(core, () => core.Navigate("https://ytdesktop-check.example/index.html?enabled"));
            var blockedLoaded = await core.ExecuteScriptAsync("window.probeLoaded===true");
            if (blockedLoaded != "false" || errorText != "net::ERR_BLOCKED_BY_CLIENT")
                throw new InvalidOperationException($"Enabled extension did not block probe: loaded={blockedLoaded}, error={errorText}");
            results.Add(new { Check = "Enabled extension blocks matching request", Error = errorText });

            await manager.SetEnabledAsync(false);
            await NavigateAsync(core, () => core.Navigate("https://ytdesktop-check.example/index.html?disabled"));
            var allowedLoaded = await core.ExecuteScriptAsync("window.probeLoaded===true");
            if (allowedLoaded != "true") throw new InvalidOperationException("Disabled extension did not allow baseline request.");
            results.Add(new { Check = "Disabled extension allows same local request", Passed = true });
            await manager.SetEnabledAsync(true);
            await manager.WaitUntilReadyAsync(core);
            // Exact hierarchy matched by the official ruleset_2 YouTube cosmetic selector.
            File.WriteAllText(Path.Combine(fixture, "cosmetic.html"), "<html><body><div id='contents'><ytd-rich-item-renderer id='adcard' style='display:block'><ytd-ad-slot-renderer>Sponsored ad fixture</ytd-ad-slot-renderer></ytd-rich-item-renderer></div><p id='ordinary'>Ordinary content</p></body></html>");
            core.SetVirtualHostNameToFolderMapping("www.youtube.com", fixture, CoreWebView2HostResourceAccessKind.Allow);
            await NavigateAsync(core, () => core.Navigate("https://www.youtube.com/cosmetic.html"));
            var cosmetic = "false";
            for (var attempt = 0; attempt < 40; attempt++)
            {
                cosmetic = await core.ExecuteScriptAsync("(!document.getElementById('adcard') || getComputedStyle(document.getElementById('adcard')).display==='none') && getComputedStyle(document.getElementById('ordinary')).display!=='none'");
                if (cosmetic == "true") break;
                await Task.Delay(250);
            }
            if (cosmetic != "true") throw new InvalidOperationException("YouTube cosmetic ad filtering did not hide the fixture.");
            results.Add(new { Check = "Official cosmetic rules hide YouTube ad container and retain ordinary content", Passed = true });
            AppLog.Write("AdGuard integration checks passed");
        }
        catch (Exception ex)
        {
            results.Add(new { Failure = ex.ToString() });
            AppLog.Write("AdGuard integration checks failed", ex);
        }
        finally
        {
            await manager.SetEnabledAsync(originalEnabled);
            File.WriteAllText(Path.Combine(AppPaths.DataDirectory, "adguard-checks.json"), JsonSerializer.Serialize(results, new JsonSerializerOptions { WriteIndented = true }));
            browser.Close();
            window.Close();
        }
    }

    private static async Task CheckWarmStartAsync(CoreWebView2 core, List<object> results)
    {
        // First navigation of a reused profile, before visiting any extension page.
        var fixture = Path.Combine(AppPaths.DataDirectory, "warm-start-check");
        Directory.CreateDirectory(fixture);
        File.WriteAllText(Path.Combine(fixture, "probe.js"), "window.probeLoaded=true;");
        File.WriteAllText(Path.Combine(fixture, "index.html"), "<html><body><div id='contents'><ytd-rich-item-renderer id='adcard' style='display:block'><ytd-ad-slot-renderer>Sponsored ad fixture</ytd-ad-slot-renderer></ytd-rich-item-renderer></div><p id='ordinary'>Ordinary content</p><script src='https://ad.doubleclick.net/probe.js'></script></body></html>");
        core.SetVirtualHostNameToFolderMapping("www.youtube.com", fixture, CoreWebView2HostResourceAccessKind.Allow);
        core.SetVirtualHostNameToFolderMapping("ad.doubleclick.net", fixture, CoreWebView2HostResourceAccessKind.Allow);
        var timer = System.Diagnostics.Stopwatch.StartNew();
        await NavigateAsync(core, () => core.Navigate("https://www.youtube.com/index.html"));
        var loaded = await core.ExecuteScriptAsync("window.probeLoaded===true");
        if (loaded != "false") throw new InvalidOperationException("Reused profile did not block the first ad request.");
        var hidden = "false";
        for (var attempt = 0; attempt < 40; attempt++)
        {
            hidden = await core.ExecuteScriptAsync("(!document.getElementById('adcard') || getComputedStyle(document.getElementById('adcard')).display==='none') && getComputedStyle(document.getElementById('ordinary')).display!=='none'");
            if (hidden == "true") break;
            await Task.Delay(250);
        }
        if (hidden != "true") throw new InvalidOperationException("Reused profile cosmetic filtering was not applied on first navigation.");
        results.Add(new { Check = "Reused profile filters first navigation without the bootstrap page", Passed = true, ElapsedMs = timer.ElapsedMilliseconds });
        core.ClearVirtualHostNameToFolderMapping("www.youtube.com");
        core.ClearVirtualHostNameToFolderMapping("ad.doubleclick.net");
    }

    private static async Task NavigateAsync(CoreWebView2 core, Action navigate)
    {
        var completed = new TaskCompletionSource();
        void OnCompleted(CoreWebView2 sender, CoreWebView2NavigationCompletedEventArgs e) => completed.TrySetResult();
        core.NavigationCompleted += OnCompleted;
        try { navigate(); await completed.Task.WaitAsync(TimeSpan.FromSeconds(20)); }
        finally { core.NavigationCompleted -= OnCompleted; }
    }
}

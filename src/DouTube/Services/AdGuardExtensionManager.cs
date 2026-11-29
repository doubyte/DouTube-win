using Microsoft.Web.WebView2.Core;
using System.Text.Json;

namespace DouTube.Services;

public sealed class AdGuardExtensionManager
{
    private CoreWebView2BrowserExtension? _extension;
    private AdGuardRegistration? _registration;
    private static string RegistrationPath => Path.Combine(AppPaths.DataDirectory, "adguard-registration.json");
    public string Status { get; private set; } = "等待网页引擎初始化";
    public bool IsAvailable => _extension is not null;
    public bool IsEnabled => _extension?.IsEnabled == true;
    public bool IsReady { get; private set; }
    public bool NeedsBootstrap => IsEnabled && _registration?.FirstRunComplete == false;
    public bool InitializationFailed { get; private set; }
    public string? Id => _extension?.Id;
    public string? OptionsUrl => Id is null ? null : $"chrome-extension://{Id}/{AdGuardPackage.OptionsPage}";

    public async Task InitializeAsync(CoreWebView2Profile profile, bool enabled)
    {
        try
        {
            var folder = await Task.Run(() => AdGuardPackage.Prepare(AppContext.BaseDirectory, AppPaths.DataDirectory));
            AdGuardRegistration? registration = null;
            try { registration = JsonSerializer.Deserialize<AdGuardRegistration>(File.ReadAllText(RegistrationPath)); }
            catch (Exception ex) when (ex is IOException or JsonException) { }

            var installed = await profile.GetBrowserExtensionsAsync();
            var previous = installed.FirstOrDefault(item => item.Id == registration?.Id);
            if (previous is not null && registration?.Folder == folder)
            {
                _extension = previous;
                _registration = registration;
                AppLog.Write($"AdGuard profile reused: firstRunComplete={registration.FirstRunComplete}");
            }
            else
            {
                _extension = await profile.AddBrowserExtensionAsync(folder);
                _registration = new AdGuardRegistration(_extension.Id, folder, FirstRunComplete: false);
                SaveRegistration();
                if (previous is not null && previous.Id != _extension.Id) await previous.RemoveAsync();
                AppLog.Write($"AdGuard installed: version={AdGuardPackage.ManifestVersion}, id={_extension.Id}");
            }
            await SetEnabledAsync(enabled);
        }
        catch (Exception ex)
        {
            _extension = null;
            Status = "加载失败，请重启应用后重试（详见应用日志）";
            AppLog.Write("AdGuard initialization failed", ex);
        }
    }

    public async Task SetEnabledAsync(bool enabled)
    {
        if (_extension is null) return;
        var changed = _extension.IsEnabled != enabled;
        if (changed) await _extension.EnableAsync(enabled);
        if (changed && enabled && _registration is not null)
        {
            _registration = _registration with { FirstRunComplete = false };
            SaveRegistration();
        }
        if (!enabled) IsReady = false;
        Status = $"AdGuard {AdGuardPackage.ReleaseVersion} · {(_extension.IsEnabled ? "已启用" : "已停用")}";
        AppLog.Write($"AdGuard state: id={_extension.Id}, enabled={_extension.IsEnabled}");
    }

    public async Task WaitUntilReadyAsync(CoreWebView2 core)
    {
        if (!IsEnabled) return;
        InitializationFailed = false;
        var navigation = new TaskCompletionSource<bool>();
        var ready = new TaskCompletionSource();
        var token = "adguard:ready:" + Guid.NewGuid().ToString("N");
        void Navigated(CoreWebView2 sender, CoreWebView2NavigationCompletedEventArgs args)
        {
            if (IsExtensionPage(sender.Source)) navigation.TrySetResult(args.IsSuccess);
        }
        void Message(CoreWebView2 sender, CoreWebView2WebMessageReceivedEventArgs args)
        {
            if (!IsExtensionPage(args.Source)) return;
            try { if (args.TryGetWebMessageAsString() == token) ready.TrySetResult(); }
            catch (ArgumentException) { }
        }
        core.NavigationCompleted += Navigated;
        core.WebMessageReceived += Message;
        try
        {
            core.Navigate(OptionsUrl!);
            if (!await navigation.Task.WaitAsync(TimeSpan.FromSeconds(15)))
                throw new InvalidOperationException("AdGuard bootstrap page could not load.");
            // Pinned official v5.5.4 message contract; no extension code or rules are changed.
            await core.ExecuteScriptAsync($$"""
                (async () => {
                    for (let attempt = 0; attempt < 120; attempt++) {
                        try {
                            const initialized = await chrome.runtime.sendMessage({handlerName:'app',type:'getIsAppInitialized'});
                            if (initialized === true) { chrome.webview.postMessage({{JsonSerializer.Serialize(token)}}); return; }
                        } catch (_) {}
                        await new Promise(resolve => setTimeout(resolve, 250));
                    }
                })();
                """);
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(32));
            IsReady = true;
            if (_registration is not null)
            {
                _registration = _registration with { FirstRunComplete = true };
                SaveRegistration();
            }
            AppLog.Write("AdGuard filtering engine ready");
        }
        catch (Exception ex)
        {
            InitializationFailed = true;
            Status += " · 过滤引擎尚未就绪，可刷新重试";
            AppLog.Write("Waiting for AdGuard filtering engine failed", ex);
        }
        finally
        {
            core.NavigationCompleted -= Navigated;
            core.WebMessageReceived -= Message;
        }
    }

    public bool IsExtensionPage(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        uri.Scheme == "chrome-extension" && uri.Host == Id && string.IsNullOrEmpty(uri.UserInfo) && uri.IsDefaultPort;

    private void SaveRegistration()
    {
        if (_registration is null) return;
        var temporary = RegistrationPath + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(_registration));
        File.Move(temporary, RegistrationPath, overwrite: true);
    }
}

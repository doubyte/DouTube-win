using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.Web.WebView2.Core;
using System.Text.Json;
using Windows.Graphics;
using Windows.System;
using DouTube.Services;

namespace DouTube;

public sealed partial class MainWindow : Window
{
    private readonly AppSettings _settings = AppSettings.Load(AppPaths.SettingsFile);
    private bool _initializing;
    private bool _ready;
    private bool _closed;
    private bool _isFullScreen;
    private bool _dialogOpen;
    private string? _pendingUrl;
    private string? _pageStyleScriptId;
    private string? _playerStatus;
    private CoreWebView2Environment? _environment;
    private readonly AdGuardExtensionManager _adGuard = new();
    private readonly SponsorBlockService _sponsorBlock = new();
    private CancellationTokenSource? _sponsorBlockCts;
    private string? _lastSponsorBlockVideoId;
    private readonly HardSubtitleOcrService _hardSubOcr = new();
    private readonly HardSubtitleTracker _hardSubTracker = new();
    private CancellationTokenSource? _hardSubCts;
    private bool _hardSubBusy;
    private AdGuardWindow? _adGuardWindow;
    private bool _extensionBootstrapping;
    private System.Diagnostics.Stopwatch? _documentNavigationTimer;

    public MainWindow()
    {
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBar);
        SystemBackdrop = new MicaBackdrop();
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "App.ico"));
        Root.ActualThemeChanged += (_, _) => { UpdateCaptionTheme(); UpdateWebTheme(); };
        ApplyTheme();
        RestoreWindow();
        PinButton.IsChecked = _settings.AlwaysOnTop;
        ApplyPin();
        Closed += OnClosed;
        AppWindow.Changed += (_, args) =>
        {
            if (!_isFullScreen && (args.DidPositionChange || args.DidSizeChange)) RememberWindow();
        };
        // Consume F11 without entering window fullscreen; the video player's own fullscreen remains available.
        AddAccelerator(VirtualKey.F11, VirtualKeyModifiers.None, static () => { });
        AddAccelerator(VirtualKey.L, VirtualKeyModifiers.Control, FocusSearch);
        AddAccelerator(VirtualKey.K, VirtualKeyModifiers.Control, FocusSearch);
        AddAccelerator(VirtualKey.R, VirtualKeyModifiers.Control, Reload);
        AddAccelerator(VirtualKey.Left, VirtualKeyModifiers.Menu, GoBack);
        AddAccelerator(VirtualKey.Right, VirtualKeyModifiers.Menu, GoForward);
    }

    private async void Browser_Loaded(object sender, RoutedEventArgs e)
    {
        if (_initializing || _ready || _closed) return;
        _initializing = true;
        try
        {
            var version = CoreWebView2Environment.GetAvailableBrowserVersionString();
            var environment = await CoreWebView2Environment.CreateWithOptionsAsync(
                null, AppPaths.ProfileDirectory, new CoreWebView2EnvironmentOptions { AreBrowserExtensionsEnabled = true });
            _environment = environment;
            if (_closed) return;
            await Browser.EnsureCoreWebView2Async(environment);
            if (_closed) return;
            var core = Browser.CoreWebView2;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreDevToolsEnabled = true;
            core.Settings.AreDefaultContextMenusEnabled = true;
            core.NavigationStarting += NavigationStarting;
            core.NavigationCompleted += NavigationCompleted;
            core.DOMContentLoaded += (_, _) =>
            {
                if (!_closed && !_extensionBootstrapping && UrlPolicy.IsInAppPage(core.Source))
                    LoadingOverlay.Visibility = Visibility.Collapsed;
            };
            core.HistoryChanged += (_, _) => UpdateNavigation();
            core.SourceChanged += (_, _) => OnSourceChanged();
            core.DocumentTitleChanged += (_, _) =>
            {
                var title = core.DocumentTitle;
                Title = string.IsNullOrWhiteSpace(title) ? "DouTube" : title + " · DouTube";
                UpdateStatusVideoTitle();
            };
            core.NewWindowRequested += NewWindowRequested;
            core.ContainsFullScreenElementChanged += (_, _) => UpdateFullScreen();
            core.WebMessageReceived += WebMessageReceived;
            core.ProcessFailed += (_, args) =>
            {
                AppLog.Write("WebView process failure: " + args.ProcessFailedKind);
                ShowNotice("页面进程已停止", "请先刷新页面；若仍无法恢复，请关闭并重新打开应用。", InfoBarSeverity.Error);
            };
            core.PermissionRequested += (_, args) =>
            {
                // Video playback needs no camera, microphone, location, or notification grants.
                args.State = CoreWebView2PermissionState.Deny;
            };
            core.DownloadStarting += (_, args) =>
            {
                args.Cancel = true;
                ShowNotice("请在浏览器中下载", "使用左下角的浏览器按钮打开当前页面，再进行下载。");
            };
            _pageStyleScriptId = await core.AddScriptToExecuteOnDocumentCreatedAsync(YouTubePageStyle.CreateScript(_settings));
            await core.AddScriptToExecuteOnDocumentCreatedAsync(KeyboardScript);
            await _adGuard.InitializeAsync(core.Profile, _settings.AdGuardEnabled);
            if (_closed) return;
            await PrepareAdGuardAsync();
            if (_closed) return;
            _ready = true;
            UpdateWebTheme();
            AppLog.Write("WebView2 ready: " + version);
#if EXTENSION_CHECKS
            await ExtensionChecks.RunAsync(environment, core.Profile, _adGuard);
#endif
            await FinishAdGuardBootstrapAsync(_pendingUrl ?? UrlPolicy.StartupUrl(_settings));
        }
        catch (Exception ex)
        {
            AppLog.Write("WebView2 initialization failed", ex);
            LoadingBar.Visibility = Visibility.Collapsed;
            LoadingOverlay.Visibility = Visibility.Collapsed;
            StatusText.Text = "浏览器初始化失败";
            ShowNotice("无法启动网页引擎", "请确认已安装 Microsoft Edge WebView2 Runtime。详细原因已写入应用日志。", InfoBarSeverity.Error);
            Notice.ActionButton = new HyperlinkButton
            {
                Content = "安装 WebView2",
                NavigateUri = new Uri("https://developer.microsoft.com/microsoft-edge/webview2/")
            };
        }
        finally { _initializing = false; }
    }

    private async void NavigationStarting(CoreWebView2 sender, CoreWebView2NavigationStartingEventArgs args)
    {
        if (_extensionBootstrapping && _adGuard.IsExtensionPage(args.Uri)) return;
        if (!UrlPolicy.IsInAppPage(args.Uri))
        {
            args.Cancel = true;
            if (UrlPolicy.IsExternalWebPage(args.Uri) && args.IsUserInitiated)
                await OpenExternalAsync(args.Uri);
            return;
        }
        LoadingBar.Visibility = Visibility.Visible;
        _documentNavigationTimer = System.Diagnostics.Stopwatch.StartNew();
        _playerStatus = null;
        LoadingText.Text = new Uri(args.Uri).Host == "accounts.google.com" ? "正在打开 Google 登录…" : "正在连接 YouTube…";
        StatusText.Text = LoadingText.Text;
        Notice.IsOpen = false;
        Notice.ActionButton = null;
    }

    private void NavigationCompleted(CoreWebView2 sender, CoreWebView2NavigationCompletedEventArgs args)
    {
        if (_extensionBootstrapping && _adGuard.IsExtensionPage(sender.Source)) return;
        LoadingBar.Visibility = Visibility.Collapsed;
        LoadingOverlay.Visibility = Visibility.Collapsed;
        UpdateNavigation();
        if (args.IsSuccess)
        {
            StatusText.Text = _playerStatus ?? "已就绪 · 登录状态保存在此应用内";
            AppLog.Write($"Navigation completed: {new Uri(sender.Source).Host}, documentMs={_documentNavigationTimer?.ElapsedMilliseconds}");
            RememberPage();
            if (!_adGuard.IsAvailable)
                ShowNotice("AdGuard 未加载", _adGuard.Status);
            else if (_settings.AdGuardEnabled && _adGuard.InitializationFailed)
                ShowNotice("AdGuard 尚未就绪", "过滤引擎仍在初始化，请稍后刷新页面。详细原因已写入应用日志。");
        }
        else if (args.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
        {
            StatusText.Text = "加载失败 · 可刷新重试";
            AppLog.Write("Navigation failed: " + args.WebErrorStatus);
            ShowNotice("页面暂时无法加载", "请检查网络或系统代理，然后刷新重试。也可在浏览器中打开当前页面。", InfoBarSeverity.Error);
        }
    }

    private async void NewWindowRequested(CoreWebView2 sender, CoreWebView2NewWindowRequestedEventArgs args)
    {
        args.Handled = true;
        if (UrlPolicy.IsInAppPage(args.Uri)) Navigate(args.Uri);
        else if (UrlPolicy.IsExternalWebPage(args.Uri) && args.IsUserInitiated)
            await OpenExternalAsync(args.Uri);
    }

    private void WebMessageReceived(CoreWebView2 sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        if (!UrlPolicy.IsInAppPage(args.Source)) return;
        try
        {
            var message = args.TryGetWebMessageAsString();
            if (message.StartsWith("navigation:state:", StringComparison.Ordinal) && UrlPolicy.IsYouTubePage(args.Source))
            {
                UpdateSiteNavigation(message[17..]);
                return;
            }
            if (message.StartsWith("player:state:", StringComparison.Ordinal) && UrlPolicy.IsYouTubePage(args.Source))
            {
                UpdatePlayerStatus(message[13..]);
                return;
            }
            if (message.StartsWith("zen:state:", StringComparison.Ordinal) && UrlPolicy.IsYouTubePage(args.Source))
            {
                ZenButton.IsChecked = message[10..] == "true";
                return;
            }
            if (message.StartsWith("hardsub:frame:", StringComparison.Ordinal) && UrlPolicy.IsYouTubePage(args.Source))
            {
                _ = AnalyzeHardSubtitleFrameAsync(message[14..]);
                return;
            }
            switch (message)
            {
                case "shell:search": FocusSearch(); break;
                case "shell:back": GoBack(); break;
                case "shell:forward": GoForward(); break;
                case "shell:reload": Reload(); break;
            }
        }
        catch (ArgumentException) { }
    }

    private void UpdatePlayerStatus(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var state = document.RootElement;
            var actual = state.GetProperty("actual").GetString() ?? "";
            var target = state.GetProperty("target").GetString() ?? "";
            var theater = state.GetProperty("theater").GetBoolean();
            var applied = state.GetProperty("qualityApplied").GetBoolean();
            var pending = state.GetProperty("pending").GetBoolean();
            var fps = state.TryGetProperty("fps", out var fpsProp) && fpsProp.ValueKind == JsonValueKind.Number ? fpsProp.GetDouble() : 0;
            var bitrate = state.TryGetProperty("bitrate", out var brProp) && brProp.ValueKind == JsonValueKind.Number ? brProp.GetDouble() : 0;
            var codec = state.TryGetProperty("codec", out var codecProp) && codecProp.ValueKind == JsonValueKind.String ? codecProp.GetString() ?? "" : "";
            var hdr = state.TryGetProperty("hdr", out var hdrProp) && hdrProp.ValueKind == JsonValueKind.String ? hdrProp.GetString() ?? "" : "";
            var baseQuality = actual switch
            {
                "highres" => "4320p", "hd2880" => "2880p", "hd2160" => "2160p",
                "hd1440" => "1440p", "hd1080" => "1080p", "hd720" => "720p",
                "large" => "480p", "medium" => "360p", "small" => "240p", "tiny" => "144p",
                _ => ""
            };
            var parts = new List<string>();
            if (!string.IsNullOrEmpty(baseQuality))
                parts.Add(fps > 0 ? $"{baseQuality}{Math.Round(fps)}" : baseQuality);
            else
                parts.Add("等待播放器");
            if (!string.IsNullOrEmpty(hdr))
                parts.Add(hdr);
            if (!string.IsNullOrEmpty(codec))
                parts.Add(codec);
            if (bitrate >= 1_000_000)
                parts.Add($"{bitrate / 1_000_000.0:0.0} Mbps");
            else if (bitrate >= 1_000)
                parts.Add($"{Math.Round(bitrate / 1_000.0)} kbps");
            if (!applied && pending)
                parts.Add("正在应用画质");
            _playerStatus = string.Join(" · ", parts);
            StatusText.Text = _playerStatus;
            AppLog.Write($"Player preferences: requested={_settings.PreferredQuality}, target={target}, actual={actual}, fps={fps}, hdr={hdr}, codec={codec}, bitrate={bitrate}, theater={theater}, applied={applied}, pending={pending}");
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException)
        { AppLog.Write("Invalid player status", ex); }
    }

    private async Task ApplyPlaybackPreferencesAsync()
    {
        if (!_ready || _closed) return;
        try
        {
            var core = Browser.CoreWebView2;
            var nextId = await core.AddScriptToExecuteOnDocumentCreatedAsync(YouTubePageStyle.CreateScript(_settings));
            if (_pageStyleScriptId is not null) core.RemoveScriptToExecuteOnDocumentCreated(_pageStyleScriptId);
            _pageStyleScriptId = nextId;
            core.PostWebMessageAsJson(YouTubePageStyle.CreateMessage(_settings));
        }
        catch (Exception ex)
        {
            AppLog.Write("Applying playback preferences failed", ex);
            ShowNotice("播放偏好已保存", "当前页面暂未接收设置，请刷新页面后重试。");
        }
    }

    private void Navigate(string url)
    {
        if (!UrlPolicy.IsInAppPage(url)) return;
        if (!_ready) { _pendingUrl = url; return; }
        Browser.CoreWebView2.Navigate(url);
    }

    private void UpdateSiteNavigation(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var value = document.RootElement;
            var phase = value.GetProperty("phase").GetString();
            var complete = phase is "complete" or "error";
            LoadingBar.Visibility = complete ? Visibility.Collapsed : Visibility.Visible;
            if (!complete)
            {
                _playerStatus = null;
                StatusText.Text = value.GetProperty("path").GetString() == "/" ? "正在更新首页推荐…" : "正在切换页面…";
                Notice.IsOpen = false;
            }
            else
            {
                StatusText.Text = phase == "error" ? "页面更新未完成 · 可重新点击或刷新重试" : _playerStatus ?? "已就绪 · 登录状态保存在此应用内";
                UpdateNavigation();
                RememberPage();
                AppLog.Write($"In-page navigation: phase={phase}, path={value.GetProperty("path").GetString()}, durationMs={value.GetProperty("durationMs").GetInt32()}");
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException)
        { AppLog.Write("Invalid site navigation status", ex); }
    }

    private async Task PrepareAdGuardAsync()
    {
        if (!_adGuard.NeedsBootstrap || _closed) return;
        _extensionBootstrapping = true;
        LoadingText.Text = "正在初始化 AdGuard 广告拦截";
        LoadingOverlay.Visibility = Visibility.Visible;
        try { await _adGuard.WaitUntilReadyAsync(Browser.CoreWebView2); }
        finally { _extensionBootstrapping = false; }
    }

    private async Task FinishAdGuardBootstrapAsync(string url)
    {
        if (_closed || !UrlPolicy.IsInAppPage(url)) return;
        if (_adGuard.IsExtensionPage(Browser.CoreWebView2.Source))
            await Browser.CoreWebView2.ExecuteScriptAsync("location.replace(" + JsonSerializer.Serialize(url) + ");");
        else Navigate(url);
    }

    private void UpdateNavigation()
    {
        BackButton.IsEnabled = _ready && Browser.CoreWebView2.CanGoBack;
        ForwardButton.IsEnabled = _ready && Browser.CoreWebView2.CanGoForward;
    }

    private void OnSourceChanged()
    {
        RememberPage();
        UpdateStatusVideoTitle();
        if (!_ready || _closed) return;
        var url = Browser.CoreWebView2.Source;
        var isWatch = UrlPolicy.TryExtractVideoId(url, out var videoId);
        ZenButton.IsEnabled = isWatch;
        if (!isWatch)
        {
            ZenButton.IsChecked = false;
            _lastSponsorBlockVideoId = null;
            _sponsorBlockCts?.Cancel();
            _hardSubCts?.Cancel();
            _hardSubCts?.Dispose();
            _hardSubCts = null;
            _hardSubTracker.Reset();
            return;
        }
        if (_settings.SponsorBlockEnabled && _lastSponsorBlockVideoId != videoId)
            _ = RefreshSponsorBlockAsync(videoId);
    }

    private async Task AnalyzeHardSubtitleFrameAsync(string payload)
    {
        if (!_ready || _closed || !_settings.AutoDisableCcOnHardSub || !_hardSubOcr.IsAvailable || _hardSubBusy)
            return;
        var colon = payload.IndexOf(':');
        if (colon <= 0 || colon >= payload.Length - 1) return;
        var videoId = payload[..colon];
        var base64Image = payload[(colon + 1)..];
        if (!UrlPolicy.TryExtractVideoId(Browser.CoreWebView2.Source, out var currentId) || currentId != videoId)
            return;

        _hardSubBusy = true;
        if (_hardSubCts is null || _hardSubCts.IsCancellationRequested)
        {
            _hardSubCts?.Dispose();
            _hardSubCts = new CancellationTokenSource();
        }
        var ct = _hardSubCts.Token;
        var language = _settings.HardSubLanguage;
        try
        {
            var text = await _hardSubOcr.RecognizeBase64ImageAsync(base64Image, language, ct);
            if (ct.IsCancellationRequested || _closed || !_ready) return;
            if (!UrlPolicy.TryExtractVideoId(Browser.CoreWebView2.Source, out var latestId) || latestId != videoId)
                return;

            if (_hardSubTracker.RecordSample(videoId, text, language))
            {
                AppLog.Write($"Hard subtitle detected via OCR: video={videoId}, language={language}");
                Browser.CoreWebView2.PostWebMessageAsJson(YouTubePageStyle.CreateHardSubDetectedMessage(videoId));
            }
        }
        catch (Exception ex)
        {
            AppLog.Write("Hard subtitle analysis failed", ex);
        }
        finally
        {
            _hardSubBusy = false;
        }
    }

    private async Task RefreshSponsorBlockAsync(string videoId)
    {
        _sponsorBlockCts?.Cancel();
        _sponsorBlockCts = new CancellationTokenSource();
        var ct = _sponsorBlockCts.Token;
        _lastSponsorBlockVideoId = videoId;
        var segments = await _sponsorBlock.FetchSegmentsAsync(videoId, ct);
        if (ct.IsCancellationRequested || _closed || !_ready) return;
        if (!UrlPolicy.TryExtractVideoId(Browser.CoreWebView2.Source, out var currentId) || currentId != videoId) return;
        try
        {
            Browser.CoreWebView2.PostWebMessageAsJson(
                YouTubePageStyle.CreateSponsorBlockMessage(videoId, _settings.SponsorBlockEnabled, segments));
            if (segments.Count > 0)
                AppLog.Write($"SponsorBlock loaded: video={videoId}, segments={segments.Count}");
        }
        catch (Exception ex) { AppLog.Write("Posting SponsorBlock segments failed", ex); }
    }

    private void UpdateStatusVideoTitle()
    {
        if (!_ready || _closed || !UrlPolicy.TryExtractVideoId(Browser.CoreWebView2.Source, out _))
        {
            VideoTitleText.Text = "";
            VideoTitleText.Visibility = Visibility.Collapsed;
            ToolTipService.SetToolTip(VideoTitleText, null);
            return;
        }
        var title = CleanVideoTitle(Browser.CoreWebView2.DocumentTitle);
        if (string.IsNullOrEmpty(title))
        {
            VideoTitleText.Text = "";
            VideoTitleText.Visibility = Visibility.Collapsed;
            ToolTipService.SetToolTip(VideoTitleText, null);
            return;
        }
        VideoTitleText.Text = "·  " + title;
        VideoTitleText.Visibility = Visibility.Visible;
        ToolTipService.SetToolTip(VideoTitleText, title);
    }

    private static string CleanVideoTitle(string? documentTitle)
    {
        if (string.IsNullOrWhiteSpace(documentTitle)) return string.Empty;
        var text = documentTitle.Trim();
        const string suffix = " - YouTube";
        if (text.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            text = text[..^suffix.Length].Trim();
        if (text.Equals("YouTube", StringComparison.OrdinalIgnoreCase))
            return string.Empty;
        return text;
    }

    private void RememberPage()
    {
        var url = Browser.CoreWebView2.Source;
        if (!UrlPolicy.IsYouTubePage(url)) return;
        _settings.LastUrl = url;
        SaveSettings();
    }

    private void ApplyTheme()
    {
        Root.RequestedTheme = _settings.Theme switch
        {
            "Light" => ElementTheme.Light,
            "Default" => ElementTheme.Default,
            _ => ElementTheme.Dark
        };
        UpdateCaptionTheme();
        UpdateWebTheme();
    }

    private void UpdateWebTheme()
    {
        if (_closed) return;
        var background = Root.ActualTheme == ElementTheme.Light ? Colors.White : Windows.UI.Color.FromArgb(255, 15, 15, 15);
        BrowserHost.Background = new SolidColorBrush(background);
        Browser.DefaultBackgroundColor = background;
        if (!_ready || _closed) return;
        var core = Browser.CoreWebView2;
        core.Profile.PreferredColorScheme = _settings.Theme switch
        {
            "Light" => CoreWebView2PreferredColorScheme.Light,
            "Dark" => CoreWebView2PreferredColorScheme.Dark,
            _ => CoreWebView2PreferredColorScheme.Auto
        };
        core.PostWebMessageAsJson(YouTubePageStyle.CreateThemeMessage(_settings));
    }

    private void UpdateCaptionTheme()
    {
        if (AppWindowTitleBar.IsCustomizationSupported())
        {
            AppWindow.TitleBar.ButtonBackgroundColor = Colors.Transparent;
            AppWindow.TitleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
            AppWindow.TitleBar.ButtonForegroundColor = Root.ActualTheme == ElementTheme.Light ? Colors.Black : Colors.White;
        }
    }

    private void RestoreWindow()
    {
        var display = _settings.X.HasValue && _settings.Y.HasValue
            ? DisplayArea.GetFromRect(new RectInt32(_settings.X.Value, _settings.Y.Value, _settings.Width, _settings.Height), DisplayAreaFallback.Nearest)
            : DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
        var area = display.WorkArea;
        var width = Math.Min(_settings.Width, area.Width);
        var height = Math.Min(_settings.Height, area.Height);
        var x = Math.Clamp(_settings.X ?? area.X + (area.Width - width) / 2, area.X, area.X + area.Width - width);
        var y = Math.Clamp(_settings.Y ?? area.Y + (area.Height - height) / 2, area.Y, area.Y + area.Height - height);
        AppWindow.MoveAndResize(new RectInt32(x, y, width, height));
        if (_settings.Maximized && AppWindow.Presenter is OverlappedPresenter presenter) presenter.Maximize();
    }

    private void RememberWindow()
    {
        if (AppWindow.Presenter is not OverlappedPresenter presenter) return;
        if (presenter.State == OverlappedPresenterState.Minimized) return;
        _settings.Maximized = presenter.State == OverlappedPresenterState.Maximized;
        if (_settings.Maximized) return;
        _settings.X = AppWindow.Position.X;
        _settings.Y = AppWindow.Position.Y;
        _settings.Width = AppWindow.Size.Width;
        _settings.Height = AppWindow.Size.Height;
    }

    private void ApplyPin()
    {
        if (AppWindow.Presenter is OverlappedPresenter presenter)
            presenter.IsAlwaysOnTop = _settings.AlwaysOnTop;
    }

    private void UpdateFullScreen()
    {
        if (_closed) return;
        var fullScreen = _ready && Browser.CoreWebView2.ContainsFullScreenElement;
        if (_isFullScreen == fullScreen) return;
        if (fullScreen) RememberWindow();
        _isFullScreen = fullScreen;
        AppWindow.SetPresenter(fullScreen ? AppWindowPresenterKind.FullScreen : AppWindowPresenterKind.Overlapped);
        var visibility = fullScreen ? Visibility.Collapsed : Visibility.Visible;
        TitleBar.Visibility = SideBar.Visibility = Toolbar.Visibility = StatusBar.Visibility = visibility;
        if (fullScreen) Notice.IsOpen = false;
        else ApplyPin();
        BrowserHost.CornerRadius = fullScreen ? new CornerRadius(0) : new CornerRadius(10, 0, 0, 0);
    }

    private void FocusSearch()
    {
        SearchBox.Focus(FocusState.Programmatic);
        // AutoSuggestBox preserves the previous query for quick refinement.
    }

    private void GoBack() { if (_ready && Browser.CoreWebView2.CanGoBack) Browser.CoreWebView2.GoBack(); }
    private void GoForward() { if (_ready && Browser.CoreWebView2.CanGoForward) Browser.CoreWebView2.GoForward(); }
    private void Reload()
    {
        if (_ready) Browser.CoreWebView2.Reload();
        else if (!_initializing) Browser_Loaded(Browser, new RoutedEventArgs());
    }

    private async void NavigateButton_Click(object sender, RoutedEventArgs e)
    {
        var url = (string)((Button)sender).Tag;
        if (_ready && UrlPolicy.IsYouTubePage(Browser.CoreWebView2.Source))
        {
            try
            {
                var result = await Browser.CoreWebView2.ExecuteScriptAsync(
                    "window.__ytDesktopNavigation?.navigate(" + JsonSerializer.Serialize(url) + ") ?? false");
                if (result == "true") return;
            }
            catch (Exception ex) { AppLog.Write("In-page navigation unavailable", ex); }
        }
        Navigate(url);
    }
    private void Back_Click(object sender, RoutedEventArgs e) => GoBack();
    private void Forward_Click(object sender, RoutedEventArgs e) => GoForward();
    private void Reload_Click(object sender, RoutedEventArgs e) => Reload();
    private async void Zen_Click(object sender, RoutedEventArgs e)
    {
        if (!_ready || _closed || !UrlPolicy.IsYouTubePage(Browser.CoreWebView2.Source))
        {
            ZenButton.IsChecked = false;
            return;
        }
        try
        {
            var desired = ZenButton.IsChecked == true ? "true" : "false";
            var result = await Browser.CoreWebView2.ExecuteScriptAsync($"window.__ytDesktopShell?.setZenMode({desired}) ?? false");
            ZenButton.IsChecked = result == "true";
        }
        catch (Exception ex)
        {
            AppLog.Write("Toggling zen mode failed", ex);
            ZenButton.IsChecked = false;
        }
    }
    private async void Stats_Click(object sender, RoutedEventArgs e)
    {
        if (!_ready || _closed || !UrlPolicy.IsYouTubePage(Browser.CoreWebView2.Source)) return;
        try
        {
            var json = await Browser.CoreWebView2.ExecuteScriptAsync("window.__ytDesktopShell?.toggleStats() ?? {available:false}");
            using var result = JsonDocument.Parse(json);
            if (!result.RootElement.TryGetProperty("available", out var available) || !available.GetBoolean())
                ShowNotice("暂时无法显示详细统计信息", "请先打开视频并等待播放器加载完成，再点击信息按钮。");
            else
                AppLog.Write("Player stats visible: " + result.RootElement.GetProperty("visible").GetBoolean());
        }
        catch (Exception ex)
        {
            AppLog.Write("Toggling player stats failed", ex);
            ShowNotice("详细统计信息暂不可用", "请刷新视频后重试。");
        }
    }
    private void Pin_Click(object sender, RoutedEventArgs e)
    {
        _settings.AlwaysOnTop = PinButton.IsChecked == true;
        ApplyPin();
        SaveSettings();
    }

    private void SearchBox_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        if (!string.IsNullOrWhiteSpace(args.QueryText)) Navigate(UrlPolicy.SearchOrNavigate(args.QueryText));
    }

    private async void OpenInBrowser_Click(object sender, RoutedEventArgs e) =>
        await OpenExternalAsync(_ready && UrlPolicy.IsExternalWebPage(Browser.CoreWebView2.Source)
            ? Browser.CoreWebView2.Source : UrlPolicy.Home);

    private async Task OpenExternalAsync(string url)
    {
        if (!UrlPolicy.IsExternalWebPage(url)) return;
        try
        {
            if (!await Launcher.LaunchUriAsync(new Uri(url)))
                ShowNotice("无法打开浏览器", "请检查 Windows 默认浏览器设置。");
        }
        catch (Exception ex) { AppLog.Write("Opening browser failed", ex); }
    }

    private async void Settings_Click(object sender, RoutedEventArgs e)
    {
        if (_dialogOpen) return;
        _dialogOpen = true;
        var theme = new ComboBox { Header = "应用外观", HorizontalAlignment = HorizontalAlignment.Stretch };
        theme.Items.Add(new ComboBoxItem { Content = "深色", Tag = "Dark" });
        theme.Items.Add(new ComboBoxItem { Content = "浅色", Tag = "Light" });
        theme.Items.Add(new ComboBoxItem { Content = "跟随系统", Tag = "Default" });
        theme.SelectedIndex = _settings.Theme switch { "Light" => 1, "Default" => 2, _ => 0 };
        var restore = new ToggleSwitch { Header = "启动时继续浏览上次页面", IsOn = _settings.RestoreLastPage };
        var quality = new ComboBox { Header = "默认画质", HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var (label, value) in new[]
        {
            ("最高可用画质", "highest"), ("自动（由 YouTube 决定）", "auto"),
            ("2160p / 4K", "hd2160"), ("1440p", "hd1440"), ("1080p", "hd1080"), ("720p", "hd720")
        })
        {
            var item = new ComboBoxItem { Content = label, Tag = value };
            quality.Items.Add(item);
            if (value == _settings.PreferredQuality) quality.SelectedItem = item;
        }
        var theaterMode = new ToggleSwitch { Header = "默认使用影院模式", IsOn = _settings.DefaultTheaterMode };
        var defaultZen = new ToggleSwitch { Header = "默认进入纯视频专注模式", IsOn = _settings.DefaultZenMode };
        var sponsorBlock = new ToggleSwitch { Header = "SponsorBlock 自动跳过赞助 / 片头片尾", IsOn = _settings.SponsorBlockEnabled };
        var cleanFeed = new ToggleSwitch { Header = "清爽信息流（隐藏首页 Shorts 与推广横幅）", IsOn = _settings.CleanFeedEnabled };
        var autoDisableCc = new ToggleSwitch
        {
            Header = "检测到硬字幕时自动关闭 CC 字幕",
            IsOn = _settings.AutoDisableCcOnHardSub && _hardSubOcr.IsAvailable,
            IsEnabled = _hardSubOcr.IsAvailable
        };
        var hardSubLanguage = new ComboBox
        {
            Header = "硬字幕检测语言",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            IsEnabled = _hardSubOcr.IsAvailable && autoDisableCc.IsOn
        };
        foreach (var (label, value) in new[]
        {
            ("自动（中 / 英 / 日 / 韩）", "auto"),
            ("中文（简 / 繁）", "zh"),
            ("English", "en"),
            ("日本語", "ja"),
            ("한국어", "ko"),
            ("全部语言（自动识别）", "all")
        })
        {
            var item = new ComboBoxItem { Content = label, Tag = value };
            hardSubLanguage.Items.Add(item);
            if (value == _settings.HardSubLanguage) hardSubLanguage.SelectedItem = item;
        }
        autoDisableCc.Toggled += (_, _) => hardSubLanguage.IsEnabled = _hardSubOcr.IsAvailable && autoDisableCc.IsOn;
        var adGuard = new ToggleSwitch { Header = "AdGuard 广告拦截", IsOn = _settings.AdGuardEnabled, IsEnabled = _adGuard.IsAvailable };
        var stack = new StackPanel { Spacing = 22, MinWidth = 340, MaxWidth = 430 };
        stack.Children.Add(quality);
        stack.Children.Add(theaterMode);
        stack.Children.Add(defaultZen);
        stack.Children.Add(sponsorBlock);
        stack.Children.Add(cleanFeed);
        stack.Children.Add(autoDisableCc);
        stack.Children.Add(hardSubLanguage);
        stack.Children.Add(new TextBlock
        {
            Text = _hardSubOcr.IsAvailable
                ? "播放开启 CC 字幕的视频时，使用 Windows 本地离线 OCR 检测画面底部硬字幕，确认后自动关闭 CC 避免重叠（可随时一键恢复）。"
                : "当前系统未安装 Windows OCR 语言包，无法启用硬字幕自动检测。",
            TextWrapping = TextWrapping.Wrap, Opacity = 0.65, FontSize = 12
        });
        stack.Children.Add(new TextBlock
        {
            Text = "SponsorBlock 会在进度条标注赞助与片头片尾区间并自动跳过，跳过后可按 Backspace 撤销。清爽信息流不影响左侧栏的 Shorts 入口。",
            TextWrapping = TextWrapping.Wrap, Opacity = 0.65, FontSize = 12
        });
        stack.Children.Add(new TextBlock
        {
            Text = "保存后立即应用到当前视频，并在切换视频时生效。指定画质不可用时选用较低的可用档位；最高画质取决于视频本身与播放器支持。",
            TextWrapping = TextWrapping.Wrap, Opacity = 0.65, FontSize = 12
        });
        stack.Children.Add(theme);
        stack.Children.Add(restore);
        stack.Children.Add(new TextBlock
        {
            Text = "外观设置同时应用于原生界面与 YouTube 网页，保存后立即生效。“跟随系统”会自动响应 Windows 主题变化。",
            TextWrapping = TextWrapping.Wrap, Opacity = 0.65, FontSize = 12
        });
        stack.Children.Add(adGuard);
        stack.Children.Add(new TextBlock
        {
            Text = _adGuard.Status + "\n使用 AdGuard 官方 MV3 扩展。保存开关后自动刷新页面；内置过滤器与白名单可在 AdGuard 设置中调整。当前引擎的自定义脚本规则功能受限。",
            TextWrapping = TextWrapping.Wrap, FontSize = 12, Opacity = 0.7
        });
        ContentDialog? dialog = null;
        var openMembership = false;
        var openAdGuard = false;
        var openAccount = false;
        var switchAccount = false;
        var signOut = false;
        var adGuardButton = new Button { Content = "打开 AdGuard 设置", IsEnabled = _adGuard.IsEnabled };
        adGuardButton.Click += (_, _) => { openAdGuard = true; dialog?.Hide(); };
        stack.Children.Add(adGuardButton);
        var accountRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var accountPageBtn = new Button { Content = "打开账号页面" };
        accountPageBtn.Click += (_, _) => { openAccount = true; dialog?.Hide(); };
        var switchAccountBtn = new Button { Content = "切换账号" };
        switchAccountBtn.Click += (_, _) => { switchAccount = true; dialog?.Hide(); };
        var signOutBtn = new Button { Content = "退出登录" };
        signOutBtn.Click += (_, _) => { signOut = true; dialog?.Hide(); };
        accountRow.Children.Add(accountPageBtn);
        accountRow.Children.Add(switchAccountBtn);
        accountRow.Children.Add(signOutBtn);
        stack.Children.Add(accountRow);
        stack.Children.Add(new TextBlock
        {
            Text = "本应用使用独立的登录配置。浏览器的 Premium 会员登录状态不会自动同步；YouTube 广告的拦截效果也会随网站和过滤规则更新而变化。",
            TextWrapping = TextWrapping.Wrap, FontSize = 13
        });
        var membershipButton = new Button { Content = "查看当前账号的 Premium 状态" };
        membershipButton.Click += (_, _) => { openMembership = true; dialog?.Hide(); };
        stack.Children.Add(membershipButton);
        var folderButton = new Button { Content = "打开应用数据文件夹" };
        folderButton.Click += async (_, _) =>
        {
            try { await Launcher.LaunchFolderPathAsync(AppPaths.DataDirectory); }
            catch (Exception ex) { AppLog.Write("Opening data folder failed", ex); }
        };
        stack.Children.Add(folderButton);
        stack.Children.Add(new TextBlock
        {
            Text = $"{GetVersionDisplay()} · WinUI 3\n个人原型，与 Google / YouTube 官方无关联。",
            TextWrapping = TextWrapping.Wrap, FontSize = 11, Opacity = 0.5
        });
        dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot, RequestedTheme = Root.RequestedTheme,
            Title = "设置", Content = new ScrollViewer
            {
                Content = stack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                MaxHeight = Math.Clamp(Root.XamlRoot.Size.Height - 240, 180, 650)
            },
            PrimaryButtonText = "保存", CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary
        };
        try
        {
            if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            {
                _settings.Theme = (string)((ComboBoxItem)theme.SelectedItem).Tag;
                _settings.RestoreLastPage = restore.IsOn;
                _settings.PreferredQuality = (string)((ComboBoxItem)quality.SelectedItem).Tag;
                _settings.DefaultTheaterMode = theaterMode.IsOn;
                _settings.DefaultZenMode = defaultZen.IsOn;
                var sponsorBlockChanged = _settings.SponsorBlockEnabled != sponsorBlock.IsOn;
                _settings.SponsorBlockEnabled = sponsorBlock.IsOn;
                _settings.CleanFeedEnabled = cleanFeed.IsOn;
                var hardSubLang = (string)((ComboBoxItem)hardSubLanguage.SelectedItem).Tag;
                var hardSubChanged = _settings.AutoDisableCcOnHardSub != autoDisableCc.IsOn || _settings.HardSubLanguage != hardSubLang;
                _settings.AutoDisableCcOnHardSub = autoDisableCc.IsOn;
                _settings.HardSubLanguage = hardSubLang;
                if (hardSubChanged) _hardSubTracker.Reset();
                var adGuardChanged = _settings.AdGuardEnabled != adGuard.IsOn;
                _settings.AdGuardEnabled = adGuard.IsOn;
                ApplyTheme();
                SaveSettings();
                await ApplyPlaybackPreferencesAsync();
                if (sponsorBlockChanged && _settings.SponsorBlockEnabled && _ready &&
                    UrlPolicy.TryExtractVideoId(Browser.CoreWebView2.Source, out var currentVideoId))
                {
                    _ = RefreshSponsorBlockAsync(currentVideoId);
                }
                if (adGuardChanged)
                {
                    try
                    {
                        var page = Browser.CoreWebView2.Source;
                        await _adGuard.SetEnabledAsync(_settings.AdGuardEnabled);
                        if (_settings.AdGuardEnabled)
                        {
                            await PrepareAdGuardAsync();
                            await FinishAdGuardBootstrapAsync(UrlPolicy.IsInAppPage(page) ? page : UrlPolicy.Home);
                        }
                        else Reload();
                    }
                    catch (Exception ex)
                    {
                        AppLog.Write("Changing AdGuard state failed", ex);
                        ShowNotice("AdGuard 开关暂未生效", "设置已保存，请重启应用后重试。");
                    }
                }
            }
            else if (openAccount) Navigate(UrlPolicy.Account);
            else if (switchAccount) SwitchAccount();
            else if (openMembership) Navigate("https://www.youtube.com/paid_memberships");
            else if (openAdGuard && _environment is not null && _adGuard.OptionsUrl is not null)
            {
                if (_adGuardWindow is null)
                {
                    _adGuardWindow = new AdGuardWindow(_environment, _adGuard);
                    _adGuardWindow.Closed += (_, _) => _adGuardWindow = null;
                }
                _adGuardWindow.Activate();
            }
        }
        finally { _dialogOpen = false; }
        if (signOut) await ConfirmAndSignOutAsync();
    }

    private void AccountPage_Click(object sender, RoutedEventArgs e) => Navigate(UrlPolicy.Account);

    private void SwitchAccount_Click(object sender, RoutedEventArgs e) => SwitchAccount();

    private async void SignOut_Click(object sender, RoutedEventArgs e) => await ConfirmAndSignOutAsync();

    private void SwitchAccount() => Navigate(UrlPolicy.SwitchAccount);

    private async Task ConfirmAndSignOutAsync()
    {
        if (!_ready || _closed || _dialogOpen || Root.XamlRoot is null) return;
        _dialogOpen = true;
        var confirmed = false;
        try
        {
            var confirm = new ContentDialog
            {
                XamlRoot = Root.XamlRoot,
                RequestedTheme = Root.RequestedTheme,
                Title = "退出登录",
                Content = "确定要退出当前 YouTube 账号吗？\n将清除应用内的 YouTube 与 Google 登录会话，不会影响 AdGuard 配置或本地偏好设置。",
                PrimaryButtonText = "退出登录",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Close
            };
            confirmed = await confirm.ShowAsync() == ContentDialogResult.Primary;
        }
        finally { _dialogOpen = false; }

        if (!confirmed || !_ready || _closed) return;
        try
        {
            var cookieManager = Browser.CoreWebView2.CookieManager;
            var cookies = await cookieManager.GetCookiesAsync(null);
            foreach (var cookie in cookies)
            {
                var domain = cookie.Domain.ToLowerInvariant();
                if (domain.Contains("youtube", StringComparison.Ordinal) ||
                    domain.Contains("google", StringComparison.Ordinal) ||
                    domain.Contains("youtu.be", StringComparison.Ordinal) ||
                    domain.Contains("gstatic", StringComparison.Ordinal))
                {
                    cookieManager.DeleteCookie(cookie);
                }
            }
            AppLog.Write("Signed out of YouTube account");
            Navigate(UrlPolicy.Home);
            ShowNotice("已退出登录", "已清除应用内的 YouTube / Google 登录会话。");
        }
        catch (Exception ex)
        {
            AppLog.Write("Signing out failed", ex);
            ShowNotice("退出登录失败", "请重试，或在应用数据目录中清理 WebView2 会话。");
        }
    }

    private void AddAccelerator(VirtualKey key, VirtualKeyModifiers modifiers, Action action)
    {
        var accelerator = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
        accelerator.Invoked += (_, args) => { action(); args.Handled = true; };
        Root.KeyboardAccelerators.Add(accelerator);
    }

    private void ShowNotice(string title, string message, InfoBarSeverity severity = InfoBarSeverity.Warning)
    {
        if (_closed) return;
        Notice.Title = title;
        Notice.Message = message;
        Notice.Severity = severity;
        Notice.IsOpen = true;
    }

    private void SaveSettings()
    {
        try { _settings.Save(AppPaths.SettingsFile); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { AppLog.Write("Saving settings failed", ex); }
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        if (!_isFullScreen) RememberWindow();
        SaveSettings();
        _closed = true;
        _sponsorBlockCts?.Cancel();
        _adGuardWindow?.Close();
        Browser.Close();
        AppLog.Write("Application closed");
    }

    private static string GetVersionDisplay()
    {
        var assembly = typeof(MainWindow).Assembly;
        var version = System.Reflection.CustomAttributeExtensions
            .GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>(assembly)?
            .InformationalVersion
            ?? assembly.GetName().Version?.ToString(3)
            ?? "0.0.0";
        var buildStamp = System.Reflection.CustomAttributeExtensions
            .GetCustomAttributes<System.Reflection.AssemblyMetadataAttribute>(assembly)
            .FirstOrDefault(a => a.Key == "BuildStamp")?.Value;
        return string.IsNullOrWhiteSpace(buildStamp)
            ? $"DouTube {version}"
            : $"DouTube {version} ({buildStamp})";
    }

    private const string KeyboardScript = """
        (() => {
            if (window.top !== window) return;
            window.addEventListener('keydown', event => {
                if (!event.isTrusted) return;
                let command;
                if (event.key === 'F11') {
                    event.preventDefault();
                    event.stopImmediatePropagation();
                    return;
                }
                if (event.ctrlKey && !event.altKey && ['l', 'k'].includes(event.key.toLowerCase())) command = 'search';
                else if (event.ctrlKey && !event.altKey && event.key.toLowerCase() === 'r') command = 'reload';
                else if (event.altKey && event.key === 'ArrowLeft') command = 'back';
                else if (event.altKey && event.key === 'ArrowRight') command = 'forward';
                if (command) {
                    event.preventDefault();
                    event.stopImmediatePropagation();
                    window.chrome.webview.postMessage('shell:' + command);
                }
            }, true);
        })();
        """;
}

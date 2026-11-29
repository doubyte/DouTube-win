using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using Windows.Graphics;
using Windows.System;
using DouTube.Services;

namespace DouTube;

public sealed class AdGuardWindow : Window
{
    private readonly WebView2 _browser = new();
    private readonly CoreWebView2Environment _environment;
    private readonly AdGuardExtensionManager _adGuard;
    private bool _closed;

    public AdGuardWindow(CoreWebView2Environment environment, AdGuardExtensionManager adGuard)
    {
        _environment = environment;
        _adGuard = adGuard;
        Title = $"AdGuard {AdGuardPackage.ReleaseVersion} · DouTube";
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "App.ico"));
        AppWindow.Resize(new SizeInt32(1040, 800));
        Content = _browser;
        _browser.Loaded += BrowserLoaded;
        Closed += (_, _) => { _closed = true; _browser.Close(); };
    }

    private async void BrowserLoaded(object sender, RoutedEventArgs args)
    {
        try
        {
            await _browser.EnsureCoreWebView2Async(_environment);
            if (_closed) return;
            var core = _browser.CoreWebView2;
            core.Settings.IsStatusBarEnabled = false;
            core.NavigationStarting += async (_, e) =>
            {
                if (_adGuard.IsExtensionPage(e.Uri)) return;
                e.Cancel = true;
                if (e.IsUserInitiated && UrlPolicy.IsExternalWebPage(e.Uri)) await Launcher.LaunchUriAsync(new Uri(e.Uri));
            };
            core.NewWindowRequested += async (_, e) =>
            {
                e.Handled = true;
                if (_adGuard.IsExtensionPage(e.Uri)) core.Navigate(e.Uri);
                else if (e.IsUserInitiated && UrlPolicy.IsExternalWebPage(e.Uri)) await Launcher.LaunchUriAsync(new Uri(e.Uri));
            };
            core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
            core.Navigate(_adGuard.OptionsUrl!);
        }
        catch (Exception ex)
        {
            AppLog.Write("Opening AdGuard settings failed", ex);
            if (!_closed) Content = new TextBlock { Text = "AdGuard 设置暂时无法打开，请关闭此窗口后重试。", Margin = new Thickness(24) };
        }
    }
}

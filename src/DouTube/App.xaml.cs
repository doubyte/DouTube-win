using Microsoft.UI.Xaml;
using DouTube.Services;

namespace DouTube;

public partial class App : Application
{
    private Window? _window;

    public App()
    {
        InitializeComponent();
        UnhandledException += (_, args) => AppLog.Write("Unhandled exception: " + args.Message, args.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            AppLog.Write("Fatal exception", args.ExceptionObject as Exception);
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        AppIdentity.Initialize();
        AppLog.Write("Application started");
        _window = new MainWindow();
        _window.Activate();
    }
}

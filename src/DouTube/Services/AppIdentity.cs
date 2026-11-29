using System.Runtime.InteropServices;

namespace DouTube.Services;

internal static class AppIdentity
{
    // Matches the portable shortcut so taskbar grouping survives moving the app.
    public const string AppUserModelId = "DouTube.App";

    public static void Initialize()
    {
        uint length = 0;
        const int NoPackageIdentity = 15700;
        if (GetCurrentPackageFullName(ref length, IntPtr.Zero) != NoPackageIdentity) return;
        var result = SetCurrentProcessExplicitAppUserModelID(AppUserModelId);
        if (result < 0) AppLog.Write($"Setting taskbar identity failed: 0x{result:X8}");
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetCurrentPackageFullName(ref uint length, IntPtr packageFullName);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SetCurrentProcessExplicitAppUserModelID(string appId);
}

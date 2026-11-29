namespace DouTube.Services;

public static class AppPaths
{
    public static string DataDirectory { get; } = CreateDataDirectory();
    public static string SettingsFile => Path.Combine(DataDirectory, "settings.json");
    public static string ProfileDirectory => Path.Combine(DataDirectory, "WebView2");
    public static string LogFile => Path.Combine(DataDirectory, "app.log");

    private static string CreateDataDirectory()
    {
        var overridePath = Environment.GetEnvironmentVariable("DOUTUBE_DATA_ROOT");
        var path = string.IsNullOrWhiteSpace(overridePath)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DouTube")
            : Path.GetFullPath(overridePath);
        Directory.CreateDirectory(path);
        return path;
    }
}

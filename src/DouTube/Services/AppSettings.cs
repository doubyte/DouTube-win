using System.Text.Json;

namespace DouTube.Services;

public sealed class AppSettings
{
    public string Theme { get; set; } = "Dark";
    public bool AlwaysOnTop { get; set; }
    public bool RestoreLastPage { get; set; } = true;
    public string PreferredQuality { get; set; } = "highest";
    public bool DefaultTheaterMode { get; set; } = true;
    public bool DefaultZenMode { get; set; }
    public bool AdGuardEnabled { get; set; } = true;
    public bool SponsorBlockEnabled { get; set; } = true;
    public bool CleanFeedEnabled { get; set; } = true;
    public bool AutoDisableCcOnHardSub { get; set; } = true;
    public string HardSubLanguage { get; set; } = "auto";
    public string LastUrl { get; set; } = UrlPolicy.Home;
    public int Width { get; set; } = 1360;
    public int Height { get; set; } = 900;
    public int? X { get; set; }
    public int? Y { get; set; }
    public bool Maximized { get; set; }

    public static AppSettings Load(string path)
    {
        try
        {
            var settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path)) ?? new();
            if (settings.Theme is not ("Default" or "Light" or "Dark")) settings.Theme = "Dark";
            if (settings.PreferredQuality is not ("highest" or "auto" or "hd2160" or "hd1440" or "hd1080" or "hd720"))
                settings.PreferredQuality = "highest";
            if (settings.HardSubLanguage is not ("auto" or "zh" or "en" or "ja" or "ko" or "all"))
                settings.HardSubLanguage = "auto";
            if (!UrlPolicy.IsYouTubePage(settings.LastUrl)) settings.LastUrl = UrlPolicy.Home;
            settings.Width = Math.Clamp(settings.Width, 900, 7680);
            settings.Height = Math.Clamp(settings.Height, 600, 4320);
            return settings;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return new();
        }
    }

    public void Save(string path)
    {
        var parent = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(parent);
        var temporaryPath = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
        }
    }
}

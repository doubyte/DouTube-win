using System.Text.Json;

namespace DouTube.Services;

internal static class YouTubePageStyle
{
    public static string Script { get; } = ReadScript();

    public static string CreateScript(AppSettings settings) =>
        Script.Replace("__YTDESKTOP_PREFERENCES__", JsonSerializer.Serialize(new
        {
            quality = settings.PreferredQuality,
            theater = settings.DefaultTheaterMode,
            defaultZen = settings.DefaultZenMode,
            theme = settings.Theme,
            sponsorBlock = settings.SponsorBlockEnabled,
            cleanFeed = settings.CleanFeedEnabled,
            autoDisableCcOnHardSub = settings.AutoDisableCcOnHardSub
        }), StringComparison.Ordinal);

    public static string CreateMessage(AppSettings settings) => JsonSerializer.Serialize(new
    {
        type = "ytdesktop:playback-preferences",
        quality = settings.PreferredQuality,
        theater = settings.DefaultTheaterMode,
        defaultZen = settings.DefaultZenMode,
        theme = settings.Theme,
        sponsorBlock = settings.SponsorBlockEnabled,
        cleanFeed = settings.CleanFeedEnabled,
        autoDisableCcOnHardSub = settings.AutoDisableCcOnHardSub
    });

    public static string CreateThemeMessage(AppSettings settings) => JsonSerializer.Serialize(new
    {
        type = "ytdesktop:theme",
        theme = settings.Theme
    });

    public static string CreateSponsorBlockMessage(string videoId, bool enabled, IReadOnlyList<SponsorSegment> segments) =>
        JsonSerializer.Serialize(new
        {
            type = "ytdesktop:sponsorblock",
            videoId,
            enabled,
            segments = segments.Select(s => new
            {
                uuid = s.Uuid,
                category = s.Category,
                label = s.DisplayCategory,
                start = s.StartTime,
                end = s.EndTime
            })
        });

    public static string CreateHardSubDetectedMessage(string videoId) => JsonSerializer.Serialize(new
    {
        type = "ytdesktop:hardsub-detected",
        videoId
    });

    private static string ReadScript()
    {
        var scripts = new List<string>();
        foreach (var name in new[] { "PlaybackPreferences", "SiteNavigation", "YouTubeShell" })
        {
            using var stream = typeof(YouTubePageStyle).Assembly.GetManifestResourceStream($"DouTube.Web.{name}.js")
                ?? throw new InvalidOperationException("YouTube page customization resource is missing.");
            using var reader = new StreamReader(stream);
            scripts.Add(reader.ReadToEnd());
        }
        return string.Join(Environment.NewLine, scripts);
    }
}

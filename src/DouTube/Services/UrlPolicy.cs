namespace DouTube.Services;

public static class UrlPolicy
{
    public const string Home = "https://www.youtube.com/";
    public const string Account = "https://www.youtube.com/account";
    public const string SwitchAccount = "https://accounts.google.com/AccountChooser?service=youtube&continue=https%3A%2F%2Fwww.youtube.com%2F";
    public const string SignIn = "https://accounts.google.com/ServiceLogin?service=youtube&continue=https%3A%2F%2Fwww.youtube.com%2F";

    public static bool IsYouTubePage(string? value) =>
        TryHttps(value, out var uri) && (IsDomain(uri.Host, "youtube.com") || uri.Host == "youtu.be");

    public static bool IsInAppPage(string? value) => IsYouTubePage(value) ||
        (TryHttps(value, out var uri) && uri.Host is "accounts.google.com" or "consent.google.com");

    public static bool IsExternalWebPage(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
        string.IsNullOrEmpty(uri.UserInfo) && uri.Scheme is "https" or "http";

    public static string SearchOrNavigate(string input)
    {
        var text = input.Trim();
        if (IsYouTubePage(text)) return text;
        if (IsYouTubePage("https://" + text)) return "https://" + text;
        return "https://www.youtube.com/results?search_query=" + Uri.EscapeDataString(text);
    }

    public static string StartupUrl(AppSettings settings) =>
        settings.RestoreLastPage && IsYouTubePage(settings.LastUrl) ? settings.LastUrl : Home;

    public static bool TryExtractVideoId(string? url, out string videoId)
    {
        videoId = string.Empty;
        if (!IsYouTubePage(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;

        if (uri.Host.Equals("youtu.be", StringComparison.OrdinalIgnoreCase))
        {
            var id = uri.AbsolutePath.Trim('/');
            if (IsValidVideoId(id)) { videoId = id; return true; }
            return false;
        }

        if (!uri.AbsolutePath.Equals("/watch", StringComparison.OrdinalIgnoreCase)) return false;
        foreach (var pair in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = pair.Split('=', 2);
            if (parts.Length == 2 && parts[0].Equals("v", StringComparison.OrdinalIgnoreCase))
            {
                var candidate = Uri.UnescapeDataString(parts[1]);
                if (IsValidVideoId(candidate)) { videoId = candidate; return true; }
            }
        }
        return false;
    }

    public static bool IsValidVideoId(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length is < 8 or > 20) return false;
        foreach (var ch in value)
        {
            if (!char.IsLetterOrDigit(ch) && ch is not ('-' or '_')) return false;
        }
        return true;
    }

    private static bool TryHttps(string? value, out Uri uri)
    {
        if (Uri.TryCreate(value, UriKind.Absolute, out var parsed) && parsed.Scheme == "https" &&
            parsed.IsDefaultPort && string.IsNullOrEmpty(parsed.UserInfo))
        {
            uri = parsed;
            return true;
        }
        uri = null!;
        return false;
    }

    private static bool IsDomain(string host, string domain) =>
        host.Equals(domain, StringComparison.OrdinalIgnoreCase) ||
        host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase);
}

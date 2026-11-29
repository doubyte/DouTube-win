using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DouTube.Services;

public sealed record SponsorSegment(
    string Uuid,
    string Category,
    double StartTime,
    double EndTime)
{
    public string DisplayCategory => Category switch
    {
        "sponsor" => "赞助商广告",
        "selfpromo" => "自我推广",
        "intro" => "片头",
        "outro" => "片尾",
        "interaction" => "求关注/互动",
        _ => "跳过片段"
    };
}

public sealed class SponsorBlockService
{
    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(5)
    };

    static SponsorBlockService()
    {
        Http.DefaultRequestHeaders.UserAgent.ParseAdd("DouTube/0.2.0");
    }

    public async Task<IReadOnlyList<SponsorSegment>> FetchSegmentsAsync(string videoId, CancellationToken cancellationToken)
    {
        if (!UrlPolicy.IsValidVideoId(videoId)) return Array.Empty<SponsorSegment>();
        try
        {
            var prefix = ComputeHashPrefix(videoId);
            var url = $"https://sponsor.ajay.app/api/skipSegments/{prefix}?categories=%5B%22sponsor%22%2C%22selfpromo%22%2C%22intro%22%2C%22outro%22%2C%22interaction%22%5D";
            using var response = await Http.GetAsync(url, cancellationToken);
            if (response.StatusCode == HttpStatusCode.NotFound) return Array.Empty<SponsorSegment>();
            if (!response.IsSuccessStatusCode) return Array.Empty<SponsorSegment>();
            var json = await response.Content.ReadAsStringAsync(cancellationToken);
            return ParseResponse(json, videoId);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            AppLog.Write("SponsorBlock lookup failed: " + ex.Message);
            return Array.Empty<SponsorSegment>();
        }
    }

    public static string ComputeHashPrefix(string videoId)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(videoId));
        return Convert.ToHexString(hash, 0, 2).ToLowerInvariant();
    }

    public static IReadOnlyList<SponsorSegment> ParseResponse(string json, string videoId)
    {
        var result = new List<SponsorSegment>();
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return result;

        foreach (var entry in doc.RootElement.EnumerateArray())
        {
            if (!entry.TryGetProperty("videoID", out var vid) ||
                !string.Equals(vid.GetString(), videoId, StringComparison.Ordinal))
                continue;

            if (!entry.TryGetProperty("segments", out var segments) || segments.ValueKind != JsonValueKind.Array)
                continue;

            foreach (var seg in segments.EnumerateArray())
            {
                if (!seg.TryGetProperty("segment", out var bounds) || bounds.ValueKind != JsonValueKind.Array || bounds.GetArrayLength() < 2)
                    continue;
                var start = bounds[0].GetDouble();
                var end = bounds[1].GetDouble();
                if (end <= start + 0.3) continue;
                var category = seg.TryGetProperty("category", out var cat) ? cat.GetString() ?? "sponsor" : "sponsor";
                var uuid = seg.TryGetProperty("UUID", out var id) ? id.GetString() ?? Guid.NewGuid().ToString("N") : Guid.NewGuid().ToString("N");
                result.Add(new SponsorSegment(uuid, category, start, end));
            }
        }

        return result.OrderBy(s => s.StartTime).ToList();
    }

    public static SponsorSegment? FindSegmentToSkip(
        IReadOnlyList<SponsorSegment> segments,
        double positionSeconds,
        ISet<string> skippedUuids)
    {
        foreach (var segment in segments)
        {
            if (skippedUuids.Contains(segment.Uuid)) continue;
            if (positionSeconds >= segment.StartTime && positionSeconds < segment.EndTime - 0.4)
                return segment;
        }
        return null;
    }
}

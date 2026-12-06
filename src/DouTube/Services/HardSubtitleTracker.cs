using System.Text;

namespace DouTube.Services;

public sealed class HardSubtitleTracker
{
    private string _videoId = string.Empty;
    private string? _firstCandidate;
    private bool _confirmed;

    public void Reset(string? videoId = null)
    {
        _videoId = videoId ?? string.Empty;
        _firstCandidate = null;
        _confirmed = false;
    }

    public bool RecordSample(string videoId, string? rawOcrText, string language = "auto")
    {
        if (string.IsNullOrWhiteSpace(videoId)) return false;
        if (!string.Equals(_videoId, videoId, StringComparison.Ordinal))
            Reset(videoId);
        if (_confirmed) return false;

        var candidate = NormalizeSubtitleCandidate(rawOcrText, language);
        if (candidate is null) return false;

        if (_firstCandidate is null)
        {
            _firstCandidate = candidate;
            return false;
        }

        // Require the subtitle text to change across frames so static watermarks,
        // channel banners, or title cards do not trigger a false positive.
        if (ComputeSimilarity(_firstCandidate, candidate) >= 0.72)
            return false;

        _confirmed = true;
        return true;
    }

    public static string? NormalizeSubtitleCandidate(string? rawText, string language = "auto")
    {
        if (string.IsNullOrWhiteSpace(rawText)) return null;

        var cjkCount = 0;
        var latinCount = 0;
        var letterCount = 0;
        var sb = new StringBuilder(rawText.Length);
        foreach (var ch in rawText)
        {
            if (IsCjk(ch))
            {
                cjkCount++;
                letterCount++;
                sb.Append(ch);
            }
            else if (ch is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z'))
            {
                latinCount++;
                letterCount++;
                sb.Append(char.ToLowerInvariant(ch));
            }
            else if (language == "all" && char.IsLetter(ch))
            {
                letterCount++;
                sb.Append(char.ToLowerInvariant(ch));
            }
        }

        return language switch
        {
            "zh" or "ja" or "ko" => cjkCount >= 3 ? sb.ToString() : null,
            "en" => latinCount >= 8 ? sb.ToString() : null,
            "all" => (cjkCount >= 3 || letterCount >= 8) ? sb.ToString() : null,
            _ => (cjkCount >= 3 || latinCount >= 8) ? sb.ToString() : null
        };
    }

    public static double ComputeSimilarity(string a, string b)
    {
        if (string.Equals(a, b, StringComparison.Ordinal)) return 1.0;
        if (a.Length < 2 || b.Length < 2) return 0.0;

        var bigrams = new Dictionary<string, int>(a.Length);
        for (var i = 0; i < a.Length - 1; i++)
        {
            var bg = a.Substring(i, 2);
            bigrams[bg] = bigrams.TryGetValue(bg, out var count) ? count + 1 : 1;
        }

        var overlap = 0;
        for (var i = 0; i < b.Length - 1; i++)
        {
            var bg = b.Substring(i, 2);
            if (bigrams.TryGetValue(bg, out var count) && count > 0)
            {
                overlap++;
                bigrams[bg] = count - 1;
            }
        }

        return (2.0 * overlap) / ((a.Length - 1) + (b.Length - 1));
    }

    private static bool IsCjk(char ch) =>
        ch is (>= '\u4E00' and <= '\u9FFF')
            or (>= '\u3400' and <= '\u4DBF')
            or (>= '\u3040' and <= '\u30FF')
            or (>= '\uAC00' and <= '\uD7AF');
}

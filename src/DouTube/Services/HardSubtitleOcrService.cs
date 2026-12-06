using System.Collections.Concurrent;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace DouTube.Services;

internal sealed class HardSubtitleOcrService
{
    private const int MaxPayloadBytes = 180 * 1024;
    private readonly ConcurrentDictionary<string, OcrEngine?> _engines = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lazy<bool> _available = new(() => CreateEngine("auto") is not null);

    public bool IsAvailable => _available.Value;

    public async Task<string> RecognizeBase64ImageAsync(string base64Image, string language, CancellationToken cancellationToken)
    {
        var key = string.IsNullOrWhiteSpace(language) ? "auto" : language;
        var engine = _engines.GetOrAdd(key, CreateEngine);
        if (engine is null || string.IsNullOrWhiteSpace(base64Image)) return string.Empty;

        byte[] bytes;
        try
        {
            if (base64Image.Length > (MaxPayloadBytes * 4) / 3 + 16) return string.Empty;
            bytes = Convert.FromBase64String(base64Image);
            if (bytes.Length == 0 || bytes.Length > MaxPayloadBytes) return string.Empty;
        }
        catch (FormatException)
        {
            return string.Empty;
        }

        try
        {
            using var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(bytes.AsBuffer()).AsTask(cancellationToken);
            stream.Seek(0);

            var decoder = await BitmapDecoder.CreateAsync(stream).AsTask(cancellationToken);
            using var bitmap = await decoder.GetSoftwareBitmapAsync(
                BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied).AsTask(cancellationToken);

            var result = await engine.RecognizeAsync(bitmap).AsTask(cancellationToken);
            if (result is null || result.Lines.Count == 0) return string.Empty;

            return string.Join(" ", result.Lines.Select(line => line.Text));
        }
        catch (OperationCanceledException)
        {
            return string.Empty;
        }
        catch (Exception ex)
        {
            AppLog.Write("Hard subtitle OCR recognition failed", ex);
            return string.Empty;
        }
    }

    private static OcrEngine? CreateEngine(string language)
    {
        try
        {
            var available = OcrEngine.AvailableRecognizerLanguages;
            Language? match = language switch
            {
                "zh" => FindLanguage(available, "zh-Hans", "zh-Hant", "zh"),
                "en" => FindLanguage(available, "en-US", "en"),
                "ja" => FindLanguage(available, "ja"),
                "ko" => FindLanguage(available, "ko"),
                _ => FindLanguage(available, "zh-Hans", "zh-Hant", "zh")
            };
            if (match is not null)
            {
                var created = OcrEngine.TryCreateFromLanguage(match);
                if (created is not null) return created;
            }

            var profileEngine = OcrEngine.TryCreateFromUserProfileLanguages();
            if (profileEngine is not null)
                return profileEngine;

            var first = available.FirstOrDefault();
            return first is not null ? OcrEngine.TryCreateFromLanguage(first) : null;
        }
        catch (Exception ex)
        {
            AppLog.Write($"Initializing Windows OCR engine failed for language={language}", ex);
            return null;
        }
    }

    private static Language? FindLanguage(IReadOnlyList<Language> available, params string[] prefixes)
    {
        foreach (var prefix in prefixes)
        {
            var found = available.FirstOrDefault(l =>
                l.LanguageTag.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
            if (found is not null) return found;
        }
        return null;
    }
}

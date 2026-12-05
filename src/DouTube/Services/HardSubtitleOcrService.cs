using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace DouTube.Services;

internal sealed class HardSubtitleOcrService
{
    private const int MaxPayloadBytes = 180 * 1024;
    private readonly Lazy<OcrEngine?> _engine = new(CreateEngine);

    public bool IsAvailable => _engine.Value is not null;

    public async Task<string> RecognizeBase64ImageAsync(string base64Image, CancellationToken cancellationToken)
    {
        var engine = _engine.Value;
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

    private static OcrEngine? CreateEngine()
    {
        try
        {
            var available = OcrEngine.AvailableRecognizerLanguages;
            var preferred = available.FirstOrDefault(l =>
                l.LanguageTag.StartsWith("zh-Hans", StringComparison.OrdinalIgnoreCase) ||
                l.LanguageTag.StartsWith("zh-Hant", StringComparison.OrdinalIgnoreCase));
            if (preferred is not null)
                return OcrEngine.TryCreateFromLanguage(preferred);

            var profileEngine = OcrEngine.TryCreateFromUserProfileLanguages();
            if (profileEngine is not null)
                return profileEngine;

            var first = available.FirstOrDefault();
            return first is not null ? OcrEngine.TryCreateFromLanguage(first) : null;
        }
        catch (Exception ex)
        {
            AppLog.Write("Initializing Windows OCR engine failed", ex);
            return null;
        }
    }
}

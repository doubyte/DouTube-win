namespace DouTube.Services;

public static class AppLog
{
    private static readonly object Gate = new();

    public static void Write(string message, Exception? exception = null)
    {
        try
        {
            lock (Gate)
            {
                if (File.Exists(AppPaths.LogFile) && new FileInfo(AppPaths.LogFile).Length > 2_000_000)
                    File.Move(AppPaths.LogFile, AppPaths.LogFile + ".1", overwrite: true);
                File.AppendAllText(AppPaths.LogFile,
                    $"{DateTimeOffset.Now:O} {message}{(exception is null ? "" : " " + exception)}{Environment.NewLine}");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}

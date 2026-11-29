using System.Text.Json;

namespace DouTube.Services;

public static class AdGuardPackage
{
    public const string ReleaseVersion = "5.5.4";
    public const string ManifestVersion = "5.5.4.55";
    public const string OptionsPage = "pages/options.html";

    public static string Prepare(string applicationDirectory, string dataDirectory)
    {
        var source = Path.Combine(applicationDirectory, "Extensions", "AdGuard", ReleaseVersion);
        Validate(source);
        var root = Path.GetFullPath(Path.Combine(dataDirectory, "Extensions", "AdGuard"));
        var destination = Path.Combine(root, ManifestVersion);
        if (Directory.Exists(destination))
        {
            Validate(destination);
            return destination;
        }

        Directory.CreateDirectory(root);
        var staging = Path.Combine(root, "staging-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(staging);
            foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            {
                var target = ResolveFile(staging, Path.GetRelativePath(source, file));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target);
            }
            Validate(staging);
            // Both paths are confined to this application's extension directory.
            if (!IsChild(root, staging) || !IsChild(root, destination))
                throw new InvalidDataException("Invalid AdGuard installation path.");
            Directory.Move(staging, destination);
        }
        finally
        {
            if (IsChild(root, staging) && Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        }
        return destination;
    }

    public static string ResolveFile(string directory, string relativePath)
    {
        if (Path.IsPathRooted(relativePath)) throw new InvalidDataException("An extension path must be relative.");
        var result = Path.GetFullPath(Path.Combine(directory, relativePath));
        if (!IsChild(directory, result)) throw new InvalidDataException("Extension path escapes its directory.");
        return result;
    }

    private static bool IsChild(string directory, string path) =>
        Path.GetFullPath(path).StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)) + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase);

    private static void Validate(string directory)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "manifest.json")));
        var manifest = document.RootElement;
        if (manifest.GetProperty("manifest_version").GetInt32() != 3 ||
            manifest.GetProperty("version").GetString() != ManifestVersion ||
            manifest.GetProperty("options_page").GetString() != OptionsPage ||
            !File.Exists(ResolveFile(directory, OptionsPage)))
            throw new InvalidDataException("The bundled AdGuard extension is incomplete or has an unexpected version.");
    }
}

using System.IO;
using System.Text.Json;

namespace PS4PkgUpdater;

public sealed class AppSettings
{
    public string? OutputFolder { get; set; }
    public string? DownloadFolder { get; set; }
    /// <summary>True = write an updated dump folder instead of building a PKG.</summary>
    public bool DumpFolderOutput { get; set; }

    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PS4PkgUpdater", "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new();
        }
        catch { /* ignore corrupt settings */ }
        return new();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { /* not critical */ }
    }
}

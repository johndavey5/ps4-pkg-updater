using System.IO;
using System.Text.Json;

namespace PS4PkgUpdater;

public sealed class AppSettings
{
    public string? OutputFolder { get; set; }
    public string? DownloadFolder { get; set; }

    /// <summary>What the Build button makes: MergeToPkg, UpdateDumpFiles or DumpToPkg.</summary>
    public string? Mode { get; set; }
    /// <summary>Legacy (v1.2–1.3): true = "Updated dump files only".</summary>
    public bool DumpFolderOutput { get; set; }

    public bool UpdateInPlace { get; set; }
    public bool AutoCheckUpdates { get; set; } = true;
    public bool CheckProSupport { get; set; } = true;
    public bool SaveIconWithOutput { get; set; }
    public bool VerifyOutput { get; set; } = true;
    public bool ShowAdvanced { get; set; }
    public List<string> RecentSources { get; set; } = new();

    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PS4PkgUpdater", "settings.json");

    /// <summary>Set by automation (screenshots, tests) so the user's real settings are never read or written.</summary>
    public static bool InMemoryOnly { get; set; }

    public static AppSettings Load()
    {
        if (InMemoryOnly) return new();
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
        if (InMemoryOnly) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { /* not critical */ }
    }
}

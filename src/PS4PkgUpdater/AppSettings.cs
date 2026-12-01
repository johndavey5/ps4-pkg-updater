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

    /// <summary>"Update dump files" updates the game dump folder itself (default) instead of writing a copy.</summary>
    public bool UpdateInPlace { get; set; } = true;
    /// <summary>Keep the game files an in-place update replaces in "&lt;dump&gt;.backup-before-A&lt;ver&gt;".</summary>
    public bool BackupReplacedFiles { get; set; } = true;
    /// <summary>Settings format version (2 = in-place dump updates are the default).</summary>
    public int SettingsVersion { get; set; } = 2;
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
            {
                var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new();
                if (s.SettingsVersion < 2)
                {
                    // v1.5.1: updating a dump now updates the game folder itself, safely and with a backup.
                    s.UpdateInPlace = true;
                    s.BackupReplacedFiles = true;
                    s.SettingsVersion = 2;
                }
                return s;
            }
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

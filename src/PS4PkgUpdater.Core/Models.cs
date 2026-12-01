namespace PS4PkgUpdater.Core;

/// <summary>Information read from a PS4 PKG's header and param.sfo.</summary>
public sealed class PkgInfo
{
    public required string FilePath { get; init; }
    public long FileSize { get; init; }
    public required string ContentId { get; init; }
    public required string TitleId { get; init; }
    public string Title { get; init; } = "";
    public string Category { get; init; } = "";
    public string AppVersion { get; init; } = "";
    public string Version { get; init; } = "";
    public uint SystemVersion { get; init; }
    public SfoAttributes Attributes { get; init; }
    public byte[]? Icon { get; init; }
    /// <summary>pic1.png — the game's full-screen background art, if present.</summary>
    public byte[]? Background { get; init; }

    /// <summary>Region from the Content ID's service prefix (UP… = USA, EP… = Europe, …).</summary>
    public string Region => ContentId.Length > 0 ? ContentId[0] switch
    {
        'U' => "USA",
        'E' => "Europe",
        'J' => "Japan",
        'H' => "Asia",
        'K' => "Korea",
        'I' => "Internal",
        _ => "",
    } : "";

    /// <summary>True when the PFS image can be decrypted with the publicly known fake-PKG keys.</summary>
    public bool IsFakePkg { get; init; }

    /// <summary>True when this is an already-decrypted dump folder (sce_sys/param.sfo + game files).</summary>
    public bool IsFolder { get; init; }

    /// <summary>True when the app can read the game files (fake PKG or decrypted dump folder).</summary>
    public bool IsReadable => IsFakePkg || IsFolder;
    public bool IsRetailPkg => !IsFakePkg && !IsFolder;

    public string SourceKind => IsFolder ? "Dump folder" : IsFakePkg ? "fPKG" : "Retail";

    public bool IsPs4ProEnhanced => Attributes.HasFlag(SfoAttributes.SupportsNeoMode);
    public bool IsApplication => Category == "gd";
    public bool IsPatch => Category is "gp";

    public string CategoryDescription => Category switch
    {
        "gd" => "Game / Application",
        "gp" => "Game Patch (Update)",
        "ac" => "Additional Content (DLC)",
        _ => string.IsNullOrEmpty(Category) ? "Unknown" : Category,
    };

    public string SystemVersionText => SystemVersion == 0 ? "-" : FormatSystemVersion(SystemVersion);

    internal static string FormatSystemVersion(uint v)
    {
        // 0x05050000 -> 5.05
        var major = (v >> 24) & 0xFF;
        var minor = (v >> 16) & 0xFF;
        return $"{major:X}.{minor:X2}";
    }
}

/// <summary>An update package listed by Sony's update server.</summary>
public sealed class UpdatePackage
{
    public required string Version { get; init; }
    public long Size { get; init; }
    public string ContentId { get; init; } = "";
    public string Digest { get; init; } = "";
    public string ManifestUrl { get; init; } = "";
    public string SystemVersionRaw { get; init; } = "";
    public string Type { get; init; } = "";
    public bool Mandatory { get; init; }
    public IReadOnlyList<UpdatePiece> Pieces { get; set; } = Array.Empty<UpdatePiece>();

    /// <summary>Attributes from the update's param.sfo, if it was probed.</summary>
    public SfoAttributes? Attributes { get; set; }
    public string? AppVersion { get; set; }

    public bool? AddsPs4ProSupport => Attributes?.HasFlag(SfoAttributes.SupportsNeoMode);

    public string SystemVersionText
    {
        get
        {
            if (uint.TryParse(SystemVersionRaw, out var v) && v != 0) return PkgInfo.FormatSystemVersion(v);
            return string.IsNullOrEmpty(SystemVersionRaw) ? "-" : SystemVersionRaw;
        }
    }

    public string SuggestedFileName
    {
        get
        {
            var first = Pieces.FirstOrDefault()?.Url;
            if (first != null)
            {
                var name = Path.GetFileName(new Uri(first).AbsolutePath);
                name = System.Text.RegularExpressions.Regex.Replace(name, @"_\d+\.pkg$", ".pkg", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (name.EndsWith(".pkg", StringComparison.OrdinalIgnoreCase)) return name;
            }
            return $"{(string.IsNullOrEmpty(ContentId) ? "update" : ContentId)}-V{Version.Replace(".", "")}.pkg";
        }
    }
}

/// <summary>One downloadable piece of an update package (PS4 updates are split into ~4 GB parts).</summary>
public sealed record UpdatePiece(string Url, long FileOffset, long FileSize, string HashValue);

/// <summary>Result of querying the update server for a title.</summary>
public sealed class UpdateInfo
{
    public required string TitleId { get; init; }
    public string Title { get; init; } = "";
    public List<UpdatePackage> Packages { get; } = new();
    public UpdatePackage? Latest => Packages
        .OrderByDescending(p => Version.TryParse(p.Version, out var v) ? v : new Version(0, 0))
        .FirstOrDefault();
}

/// <summary>Progress report for long running operations.</summary>
public readonly record struct OperationProgress(string Stage, double Fraction, string? Detail = null,
    long BytesDone = 0, long BytesTotal = 0, double BytesPerSecond = 0);

using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace PS4PkgUpdater.Core;

public sealed class UpdateServerException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Talks to Sony's public PS4 title-update server:
///   https://gs-sec.ww.np.dl.playstation.net/plo/np/{TITLEID}/{HMAC}/{TITLEID}-ver.xml
/// The HMAC is HMAC-SHA256("np_" + TITLEID) with a well-known public key (used by many
/// open-source update checkers, e.g. rusty-psn, PySN).
/// </summary>
public sealed partial class PsnUpdateClient : IDisposable
{
    private static readonly byte[] TitleKey = Convert.FromHexString("AD62E37F905E06BC19593142281C112CEC0E7EC3E97EFDCAEFCDBAAFA6378D84");
    private readonly HttpClient _http;

    public PsnUpdateClient(HttpMessageHandler? handler = null)
    {
        _http = new HttpClient(handler ?? CreateDefaultHandler(), disposeHandler: true)
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("PS4PkgUpdater", "1.0"));
    }

    private static SocketsHttpHandler CreateDefaultHandler() => new()
    {
        AutomaticDecompression = DecompressionMethods.All,
        ConnectTimeout = TimeSpan.FromSeconds(30),
        SslOptions = new SslClientAuthenticationOptions
        {
            // Sony's update hosts present certificates signed by Sony's private CA, which Windows does
            // not trust. Relax validation ONLY for *.playstation.net; everything else is validated normally.
            RemoteCertificateValidationCallback = (sender, cert, chain, errors) =>
                errors == SslPolicyErrors.None ||
                (sender is SslStream { TargetHostName: { } host } && IsSonyHost(host)),
        },
    };

    private static bool IsSonyHost(string host) =>
        host.EndsWith(".playstation.net", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex("^[A-Z]{4}[0-9]{5}$")]
    private static partial Regex TitleIdRegex();

    public static string GetUpdateXmlUrl(string titleId)
    {
        titleId = titleId.Trim().ToUpperInvariant();
        if (!TitleIdRegex().IsMatch(titleId)) throw new ArgumentException($"'{titleId}' is not a valid PS4 title ID (e.g. CUSA00900).");
        var hash = Convert.ToHexString(HMACSHA256.HashData(TitleKey, Encoding.ASCII.GetBytes("np_" + titleId))).ToLowerInvariant();
        return $"https://gs-sec.ww.np.dl.playstation.net/plo/np/{titleId}/{hash}/{titleId}-ver.xml";
    }

    /// <summary>Queries the update server. Returns an UpdateInfo with no packages if the title has no updates.</summary>
    public async Task<UpdateInfo> GetUpdatesAsync(string titleId, CancellationToken ct = default)
    {
        var url = GetUpdateXmlUrl(titleId);
        string xml;
        try
        {
            using var resp = await _http.GetAsync(url, ct).ConfigureAwait(false);
            if (resp.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden)
                return new UpdateInfo { TitleId = titleId };
            resp.EnsureSuccessStatusCode();
            xml = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            throw new UpdateServerException($"Could not contact the PlayStation update server: {ex.Message}", ex);
        }

        var info = ParseUpdateXml(titleId, xml);
        foreach (var pkg in info.Packages.Where(p => !string.IsNullOrEmpty(p.ManifestUrl)))
            pkg.Pieces = await GetPiecesAsync(pkg.ManifestUrl, ct).ConfigureAwait(false);
        return info;
    }

    public static UpdateInfo ParseUpdateXml(string titleId, string xml)
    {
        if (string.IsNullOrWhiteSpace(xml)) return new UpdateInfo { TitleId = titleId };
        XDocument doc;
        try { doc = XDocument.Parse(xml); }
        catch (Exception ex) { throw new UpdateServerException("The update server returned invalid XML.", ex); }

        var root = doc.Root;
        if (root == null || root.Name.LocalName != "titlepatch")
            return new UpdateInfo { TitleId = titleId }; // e.g. <Error><Code>NoSuchKey</Code></Error>

        var info = new UpdateInfo
        {
            TitleId = (string?)root.Attribute("titleid") ?? titleId,
            Title = root.Descendants("paramsfo").Elements("title").Select(e => e.Value.Trim()).FirstOrDefault() ?? "",
        };
        foreach (var tag in root.Elements("tag"))
        {
            var mandatory = string.Equals((string?)tag.Attribute("mandatory"), "true", StringComparison.OrdinalIgnoreCase);
            foreach (var p in tag.Elements("package"))
            {
                info.Packages.Add(new UpdatePackage
                {
                    Version = (string?)p.Attribute("version") ?? "?",
                    Size = long.TryParse((string?)p.Attribute("size"), out var size) ? size : 0,
                    ContentId = (string?)p.Attribute("content_id") ?? "",
                    Digest = (string?)p.Attribute("digest") ?? "",
                    ManifestUrl = (string?)p.Attribute("manifest_url") ?? "",
                    SystemVersionRaw = (string?)p.Attribute("system_ver") ?? "",
                    Type = (string?)p.Attribute("type") ?? "",
                    Mandatory = mandatory,
                });
            }
        }
        return info;
    }

    private async Task<IReadOnlyList<UpdatePiece>> GetPiecesAsync(string manifestUrl, CancellationToken ct)
    {
        try
        {
            var json = await _http.GetStringAsync(manifestUrl, ct).ConfigureAwait(false);
            return ParseManifest(json);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException)
        {
            throw new UpdateServerException($"Could not read the update manifest: {ex.Message}", ex);
        }
    }

    public static IReadOnlyList<UpdatePiece> ParseManifest(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var pieces = new List<UpdatePiece>();
        foreach (var p in doc.RootElement.GetProperty("pieces").EnumerateArray())
        {
            pieces.Add(new UpdatePiece(
                p.GetProperty("url").GetString()!,
                p.GetProperty("fileOffset").GetInt64(),
                p.GetProperty("fileSize").GetInt64(),
                p.TryGetProperty("hashValue", out var h) ? h.GetString() ?? "" : ""));
        }
        return pieces.OrderBy(p => p.FileOffset).ToList();
    }

    /// <summary>
    /// Downloads only the PKG header and param.sfo of an update (a few KB, using HTTP range requests)
    /// to find out whether the update enables PS4 Pro ("NEO") mode — without downloading the whole update.
    /// </summary>
    public async Task<bool> ProbeAsync(UpdatePackage package, CancellationToken ct = default)
    {
        var first = package.Pieces.FirstOrDefault(p => p.FileOffset == 0);
        if (first == null) return false;
        try
        {
            var head = await GetRangeAsync(first.Url, 0, 0x10000, ct).ConfigureAwait(false);
            var loc = PkgInspector.FindEntry(head, 0x1000 /* param.sfo */);
            if (loc == null || loc.Value.Offset + loc.Value.Size > first.FileSize) return false;
            var sfo = await GetRangeAsync(first.Url, loc.Value.Offset, loc.Value.Size, ct).ConfigureAwait(false);
            var (attrs, appVer) = PkgInspector.ParseSfo(sfo);
            package.Attributes = attrs;
            package.AppVersion = appVer;
            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or EndOfStreamException or ArgumentException)
        {
            return false;
        }
    }

    private async Task<byte[]> GetRangeAsync(string url, long offset, int length, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Range = new RangeHeaderValue(offset, offset + length - 1);
        using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        await using var s = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        if (resp.StatusCode != HttpStatusCode.PartialContent && offset > 0)
        {
            // Server ignored the Range header; skip ahead manually (bounded to avoid huge downloads).
            if (offset > 64 * 1024 * 1024) throw new IOException("Server does not support range requests.");
            await SkipAsync(s, offset, ct).ConfigureAwait(false);
        }
        var buf = new byte[length];
        var read = 0;
        while (read < length)
        {
            var n = await s.ReadAsync(buf.AsMemory(read), ct).ConfigureAwait(false);
            if (n == 0) break;
            read += n;
        }
        return read == length ? buf : buf[..read];
    }

    private static async Task SkipAsync(Stream s, long count, CancellationToken ct)
    {
        var tmp = new byte[81920];
        while (count > 0)
        {
            var n = await s.ReadAsync(tmp.AsMemory(0, (int)Math.Min(tmp.Length, count)), ct).ConfigureAwait(false);
            if (n == 0) throw new EndOfStreamException();
            count -= n;
        }
    }

    /// <summary>
    /// Downloads every piece of the update and joins them into a single PKG file.
    /// Already completed pieces are skipped when resuming (tracked in a ".progress" sidecar file).
    /// Each piece is verified against its SHA-1/SHA-256 hash from the manifest.
    /// </summary>
    public async Task<string> DownloadAsync(UpdatePackage package, string outputDirectory,
        IProgress<OperationProgress>? progress = null, CancellationToken ct = default)
    {
        if (package.Pieces.Count == 0) throw new UpdateServerException("This update has no downloadable pieces.");
        Directory.CreateDirectory(outputDirectory);
        var outPath = Path.Combine(outputDirectory, package.SuggestedFileName);
        var progressPath = outPath + ".progress";
        var done = File.Exists(progressPath)
            ? File.ReadAllLines(progressPath).Select(l => long.TryParse(l, out var o) ? o : -1).ToHashSet()
            : new HashSet<long>();
        if (!File.Exists(outPath)) done.Clear();

        var total = package.Pieces.Sum(p => p.FileSize);
        long completed = package.Pieces.Where(p => done.Contains(p.FileOffset)).Sum(p => p.FileSize);

        await using (var file = new FileStream(outPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read, 1 << 20, useAsync: true))
        {
            if (file.Length < total) file.SetLength(total);
            var index = 0;
            foreach (var piece in package.Pieces)
            {
                index++;
                if (done.Contains(piece.FileOffset)) continue;
                for (var attempt = 1; ; attempt++)
                {
                    try
                    {
                        await DownloadPieceAsync(piece, file, completed, total, index, package.Pieces.Count, progress, ct).ConfigureAwait(false);
                        break;
                    }
                    catch (Exception ex) when (attempt < 4 && ex is HttpRequestException or IOException or UpdateServerException && !ct.IsCancellationRequested)
                    {
                        progress?.Report(new OperationProgress("Downloading", (double)completed / total, $"Retrying part {index} ({ex.Message})"));
                        await Task.Delay(TimeSpan.FromSeconds(2 * attempt), ct).ConfigureAwait(false);
                    }
                }
                completed += piece.FileSize;
                await File.AppendAllTextAsync(progressPath, piece.FileOffset + Environment.NewLine, ct).ConfigureAwait(false);
            }
        }
        File.Delete(progressPath);
        progress?.Report(new OperationProgress("Download complete", 1));
        return outPath;
    }

    private async Task DownloadPieceAsync(UpdatePiece piece, FileStream file, long completedBefore, long total,
        int index, int count, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        using var resp = await _http.GetAsync(piece.Url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        await using var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);

        using var hash = piece.HashValue.Length switch
        {
            40 => IncrementalHash.CreateHash(HashAlgorithmName.SHA1),
            64 => IncrementalHash.CreateHash(HashAlgorithmName.SHA256),
            _ => null,
        };

        file.Position = piece.FileOffset;
        var buffer = new byte[1 << 20];
        long got = 0;
        var lastReport = DateTime.MinValue;
        var started = DateTime.UtcNow;
        int n;
        while ((n = await src.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            if (got + n > piece.FileSize) throw new UpdateServerException($"Part {index} is larger than expected.");
            await file.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
            hash?.AppendData(buffer, 0, n);
            got += n;
            if ((DateTime.UtcNow - lastReport).TotalMilliseconds > 250)
            {
                lastReport = DateTime.UtcNow;
                var speed = got / Math.Max(0.001, (DateTime.UtcNow - started).TotalSeconds);
                progress?.Report(new OperationProgress("Downloading", (double)(completedBefore + got) / total,
                    $"Part {index}/{count} · {Format.Bytes(completedBefore + got)} of {Format.Bytes(total)} · {Format.Bytes((long)speed)}/s",
                    completedBefore + got, total, speed));
            }
        }
        if (got != piece.FileSize) throw new IOException($"Part {index} ended early ({got} of {piece.FileSize} bytes).");
        if (hash != null && !Convert.ToHexString(hash.GetHashAndReset()).Equals(piece.HashValue, StringComparison.OrdinalIgnoreCase))
            throw new UpdateServerException($"Part {index} failed hash verification.");
        await file.FlushAsync(ct).ConfigureAwait(false);
    }

    public void Dispose() => _http.Dispose();
}

public static class Format
{
    public static string Bytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double v = bytes;
        var u = 0;
        while (v >= 1024 && u < units.Length - 1) { v /= 1024; u++; }
        return u == 0 ? $"{bytes} B" : $"{v:0.##} {units[u]}";
    }
}

// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AmericasLauncher.Services;

/// <summary>
/// Downloads, parses, and caches the Leonida interactive map data from Kindeeer/Local-Interactive (GPL-3.0-or-later)
/// so the Maps page works completely offline without launching the game.
/// </summary>
public static class LocalMapService
{
    public const string RepoUrl = "https://github.com/Kindeeer/Local-Interactive";
    public const string DataReleaseTag = "v7.0.0";
    private const string RawBase = $"https://raw.githubusercontent.com/Kindeeer/Local-Interactive/{DataReleaseTag}/crates/larp-achievements/src/map/";

    public const float WorldEdge = 16384.0f;
    public const float WorldSpan = WorldEdge * 2.0f;
    public const int TileSize = 256;
    public const int MaxZoomLevel = 5;

    private static readonly (string Remote, string Local, long ApproxBytes)[] RequiredFiles =
    [
        ("places.txt", "places.txt", 624_793),
        ("codes.txt", "codes.txt", 17_762),
        ("names-en.txt", "names-en.txt", 915_609),
        ("names-tr.txt", "names-tr.txt", 1_039_839),
        ("map.bin", "map.bin", 17_050_496),
    ];

    public static string DataDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AmericasLauncher", "maps");

    private static string ProgressPath => Path.Combine(DataDir, "progress.json");

    /// <summary>
    /// Returns the isolated progress file path for the given runner ID.
    /// Empty/null represents "Local (offline)" and uses progress-local.json so it never shares
    /// data with any runner or legacy merged progress.json files.
    /// </summary>
    private static string GetProgressPath(string? runnerId)
    {
        if (string.IsNullOrWhiteSpace(runnerId))
            return Path.Combine(DataDir, "progress-local.json");
        var safe = new string(runnerId.Trim().ToLowerInvariant()
            .Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_').ToArray());
        return Path.Combine(DataDir, $"progress-{safe}.json");
    }

    public static string MapBinPath => Path.Combine(DataDir, "map.bin");

    public static bool IsInstalled =>
        RequiredFiles.All(f => File.Exists(Path.Combine(DataDir, f.Local))) && File.Exists(PhotoPackPath);

    // Note: v6.0.0/v7.0.0 local_achievements.pak stores raw AV1 OBU frames, which WPF BitmapImage
    // cannot decode natively. Keep the v5.0.0 JPEG pack for built-in offline photo rendering.
    public const string PhotoPackUrl = "https://github.com/Kindeeer/Local-Interactive/releases/download/v5.0.0/local_achievements.pak";
    public static string PhotoPackPath => Path.Combine(DataDir, "local_achievements.pak");
    public static bool HasPhotoPack => File.Exists(PhotoPackPath);
    private const long ApproxPhotoPackBytes = 711_881_935L;
    public static long ApproxTotalBytes => RequiredFiles.Sum(f => f.ApproxBytes) + ApproxPhotoPackBytes;

    public sealed record MapPlace(
        string Key,
        string Group,
        string Layer,
        string Flags,
        float X,
        float Y,
        float Z,
        int IconIndex,
        int[] PhotoIndices,
        string Name,
        string Description,
        string? SafeCode,
        string? CodeClue);

    public sealed record MapLayer(
        string Group,
        string Name,
        int IconIndex,
        string Flags,
        Color Accent,
        int Count);

    public sealed class MapDatabase
    {
        public required List<MapPlace> Places { get; init; }
        public required List<MapLayer> Layers { get; init; }
        public required Dictionary<string, Color> LayerColors { get; init; }
        public required HashSet<string> Completed { get; init; }
        public Dictionary<string, string> KeyAliases { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    }

    public sealed class MapTileArchive : IDisposable
    {
        private readonly FileStream _stream;
        private readonly Dictionary<uint, (uint Offset, uint Length)> _tiles;
        private readonly List<(uint Offset, uint Length)> _icons;
        private readonly Dictionary<uint, BitmapSource?> _cache = new();
        private readonly Dictionary<int, BitmapSource?> _iconCache = new();
        private readonly LinkedList<uint> _lru = new();
        private readonly object _gate = new();
        private const int MaxCachedTiles = 512;

        public int TileCount => _tiles.Count;
        public int IconCount => _icons.Count;

        private MapTileArchive(
            FileStream stream,
            Dictionary<uint, (uint Offset, uint Length)> tiles,
            List<(uint Offset, uint Length)> icons)
        {
            _stream = stream;
            _tiles = tiles;
            _icons = icons;
        }

        public static MapTileArchive? Open(string path)
        {
            if (!File.Exists(path)) return null;
            FileStream? fs = null;
            try
            {
                fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (fs.Length < 20) { fs.Dispose(); return null; }
                using var br = new BinaryReader(fs, Encoding.ASCII, leaveOpen: true);
                var magic = br.ReadBytes(4);
                if (magic.Length != 4 || magic[0] != 'L' || magic[1] != 'M' || magic[2] != 'A' || magic[3] != 'P')
                {
                    fs.Dispose();
                    return null;
                }
                var tileCount = br.ReadUInt32();
                _ = br.ReadUInt32(); // photos (0 in map.bin)
                var iconCount = br.ReadUInt32();
                _ = br.ReadUInt32(); // heats

                var tiles = new Dictionary<uint, (uint, uint)>((int)Math.Min(tileCount, 100_000));
                for (uint i = 0; i < tileCount; i++)
                {
                    var key = br.ReadUInt32();
                    var offset = br.ReadUInt32();
                    var length = br.ReadUInt32();
                    tiles[key] = (offset, length);
                }

                var icons = new List<(uint, uint)>((int)Math.Min(iconCount, 2048));
                var iconTableEnd = 20L + (long)tileCount * 12L + (long)iconCount * 8L;
                if (iconCount > 0 && iconTableEnd <= fs.Length)
                {
                    for (uint i = 0; i < iconCount; i++)
                    {
                        var offset = br.ReadUInt32();
                        var length = br.ReadUInt32();
                        icons.Add((offset, length));
                    }
                }
                return new MapTileArchive(fs, tiles, icons);
            }
            catch
            {
                fs?.Dispose();
                return null;
            }
        }

        /// <summary>Returns a decoded PNG/JPEG category icon sprite from map.bin's Blob::Icon table, or null.</summary>
        public BitmapSource? GetIcon(int index)
        {
            if (index < 0 || index >= _icons.Count) return null;
            lock (_gate)
            {
                if (_iconCache.TryGetValue(index, out var cached))
                    return cached;

                var (offset, length) = _icons[index];
                if (length < 8 || (long)offset + length > _stream.Length)
                {
                    _iconCache[index] = null;
                    return null;
                }

                try
                {
                    var buf = new byte[length];
                    _stream.Seek(offset, SeekOrigin.Begin);
                    var read = 0;
                    while (read < buf.Length)
                    {
                        var n = _stream.Read(buf, read, buf.Length - read);
                        if (n <= 0) break;
                        read += n;
                    }
                    // Decode only standard image formats (PNG / JPEG).
                    var isPng = read >= 8 && buf[0] == 0x89 && buf[1] == 0x50 && buf[2] == 0x4E && buf[3] == 0x47;
                    var isJpg = read >= 3 && buf[0] == 0xFF && buf[1] == 0xD8;
                    if (!isPng && !isJpg)
                    {
                        _iconCache[index] = null;
                        return null;
                    }
                    using var ms = new MemoryStream(buf, 0, read, writable: false);
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.StreamSource = ms;
                    bmp.EndInit();
                    bmp.Freeze();
                    _iconCache[index] = bmp;
                    return bmp;
                }
                catch
                {
                    _iconCache[index] = null;
                    return null;
                }
            }
        }

        /// <summary>Returns the decoded 256x256 JPEG tile, or a solid Color when len == 0 / missing.</summary>
        public (BitmapSource? Image, Color Flat) GetTile(int z, int x, int y)
        {
            var key = ((uint)z << 16) | ((uint)y << 8) | (uint)x;
            lock (_gate)
            {
                if (_cache.TryGetValue(key, out var cached))
                    return (cached, Color.FromRgb(0x2F, 0x90, 0xB0));

                if (!_tiles.TryGetValue(key, out var entry))
                    return (null, Color.FromRgb(0x2F, 0x90, 0xB0));

                if (entry.Length == 0)
                {
                    var r = (byte)((entry.Offset >> 16) & 0xFF);
                    var g = (byte)((entry.Offset >> 8) & 0xFF);
                    var b = (byte)(entry.Offset & 0xFF);
                    return (null, Color.FromRgb(r, g, b));
                }

                try
                {
                    var buf = new byte[entry.Length];
                    _stream.Seek(entry.Offset, SeekOrigin.Begin);
                    var read = 0;
                    while (read < buf.Length)
                    {
                        var n = _stream.Read(buf, read, buf.Length - read);
                        if (n <= 0) break;
                        read += n;
                    }
                    using var ms = new MemoryStream(buf, 0, read, writable: false);
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.StreamSource = ms;
                    bmp.EndInit();
                    bmp.Freeze();

                    if (_cache.Count >= MaxCachedTiles && _lru.First is { } oldest)
                    {
                        _cache.Remove(oldest.Value);
                        _lru.RemoveFirst();
                    }
                    _cache[key] = bmp;
                    _lru.AddLast(key);
                    return (bmp, Color.FromRgb(0x2F, 0x90, 0xB0));
                }
                catch
                {
                    return (null, Color.FromRgb(0x2F, 0x90, 0xB0));
                }
            }
        }

        /// <summary>Releases cached tile and icon bitmaps to reduce RAM usage while playing.</summary>
        public void TrimCache()
        {
            lock (_gate)
            {
                _cache.Clear();
                _iconCache.Clear();
                _lru.Clear();
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                _cache.Clear();
                _iconCache.Clear();
                _lru.Clear();
                _stream.Dispose();
            }
        }
    }

    /// <summary>Downloads all map data and the JPEG photo pack (~700 MB total) in one unified pass.</summary>
    public static async Task DownloadAllAsync(
        IProgress<(double Fraction, string Status)>? progress = null,
        CancellationToken ct = default)
    {
        Directory.CreateDirectory(DataDir);
        var mapTotal = RequiredFiles.Sum(f => f.ApproxBytes);
        var grandTotal = mapTotal + ApproxPhotoPackBytes;
        long completedBytes = 0;

        using var http = new HttpClient(new GitHubRateLimitHandler()) { Timeout = TimeSpan.FromMinutes(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("AmericasLauncher");

        // 1) Map tiles, places, codes, localized names (~19 MB)
        foreach (var (remote, local, approx) in RequiredFiles)
        {
            var dest = Path.Combine(DataDir, local);
            var tmp = dest + ".download";
            progress?.Report((Math.Clamp((double)completedBytes / grandTotal, 0, 0.99), $"Downloading {local}..."));

            using var resp = await http.GetAsync(RawBase + remote, HttpCompletionOption.ResponseHeadersRead, ct);
            resp.EnsureSuccessStatusCode();
            var contentLen = resp.Content.Headers.ContentLength ?? approx;
            long fileRead = 0;

            await using (var src = await resp.Content.ReadAsStreamAsync(ct))
            await using (var fs = File.Create(tmp))
            {
                var buf = new byte[64 * 1024];
                int n;
                while ((n = await src.ReadAsync(buf, ct)) > 0)
                {
                    await fs.WriteAsync(buf.AsMemory(0, n), ct);
                    fileRead += n;
                    var totalRead = completedBytes + Math.Min(fileRead, contentLen);
                    var overall = Math.Clamp((double)totalRead / grandTotal, 0, 0.99);
                    progress?.Report((overall, $"Downloading {local} ({totalRead / (1024.0 * 1024.0):0} / {grandTotal / (1024.0 * 1024.0):0} MB)"));
                }
            }
            File.Move(tmp, dest, overwrite: true);
            completedBytes += approx;
        }

        // 2) Photo pack (~679 MB JPEG pack)
        var photoTmp = PhotoPackPath + ".download";
        using (var resp = await http.GetAsync(PhotoPackUrl, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            resp.EnsureSuccessStatusCode();
            var photoLen = resp.Content.Headers.ContentLength ?? ApproxPhotoPackBytes;
            var actualGrandTotal = mapTotal + photoLen;
            long photoRead = 0;

            await using (var src = await resp.Content.ReadAsStreamAsync(ct))
            await using (var fs = File.Create(photoTmp))
            {
                var buf = new byte[128 * 1024];
                int n;
                while ((n = await src.ReadAsync(buf, ct)) > 0)
                {
                    await fs.WriteAsync(buf.AsMemory(0, n), ct);
                    photoRead += n;
                    var totalRead = mapTotal + photoRead;
                    var overall = Math.Clamp((double)totalRead / actualGrandTotal, 0, 0.99);
                    progress?.Report((overall, $"Downloading photos ({totalRead / (1024.0 * 1024.0):0} / {actualGrandTotal / (1024.0 * 1024.0):0} MB · {overall * 100:0}%)"));
                }
            }
        }
        File.Move(photoTmp, PhotoPackPath, overwrite: true);
        progress?.Report((1.0, "Map and photos ready."));
    }

    public static async Task DownloadAsync(
        IProgress<(double Fraction, string Status)>? progress = null,
        CancellationToken ct = default)
    {
        Directory.CreateDirectory(DataDir);
        var totalExpected = RequiredFiles.Sum(f => f.ApproxBytes);
        long completedBytes = 0;

        using var http = new HttpClient(new GitHubRateLimitHandler()) { Timeout = TimeSpan.FromMinutes(10) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("AmericasLauncher");

        foreach (var (remote, local, approx) in RequiredFiles)
        {
            var dest = Path.Combine(DataDir, local);
            var tmp = dest + ".download";
            progress?.Report((Math.Clamp((double)completedBytes / totalExpected, 0, 0.99), $"Downloading {local}..."));

            using var resp = await http.GetAsync(RawBase + remote, HttpCompletionOption.ResponseHeadersRead, ct);
            resp.EnsureSuccessStatusCode();
            var contentLen = resp.Content.Headers.ContentLength ?? approx;
            long fileRead = 0;

            await using (var src = await resp.Content.ReadAsStreamAsync(ct))
            await using (var fs = File.Create(tmp))
            {
                var buf = new byte[64 * 1024];
                int n;
                while ((n = await src.ReadAsync(buf, ct)) > 0)
                {
                    await fs.WriteAsync(buf.AsMemory(0, n), ct);
                    fileRead += n;
                    var overall = Math.Clamp((double)(completedBytes + Math.Min(fileRead, contentLen)) / totalExpected, 0, 0.99);
                    var mb = (completedBytes + fileRead) / (1024.0 * 1024.0);
                    var totalMb = totalExpected / (1024.0 * 1024.0);
                    progress?.Report((overall, $"Downloading {local} ({mb:0.0} / {totalMb:0.0} MB)..."));
                }
            }
            File.Move(tmp, dest, overwrite: true);
            completedBytes += approx;
        }
        progress?.Report((1.0, "Map data ready."));
    }

    /// <summary>Reads JPEG photos from a Local-Interactive LAPK photo archive (v5.0.0 JPEG pack).</summary>
    public sealed class PhotoPackArchive : IDisposable
    {
        private readonly FileStream _stream;
        private readonly List<(long Offset, uint Length)> _entries;
        private readonly object _gate = new();

        public int PhotoCount => _entries.Count;

        private PhotoPackArchive(FileStream stream, List<(long Offset, uint Length)> entries)
        {
            _stream = stream;
            _entries = entries;
        }

        public static PhotoPackArchive? Open(string path)
        {
            if (!File.Exists(path)) return null;
            FileStream? fs = null;
            try
            {
                fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (fs.Length < 16) { fs.Dispose(); return null; }
                using var br = new BinaryReader(fs, Encoding.ASCII, leaveOpen: true);
                var magic = br.ReadBytes(4);
                if (magic.Length != 4 || magic[0] != 'L' || magic[1] != 'A' || magic[2] != 'P' || magic[3] != 'K')
                {
                    fs.Dispose();
                    return null;
                }
                _ = br.ReadUInt32(); // format
                _ = br.ReadUInt32(); // data version
                var partCount = br.ReadUInt32();
                var parts = new List<(uint Offset, uint Length)>((int)Math.Min(partCount, 32));
                for (uint i = 0; i < partCount; i++)
                    parts.Add((br.ReadUInt32(), br.ReadUInt32()));

                var entries = new List<(long Offset, uint Length)>(8500);
                foreach (var (pOff, pLen) in parts)
                {
                    if (pLen < 8 || (long)pOff + pLen > fs.Length) continue;
                    fs.Seek(pOff + 4, SeekOrigin.Begin); // skip header word, read count
                    var count = br.ReadUInt32();
                    if (8L + count * 8L > pLen) continue;
                    for (uint i = 0; i < count; i++)
                    {
                        var from = br.ReadUInt32();
                        var len = br.ReadUInt32();
                        entries.Add(((long)pOff + from, len));
                    }
                }
                return new PhotoPackArchive(fs, entries);
            }
            catch
            {
                fs?.Dispose();
                return null;
            }
        }

        public BitmapSource? GetPhoto(int index)
        {
            if (index < 0 || index >= _entries.Count) return null;
            var (offset, length) = _entries[index];
            if (length < 4) return null;
            lock (_gate)
            {
                try
                {
                    var buf = new byte[length];
                    _stream.Seek(offset, SeekOrigin.Begin);
                    var read = 0;
                    while (read < buf.Length)
                    {
                        var n = _stream.Read(buf, read, buf.Length - read);
                        if (n <= 0) break;
                        read += n;
                    }
                    // WPF decodes JPEG/PNG natively; skip non-JPEG frames (e.g. AV1 from v6.0.0 pack).
                    if (read < 3 || buf[0] != 0xFF || buf[1] != 0xD8) return null;
                    using var ms = new MemoryStream(buf, 0, read, writable: false);
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.StreamSource = ms;
                    bmp.EndInit();
                    bmp.Freeze();
                    return bmp;
                }
                catch { return null; }
            }
        }

        public void Dispose()
        {
            lock (_gate) _stream.Dispose();
        }
    }

    public static async Task DownloadPhotoPackAsync(
        IProgress<(double Fraction, string Status)>? progress = null,
        CancellationToken ct = default)
    {
        Directory.CreateDirectory(DataDir);
        var tmp = PhotoPackPath + ".download";
        using var http = new HttpClient(new GitHubRateLimitHandler()) { Timeout = TimeSpan.FromMinutes(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("AmericasLauncher");
        using var resp = await http.GetAsync(PhotoPackUrl, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();
        var total = resp.Content.Headers.ContentLength ?? 711_881_935L;
        long readTotal = 0;
        await using (var src = await resp.Content.ReadAsStreamAsync(ct))
        await using (var fs = File.Create(tmp))
        {
            var buf = new byte[128 * 1024];
            int n;
            while ((n = await src.ReadAsync(buf, ct)) > 0)
            {
                await fs.WriteAsync(buf.AsMemory(0, n), ct);
                readTotal += n;
                var frac = Math.Clamp((double)readTotal / total, 0, 0.99);
                progress?.Report((frac, $"Photos: {readTotal / (1024.0 * 1024.0):0} / {total / (1024.0 * 1024.0):0} MB ({frac * 100:0}%)"));
            }
        }
        File.Move(tmp, PhotoPackPath, overwrite: true);
        progress?.Report((1.0, "Photo pack ready."));
    }

    public static void DeleteData()
    {
        if (Directory.Exists(DataDir))
            Directory.Delete(DataDir, recursive: true);
    }

    /// <summary>
    /// Reads completed place keys from a runner's Local-Interactive progress file:
    /// prefers v7.0.0+ mods\Local-interactives\progress.txt ("key\tgame" or "key\town"),
    /// falling back to local_achievements.txt or legacy ticks.txt.
    /// Returns the number of newly added matching keys.
    /// </summary>
    public static int ReadFromRunnerModsFolder(
        string modsDir,
        HashSet<string> target,
        IReadOnlySet<string> validKeys,
        out string? foundFile,
        IReadOnlyDictionary<string, string>? aliases = null)
    {
        foundFile = null;
        if (string.IsNullOrWhiteSpace(modsDir) || !Directory.Exists(modsDir)) return 0;

        string[] candidates =
        [
            Path.Combine(modsDir, "Local-interactives", "progress.txt"),
            Path.Combine(modsDir, "local-achievements", "progress.txt"),
            Path.Combine(modsDir, "Local-interactives", "local_achievements.txt"),
            Path.Combine(modsDir, "local-achievements", "local_achievements.txt"),
            Path.Combine(modsDir, "local-achievements", "ticks.txt"),
        ];

        var file = candidates.FirstOrDefault(File.Exists);
        if (file == null) return 0;

        foundFile = file;
        var text = File.ReadAllText(file, Encoding.UTF8);
        return Path.GetFileName(file).Equals("progress.txt", StringComparison.OrdinalIgnoreCase)
            ? ParseProgressTxt(text, target, validKeys, aliases)
            : ParseLocalInteractiveTicks(text, target, validKeys, aliases);
    }

    /// <summary>
    /// Parses Local-Interactive v7.0.0+ progress.txt where each line is "&lt;key&gt;\t&lt;game|own&gt;".
    /// </summary>
    private static int ParseProgressTxt(
        string text,
        HashSet<string> target,
        IReadOnlySet<string> validKeys,
        IReadOnlyDictionary<string, string>? aliases = null)
    {
        var added = 0;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#') || line.StartsWith(';')) continue;
            var tab = line.IndexOf('\t');
            var key = (tab >= 0 ? line[..tab] : line).Trim();
            if (key.StartsWith("@place/", StringComparison.OrdinalIgnoreCase))
                key = key[7..];
            if (key.Length == 0) continue;
            if (aliases != null && aliases.TryGetValue(key, out var mapped))
                key = mapped;
            if ((validKeys.Count == 0 || validKeys.Contains(key)) && target.Add(key))
                added++;
        }
        return added;
    }

    /// <summary>
    /// Parses completed place keys from a Local-Interactive v6+ local_achievements.txt
    /// (specifically its [[checklist.txt]] section where keys are prefixed with "@place/")
    /// or a legacy plain ticks.txt file.
    /// </summary>
    private static int ParseLocalInteractiveTicks(
        string text,
        HashSet<string> target,
        IReadOnlySet<string> validKeys,
        IReadOnlyDictionary<string, string>? aliases = null)
    {
        var added = 0;
        var hasSections = text.Contains("[[", StringComparison.Ordinal);
        var inChecklist = !hasSections;

        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith(';') || line.StartsWith('#')) continue;
            if (line.StartsWith("[[", StringComparison.Ordinal) && line.EndsWith("]]", StringComparison.Ordinal))
            {
                inChecklist = string.Equals(line, "[[progress.txt]]", StringComparison.OrdinalIgnoreCase)
                              || string.Equals(line, "[[checklist.txt]]", StringComparison.OrdinalIgnoreCase);
                continue;
            }
            if (!inChecklist) continue;

            var cols = line.Split(['\t', '|', ',', ' '], StringSplitOptions.RemoveEmptyEntries);
            if (cols.Length == 0) continue;
            var token = cols[0].Trim();
            if (token.StartsWith("@place/", StringComparison.OrdinalIgnoreCase))
                token = token[7..];
            if (aliases != null && aliases.TryGetValue(token, out var mapped))
                token = mapped;

            if (cols.Length >= 2 && int.TryParse(cols[1], out var count) && count <= 0)
                continue;

            if (token.Length > 0 && validKeys.Contains(token) && target.Add(token))
                added++;
        }
        return added;
    }

    public static HashSet<string> LoadCompleted(string? runnerId = null)
    {
        try
        {
            var path = GetProgressPath(runnerId);
            if (File.Exists(path))
            {
                var list = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(path));
                if (list != null) return new HashSet<string>(list, StringComparer.OrdinalIgnoreCase);
            }
        }
        catch { }
        return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    }

    public static void SaveCompleted(HashSet<string> completed, string? runnerId = null)
    {
        try
        {
            Directory.CreateDirectory(DataDir);
            File.WriteAllText(GetProgressPath(runnerId), JsonSerializer.Serialize(completed.OrderBy(x => x).ToList()));
        }
        catch { }
    }

    /// <summary>Exports completed place keys to a user-selected JSON file.</summary>
    public static void ExportCompleted(string destinationPath, HashSet<string> completed)
    {
        File.WriteAllText(destinationPath, JsonSerializer.Serialize(completed.OrderBy(x => x).ToList(), new JsonSerializerOptions { WriteIndented = true }));
    }

    /// <summary>Imports completed place keys from a launcher progress JSON or Local-Interactive's [[...]] text file.</summary>
    public static int ImportCompleted(string sourcePath, HashSet<string> completed, IReadOnlySet<string> validKeys, string? runnerId = null)
    {
        var text = File.ReadAllText(sourcePath, Encoding.UTF8);
        var added = 0;

        // Try JSON array first.
        var trimmed = text.TrimStart();
        if (trimmed.StartsWith('['))
        {
            try
            {
                var list = JsonSerializer.Deserialize<List<string>>(text);
                if (list != null)
                {
                    foreach (var k in list)
                    {
                        var key = k.Trim();
                        if (key.Length > 0 && (validKeys.Count == 0 || validKeys.Contains(key)) && completed.Add(key))
                            added++;
                    }
                    SaveCompleted(completed, runnerId);
                    return added;
                }
            }
            catch { }
        }

        // Otherwise parse Local-Interactive's progress.txt, local_achievements.txt ([[checklist.txt]]), or legacy ticks.txt.
        var added2 = Path.GetFileName(sourcePath).Equals("progress.txt", StringComparison.OrdinalIgnoreCase)
            ? ParseProgressTxt(text, completed, validKeys)
            : ParseLocalInteractiveTicks(text, completed, validKeys);
        SaveCompleted(completed, runnerId);
        return added2;
    }

    private static readonly Color[] GroupPalette =
    [
        Color.FromRgb(0xFF, 0xD6, 0x0A), // gold
        Color.FromRgb(0x0A, 0x84, 0xFF), // blue
        Color.FromRgb(0x30, 0xD1, 0x58), // green
        Color.FromRgb(0xFF, 0x45, 0x3A), // red
        Color.FromRgb(0xBF, 0x5A, 0xF2), // purple
        Color.FromRgb(0xFF, 0x9F, 0x0A), // orange
        Color.FromRgb(0x64, 0xD2, 0xFF), // cyan
        Color.FromRgb(0xFF, 0x37, 0x5F), // pink
        Color.FromRgb(0xAC, 0x8E, 0x68), // bronze
        Color.FromRgb(0x5E, 0x5C, 0xE6), // indigo
    ];

    private static string ResolveNamesFileName(string? languageCode) => (languageCode ?? "en").Trim().ToLowerInvariant() switch
    {
        "de" => "names-de.txt",
        "es" => "names-es.txt",
        "fr" => "names-fr.txt",
        "it" => "names-it.txt",
        "ja" => "names-ja.txt",
        "ko" => "names-ko.txt",
        "pl" => "names-pl.txt",
        "pt" => "names-pt.txt",
        "ru" => "names-ru.txt",
        "tr" => "names-tr.txt",
        "uk" => "names-uk.txt",
        "zh" or "zh-hans" or "zh-cn" => "names-zh-hans.txt",
        "zh-hant" or "zh-tw" => "names-zh-hant.txt",
        _ => "names-en.txt",
    };

    /// <summary>Ensures the localized names file for the current launcher language is present (best-effort).</summary>
    public static async Task EnsureLanguageFileAsync(string? languageCode, CancellationToken ct = default)
    {
        var fileName = ResolveNamesFileName(languageCode);
        var dest = Path.Combine(DataDir, fileName);
        if (File.Exists(dest) || fileName == "names-en.txt") return;
        try
        {
            Directory.CreateDirectory(DataDir);
            using var http = new HttpClient(new GitHubRateLimitHandler()) { Timeout = TimeSpan.FromMinutes(2) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("AmericasLauncher");
            var data = await http.GetByteArrayAsync(RawBase + fileName, ct);
            await File.WriteAllBytesAsync(dest, data, ct);
        }
        catch { }
    }

    public static string FriendlyGroupName(string rawGroup) => rawGroup.Trim() switch
    {
        "@m_missions" => "Missions",
        "@explore" => "Exploration & activities",
        "@m_heists" => "Robberies & gangs",
        "@beyond" => "Extras (True 100%)",
        "@m_secrets" => "Secrets",
        "@m_services" => "Services & places",
        var g => g.TrimStart('@').Replace('_', ' '),
    };

    public static string FriendlyLayerName(string rawLayer) => rawLayer.Trim() switch
    {
        "ahol" => "All hands on Leonida",
        "waink" => "Waink",
        "kenton" => "Kenton",
        "jumps" => "Stunt jumps",
        "bridges" => "Under the bridge",
        "knife" => "Knife flights",
        "base" => "BASE jumps",
        "smash" => "Smash & grab",
        "stickups" => "Stick-ups",
        "payday" => "Payday loans",
        "banks" => "Banks",
        "gangs" => "Gangs",
        "strangers" => "Strangers",
        var l => string.Join(' ', l.Replace('_', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(w => char.ToUpperInvariant(w[0]) + w[1..])),
    };

    public static MapDatabase LoadDatabase(string? languageCode = null)
    {
        var preferred = ResolveNamesFileName(languageCode);
        var namesFile = Path.Combine(DataDir,
            File.Exists(Path.Combine(DataDir, preferred)) ? preferred : "names-en.txt");

        var names = new Dictionary<string, (string Name, string Desc)>(StringComparer.Ordinal);
        if (File.Exists(namesFile))
        {
            foreach (var raw in File.ReadLines(namesFile, Encoding.UTF8))
            {
                var eq = raw.IndexOf('=');
                if (eq <= 0) continue;
                var key = raw[..eq].Trim();
                var val = raw[(eq + 1)..];
                var bar = val.IndexOf('|');
                if (bar >= 0) names[key] = (val[..bar].Trim(), val[(bar + 1)..].Trim());
                else names[key] = (val.Trim(), "");
            }
        }

        var codes = new Dictionary<string, (string Code, string Clue)>(StringComparer.Ordinal);
        var codesPath = Path.Combine(DataDir, "codes.txt");
        if (File.Exists(codesPath))
        {
            foreach (var raw in File.ReadLines(codesPath, Encoding.UTF8))
            {
                if (raw.StartsWith('#') || string.IsNullOrWhiteSpace(raw)) continue;
                var parts = raw.Split('|');
                if (parts.Length >= 4)
                    codes[parts[0].Trim()] = (parts[2].Trim(), parts[3].Trim());
            }
        }

        var places = new List<MapPlace>(11_000);
        var keyAliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var layerCounts = new Dictionary<string, (string Group, int Icon, string Flags, int Count)>(StringComparer.Ordinal);
        var currentGroup = "General";
        var currentLayer = "Places";
        var currentLayerFlags = "t";
        var currentLayerIcon = 0;

        var placesPath = Path.Combine(DataDir, "places.txt");
        if (File.Exists(placesPath))
        {
            foreach (var raw in File.ReadLines(placesPath, Encoding.UTF8))
            {
                if (raw.StartsWith('#') || string.IsNullOrWhiteSpace(raw)) continue;
                if (raw.StartsWith("W|", StringComparison.Ordinal))
                {
                    var w = raw.Split('|');
                    if (w.Length >= 3)
                    {
                        var oldKey = w[1].Trim();
                        var newKey = w[2].Trim();
                        if (oldKey.Length > 0 && newKey.Length > 0)
                            keyAliases[oldKey] = newKey;
                    }
                    continue;
                }
                if (raw.StartsWith("G|", StringComparison.Ordinal))
                {
                    currentGroup = raw[2..].Trim();
                    continue;
                }
                if (raw.StartsWith("L|", StringComparison.Ordinal))
                {
                    var parts = raw.Split('|');
                    if (parts.Length >= 2)
                    {
                        currentLayer = parts[1].Trim();
                        currentLayerIcon = parts.Length >= 3 && int.TryParse(parts[2], out var ic) ? ic : 0;
                        currentLayerFlags = parts.Length >= 5 ? parts[4].Trim() : "t";
                        if (!layerCounts.ContainsKey(currentLayer))
                            layerCounts[currentLayer] = (currentGroup, currentLayerIcon, currentLayerFlags, 0);
                    }
                    continue;
                }
                if (!raw.StartsWith("P|", StringComparison.Ordinal)) continue;
                var p = raw.Split('|');
                if (p.Length < 4) continue;
                var key = p[1].Trim();
                if (!float.TryParse(p[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var x)) continue;
                if (!float.TryParse(p[3], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var y)) continue;
                var icon = p.Length >= 5 && int.TryParse(p[4], out var pi) ? pi : currentLayerIcon;
                int[] photos = [];
                if (p.Length >= 7 && !string.IsNullOrWhiteSpace(p[6]))
                {
                    photos = p[6].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .Select(s => int.TryParse(s, out var idx) ? idx : -1)
                        .Where(idx => idx >= 0)
                        .ToArray();
                }
                var z = p.Length >= 10 && float.TryParse(p[9], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var pz) ? pz : 0f;

                var (name, desc) = names.TryGetValue(key, out var nm) ? nm : (key.Replace('_', ' '), "");
                var (code, clue) = codes.TryGetValue(key, out var cd) ? cd : (null, null);

                places.Add(new MapPlace(key, currentGroup, currentLayer, currentLayerFlags, x, y, z, icon, photos, name, desc, code, clue));
                (string Group, int Icon, string Flags, int Count) lc = layerCounts.TryGetValue(currentLayer, out var existing) ? existing : (currentGroup, currentLayerIcon, currentLayerFlags, 0);
                layerCounts[currentLayer] = (lc.Group, lc.Icon, lc.Flags, lc.Count + 1);
            }
        }

        var layerColors = new Dictionary<string, Color>(StringComparer.Ordinal);
        var layers = new List<MapLayer>();
        var colorIdx = 0;
        foreach (var kv in layerCounts.OrderBy(k => k.Value.Group).ThenByDescending(k => k.Value.Count))
        {
            var color = GroupPalette[colorIdx++ % GroupPalette.Length];
            layerColors[kv.Key] = color;
            layers.Add(new MapLayer(kv.Value.Group, kv.Key, kv.Value.Icon, kv.Value.Flags, color, kv.Value.Count));
        }

        return new MapDatabase
        {
            Places = places,
            Layers = layers,
            LayerColors = layerColors,
            Completed = LoadCompleted(),
            KeyAliases = keyAliases,
        };
    }
}

// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Linq;
using System.Text.RegularExpressions;
using AmericasLauncher.Services;

namespace AmericasLauncher;

/// <summary>
/// Removing the radio also removes VISE (letilav0/VISE, the loader the radio runs on) from a runner, but only when no
/// other mod in that runner uses it. VISE's own Install-VISE.cmd does the removal, from its latest Windows runner bundle.
/// </summary>
public partial class MainWindow
{
    private const string ViseApi = "https://api.github.com/repos/letilav0/VISE/releases/latest";
    private static readonly Regex ViseBundle = new(@"^VISE-Runner-Bundle-.*-windows-x64\.zip$");
    private static readonly Regex ViseKelvaroqBundle = new(@"^VISE-Kelvaroq-.*-windows-x64\.zip$");
    private const string ViseInstaller = "Install-VISE.cmd";

    private static string CoroqViseHookDir => Path.Combine(CoroqService.Dir, "vise-kelvaroq");
    private static string CoroqViseHookDll => Path.Combine(CoroqViseHookDir, "vise_kelvaroq_hook.dll");

    private static string? CoroqViseInstalledVersion()
    {
        if (!File.Exists(CoroqViseHookDll) || !File.Exists(Path.Combine(CoroqViseHookDir, "vise_core.dll"))) return null;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(CoroqViseHookDir, "vise-bundle.json")));
            if (doc.RootElement.TryGetProperty("version", out var v) && v.GetString() is { Length: > 0 } s) return s;
        }
        catch (Exception) { }
        return "installed";
    }

    /// <summary>Downloads and extracts VISE-Kelvaroq into Coroq's dedicated vise-kelvaroq folder, preserving user config/mods.</summary>
    private async Task<string> InstallCoroqViseAsync()
    {
        using var resp = await ApiHttp.GetAsync(ViseApi);
        resp.EnsureSuccessStatusCode();
        using var doc = System.Text.Json.JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        var tag = doc.RootElement.TryGetProperty("tag_name", out var t) ? t.GetString() ?? "" : "";
        string? name = null, url = null;
        if (doc.RootElement.TryGetProperty("assets", out var assets))
            foreach (var a in assets.EnumerateArray())
            {
                var n = a.TryGetProperty("name", out var nn) ? nn.GetString() ?? "" : "";
                if (!ViseKelvaroqBundle.IsMatch(n)) continue;
                name = n;
                url = a.TryGetProperty("browser_download_url", out var u) ? u.GetString() : null;
                break;
            }
        if (tag.Length == 0 || name == null || string.IsNullOrEmpty(url))
            throw new InvalidOperationException("the newest VISE release has no VISE-Kelvaroq bundle for Coroq.");

        var stage = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AmericasLauncher", "vise",
            Regex.Replace(tag, @"[^\w.\-]", "_"), "kelvaroq");
        if (Directory.Exists(stage)) Directory.Delete(stage, true);
        Directory.CreateDirectory(stage);
        var zip = Path.Combine(stage, name);
        using (var dl = await DownloadHttp.GetAsync(url, HttpCompletionOption.ResponseHeadersRead))
        {
            dl.EnsureSuccessStatusCode();
            await using var fs = File.Create(zip);
            await dl.Content.CopyToAsync(fs);
        }
        await DownloadCheck.EnsureFileAsync(DownloadHttp, url, zip);

        var extractDir = Path.Combine(stage, "extract");
        ZipFile.ExtractToDirectory(zip, extractDir);
        File.Delete(zip);

        var hookSrc = Directory.EnumerateFiles(extractDir, "vise_kelvaroq_hook.dll", SearchOption.AllDirectories).FirstOrDefault()
            ?? throw new InvalidDataException("VISE-Kelvaroq bundle does not contain vise_kelvaroq_hook.dll.");
        var srcRoot = Path.GetDirectoryName(hookSrc)!;

        Directory.CreateDirectory(CoroqViseHookDir);
        var preserve = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "vise.ini" };
        foreach (var srcFile in Directory.EnumerateFiles(srcRoot, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(srcRoot, srcFile);
            var dstFile = Path.Combine(CoroqViseHookDir, rel);
            if (preserve.Contains(rel) && File.Exists(dstFile)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(dstFile)!);
            File.Copy(srcFile, dstFile, overwrite: true);
        }
        return tag;
    }

    /// <summary>One runner from which the radio is being removed: whether VISE goes too, and the mods that keep it.</summary>
    private sealed record ViseRemoval(KeroseneTarget T, string Folder, string ExeDir, bool Remove, List<string> Others);

    /// <summary>
    /// For each runner the radio is removed from that has VISE: VISE is removed when nothing else in the runner's plugins
    /// or mods folder belongs to someone other than VISE or the radio. Otherwise it is kept, and the mods that keep it are listed.
    /// </summary>
    private List<ViseRemoval> ViseRemovalPlan(List<(KeroseneTarget T, string Folder)> rows, bool forceVise = false)
    {
        var plan = new List<ViseRemoval>();
        foreach (var r in rows)
        {
            var exeDir = RadioExeDir(r.T);
            if (exeDir == null || !File.Exists(Path.Combine(exeDir, "vise_core.dll"))) continue;
            var others = ViseOtherMods(exeDir);
            plan.Add(new ViseRemoval(r.T, r.Folder, exeDir, forceVise || others.Count == 0, others));
        }
        return plan;
    }

    /// <summary>Entries in the runner's plugins and mods folders that are neither VISE's nor the radio's.</summary>
    private static List<string> ViseOtherMods(string exeDir)
    {
        var names = new List<string>();
        foreach (var sub in new[] { "plugins", "mods" })
        {
            var dir = Path.Combine(exeDir, sub);
            if (!Directory.Exists(dir)) continue;
            foreach (var entry in Directory.EnumerateFileSystemEntries(dir))
            {
                var name = Path.GetFileName(entry);
                if (name.StartsWith("vise", StringComparison.OrdinalIgnoreCase)) continue;
                if (name.StartsWith("gta6-custom-radio", StringComparison.OrdinalIgnoreCase)) continue;
                names.Add(sub + "\\" + name);
            }
        }
        return names;
    }

    /// <summary>Gets VISE's Install-VISE.cmd from its latest Windows runner bundle (downloaded and checked like the radio's own zip).</summary>
    private async Task<string> ViseUninstallerAsync()
    {
        using var resp = await ApiHttp.GetAsync(ViseApi);
        resp.EnsureSuccessStatusCode();
        using var doc = System.Text.Json.JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        var tag = doc.RootElement.TryGetProperty("tag_name", out var t) ? t.GetString() ?? "" : "";
        string? name = null, url = null;
        if (doc.RootElement.TryGetProperty("assets", out var assets))
            foreach (var a in assets.EnumerateArray())
            {
                var n = a.TryGetProperty("name", out var nn) ? nn.GetString() ?? "" : "";
                if (!ViseBundle.IsMatch(n)) continue;
                name = n;
                url = a.TryGetProperty("browser_download_url", out var u) ? u.GetString() : null;
                break;
            }
        if (tag.Length == 0 || name == null || string.IsNullOrEmpty(url))
            throw new InvalidOperationException("the newest VISE release has no Windows runner bundle.");

        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AmericasLauncher", "vise",
            Regex.Replace(tag, @"[^\w.\-]", "_"));
        var pkg = Path.Combine(root, "package");
        var found = FindViseInstaller(pkg);
        if (found != null) return found;

        if (Directory.Exists(root)) Directory.Delete(root, true);
        Directory.CreateDirectory(root);
        var zip = Path.Combine(root, name);
        using (var dl = await DownloadHttp.GetAsync(url, HttpCompletionOption.ResponseHeadersRead))
        {
            dl.EnsureSuccessStatusCode();
            await using var fs = File.Create(zip);
            await dl.Content.CopyToAsync(fs);
        }
        await DownloadCheck.EnsureFileAsync(DownloadHttp, url, zip);
        ZipFile.ExtractToDirectory(zip, pkg);
        File.Delete(zip);
        return FindViseInstaller(pkg) ?? throw new InvalidDataException("The VISE bundle has no " + ViseInstaller + ".");
    }

    private static string? FindViseInstaller(string folder) =>
        !Directory.Exists(folder) ? null
        : Directory.EnumerateFiles(folder, ViseInstaller, SearchOption.AllDirectories)
            .OrderBy(f => f.Count(c => c == Path.DirectorySeparatorChar)).FirstOrDefault();
}

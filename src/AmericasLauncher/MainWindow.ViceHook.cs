// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using AmericasLauncher.Models;
using AmericasLauncher.Services;

namespace AmericasLauncher;

/// <summary>
/// ViceHook (0x000NULL/vicehook): standalone script hook, .asi loader, and mod menu (ViceMenu)
/// installed into each runner's mods folder. Does NOT replace VISE's xinput1_4.dll, so both
/// loaders can live side by side in the same runner.
/// </summary>
public partial class MainWindow
{
    private const string ViceHookPage = "https://github.com/0x000NULL/vicehook";
    private const string ViceHookLatestApi = "https://api.github.com/repos/0x000NULL/vicehook/releases/latest";
    private const string ViceHookVersionFile = ".vicehook-version.json";

    private static readonly string[] ViceHookBinFiles =
    [
        "ViceHook.dll",
        "ViceMenu.asi",
        "ViceLua.asi",
        "ViceLuau.asi",
        "ViceModSdk.asi",
        "ViceJS.asi",
    ];

    private bool _viceHookBusy;
    private string? _viceHookLatestTag;
    private string? _viceHookLatestUrl;
    private string? _viceHookLatestName;

    private sealed record ViceHookTarget(string Key, BuiltInRunner Runner, string DisplayName, string ModsDir, string? LarpBinDir = null);

    /// <summary>
    /// All runners that support VISE, mapped to their exact ViceHook <c>mods\</c> folder
    /// (verified against ViceHook's docs/LAUNCHERS.md). Deduplicates Suspect Classic/Native
    /// when both share <see cref="SuspectPackage.ModsDir"/>.
    /// </summary>
    private List<ViceHookTarget> ViceHookTargets()
    {
        var list = new List<ViceHookTarget>();
        var seenDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryAdd(string key, BuiltInRunner runner, string displayName, string? exePath, string? modsDir, string? larpBinDir = null)
        {
            if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath)) return;
            if (string.IsNullOrWhiteSpace(modsDir)) return;
            string norm;
            try { norm = Path.TrimEndingDirectorySeparator(Path.GetFullPath(modsDir)); }
            catch { return; }
            if (!seenDirs.Add(norm)) return;
            list.Add(new ViceHookTarget(key, runner, displayName, norm, larpBinDir));
        }

        var vodka = RuntimeVodkaProfile();
        var vodkaRdna = RuntimeVodkaRdnaProfile();
        var vodkaContinued = RuntimeVodkaContinuedProfile();

        TryAdd(RunnerIds.Vodka, BuiltInRunners.Vodka, BuiltInRunners.Vodka.Title,
            vodka == null ? null : ViseJoin(VodkaOutputDir(vodka), "vodka.exe"),
            RunnerService.VodkaModsFor(vodka));
        TryAdd(RunnerIds.VodkaRdna, BuiltInRunners.VodkaRdna, BuiltInRunners.VodkaRdna.Title,
            vodkaRdna == null ? null : ViseJoin(VodkaOutputDir(vodkaRdna), "vodka.exe"),
            RunnerService.VodkaModsFor(vodkaRdna));
        TryAdd(RunnerIds.VodkaContinued, BuiltInRunners.VodkaContinued, BuiltInRunners.VodkaContinued.Title,
            vodkaContinued == null ? null : ViseJoin(VodkaOutputDir(vodkaContinued), "vodka-continued.exe"),
            RunnerService.VodkaModsFor(vodkaContinued));

        TryAdd(RunnerIds.CnfCommunity, BuiltInRunners.CnfCommunity, BuiltInRunners.CnfCommunity.Title,
            ViseJoin(CnfCommunityFolder, "bin", "larp.exe"),
            CnfCommunityModsPath,
            ViseJoin(CnfCommunityFolder, "bin"));
        TryAdd(RunnerIds.Lmb, BuiltInRunners.Lmb, BuiltInRunners.Lmb.Title,
            File.Exists(LmbService.EngineExe) ? LmbService.EngineExe : null,
            LmbModsPath,
            ViseJoin(LmbService.Root, "bin"));
        TryAdd(RunnerIds.CnfAmd, BuiltInRunners.CnfAmd, BuiltInRunners.CnfAmd.Title,
            ViseJoin(CnfAmdFolder, "bin", "larp.exe"),
            CnfAmdModsPath,
            ViseJoin(CnfAmdFolder, "bin"));
        TryAdd(RunnerIds.CnfGimzzy, BuiltInRunners.CnfGimzzy, BuiltInRunners.CnfGimzzy.Title,
            ViseJoin(CnfGimzzyFolder, "bin", "larp.exe"),
            ViseJoin(CnfGimzzyFolder, "bin", "mods"),
            ViseJoin(CnfGimzzyFolder, "bin"));

        var miniExe = string.IsNullOrWhiteSpace(MiniXsService.Exe) ? null : MiniXsService.Exe;
        TryAdd(RunnerIds.MiniXs, BuiltInRunners.MiniXs, BuiltInRunners.MiniXs.Title,
            miniExe,
            miniExe == null ? null : ViseJoin(Path.GetDirectoryName(miniExe), "mods"));

        TryAdd(RunnerIds.Darner, BuiltInRunners.Darner, BuiltInRunners.Darner.Title,
            DarnerViseExePath(),
            Path.Combine(VictoryHome(), "mods"));
        TryAdd(RunnerIds.ReVictory, BuiltInRunners.ReVictory, BuiltInRunners.ReVictory.Title,
            ViseJoin(ReVictoryInstallFolder, "victory.exe"),
            ViseJoin(ReVictoryInstallFolder, "mods"));

        TryAdd("bogdy-amd", BuiltInRunners.Bogdy, "VIctory - Bogdy (AMD)",
            BogdyPackage.ExePath,
            Path.Combine(BogdyPackage.Root, "mods"));
        TryAdd("bogdy-nvidia", BuiltInRunners.Bogdy, "VIctory - Bogdy (NVIDIA)",
            BogdyPackage.ExePathFor(nvidia: true),
            Path.Combine(BogdyPackage.RootFor(nvidia: true), "mods"));

        TryAdd(RunnerIds.Tequila, BuiltInRunners.Tequila, BuiltInRunners.Tequila.Title,
            TequilaService.EngineExe,
            TequilaService.ModsDir);
        TryAdd(RunnerIds.WingVIn, BuiltInRunners.WingVIn, BuiltInRunners.WingVIn.Title,
            WingVInService.ExePath,
            WingVInService.ModsDir);

        var suspectExe = File.Exists(SuspectPackage.ExePathFor(false))
            ? SuspectPackage.ExePathFor(false)
            : SuspectNativeViseExePath();
        var suspectLabel = File.Exists(SuspectPackage.ExePathFor(false)) && File.Exists(SuspectPackage.ExePathFor(true))
            ? "Suspect (Classic & Native)"
            : File.Exists(SuspectPackage.ExePathFor(false)) ? "Suspect Classic" : "Suspect Native";
        TryAdd(RunnerIds.Suspect, BuiltInRunners.Suspect, suspectLabel,
            suspectExe,
            SuspectPackage.ModsDir);

        return list;
    }

    private static string? ViceHookInstalledVersion(string modsDir)
    {
        if (string.IsNullOrWhiteSpace(modsDir)) return null;
        if (!File.Exists(Path.Combine(modsDir, "ViceHook.dll"))) return null;
        var verFile = Path.Combine(modsDir, ViceHookVersionFile);
        if (File.Exists(verFile))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(verFile));
                if (doc.RootElement.TryGetProperty("version", out var v) && v.GetString() is { Length: > 0 } s)
                    return s;
            }
            catch { }
        }
        return "installed";
    }

    private List<(ViceHookTarget T, string Version)> ViceHookInstalledRows()
    {
        var rows = new List<(ViceHookTarget, string)>();
        foreach (var t in ViceHookTargets())
        {
            if (ViceHookInstalledVersion(t.ModsDir) is { } ver)
                rows.Add((t, ver));
        }
        return rows;
    }

    private void RefreshViceHookPanel()
    {
        if (ViceHookInstallButton == null || ViceHookStatusText == null) return;
        var rows = ViceHookInstalledRows();
        var hasUpdate = _viceHookLatestTag != null && rows.Any(r =>
            !SameTag(r.Version, _viceHookLatestTag));

        ViceHookInstallButton.IsEnabled = !_viceHookBusy;
        ViceHookCheckButton.IsEnabled = !_viceHookBusy;
        ViceHookDeleteButton.IsEnabled = !_viceHookBusy && rows.Count > 0;

        ViceHookStatusText.Text = rows.Count == 0
            ? "Not installed for any runner."
            : "Installed for: " + string.Join(", ", rows.Select(r =>
                r.Version is "installed" ? r.T.DisplayName : $"{r.T.DisplayName} ({r.Version})"));

        if (ViceHookLogText != null && !_viceHookBusy && _viceHookLatestTag != null)
        {
            ViceHookLogText.Text = hasUpdate ? $"Update available: {_viceHookLatestTag}"
                : rows.Count == 0 ? $"Latest version: {_viceHookLatestTag}"
                : $"Up to date ({_viceHookLatestTag}).";
        }
    }

    private async Task<bool> ResolveViceHookLatestAsync()
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, ViceHookLatestApi);
        req.Headers.UserAgent.ParseAdd("AmericasLauncher");
        using var resp = await VodkaSource.Http.SendAsync(req);
        if (!resp.IsSuccessStatusCode) return false;
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        var root = doc.RootElement;
        var tag = JsonText(root, "tag_name");
        if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (var a in assets.EnumerateArray())
            {
                var name = JsonText(a, "name");
                if (name.StartsWith("ViceHook-", StringComparison.OrdinalIgnoreCase)
                    && name.EndsWith("-windows-x64.zip", StringComparison.OrdinalIgnoreCase))
                {
                    _viceHookLatestTag = tag;
                    _viceHookLatestName = name;
                    _viceHookLatestUrl = JsonText(a, "browser_download_url");
                    return true;
                }
            }
        }
        return false;
    }

    private async void ViceHookCheck_Click(object sender, RoutedEventArgs e)
    {
        if (_viceHookBusy) return;
        _viceHookBusy = true;
        RefreshViceHookPanel();
        ViceHookLogText.Text = "Checking GitHub for the latest ViceHook release...";
        try
        {
            ViceHookLogText.Text = await ResolveViceHookLatestAsync()
                ? $"Latest release: {_viceHookLatestTag}"
                : "Could not find the ViceHook Windows release zip on GitHub.";
        }
        catch (Exception ex) { ViceHookLogText.Text = "Check failed: " + ex.Message; }
        finally { _viceHookBusy = false; RefreshViceHookPanel(); }
    }

    private async void ViceHookInstall_Click(object sender, RoutedEventArgs e)
    {
        if (_viceHookBusy) return;
        var targets = ViceHookTargets();
        if (targets.Count == 0)
        {
            LocBox.Show("Install at least one supported runner first.", "ViceHook", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var boxes = targets.Select(t => new CheckBox
        {
            Content = ViceHookInstalledVersion(t.ModsDir) is { } v ? $"{t.DisplayName} ({v})" : t.DisplayName,
            IsChecked = ViceHookInstalledVersion(t.ModsDir) != null,
            Tag = t,
            Margin = new Thickness(0, 0, 0, 8),
            FontSize = 13,
            Foreground = ThemeBrushes.Get("Text.Primary"),
        }).ToList();

        var ok = new Button { Content = "Install", Style = (Style)FindResource("PatriotBlueButton"), Padding = new Thickness(18, 8, 18, 8), IsDefault = true };
        var cancel = new Button { Content = "Cancel", Style = (Style)FindResource("SecondaryButton"), Padding = new Thickness(18, 8, 18, 8), IsCancel = true };
        var win = NewDialog("ViceHook", 460, 210 + boxes.Count * 32);
        var picked = false;
        ok.Click += (_, _) =>
        {
            if (boxes.All(b => b.IsChecked != true))
            {
                LocBox.Show(win, "Choose at least one runner.", "ViceHook", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            picked = true;
            win.Close();
        };
        var body = new StackPanel { Margin = new Thickness(22) };
        body.Children.Add(new TextBlock { Text = "Choose the runners to install ViceHook into:", FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = ThemeBrushes.Get("Text.Heading"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) });
        foreach (var b in boxes) body.Children.Add(b);
        body.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0), Children = { cancel, new Border { Width = 8 }, ok } });
        win.Content = body;
        win.ShowDialog();
        if (!picked) return;

        var chosen = boxes.Where(b => b.IsChecked == true).Select(b => (ViceHookTarget)b.Tag!).ToList();
        if (chosen.Count == 0) return;

        _viceHookBusy = true;
        RefreshViceHookPanel();
        var tmpDir = Path.Combine(Path.GetTempPath(), "AmericasLauncher-ViceHook");
        var tmpZip = Path.Combine(tmpDir, "vicehook.zip");
        try
        {
            ViceHookLogText.Text = "Fetching latest ViceHook release...";
            if (string.IsNullOrWhiteSpace(_viceHookLatestUrl) && !await ResolveViceHookLatestAsync())
            {
                ViceHookLogText.Text = "Could not find the ViceHook Windows release zip on GitHub.";
                return;
            }

            Directory.CreateDirectory(tmpDir);
            var assetName = _viceHookLatestName ?? "ViceHook-windows-x64.zip";
            using (var resp = await VodkaSource.Http.GetAsync(_viceHookLatestUrl!, HttpCompletionOption.ResponseHeadersRead))
            {
                resp.EnsureSuccessStatusCode();
                var total = resp.Content.Headers.ContentLength ?? 0;
                long read = 0;
                await using var src = await resp.Content.ReadAsStreamAsync();
                await using var fs = File.Create(tmpZip);
                var buf = new byte[128 * 1024];
                int n;
                while ((n = await src.ReadAsync(buf)) > 0)
                {
                    await fs.WriteAsync(buf.AsMemory(0, n));
                    read += n;
                    if (read % (1024 * 1024) < n || read == total)
                    {
                        var mb = read / (1024.0 * 1024.0);
                        ViceHookLogText.Text = total > 0
                            ? $"Downloading {assetName}: {mb:0.0} / {total / (1024.0 * 1024.0):0.0} MB ({read * 100.0 / total:0}%)"
                            : $"Downloading {assetName}: {mb:0.0} MB...";
                    }
                }
            }

            var tag = _viceHookLatestTag ?? "installed";
            using var zip = ZipFile.OpenRead(tmpZip);
            foreach (var target in chosen)
            {
                ViceHookLogText.Text = $"Installing ViceHook into {target.DisplayName}...";
                Directory.CreateDirectory(target.ModsDir);
                var written = new List<string>();
                foreach (var entry in zip.Entries)
                {
                    if (string.IsNullOrEmpty(entry.Name)) continue;
                    var norm = entry.FullName.Replace('\\', '/').TrimStart('/');
                    if (!norm.StartsWith("bin/", StringComparison.OrdinalIgnoreCase)) continue;
                    if (!ViceHookBinFiles.Any(f => f.Equals(entry.Name, StringComparison.OrdinalIgnoreCase))) continue;
                    var dest = Path.Combine(target.ModsDir, entry.Name);
                    entry.ExtractToFile(dest, overwrite: true);
                    written.Add(dest);
                }

                var verObj = new { version = tag, files = written };
                File.WriteAllText(Path.Combine(target.ModsDir, ViceHookVersionFile), JsonSerializer.Serialize(verObj));
                SaveBatchManifest("vicehook", target.Key, written);
            }

            ViceHookLogText.Text = $"Installed ViceHook {tag} for {string.Join(", ", chosen.Select(c => c.DisplayName))}.";
            RefreshFightClubPanel();
        }
        catch (Exception ex)
        {
            ViceHookLogText.Text = "Install failed: " + ex.Message;
            LocBox.Show($"Could not install ViceHook:\n\n{ex.Message}", "ViceHook", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            try { if (File.Exists(tmpZip)) File.Delete(tmpZip); } catch { }
            _viceHookBusy = false;
            RefreshViceHookPanel();
        }
    }

    private void ViceHookDelete_Click(object sender, RoutedEventArgs e)
    {
        var rows = ViceHookInstalledRows();
        if (rows.Count == 0) return;

        var chosen = AskModDeleteTargets(
            "ViceHook",
            rows.Select(r => (r.T, r.T.DisplayName)).ToList(),
            "ViceHook plugins (such as Fight Club VI) will stop working until ViceHook is installed again.");
        if (chosen == null || chosen.Count == 0) return;

        foreach (var target in chosen)
        {
            DeleteBatchManifestFiles("vicehook", target.Key);
            foreach (var name in ViceHookBinFiles)
            {
                var p = Path.Combine(target.ModsDir, name);
                try { if (File.Exists(p)) File.Delete(p); } catch { }
            }
            var verPath = Path.Combine(target.ModsDir, ViceHookVersionFile);
            try { if (File.Exists(verPath)) File.Delete(verPath); } catch { }
        }

        ViceHookLogText.Text = $"Removed ViceHook from {string.Join(", ", chosen.Select(c => c.DisplayName))}.";
        RefreshViceHookPanel();
        RefreshFightClubPanel();
    }

    private void ViceHookGitHub_Click(object sender, RoutedEventArgs e) => ExternalLink.Open(ViceHookPage);
}

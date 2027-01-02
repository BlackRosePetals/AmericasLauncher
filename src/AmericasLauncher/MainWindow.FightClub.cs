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
/// Fight Club VI (eyedeuh/Fight-Club-VI): underground boxing club mod that requires ViceHook.
/// Automatically selects the LARP zip for Larp-family runners (with texture-replace gloves icon)
/// and the VODKA zip (FightClub.asi + stub fight_club.dll + FightClub assets) for all others.
/// </summary>
public partial class MainWindow
{
    private const string FightClubPage = "https://github.com/eyedeuh/Fight-Club-VI";
    private const string FightClubLatestApi = "https://api.github.com/repos/eyedeuh/Fight-Club-VI/releases/latest";

    private bool _fightClubBusy;
    private string? _fightClubLatestTag;
    private string? _fightClubLatestUrl;
    private string? _fightClubLatestName;

    private static bool FightClubIsLarpRunner(ViceHookTarget t) =>
        t.Runner.Id is RunnerIds.CnfCommunity or RunnerIds.Lmb or RunnerIds.CnfAmd or RunnerIds.CnfGimzzy;

    private List<(ViceHookTarget T, string Version)> FightClubInstalledRows()
    {
        var rows = new List<(ViceHookTarget, string)>();
        foreach (var t in ViceHookTargets())
        {
            var hasFile = File.Exists(Path.Combine(t.ModsDir, "FightClub.asi"))
                          || File.Exists(Path.Combine(t.ModsDir, "fight_club.dll"))
                          || LoadBatchManifest("fightclub", t.Key).Any(File.Exists);
            if (!hasFile) continue;
            var ver = _config.ViseBatchInstalled.TryGetValue("fightclub", out var map) && map.TryGetValue(t.Key, out var v) ? v : "installed";
            rows.Add((t, ver));
        }
        return rows;
    }

    private void RefreshFightClubPanel()
    {
        if (FightClubInstallButton == null || FightClubStatusText == null) return;
        var rows = FightClubInstalledRows();
        var hasUpdate = _fightClubLatestTag != null && rows.Any(r => !SameTag(r.Version, _fightClubLatestTag));

        FightClubInstallButton.IsEnabled = !_fightClubBusy;
        FightClubCheckButton.IsEnabled = !_fightClubBusy;
        FightClubDeleteButton.IsEnabled = !_fightClubBusy && rows.Count > 0;

        FightClubStatusText.Text = rows.Count == 0
            ? "Not installed for any runner."
            : "Installed for: " + string.Join(", ", rows.Select(r =>
                r.Version is "installed" ? r.T.DisplayName : $"{r.T.DisplayName} ({r.Version})"));

        if (FightClubLogText != null && !_fightClubBusy && _fightClubLatestTag != null)
        {
            FightClubLogText.Text = hasUpdate ? $"Update available: {_fightClubLatestTag}"
                : rows.Count == 0 ? $"Latest version: {_fightClubLatestTag}"
                : $"Up to date ({_fightClubLatestTag}).";
        }
    }

    private async Task<bool> ResolveFightClubLatestAsync()
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, FightClubLatestApi);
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
                if (name.StartsWith("FightClub", StringComparison.OrdinalIgnoreCase)
                    && name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    _fightClubLatestTag = tag;
                    _fightClubLatestName = name;
                    _fightClubLatestUrl = JsonText(a, "browser_download_url");
                    return true;
                }
            }
        }
        return false;
    }

    private async void FightClubCheck_Click(object sender, RoutedEventArgs e)
    {
        if (_fightClubBusy) return;
        _fightClubBusy = true;
        RefreshFightClubPanel();
        FightClubLogText.Text = "Checking GitHub for the latest Fight Club VI release...";
        try
        {
            FightClubLogText.Text = await ResolveFightClubLatestAsync()
                ? $"Latest release: {_fightClubLatestTag}"
                : "Could not find a Fight Club VI release zip on GitHub.";
        }
        catch (Exception ex) { FightClubLogText.Text = "Check failed: " + ex.Message; }
        finally { _fightClubBusy = false; RefreshFightClubPanel(); }
    }

    private async void FightClubInstall_Click(object sender, RoutedEventArgs e)
    {
        if (_fightClubBusy) return;
        var vhRows = ViceHookInstalledRows();
        if (vhRows.Count == 0)
        {
            LocBox.Show(
                "Fight Club VI requires ViceHook, and ViceHook is not installed in any runner. Install ViceHook first from the ViceHook card in the Trainers group.",
                "Fight Club VI", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var installedKeys = FightClubInstalledRows().Select(r => r.T.Key).ToHashSet(StringComparer.Ordinal);
        var boxes = vhRows.Select(r => new CheckBox
        {
            Content = r.T.DisplayName,
            IsChecked = installedKeys.Contains(r.T.Key),
            Tag = r.T,
            Margin = new Thickness(0, 0, 0, 8),
            FontSize = 13,
            Foreground = ThemeBrushes.Get("Text.Primary"),
        }).ToList();

        var ok = new Button { Content = "Install", Style = (Style)FindResource("PatriotBlueButton"), Padding = new Thickness(18, 8, 18, 8), IsDefault = true };
        var cancel = new Button { Content = "Cancel", Style = (Style)FindResource("SecondaryButton"), Padding = new Thickness(18, 8, 18, 8), IsCancel = true };
        var win = NewDialog("Fight Club VI", 460, 210 + boxes.Count * 32);
        var picked = false;
        ok.Click += (_, _) =>
        {
            if (boxes.All(b => b.IsChecked != true))
            {
                LocBox.Show(win, "Choose at least one runner.", "Fight Club VI", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            picked = true;
            win.Close();
        };
        var body = new StackPanel { Margin = new Thickness(22) };
        body.Children.Add(new TextBlock { Text = "Choose the ViceHook-enabled runners to install Fight Club VI into:", FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = ThemeBrushes.Get("Text.Heading"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) });
        foreach (var b in boxes) body.Children.Add(b);
        body.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0), Children = { cancel, new Border { Width = 8 }, ok } });
        win.Content = body;
        win.ShowDialog();
        if (!picked) return;

        var chosen = boxes.Where(b => b.IsChecked == true).Select(b => (ViceHookTarget)b.Tag!).ToList();
        if (chosen.Count == 0) return;

        _fightClubBusy = true;
        RefreshFightClubPanel();
        var tmpDir = Path.Combine(Path.GetTempPath(), "AmericasLauncher-FightClub");
        var tmpOuter = Path.Combine(tmpDir, "outer.zip");
        try
        {
            FightClubLogText.Text = "Fetching latest Fight Club VI release...";
            if (string.IsNullOrWhiteSpace(_fightClubLatestUrl) && !await ResolveFightClubLatestAsync())
            {
                FightClubLogText.Text = "Could not find a Fight Club VI release zip on GitHub.";
                return;
            }

            Directory.CreateDirectory(tmpDir);
            var assetName = _fightClubLatestName ?? "FightClub-VI.zip";
            using (var resp = await VodkaSource.Http.GetAsync(_fightClubLatestUrl!, HttpCompletionOption.ResponseHeadersRead))
            {
                resp.EnsureSuccessStatusCode();
                var total = resp.Content.Headers.ContentLength ?? 0;
                long read = 0;
                await using var src = await resp.Content.ReadAsStreamAsync();
                await using var fs = File.Create(tmpOuter);
                var buf = new byte[128 * 1024];
                int n;
                while ((n = await src.ReadAsync(buf)) > 0)
                {
                    await fs.WriteAsync(buf.AsMemory(0, n));
                    read += n;
                    if (read % (512 * 1024) < n || read == total)
                    {
                        var mb = read / (1024.0 * 1024.0);
                        FightClubLogText.Text = total > 0
                            ? $"Downloading {assetName}: {mb:0.0} / {total / (1024.0 * 1024.0):0.0} MB ({read * 100.0 / total:0}%)"
                            : $"Downloading {assetName}: {mb:0.0} MB...";
                    }
                }
            }

            var tag = _fightClubLatestTag ?? "installed";
            if (!_config.ViseBatchInstalled.TryGetValue("fightclub", out var fcMap))
            {
                fcMap = new Dictionary<string, string>(StringComparer.Ordinal);
                _config.ViseBatchInstalled["fightclub"] = fcMap;
            }

            using var outer = ZipFile.OpenRead(tmpOuter);
            var larpEntry = outer.Entries.FirstOrDefault(en => en.Name.Contains("LARP", StringComparison.OrdinalIgnoreCase) && en.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));
            var vodkaEntry = outer.Entries.FirstOrDefault(en => en.Name.Contains("VODKA", StringComparison.OrdinalIgnoreCase) && en.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));

            var larpZip = Path.Combine(tmpDir, "larp.zip");
            var vodkaZip = Path.Combine(tmpDir, "vodka.zip");
            if (larpEntry != null) larpEntry.ExtractToFile(larpZip, overwrite: true);
            if (vodkaEntry != null) vodkaEntry.ExtractToFile(vodkaZip, overwrite: true);

            foreach (var target in chosen)
            {
                FightClubLogText.Text = $"Installing Fight Club VI into {target.DisplayName}...";
                DeleteBatchManifestFiles("fightclub", target.Key);
                var written = new List<string>();
                var isLarp = FightClubIsLarpRunner(target) && File.Exists(larpZip);
                var srcZip = isLarp ? larpZip : (File.Exists(vodkaZip) ? vodkaZip : tmpOuter);

                using var inner = ZipFile.OpenRead(srcZip);
                foreach (var entry in inner.Entries)
                {
                    if (string.IsNullOrEmpty(entry.Name)) continue;
                    var norm = entry.FullName.Replace('\\', '/').TrimStart('/');
                    if (norm.Equals("VeilStudios_by_eyedeuh.txt", StringComparison.OrdinalIgnoreCase)) continue;

                    string dest;
                    if (isLarp)
                    {
                        if (norm.StartsWith("bin/mods/", StringComparison.OrdinalIgnoreCase))
                        {
                            var rel = norm["bin/mods/".Length..];
                            dest = Path.Combine(target.ModsDir, rel.Replace('/', Path.DirectorySeparatorChar));
                        }
                        else if (norm.StartsWith("bin/texture-replace/", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(target.LarpBinDir))
                        {
                            var rel = norm["bin/texture-replace/".Length..];
                            dest = Path.Combine(target.LarpBinDir, "texture-replace", rel.Replace('/', Path.DirectorySeparatorChar));
                        }
                        else if (norm.StartsWith("mods/", StringComparison.OrdinalIgnoreCase))
                        {
                            var rel = norm["mods/".Length..];
                            dest = Path.Combine(target.ModsDir, rel.Replace('/', Path.DirectorySeparatorChar));
                        }
                        else continue;
                    }
                    else
                    {
                        dest = Path.Combine(target.ModsDir, norm.Replace('/', Path.DirectorySeparatorChar));
                    }

                    var fullDest = Path.GetFullPath(dest);
                    Directory.CreateDirectory(Path.GetDirectoryName(fullDest)!);
                    entry.ExtractToFile(fullDest, overwrite: true);
                    written.Add(fullDest);
                }

                SaveBatchManifest("fightclub", target.Key, written);
                fcMap[target.Key] = tag;
            }

            _configService.Save(_config);
            FightClubLogText.Text = $"Installed Fight Club VI {tag} for {string.Join(", ", chosen.Select(c => c.DisplayName))}.";
        }
        catch (Exception ex)
        {
            FightClubLogText.Text = "Install failed: " + ex.Message;
            LocBox.Show($"Could not install Fight Club VI:\n\n{ex.Message}", "Fight Club VI", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            try { if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, recursive: true); } catch { }
            _fightClubBusy = false;
            RefreshFightClubPanel();
        }
    }

    private void FightClubDelete_Click(object sender, RoutedEventArgs e)
    {
        var rows = FightClubInstalledRows();
        if (rows.Count == 0) return;

        var chosen = AskModDeleteTargets("Fight Club VI", rows.Select(r => (r.T, r.T.DisplayName)).ToList());
        if (chosen == null || chosen.Count == 0) return;

        foreach (var target in chosen)
        {
            DeleteBatchManifestFiles("fightclub", target.Key);
            foreach (var name in new[] { "FightClub.asi", "fight_club.dll" })
            {
                var p = Path.Combine(target.ModsDir, name);
                try { if (File.Exists(p)) File.Delete(p); } catch { }
            }
            var dir = Path.Combine(target.ModsDir, "FightClub");
            try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); } catch { }
            if (_config.ViseBatchInstalled.TryGetValue("fightclub", out var fcMap))
                fcMap.Remove(target.Key);
        }

        _configService.Save(_config);
        FightClubLogText.Text = $"Removed Fight Club VI from {string.Join(", ", chosen.Select(c => c.DisplayName))}.";
        RefreshFightClubPanel();
    }

    private void FightClubGitHub_Click(object sender, RoutedEventArgs e) => ExternalLink.Open(FightClubPage);
}

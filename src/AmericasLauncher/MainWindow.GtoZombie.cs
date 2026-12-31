// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using AmericasLauncher.Models;
using AmericasLauncher.Services;

namespace AmericasLauncher;

/// <summary>
/// GTO - Zombie Mod (gtomod/gtomod, Grand Theft Oxygen): a VISE zombie outbreak mod with 12 modes,
/// 3 quests (16 missions), 7 evolved zombies, and 4 native plugins. Downloads the release ZIP directly
/// and extracts only the mod files (scripts, plugins, assets) into each chosen runner's VISE folder
/// without running install.cmd or downloading VISE automatically.
/// </summary>
public partial class MainWindow
{
    private const string GtoZombiePage = "https://github.com/gtomod/gtomod";
    private const string GtoZombieLatestApi = "https://api.github.com/repos/gtomod/gtomod/releases/latest";

    private static readonly string[] GtoZombiePlugins =
    [
        "gto-profile.asi",
        "gto-limbs.asi",
        "gto-bodies.asi",
        "gto-phone.asi",
    ];

    private string? _gtoZombieLatestTag;
    private string? _gtoZombieLatestUrl;
    private bool _gtoZombieBusy;

    private static bool GtoZombieIn(string exeDir) =>
        File.Exists(Path.Combine(exeDir, "packages", "grand_theft_oxygen", "scripts", "main.luau"))
        || File.Exists(Path.Combine(exeDir, "packages", "grand_theft_oxygen", "vise.mod.json"))
        || File.Exists(Path.Combine(exeDir, "scripts", "grand_theft_oxygen", "scripts", "main.luau"))
        || File.Exists(Path.Combine(exeDir, "scripts", "grand_theft_oxygen", "main.luau"))
        || File.Exists(Path.Combine(exeDir, "plugins", "gto-bodies.asi"));

    private static bool ViseSupportsPackages(string runnerDir)
    {
        var manifest = Path.Combine(runnerDir, "vise-bundle.json");
        if (!File.Exists(manifest)) return false;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(manifest));
            if (doc.RootElement.TryGetProperty("features", out var features) && features.ValueKind == JsonValueKind.Array)
                return features.EnumerateArray().Any(e => string.Equals(e.GetString(), "packages", StringComparison.OrdinalIgnoreCase));
        }
        catch { }
        return false;
    }

    private List<(ViseTarget T, string Dir)> GtoZombieInstalledRows()
    {
        var rows = new List<(ViseTarget, string)>();
        foreach (var t in ViseTargets())
        {
            if (ViseRunnerDir(t) is not { } dir) continue;
            if (GtoZombieIn(dir)) rows.Add((t, dir));
        }
        return rows;
    }

    private void RefreshGtoZombie()
    {
        var rows = GtoZombieInstalledRows();
        if (GtoZombieStatusText != null)
            GtoZombieStatusText.Text = rows.Count == 0
                ? "Not installed for any runner."
                : "Installed for: " + string.Join(", ", rows.Select(r => r.T.DisplayName));
        if (GtoZombieDeleteButton != null)
            GtoZombieDeleteButton.IsEnabled = rows.Count > 0 && !_gtoZombieBusy;
        if (GtoZombieInstallButton != null)
            GtoZombieInstallButton.IsEnabled = !_gtoZombieBusy;
        if (GtoZombieFullInstallButton != null)
            GtoZombieFullInstallButton.IsEnabled = !_gtoZombieBusy;
        if (GtoZombieCheckButton != null)
            GtoZombieCheckButton.IsEnabled = !_gtoZombieBusy;
    }

    private async Task<bool> ResolveGtoZombieLatestAsync()
    {
        using var req = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get, GtoZombieLatestApi);
        req.Headers.UserAgent.ParseAdd("AmericasLauncher");
        using var resp = await VodkaSource.Http.SendAsync(req);
        if (!resp.IsSuccessStatusCode) return false;
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        var root = doc.RootElement;
        var tag = root.TryGetProperty("tag_name", out var t) ? t.GetString() : null;
        string? url = null;
        if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (var a in assets.EnumerateArray())
            {
                var name = a.TryGetProperty("name", out var n) ? n.GetString() : null;
                if (name != null
                    && name.StartsWith("Grand-Theft-Oxygen-", StringComparison.OrdinalIgnoreCase)
                    && name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    url = a.TryGetProperty("browser_download_url", out var u) ? u.GetString() : null;
                    break;
                }
            }
        }
        if (string.IsNullOrWhiteSpace(url)) return false;
        _gtoZombieLatestTag = tag;
        _gtoZombieLatestUrl = url;
        return true;
    }

    private async void GtoZombieCheck_Click(object sender, RoutedEventArgs e)
    {
        if (_gtoZombieBusy) return;
        _gtoZombieBusy = true;
        RefreshGtoZombie();
        GtoZombieLogText.Text = "Checking GitHub for the latest release...";
        try
        {
            if (await ResolveGtoZombieLatestAsync())
                GtoZombieLogText.Text = $"Latest release: {_gtoZombieLatestTag}";
            else
                GtoZombieLogText.Text = "Could not find a release ZIP on GitHub.";
        }
        catch (Exception ex) { GtoZombieLogText.Text = "Check failed: " + ex.Message; }
        finally { _gtoZombieBusy = false; RefreshGtoZombie(); }
    }

    private async void GtoZombieInstall_Click(object sender, RoutedEventArgs e) =>
        await InstallGtoZombieAsync(includeCharacters: false);

    private async void GtoZombieFullInstall_Click(object sender, RoutedEventArgs e)
    {
        if (_gtoZombieBusy) return;
        if (!RequireGamePaths()) return;
        if (LocBox.Show(
                "Install Full builds custom 3D characters, skins, and open wounds directly from your game files.\n\n" +
                "This takes about 10 minutes per runner and requires extra disk space. " +
                "It will NOT install or overwrite VISE.\n\nContinue?",
                "GTO - Zombie Mod (Full Install)", MessageBoxButton.YesNo, MessageBoxImage.Information) != MessageBoxResult.Yes)
            return;
        await InstallGtoZombieAsync(includeCharacters: true);
    }

    private async Task InstallGtoZombieAsync(bool includeCharacters)
    {
        if (_gtoZombieBusy) return;
        var installed = ViseTargets()
            .Select(t => (T: t, Dir: ViseRunnerDir(t)))
            .Where(r => r.Dir != null)
            .Select(r => (r.T, Dir: r.Dir!, Vise: ViseInstalledVersion(r.Dir!) != null
                || (r.T.Runner.Id == RunnerIds.Suspect && (ViseInstalledVersion(SuspectPackage.Root) != null || ViseInstalledVersion(SuspectPackage.ModsDir) != null))))
            .ToList();
        if (!installed.Any(r => r.Vise))
        {
            LocBox.Show("Install VISE first on at least one runner.", "GTO - Zombie Mod", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var rows = installed.Select(r => (r.T, r.Dir, Box: new CheckBox
        {
            Content = r.Vise ? r.T.DisplayName : $"{r.T.DisplayName} (VISE not installed)",
            IsEnabled = r.Vise,
            Margin = new Thickness(0, 4, 0, 0),
        })).ToList();
        var pickedFlag = false;
        var win = NewDialog("GTO - Zombie Mod", 420, 360);
        var ok = new Button { Content = "Install", Style = (Style)FindResource("PatriotBlueButton"), Padding = new Thickness(18, 6, 18, 6), IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = "Cancel", Style = (Style)FindResource("SecondaryButton"), Padding = new Thickness(16, 6, 16, 6), IsCancel = true };
        ok.Click += (_, _) =>
        {
            if (rows.All(r => r.Box.IsChecked != true))
            {
                LocBox.Show(win, "Choose at least one runner.", "GTO - Zombie Mod", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            pickedFlag = true;
            win.Close();
        };
        var panel = new StackPanel();
        panel.Children.Add(Txt("Install GTO - Zombie Mod into:", 14, "Text.Heading"));
        foreach (var r in rows) panel.Children.Add(r.Box);
        win.Content = DialogLayout(new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, ok, cancel);
        win.ShowDialog();
        var picked = pickedFlag ? rows.Where(r => r.Box.IsChecked == true).Select(r => (r.T, r.Dir)).ToList() : new List<(ViseTarget T, string Dir)>();
        if (picked.Count == 0) return;
        if (picked.Any(p => p.T.Runner.Id == RunnerIds.WingVIn))
            WarnWingVInModSupport(title: "GTO - Zombie Mod");

        _gtoZombieBusy = true;
        RefreshGtoZombie();
        var tmp = Path.Combine(Path.GetTempPath(), $"americas-gto-zombie-{Guid.NewGuid():N}");
        try
        {
            if (_gtoZombieLatestUrl == null && !await ResolveGtoZombieLatestAsync())
            {
                GtoZombieLogText.Text = "Could not find a release ZIP on GitHub.";
                return;
            }
            Directory.CreateDirectory(tmp);
            var zipPath = Path.Combine(tmp, "gto-zombie.zip");
            GtoZombieLogText.Text = $"Downloading {_gtoZombieLatestTag} (~390 MB)...";
            await ReleaseDownload.DownloadAsync(VodkaSource.Http, _gtoZombieLatestUrl!, zipPath, null, CancellationToken.None);

            // Extract grand_theft_oxygen/ (and for Full Install, setup/characters/ and setup/wounds/ ONLY — never setup/vise/ or install.cmd).
            GtoZombieLogText.Text = includeCharacters
                ? "Extracting mod package and character/wound builders..."
                : "Extracting mod scripts, plugins, and assets...";
            var gtoDir = Path.Combine(tmp, "grand_theft_oxygen");
            var setupCharsDir = Path.Combine(tmp, "setup", "characters");
            var setupWoundsDir = Path.Combine(tmp, "setup", "wounds");
            Directory.CreateDirectory(gtoDir);
            using (var archive = ZipFile.OpenRead(zipPath))
            {
                foreach (var entry in archive.Entries)
                {
                    if (string.IsNullOrEmpty(entry.Name)) continue;
                    var normalized = entry.FullName.Replace('\\', '/');

                    string? destRoot = null;
                    string? rel = null;
                    foreach (var (marker, root) in includeCharacters
                        ? new[]
                        {
                            ("grand_theft_oxygen/", gtoDir),
                            ("setup/characters/", setupCharsDir),
                            ("setup/wounds/", setupWoundsDir),
                        }
                        : new[]
                        {
                            ("grand_theft_oxygen/", gtoDir),
                        })
                    {
                        var slashMarker = "/" + marker;
                        var idx = normalized.IndexOf(slashMarker, StringComparison.OrdinalIgnoreCase);
                        if (idx >= 0) { destRoot = root; rel = normalized[(idx + slashMarker.Length)..]; break; }
                        if (normalized.StartsWith(marker, StringComparison.OrdinalIgnoreCase))
                        { destRoot = root; rel = normalized[marker.Length..]; break; }
                    }
                    if (destRoot == null || string.IsNullOrEmpty(rel)) continue;

                    Directory.CreateDirectory(destRoot);
                    var fullOut = Path.GetFullPath(destRoot) + Path.DirectorySeparatorChar;
                    var dest = Path.GetFullPath(Path.Combine(destRoot, rel.Replace('/', Path.DirectorySeparatorChar)));
                    if (!dest.StartsWith(fullOut, StringComparison.OrdinalIgnoreCase)) continue;
                    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                    entry.ExtractToFile(dest, overwrite: true);
                }
            }

            foreach (var (_, dir) in picked)
            {
                var usePackages = ViseSupportsPackages(dir);
                var oldScriptsMod = Path.Combine(dir, "scripts", "grand_theft_oxygen");
                var oldPackagesMod = Path.Combine(dir, "packages", "grand_theft_oxygen");

                if (usePackages)
                {
                    // VISE v1.2+ package layout: self-contained under packages\grand_theft_oxygen (with vise.mod.json, scripts/, plugins/, assets/).
                    if (Directory.Exists(oldScriptsMod))
                        try { Directory.Delete(oldScriptsMod, recursive: true); } catch { }
                    foreach (var asi in GtoZombiePlugins)
                    {
                        var stale = Path.Combine(dir, "plugins", asi);
                        try { if (File.Exists(stale)) File.Delete(stale); } catch { }
                    }
                    if (Directory.Exists(oldPackagesMod))
                        try { Directory.Delete(oldPackagesMod, recursive: true); } catch { }
                    Directory.CreateDirectory(oldPackagesMod);
                    foreach (var file in Directory.EnumerateFiles(gtoDir, "*", SearchOption.AllDirectories))
                    {
                        var rel = Path.GetRelativePath(gtoDir, file);
                        var dst = Path.Combine(oldPackagesMod, rel);
                        Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                        File.Copy(file, dst, overwrite: true);
                    }
                }
                else
                {
                    // Legacy flat fallback for VISE bundles without "packages" feature.
                    if (Directory.Exists(oldPackagesMod))
                        try { Directory.Delete(oldPackagesMod, recursive: true); } catch { }
                    if (Directory.Exists(oldScriptsMod))
                        try { Directory.Delete(oldScriptsMod, recursive: true); } catch { }
                    Directory.CreateDirectory(oldScriptsMod);
                    foreach (var file in Directory.EnumerateFiles(gtoDir, "*", SearchOption.AllDirectories))
                    {
                        var rel = Path.GetRelativePath(gtoDir, file);
                        var dst = Path.Combine(oldScriptsMod, rel);
                        Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                        File.Copy(file, dst, overwrite: true);
                    }

                    // Also place the 4 native .asi plugins directly in <runner>\plugins so older VISE loads them reliably.
                    var srcPlugins = Path.Combine(gtoDir, "plugins");
                    if (Directory.Exists(srcPlugins))
                    {
                        var dstPlugins = Path.Combine(dir, "plugins");
                        Directory.CreateDirectory(dstPlugins);
                        foreach (var file in Directory.EnumerateFiles(srcPlugins, "*", SearchOption.AllDirectories))
                        {
                            var rel = Path.GetRelativePath(srcPlugins, file);
                            var dst = Path.Combine(dstPlugins, rel);
                            Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                            File.Copy(file, dst, overwrite: true);
                        }
                    }
                }
            }
            var charNotes = new List<string>();
            if (includeCharacters)
            {
                var pythonExe = Path.Combine(setupCharsDir, "python", "python.exe");
                var addCharsPy = Path.Combine(setupCharsDir, "add_characters.py");
                var buildGutsPy = Path.Combine(setupWoundsDir, "build_guts.py");
                var gtoNotes = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GrandTheftOxygen");
                var woundsWork = Path.Combine(gtoNotes, "wounds");
                Directory.CreateDirectory(gtoNotes);

                foreach (var (target, dir) in picked)
                {
                    var log = _runnerLogs.Get(target.Runner.Id).Write;
                    if (!File.Exists(pythonExe) || !File.Exists(addCharsPy))
                    {
                        charNotes.Add($"{target.DisplayName}: custom character builder was missing from the archive.");
                        continue;
                    }
                    GtoZombieLogText.Text = $"Building custom characters & skins for {target.DisplayName} (this can take ~10 min)...";
                    log($"[GTO] Running add_characters.py for {dir} (without touching VISE)...");
                    var charExit = await ProcessRunner.RunAsync(
                        pythonExe,
                        $"-X utf8 \"{addCharsPy}\" add --no-test --runner \"{dir}\"",
                        setupCharsDir,
                        line => log("[GTO] " + line));
                    if (charExit != 0)
                    {
                        charNotes.Add($"{target.DisplayName}: characters builder exited with code {charExit} (check runner log).");
                        continue;
                    }

                    if (File.Exists(buildGutsPy) && !string.IsNullOrWhiteSpace(_config.GameFolder) && Directory.Exists(_config.GameFolder))
                    {
                        GtoZombieLogText.Text = $"Building open wounds for {target.DisplayName}...";
                        Directory.CreateDirectory(woundsWork);
                        log("[GTO] Running build_guts.py...");
                        var woundExit = await ProcessRunner.RunAsync(
                            pythonExe,
                            $"-X utf8 \"{buildGutsPy}\" update \"{_config.GameFolder}\" \"{setupCharsDir}\" \"{dir}\" \"{woundsWork}\"",
                            setupWoundsDir,
                            line => log("[GTO] " + line));
                        try { if (Directory.Exists(woundsWork)) Directory.Delete(woundsWork, recursive: true); } catch { }
                        if (woundExit != 0)
                            charNotes.Add($"{target.DisplayName}: wounds builder exited with code {woundExit} (characters were still installed).");
                    }
                }
            }

            GtoZombieLogText.Text = includeCharacters
                ? (charNotes.Count == 0
                    ? $"Installed full {_gtoZombieLatestTag} (with custom characters) into {picked.Count} runner(s). Press HOME to start/stop, END for settings."
                    : $"Installed {_gtoZombieLatestTag} into {picked.Count} runner(s) with notes: {string.Join(" | ", charNotes)}")
                : $"Installed {_gtoZombieLatestTag} into {picked.Count} runner(s). Press HOME to start/stop, END for settings.";
        }
        catch (Exception ex) { GtoZombieLogText.Text = "Install failed: " + ex.Message; }
        finally
        {
            try { if (Directory.Exists(tmp)) Directory.Delete(tmp, recursive: true); } catch { }
            _gtoZombieBusy = false;
            RefreshGtoZombie();
        }
    }

    private void GtoZombieDelete_Click(object sender, RoutedEventArgs e)
    {
        var rows = GtoZombieInstalledRows();
        if (rows.Count == 0) return;
        if (LocBox.Show($"Remove GTO - Zombie Mod from {string.Join(", ", rows.Select(r => r.T.DisplayName))}?",
                "GTO - Zombie Mod", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        foreach (var (_, dir) in rows)
        {
            var pkgDir = Path.Combine(dir, "packages", "grand_theft_oxygen");
            try { if (Directory.Exists(pkgDir)) Directory.Delete(pkgDir, recursive: true); } catch { }
            var modDir = Path.Combine(dir, "scripts", "grand_theft_oxygen");
            try { if (Directory.Exists(modDir)) Directory.Delete(modDir, recursive: true); } catch { }
            foreach (var asi in GtoZombiePlugins)
            {
                var p = Path.Combine(dir, "plugins", asi);
                try { if (File.Exists(p)) File.Delete(p); } catch { }
            }
        }
        GtoZombieLogText.Text = "Removed GTO - Zombie Mod from installed runners.";
        RefreshGtoZombie();
    }

    private void GtoZombieGitHub_Click(object sender, RoutedEventArgs e) => ExternalLink.Open(GtoZombiePage);
}

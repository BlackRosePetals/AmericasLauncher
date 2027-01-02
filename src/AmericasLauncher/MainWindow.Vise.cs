// SPDX-License-Identifier: GPL-2.0-only
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AmericasLauncher.Models;
using AmericasLauncher.Services;

namespace AmericasLauncher;

/// <summary>
/// VISE card (Mods page, Trainers group). Install asks which runners to put VISE in; only runners that are installed
/// can be picked. The newest VISE Runner Bundle is downloaded (see RadioVise.cs) and its Install-VISE.cmd runs
/// non-interactively: /install "&lt;runner folder&gt;" (the trainer menu is installed by default). Delete runs /uninstall.
/// The installed version is read from vise-bundle.json next to vise_core.dll, as VISE's launcher guide describes.
/// </summary>
public partial class MainWindow
{
    private bool _viseBusy;
    private string? _viseLatestTag;   // null until "Check for updates" (or Install) has read the newest release

    /// <summary>One runner VISE can be installed into: the full path of its game exe, and the name shown in the picker.</summary>
    private sealed record ViseTarget(BuiltInRunner Runner, string? ExePath, string? Label = null)
    {
        public string DisplayName => Label ?? Runner.Title;
    }

    private static string? ViseJoin(string? folder, params string[] parts) =>
        string.IsNullOrWhiteSpace(folder) ? null : Path.Combine(new[] { folder }.Concat(parts).ToArray());

    private List<ViseTarget> ViseTargets()
    {
        var vodka = RuntimeVodkaProfile();
        var vodkaRdna = RuntimeVodkaRdnaProfile();
        return
        [
            new(BuiltInRunners.Vodka, vodka == null ? null : ViseJoin(VodkaOutputDir(vodka), "vodka.exe")),
            new(BuiltInRunners.VodkaRdna, vodkaRdna == null ? null : ViseJoin(VodkaOutputDir(vodkaRdna), "vodka.exe")),
            new(BuiltInRunners.VodkaContinued, RuntimeVodkaContinuedProfile() is { } continued ? ViseJoin(VodkaOutputDir(continued), "vodka-continued.exe") : null),
            new(BuiltInRunners.CnfCommunity, ViseJoin(CnfCommunityFolder, "bin", "larp.exe")),
            new(BuiltInRunners.Lmb, File.Exists(LmbService.EngineExe) ? LmbService.EngineExe : null),
            new(BuiltInRunners.CnfAmd, ViseJoin(CnfAmdFolder, "bin", "larp.exe")),
            new(BuiltInRunners.MiniXs, string.IsNullOrWhiteSpace(MiniXsService.Exe) ? null : MiniXsService.Exe),
            new(BuiltInRunners.CnfGimzzy, ViseJoin(CnfGimzzyFolder, "bin", "larp.exe")),
            new(BuiltInRunners.Darner, DarnerViseExePath()),
            new(BuiltInRunners.ReVictory, ViseJoin(ReVictoryInstallFolder, "victory.exe")),
            new(BuiltInRunners.Bogdy, BogdyPackage.ExePath, "VIctory - Bogdy (AMD)"),
            new(BuiltInRunners.Bogdy, BogdyPackage.ExePathFor(nvidia: true), "VIctory - Bogdy (NVIDIA)"),
            new(BuiltInRunners.Tequila, TequilaService.EngineExe),
            new(BuiltInRunners.WingVIn, WingVInService.ExePath),
            new(BuiltInRunners.Suspect, SuspectPackage.ExePathFor(false), "Suspect Classic"),
            new(BuiltInRunners.Suspect, SuspectNativeViseExePath(), "Suspect Native"),
        ];
    }

    /// <summary>Suspect Native runs the generated <c>native\native\suspect-native.exe</c>; fall back to the wrapper exe before first launch.</summary>
    private static string? SuspectNativeViseExePath()
    {
        var innerExe = Path.Combine(SuspectPackage.NativeDir, "native", "suspect-native.exe");
        if (File.Exists(innerExe)) return innerExe;
        return SuspectPackage.ExePathFor(true);
    }

    private static bool SuspectNativeInnerExeExists() =>
        File.Exists(Path.Combine(SuspectPackage.NativeDir, "native", "suspect-native.exe"));

    /// <summary>Darner v2026.12.26.01+ loads VISE from <c>native\</c>; fall back to the root exe if <c>native\darner.exe</c> doesn't exist yet.</summary>
    private string? DarnerViseExePath()
    {
        var nativeExe = ViseJoin(DarnerInstallFolder, "native", "darner.exe");
        if (nativeExe != null && File.Exists(nativeExe)) return nativeExe;
        return ViseJoin(DarnerInstallFolder, "darner.exe");
    }

    private bool DarnerNativeExeExists()
    {
        var nativeExe = ViseJoin(DarnerInstallFolder, "native", "darner.exe");
        return nativeExe != null && File.Exists(nativeExe);
    }

    /// <summary>A runner is installed when its game exe is there. The folder is the one that holds the exe.</summary>
    private static bool ViseRunnerInstalled(ViseTarget t) => t.ExePath != null && File.Exists(t.ExePath);

    private static string? ViseRunnerDir(ViseTarget t) => ViseRunnerInstalled(t) ? Path.GetDirectoryName(t.ExePath!) : null;

    /// <summary>
    /// Install-VISE.ps1 redirects Darner's <c>native\</c> folder back to the root <c>darner.exe</c>
    /// folder unless <c>native\xinput1_4.dll</c> already exists (issue #1378). Return whichever
    /// folder actually contains <c>vise_core.dll</c>.
    /// </summary>
    private static string? DarnerInstalledViseDir(string dir)
    {
        if (File.Exists(Path.Combine(dir, "vise_core.dll"))) return dir;
        if (string.Equals(Path.GetFileName(dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)), "native", StringComparison.OrdinalIgnoreCase))
        {
            var root = Path.GetDirectoryName(dir);
            if (!string.IsNullOrWhiteSpace(root)
                && File.Exists(Path.Combine(root, "darner.exe"))
                && File.Exists(Path.Combine(root, "vise_core.dll")))
                return root;
        }
        return null;
    }

    private static bool IsWingVInDir(string dir)
    {
        if (string.IsNullOrWhiteSpace(dir)) return false;
        var wingDir = WingVInService.Dir;
        if (string.IsNullOrWhiteSpace(wingDir) || !WingVInService.IsInstalled) return false;
        try
        {
            return string.Equals(
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir)),
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(wingDir)),
                StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    /// <summary>The VISE version in a runner folder, "built-in" for WingVIn, or "installed" when VISE's core is there without its version file.</summary>
    private static string? ViseInstalledVersion(string dir)
    {
        if (IsWingVInDir(dir)) return "built-in";
        var effective = DarnerInstalledViseDir(dir) ?? dir;
        if (!File.Exists(Path.Combine(effective, "vise_core.dll"))) return null;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(effective, "vise-bundle.json")));
            if (doc.RootElement.TryGetProperty("version", out var v) && v.GetString() is { Length: > 0 } s) return s;
        }
        catch (Exception) { }
        return "installed";
    }

    /// <summary>Version text without a leading "v", so "v0.5.0" and "0.5.0" compare equal.</summary>
    private static string ViseNorm(string? v) => (v ?? "").TrimStart('v', 'V');

    /// <summary>Runners with a launcher-managed (external, removable) VISE installation. Excludes WingVIn's built-in VISE.</summary>
    private List<(ViseTarget T, string Dir)> ViseInstalledRows()
    {
        var rows = new List<(ViseTarget T, string Dir)>();
        foreach (var t in ViseTargets())
        {
            if (t.Runner.Id == RunnerIds.WingVIn) continue;
            var dir = ViseRunnerDir(t);
            if (dir == null) continue;
            var effectiveDir = t.Runner.Id == RunnerIds.Darner ? (DarnerInstalledViseDir(dir) ?? dir) : dir;
            if (ViseInstalledVersion(effectiveDir) != null) rows.Add((t, effectiveDir));
        }
        return rows;
    }

    private void RefreshVisePanel()
    {
        if (ViseInstallButton == null) return;
        var rows = ViseInstalledRows();
        var coroqVer = CoroqViseInstalledVersion();
        var hasWingVinBuiltIn = WingVInService.IsInstalled;
        var installed = rows.Select(r => r.T.DisplayName).ToList();
        var externalVersions = rows.Select(r => ViseInstalledVersion(r.Dir)).ToList();
        if (coroqVer != null)
        {
            installed.Add("Coroq (script hook)");
            externalVersions.Add(coroqVer);
        }
        var removableCount = installed.Count;
        if (hasWingVinBuiltIn)
            installed.Add("WingVIn (Built-in)");
        var distinctVersions = externalVersions.Distinct().ToList();
        var hasUpdate = _viseLatestTag != null && distinctVersions.Any(v =>
            !string.Equals(ViseNorm(v), ViseNorm(_viseLatestTag), StringComparison.OrdinalIgnoreCase));

        ViseRunnersText.Text = installed.Count == 0 ? "Not installed for any runner." : "Installed for: " + string.Join(", ", installed);
        ViseInstallButton.IsEnabled = !_viseBusy;
        ViseCheckButton.IsEnabled = !_viseBusy;
        ViseDeleteButton.IsEnabled = !_viseBusy && removableCount > 0;

        string status;
        if (_viseBusy) status = "Working...";
        else if (installed.Count == 0) status = _viseLatestTag == null ? "Not installed for any runner." : $"Not installed for any runner. Latest version: {_viseLatestTag}.";
        else if (removableCount == 0 && hasWingVinBuiltIn)
        {
            status = "Installed for: WingVIn (Built-in).";
            if (_viseLatestTag != null) status += $" Latest external bundle: {_viseLatestTag}.";
        }
        else
        {
            var v = distinctVersions.Count == 1 ? distinctVersions[0] : "different versions";
            status = $"Installed in {string.Join(", ", installed)}: {v}.";
            if (_viseLatestTag != null)
                status += hasUpdate ? $" Update available: {_viseLatestTag}." : " Up to date.";
        }
        ViseStatusText.Text = status;
    }

    private async Task<string?> ViseLatestTagAsync()
    {
        using var resp = await ApiHttp.GetAsync(ViseApi);
        resp.EnsureSuccessStatusCode();
        using var doc = System.Text.Json.JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        return doc.RootElement.TryGetProperty("tag_name", out var t) ? t.GetString() : null;
    }

    private async void ViseCheck_Click(object sender, RoutedEventArgs e)
    {
        if (_viseBusy) return;
        _viseBusy = true;
        RefreshVisePanel();
        try { _viseLatestTag = await ViseLatestTagAsync(); }
        catch (Exception ex)
        {
            _viseLatestTag = null;
            LocBox.Show("Could not read the VISE release page: " + ex.Message, "Vise Mod", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { _viseBusy = false; }
        RefreshVisePanel();
    }

    private void ViseGitHub_Click(object sender, RoutedEventArgs e) =>
        AmericasLauncher.Services.ExternalLink.Open("https://github.com/letilav0/VISE");

    /// <summary>Asks which runners to install VISE in. Runners that are not installed are shown but cannot be picked.</summary>
    private (List<ViseTarget> Targets, bool IncludeCoroq)? ViseAskRunners()
    {
        var rows = new List<(ViseTarget T, CheckBox Box)>();
        foreach (var t in ViseTargets())
        {
            var installed = ViseRunnerInstalled(t);
            var isWingVin = t.Runner.Id == RunnerIds.WingVIn;
            var label = !installed
                ? $"{t.DisplayName}   (not installed)"
                : isWingVin
                    ? $"{t.DisplayName}   (built-in — no download needed)"
                    : $"{t.DisplayName}   ({Path.GetDirectoryName(t.ExePath!)})";
            var box = new CheckBox
            {
                Content = label,
                IsEnabled = installed && !isWingVin,
                IsChecked = installed && !isWingVin,
                Margin = new Thickness(0, 0, 0, 8),
                FontSize = 13,
                Foreground = ThemeBrushes.Get("Text.Primary")
            };
            rows.Add((t, box));
        }

        var coroqInstalled = CoroqService.IsInstalled;
        var coroqBox = new CheckBox
        {
            Content = coroqInstalled
                ? $"Coroq   (VISE-Kelvaroq script hook → {CoroqViseHookDir})"
                : "Coroq   (not installed)",
            IsEnabled = coroqInstalled,
            IsChecked = coroqInstalled,
            Margin = new Thickness(0, 0, 0, 8),
            FontSize = 13,
            Foreground = ThemeBrushes.Get("Text.Primary")
        };

        if (!rows.Any(r => r.Box.IsEnabled) && !coroqInstalled)
        {
            LocBox.Show("No runner with its game exe was found. Set the runner's folder first (under its Play button).",
                "Vise Mod", MessageBoxButton.OK, MessageBoxImage.Information);
            return null;
        }

        var ok = new Button { Content = "Install", Style = (Style)FindResource("PatriotBlueButton"), Padding = new Thickness(18, 8, 18, 8), IsDefault = true };
        var cancel = new Button { Content = "Cancel", Style = (Style)FindResource("SecondaryButton"), Padding = new Thickness(18, 8, 18, 8), IsCancel = true };
        var win = NewDialog("Vise Mod", 560, Math.Min(640, 270 + (rows.Count + 1) * 32));
        var picked = false;
        ok.Click += (_, _) =>
        {
            if (rows.All(r => r.Box.IsChecked != true) && coroqBox.IsChecked != true)
            {
                LocBox.Show(win, "Choose at least one installed runner.", "Vise Mod", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            picked = true;
            win.Close();
        };
        var body = new StackPanel();
        body.Children.Add(Txt("Install VISE into the runners you pick. Runners that are not installed cannot be picked.", 14, "Text.Heading"));
        var note = Txt("Native runners (Darner, Tequila Native, Suspect Native) need VISE v1.2.2+. WingVIn 0.1.22+ includes built-in VISE support.", 11.5, "Text.Muted");
        note.Margin = new Thickness(0, 4, 0, 10);
        note.TextWrapping = TextWrapping.Wrap;
        body.Children.Add(note);
        foreach (var r in rows) body.Children.Add(r.Box);
        body.Children.Add(coroqBox);
        win.Content = DialogLayout(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, ok, cancel);
        win.ShowDialog();
        if (!picked) return null;
        var chosen = rows.Where(r => r.Box.IsChecked == true).Select(r => r.T).ToList();
        if (chosen.Any(t => t.Runner.Id == RunnerIds.WingVIn))
            WarnWingVInModSupport(title: "Vise Mod");
        return (chosen, coroqBox.IsChecked == true);
    }

    /// <summary>Runs Install-VISE.cmd with the given arguments, hidden, and writes its output to a log. Returns the exit code.</summary>
    private static async Task<int> ViseRunScriptAsync(string script, string[] args, string logName)
    {
        Directory.CreateDirectory(MenyooService.LogDir);
        var log = Path.Combine(MenyooService.LogDir, $"{logName}-{DateTime.Now:yyyyMMdd-HHmmss}.log");
        var ps1 = Path.ChangeExtension(script, ".ps1");
        ProcessStartInfo psi;
        if (File.Exists(ps1))
        {
            psi = new ProcessStartInfo("powershell.exe")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = Path.GetDirectoryName(script)!
            };
            psi.ArgumentList.Add("-NoProfile");
            psi.ArgumentList.Add("-ExecutionPolicy");
            psi.ArgumentList.Add("Bypass");
            psi.ArgumentList.Add("-File");
            psi.ArgumentList.Add(ps1);
            foreach (var a in args) psi.ArgumentList.Add(a);
        }
        else
        {
            psi = new ProcessStartInfo(script)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = Path.GetDirectoryName(script)!
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
        }
        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("the VISE installer did not start.");
        var stdout = proc.StandardOutput.ReadToEndAsync();
        var stderr = proc.StandardError.ReadToEndAsync();
        await proc.WaitForExitAsync();
        await File.WriteAllTextAsync(log, await stdout + Environment.NewLine + await stderr);
        return proc.ExitCode;
    }

    private static string ViseCodeText(int code) => code switch
    {
        0 => "installed",
        2 => "the VISE download is incomplete. Try again.",
        3 => "the runner is open or its files are locked. Close the game and try again.",
        4 => "nothing to remove (VISE was not there).",
        _ => $"the VISE installer stopped with code {code}. See the log in the launcher's log folder."
    };

    private async void ViseInstall_Click(object sender, RoutedEventArgs e)
    {
        if (_viseBusy) return;
        var selection = ViseAskRunners();
        if (selection == null) return;
        var (chosen, includeCoroq) = selection.Value;
        if (chosen.Count == 0 && !includeCoroq) return;

        // Darner v2026.12.26.01+ loads VISE strictly from native\. Warn if native\darner.exe hasn't been created yet.
        var darnerTarget = chosen.FirstOrDefault(t => t.Runner.Id == RunnerIds.Darner);
        if (darnerTarget != null && !DarnerNativeExeExists())
        {
            if (LocBox.Show(
                    "Darner v2026.12.26.01+ loads VISE from its native\\ folder, which has not been created yet.\n\n" +
                    "Start Darner once first so native\\darner.exe is created, then install VISE again.\n\n" +
                    "Continue installing into the root Darner folder anyway (older builds only)?",
                    "Vise Mod - Darner", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            {
                chosen.Remove(darnerTarget);
                if (chosen.Count == 0 && !includeCoroq) return;
            }
        }

        // Suspect Native spawns native\native\suspect-native.exe. Warn if it hasn't been generated yet.
        var suspectNativeTarget = chosen.FirstOrDefault(t => t.DisplayName == "Suspect Native");
        if (suspectNativeTarget != null && !SuspectNativeInnerExeExists())
        {
            if (LocBox.Show(
                    "Suspect Native loads VISE from its native\\native\\ folder (next to suspect-native.exe), which has not been created yet.\n\n" +
                    "Start Suspect Native once first so suspect-native.exe is created, then install VISE again.\n\n" +
                    "Continue installing into the wrapper folder anyway?",
                    "Vise Mod - Suspect Native", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            {
                chosen.Remove(suspectNativeTarget);
                if (chosen.Count == 0 && !includeCoroq) return;
            }
        }

        _viseBusy = true;
        RefreshVisePanel();
        var results = new List<string>();
        var notes = new List<string>();
        try
        {
            if (chosen.Count > 0)
            {
                var script = await ViseUninstallerAsync();   // downloads the newest VISE Runner Bundle when needed
                foreach (var t in chosen)
                {
                    var dir = ViseRunnerDir(t)!;
                    var code = await ViseRunScriptAsync(script, new[] { "/install", dir }, "vise-install");
                    var actualDir = t.Runner.Id == RunnerIds.Darner ? (DarnerInstalledViseDir(dir) ?? dir) : dir;
                    var verified = code == 0 && File.Exists(Path.Combine(actualDir, "vise_core.dll"));
                    _runnerLogs.Get(t.Runner.Id).Write($"[VISE] install into {dir} (found in {actualDir}): exit {code}, verified={verified}");
                    results.Add(code == 0 && !verified
                        ? $"{t.DisplayName}: finished, but vise_core.dll was not found in {dir}"
                        : $"{t.DisplayName}: {ViseCodeText(code)}");

                    if (verified && t.Runner.Id == RunnerIds.Darner
                        && !string.Equals(actualDir, dir, StringComparison.OrdinalIgnoreCase))
                        notes.Add($"VISE's installer placed vise_core.dll in the root Darner folder ({actualDir}) instead of {dir}. Americas Launcher now detects it automatically.");

                    if (code == 0 && t.Runner.Id == RunnerIds.Lmb && LmbService.UsesNativeSetup
                        && File.Exists(Path.Combine(LmbService.BinDir, "vise_core.dll")))
                        notes.Add("LMB v0.9.0+ now loads VISE from the root folder. An older vise_core.dll was found in bin\\; remove or migrate old mods if needed.");

                    if (code == 0 && t.Runner.Id == RunnerIds.VodkaContinued
                        && _launchStore.Get(RunnerIds.VodkaContinued)?.Env.TryGetValue("LARP_NO_MODS", out var noMods) == true
                        && noMods == "1")
                        notes.Add("Vodka Continued has LARP_NO_MODS=1 set in Launch Options, which disables VISE in Native mode.");
                }
            }

            if (includeCoroq)
            {
                var tag = await InstallCoroqViseAsync();
                _runnerLogs.Get(RunnerIds.Coroq).Write($"[VISE] extracted VISE-Kelvaroq {tag} into {CoroqViseHookDir}");
                results.Add($"Coroq (VISE-Kelvaroq {tag}): extracted");
                notes.Add($"Coroq uses script-hook mode (it ignores xinput1_4.dll). Open Coroq → Mods → Add a mod... and select:\n{CoroqViseHookDll}");
            }
        }
        catch (Exception ex)
        {
            results.Add("Could not install VISE: " + ex.Message);
        }
        finally
        {
            _viseBusy = false;
            RefreshVisePanel();
        }
        var msg = string.Join(Environment.NewLine, results);
        if (notes.Count > 0) msg += Environment.NewLine + Environment.NewLine + string.Join(Environment.NewLine + Environment.NewLine, notes);
        LocBox.Show(msg, "Vise Mod", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private async void ViseDelete_Click(object sender, RoutedEventArgs e)
    {
        if (_viseBusy) return;
        var rows = ViseInstalledRows();
        var hasCoroq = CoroqViseInstalledVersion() != null;
        if (rows.Count == 0 && !hasCoroq) return;

        var options = rows.Select(r => (IsCoroq: false, Row: ((ViseTarget T, string Dir)?)r, Label: r.T.DisplayName)).ToList();
        if (hasCoroq) options.Add((true, null, "Coroq (script hook)"));
        var chosen = AskModDeleteTargets("Vise Mod",
            options.Select(o => (o, o.Label)).ToList(),
            "Settings you changed are kept.");
        if (chosen == null || chosen.Count == 0) return;

        rows = chosen.Where(c => !c.IsCoroq && c.Row.HasValue).Select(c => c.Row!.Value).ToList();
        hasCoroq = chosen.Any(c => c.IsCoroq);

        var others = rows.Select(r => (r.T.DisplayName, Others: ViseOtherMods(r.Dir))).Where(o => o.Others.Count > 0).ToList();
        if (others.Count > 0)
        {
            var warn = "Other mods in these runners use VISE and may stop working:" +
                       Environment.NewLine + string.Join(Environment.NewLine, others.Select(o => $"{o.DisplayName}: " + string.Join(", ", o.Others))) +
                       Environment.NewLine + Environment.NewLine + "Continue removing VISE?";
            if (LocBox.Show(warn, "Vise Mod", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        }

        _viseBusy = true;
        RefreshVisePanel();
        var results = new List<string>();
        try
        {
            if (rows.Count > 0)
            {
                var script = await ViseUninstallerAsync();
                foreach (var r in rows)
                {
                    var code = await ViseRunScriptAsync(script, new[] { "/uninstall", r.Dir }, "vise-uninstall");
                    _runnerLogs.Get(r.T.Runner.Id).Write($"[VISE] uninstall from {r.Dir}: exit {code}");
                    results.Add($"{r.T.DisplayName}: " + (code == 0 || code == 4 ? "removed" : ViseCodeText(code)));
                }
            }
            if (hasCoroq)
            {
                Directory.Delete(CoroqViseHookDir, recursive: true);
                _runnerLogs.Get(RunnerIds.Coroq).Write($"[VISE] removed {CoroqViseHookDir}");
                results.Add("Coroq (script hook): removed");
            }
        }
        catch (Exception ex)
        {
            results.Add("Could not remove VISE: " + ex.Message);
        }
        finally
        {
            _viseBusy = false;
            RefreshVisePanel();
        }
        LocBox.Show(string.Join(Environment.NewLine, results), "Vise Mod", MessageBoxButton.OK, MessageBoxImage.Information);
    }
}

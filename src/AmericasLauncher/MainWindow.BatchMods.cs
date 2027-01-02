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
/// Shared data-driven installer/updater/uninstaller for the 9 batch-added mods:
/// 7 VISE plugins/scripts (VIronMan, Show Me The Logos, No Honor in Game, Open All Interiors,
/// Taxi Leonida, BetterSettings VI, Realistic Trunks) and 2 standalone DLL mods
/// (Protagonist Swap, DriveHUD).
/// </summary>
public partial class MainWindow
{
    private enum BatchModKind { ViseAsi, ViseLuau, ViseZip, ViseNestedZip, DllFile, DllZip }

    private sealed record BatchModSpec(
        string Key,
        string Title,
        string Repo,
        BatchModKind Kind,
        string TargetFile,
        Func<string, bool> AssetMatch,
        string? ForgejoHost = null,
        bool PreferAnyRelease = false)
    {
        public string RepoUrl => ForgejoHost != null ? $"https://{ForgejoHost}/{Repo}" : $"https://github.com/{Repo}";
        public string LatestApi => ForgejoHost != null ? $"https://{ForgejoHost}/api/v1/repos/{Repo}/releases/latest" : $"https://api.github.com/repos/{Repo}/releases/latest";
        public string ReleasesApi => ForgejoHost != null ? $"https://{ForgejoHost}/api/v1/repos/{Repo}/releases?limit=10" : $"https://api.github.com/repos/{Repo}/releases?per_page=10";
    }

    private readonly Dictionary<string, string?> _batchLatestTag = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string?> _batchLatestUrl = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string?> _batchLatestName = new(StringComparer.Ordinal);
    private readonly HashSet<string> _batchBusy = new(StringComparer.Ordinal);

    private static readonly BatchModSpec[] BatchMods =
    [
        new("vironman", "VIronMan", "ApolloVulpez/VIronMan", BatchModKind.ViseZip, "VIronMan.asi",
            n => n.StartsWith("VIronMan-", StringComparison.OrdinalIgnoreCase) && n.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)),
        new("protagonistswap", "Protagonist Swap", "Sweet-Victory/protagonist-swap-mod", BatchModKind.DllFile, "protagonist-swap.dll",
            n => n.Equals("protagonist-swap.dll", StringComparison.OrdinalIgnoreCase)),
        new("showmethelogos", "Show Me The Logos", "rubidadium/show-me-the-logos", BatchModKind.ViseAsi, "show-me-the-logos.asi",
            n => n.Equals("show-me-the-logos.asi", StringComparison.OrdinalIgnoreCase)),
        new("drivehud", "DriveHUD", "evaildev/DriveHUD", BatchModKind.DllZip, "drivehud.dll",
            n => n.Contains("drivehud", StringComparison.OrdinalIgnoreCase) && n.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)),
        new("nohonor", "No Honor in Game", "noburuboer/gta6-no-honor", BatchModKind.ViseZip, "no_honor",
            n => n.StartsWith("NoHonor-", StringComparison.OrdinalIgnoreCase) && n.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && !n.Contains("EasySetup", StringComparison.OrdinalIgnoreCase)),
        new("openallinteriors", "Open All Interiors", "AvixWinner/open-all-interiors", BatchModKind.ViseZip, "open_all_interiors",
            n => n.StartsWith("open-all-interiors", StringComparison.OrdinalIgnoreCase) && n.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)),
        new("taxileonida", "Taxi Leonida", "v3ry/taxi-leonida", BatchModKind.ViseZip, "taxi_leonida",
            n => n.StartsWith("Taxi-Leonida-", StringComparison.OrdinalIgnoreCase) && n.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)),
        new("bettersettingsvi", "BetterSettings VI", "Nagatito/bsvi", BatchModKind.ViseAsi, "BetterSettings.asi",
            n => n.Equals("BetterSettings.asi", StringComparison.OrdinalIgnoreCase)),
        new("realistictrunks", "Realistic Trunks", "Tokochev23/realistic-trunks", BatchModKind.ViseAsi, "RealisticTrunks.asi",
            n => n.Equals("RealisticTrunks.asi", StringComparison.OrdinalIgnoreCase)),
        new("rydeme", "RydeME Partner", "diskondire/RydeME-Partner", BatchModKind.ViseZip, "rdyeme_partner.luau",
            n => n.StartsWith("RydeMe", StringComparison.OrdinalIgnoreCase) && n.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)),
        new("animalrescue", "Animal Rescue VI", "gtracerr/Animal-Rescue-VI", BatchModKind.ViseLuau, "animal_clinic.luau",
            n => n.Equals("animal_clinic.luau", StringComparison.OrdinalIgnoreCase), ForgejoHost: "git.gtahub.st"),
        new("mtvi", "MTVI (Wheel Mod)", "MART1NVNNNN/MTVI", BatchModKind.ViseZip, "MTVI.asi",
            n => n.StartsWith("MTVI", StringComparison.OrdinalIgnoreCase) && n.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)),
        new("opencarry", "Open Carry", "inerthel-agi/open-carry", BatchModKind.ViseAsi, "open_carry.asi",
            n => n.Equals("open_carry.asi", StringComparison.OrdinalIgnoreCase)),
        new("overkillvi", "Overkill VI", "WinterMeat/OverkillVI", BatchModKind.ViseZip, "overkill.asi",
            n => n.StartsWith("OverkillVI", StringComparison.OrdinalIgnoreCase) && n.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)),
        new("eatme", "EatMe", "Vausito/eatme", BatchModKind.ViseZip, "eatme_screen.asi",
            n => n.StartsWith("EatMe", StringComparison.OrdinalIgnoreCase) && n.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)),
        new("bettervehiclecam", "Better Vehicle Cam", "dtrack2/better-vehicle-cam", BatchModKind.ViseZip, "BetterVehicleCam.asi",
            n => n.StartsWith("BetterVehicleCam", StringComparison.OrdinalIgnoreCase) && n.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)),
        new("betterexhaustflames", "Better Exhaust Flames", "dtrack2/better-exhaust-flames", BatchModKind.ViseZip, "BetterExhaustFlames.asi",
            n => n.StartsWith("BetterExhaustFlames", StringComparison.OrdinalIgnoreCase) && n.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)),
        new("motorsportmod", "Motorsport Mod", "voidlab5/motorsport_mod", BatchModKind.ViseZip, "larp-motorsport.asi",
            n => n.StartsWith("motorsport-mod", StringComparison.OrdinalIgnoreCase) && n.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)),
        new("norelationship", "No Relationship", "noburuboer/gta6-no-relationship", BatchModKind.ViseZip, "no_relationship.luau",
            n => n.StartsWith("NoRelationship-", StringComparison.OrdinalIgnoreCase) && n.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && !n.Contains("EasySetup", StringComparison.OrdinalIgnoreCase)),
        new("disablecriminalprofile", "Disable Criminal Profile", "Aciseus/Disable-Criminal-Profile", BatchModKind.ViseNestedZip, "DisableCriminalProfile.asi",
            n => n.Contains("Disable", StringComparison.OrdinalIgnoreCase) && n.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)),
        new("autoloot", "Auto Loot", "AllTooSloppy/auto-loot", BatchModKind.ViseZip, "AutoLoot.asi",
            n => n.StartsWith("AutoLoot", StringComparison.OrdinalIgnoreCase) && n.EndsWith(".zip", StringComparison.OrdinalIgnoreCase), ForgejoHost: "git.gtahub.st"),
        new("superhuman", "Superhuman", "pbweb-studio/superhuman-mod", BatchModKind.ViseZip, "control_powers",
            n => n.StartsWith("Superhuman-", StringComparison.OrdinalIgnoreCase) && n.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)),
        new("vicegarage", "ViceGarage", "vicegarage/vicegarage", BatchModKind.ViseZip, "ViceGarage.asi",
            n => n.StartsWith("ViceGarage-", StringComparison.OrdinalIgnoreCase) && n.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && !n.Contains("Suite", StringComparison.OrdinalIgnoreCase)),
        new("diamondcasino", "Diamond Casino", "itzdaimy/DiamondCasino", BatchModKind.ViseAsi, "DiamondCasino.asi",
            n => n.Equals("DiamondCasino.asi", StringComparison.OrdinalIgnoreCase)),
        new("villainfpv", "Villain-FPV", "Villain-GH/Villain-FPV", BatchModKind.DllFile, "villain_fpv.dll",
            n => n.Equals("villain_fpv.dll", StringComparison.OrdinalIgnoreCase)),
    ];

    private static BatchModSpec GetBatchMod(string key) =>
        BatchMods.First(m => m.Key == key);

    private static string BatchManifestPath(string modKey, string runnerKey) => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AmericasLauncher", "mod-manifests", $"{modKey}-{runnerKey}.json");

    private static List<string> LoadBatchManifest(string modKey, string runnerKey)
    {
        try
        {
            var p = BatchManifestPath(modKey, runnerKey);
            if (File.Exists(p))
                return JsonSerializer.Deserialize<List<string>>(File.ReadAllText(p)) ?? [];
        }
        catch { }
        return [];
    }

    private static void SaveBatchManifest(string modKey, string runnerKey, IEnumerable<string> files)
    {
        var p = BatchManifestPath(modKey, runnerKey);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, JsonSerializer.Serialize(files.Distinct(StringComparer.OrdinalIgnoreCase).ToList()));
    }

    private static void DeleteBatchManifestFiles(string modKey, string runnerKey)
    {
        foreach (var f in LoadBatchManifest(modKey, runnerKey))
        {
            try { if (File.Exists(f)) File.Delete(f); } catch { }
        }
        try
        {
            var p = BatchManifestPath(modKey, runnerKey);
            if (File.Exists(p)) File.Delete(p);
        }
        catch { }
    }

    private Dictionary<string, string> BatchRecord(BatchModSpec spec)
    {
        if (spec.Key == "protagonistswap") return _config.ProtagonistSwapInstalled;
        if (spec.Key == "drivehud") return _config.DriveHudInstalled;
        if (!_config.ViseBatchInstalled.TryGetValue(spec.Key, out var map))
        {
            map = new Dictionary<string, string>(StringComparer.Ordinal);
            _config.ViseBatchInstalled[spec.Key] = map;
        }
        return map;
    }

    private (TextBlock? Status, TextBlock? Log, Button? Install, Button? Check, Button? Delete) BatchControls(string key) => key switch
    {
        "vironman" => (VIronManStatusText, VIronManLogText, VIronManInstallButton, VIronManCheckButton, VIronManDeleteButton),
        "protagonistswap" => (ProtagonistSwapStatusText, ProtagonistSwapLogText, ProtagonistSwapInstallButton, ProtagonistSwapCheckButton, ProtagonistSwapDeleteButton),
        "showmethelogos" => (ShowMeTheLogosStatusText, ShowMeTheLogosLogText, ShowMeTheLogosInstallButton, ShowMeTheLogosCheckButton, ShowMeTheLogosDeleteButton),
        "drivehud" => (DriveHudStatusText, DriveHudLogText, DriveHudInstallButton, DriveHudCheckButton, DriveHudDeleteButton),
        "nohonor" => (NoHonorStatusText, NoHonorLogText, NoHonorInstallButton, NoHonorCheckButton, NoHonorDeleteButton),
        "openallinteriors" => (OpenAllInteriorsStatusText, OpenAllInteriorsLogText, OpenAllInteriorsInstallButton, OpenAllInteriorsCheckButton, OpenAllInteriorsDeleteButton),
        "taxileonida" => (TaxiLeonidaStatusText, TaxiLeonidaLogText, TaxiLeonidaInstallButton, TaxiLeonidaCheckButton, TaxiLeonidaDeleteButton),
        "bettersettingsvi" => (BetterSettingsViStatusText, BetterSettingsViLogText, BetterSettingsViInstallButton, BetterSettingsViCheckButton, BetterSettingsViDeleteButton),
        "realistictrunks" => (RealisticTrunksStatusText, RealisticTrunksLogText, RealisticTrunksInstallButton, RealisticTrunksCheckButton, RealisticTrunksDeleteButton),
        "rydeme" => (RydeMeStatusText, RydeMeLogText, RydeMeInstallButton, RydeMeCheckButton, RydeMeDeleteButton),
        "animalrescue" => (AnimalRescueStatusText, AnimalRescueLogText, AnimalRescueInstallButton, AnimalRescueCheckButton, AnimalRescueDeleteButton),
        "mtvi" => (MtviStatusText, MtviLogText, MtviInstallButton, MtviCheckButton, MtviDeleteButton),
        "opencarry" => (OpenCarryStatusText, OpenCarryLogText, OpenCarryInstallButton, OpenCarryCheckButton, OpenCarryDeleteButton),
        "overkillvi" => (OverkillViStatusText, OverkillViLogText, OverkillViInstallButton, OverkillViCheckButton, OverkillViDeleteButton),
        "eatme" => (EatMeStatusText, EatMeLogText, EatMeInstallButton, EatMeCheckButton, EatMeDeleteButton),
        "bettervehiclecam" => (BetterVehicleCamStatusText, BetterVehicleCamLogText, BetterVehicleCamInstallButton, BetterVehicleCamCheckButton, BetterVehicleCamDeleteButton),
        "betterexhaustflames" => (BetterExhaustFlamesStatusText, BetterExhaustFlamesLogText, BetterExhaustFlamesInstallButton, BetterExhaustFlamesCheckButton, BetterExhaustFlamesDeleteButton),
        "motorsportmod" => (MotorsportModStatusText, MotorsportModLogText, MotorsportModInstallButton, MotorsportModCheckButton, MotorsportModDeleteButton),
        "norelationship" => (NoRelationshipStatusText, NoRelationshipLogText, NoRelationshipInstallButton, NoRelationshipCheckButton, NoRelationshipDeleteButton),
        "disablecriminalprofile" => (DisableCriminalProfileStatusText, DisableCriminalProfileLogText, DisableCriminalProfileInstallButton, DisableCriminalProfileCheckButton, DisableCriminalProfileDeleteButton),
        "autoloot" => (AutoLootStatusText, AutoLootLogText, AutoLootInstallButton, AutoLootCheckButton, AutoLootDeleteButton),
        "superhuman" => (SuperhumanStatusText, SuperhumanLogText, SuperhumanInstallButton, SuperhumanCheckButton, SuperhumanDeleteButton),
        "vicegarage" => (ViceGarageStatusText, ViceGarageLogText, ViceGarageInstallButton, ViceGarageCheckButton, ViceGarageDeleteButton),
        "diamondcasino" => (DiamondCasinoStatusText, DiamondCasinoLogText, DiamondCasinoInstallButton, DiamondCasinoCheckButton, DiamondCasinoDeleteButton),
        "villainfpv" => (VillainFpvStatusText, VillainFpvLogText, VillainFpvInstallButton, VillainFpvCheckButton, VillainFpvDeleteButton),
        _ => (null, null, null, null, null),
    };

    private bool IsViseBatchMod(BatchModSpec spec) => spec.Kind is BatchModKind.ViseAsi or BatchModKind.ViseLuau or BatchModKind.ViseZip or BatchModKind.ViseNestedZip;

    private static string BatchViseTargetKey(ViseTarget t) => t.Label switch
    {
        null => t.Runner.Id,
        var l => $"{t.Runner.Id}-{l.ToLowerInvariant().Replace(" ", "-").Replace("(", "").Replace(")", "")}",
    };

    /// <summary>
    /// All VISE-ready plugin targets including WingVIn's built-in VISE, with unique keys
    /// so Suspect Classic / Suspect Native and Bogdy AMD / Bogdy NVIDIA never collide.
    /// </summary>
    private List<(string Key, string Name, string Dir)> BatchViseTargets()
    {
        var list = ViseInstalledRows()
            .Select(r => (BatchViseTargetKey(r.T), r.T.DisplayName, r.Dir))
            .ToList();

        var wingDir = WingVInService.IsInstalled && !string.IsNullOrWhiteSpace(WingVInService.ExePath)
            ? Path.GetDirectoryName(WingVInService.ExePath)
            : null;
        if (!string.IsNullOrWhiteSpace(wingDir) && Directory.Exists(wingDir))
            list.Add((RunnerIds.WingVIn, "WingVIn (Built-in)", wingDir));

        return list;
    }

    private List<(string Id, string Name, string Dir)> BatchInstalledEntries(BatchModSpec spec)
    {
        var rec = BatchRecord(spec);
        var list = new List<(string, string, string)>();
        if (IsViseBatchMod(spec))
        {
            foreach (var (key, name, dir) in BatchViseTargets())
            {
                var hasFile = spec.Kind switch
                {
                    BatchModKind.ViseAsi or BatchModKind.ViseNestedZip => File.Exists(Path.Combine(dir, "plugins", spec.TargetFile)),
                    BatchModKind.ViseLuau => File.Exists(Path.Combine(dir, "scripts", spec.TargetFile)),
                    _ => LoadBatchManifest(spec.Key, key).Any(File.Exists),
                };
                if (hasFile || rec.ContainsKey(key))
                    list.Add((key, name, dir));
            }
        }
        else
        {
            foreach (var id in CarSutraRunnerIds)
            {
                var modsDir = WorldSmithModsFolder(id);
                if (string.IsNullOrWhiteSpace(modsDir)) continue;
                var hasFile = File.Exists(Path.Combine(modsDir, spec.TargetFile))
                              || LoadBatchManifest(spec.Key, id).Any(File.Exists);
                if (hasFile || rec.ContainsKey(id))
                    list.Add((id, WorldSmithRunnerName(id), modsDir));
            }
        }
        return list;
    }

    private void RefreshBatchMods()
    {
        foreach (var spec in BatchMods)
            RefreshBatchMod(spec);
    }

    private void RefreshBatchMod(BatchModSpec spec)
    {
        var (status, log, install, check, delete) = BatchControls(spec.Key);
        if (status == null || install == null || check == null || delete == null) return;

        var busy = _batchBusy.Contains(spec.Key);
        var installed = BatchInstalledEntries(spec);
        var rec = BatchRecord(spec);
        var latest = _batchLatestTag.GetValueOrDefault(spec.Key);
        var hasUpdate = latest != null && installed.Any(i => !rec.TryGetValue(i.Id, out var t) || !SameTag(t, latest));

        install.IsEnabled = !busy;
        check.IsEnabled = !busy;
        delete.IsEnabled = !busy && installed.Count > 0;

        status.Text = installed.Count == 0
            ? "Not installed for any runner."
            : "Installed for: " + string.Join(", ", installed.Select(i =>
                rec.TryGetValue(i.Id, out var t) && !string.IsNullOrWhiteSpace(t) ? $"{i.Name} ({t})" : i.Name));

        if (log != null && !busy && latest != null)
        {
            log.Text = hasUpdate ? $"Update available: {latest}"
                : installed.Count == 0 ? $"Latest version: {latest}"
                : $"Up to date ({latest}).";
        }
    }

    private async Task<bool> ResolveBatchLatestAsync(BatchModSpec spec)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, spec.LatestApi);
        req.Headers.UserAgent.ParseAdd("AmericasLauncher");
        using var resp = await VodkaSource.Http.SendAsync(req);
        JsonElement root;
        using var doc = resp.IsSuccessStatusCode ? JsonDocument.Parse(await resp.Content.ReadAsStringAsync()) : null;
        if (doc != null)
        {
            root = doc.RootElement;
        }
        else
        {
            using var req2 = new HttpRequestMessage(HttpMethod.Get, spec.ReleasesApi);
            req2.Headers.UserAgent.ParseAdd("AmericasLauncher");
            using var resp2 = await VodkaSource.Http.SendAsync(req2);
            if (!resp2.IsSuccessStatusCode) return false;
            using var doc2 = JsonDocument.Parse(await resp2.Content.ReadAsStringAsync());
            if (doc2.RootElement.ValueKind != JsonValueKind.Array || doc2.RootElement.GetArrayLength() == 0) return false;
            root = doc2.RootElement[0];
            _batchLatestTag[spec.Key] = JsonText(root, "tag_name");
            if (root.TryGetProperty("assets", out var a2) && a2.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in a2.EnumerateArray())
                {
                    var n = JsonText(item, "name");
                    if (spec.AssetMatch(n))
                    {
                        _batchLatestName[spec.Key] = n;
                        _batchLatestUrl[spec.Key] = JsonText(item, "browser_download_url");
                        return true;
                    }
                }
            }
            return false;
        }

        _batchLatestTag[spec.Key] = JsonText(root, "tag_name");
        if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (var a in assets.EnumerateArray())
            {
                var name = JsonText(a, "name");
                if (spec.AssetMatch(name))
                {
                    _batchLatestName[spec.Key] = name;
                    _batchLatestUrl[spec.Key] = JsonText(a, "browser_download_url");
                    return true;
                }
            }
        }
        return false;
    }

    private async Task CheckBatchModAsync(string key)
    {
        var spec = GetBatchMod(key);
        if (!_batchBusy.Add(key)) return;
        var (_, log, _, _, _) = BatchControls(key);
        RefreshBatchMod(spec);
        if (log != null) log.Text = "Checking GitHub for the latest release...";
        try
        {
            if (await ResolveBatchLatestAsync(spec))
            {
                if (log != null) log.Text = $"Latest release: {_batchLatestTag[key]}";
            }
            else if (log != null)
            {
                log.Text = "Could not find a matching release asset on GitHub.";
            }
        }
        catch (Exception ex) { if (log != null) log.Text = "Check failed: " + ex.Message; }
        finally { _batchBusy.Remove(key); RefreshBatchMod(spec); }
    }

    private async Task InstallBatchModAsync(string key)
    {
        var spec = GetBatchMod(key);
        if (!_batchBusy.Add(key)) return;
        var (_, log, _, _, _) = BatchControls(key);
        try
        {
            List<(string Id, string Name, string Dir)> targets;
            if (IsViseBatchMod(spec))
            {
                targets = BatchViseTargets();
                if (targets.Count == 0)
                {
                    LocBox.Show(
                        $"{spec.Title} is a VISE mod, and VISE is not installed in any runner. Install VISE first from the VISE card on the Mods page.",
                        spec.Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
            }
            else
            {
                targets = CarSutraRunnerIds
                    .Select(id => (Id: id, Name: WorldSmithRunnerName(id), Dir: WorldSmithModsFolder(id)))
                    .Where(r => !string.IsNullOrWhiteSpace(r.Dir) && Directory.Exists(Path.GetDirectoryName(r.Dir)!))
                    .ToList();
                if (targets.Count == 0)
                {
                    LocBox.Show("Install a supported runner first.", spec.Title, MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }
            }

            var rec = BatchRecord(spec);
            var boxes = targets.Select(t => new CheckBox
            {
                Content = t.Name,
                IsChecked = rec.ContainsKey(t.Id),
                Tag = t,
                Margin = new Thickness(0, 0, 0, 8),
                FontSize = 13,
                Foreground = ThemeBrushes.Get("Text.Primary"),
            }).ToList();

            var heading = IsViseBatchMod(spec)
                ? $"Choose the VISE-enabled runners to install {spec.Title} into:"
                : $"Choose the runners to install {spec.Title} into:";
            var ok = new Button { Content = "Install", Style = (Style)FindResource("PatriotBlueButton"), Padding = new Thickness(18, 8, 18, 8), IsDefault = true };
            var cancel = new Button { Content = "Cancel", Style = (Style)FindResource("SecondaryButton"), Padding = new Thickness(18, 8, 18, 8), IsCancel = true };
            var win = NewDialog(spec.Title, 460, 210 + boxes.Count * 32);
            var picked = false;
            ok.Click += (_, _) => { picked = true; win.Close(); };
            var body = new StackPanel { Margin = new Thickness(22) };
            body.Children.Add(new TextBlock { Text = heading, FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = ThemeBrushes.Get("Text.Heading"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) });
            foreach (var b in boxes) body.Children.Add(b);
            body.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0), Children = { cancel, new Border { Width = 8 }, ok } });
            win.Content = body;
            win.ShowDialog();
            if (!picked) return;

            var chosen = boxes.Where(b => b.IsChecked == true).Select(b => ((string Id, string Name, string Dir))b.Tag!).ToList();
            if (chosen.Count == 0) return;

            RefreshBatchMod(spec);
            if (log != null) log.Text = "Fetching latest release...";
            if (!_batchLatestUrl.TryGetValue(spec.Key, out var url) || string.IsNullOrWhiteSpace(url))
            {
                if (!await ResolveBatchLatestAsync(spec))
                {
                    if (log != null) log.Text = "Could not find a matching release asset on GitHub.";
                    return;
                }
                url = _batchLatestUrl[spec.Key]!;
            }
            var tag = _batchLatestTag.GetValueOrDefault(spec.Key) ?? "";
            var assetName = _batchLatestName.GetValueOrDefault(spec.Key) ?? spec.TargetFile;

            var tmpDir = Path.Combine(Path.GetTempPath(), "AmericasLauncher-BatchMods", spec.Key);
            Directory.CreateDirectory(tmpDir);
            var tmpFile = Path.Combine(tmpDir, assetName);

            using (var resp = await VodkaSource.Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead))
            {
                resp.EnsureSuccessStatusCode();
                var total = resp.Content.Headers.ContentLength ?? 0;
                long read = 0;
                await using var src = await resp.Content.ReadAsStreamAsync();
                await using var fs = File.Create(tmpFile);
                var buf = new byte[128 * 1024];
                int n;
                while ((n = await src.ReadAsync(buf)) > 0)
                {
                    await fs.WriteAsync(buf.AsMemory(0, n));
                    read += n;
                    if (log != null && (read % (1024 * 1024) < n || read == total))
                    {
                        var mb = read / (1024.0 * 1024.0);
                        log.Text = total > 0
                            ? $"Downloading {assetName}: {mb:0.0} / {total / (1024.0 * 1024.0):0.0} MB ({read * 100.0 / total:0}%)"
                            : $"Downloading {assetName}: {mb:0.0} MB...";
                    }
                }
            }

            foreach (var target in chosen)
            {
                if (log != null) log.Text = $"Installing for {target.Name}...";
                DeleteBatchManifestFiles(spec.Key, target.Id);
                var written = new List<string>();

                if (spec.Kind == BatchModKind.ViseAsi)
                {
                    var dest = Path.Combine(target.Dir, "plugins", spec.TargetFile);
                    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                    File.Copy(tmpFile, dest, overwrite: true);
                    written.Add(dest);
                }
                else if (spec.Kind == BatchModKind.ViseLuau)
                {
                    var dest = Path.Combine(target.Dir, "scripts", spec.TargetFile);
                    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                    File.Copy(tmpFile, dest, overwrite: true);
                    written.Add(dest);
                }
                else if (spec.Kind == BatchModKind.DllFile)
                {
                    var dest = Path.Combine(target.Dir, spec.TargetFile);
                    Directory.CreateDirectory(target.Dir);
                    File.Copy(tmpFile, dest, overwrite: true);
                    written.Add(dest);
                }
                else if (spec.Kind == BatchModKind.ViseZip)
                {
                    ExtractViseZip(tmpFile, target.Dir, written);
                }
                else if (spec.Kind == BatchModKind.ViseNestedZip)
                {
                    var innerZip = Path.Combine(tmpDir, "inner-" + Guid.NewGuid().ToString("N") + ".zip");
                    try
                    {
                        using (var outer = ZipFile.OpenRead(tmpFile))
                        {
                            var z = outer.Entries.FirstOrDefault(en => en.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));
                            if (z == null) throw new InvalidDataException("Outer zip has no inner zip.");
                            z.ExtractToFile(innerZip, overwrite: true);
                        }
                        ExtractViseZip(innerZip, target.Dir, written);
                    }
                    finally
                    {
                        try { if (File.Exists(innerZip)) File.Delete(innerZip); } catch { }
                    }
                }
                else if (spec.Kind == BatchModKind.DllZip)
                {
                    ExtractDllZip(tmpFile, target.Dir, spec.TargetFile, written);
                }

                SaveBatchManifest(spec.Key, target.Id, written);
                rec[target.Id] = tag;
            }

            _configService.Save(_config);
            try { File.Delete(tmpFile); } catch { }
            if (log != null) log.Text = $"Installed {tag} for {string.Join(", ", chosen.Select(c => c.Name))}.";
        }
        catch (Exception ex)
        {
            if (log != null) log.Text = "Install failed: " + ex.Message;
            LocBox.Show($"Could not install {spec.Title}:\n\n{ex.Message}", spec.Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _batchBusy.Remove(key);
            RefreshBatchMod(spec);
        }
    }

    private static void ExtractViseZip(string zipPath, string viseDir, List<string> written)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        foreach (var entry in zip.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name)) continue;
            var norm = entry.FullName.Replace('\\', '/').TrimStart('/');
            var parts = norm.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) continue;
            if (parts.Any(p => p.Equals("Linux", StringComparison.OrdinalIgnoreCase)
                            || p.Equals("docs", StringComparison.OrdinalIgnoreCase)
                            || p.Equals("src", StringComparison.OrdinalIgnoreCase)))
                continue;

            // Find plugins/ or scripts/ root segment if wrapped in a version folder.
            var idx = Array.FindIndex(parts, p =>
                p.Equals("plugins", StringComparison.OrdinalIgnoreCase)
                || p.Equals("scripts", StringComparison.OrdinalIgnoreCase)
                || p.Equals("packages", StringComparison.OrdinalIgnoreCase)
                || p.Equals("mods", StringComparison.OrdinalIgnoreCase));
            var filesIdx = Array.FindIndex(parts, p => p.Equals("files", StringComparison.OrdinalIgnoreCase));

            string relPath;
            if (idx >= 0)
                relPath = Path.Combine(parts[idx..]);
            else if (filesIdx >= 0 && filesIdx + 1 < parts.Length)
                relPath = Path.Combine(new[] { "plugins" }.Concat(parts[(filesIdx + 1)..]).ToArray());
            else if (entry.Name.EndsWith(".asi", StringComparison.OrdinalIgnoreCase)
                     || entry.Name.EndsWith(".ini", StringComparison.OrdinalIgnoreCase))
                relPath = Path.Combine("plugins", entry.Name);
            else if (entry.Name.EndsWith(".luau", StringComparison.OrdinalIgnoreCase)
                     || entry.Name.EndsWith(".lua", StringComparison.OrdinalIgnoreCase)
                     || entry.Name.EndsWith(".py", StringComparison.OrdinalIgnoreCase)
                     || entry.Name.EndsWith(".js", StringComparison.OrdinalIgnoreCase))
                relPath = Path.Combine("scripts", entry.Name);
            else
                continue;

            var dest = Path.GetFullPath(Path.Combine(viseDir, relPath));
            if (!dest.StartsWith(Path.GetFullPath(viseDir), StringComparison.OrdinalIgnoreCase)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            entry.ExtractToFile(dest, overwrite: true);
            written.Add(dest);
        }
    }

    private static void ExtractDllZip(string zipPath, string modsDir, string targetDll, List<string> written)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        Directory.CreateDirectory(modsDir);
        foreach (var entry in zip.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name)) continue;
            if (entry.Name.Equals(targetDll, StringComparison.OrdinalIgnoreCase)
                || entry.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
                || entry.Name.EndsWith(".ini", StringComparison.OrdinalIgnoreCase)
                || entry.Name.EndsWith(".toml", StringComparison.OrdinalIgnoreCase))
            {
                var dest = Path.Combine(modsDir, entry.Name);
                entry.ExtractToFile(dest, overwrite: true);
                written.Add(dest);
            }
        }
    }

    private List<T>? AskModDeleteTargets<T>(string title, IReadOnlyList<(T Item, string Label)> rows, string? note = null)
    {
        if (rows.Count == 0) return null;
        if (rows.Count == 1)
        {
            return LocBox.Show(
                $"Remove {title} from {rows[0].Label}?" + (string.IsNullOrWhiteSpace(note) ? "" : $"\n\n{note}"),
                title, MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes
                ? [rows[0].Item]
                : null;
        }

        var boxes = rows.Select(r => (r.Item, Box: new CheckBox
        {
            Content = r.Label,
            IsChecked = true,
            Margin = new Thickness(0, 0, 0, 8),
            FontSize = 13,
            Foreground = ThemeBrushes.Get("Text.Primary"),
        })).ToList();

        var ok = new Button { Content = "Remove", Style = (Style)FindResource("DangerButton"), Padding = new Thickness(18, 8, 18, 8), IsDefault = true };
        var cancel = new Button { Content = "Cancel", Style = (Style)FindResource("SecondaryButton"), Padding = new Thickness(18, 8, 18, 8), IsCancel = true };
        var win = NewDialog($"Remove {title}", 460, 220 + boxes.Count * 34);
        var picked = false;
        ok.Click += (_, _) =>
        {
            if (boxes.All(b => b.Box.IsChecked != true))
            {
                LocBox.Show(win, "Choose at least one runner.", title, MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            picked = true;
            win.Close();
        };
        var body = new List<UIElement> { Txt($"Choose which runner(s) to remove {title} from:", 13.5, "Text.Heading") };
        if (!string.IsNullOrWhiteSpace(note))
            body.Add(new TextBlock { Text = note, FontSize = 11.5, Foreground = ThemeBrushes.Get("Text.Secondary"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) });
        body.AddRange(boxes.Select(b => (UIElement)b.Box));
        win.Content = DialogLayout(body, ok, cancel);
        win.ShowDialog();
        return picked ? boxes.Where(b => b.Box.IsChecked == true).Select(b => b.Item).ToList() : null;
    }

    private void DeleteBatchMod(string key)
    {
        var spec = GetBatchMod(key);
        var installed = BatchInstalledEntries(spec);
        if (installed.Count == 0) return;

        var chosen = AskModDeleteTargets(spec.Title, installed.Select(i => (i, i.Name)).ToList());
        if (chosen == null || chosen.Count == 0) return;

        var rec = BatchRecord(spec);
        foreach (var entry in chosen)
        {
            DeleteBatchManifestFiles(spec.Key, entry.Id);
            if (spec.Kind is BatchModKind.ViseAsi or BatchModKind.ViseNestedZip)
            {
                var p = Path.Combine(entry.Dir, "plugins", spec.TargetFile);
                try { if (File.Exists(p)) File.Delete(p); } catch { }
            }
            else if (spec.Kind == BatchModKind.ViseLuau)
            {
                var p = Path.Combine(entry.Dir, "scripts", spec.TargetFile);
                try { if (File.Exists(p)) File.Delete(p); } catch { }
            }
            else if (spec.Kind == BatchModKind.DllFile)
            {
                var p = Path.Combine(entry.Dir, spec.TargetFile);
                try { if (File.Exists(p)) File.Delete(p); } catch { }
            }
            rec.Remove(entry.Id);
        }
        _configService.Save(_config);
        RefreshBatchMod(spec);
    }

    // Event handlers for XAML buttons
    private async void VIronManInstall_Click(object sender, RoutedEventArgs e) => await InstallBatchModAsync("vironman");
    private async void VIronManCheck_Click(object sender, RoutedEventArgs e) => await CheckBatchModAsync("vironman");
    private void VIronManDelete_Click(object sender, RoutedEventArgs e) => DeleteBatchMod("vironman");
    private void VIronManGitHub_Click(object sender, RoutedEventArgs e) => ExternalLink.Open(GetBatchMod("vironman").RepoUrl);

    private async void ProtagonistSwapInstall_Click(object sender, RoutedEventArgs e) => await InstallBatchModAsync("protagonistswap");
    private async void ProtagonistSwapCheck_Click(object sender, RoutedEventArgs e) => await CheckBatchModAsync("protagonistswap");
    private void ProtagonistSwapDelete_Click(object sender, RoutedEventArgs e) => DeleteBatchMod("protagonistswap");
    private void ProtagonistSwapGitHub_Click(object sender, RoutedEventArgs e) => ExternalLink.Open(GetBatchMod("protagonistswap").RepoUrl);

    private async void ShowMeTheLogosInstall_Click(object sender, RoutedEventArgs e) => await InstallBatchModAsync("showmethelogos");
    private async void ShowMeTheLogosCheck_Click(object sender, RoutedEventArgs e) => await CheckBatchModAsync("showmethelogos");
    private void ShowMeTheLogosDelete_Click(object sender, RoutedEventArgs e) => DeleteBatchMod("showmethelogos");
    private void ShowMeTheLogosGitHub_Click(object sender, RoutedEventArgs e) => ExternalLink.Open(GetBatchMod("showmethelogos").RepoUrl);

    private async void DriveHudInstall_Click(object sender, RoutedEventArgs e) => await InstallBatchModAsync("drivehud");
    private async void DriveHudCheck_Click(object sender, RoutedEventArgs e) => await CheckBatchModAsync("drivehud");
    private void DriveHudDelete_Click(object sender, RoutedEventArgs e) => DeleteBatchMod("drivehud");
    private void DriveHudGitHub_Click(object sender, RoutedEventArgs e) => ExternalLink.Open(GetBatchMod("drivehud").RepoUrl);

    private async void NoHonorInstall_Click(object sender, RoutedEventArgs e) => await InstallBatchModAsync("nohonor");
    private async void NoHonorCheck_Click(object sender, RoutedEventArgs e) => await CheckBatchModAsync("nohonor");
    private void NoHonorDelete_Click(object sender, RoutedEventArgs e) => DeleteBatchMod("nohonor");
    private void NoHonorGitHub_Click(object sender, RoutedEventArgs e) => ExternalLink.Open(GetBatchMod("nohonor").RepoUrl);

    private async void OpenAllInteriorsInstall_Click(object sender, RoutedEventArgs e) => await InstallBatchModAsync("openallinteriors");
    private async void OpenAllInteriorsCheck_Click(object sender, RoutedEventArgs e) => await CheckBatchModAsync("openallinteriors");
    private void OpenAllInteriorsDelete_Click(object sender, RoutedEventArgs e) => DeleteBatchMod("openallinteriors");
    private void OpenAllInteriorsGitHub_Click(object sender, RoutedEventArgs e) => ExternalLink.Open(GetBatchMod("openallinteriors").RepoUrl);

    private async void TaxiLeonidaInstall_Click(object sender, RoutedEventArgs e) => await InstallBatchModAsync("taxileonida");
    private async void TaxiLeonidaCheck_Click(object sender, RoutedEventArgs e) => await CheckBatchModAsync("taxileonida");
    private void TaxiLeonidaDelete_Click(object sender, RoutedEventArgs e) => DeleteBatchMod("taxileonida");
    private void TaxiLeonidaGitHub_Click(object sender, RoutedEventArgs e) => ExternalLink.Open(GetBatchMod("taxileonida").RepoUrl);

    private async void BetterSettingsViInstall_Click(object sender, RoutedEventArgs e) => await InstallBatchModAsync("bettersettingsvi");
    private async void BetterSettingsViCheck_Click(object sender, RoutedEventArgs e) => await CheckBatchModAsync("bettersettingsvi");
    private void BetterSettingsViDelete_Click(object sender, RoutedEventArgs e) => DeleteBatchMod("bettersettingsvi");
    private void BetterSettingsViGitHub_Click(object sender, RoutedEventArgs e) => ExternalLink.Open(GetBatchMod("bettersettingsvi").RepoUrl);

    private async void RealisticTrunksInstall_Click(object sender, RoutedEventArgs e) => await InstallBatchModAsync("realistictrunks");
    private async void RealisticTrunksCheck_Click(object sender, RoutedEventArgs e) => await CheckBatchModAsync("realistictrunks");
    private void RealisticTrunksDelete_Click(object sender, RoutedEventArgs e) => DeleteBatchMod("realistictrunks");
    private void RealisticTrunksGitHub_Click(object sender, RoutedEventArgs e) => ExternalLink.Open(GetBatchMod("realistictrunks").RepoUrl);

    private async void RydeMeInstall_Click(object sender, RoutedEventArgs e) => await InstallBatchModAsync("rydeme");
    private async void RydeMeCheck_Click(object sender, RoutedEventArgs e) => await CheckBatchModAsync("rydeme");
    private void RydeMeDelete_Click(object sender, RoutedEventArgs e) => DeleteBatchMod("rydeme");
    private void RydeMeGitHub_Click(object sender, RoutedEventArgs e) => ExternalLink.Open(GetBatchMod("rydeme").RepoUrl);

    private async void AnimalRescueInstall_Click(object sender, RoutedEventArgs e) => await InstallBatchModAsync("animalrescue");
    private async void AnimalRescueCheck_Click(object sender, RoutedEventArgs e) => await CheckBatchModAsync("animalrescue");
    private void AnimalRescueDelete_Click(object sender, RoutedEventArgs e) => DeleteBatchMod("animalrescue");
    private void AnimalRescueGitHub_Click(object sender, RoutedEventArgs e) => ExternalLink.Open(GetBatchMod("animalrescue").RepoUrl);

    private async void MtviInstall_Click(object sender, RoutedEventArgs e) => await InstallBatchModAsync("mtvi");
    private async void MtviCheck_Click(object sender, RoutedEventArgs e) => await CheckBatchModAsync("mtvi");
    private void MtviDelete_Click(object sender, RoutedEventArgs e) => DeleteBatchMod("mtvi");
    private void MtviGitHub_Click(object sender, RoutedEventArgs e) => ExternalLink.Open(GetBatchMod("mtvi").RepoUrl);

    private async void OpenCarryInstall_Click(object sender, RoutedEventArgs e) => await InstallBatchModAsync("opencarry");
    private async void OpenCarryCheck_Click(object sender, RoutedEventArgs e) => await CheckBatchModAsync("opencarry");
    private void OpenCarryDelete_Click(object sender, RoutedEventArgs e) => DeleteBatchMod("opencarry");
    private void OpenCarryGitHub_Click(object sender, RoutedEventArgs e) => ExternalLink.Open(GetBatchMod("opencarry").RepoUrl);

    private async void OverkillViInstall_Click(object sender, RoutedEventArgs e) => await InstallBatchModAsync("overkillvi");
    private async void OverkillViCheck_Click(object sender, RoutedEventArgs e) => await CheckBatchModAsync("overkillvi");
    private void OverkillViDelete_Click(object sender, RoutedEventArgs e) => DeleteBatchMod("overkillvi");
    private void OverkillViGitHub_Click(object sender, RoutedEventArgs e) => ExternalLink.Open(GetBatchMod("overkillvi").RepoUrl);

    private async void EatMeInstall_Click(object sender, RoutedEventArgs e) => await InstallBatchModAsync("eatme");
    private async void EatMeCheck_Click(object sender, RoutedEventArgs e) => await CheckBatchModAsync("eatme");
    private void EatMeDelete_Click(object sender, RoutedEventArgs e) => DeleteBatchMod("eatme");
    private void EatMeGitHub_Click(object sender, RoutedEventArgs e) => ExternalLink.Open(GetBatchMod("eatme").RepoUrl);

    private async void BetterVehicleCamInstall_Click(object sender, RoutedEventArgs e) => await InstallBatchModAsync("bettervehiclecam");
    private async void BetterVehicleCamCheck_Click(object sender, RoutedEventArgs e) => await CheckBatchModAsync("bettervehiclecam");
    private void BetterVehicleCamDelete_Click(object sender, RoutedEventArgs e) => DeleteBatchMod("bettervehiclecam");
    private void BetterVehicleCamGitHub_Click(object sender, RoutedEventArgs e) => ExternalLink.Open(GetBatchMod("bettervehiclecam").RepoUrl);

    private async void BetterExhaustFlamesInstall_Click(object sender, RoutedEventArgs e) => await InstallBatchModAsync("betterexhaustflames");
    private async void BetterExhaustFlamesCheck_Click(object sender, RoutedEventArgs e) => await CheckBatchModAsync("betterexhaustflames");
    private void BetterExhaustFlamesDelete_Click(object sender, RoutedEventArgs e) => DeleteBatchMod("betterexhaustflames");
    private void BetterExhaustFlamesGitHub_Click(object sender, RoutedEventArgs e) => ExternalLink.Open(GetBatchMod("betterexhaustflames").RepoUrl);

    private async void MotorsportModInstall_Click(object sender, RoutedEventArgs e) => await InstallBatchModAsync("motorsportmod");
    private async void MotorsportModCheck_Click(object sender, RoutedEventArgs e) => await CheckBatchModAsync("motorsportmod");
    private void MotorsportModDelete_Click(object sender, RoutedEventArgs e) => DeleteBatchMod("motorsportmod");
    private void MotorsportModGitHub_Click(object sender, RoutedEventArgs e) => ExternalLink.Open(GetBatchMod("motorsportmod").RepoUrl);

    private async void NoRelationshipInstall_Click(object sender, RoutedEventArgs e) => await InstallBatchModAsync("norelationship");
    private async void NoRelationshipCheck_Click(object sender, RoutedEventArgs e) => await CheckBatchModAsync("norelationship");
    private void NoRelationshipDelete_Click(object sender, RoutedEventArgs e) => DeleteBatchMod("norelationship");
    private void NoRelationshipGitHub_Click(object sender, RoutedEventArgs e) => ExternalLink.Open(GetBatchMod("norelationship").RepoUrl);

    private async void DisableCriminalProfileInstall_Click(object sender, RoutedEventArgs e) => await InstallBatchModAsync("disablecriminalprofile");
    private async void DisableCriminalProfileCheck_Click(object sender, RoutedEventArgs e) => await CheckBatchModAsync("disablecriminalprofile");
    private void DisableCriminalProfileDelete_Click(object sender, RoutedEventArgs e) => DeleteBatchMod("disablecriminalprofile");
    private void DisableCriminalProfileGitHub_Click(object sender, RoutedEventArgs e) => ExternalLink.Open(GetBatchMod("disablecriminalprofile").RepoUrl);

    private async void AutoLootInstall_Click(object sender, RoutedEventArgs e) => await InstallBatchModAsync("autoloot");
    private async void AutoLootCheck_Click(object sender, RoutedEventArgs e) => await CheckBatchModAsync("autoloot");
    private void AutoLootDelete_Click(object sender, RoutedEventArgs e) => DeleteBatchMod("autoloot");
    private void AutoLootGitHub_Click(object sender, RoutedEventArgs e) => ExternalLink.Open(GetBatchMod("autoloot").RepoUrl);

    private async void SuperhumanInstall_Click(object sender, RoutedEventArgs e) => await InstallBatchModAsync("superhuman");
    private async void SuperhumanCheck_Click(object sender, RoutedEventArgs e) => await CheckBatchModAsync("superhuman");
    private void SuperhumanDelete_Click(object sender, RoutedEventArgs e) => DeleteBatchMod("superhuman");
    private void SuperhumanGitHub_Click(object sender, RoutedEventArgs e) => ExternalLink.Open(GetBatchMod("superhuman").RepoUrl);

    private async void ViceGarageInstall_Click(object sender, RoutedEventArgs e) => await InstallBatchModAsync("vicegarage");
    private async void ViceGarageCheck_Click(object sender, RoutedEventArgs e) => await CheckBatchModAsync("vicegarage");
    private void ViceGarageDelete_Click(object sender, RoutedEventArgs e) => DeleteBatchMod("vicegarage");
    private void ViceGarageGitHub_Click(object sender, RoutedEventArgs e) => ExternalLink.Open(GetBatchMod("vicegarage").RepoUrl);

    private async void DiamondCasinoInstall_Click(object sender, RoutedEventArgs e) => await InstallBatchModAsync("diamondcasino");
    private async void DiamondCasinoCheck_Click(object sender, RoutedEventArgs e) => await CheckBatchModAsync("diamondcasino");
    private void DiamondCasinoDelete_Click(object sender, RoutedEventArgs e) => DeleteBatchMod("diamondcasino");
    private void DiamondCasinoGitHub_Click(object sender, RoutedEventArgs e) => ExternalLink.Open(GetBatchMod("diamondcasino").RepoUrl);

    private async void VillainFpvInstall_Click(object sender, RoutedEventArgs e) => await InstallBatchModAsync("villainfpv");
    private async void VillainFpvCheck_Click(object sender, RoutedEventArgs e) => await CheckBatchModAsync("villainfpv");
    private void VillainFpvDelete_Click(object sender, RoutedEventArgs e) => DeleteBatchMod("villainfpv");
    private void VillainFpvGitHub_Click(object sender, RoutedEventArgs e) => ExternalLink.Open(GetBatchMod("villainfpv").RepoUrl);
}

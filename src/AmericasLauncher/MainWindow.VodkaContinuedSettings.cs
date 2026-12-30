// SPDX-License-Identifier: GPL-2.0-only
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using AmericasLauncher.Models;
using AmericasLauncher.Services;

namespace AmericasLauncher;

/// <summary>
/// Modern WingVIn-style left-sidebar Game Settings dialog for Vodka Continued.
/// Parses every documented setting directly from data\7952987A\settings.ini (picture, controller, untested)
/// and falls back to the built-in core list if settings.ini does not exist yet.
/// </summary>
public partial class MainWindow
{
    private const string VcUltimateId = "9PN4LLBR8RCH";
    private const string VcViceCityId = "9PLVSSH8849X";

    private static readonly HashSet<string> VcDisplayUpscalingKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "display_mode", "hdr", "hdr_peak_brightness", "hdr_black_level", "hdr_brightness", "hdr_paper_white",
        "frame_rate", "frame_pacing", "upscaler", "upscaler_mode", "upscaler_sharpening", "upscaler_sharpener",
        "frame_generation", "frame_generator", "reflex", "frame_warp", "frame_warp_reach",
    };

    private (bool Ultimate, bool ViceCity) ReadVodkaContinuedDlc(RunnerProfile profile)
    {
        var raw = _launchStore.Get(profile.Id)?.Env?.GetValueOrDefault("LARP_OWNED") ?? "";
        return (raw.Contains(VcUltimateId, StringComparison.OrdinalIgnoreCase),
                raw.Contains(VcViceCityId, StringComparison.OrdinalIgnoreCase));
    }

    private string? SaveVodkaContinuedDlc(RunnerProfile profile, bool ultimate, bool viceCity)
    {
        var options = _launchStore.Get(profile.Id);
        var env = new Dictionary<string, string>(options?.Env ?? new(), StringComparer.OrdinalIgnoreCase);
        var ids = new List<string>();
        if (ultimate) ids.Add(VcUltimateId);
        if (viceCity) ids.Add(VcViceCityId);
        if (ids.Count > 0) env["LARP_OWNED"] = string.Join(",", ids);
        else env.Remove("LARP_OWNED");
        _launchStore.Set(profile.Id, new RunnerLaunchOptions { Env = env, ExtraArgs = options?.ExtraArgs ?? "" });
        return _launchStore.Save();
    }

    private void ShowVodkaContinuedGameSettings(RunnerProfile profile, string path, Action<string> log)
    {
        var parsed = IniSettingsSchema.ParseFile(path);
        var (hasUltimate, hasViceCity) = ReadVodkaContinuedDlc(profile);
        var hasSkipIntro = VodkaArgs(_launchStore.Get(profile.Id)?.ExtraArgs ?? "").Contains(VodkaSkipIntroArg);

        // If settings.ini does not exist yet, provide core defaults so the dialog is still useful.
        if (parsed.Count == 0)
        {
            parsed =
            [
                new("picture", "display_mode", "Window mode", "Borderless fills the monitor; Windowed uses a movable frame.", ["default", "borderless", "windowed"], "default", false),
                new("picture", "frame_rate", "Frame-rate cap", "Target frame-rate limit.", ["default", "20", "25", "30", "40", "60", "120"], "default", false),
                new("picture", "frame_pacing", "Smooth frame pacing", "Keeps frames evenly spaced below the cap.", ["default", "off", "on"], "default", false),
                new("picture", "upscaler", "Upscaler", "Select DLSS, FSR, XeSS, or game default.", ["default", "off", "dlss", "fsr", "xess"], "default", false),
                new("picture", "upscaler_mode", "Upscaler mode", "Render resolution preset.", ["default", "native", "ultra quality", "quality", "balanced", "performance", "ultra performance"], "default", false),
                new("picture", "upscaler_sharpening", "Upscaler sharpening", "Sharpening strength (off to 1.0).", ["default", "off", "0.1", "0.2", "0.3", "0.4", "0.5", "0.6", "0.7", "0.8", "0.9", "1"], "default", false),
                new("picture", "upscaler_sharpener", "Sharpening filter", "RCAS, CAS (DLSS only), or NIS.", ["default", "rcas", "cas", "nis"], "default", false),
                new("picture", "frame_generation", "Frame generation", "Generated frames multiplier.", ["default", "off", "2x", "3x", "4x"], "default", false),
                new("picture", "frame_generator", "Frame generator", "DLSS, FSR, or XeSS frame generation.", ["default", "dlss", "fsr", "xess"], "default", false),
                new("picture", "reflex", "NVIDIA Reflex", "Low latency mode.", ["default", "off", "on", "boost"], "default", false),
                new("picture", "ray_reconstruction", "Ray Reconstruction", "DLSS denoiser for ray-traced effects.", ["default", "off", "on"], "default", false),
                new("picture", "neural_rendering", "Neural Rendering (DLSS 5)", "DLSS 5 neural rendering pass.", ["default", "off", "on"], "default", false),
                new("picture", "frame_warp", "Reflex 2 Frame Warp", "Warps the 3D view to aim.", ["default", "off", "on"], "default", false),
                new("picture", "hdr", "HDR10", "BT.2020 PQ output (requires Windows HDR).", ["default", "off", "on"], "default", false),
                new("picture", "texture_detail", "Texture detail", "Streamed texture resolution.", ["default", "full", "1 level down", "2 levels down"], "default", false),
                new("picture", "draw_scale", "Draw distance scale", "Scales object and grass detail distance.", ["default", "20%", "30%", "40%", "50%", "60%", "70%", "80%", "90%", "100%", "125%", "150%"], "default", false),
                new("picture", "crowd_density", "Crowd density", "Ambient pedestrian spawn density.", ["default", "0%", "10%", "25%", "40%", "50%", "65%", "75%", "85%", "100%", "125%", "150%"], "default", false),
                new("picture", "traffic_density", "Traffic density", "Ambient vehicle spawn density.", ["default", "0%", "10%", "25%", "40%", "50%", "65%", "75%", "85%", "100%", "125%", "150%"], "default", false),
                new("picture", "first_person", "First-person view", "Character's view on foot and while driving.", ["default", "off", "on"], "default", false),
                new("picture", "motion_blur", "Motion blur", "Camera motion blur.", ["default", "off", "on"], "default", false),
                new("picture", "depth_of_field", "Depth of field", "Depth-of-field blur.", ["default", "off", "on"], "default", false),
                new("picture", "vignette", "Vignette", "Darkened screen corners.", ["default", "off", "on"], "default", false),
                new("picture", "aim_vignette", "Aim vignette", "Dark vignette when aiming or speeding.", ["default", "off", "on"], "default", false),
                new("picture", "dark_edges", "Dark screen edges", "Top, bottom, and side darkening.", ["default", "off", "on"], "default", false),
                new("picture", "heat_haze", "Heat haze", "Heat shimmer distortion.", ["default", "off", "on"], "default", false),
            ];
        }

        // Start & DLC tab
        var resChoices = VodkaResolutions.Select(r => r.Tag).ToArray();
        var currentRes = _config.Resolution.GetValueOrDefault(profile.Id, "default");
        var resBox = BuildSettingsCombo(resChoices, currentRes, "LARP_RESOLUTION passed on launch.");

        var nativeBox = VodkaContinuedNativeBox(profile);
        var skipIntroBox = new CheckBox { Content = "Enabled", IsChecked = hasSkipIntro, FontSize = 12.5, Foreground = ThemeBrushes.Get("Text.Body") };
        var dlcUltimateBox = new CheckBox { Content = "Enabled", IsChecked = hasUltimate, FontSize = 12.5, Foreground = ThemeBrushes.Get("Text.Body") };
        var dlcViceCityBox = new CheckBox { Content = "Enabled", IsChecked = hasViceCity, FontSize = 12.5, Foreground = ThemeBrushes.Get("Text.Body") };

        var startRows = new List<SettingsControlRow>
        {
            BuildIniSettingRow("Resolution", "Output resolution passed when starting Vodka Continued (LARP_RESOLUTION).", resBox, "resolution"),
            BuildIniSettingRow("Native PC renderer", "Experimental Windows executable generated from your copy.", nativeBox, "native pc renderer"),
            BuildIniSettingRow("Skip intro", "Skips startup intro videos when launching.", skipIntroBox, "skip intro"),
            BuildIniSettingRow("DLC: Ultimate Edition", "Adds Ultimate Edition entitlement to LARP_OWNED.", dlcUltimateBox, "dlc ultimate edition"),
            BuildIniSettingRow("DLC: Vice City Pack", "Adds Vice City Pack entitlement to LARP_OWNED.", dlcViceCityBox, "dlc vice city pack"),
        };

        var controls = new List<(IniSettingsSchema.SettingEntry Entry, ComboBox Box)>();
        var displayRows = new List<SettingsControlRow>();
        var pictureRows = new List<SettingsControlRow>();
        var controllerRows = new List<SettingsControlRow>();
        var untestedRows = new List<SettingsControlRow>();
        var extraSections = new Dictionary<string, List<SettingsControlRow>>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in parsed)
        {
            var current = entry.IsCommented ? "default" : entry.CurrentValue;
            var box = BuildSettingsCombo(entry.Choices, current, entry.Description);
            controls.Add((entry, box));
            var row = BuildIniSettingRow(entry.Label, entry.Description, box, $"{entry.Key} {entry.Section}");

            if (entry.Section.Equals("controller", StringComparison.OrdinalIgnoreCase))
                controllerRows.Add(row);
            else if (entry.Section.Equals("untested", StringComparison.OrdinalIgnoreCase))
                untestedRows.Add(row);
            else if (entry.Section.Equals("picture", StringComparison.OrdinalIgnoreCase) || entry.Section.Length == 0)
            {
                if (VcDisplayUpscalingKeys.Contains(entry.Key))
                    displayRows.Add(row);
                else
                    pictureRows.Add(row);
            }
            else
            {
                if (!extraSections.TryGetValue(entry.Section, out var list))
                {
                    list = [];
                    extraSections[entry.Section] = list;
                }
                list.Add(row);
            }
        }

        var sections = new List<SettingsSectionTab>
        {
            new("start", "Start & DLC", "Resolution, Native PC renderer, Skip intro, and DLC options (LARP_OWNED).", "\uE7FC", startRows),
        };
        if (displayRows.Count > 0)
            sections.Add(new("display", "Display & Upscaling", "Window mode, HDR10, frame-rate cap, upscaler, frame generation, and Reflex.", "\uE7F4", displayRows));
        if (pictureRows.Count > 0)
            sections.Add(new("picture", "Picture & Effects", "All remaining [picture] options from Vodka Continued's settings.ini.", "\uE706", pictureRows));
        if (controllerRows.Count > 0)
            sections.Add(new("controller", "Controller", "All [controller] bindings and sensitivity options from settings.ini.", "\uE7FC", controllerRows));
        if (untestedRows.Count > 0)
            sections.Add(new("untested", "Advanced / Untested", "All [untested] graphics, shadow, water, and rendering options from settings.ini.", "\uE90F", untestedRows));
        foreach (var (secName, rows) in extraSections)
            sections.Add(new(secName, IniSettingsSchema.PrettifyKey(secName), $"Options from [{secName}] in settings.ini.", "\uE713", rows));

        var note = $"Showing {parsed.Count} settings.ini option(s) + launch & DLC options. You can change other settings in-game by pressing F10.";

        var win = ShowSidebarSettingsDialog(
            "Vodka Continued — Game Settings",
            path,
            note,
            sections,
            onSave: status =>
            {
                try
                {
                    _config.Resolution[profile.Id] = SelectedComboTag(resBox);
                    _configService.Save(_config);
                    SetVodkaSkipIntro(profile, skipIntroBox.IsChecked == true);
                    var dlcErr = SaveVodkaContinuedDlc(profile, dlcUltimateBox.IsChecked == true, dlcViceCityBox.IsChecked == true);

                    var updates = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    var keySections = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var (entry, box) in controls)
                    {
                        var chosen = SelectedComboTag(box);
                        var initial = entry.IsCommented ? "default" : entry.CurrentValue;
                        if (!string.Equals(chosen, initial, StringComparison.OrdinalIgnoreCase))
                        {
                            updates[entry.Key] = chosen;
                            keySections[entry.Key] = string.IsNullOrWhiteSpace(entry.Section) ? "picture" : entry.Section;
                        }
                    }
                    if (updates.Count > 0)
                        IniSettingsSchema.WriteUpdates(path, updates, keySections);

                    log($"Saved Vodka Continued game settings ({updates.Count} INI change(s)).");
                    status.Text = dlcErr == null
                        ? $"Saved {updates.Count} setting(s) and DLC options to {path}."
                        : $"Saved settings.ini, but DLC options could not be saved: {dlcErr}";
                    status.Foreground = ThemeBrushes.Get(dlcErr == null ? "Status.Success" : "Status.Attention");
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    status.Text = "Could not save: " + ex.Message;
                    status.Foreground = ThemeBrushes.Get("Status.DangerMuted");
                }
            },
            onOpenFile: status =>
            {
                try
                {
                    if (!File.Exists(path))
                    {
                        status.Text = "settings.ini does not exist yet. Start Vodka Continued once first.";
                        return;
                    }
                    Process.Start(new ProcessStartInfo("notepad.exe", $"\"{path}\"") { UseShellExecute = true });
                }
                catch (Exception ex) { status.Text = "Could not open file: " + ex.Message; }
            });

        win.ShowDialog();
    }
}

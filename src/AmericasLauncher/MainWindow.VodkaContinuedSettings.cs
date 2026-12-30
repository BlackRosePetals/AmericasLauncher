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
/// Mirrors Vodka Continued's own launcher sidebar (Graphics, Display, Controls, Game, Advanced)
/// and includes every setting from sections.ts / controls.ts as well as every key in
/// data\7952987A\settings.ini ([picture], [controller], [untested], and any extra section).
/// </summary>
public partial class MainWindow
{
    private const string VcUltimateId = "9PN4LLBR8RCH";
    private const string VcViceCityId = "9PLVSSH8849X";

    private sealed record VcKeyPlacement(string TabId, string Group);

    // Maps every key from Vodka Continued's launcher/src/pages/settings/sections.ts to its exact tab and group.
    private static readonly Dictionary<string, VcKeyPlacement> VcLauncherPlacements = new(StringComparer.OrdinalIgnoreCase)
    {
        // Graphics — Preset
        ["preset"] = new("graphics", "Preset"),
        ["console"] = new("graphics", "Preset"),

        // Graphics — Image quality
        ["upscaler"] = new("graphics", "Image quality"),
        ["upscaler_mode"] = new("graphics", "Image quality"),
        ["upscaler_sharpener"] = new("graphics", "Image quality"),
        ["upscaler_sharpening"] = new("graphics", "Image quality"),
        ["ray_reconstruction"] = new("graphics", "Image quality"),
        ["raw_reflections"] = new("graphics", "Image quality"),
        ["rr_preset"] = new("graphics", "Image quality"),
        ["dlss_preset"] = new("graphics", "Image quality"),

        // Graphics — Frame generation
        ["frame_generation"] = new("graphics", "Frame generation"),
        ["frame_generator"] = new("graphics", "Frame generation"),
        ["use_mfg_unlocker"] = new("graphics", "Frame generation"),

        // Graphics — Input delay
        ["reflex"] = new("graphics", "Input delay"),
        ["frame_warp"] = new("graphics", "Input delay"),

        // Graphics — Detail
        ["texture_detail"] = new("graphics", "Detail"),
        ["texture_sharpness"] = new("graphics", "Detail"),
        ["anisotropic_filtering"] = new("graphics", "Detail"),
        ["full_reflections"] = new("graphics", "Detail"),
        ["shadow_smoothing"] = new("graphics", "Detail"),
        ["draw_scale"] = new("graphics", "Detail"),
        ["crowd_density"] = new("graphics", "Detail"),
        ["traffic_density"] = new("graphics", "Detail"),

        // Graphics — Effects
        ["motion_blur"] = new("graphics", "Effects"),
        ["depth_of_field"] = new("graphics", "Effects"),
        ["color_filter"] = new("graphics", "Effects"),
        ["vignette"] = new("graphics", "Effects"),
        ["aim_vignette"] = new("graphics", "Effects"),
        ["dark_edges"] = new("graphics", "Effects"),
        ["heat_haze"] = new("graphics", "Effects"),

        // Graphics — Experimental (Neural Rendering)
        ["neural_rendering"] = new("graphics", "Experimental"),
        ["neural_rendering_scale"] = new("graphics", "Experimental"),
        ["neural_rendering_passes"] = new("graphics", "Experimental"),
        ["neural_rendering_style"] = new("graphics", "Experimental"),
        ["neural_rendering_strength"] = new("graphics", "Experimental"),
        ["neural_rendering_detail"] = new("graphics", "Experimental"),
        ["neural_rendering_local_tone"] = new("graphics", "Experimental"),
        ["neural_rendering_skin_detail"] = new("graphics", "Experimental"),
        ["neural_rendering_auto_mask"] = new("graphics", "Experimental"),
        ["neural_rendering_preset"] = new("graphics", "Experimental"),

        // Display — Screen
        ["display_mode"] = new("display", "Screen"),
        ["game_display"] = new("display", "Screen"),
        ["aspect_ratio"] = new("display", "Screen"),
        ["ultrawide"] = new("display", "Screen"),
        ["no_letterbox"] = new("display", "Screen"),
        ["vsync"] = new("display", "Screen"),
        ["live_vsync"] = new("display", "Screen"),
        ["frame_rate"] = new("display", "Screen"),
        ["frame_pacing"] = new("display", "Screen"),

        // Display — Brightness and HDR
        ["gamma"] = new("display", "Brightness and HDR"),
        ["hdr"] = new("display", "Brightness and HDR"),
        ["hdr_peak_brightness"] = new("display", "Brightness and HDR"),
        ["hdr_paper_white"] = new("display", "Brightness and HDR"),
        ["hdr_black_level"] = new("display", "Brightness and HDR"),
        ["hdr_brightness"] = new("display", "Brightness and HDR"),

        // Display — Overlays
        ["perf_overlay"] = new("display", "Overlays"),
        ["panel_scale"] = new("display", "Overlays"),
        ["panel_side"] = new("display", "Overlays"),
        ["panel_position"] = new("display", "Overlays"),
        ["overlay_opacity"] = new("display", "Overlays"),
        ["panel_key"] = new("display", "Overlays"),
        ["perf_alerts"] = new("display", "Overlays"),
        ["menu_key"] = new("display", "Overlays"),
        ["menu_scale"] = new("display", "Overlays"),
        ["first_person_key"] = new("display", "Overlays"),

        // Controls — General
        ["enabled"] = new("controls", "General"),

        // Controls — Mouse
        ["sensitivity"] = new("controls", "Mouse"),
        ["aim_sensitivity"] = new("controls", "Mouse"),
        ["invert_y"] = new("controls", "Mouse"),
        ["menu_mouse"] = new("controls", "Mouse"),
        ["wheel_weapon_switch"] = new("controls", "Mouse"),

        // Controls — Keyboard
        ["prompts"] = new("controls", "Keyboard"),
        ["native_actions"] = new("controls", "Keyboard"),
        ["aircraft_bumper_yaw"] = new("controls", "Keyboard"),
        ["aircraft_tenkeyless"] = new("controls", "Keyboard"),
        ["auto_pad_layout"] = new("controls", "Keyboard"),
        ["keyboard_driving"] = new("controls", "Keyboard"),
        ["vehicle_auto_center"] = new("controls", "Keyboard"),
        ["gas_rise_ms"] = new("controls", "Keyboard"),
        ["sprint_mode"] = new("controls", "Keyboard"),

        // Controls — DualSense
        ["controller_connection"] = new("controls", "DualSense"),
        ["controller_vibration_strength"] = new("controls", "DualSense"),
        ["controller_haptics_boost"] = new("controls", "DualSense"),
        ["controller_trigger_strength"] = new("controls", "DualSense"),
        ["controller_trigger_aim"] = new("controls", "DualSense"),
        ["controller_trigger_shoot"] = new("controls", "DualSense"),
        ["controller_trigger_brake"] = new("controls", "DualSense"),
        ["controller_trigger_gas"] = new("controls", "DualSense"),
        ["controller_trigger_stiffness"] = new("controls", "DualSense"),

        // Controls — Sound and light
        ["controller_speaker"] = new("controls", "Sound and light"),
        ["controller_speaker_volume"] = new("controls", "Sound and light"),
        ["controller_mute_button"] = new("controls", "Sound and light"),
        ["controller_speaker_phone"] = new("controls", "Sound and light"),
        ["controller_cop_scanner"] = new("controls", "Sound and light"),
        ["controller_light_bar"] = new("controls", "Sound and light"),
        ["controller_light_bar_color"] = new("controls", "Sound and light"),
        ["controller_light_bar_jason"] = new("controls", "Sound and light"),
        ["controller_light_bar_lucia"] = new("controls", "Sound and light"),
        ["controller_wanted_stars"] = new("controls", "Sound and light"),

        // Controls — Touchpad
        ["controller_touchpad"] = new("controls", "Touchpad"),
        ["controller_touchpad_sensitivity"] = new("controls", "Touchpad"),
        ["controller_touchpad_invert"] = new("controls", "Touchpad"),
        ["controller_swipe_up"] = new("controls", "Touchpad"),
        ["controller_swipe_up_hold"] = new("controls", "Touchpad"),
        ["controller_swipe_down"] = new("controls", "Touchpad"),
        ["controller_swipe_down_hold"] = new("controls", "Touchpad"),
        ["controller_swipe_left"] = new("controls", "Touchpad"),
        ["controller_swipe_left_hold"] = new("controls", "Touchpad"),
        ["controller_swipe_right"] = new("controls", "Touchpad"),
        ["controller_swipe_right_hold"] = new("controls", "Touchpad"),

        // Controls — Controller
        ["left_stick_sensitivity"] = new("controls", "Controller"),
        ["left_stick_curve"] = new("controls", "Controller"),
        ["right_stick_sensitivity"] = new("controls", "Controller"),
        ["right_stick_curve"] = new("controls", "Controller"),

        // Game — General
        ["game_language"] = new("game", "General"),
        ["quit_game"] = new("game", "General"),

        // Game — Camera
        ["first_person"] = new("game", "Camera"),
        ["first_person_fov"] = new("game", "Camera"),

        // Game — Fixes
        ["rain_fix"] = new("game", "Fixes"),
        ["weather_fix"] = new("game", "Fixes"),
        ["steadier_sound"] = new("game", "Fixes"),

        // Advanced — Rendering
        ["dlss_int8"] = new("advanced", "Rendering"),
        ["frame_warp_reach"] = new("advanced", "Rendering"),
        ["scaling_mode"] = new("advanced", "Rendering"),
        ["taa"] = new("advanced", "Rendering"),
        ["motion_blur_scale"] = new("advanced", "Rendering"),
        ["motion_blur_limit"] = new("advanced", "Rendering"),

        // Advanced — Performance
        ["async_compute"] = new("advanced", "Performance"),
        ["subrender_workers"] = new("advanced", "Performance"),
        ["prepare_mode"] = new("advanced", "Performance"),
        ["lazy_pipelines"] = new("advanced", "Performance"),
        ["gpu_crash_diagnostics"] = new("advanced", "Performance"),
        ["gpu_crash_auto"] = new("advanced", "Performance"),

        // Advanced — Memory
        ["card_budget"] = new("advanced", "Memory"),
        ["stream_budget"] = new("advanced", "Memory"),
        ["kept_mips_mb"] = new("advanced", "Memory"),
        ["mip_bias"] = new("advanced", "Memory"),
        ["dstorage_cache_gb"] = new("advanced", "Memory"),

        // Advanced — Presentation
        ["allow_tearing"] = new("advanced", "Presentation"),
        ["sync_interval"] = new("advanced", "Presentation"),

        // Advanced — Overrides
        ["experimental"] = new("advanced", "Overrides"),
        ["mfg_unlocker"] = new("advanced", "Overrides"),
        ["shader_replace"] = new("advanced", "Overrides"),
        ["driver_profile"] = new("advanced", "Overrides"),
    };

    private static readonly string[] VcGraphicsGroupOrder =
        ["Preset", "Image quality", "Frame generation", "Input delay", "Detail", "Effects", "Experimental"];

    private static readonly string[] VcDisplayGroupOrder =
        ["Screen", "Brightness and HDR", "Overlays"];

    private static readonly string[] VcControlsGroupOrder =
        ["General", "Mouse", "Keyboard", "DualSense", "Sound and light", "Touchpad", "Controller", "Other"];

    private static readonly string[] VcGameGroupOrder =
        ["General", "Camera", "Fixes", "Owned content"];

    private static readonly string[] VcAdvancedGroupOrder =
        ["Rendering", "Performance", "Memory", "Presentation", "Overrides", "Engine overrides"];

    // Built-in catalog covering Vodka Continued's launcher settings so they appear even when
    // settings.ini is missing or hasn't written them yet. Parsed file values always take precedence.
    private static readonly IniSettingsSchema.SettingEntry[] VcBuiltinEntries =
    [
        // Graphics — Preset
        new("picture", "preset", "Graphics preset", "Quick visual/performance preset.", ["default", "low", "medium", "high", "ultra"], "default", true),
        new("picture", "console", "Console profile", "Target Series S or Series X rendering profile.", ["default", "series-s", "series-x"], "default", true),

        // Graphics — Image quality
        new("picture", "upscaler", "Upscaler", "Select DLSS, FSR, XeSS, or game default.", ["default", "off", "dlss", "fsr", "xess"], "default", true),
        new("picture", "upscaler_mode", "Upscaler mode", "Render resolution preset.", ["default", "native", "ultra quality", "quality", "balanced", "performance", "ultra performance"], "default", true),
        new("picture", "upscaler_sharpener", "Sharpening filter", "RCAS, CAS (DLSS only), or NIS.", ["default", "rcas", "cas", "nis"], "default", true),
        new("picture", "upscaler_sharpening", "Upscaler sharpening", "Sharpening strength (off to 1.0).", ["default", "off", "0.1", "0.2", "0.3", "0.4", "0.5", "0.6", "0.7", "0.8", "0.9", "1"], "default", true),
        new("picture", "ray_reconstruction", "Ray Reconstruction", "DLSS denoiser for ray-traced effects.", ["default", "off", "on"], "default", true),
        new("picture", "raw_reflections", "Raw reflections", "Skip extra denoising blur on reflections.", ["default", "off", "on"], "default", true),
        new("picture", "rr_preset", "Ray Reconstruction preset", "DLSS Ray Reconstruction model preset.", ["default", "a", "b", "c", "d", "e", "f", "j", "k"], "default", true),
        new("picture", "dlss_preset", "DLSS preset", "DLSS Super Resolution model preset.", ["default", "a", "b", "c", "d", "e", "f", "j", "k"], "default", true),

        // Graphics — Frame generation
        new("picture", "frame_generation", "Frame generation", "Generated frames multiplier.", ["default", "off", "2x", "3x", "4x"], "default", true),
        new("picture", "frame_generator", "Frame generator", "DLSS, FSR, or XeSS frame generation.", ["default", "dlss", "fsr", "xess"], "default", true),

        // Graphics — Input delay
        new("picture", "reflex", "NVIDIA Reflex", "Low latency mode.", ["default", "off", "on", "boost"], "default", true),
        new("picture", "frame_warp", "Reflex 2 Frame Warp", "Warps the 3D view to aim.", ["default", "off", "on"], "default", true),

        // Graphics — Detail
        new("picture", "texture_detail", "Texture detail", "Streamed texture resolution.", ["default", "full", "1 level down", "2 levels down"], "default", true),
        new("picture", "texture_sharpness", "Texture sharpness", "LOD bias for sharper distant textures.", ["default", "off", "low", "medium", "high"], "default", true),
        new("picture", "anisotropic_filtering", "Anisotropic filtering", "Improves texture clarity at shallow angles.", ["default", "off", "2x", "4x", "8x", "16x"], "default", true),
        new("picture", "full_reflections", "Full reflections", "Higher-detail ray-traced reflections.", ["default", "off", "on"], "default", true),
        new("picture", "shadow_smoothing", "Shadow smoothing", "Softens shadow edges.", ["default", "off", "on"], "default", true),
        new("picture", "draw_scale", "Draw distance scale", "Scales object and grass detail distance.", ["default", "20%", "30%", "40%", "50%", "60%", "70%", "80%", "90%", "100%", "125%", "150%"], "default", true),
        new("picture", "crowd_density", "Crowd density", "Ambient pedestrian spawn density.", ["default", "0%", "10%", "25%", "40%", "50%", "65%", "75%", "85%", "100%", "125%", "150%"], "default", true),
        new("picture", "traffic_density", "Traffic density", "Ambient vehicle spawn density.", ["default", "0%", "10%", "25%", "40%", "50%", "65%", "75%", "85%", "100%", "125%", "150%"], "default", true),

        // Graphics — Effects
        new("picture", "motion_blur", "Motion blur", "Camera motion blur.", ["default", "off", "on"], "default", true),
        new("picture", "depth_of_field", "Depth of field", "Depth-of-field blur.", ["default", "off", "on"], "default", true),
        new("picture", "color_filter", "Color filter", "Game color grading filter.", ["default", "off", "on"], "default", true),
        new("picture", "vignette", "Vignette", "Darkened screen corners.", ["default", "off", "on"], "default", true),
        new("picture", "aim_vignette", "Aim vignette", "Dark vignette when aiming or speeding.", ["default", "off", "on"], "default", true),
        new("picture", "dark_edges", "Dark screen edges", "Top, bottom, and side darkening.", ["default", "off", "on"], "default", true),
        new("picture", "heat_haze", "Heat haze", "Heat shimmer distortion.", ["default", "off", "on"], "default", true),

        // Graphics — Experimental (Neural Rendering)
        new("picture", "neural_rendering", "Neural Rendering (DLSS 5)", "DLSS 5 neural rendering pass.", ["default", "off", "on"], "default", true),
        new("picture", "neural_rendering_scale", "Neural rendering scale", "Internal resolution scale for neural rendering.", ["default", "0.5", "0.75", "1.0"], "default", true),
        new("picture", "neural_rendering_passes", "Neural rendering passes", "Number of neural rendering passes.", ["default", "1", "2", "3", "4"], "default", true),
        new("picture", "neural_rendering_style", "Neural rendering style", "Look preset for neural rendering.", ["default", "natural", "cinematic", "sharp"], "default", true),
        new("picture", "neural_rendering_strength", "Neural rendering strength", "Blend strength of neural rendering.", ["default", "0.25", "0.5", "0.75", "1.0"], "default", true),
        new("picture", "neural_rendering_detail", "Neural rendering detail", "Fine surface detail enhancement.", ["default", "0.25", "0.5", "0.75", "1.0"], "default", true),
        new("picture", "neural_rendering_local_tone", "Neural rendering local tone", "Local contrast / tone adjustment.", ["default", "0.25", "0.5", "0.75", "1.0"], "default", true),
        new("picture", "neural_rendering_skin_detail", "Neural rendering skin detail", "Character skin texture enhancement.", ["default", "0.25", "0.5", "0.75", "1.0"], "default", true),
        new("picture", "neural_rendering_auto_mask", "Neural rendering auto mask", "Automatic masking for UI/sky/effects.", ["default", "off", "on"], "default", true),
        new("picture", "neural_rendering_preset", "Neural rendering preset", "Overall neural rendering profile.", ["default", "off", "balanced", "quality"], "default", true),

        // Display — Screen
        new("picture", "display_mode", "Window mode", "Borderless fills the monitor; Windowed uses a movable frame.", ["default", "borderless", "windowed"], "default", true),
        new("picture", "frame_rate", "Frame-rate cap", "Target frame-rate limit.", ["default", "20", "25", "30", "40", "60", "120"], "default", true),
        new("picture", "frame_pacing", "Smooth frame pacing", "Keeps frames evenly spaced below the cap.", ["default", "off", "on"], "default", true),
        new("picture", "live_vsync", "VSync", "Vertical sync toggle.", ["default", "off", "on"], "default", true),

        // Display — Brightness and HDR
        new("picture", "gamma", "Gamma", "Overall image brightness curve.", ["default", "1.8", "2.0", "2.2", "2.4", "2.6"], "default", true),
        new("picture", "hdr", "HDR10", "BT.2020 PQ output (requires Windows HDR).", ["default", "off", "on"], "default", true),
        new("picture", "hdr_peak_brightness", "HDR peak brightness", "Maximum display luminance in nits.", ["default", "400", "600", "800", "1000", "1500", "2000", "4000"], "default", true),
        new("picture", "hdr_paper_white", "HDR paper white", "Reference white level in nits.", ["default", "100", "150", "200", "250", "300", "400"], "default", true),
        new("picture", "hdr_black_level", "HDR black level", "Black floor adjustment.", ["default", "0", "0.01", "0.05", "0.1"], "default", true),
        new("picture", "hdr_brightness", "HDR brightness", "Overall HDR exposure multiplier.", ["default", "0.8", "1.0", "1.2", "1.5"], "default", true),

        // Display — Overlays
        new("picture", "perf_overlay", "Performance overlay", "Shows FPS and frame-time HUD.", ["default", "off", "fps", "full"], "default", true),
        new("picture", "panel_side", "Overlay side", "Corner/side for the performance overlay.", ["default", "left", "right"], "default", true),
        new("picture", "menu_scale", "Menu scale", "In-game F10 menu UI scale.", ["default", "0.75", "1.0", "1.25", "1.5"], "default", true),

        // Game — Camera
        new("picture", "first_person", "First-person view", "Character's view on foot and while driving.", ["default", "off", "on"], "default", true),
        new("picture", "first_person_fov", "First-person FOV", "Field of view in first-person mode.", ["default", "70", "75", "80", "85", "90", "95", "100", "105", "110", "120"], "default", true),

        // Advanced — Rendering
        new("untested", "frame_warp_reach", "Frame Warp reach", "Maximum prediction reach for Reflex 2 Frame Warp.", ["default", "low", "medium", "high"], "default", true),
        new("untested", "scaling_mode", "Scaling mode", "Display/render scaling method.", ["default", "bilinear", "bicubic", "nearest"], "default", true),
        new("untested", "taa", "TAA", "Temporal anti-aliasing.", ["default", "off", "on"], "default", true),
        new("untested", "motion_blur_scale", "Motion blur scale", "Intensity multiplier for motion blur.", ["default", "0.25", "0.5", "0.75", "1.0"], "default", true),
        new("untested", "motion_blur_limit", "Motion blur limit", "Maximum blur sample distance.", ["default", "low", "medium", "high"], "default", true),

        // Advanced — Presentation
        new("untested", "sync_interval", "Sync interval", "Swap-chain present interval (0 = unlocked).", ["default", "0", "1", "2"], "default", true),

        // Advanced — Game Fixes
        new("untested", "rain_fix", "Rain fix", "Fixes rain rendering artifacts on PC.", ["default", "off", "on"], "default", true),

        // Controls — General
        new("controller", "enabled", "Keyboard & mouse controls", "Enables Vodka Continued's PC keyboard and mouse input.", ["default", "off", "on"], "default", true),

        // Controls — Mouse
        new("controller", "sensitivity", "Weapon wheel sensitivity", "Camera speed in menus and the weapon wheel, and when raw mouse aim is off.", ["default", "0.25", "0.5", "0.75", "1.0", "1.25", "1.5", "2.0", "2.5", "3.0"], "default", true),
        new("controller", "aim_sensitivity", "Aim sensitivity", "Mouse sensitivity while aiming.", ["default", "0.25", "0.5", "0.75", "1.0", "1.25", "1.5", "2.0", "2.5", "3.0"], "default", true),
        new("controller", "invert_y", "Invert Y axis", "Inverts vertical mouse look.", ["default", "off", "on"], "default", true),
        new("controller", "menu_mouse", "Mouse cursor in menus", "Click menus and drag the map with the mouse.", ["default", "off", "on"], "default", true),
        new("controller", "wheel_weapon_switch", "Scroll wheel weapon switch", "Use the mouse wheel to switch weapons.", ["default", "off", "on"], "default", true),

        // Controls — Keyboard
        new("controller", "prompts", "Button icons", "Which button icons the game shows.", ["default", "auto", "keys", "xbox", "playstation"], "default", true),
        new("controller", "native_actions", "Extra PC keys", "Enables extra keyboard shortcuts.", ["default", "off", "on"], "default", true),
        new("controller", "aircraft_bumper_yaw", "Aircraft bumper yaw", "Puts aircraft yaw on L1/R1 (Q/E).", ["default", "off", "on"], "default", true),
        new("controller", "aircraft_tenkeyless", "Tenkeyless aircraft keys", "Alternate flight keys for keyboards without a numpad.", ["default", "off", "on"], "default", true),
        new("controller", "auto_pad_layout", "Match controller layout", "Matches keyboard keys to your in-game controller layout.", ["default", "off", "on"], "default", true),
        new("controller", "keyboard_driving", "Keyboard driving", "Keyboard steering and throttle tuning.", ["default", "off", "on"], "default", true),
        new("controller", "vehicle_auto_center", "Vehicle camera auto-center", "Recenter delay for the driving camera.", ["default", "auto", "off", "on"], "default", true),
        new("controller", "gas_rise_ms", "Keyboard gas ramp (ms)", "0 keeps full throttle immediately when W is pressed.", ["default", "0", "300", "500", "700", "1000", "1500"], "default", true),
        new("controller", "sprint_mode", "Sprint mode", "Choose how sprint is activated.", ["default", "tap", "holda", "click", "hold"], "default", true),

        // Controls — DualSense
        new("controller", "controller_connection", "Controller connection", "Preferred DualSense connection mode.", ["default", "auto", "usb", "bluetooth"], "default", true),
        new("controller", "controller_vibration_strength", "Vibration strength", "Overall controller rumble strength.", ["default", "0", "0.25", "0.5", "0.75", "1.0"], "default", true),
        new("controller", "controller_haptics_boost", "Haptics boost", "Boosts DualSense haptic feedback intensity.", ["default", "off", "on"], "default", true),
        new("controller", "controller_trigger_strength", "Adaptive trigger strength", "Strength of DualSense adaptive triggers.", ["default", "0", "0.25", "0.5", "0.75", "1.0"], "default", true),
        new("controller", "controller_trigger_aim", "Aim trigger effect", "Adaptive trigger effect when aiming.", ["default", "off", "on"], "default", true),
        new("controller", "controller_trigger_shoot", "Shoot trigger effect", "Adaptive trigger kick when firing.", ["default", "off", "on"], "default", true),
        new("controller", "controller_trigger_brake", "Brake trigger effect", "Adaptive trigger resistance when braking.", ["default", "off", "on"], "default", true),
        new("controller", "controller_trigger_gas", "Gas trigger effect", "Adaptive trigger resistance when accelerating.", ["default", "off", "on"], "default", true),
        new("controller", "controller_trigger_stiffness", "Trigger stiffness", "Overall stiffness multiplier for adaptive triggers.", ["default", "0.25", "0.5", "0.75", "1.0", "1.25", "1.5"], "default", true),

        // Controls — Sound and light
        new("controller", "controller_speaker", "Controller speaker", "Plays supported game audio through the DualSense speaker.", ["default", "off", "on"], "default", true),
        new("controller", "controller_speaker_volume", "Speaker volume", "DualSense speaker volume.", ["default", "0", "0.25", "0.5", "0.75", "1.0"], "default", true),
        new("controller", "controller_mute_button", "Mute button action", "Behavior of the DualSense mute button.", ["default", "off", "on"], "default", true),
        new("controller", "controller_speaker_phone", "Phone audio on speaker", "Route in-game phone calls to the controller speaker.", ["default", "off", "on"], "default", true),
        new("controller", "controller_cop_scanner", "Police scanner on speaker", "Route police radio chatter to the controller speaker.", ["default", "off", "on"], "default", true),
        new("controller", "controller_light_bar", "Light bar", "Game changes the color with what happens on screen.", ["default", "off", "on"], "default", true),
        new("controller", "controller_light_bar_color", "Light bar color mode", "Static or dynamic light bar color.", ["default", "auto", "off", "on"], "default", true),
        new("controller", "controller_light_bar_jason", "Light bar color (Jason)", "Custom light bar behavior for Jason.", ["default", "auto", "blue", "cyan", "green", "orange", "red", "white"], "default", true),
        new("controller", "controller_light_bar_lucia", "Light bar color (Lucia)", "Custom light bar behavior for Lucia.", ["default", "auto", "pink", "purple", "red", "orange", "cyan", "white"], "default", true),
        new("controller", "controller_wanted_stars", "Wanted stars light bar", "Flash the light bar red/blue when wanted.", ["default", "off", "on"], "default", true),

        // Controls — Touchpad
        new("controller", "controller_touchpad", "Touchpad", "Enable DualSense touchpad support.", ["default", "off", "on"], "default", true),
        new("controller", "controller_touchpad_sensitivity", "Touchpad sensitivity", "Cursor/swipe sensitivity on the touchpad.", ["default", "0.25", "0.5", "0.75", "1.0", "1.25", "1.5", "2.0"], "default", true),
        new("controller", "controller_touchpad_invert", "Invert touchpad", "Invert touchpad swipe direction.", ["default", "off", "on"], "default", true),
        new("controller", "controller_swipe_up", "Swipe up", "Action when swiping up on the touchpad.", ["default", "off", "on"], "default", true),
        new("controller", "controller_swipe_up_hold", "Swipe up (hold)", "Hold action when swiping up.", ["default", "off", "on"], "default", true),
        new("controller", "controller_swipe_down", "Swipe down", "Action when swiping down on the touchpad.", ["default", "off", "on"], "default", true),
        new("controller", "controller_swipe_down_hold", "Swipe down (hold)", "Hold action when swiping down.", ["default", "off", "on"], "default", true),
        new("controller", "controller_swipe_left", "Swipe left", "Action when swiping left on the touchpad.", ["default", "off", "on"], "default", true),
        new("controller", "controller_swipe_left_hold", "Swipe left (hold)", "Hold action when swiping left.", ["default", "off", "on"], "default", true),
        new("controller", "controller_swipe_right", "Swipe right", "Action when swiping right on the touchpad.", ["default", "off", "on"], "default", true),
        new("controller", "controller_swipe_right_hold", "Swipe right (hold)", "Hold action when swiping right.", ["default", "off", "on"], "default", true),

        // Controls — Controller
        new("controller", "left_stick_sensitivity", "Left stick sensitivity", "Below 100% also lowers the top movement speed.", ["default", "0.5", "0.75", "1.0", "1.25", "1.5", "2.0"], "default", true),
        new("controller", "left_stick_curve", "Left stick response", "Response curve for the left analog stick.", ["default", "linear", "smooth", "aggressive"], "default", true),
        new("controller", "right_stick_sensitivity", "Right stick sensitivity", "Below 100% also lowers the top turn speed.", ["default", "0.5", "0.75", "1.0", "1.25", "1.5", "2.0"], "default", true),
        new("controller", "right_stick_curve", "Right stick response", "Response curve for the right analog stick.", ["default", "linear", "smooth", "aggressive"], "default", true),
    ];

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

    private static List<SettingsControlRow> SortByGroupOrder(List<(string Group, SettingsControlRow Row)> items, string[] order)
    {
        return items
            .OrderBy(i =>
            {
                var idx = Array.FindIndex(order, o => o.Equals(i.Group, StringComparison.OrdinalIgnoreCase));
                return idx >= 0 ? idx : order.Length;
            })
            .Select(i => i.Row)
            .ToList();
    }

    private void ShowVodkaContinuedGameSettings(RunnerProfile profile, string path, Action<string> log)
    {
        var parsed = IniSettingsSchema.ParseFile(path);
        var seenKeys = new HashSet<string>(parsed.Select(e => e.Key), StringComparer.OrdinalIgnoreCase);

        // Merge built-in launcher catalog entries that weren't already present in settings.ini.
        var merged = new List<IniSettingsSchema.SettingEntry>(parsed);
        foreach (var builtin in VcBuiltinEntries)
        {
            if (seenKeys.Add(builtin.Key))
                merged.Add(builtin);
        }

        var (hasUltimate, hasViceCity) = ReadVodkaContinuedDlc(profile);
        var hasSkipIntro = VodkaArgs(_launchStore.Get(profile.Id)?.ExtraArgs ?? "").Contains(VodkaSkipIntroArg);

        var resChoices = VodkaResolutions.Select(r => r.Tag).ToArray();
        var currentRes = _config.Resolution.GetValueOrDefault(profile.Id, "default");
        var resBox = BuildSettingsCombo(resChoices, currentRes, "LARP_RESOLUTION passed on launch.");

        var nativeBox = VodkaContinuedNativeBox(profile);
        var skipIntroBox = new CheckBox { Content = "Enabled", IsChecked = hasSkipIntro, FontSize = 12.5, Foreground = ThemeBrushes.Get("Text.Body") };
        var dlcUltimateBox = new CheckBox { Content = "Enabled", IsChecked = hasUltimate, FontSize = 12.5, Foreground = ThemeBrushes.Get("Text.Body") };
        var dlcViceCityBox = new CheckBox { Content = "Enabled", IsChecked = hasViceCity, FontSize = 12.5, Foreground = ThemeBrushes.Get("Text.Body") };

        var graphicsItems = new List<(string Group, SettingsControlRow Row)>();
        var displayItems = new List<(string Group, SettingsControlRow Row)>
        {
            ("Screen", BuildIniSettingRow("Resolution", "Output resolution passed when starting Vodka Continued (LARP_RESOLUTION).", resBox, "resolution display", "Screen")),
        };
        var controlsItems = new List<(string Group, SettingsControlRow Row)>();
        var gameItems = new List<(string Group, SettingsControlRow Row)>
        {
            ("General", BuildIniSettingRow("Native PC renderer", "Experimental Windows executable generated from your copy.", nativeBox, "native pc renderer", "General")),
            ("General", BuildIniSettingRow("Skip intro", "Skips startup intro videos when launching.", skipIntroBox, "skip intro", "General")),
            ("Owned content", BuildIniSettingRow("DLC: Ultimate Edition", "Adds Ultimate Edition entitlement to LARP_OWNED.", dlcUltimateBox, "dlc ultimate edition owned", "Owned content")),
            ("Owned content", BuildIniSettingRow("DLC: Vice City Pack", "Adds Vice City Pack entitlement to LARP_OWNED.", dlcViceCityBox, "dlc vice city pack owned", "Owned content")),
        };
        var advancedItems = new List<(string Group, SettingsControlRow Row)>();

        var controls = new List<(IniSettingsSchema.SettingEntry Entry, ComboBox Box)>();

        foreach (var entry in merged)
        {
            var current = entry.IsCommented ? "default" : entry.CurrentValue;
            var box = BuildSettingsCombo(entry.Choices, current, entry.Description);
            controls.Add((entry, box));

            string tabId;
            string group;
            if (VcLauncherPlacements.TryGetValue(entry.Key, out var placement))
            {
                tabId = placement.TabId;
                group = placement.Group;
            }
            else if (entry.Section.Equals("controller", StringComparison.OrdinalIgnoreCase))
            {
                tabId = "controls";
                group = entry.Key.StartsWith("controller_swipe_", StringComparison.OrdinalIgnoreCase)
                    || entry.Key.StartsWith("controller_touchpad", StringComparison.OrdinalIgnoreCase)
                    ? "Touchpad"
                    : entry.Key.StartsWith("controller_speaker", StringComparison.OrdinalIgnoreCase)
                      || entry.Key.StartsWith("controller_light_bar", StringComparison.OrdinalIgnoreCase)
                      || entry.Key.Contains("mute_button", StringComparison.OrdinalIgnoreCase)
                      || entry.Key.Contains("wanted_stars", StringComparison.OrdinalIgnoreCase)
                      || entry.Key.Contains("cop_scanner", StringComparison.OrdinalIgnoreCase)
                        ? "Sound and light"
                        : entry.Key.StartsWith("controller_trigger", StringComparison.OrdinalIgnoreCase)
                          || entry.Key.StartsWith("controller_vibration", StringComparison.OrdinalIgnoreCase)
                          || entry.Key.StartsWith("controller_haptics", StringComparison.OrdinalIgnoreCase)
                          || entry.Key.Equals("controller_connection", StringComparison.OrdinalIgnoreCase)
                            ? "DualSense"
                            : "Other";
            }
            else if (entry.Section.Equals("untested", StringComparison.OrdinalIgnoreCase))
            {
                tabId = "advanced";
                group = "Engine overrides";
            }
            else if (entry.Section.Equals("picture", StringComparison.OrdinalIgnoreCase) || entry.Section.Length == 0)
            {
                tabId = "graphics";
                group = "Detail";
            }
            else
            {
                tabId = "advanced";
                group = IniSettingsSchema.PrettifyKey(entry.Section);
            }

            var row = BuildIniSettingRow(entry.Label, entry.Description, box, $"{entry.Key} {entry.Section}", group);
            switch (tabId)
            {
                case "graphics": graphicsItems.Add((group, row)); break;
                case "display": displayItems.Add((group, row)); break;
                case "controls": controlsItems.Add((group, row)); break;
                case "game": gameItems.Add((group, row)); break;
                default: advancedItems.Add((group, row)); break;
            }
        }

        var sections = new List<SettingsSectionTab>
        {
            new("graphics", "Graphics", "Preset, image quality, frame generation, input delay, detail, effects, and neural rendering.", "\uE706", SortByGroupOrder(graphicsItems, VcGraphicsGroupOrder)),
            new("display", "Display", "Screen, resolution, frame-rate cap, brightness & HDR10, and overlays.", "\uE7F4", SortByGroupOrder(displayItems, VcDisplayGroupOrder)),
            new("controls", "Controls", "Mouse, keyboard, DualSense, sound & light, touchpad, and controller bindings.", "\uE7FC", SortByGroupOrder(controlsItems, VcControlsGroupOrder)),
            new("game", "Game", "Native PC renderer, skip intro, camera, fixes, and owned DLC content.", "\uE74C", SortByGroupOrder(gameItems, VcGameGroupOrder)),
            new("advanced", "Advanced", "Rendering, performance, memory, presentation, overrides, and all [untested] engine overrides.", "\uE90F", SortByGroupOrder(advancedItems, VcAdvancedGroupOrder)),
        };

        var note = $"Showing {merged.Count} setting(s) ({parsed.Count} from settings.ini) + launch & DLC options. You can change other settings in-game by pressing F10.";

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

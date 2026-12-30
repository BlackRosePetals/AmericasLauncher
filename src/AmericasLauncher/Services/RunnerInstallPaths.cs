// SPDX-License-Identifier: GPL-2.0-only
using System.IO;

namespace AmericasLauncher.Services;

// Explicit locations take precedence over existing settings and the shared runners directory.
internal static class RunnerInstallPaths
{
    private static IReadOnlyDictionary<string, string> _folders =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    internal static string SourceKey(string id) => id + ":source";
    internal static string ReleaseKey(string id) => id + ":release";
    internal const string BogdyNvidiaKey = "victory-bogdy-nvidia";

    internal static void Configure(IReadOnlyDictionary<string, string>? folders) =>
        _folders = new Dictionary<string, string>(folders ?? new Dictionary<string, string>(), StringComparer.OrdinalIgnoreCase);

    internal static string Resolve(string key, string legacy, string? configured = null)
    {
        if (TryGet(key, out var chosen)) return Path.GetFullPath(chosen);
        if (!string.IsNullOrWhiteSpace(configured)) return configured;
        return legacy;
    }

    // Dedicated packages use the shared runners directory when one is configured.
    // Keep legacy paths for installations using the launcher's default storage.
    internal static string DefaultDedicated(string legacy) =>
        !string.IsNullOrWhiteSpace(RunnerService.CustomRunnersRoot) && Path.IsPathFullyQualified(RunnerService.CustomRunnersRoot)
            ? Path.Combine(RunnerService.CustomRunnersRoot, Path.GetFileName(Path.TrimEndingDirectorySeparator(legacy)))
            : legacy;

    internal static string ResolveDedicated(string key, string legacy, string? configured = null) =>
        Resolve(key, DefaultDedicated(legacy), configured);

    // Locations used before the shared runners directory applied to dedicated packages.
    internal static string? LegacyDedicated(string key, string dataHome, string localHome) => key switch
    {
        Models.RunnerIds.Bogdy => Path.Combine(localHome, "VIctoryBogdy"),
        BogdyNvidiaKey => Path.Combine(localHome, "victory-bogdy-n"),
        Models.RunnerIds.Suspect => Path.Combine(localHome, "Suspect"),
        Models.RunnerIds.Coroq => Path.Combine(localHome, "coroq"),
        Models.RunnerIds.WingVIn => Path.Combine(localHome, "wingvin"),
        Models.RunnerIds.Tequila => Path.Combine(localHome, "tequila-n"),
        Models.RunnerIds.Lmb => Path.Combine(localHome, "larp-more-better"),
        Models.RunnerIds.MiniXs => Path.Combine(localHome, "minixs"),
        Models.RunnerIds.Vodka => Path.Combine(localHome, "vodka"),
        Models.RunnerIds.VodkaContinued => Path.Combine(localHome, "vodka-continued"),
        Models.RunnerIds.FoxHound => Path.Combine(dataHome, "AmericasLauncher", "foxhound"),
        Models.RunnerIds.CnfOriginal => Path.Combine(dataHome, "CNF-Larp"),
        Models.RunnerIds.CnfCommunity => Path.Combine(dataHome, "CNF-Larp-Community"),
        Models.RunnerIds.CnfAmd => Path.Combine(dataHome, "CNF-Larp-AMD"),
        Models.RunnerIds.CnfGimzzy => Path.Combine(localHome, "gimzzylarp"),
        _ => null
    };

    internal static bool IsValid(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) return false;
        try { return Directory.GetParent(Path.TrimEndingDirectorySeparator(Path.GetFullPath(path))) != null; }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
    }

    internal static bool TryGet(string key, out string path) => _folders.TryGetValue(key, out path!) && IsValid(path);
}

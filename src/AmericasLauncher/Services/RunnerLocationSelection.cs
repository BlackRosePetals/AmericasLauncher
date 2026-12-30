// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using AmericasLauncher.Models;

namespace AmericasLauncher.Services;

// The locations dialog accepts either an individual installation or the shared
// runners folder. Resolve the latter using the same layout as a fresh install.
internal static class RunnerLocationSelection
{
    internal static string? SharedFolder(string selected, string? configuredRoot, RunnerLocationTarget target)
    {
        if (!RunnerInstallPaths.IsValid(selected)) return null;
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(selected));
        var isShared = Path.GetFileName(root).Equals("Runners", StringComparison.OrdinalIgnoreCase)
            || (RunnerInstallPaths.IsValid(configuredRoot) && root.Equals(
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(configuredRoot!)), StringComparison.OrdinalIgnoreCase));
        if (!isShared) return null;

        var key = target.Key;
        var id = key.Split(':')[0];
        if (string.IsNullOrWhiteSpace(id) || id is "." or ".." || Path.GetFileName(id) != id || Path.IsPathRooted(id)) return null;
        string? relative = target.Cnf switch
        {
            CnfRunner.Original => "CNF-Larp",
            CnfRunner.Community => "CNF-Larp-Community",
            CnfRunner.Amd => "CNF-Larp-AMD",
            CnfRunner.Gimzzy => "gimzzylarp",
            _ => key switch
            {
                RunnerIds.Bogdy => "VIctoryBogdy",
                RunnerInstallPaths.BogdyNvidiaKey => "victory-bogdy-n",
                RunnerIds.Suspect => "Suspect",
                RunnerIds.Coroq => "coroq",
                RunnerIds.WingVIn => "wingvin",
                RunnerIds.Tequila => "tequila-n",
                RunnerIds.FoxHound => "foxhound",
                RunnerIds.MiniXs => "minixs",
                RunnerIds.Lmb => "larp-more-better",
                RunnerIds.Darner => "darner",
                RunnerIds.ReVictory => "revictory",
                RunnerIds.Vodka => "vodka",
                RunnerIds.VodkaContinued => "vodka-continued",
                _ when key.Equals(id + ":source", StringComparison.OrdinalIgnoreCase)
                    => Path.Combine("sources", id),
                _ when key.Equals(id + ":release", StringComparison.OrdinalIgnoreCase)
                    => Path.Combine("releases", id),
                _ => null
            }
        };
        if (relative == null) return null;

        // Prefer a matching installation already inside this root. In particular, older
        // packages may use <runner>\Home instead of the current default layout.
        bool Inside(string path) => RunnerInstallPaths.IsValid(path) && RunnerStoragePolicy.AtOrUnder(path, root)
            && !Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)).Equals(root, StringComparison.OrdinalIgnoreCase);
        if (Inside(target.Folder) && RunnerDirectoryDiscovery.Matches(target.Folder, target)) return target.Folder;
        var preferred = Path.Combine(root, relative);
        var candidates = new List<string> { preferred };
        if (!key.Contains(':'))
        {
            var legacy = Path.Combine(root, key);
            candidates.Add(legacy);
            candidates.Add(Path.Combine(legacy, "Home"));
        }
        var matches = candidates.Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(path => RunnerDirectoryDiscovery.Matches(path, target)).ToArray();
        if (matches.Length > 1)
            throw new IOException("More than one matching installation was found. Choose the exact runner folder.");
        return matches.Length == 1 ? matches[0] : preferred;
    }
}

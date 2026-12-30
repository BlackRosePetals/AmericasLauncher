// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using AmericasLauncher.Models;
using AmericasLauncher.Services;
using static StorageFixture;

// A shared parent containing Darner is not itself a runner installation.
// The previous overlap check rejected it before resolving the runner's own folder.
internal static class RunnerLocationSelectionChecks
{
    internal static void Run()
    {
        using var f = new StorageFixture();
        var root = f.At("Runners");
        var outside = f.At("old");
        RunnerLocationTarget Target(string key, string[] markers) => new(key, key, outside, markers);
        string? Pick(string folder, RunnerLocationTarget target, string? configured = null) =>
            RunnerLocationSelection.SharedFolder(folder, configured, target);

        f.Put(Path.Combine(root, "Darner", "darner.exe"));
        var bogdy = Target(RunnerIds.Bogdy, ["victory-amd.exe"]);
        var suspect = Target(RunnerIds.Suspect, []);
        var vodka = Target(RunnerIds.Vodka, ["vodka.exe"]);
        Check(Pick(root, bogdy) == Path.Combine(root, "VIctoryBogdy")
            && Pick(root, suspect) == Path.Combine(root, "Suspect")
            && Pick(root, vodka) == Path.Combine(root, "vodka"),
            "shared Runners parent resolves separate Bogdy, Suspect and Vodka folders beside Darner");
        Check(Pick(Path.Combine(root, "Suspect"), suspect) == null
            && Pick(f.At("individual"), bogdy) == null,
            "individual folder selections remain unchanged");
        Check(WingVInService.Dir == Path.Combine(f.Config.CustomRunnersDir, "wingvin")
            && f.Paths.WingVInRoot == WingVInService.Dir
            && Pick(root, Target(RunnerIds.WingVIn, ["WingVIn.exe"])) == Path.Combine(root, "wingvin"),
            "WingVIn uses the shared root and can be selected");
        var customRoot = f.At("My library");
        Check(Pick(customRoot, bogdy, customRoot) == Path.Combine(customRoot, "VIctoryBogdy"),
            "a configured shared root can have any name");
        var source = Target(RunnerInstallPaths.SourceKey(RunnerIds.VodkaRdna), ["victory.exe"]);
        var release = Target(RunnerInstallPaths.ReleaseKey(RunnerIds.VodkaRdna), ["victory.exe"]);
        Check(Pick(root, source) == Path.Combine(root, "sources", "vodka-rdna")
            && Pick(root, release) == Path.Combine(root, "releases", "vodka-rdna"),
            "source and release use separate standard directories");
        Check(Pick(root, Target("../escape:source", [])) == null
            && Pick(root, Target(@"safe:..\..\escape:source", [])) == null
            && Pick(root, Target("unknown", [])) == null, "unknown or unsafe keys are not resolved");

        var legacy = Path.Combine(root, "victory-bogdy");
        f.Put(Path.Combine(legacy, "Home", "victory-amd.exe"));
        Check(Pick(root, bogdy) == Path.Combine(legacy, "Home"),
            "an existing matching legacy Home is offered");
        f.Put(Path.Combine(root, "VIctoryBogdy", "victory-amd.exe"));
        var ambiguous = false;
        try { Pick(root, bogdy); } catch (IOException) { ambiguous = true; }
        Check(ambiguous, "multiple matching installations require an exact selection");
        var current = bogdy with { Folder = Path.Combine(legacy, "Home") };
        Check(Pick(root, current) == current.Folder, "the current matching installation takes precedence");
        Check(File.Exists(Path.Combine(root, "Darner", "darner.exe")),
            "selecting a shared folder leaves sibling files untouched");
    }
}

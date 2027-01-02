// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Windows;
using AmericasLauncher.Services;

namespace AmericasLauncher;

/// <summary>
/// Converts standard runner saves (Vodka / Suspect / LMB / Shared saves / Backup History)
/// into CNF v2's GameSave layout on first install:
///   %LOCALAPPDATA%\cnf\GameSave\000900002C4E0001\scid-00000000-0000-0000-0000-00007952987a\&lt;hash&gt;\v1\{0, 1, manifest}
/// The save data blobs (0 and 1) are copied byte-for-byte; only the directory path and
/// the 66-byte manifest (adding u32 count=2 and Header-&gt;Data blob order) differ.
/// </summary>
public partial class MainWindow
{
    private const string CnfV2SaveRootUser = "000900002C4E0001";
    private const string CnfV2SaveScid = "scid-00000000-0000-0000-0000-00007952987a";

    private void OfferCnfV2SaveImportOnFirstInstall(string cnfDir, Action<string>? log = null)
    {
        var gameSaveDir = Path.Combine(cnfDir, "GameSave", CnfV2SaveRootUser, CnfV2SaveScid);
        if (Directory.Exists(gameSaveDir) && Directory.EnumerateFiles(gameSaveDir, "*", SearchOption.AllDirectories).Any())
            return; // User already has CNF v2 saves; never overwrite automatically.

        var saves = CollectAvailableBackupSaves();
        if (saves.Count == 0) return;

        var answer = LocBox.Show(
            "Would you like to import your save from another runner into CNF?\n\n" +
            "Your save files (0 and 1) will be copied unchanged into CNF's GameSave folder format.",
            "CNF - Import Save",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;

        var picked = PickFirstInstallSave("CNF", saves);
        if (picked == null) return;

        var zipPath = picked.Value.Store.PathOf(picked.Value.Entry);
        try
        {
            var imported = ImportBackupZipIntoCnfV2(zipPath, gameSaveDir);
            var msg = imported > 0
                ? $"Imported {imported} save container(s) into {gameSaveDir}."
                : "No compatible save containers (SARC*/hash) were found in the selected backup.";
            log?.Invoke(msg);
            LocBox.Show(msg, "CNF - Import Save", MessageBoxButton.OK,
                imported > 0 ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            var err = "Could not import save into CNF: " + ex.Message;
            log?.Invoke("[!!] " + err);
            LocBox.Show(err, "CNF - Import Save", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>
    /// Manual "Transfer your save" button on the Original CNF card.
    /// Copies (never moves) a selected backup save into CNF v2's GameSave layout.
    /// </summary>
    private void CnfTransferSave_Click(object sender, RoutedEventArgs e)
    {
        var saves = CollectAvailableBackupSaves();
        if (saves.Count == 0)
        {
            LocBox.Show(
                "No backup saves were found in Backup History or Shared Saves.\n\n" +
                "Create a backup from the Saves page first, then try again.",
                "Original CNF - Transfer your save",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        var picked = PickFirstInstallSave("Original CNF", saves);
        if (picked == null) return;

        var gameSaveDir = Path.Combine(CnfOriginalFolder, "GameSave", CnfV2SaveRootUser, CnfV2SaveScid);
        var zipPath = picked.Value.Store.PathOf(picked.Value.Entry);
        var title = string.IsNullOrWhiteSpace(picked.Value.Entry.Title) ? "Save" : picked.Value.Entry.Title;
        try
        {
            var imported = ImportBackupZipIntoCnfV2(zipPath, gameSaveDir);
            if (imported > 0)
            {
                var msg = $"Copied \"{title}\" ({imported} save container(s)) into:\n{gameSaveDir}\n\n" +
                          "Your original save was left untouched. When you launch Original CNF, choose it from Load Game.";
                LocBox.Show(msg, "Original CNF - Transfer your save", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else
            {
                LocBox.Show(
                    "No compatible save containers (SARC*/hash) were found in the selected backup.",
                    "Original CNF - Transfer your save",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }
        catch (Exception ex)
        {
            var err = "Could not copy save into Original CNF: " + ex.Message;
            LocBox.Show(err, "Original CNF - Transfer your save", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private static int ImportBackupZipIntoCnfV2(string zipPath, string gameSaveScidDir)
    {
        var tmp = Path.Combine(Path.GetTempPath(), "cnf-save-import-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmp);
        try
        {
            ZipFile.ExtractToDirectory(zipPath, tmp, overwriteFiles: true);
            return ConvertSavesTreeToCnfV2(tmp, gameSaveScidDir);
        }
        finally
        {
            try { if (Directory.Exists(tmp)) Directory.Delete(tmp, recursive: true); } catch { }
        }
    }

    /// <summary>
    /// Walks an extracted save backup directory, finds every &lt;CONTAINER&gt;~&lt;16-hex-hash&gt; folder,
    /// picks its highest v&lt;N&gt; revision, copies blobs 0 &amp; 1 unchanged, and writes CNF v2's manifest.
    /// </summary>
    private static int ConvertSavesTreeToCnfV2(string sourceRoot, string gameSaveScidDir)
    {
        Directory.CreateDirectory(gameSaveScidDir);
        var count = 0;

        foreach (var dir in Directory.EnumerateDirectories(sourceRoot, "*~*", SearchOption.AllDirectories))
        {
            var folderName = Path.GetFileName(dir);
            var tilde = folderName.IndexOf('~');
            if (tilde <= 0 || tilde >= folderName.Length - 1) continue;

            var container = folderName[..tilde];
            var hash = folderName[(tilde + 1)..];
            if (string.IsNullOrWhiteSpace(container) || string.IsNullOrWhiteSpace(hash)) continue;

            // Pick the newest/highest v<N> subfolder (falling back to the container folder itself).
            var bestRev = Directory.EnumerateDirectories(dir, "v*")
                .Select(d =>
                {
                    var nStr = Path.GetFileName(d)[1..];
                    return int.TryParse(nStr, out var n) ? (Dir: d, Rev: n) : (Dir: d, Rev: -1);
                })
                .Where(x => x.Rev >= 0)
                .OrderByDescending(x => x.Rev)
                .Select(x => x.Dir)
                .FirstOrDefault() ?? dir;

            var blob0 = Path.Combine(bestRev, "0");
            var blob1 = Path.Combine(bestRev, "1");
            if (!File.Exists(blob0) && !File.Exists(blob1)) continue;

            var destV1 = Path.Combine(gameSaveScidDir, hash, "v1");
            Directory.CreateDirectory(destV1);

            if (File.Exists(blob0)) File.Copy(blob0, Path.Combine(destV1, "0"), overwrite: true);
            if (File.Exists(blob1)) File.Copy(blob1, Path.Combine(destV1, "1"), overwrite: true);

            // CNF v2 manifest format (66 bytes for SARC0000):
            //   u32 len + container
            //   u32 len + container
            //   u32 count (2)
            //   u32 len + "Save Game Header"
            //   u32 len + "Save Game Data"
            var manifestPath = Path.Combine(destV1, "manifest");
            WriteCnfV2Manifest(manifestPath, container, File.Exists(blob0), File.Exists(blob1));
            count++;
        }

        return count;
    }

    private static void WriteCnfV2Manifest(string path, string container, bool hasBlob0, bool hasBlob1)
    {
        var blobs = new List<string>();
        if (hasBlob0) blobs.Add("Save Game Header");
        if (hasBlob1) blobs.Add("Save Game Data");

        using var fs = File.Create(path);
        using var bw = new BinaryWriter(fs, Encoding.UTF8, leaveOpen: false);

        void WriteStr(string s)
        {
            var bytes = Encoding.UTF8.GetBytes(s);
            bw.Write((uint)bytes.Length);
            bw.Write(bytes);
        }

        WriteStr(container);
        WriteStr(container);
        bw.Write((uint)blobs.Count);
        foreach (var b in blobs) WriteStr(b);
    }
}

using LiveBackdrop.Core.Diagnostics;

namespace LiveBackdrop.Core.Updates;

/// <summary>
/// Puts a downloaded version in place of the running one. Run by the new copy
/// (from its staging folder) once the old one has exited. Files that are still
/// in use, such as the camera driver loaded by a meeting app, can't be
/// overwritten but can be renamed: those are moved aside as "*.old" and
/// removed on a later start.
/// </summary>
public static class UpdateInstaller
{
    public const string OldSuffix = ".lbold";

    /// <summary>Copies every file from <paramref name="source"/> into <paramref name="target"/>. Returns how many were moved aside.</summary>
    public static int Apply(string source, string target, ILogger? log = null)
    {
        log ??= NullLogger.Instance;
        source = Path.GetFullPath(source);
        target = Path.GetFullPath(target);
        if (string.Equals(source, target, StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Source and target are the same folder.");
        int movedAside = 0;
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(source, file);
            var dest = Path.Combine(target, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            try { File.Copy(file, dest, overwrite: true); }
            catch (IOException) when (File.Exists(dest))
            {
                // In use: Windows lets a loaded file be renamed, then the new one takes its name.
                var aside = dest + OldSuffix;
                for (int i = 1; File.Exists(aside); i++) aside = dest + OldSuffix + i;
                File.Move(dest, aside);
                File.Copy(file, dest);
                movedAside++;
                log.Info($"Update: {rel} was in use; the old copy is now {Path.GetFileName(aside)}.");
            }
        }
        return movedAside;
    }

    /// <summary>Deletes files moved aside by earlier updates (those no longer in use).</summary>
    public static void CleanUp(string folder, ILogger? log = null)
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(folder, "*" + OldSuffix + "*", SearchOption.AllDirectories))
            {
                try { File.Delete(f); } catch { /* still loaded somewhere; next time */ }
            }
        }
        catch (Exception ex) { (log ?? NullLogger.Instance).Warn("Couldn't tidy up after an update: " + ex.Message); }
    }

    /// <summary>Whether this folder can be updated in place (a writable folder, not a read-only install).</summary>
    public static bool CanWrite(string folder)
    {
        try
        {
            var probe = Path.Combine(folder, ".lbwrite-" + Guid.NewGuid().ToString("N")[..8]);
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return true;
        }
        catch { return false; }
    }
}

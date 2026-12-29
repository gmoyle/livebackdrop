namespace LiveBackdrop.Core.Segmentation;

/// <summary>
/// Folders where Core ML keeps the model as it prepared it, one for each picture size, so the
/// next start takes a fraction of the time. Only ever a shortcut: whatever is wrong with a folder,
/// it's thrown away and the model is prepared again.
/// </summary>
internal sealed class PreparedModels
{
    private const string ReadyMark = "ready";
    private static readonly object Gate = new(); // one at a time, so nothing reads a folder that's still being written
    private readonly string _root;
    private readonly int _keep;

    /// <param name="parent">Holds nothing but these folders.</param>
    /// <param name="version">What the prepared files depend on. Those of any other version are deleted.</param>
    /// <param name="keep">How many sizes to keep. Each is about 30 MB.</param>
    public PreparedModels(string parent, string version, int keep = 8)
    {
        _root = Path.Combine(parent, version);
        _keep = keep;
        lock (Gate)
            foreach (var old in Folders(parent))
                if (Path.GetFileName(old) != version) Delete(old);
    }

    /// <summary>Loads with the folder for this size, or with null (no folder) if that doesn't work.</summary>
    public T Load<T>(string size, Func<string?, T> load)
    {
        lock (Gate)
        {
            var dir = Path.Combine(_root, size);
            var ready = Path.Combine(dir, ReadyMark);
            T result;
            try
            {
                // Without its mark it was never finished, or it took the app down with it last time.
                if (File.Exists(ready)) File.Delete(ready);
                else Delete(dir);
                Directory.CreateDirectory(dir);
                result = load(dir);
            }
            catch (Exception)
            {
                Delete(dir);
                return load(null);
            }
            try
            {
                File.WriteAllText(ready, "");
                foreach (var old in Folders(_root).Where(d => d != dir).OrderByDescending(d => File.GetLastWriteTimeUtc(Path.Combine(d, ReadyMark))).Skip(_keep - 1))
                    Delete(old);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // prepared again next time
            return result;
        }
    }

    /// <summary>Throws away a size that loaded but didn't work.</summary>
    public void Forget(string size)
    {
        lock (Gate) Delete(Path.Combine(_root, size));
    }

    private static string[] Folders(string dir)
    {
        try { return Directory.Exists(dir) ? Directory.GetDirectories(dir) : Array.Empty<string>(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Array.Empty<string>(); }
    }

    private static void Delete(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}

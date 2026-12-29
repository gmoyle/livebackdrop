using LiveBackdrop.Core.Segmentation;

namespace LiveBackdrop.Core.Tests;

public sealed class PreparedModelsTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("lb-prepared").FullName;
    public void Dispose() => Directory.Delete(_dir, recursive: true);

    /// <summary>Stands in for Core ML: says whether it found what it wrote before.</summary>
    private static string Prepare(string? dir)
    {
        if (dir is null) return "without";
        var file = Path.Combine(dir, "model");
        if (File.Exists(file)) return "kept";
        File.WriteAllText(file, "");
        return "new";
    }

    [Fact]
    public void Each_size_is_prepared_once()
    {
        Assert.Equal("new", new PreparedModels(_dir, "v1").Load("512x288", Prepare));
        var later = new PreparedModels(_dir, "v1");
        Assert.Equal("kept", later.Load("512x288", Prepare));
        Assert.Equal("new", later.Load("256x144", Prepare));
        Assert.Equal("kept", later.Load("512x288", Prepare));
    }

    [Fact]
    public void A_folder_that_fails_is_replaced()
    {
        var p = new PreparedModels(_dir, "v1");
        p.Load("a", Prepare);
        Assert.Equal("without", p.Load("a", d => d is null ? "without" : throw new InvalidOperationException("damaged")));
        Assert.Equal("new", p.Load("a", Prepare));
        p.Forget("a");
        Assert.Equal("new", p.Load("a", Prepare));
    }

    [Fact]
    public void One_that_was_never_finished_is_not_used()
    {
        // As left by an app that ended while loading.
        Prepare(Directory.CreateDirectory(Path.Combine(_dir, "v1", "a")).FullName);
        Assert.Equal("new", new PreparedModels(_dir, "v1").Load("a", Prepare));
        // The mark is gone while it's loading, so a crash then counts as unfinished too.
        new PreparedModels(_dir, "v1").Load("a", d => { Assert.False(File.Exists(Path.Combine(d!, "ready"))); return ""; });
    }

    [Fact]
    public void Other_versions_and_the_longest_unused_sizes_go()
    {
        new PreparedModels(_dir, "v1").Load("a", Prepare);
        var p = new PreparedModels(_dir, "v2", keep: 2);
        Assert.False(Directory.Exists(Path.Combine(_dir, "v1")));
        p.Load("a", Prepare);
        p.Load("b", Prepare);
        File.SetLastWriteTimeUtc(Path.Combine(_dir, "v2", "a", "ready"), DateTime.UtcNow.AddHours(-2));
        File.SetLastWriteTimeUtc(Path.Combine(_dir, "v2", "b", "ready"), DateTime.UtcNow.AddHours(-1));
        p.Load("c", Prepare);
        Assert.Equal(new[] { "b", "c" }, Directory.GetDirectories(Path.Combine(_dir, "v2")).Select(Path.GetFileName).Order());
    }

    [Fact]
    public void Nowhere_to_write_still_loads()
    {
        var file = Path.Combine(_dir, "file");
        File.WriteAllText(file, "");
        Assert.Equal("without", new PreparedModels(file, "v1").Load("a", Prepare));
    }
}

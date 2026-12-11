using IisOps.Core;
using IisOps.Web;
using Xunit;

namespace IisOps.Web.Tests;

public class UploadLayoutTests
{
    [Fact]
    public async Task BatchKeepsFilesAtTheRootAndOneManifest()
    {
        var root = Path.Combine(Path.GetTempPath(), "iisops-upload-" + Guid.NewGuid().ToString("N"));
        using var log = new FileLog(Path.Combine(root, "logs"));
        var store = new UploadStore(Path.Combine(root, "files"), 8, 1024 * 1024, TimeSpan.FromDays(1), log);
        var batch = store.NewBatch().ToString(System.Globalization.CultureInfo.InvariantCulture);
        var first = store.Create("deployments.html.br", 4, "a@b.c", batch, "deployments.html.br", out var error);
        Assert.Null(error);
        var second = store.Create("app.js", 4, "a@b.c", batch, "js/app.js", out error);
        Assert.Null(error);
        Assert.Null(await store.WriteChunkAsync(first.Id, 0, new MemoryStream("abcd"u8.ToArray()), CancellationToken.None));
        Assert.Null(await store.WriteChunkAsync(second.Id, 0, new MemoryStream("efgh"u8.ToArray()), CancellationToken.None));
        var placed = store.Complete(first.Id, out error);
        Assert.Null(error);
        Assert.NotNull(store.Complete(second.Id, out error));
        Assert.Null(error);

        var folder = Path.Combine(root, "files", batch);
        Assert.Equal(Path.Combine(folder, "deployments.html.br"), placed);
        Assert.True(File.Exists(Path.Combine(folder, "js", "app.js")));
        Assert.True(File.Exists(Path.Combine(folder, "upload.json")));
        Assert.DoesNotContain(Directory.GetDirectories(folder), item => Path.GetFileName(item) != "js");
        var read = UploadBatch.Read(folder);
        Assert.Equal(2, read.Count);
        Assert.Equal(folder, UploadBatch.RootOf(placed));
        Assert.Contains("\"Files\"", File.ReadAllText(Path.Combine(folder, "upload.json")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ChunksCanArriveOutOfOrder()
    {
        var root = Path.Combine(Path.GetTempPath(), "iisops-upload-" + Guid.NewGuid().ToString("N"));
        using var log = new FileLog(Path.Combine(root, "logs"));
        var store = new UploadStore(Path.Combine(root, "files"), 64 * 1024, 1024 * 1024, TimeSpan.FromDays(1), log);
        var batch = store.NewBatch().ToString(System.Globalization.CultureInfo.InvariantCulture);
        var head = new byte[64 * 1024];
        head[0] = (byte)'a';
        var tail = "ij"u8.ToArray();
        var ticket = store.Create("a.txt", head.Length + tail.Length, "a@b.c", batch, "a.txt", out var error);
        Assert.Null(error);
        Assert.Null(await store.WriteChunkAsync(ticket.Id, 1, new MemoryStream(tail), CancellationToken.None));
        Assert.Null(await store.WriteChunkAsync(ticket.Id, 0, new MemoryStream(head), CancellationToken.None));
        var placed = store.Complete(ticket.Id, out error);
        Assert.Null(error);
        var merged = File.ReadAllBytes(placed!);
        Assert.Equal(head.Length + tail.Length, merged.Length);
        Assert.Equal((byte)'a', merged[0]);
        Assert.Equal((byte)'i', merged[^2]);
        Assert.Equal((byte)'j', merged[^1]);
    }
}

using System.IO.Compression;
using IisOps.Core;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace IisOps.Web.Tests;

public class PackageDownloadTests
{
    [Fact]
    public async Task BundledZipKeepsSizesInTheLocalHeader()
    {
        var root = Path.Combine(Path.GetTempPath(), "iisops-zip-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root, "a.txt"), "alpha");
            Directory.CreateDirectory(Path.Combine(root, "sub"));
            await File.WriteAllTextAsync(Path.Combine(root, "sub", "b.txt"), "beta");
            var row = new DeploymentRow(1, "a@b.c", "Demo", "Backend", root, root, true, 2, 1, DateTimeOffset.Parse("2026-11-23T04:05:01Z"));
            var result = PackageFiles.Download(row);
            var buffer = new MemoryStream();
            var http = new DefaultHttpContext();
            http.RequestServices = new ServiceCollection().AddLogging().BuildServiceProvider();
            http.Response.Body = new UnseekableStream(buffer);

            await result.ExecuteAsync(http);

            Assert.True(buffer.Length > 30);
            buffer.Position = 0;
            var header = new byte[30];
            Assert.Equal(30, buffer.Read(header, 0, 30));
            Assert.Equal(0x04034b50, BitConverter.ToInt32(header, 0));
            var flags = BitConverter.ToUInt16(header, 6);
            Assert.Equal(0, flags & 0x08);

            buffer.Position = 0;
            using var zip = new ZipArchive(buffer, ZipArchiveMode.Read, leaveOpen: true);
            Assert.Equal(2, zip.Entries.Count);
            var entry = zip.GetEntry("a.txt");
            Assert.NotNull(entry);
            using var reader = new StreamReader(entry.Open());
            Assert.Equal("alpha", await reader.ReadToEndAsync());
            Assert.NotNull(zip.GetEntry("sub/b.txt"));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    private sealed class UnseekableStream : Stream
    {
        private readonly Stream _inner;

        public UnseekableStream(Stream inner) => _inner = inner;

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => _inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => _inner.Write(buffer, offset, count);
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => _inner.WriteAsync(buffer, offset, count, cancellationToken);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) => _inner.WriteAsync(buffer, cancellationToken);
    }
}

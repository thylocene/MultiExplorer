using System.Text;

namespace MultiExplorer.Tests;

public sealed class SmallTextPreviewTests
{
    [Theory]
    [InlineData(".py")]
    [InlineData(".mjs")]
    [InlineData(".diff")]
    [InlineData(".jsonl")]
    public async Task LargerCodeFiles_AreReadableBeforeSyntaxRendererStartup(string extension)
    {
        string root = Directory.CreateTempSubdirectory("MultiExplorer.LargerText.Tests.").FullName;
        try
        {
            string path = Path.Combine(root, "sample" + extension);
            string content = string.Concat(Enumerable.Repeat("Preview text: café 日本語 😀\n", 4000));
            Assert.True(Encoding.UTF8.GetByteCount(content) > 64 * 1024);
            await File.WriteAllTextAsync(path, content);
            Assert.Equal(content, await SmallTextPreview.TryReadAsync(path));
            using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Theory]
    [InlineData("utf8")]
    [InlineData("utf8-bom")]
    [InlineData("utf16")]
    [InlineData("utf16-be")]
    [InlineData("utf32")]
    [InlineData("utf32-be")]
    public async Task SmallBuildFile_PreservesUnicodeAndNeverLocksOrChangesTheSource(string encodingName)
    {
        string root = Directory.CreateTempSubdirectory("MultiExplorer.SmallText.Tests.").FullName;
        try
        {
            string path = Path.Combine(root, "Directory.Build.props");
            const string content = "<Project>\r\n  <!-- café 日本語 😀 -->\r\n</Project>\r\n";
            Encoding encoding = encodingName switch
            {
                "utf8" => new UTF8Encoding(false),
                "utf8-bom" => new UTF8Encoding(true),
                "utf16" => Encoding.Unicode,
                "utf16-be" => Encoding.BigEndianUnicode,
                "utf32" => Encoding.UTF32,
                _ => new UTF32Encoding(true, true),
            };
            await File.WriteAllTextAsync(path, content, encoding);
            byte[] original = await File.ReadAllBytesAsync(path);
            Assert.Equal(content, await SmallTextPreview.TryReadAsync(path));
            Assert.Equal(original, await File.ReadAllBytesAsync(path));
            File.Delete(path);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Theory]
    [InlineData("large")]
    [InlineData("long-line")]
    [InlineData("binary")]
    [InlineData("invalid-utf8")]
    [InlineData("rich-text")]
    [InlineData("html")]
    [InlineData("markdown")]
    public async Task UnsuitableContent_RemainsWithTheFullRenderer(string kind)
    {
        string root = Directory.CreateTempSubdirectory("MultiExplorer.SmallText.Tests.").FullName;
        try
        {
            string extension = kind switch { "rich-text" => ".rtf", "html" => ".html", "markdown" => ".md", _ => ".props" };
            string path = Path.Combine(root, "sample" + extension);
            byte[] bytes = kind switch
            {
                "large" => new byte[SmallTextPreview.MaximumBytes + 1],
                "long-line" => Encoding.UTF8.GetBytes(new string('x', 4097)),
                "binary" => [0x41, 0x00, 0x42],
                "invalid-utf8" => [0x41, 0xFF, 0x42],
                _ => Encoding.UTF8.GetBytes("Formatted document"),
            };
            await File.WriteAllBytesAsync(path, bytes);
            Assert.Null(await SmallTextPreview.TryReadAsync(path));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task CancelledRead_PropagatesCancellation()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SmallTextPreview.TryReadAsync("sample.props", cancelled.Token));
    }
}

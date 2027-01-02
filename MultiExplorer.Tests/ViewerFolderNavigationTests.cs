namespace MultiExplorer.Tests;

public sealed class ViewerFolderNavigationTests
{
    [Fact]
    public void FolderFiles_UseNaturalOrderAndSkipHiddenFiles()
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("MultiExplorer.ViewerNavigation.");
        try
        {
            foreach (string name in new[] { "img10.jpg", "img2.png", "notes.cs", "Readme.md", "img1.jpeg" })
                File.WriteAllText(Path.Combine(root.FullName, name), name);
            string hidden = Path.Combine(root.FullName, "hidden.jpg");
            File.WriteAllText(hidden, "hidden");
            File.SetAttributes(hidden, FileAttributes.Hidden);
            Directory.CreateDirectory(Path.Combine(root.FullName, "folder.jpg"));

            string[] pictures = BundledFileViewerSession.ListFolderFiles(root.FullName, picturesOnly: true)
                .Select(Path.GetFileName).ToArray()!;
            Assert.Equal(["img1.jpeg", "img2.png", "img10.jpg"], pictures);

            string[] all = BundledFileViewerSession.ListFolderFiles(root.FullName, picturesOnly: false)
                .Select(Path.GetFileName).ToArray()!;
            Assert.Equal(["img1.jpeg", "img2.png", "img10.jpg", "notes.cs", "Readme.md"], all);
        }
        finally { root.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("photo.JPG", true)]
    [InlineData("scan.tiff", true)]
    [InlineData("phone.heic", true)]
    [InlineData("Program.cs", false)]
    [InlineData("document.pdf", false)]
    public void Pictures_AreRecognisedByExtension(string name, bool expected) =>
        Assert.Equal(expected, BundledFileViewerSession.IsPicture(name));
}

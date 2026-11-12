namespace MultiExplorer.Tests;

[Collection("MainForm startup")]
public sealed class ContextCopyPathTests
{
    [Theory]
    [InlineData("file")]
    [InlineData("folder")]
    [InlineData("multiple")]
    public async Task CopyAsPath_CopiesSelectedFileAndFolderPathsWithoutQuotes(string selection)
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("MultiExplorer.CopyAsPath.");
        try
        {
            string file = Path.Combine(root.FullName, "Résumé document.txt");
            string folder = Directory.CreateDirectory(Path.Combine(root.FullName, "Folder with spaces")).FullName;
            await File.WriteAllTextAsync(file, "Clipboard path test");
            string[] paths = selection switch
            {
                "file" => [file],
                "folder" => [folder],
                _ => [file, folder],
            };
            await PanelInitialLoadingTests.RunOnStaAsync(_ =>
            {
                IDataObject? previous = Clipboard.GetDataObject();
                try
                {
                    Clipboard.SetText("Original clipboard");
                    Assert.False(PanelView.TryCopyContextMenuPaths("copy", paths));
                    Assert.Equal("Original clipboard", Clipboard.GetText());
                    Assert.True(PanelView.TryCopyContextMenuPaths("CopyAsPath", paths));
                    Assert.Equal(string.Join(Environment.NewLine, paths), Clipboard.GetText());
                    Assert.DoesNotContain('"', Clipboard.GetText());
                    Assert.True(PanelView.TryCopyContextMenuPaths("copyaspath", []));
                    Assert.Equal(string.Join(Environment.NewLine, paths), Clipboard.GetText());
                }
                finally
                {
                    if (previous is not null) Clipboard.SetDataObject(previous, copy: true);
                    else Clipboard.Clear();
                }
                return Task.CompletedTask;
            });
        }
        finally { root.Delete(recursive: true); }
    }
}

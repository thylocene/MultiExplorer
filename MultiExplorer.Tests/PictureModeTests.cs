namespace MultiExplorer.Tests;

public sealed class PictureModeTests
{
    [Fact]
    public void Layout_KeepsWidthAndAspectAndFillsTheShortestColumn()
    {
        // Tall, wide, square, then a tile that must go under the wide one.
        float[] aspects = [2f, 0.5f, 1f, 1f];
        PictureModeLayout.Result layout = PictureModeLayout.Compute(aspects, clientWidth: 3 * 100 + 4 * 6, tileWidth: 100, gap: 6);

        Assert.Equal(3, layout.ColumnCount);
        Assert.All(layout.Tiles, tile => Assert.Equal(100, tile.Width));
        Assert.Equal([200, 50, 100, 100], layout.Tiles.Select(tile => tile.Height));
        Assert.Equal([0, 1, 2, 1], layout.Columns);
        // 6px gaps around and between tiles.
        Assert.Equal(6, layout.Tiles[0].Top);
        Assert.Equal(layout.Tiles[0].Right + 6, layout.Tiles[1].Left);
        Assert.Equal(layout.Tiles[1].Bottom + 6, layout.Tiles[3].Top);
        Assert.Equal(6 + 200 + 6, layout.ContentHeight);
    }

    [Theory]
    [InlineData(50, 1)]
    [InlineData(99 + 12, 1)]
    [InlineData(2 * 100 + 3 * 6, 2)]
    [InlineData(2 * 100 + 3 * 6 - 1, 1)]
    public void Layout_FitsAsManyColumnsAsTheWidthAllows(int clientWidth, int expected) =>
        Assert.Equal(expected, PictureModeLayout.Compute([1f, 1f, 1f], clientWidth, 100, 6).ColumnCount);

    [Fact]
    public void Layout_ClampsExtremeAspectRatios()
    {
        PictureModeLayout.Result layout = PictureModeLayout.Compute([100f, 0.001f, float.NaN], 400, 100, 6);
        Assert.Equal([400, 20, 100], layout.Tiles.Select(tile => tile.Height));
    }

    [Fact]
    public void Layout_FindsTheTileAboveAndBelowInTheSameColumn()
    {
        PictureModeLayout.Result layout = PictureModeLayout.Compute([1f, 1f, 1f, 1f, 1f, 1f], 2 * 100 + 3 * 6, 100, 6);
        int below = PictureModeLayout.Vertical(layout, 0, down: true);
        Assert.Equal(layout.Columns[0], layout.Columns[below]);
        Assert.True(layout.Tiles[below].Top > layout.Tiles[0].Top);
        Assert.Equal(0, PictureModeLayout.Vertical(layout, below, down: false));
        Assert.Equal(-1, PictureModeLayout.Vertical(layout, 0, down: false));
    }

    [Fact]
    public void FitWithin_PreservesTheImageAspectRatio()
    {
        Rectangle fitted = PictureModeView.FitWithin(new Size(400, 200), new Rectangle(10, 10, 100, 100));
        Assert.Equal(new Rectangle(10, 35, 100, 50), fitted);
    }

    [Fact]
    public void NonPictureTiles_ShowNamesWithoutHover()
    {
        var folder = new PictureTile(@"C:\Temp\Album", "Album", true, false, 1f, true);
        var document = new PictureTile(@"C:\Temp\notes.txt", "notes.txt", false, false, 1f, true);
        var picture = new PictureTile(@"C:\Temp\photo.jpg", "photo.jpg", false, true, 1f, true);

        Assert.True(PictureModeView.ShouldAlwaysShowName(folder));
        Assert.True(PictureModeView.ShouldAlwaysShowName(document));
        Assert.False(PictureModeView.ShouldAlwaysShowName(picture));
    }

    [Theory]
    [InlineData(96, 128)]
    [InlineData(200, 256)]
    [InlineData(512, 512)]
    [InlineData(3000, 1024)]
    public void Thumbnails_UseSizeBuckets(int side, int bucket) =>
        Assert.Equal(bucket, PictureModeView.ThumbnailBucket(side));

    [Theory]
    [InlineData(new[] { @"C:\Temp\a.jpg" }, @"C:\Temp\test", 0, DragDropEffects.Move)]
    [InlineData(new[] { @"C:\Temp\a.jpg" }, @"C:\Temp\test", 8, DragDropEffects.Copy)]
    [InlineData(new[] { @"C:\Temp\a.jpg" }, @"D:\Photos", 0, DragDropEffects.Copy)]
    [InlineData(new[] { @"C:\Temp\a.jpg" }, @"C:\Temp", 0, DragDropEffects.None)]
    [InlineData(new[] { @"C:\Temp\test" }, @"C:\Temp\test", 0, DragDropEffects.None)]
    [InlineData(new[] { @"C:\Temp\test" }, @"C:\Temp\test\inner", 8, DragDropEffects.None)]
    public void Drop_IntoAFolderTileCopiesOrMovesAndRejectsSelfDrops(
        string[] paths, string destination, int keyState, DragDropEffects expected) =>
        Assert.Equal(expected, PictureModeView.ChooseDropEffect(paths, destination, keyState,
            DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link));

    [Fact]
    public void Preferences_RememberFoldersAndClampTheTileWidth()
    {
        var settings = new AppSettings();
        int saves = 0;
        var preferences = new PictureModePreferences(settings, _ => saves++);

        preferences.SetFolder(@"C:\Photos\", enabled: true);
        Assert.True(preferences.IsEnabled(@"c:\photos"));
        preferences.SetFolder(@"C:\PHOTOS", enabled: true);
        Assert.Single(settings.PictureModeFolders);
        preferences.SetFolder(@"C:\Photos", enabled: false);
        Assert.False(preferences.IsEnabled(@"C:\Photos"));

        Assert.Equal(PictureModeView.DefaultTileWidth, preferences.TileWidth);
        preferences.SetTileWidth(1000);
        Assert.Equal(PictureModeView.MaximumTileWidth, preferences.TileWidth);
        preferences.SetTileWidth(10);
        Assert.Equal(PictureModeView.MinimumTileWidth, preferences.TileWidth);
        Assert.Equal(4, saves);
    }

    [Fact]
    public void Preferences_ForgetTheOldestFoldersBeyondTheLimit()
    {
        var settings = new AppSettings();
        var preferences = new PictureModePreferences(settings);
        for (int index = 0; index <= PictureModePreferences.MaximumFolders; index++)
            preferences.SetFolder($@"C:\Photos\{index}", enabled: true);
        Assert.Equal(PictureModePreferences.MaximumFolders, settings.PictureModeFolders.Count);
        Assert.False(preferences.IsEnabled(@"C:\Photos\0"));
        Assert.True(preferences.IsEnabled($@"C:\Photos\{PictureModePreferences.MaximumFolders}"));
    }

    [Fact]
    public void Tiles_ListFoldersFirstInNaturalOrderAndSkipHiddenItems()
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("MultiExplorer.PictureMode.");
        try
        {
            Directory.CreateDirectory(Path.Combine(root.FullName, "Album 10"));
            Directory.CreateDirectory(Path.Combine(root.FullName, "Album 2"));
            foreach (string name in new[] { "img10.jpg", "img2.png", "notes.txt" })
                File.WriteAllText(Path.Combine(root.FullName, name), name);
            string hidden = Path.Combine(root.FullName, "hidden.jpg");
            File.WriteAllText(hidden, "hidden");
            File.SetAttributes(hidden, FileAttributes.Hidden);

            PictureTile[] tiles = PictureModeView.ReadTiles(root.FullName, showHidden: false, CancellationToken.None);
            Assert.Equal(["Album 2", "Album 10", "img2.png", "img10.jpg", "notes.txt"], tiles.Select(tile => tile.Name));
            Assert.True(tiles[0].IsDirectory);
            Assert.True(tiles[2].IsPicture);
            Assert.False(tiles[4].IsPicture);

            PictureTile[] withHidden = PictureModeView.ReadTiles(root.FullName, showHidden: true, CancellationToken.None);
            Assert.Contains(withHidden, tile => tile.Name == "hidden.jpg");
        }
        finally { root.Delete(recursive: true); }
    }
}

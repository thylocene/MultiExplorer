using System.Reflection;

namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class PreviewPaneTextTests
{
    [Fact]
    public Task PlainTextPreview_UsesDarkCanvasAndLoadsFile() =>
        WithPreviewAsync(async (preview, text, path) =>
        {
            await File.WriteAllTextAsync(path, "Dark preview content");
            preview.ApplyTheme();
            preview.Preview(path);
            await WaitForLoadAsync(preview);

            Assert.Equal("Dark preview content", text.Text);
            Assert.True(text.Visible);
            Assert.Equal(ThemeManager.Window, text.BackColor);
            Assert.Equal(ThemeManager.Text, text.ForeColor);
            using var bitmap = new Bitmap(text.Width, text.Height);
            text.DrawToBitmap(bitmap, new Rectangle(Point.Empty, text.Size));
            Assert.Equal(ThemeManager.Window.ToArgb(),
                bitmap.GetPixel(text.ClientSize.Width / 2,
                    text.ClientSize.Height / 2).ToArgb());
            Assert.Null(Field(preview, "_handlerWorker"));
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task SelectedFile_RefreshesAfterModification(bool changeLengthOnly) =>
        WithPreviewAsync(async (preview, text, path) =>
        {
            await File.WriteAllTextAsync(path, "Original text");
            DateTime originalTime = File.GetLastWriteTimeUtc(path);
            preview.Preview(path);
            await WaitForLoadAsync(preview);
            Assert.Equal("Original text", text.Text);

            string updated = changeLengthOnly ? "Longer updated text" : "Modified text";
            await File.WriteAllTextAsync(path, updated);
            File.SetLastWriteTimeUtc(path,
                changeLengthOnly ? originalTime : originalTime.AddSeconds(10));
            preview.Preview(path);
            await WaitForLoadAsync(preview);
            Assert.Equal(updated, text.Text);
        });

    [Fact]
    public Task SelectedFile_RefreshesWhenReplacedAtTheSamePath() =>
        WithPreviewAsync(async (preview, text, path) =>
        {
            await File.WriteAllTextAsync(path, "Original text");
            DateTime originalTime = File.GetLastWriteTimeUtc(path);
            preview.Preview(path);
            await WaitForLoadAsync(preview);

            string replacement = path + ".replacement";
            await File.WriteAllTextAsync(replacement, "Replaced text");
            File.SetLastWriteTimeUtc(replacement, originalTime.AddSeconds(10));
            File.Move(replacement, path, overwrite: true);
            preview.Preview(path);
            await WaitForLoadAsync(preview);
            Assert.Equal("Replaced text", text.Text);
        });

    [Fact]
    public Task Refresh_PreservesSelectionAndScrollAndDoesNotRewriteUnchangedText() =>
        WithPreviewAsync(async (preview, text, path) =>
        {
            string contents = string.Join('\n', Enumerable.Range(0, 200)
                .Select(index => $"Line {index:D3}: preview text"));
            await File.WriteAllTextAsync(path, contents);
            preview.Preview(path);
            await WaitForLoadAsync(preview);
            text.Select(text.GetFirstCharIndexFromLine(90) + 3, 8);
            text.ScrollToCaret();
            int firstLine = FirstVisibleLine(text);
            int selectionStart = text.SelectionStart;
            Assert.True(firstLine > 0);
            int textChanges = 0;
            text.TextChanged += (_, _) => textChanges++;

            for (int poll = 0; poll < 3; poll++)
            {
                preview.Preview(path);
                await WaitForLoadAsync(preview);
            }
            Assert.Equal(0, textChanges);

            // Touching the timestamp alone must also leave the reader undisturbed.
            DateTime nextTime = File.GetLastWriteTimeUtc(path).AddSeconds(10);
            File.SetLastWriteTimeUtc(path, nextTime);
            preview.Preview(path);
            await WaitForLoadAsync(preview);
            Assert.Equal(0, textChanges);
            Assert.Equal(selectionStart, text.SelectionStart);
            Assert.Equal(8, text.SelectionLength);
            Assert.Equal(firstLine, FirstVisibleLine(text));

            string updated = contents.Replace("preview", "changed", StringComparison.Ordinal);
            await File.WriteAllTextAsync(path, updated);
            File.SetLastWriteTimeUtc(path, nextTime.AddSeconds(10));
            preview.Preview(path);
            await WaitForLoadAsync(preview);
            Assert.Equal(updated, text.Text);
            Assert.Equal(1, textChanges);
            Assert.Equal(selectionStart, text.SelectionStart);
            Assert.Equal(8, text.SelectionLength);
            Assert.Equal(firstLine, FirstVisibleLine(text));
        });

    [Fact]
    public Task SelectedFile_ShowsUnavailableWhenDeletedAndRecoversWhenRecreated() =>
        WithPreviewAsync(async (preview, text, path) =>
        {
            await File.WriteAllTextAsync(path, "Original text");
            preview.Preview(path);
            await WaitForLoadAsync(preview);
            File.Delete(path);
            preview.Preview(path);
            await WaitForLoadAsync(preview);
            Assert.Equal("Preview unavailable", text.Text);

            await File.WriteAllTextAsync(path, "Recreated text");
            preview.Preview(path);
            await WaitForLoadAsync(preview);
            Assert.Equal("Recreated text", text.Text);
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task PendingRefresh_CannotOverwriteANewSelection(bool clearFirst) =>
        WithPreviewAsync(async (preview, text, path) =>
        {
            await File.WriteAllTextAsync(path, "Original text");
            string nextPath = path + ".txt";
            await File.WriteAllTextAsync(nextPath, "New selection");
            preview.Preview(path);
            await WaitForLoadAsync(preview);
            await File.WriteAllTextAsync(path, "Changed previous selection");

            // Do not pump UI messages between starting the refresh and changing
            // the selection: the old result must be discarded when it returns.
            preview.Preview(path);
            if (clearFirst)
            {
                preview.Preview(null);
                Assert.False(text.Visible);
            }
            preview.Preview(nextPath);
            await WaitForLoadAsync(preview);
            Assert.Equal("New selection", text.Text);
            preview.Preview(nextPath);
            await WaitForLoadAsync(preview);
            Assert.Equal("New selection", text.Text);
        });

    [Fact]
    public Task Refresh_StillLimitsLargeTextFiles() =>
        WithPreviewAsync(async (preview, text, path) =>
        {
            await File.WriteAllTextAsync(path, "Original text");
            preview.Preview(path);
            await WaitForLoadAsync(preview);
            await File.WriteAllTextAsync(path, new string('x', 500_010));
            preview.Preview(path);
            await WaitForLoadAsync(preview);
            Assert.StartsWith(new string('x', 500_000), text.Text);
            Assert.EndsWith("… Preview truncated.", text.Text);
            Assert.True(text.TextLength < 500_050);
        });

    private static object? Field(PreviewPane preview, string name) =>
        typeof(PreviewPane).GetField(name,
            BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(preview);

    private static int FirstVisibleLine(RichTextBox text) =>
        (int)NativeMethods.SendMessageI(text.Handle, 0x00CE, 0, 0);

    private static async Task WaitForLoadAsync(PreviewPane preview)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (Field(preview, "_textPreviewCancellation") is not null)
            await Task.Delay(10, timeout.Token);
        Assert.True((bool)Field(preview, "_textPreviewLoadComplete")!);
    }

    private static async Task WithPreviewAsync(Func<PreviewPane, RichTextBox, string, Task> test)
    {
        string folder = Path.Combine(Path.GetTempPath(),
            "MultiExplorer.TextPreview.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, "sample.txt");
        var finished = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            Exception? failure = null;
            ApplicationTheme previousTheme = ThemeManager.Current;
            try
            {
                ThemeManager.SetCurrent(ApplicationTheme.Dark);
                using var form = new Form
                {
                    AutoScaleDimensions = new SizeF(96, 96),
                    AutoScaleMode = AutoScaleMode.Dpi,
                    ShowInTaskbar = false,
                    StartPosition = FormStartPosition.Manual,
                    Location = new Point(-30000, -30000),
                    Size = new Size(500, 400),
                };
                using var preview = new PreviewPane { Dock = DockStyle.Fill };
                form.Controls.Add(preview);
                form.Shown += async (_, _) =>
                {
                    try
                    {
                        await test(preview, (RichTextBox)Field(preview, "_textPreview")!, path);
                    }
                    catch (Exception ex)
                    {
                        failure = ex;
                    }
                    finally
                    {
                        form.Close();
                    }
                };
                Application.Run(form);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                ThemeManager.SetCurrent(previousTheme);
                if (failure is null)
                    finished.TrySetResult();
                else
                    finished.TrySetException(failure);
            }
        }) { IsBackground = true };

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        try
        {
            await finished.Task.WaitAsync(TimeSpan.FromSeconds(15));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}

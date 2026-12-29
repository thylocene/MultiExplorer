using System.Runtime.InteropServices;
using System.Text.Json;

namespace MultiExplorer;

internal sealed record ArchiveDragSelection(Guid SourceId, string ArchivePath, string Folder, string[] Entries);

internal sealed class ArchiveDropEventArgs(ArchiveDragSelection selection, string destination) : EventArgs
{
    internal ArchiveDragSelection Selection { get; } = selection;
    internal string Destination { get; } = destination;
    internal IProgress<ArchiveDropUpdate>? Updates { get; set; }
}

internal sealed record ArchiveDropUpdate(string Destination, int Completed, bool Finished);

internal static class ArchiveDragData
{
    internal const string Format = "MultiExplorer.ArchiveSelection.v1";

    internal static DataObject Create(ArchiveDragSelection selection)
    {
        ArgumentNullException.ThrowIfNull(selection);
        var data = new DataObject();
        data.SetData(Format, false, JsonSerializer.Serialize(selection));
        return data;
    }

    internal static ArchiveDragSelection? Read(IDataObject? data)
    {
        try
        {
            if (data?.GetData(Format, false) is not string json || json.Length > 16 * 1024 * 1024)
                return null;
            ArchiveDragSelection? selection = JsonSerializer.Deserialize<ArchiveDragSelection>(json);
            return selection is { SourceId: var source, ArchivePath.Length: > 0, Folder: not null, Entries.Length: > 0 }
                && source != Guid.Empty && selection.Entries.All(static path => !string.IsNullOrWhiteSpace(path))
                    ? selection : null;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or ExternalException)
        {
            AppLog.Debug(ex, nameof(ArchiveDragData), "Could not read the archive drag selection.");
            return null;
        }
    }

    internal static ArchiveDragSelection? ReadNative(System.Runtime.InteropServices.ComTypes.IDataObject data) =>
        Read(new DataObject(data));

    internal static DragDropEffects ChooseEffect(DragDropEffects allowed, int keys, string destination) =>
        (allowed & DragDropEffects.Copy) != 0 && (keys & 2) == 0 && !string.IsNullOrWhiteSpace(destination)
            ? DragDropEffects.Copy : DragDropEffects.None;
}

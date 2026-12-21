using System.Diagnostics;

namespace MultiExplorer;

internal sealed record OperationBrokerSnapshot(
    IReadOnlyList<FileOperationRequest> NewRequests,
    IReadOnlyDictionary<Guid, FileOperationState?> States,
    bool HasPendingRequests,
    bool ReleaseRequested = false);

/// <summary>All queue discovery and status reads run on the broker's single background poll.</summary>
internal sealed class OperationBrokerPoller(
    Func<string, FileOperationRequest>? readRequest = null,
    Func<string, FileOperationState?>? readState = null)
{
    private readonly Func<string, FileOperationRequest> _readRequest = readRequest ?? FileOperationStore.ReadRequest;
    private readonly Func<string, FileOperationState?> _readState = readState ?? FileOperationStore.TryReadState;

    internal OperationBrokerSnapshot Read(IReadOnlySet<Guid> activeIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(activeIds);
        var requests = new List<FileOperationRequest>();
        var states = new Dictionary<Guid, FileOperationState?>();
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            Directory.CreateDirectory(FileOperationStore.DirectoryPath);
            foreach (Guid id in activeIds)
            {
                cancellationToken.ThrowIfCancellationRequested();
                states[id] = _readState(FileOperationStore.StatePath(id));
            }

            const string suffix = ".request.json";
            foreach (string path in Directory.EnumerateFiles(FileOperationStore.DirectoryPath, "*.request.json"))
            {
                cancellationToken.ThrowIfCancellationRequested();
                ReadOnlySpan<char> name = Path.GetFileName(path).AsSpan();
                if (name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
                    && Guid.TryParseExact(name[..^suffix.Length], "N", out Guid knownId)
                    && activeIds.Contains(knownId)) continue;

                FileOperationRequest request;
                try { request = _readRequest(path); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
                {
                    Debug.WriteLine($"Could not read operation request '{path}': {ex}");
                    continue;
                }
                if (activeIds.Contains(request.Id)) continue;
                FileOperationState? previous = _readState(FileOperationStore.StatePath(request.Id));
                if (previous is not null)
                {
                    if (previous.IsTerminal) FileOperationStore.RemoveTransientArtifacts(request.Id);
                    else WriteFailure(request, new InvalidOperationException(
                        "The previous operation host stopped before completing the operation."));
                    continue;
                }
                if (FileOperationStore.HasStartupAcknowledgementTimedOut(request.CreatedUtc, DateTime.UtcNow))
                {
                    WriteFailure(request, new TimeoutException(
                        "The file-operation request expired before an operation host acknowledged it."));
                    continue;
                }
                cancellationToken.ThrowIfCancellationRequested();
                FileOperationState queued = CreateQueuedState(request);
                if (!FileOperationStore.TryWriteInitialState(queued)) continue;
                requests.Add(request);
                states[request.Id] = queued;
            }
            cancellationToken.ThrowIfCancellationRequested();
            return new(requests, states,
                Directory.EnumerateFiles(FileOperationStore.DirectoryPath, "*.request.json").Any(),
                FileOperationStore.IsBrokerReleaseRequested());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Debug.WriteLine($"Could not poll operation requests: {ex}");
            return new(requests, states, HasPendingRequests: true);
        }
    }

    internal static FileOperationState CreateQueuedState(FileOperationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var state = new FileOperationState
        {
            Id = request.Id, Kind = request.Kind, Status = FileOperationStatus.Queued,
            TotalItems = request.Sources.Length, HostProcessId = Environment.ProcessId,
            CreatedUtc = request.CreatedUtc, UpdatedUtc = DateTime.UtcNow,
        };
        FileOperationPresentation.ApplyRequestContext(state, request);
        return state;
    }

    internal static void WriteFailure(FileOperationRequest request, Exception exception, string? stage = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(exception);
        try
        {
            FileOperationState state = CreateQueuedState(request);
            state.Status = FileOperationStatus.Failed;
            state.Error = exception.Message;
            state.FailureStage = stage;
            state.FailureExceptionType = exception.GetType().FullName;
            state.Result = exception.HResult;
            FileOperationStore.WriteState(state);
            FileOperationStore.RemoveTransientArtifacts(request.Id);
        }
        catch (Exception ex) { Debug.WriteLine($"Could not publish operation failure state: {ex}"); }
    }
}

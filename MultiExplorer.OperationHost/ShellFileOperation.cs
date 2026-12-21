using System.Runtime.InteropServices;

namespace MultiExplorer;

public static class ShellFileOperation
{
    private const int EAbort = unchecked((int)0x80004004);

    internal static FileOperationState Execute(
        FileOperationRequest request,
        bool showNativeProgressDialog = true,
        IntPtr ownerWindow = default,
        CopyPlan? copyPlan = null,
        CopyConflictChoice conflictChoice = CopyConflictChoice.Ask,
        FileOperationState? preparedState = null,
        Action<FileOperationState>? publishState = null,
        CancellationToken cancellationToken = default,
        bool allowUndo = true,
        IReadOnlyDictionary<CopyCandidate, string>? assignedNames = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        publishState ??= FileOperationStore.WriteState;
        using var windowPromoter = new OperationWindowPromoter(
            request.WindowPlacement, ownerWindow);

        // Keep the scan and decision in the terminal record as well as during
        // preparation, so a repeated operation can be diagnosed afterwards.
        var state = preparedState ?? new FileOperationState
        {
            Id = request.Id,
            Kind = request.Kind,
            Status = FileOperationStatus.Running,
            Phase = request.Kind == FileOperationKind.Copy
                ? FileOperationPhase.Preparing : FileOperationPhase.Transferring,
            TotalItems = request.Sources.Length,
            HostProcessId = Environment.ProcessId,
            CreatedUtc = request.CreatedUtc,
            UpdatedUtc = DateTime.UtcNow,
        };
        state.Status = FileOperationStatus.Running;
        state.Phase = request.Kind == FileOperationKind.Copy
            ? FileOperationPhase.Preparing : FileOperationPhase.Transferring;
        state.UpdatedUtc = DateTime.UtcNow;
        FileOperationPresentation.ApplyRequestContext(state, request);

        var control = new OperationControlProbe(request.Id, cancellationToken: cancellationToken);
        IFileOperation? operation = null;
        FileOperationProgressSink? sink = null;
        uint cookie = 0;
        var shellItems = new List<IShellItem>();
        var cleanupWarnings = new List<string>();
        string stage = "Write initial operation state";
        try
        {
            FolderMerge.ValidateRequest(request);
            publishState(state);

            stage = "Measure source items";
            FileOperationSourceMetrics metrics = copyPlan?.GetMetrics(conflictChoice) ?? FileOperationMetrics.Calculate(
                request,
                () => control.IsCancellationRequested());
            state.TotalItems = metrics.ItemCount;
            state.TotalBytes = metrics.TotalBytes;
            state.ItemCountIsComplete = metrics.IsComplete;
            state.UpdatedUtc = DateTime.UtcNow;
            stage = "Write measured operation state";
            publishState(state);

            stage = "Check cancellation before Shell setup";
            if (control.IsCancellationRequested(force: true))
                throw new OperationCanceledException();

            if (copyPlan is not null
                && conflictChoice is CopyConflictChoice.Skip or CopyConflictChoice.ChoosePerFile
                && !copyPlan.GetItems(request, conflictChoice).Any())
            {
                state.Status = FileOperationStatus.Completed;
                return state;
            }

            if (request.Kind == FileOperationKind.Copy
                && request.GetCopyItems().All(static item => WslCopyPolicy.IsWslDestination(item.Destination)))
            {
                stage = "Copy files to WSL without alternate data streams";
                sink = new FileOperationProgressSink(state, control, publishState: publishState);
                state.Phase = FileOperationPhase.Transferring;
                WslFileOperation.Copy(request, state, sink, copyPlan, conflictChoice);
                state.Status = FileOperationStatus.Completed;
                state.CompletedItems = state.TotalItems;
                state.BytesCompleted = state.TotalBytes;
                state.WorkCompleted = state.TotalWork;
                return state;
            }

            IEnumerable<CopyCandidate> allSources = copyPlan?.GetItems(request, conflictChoice)
                ?? request.GetCopyItems().Select(static item => new CopyCandidate(item.Source, item.Destination));
            CopyCandidate[][] batches = conflictChoice == CopyConflictChoice.ChoosePerFile
                ? allSources.GroupBy(item => (item.ReplaceExisting, KeepBoth: assignedNames is null || item.KeepBoth))
                    .Select(group => group.ToArray()).ToArray()
                : [allSources.ToArray()];
            ulong completedBatchWork = 0;
            ulong reviewWork = metrics.TotalBytes + (ulong)metrics.ItemCount;
            foreach (CopyCandidate[] sources in batches)
            {
                stage = "Resolve IFileOperation COM class";
                var operationType = Type.GetTypeFromCLSID(
                    new Guid("3AD05575-8857-4850-9277-11B85BDB8E09"))
                    ?? throw new InvalidOperationException("IFileOperation is unavailable.");
                stage = "Activate IFileOperation COM object";
                operation = (IFileOperation)Activator.CreateInstance(operationType)!;
                sink = new FileOperationProgressSink(state, control, publishState: publishState);
                ulong batchWork = 0;
                if (conflictChoice == CopyConflictChoice.ChoosePerFile)
                {
                    FileOperationSourceMetrics batchMetrics = copyPlan!.Measure(sources);
                    batchWork = batchMetrics.TotalBytes + (ulong)batchMetrics.ItemCount;
                    sink.SetBatchProgress(reviewWork, completedBatchWork, batchWork);
                }
                stage = "IFileOperation.Advise";
                ThrowIfFailed(operation.Advise(sink, out cookie));
                if (ownerWindow != IntPtr.Zero)
                {
                    stage = "IFileOperation.SetOwnerWindow";
                    ThrowIfFailed(operation.SetOwnerWindow(ownerWindow));
                }

                // MultiExplorer supplies the progress window, but the Shell must keep
                // its normal error policy. FOF_NOERRORUI causes a failed child action
                // to be skipped, which can leave a directory only partly copied.
                uint flags = ShellFileOperationOptions.CreateFlags(
                    request.Kind,
                    showNativeProgressDialog,
                    replaceExistingFiles: conflictChoice == CopyConflictChoice.Replace
                        || conflictChoice == CopyConflictChoice.ChoosePerFile && sources[0].ReplaceExisting,
                    keepBoth: conflictChoice == CopyConflictChoice.ChoosePerFile
                        && (assignedNames is null ? !sources[0].ReplaceExisting : sources[0].KeepBoth),
                    allowUndo: allowUndo);
                stage = "IFileOperation.SetOperationFlags";
                ThrowIfFailed(operation.SetOperationFlags(flags));

                IShellItem? destination = null;
                if (request.Kind is FileOperationKind.Copy or FileOperationKind.Move)
                {
                    if (string.IsNullOrWhiteSpace(request.Destination))
                        throw new InvalidDataException("A destination is required for copy and move operations.");
                    stage = "Resolve destination Shell item";
                    destination = CreateShellItem(request.Destination);
                    shellItems.Add(destination);
                }

                var destinations = new Dictionary<string, IShellItem>(StringComparer.OrdinalIgnoreCase);
                if (destination is not null) destinations.Add(request.Destination!, destination);
                stage = "Choose names for copies kept alongside existing files";
                IReadOnlyDictionary<CopyCandidate, string> copyNames = assignedNames ?? CopyNameAllocator.Allocate(sources,
                    () => sink.CheckControlState() == EAbort);
                foreach (CopyCandidate candidate in sources)
                {
                    string sourcePath = candidate.Source;
                    stage = "Check cancellation before source item";
                    if (sink.CheckControlState() == EAbort)
                        throw new OperationCanceledException();

                    stage = "Resolve source Shell item";
                    IShellItem source = CreateShellItem(sourcePath);
                    shellItems.Add(source);
                    if (request.Kind is FileOperationKind.Copy or FileOperationKind.Move
                        && !destinations.TryGetValue(candidate.Destination, out destination))
                    {
                        destination = CreateShellItem(candidate.Destination);
                        destinations.Add(candidate.Destination, destination);
                        shellItems.Add(destination);
                    }
                    stage = request.Kind switch
                    {
                        FileOperationKind.Copy => "IFileOperation.CopyItem",
                        FileOperationKind.Move => "IFileOperation.MoveItem",
                        FileOperationKind.Delete or FileOperationKind.DeletePermanently =>
                            "IFileOperation.DeleteItem",
                        _ => "Queue Shell item operation",
                    };
                    int result = request.Kind switch
                    {
                        FileOperationKind.Copy => operation.CopyItem(source, destination!, copyNames.GetValueOrDefault(candidate), null),
                        FileOperationKind.Move => operation.MoveItem(source, destination!, copyNames.GetValueOrDefault(candidate), null),
                        FileOperationKind.Delete or FileOperationKind.DeletePermanently =>
                            operation.DeleteItem(source, null),
                        _ => throw new InvalidOperationException("Unsupported file operation."),
                    };
                    ThrowIfFailed(result);
                }

                stage = "Check cancellation before Shell execution";
                if (sink.CheckControlState() == EAbort)
                    throw new OperationCanceledException();

                stage = "IFileOperation.PerformOperations";
                int performResult = operation.PerformOperations();
                RecordResult(state, performResult);
                if (state.Result < 0
                    && !FileOperationResultClassifier.IsCancellation(state.Result))
                    state.FailureStage ??= stage;
                stage = "IFileOperation.GetAnyOperationsAborted";
                operation.GetAnyOperationsAborted(out bool aborted);
                bool cancelled = control.IsCancellationRequested(force: true)
                    || FileOperationResultClassifier.IsCancellation(state.Result);
                state.Aborted = aborted || cancelled;
                bool failed = !string.IsNullOrWhiteSpace(state.Error)
                    || state.Result < 0 && !cancelled;
                state.Status = failed
                    ? FileOperationStatus.Failed
                    : state.Aborted
                        ? FileOperationStatus.Cancelled
                        : FileOperationStatus.Running;
                if (state.Status != FileOperationStatus.Running) break;
                // Each policy gets a separate native batch: rename-on-collision must
                // never apply to a file the user explicitly chose to replace.
                completedBatchWork += batchWork;
                ThrowIfFailed(operation.Unadvise(cookie));
                cookie = 0;
                Marshal.FinalReleaseComObject(operation);
                operation = null;
                if (conflictChoice == CopyConflictChoice.ChoosePerFile)
                {
                    state.TotalWork = reviewWork;
                    state.WorkCompleted = completedBatchWork;
                }
            }
            MoveConflictPreparation.FinishMergedDirectories(request, copyPlan, conflictChoice, state);
            FolderMerge.Finish(request, state);
            if (state.Status == FileOperationStatus.Running) state.Status = FileOperationStatus.Completed;
            if (state.Status == FileOperationStatus.Completed
                && request.Kind is FileOperationKind.Delete
                    or FileOperationKind.DeletePermanently)
            {
                string[] remainingPaths = request.Sources
                    .Where(Path.Exists)
                    .ToArray();
                if (remainingPaths.Length > 0)
                {
                    state.Status = FileOperationStatus.Failed;
                    state.Error = remainingPaths.Length == 1
                        ? $"Windows reported success, but '{remainingPaths[0]}' still exists."
                        : $"Windows reported success, but {remainingPaths.Length} selected items still exist.";
                    state.FailureStage = "Verify deleted items";
                    state.Result = unchecked((int)0x80004005);
                }
            }
            if (state.Status == FileOperationStatus.Completed && state.TotalWork > 0)
                state.WorkCompleted = state.TotalWork;
            if (state.Status == FileOperationStatus.Completed && state.TotalBytes > 0)
                state.BytesCompleted = state.TotalBytes;
            if (state.Status == FileOperationStatus.Completed)
                state.CompletedItems = state.TotalItems;
        }
        catch (OperationCanceledException)
        {
            state.Result = EAbort;
            state.Aborted = true;
            state.Status = FileOperationStatus.Cancelled;
        }
        catch (Exception ex)
        {
            state.Result = ex.HResult;
            state.Status = FileOperationResultClassifier.IsCancellation(ex.HResult)
                ? FileOperationStatus.Cancelled
                : FileOperationStatus.Failed;
            state.Aborted = state.Status == FileOperationStatus.Cancelled;
            state.Error = ex.Message;
            if (state.Status == FileOperationStatus.Failed)
            {
                state.FailureStage = stage;
                state.FailureExceptionType = ex.GetType().FullName;
            }
        }
        finally
        {
            if (operation != null && cookie != 0)
            {
                try
                {
                    int result = operation.Unadvise(cookie);
                    if (result < 0)
                    {
                        Exception exception = Marshal.GetExceptionForHR(result)
                            ?? new COMException(
                                $"Windows returned HRESULT 0x{unchecked((uint)result):X8}.",
                                result);
                        cleanupWarnings.Add(CreateCleanupWarning(
                            "Unsubscribing the Shell progress listener failed.",
                            exception));
                    }
                }
                catch (Exception ex)
                {
                    cleanupWarnings.Add(CreateCleanupWarning(
                        "Unsubscribing the Shell progress listener failed.", ex));
                }
            }

            int shellItemReleaseFailures = 0;
            Exception? firstShellItemReleaseException = null;
            foreach (IShellItem item in shellItems)
            {
                try
                {
                    Marshal.FinalReleaseComObject(item);
                }
                catch (Exception ex)
                {
                    shellItemReleaseFailures++;
                    firstShellItemReleaseException ??= ex;
                }
            }
            if (firstShellItemReleaseException != null)
            {
                cleanupWarnings.Add(CreateCleanupWarning(
                    $"Releasing {shellItemReleaseFailures} Shell item resource(s) failed.",
                    firstShellItemReleaseException));
            }

            if (operation != null)
            {
                try
                {
                    Marshal.FinalReleaseComObject(operation);
                }
                catch (Exception ex)
                {
                    cleanupWarnings.Add(CreateCleanupWarning(
                        "Releasing the Shell operation resource failed.", ex));
                }
            }

            if (cleanupWarnings.Count > 0)
                state.Warning = string.Join(" ", cleanupWarnings);
            state.UpdatedUtc = DateTime.UtcNow;
            publishState(state);
        }

        return state;
    }

    private static IShellItem CreateShellItem(string path)
    {
        var iid = typeof(IShellItem).GUID;
        int result = SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out IShellItem item);
        ThrowIfFailed(result);
        return item;
    }

    private static void ThrowIfFailed(int result)
    {
        if (result < 0) Marshal.ThrowExceptionForHR(result);
    }

    private static string CreateCleanupWarning(string action, Exception exception)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(action);
        ArgumentNullException.ThrowIfNull(exception);
        return $"{action} {exception.GetType().Name} "
            + $"(0x{unchecked((uint)exception.HResult):X8}): {exception.Message}";
    }

    private static void RecordResult(FileOperationState state, int result)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (result >= 0)
        {
            if (state.Result >= 0)
                state.Result = result;
            return;
        }

        bool cancellation = FileOperationResultClassifier.IsCancellation(result);
        // Keep the first real failure rather than replacing a useful per-item
        // network HRESULT with a later generic PerformOperations failure.
        if (state.Result >= 0
            || FileOperationResultClassifier.IsCancellation(state.Result))
            state.Result = result;
        if (!cancellation && string.IsNullOrWhiteSpace(state.Error))
        {
            state.Error = Marshal.GetExceptionForHR(result)?.Message
                ?? $"The Shell operation failed with HRESULT 0x{result:X8}.";
        }
    }

    [ComVisible(true)]
    [ClassInterface(ClassInterfaceType.None)]
    public sealed class FileOperationProgressSink : IFileOperationProgressSink
    {
        private readonly FileOperationState _state;
        private readonly OperationControlProbe _control;
        private readonly Func<long> _getTimestamp;
        private readonly Action<FileOperationState> _publishState;
        private long _nextPublishAt;
        private long _nextItemSampleAt;
        private bool _publishedPaused;
        private ulong _batchTotalWork;
        private ulong _batchOffset;
        private ulong _batchWork;
        private bool _batchStarted;

        private const int StatePublishIntervalMilliseconds = 150;

        internal FileOperationProgressSink(
            FileOperationState state,
            OperationControlProbe control,
            Func<long>? getTimestamp = null,
            Action<FileOperationState>? publishState = null)
        {
            ArgumentNullException.ThrowIfNull(state);
            ArgumentNullException.ThrowIfNull(control);
            _state = state;
            _control = control;
            _getTimestamp = getTimestamp ?? (() => Environment.TickCount64);
            _publishState = publishState ?? FileOperationStore.WriteState;
        }

        internal void SetBatchProgress(ulong total, ulong offset, ulong work)
        {
            _batchTotalWork = total;
            _batchOffset = offset;
            _batchWork = work;
            if (offset == 0) _state.Phase = FileOperationPhase.Preparing;
            _state.TotalWork = total;
        }

        private int Before(IShellItem item)
        {
            int controlResult = CheckControlState();
            if (controlResult < 0)
                return controlResult;

            _state.Phase = FileOperationPhase.Transferring;
            _batchStarted = true;

            // Sample names independently of publishing. UpdateProgress can run
            // immediately before every PreCopyItem; sharing its deadline would
            // keep postponing the name lookup while thousands of files copy.
            long now = _getTimestamp();
            if (now >= _nextItemSampleAt)
            {
                _nextItemSampleAt = now + StatePublishIntervalMilliseconds;
                int result = item.GetDisplayName(0x80058000, out string name);
                if (result >= 0 && !string.IsNullOrWhiteSpace(name))
                    _state.CurrentItem = name;
                Save();
            }
            return 0;
        }

        private int After(int result, IShellItem? item = null)
        {
            if (result >= 0)
            {
                if (_state.Kind is FileOperationKind.Delete or FileOperationKind.DeletePermanently
                    && _state.ProcessedItems < int.MaxValue)
                    _state.ProcessedItems++;
                if (_state.TotalItems <= 0 || _state.CompletedItems < _state.TotalItems)
                    _state.CompletedItems++;
            }
            else
            {
                if (item is not null)
                {
                    int nameResult = item.GetDisplayName(0x80058000, out string name);
                    if (nameResult >= 0 && !string.IsNullOrWhiteSpace(name))
                        _state.CurrentItem = name;
                }
                RecordResult(_state, result);
            }
            Save(force: result < 0);
            return CheckControlState();
        }

        internal int CheckControlState()
        {
            if (_control.IsCancellationRequested())
            {
                _state.Status = FileOperationStatus.Cancelling;
                Save(force: true);
                return EAbort;
            }

            while (_control.IsPauseRequested())
            {
                if (!_publishedPaused)
                {
                    _publishedPaused = true;
                    _state.Status = FileOperationStatus.Paused;
                    Save(force: true);
                }

                if (_control.IsCancellationRequested(force: true))
                {
                    _state.Status = FileOperationStatus.Cancelling;
                    Save(force: true);
                    return EAbort;
                }

                // IFileOperation callbacks are synchronous. Holding the callback
                // is what prevents the Shell operation from advancing while paused.
                Thread.Sleep(OperationControlProbe.CheckIntervalMilliseconds);
            }

            if (_publishedPaused)
            {
                _publishedPaused = false;
                _state.Status = FileOperationStatus.Running;
                Save(force: true);
            }

            return _control.IsCancellationRequested() ? EAbort : 0;
        }

        private void Save(bool force = false)
        {
            long now = _getTimestamp();
            if (!force && now < _nextPublishAt) return;
            _nextPublishAt = now + StatePublishIntervalMilliseconds;
            _state.UpdatedUtc = DateTime.UtcNow;
            _publishState(_state);
        }

        public int StartOperations() { Save(force: true); return CheckControlState(); }
        public int FinishOperations(int result) { RecordResult(_state, result); Save(force: true); return 0; }
        public int PreRenameItem(uint flags, IShellItem item, string newName) => Before(item);
        public int PostRenameItem(uint flags, IShellItem item, string newName, int result, IShellItem? newItem) => After(result, item);
        public int PreMoveItem(uint flags, IShellItem item, IShellItem destination, string? newName) => Before(item);
        public int PostMoveItem(uint flags, IShellItem item, IShellItem destination, string? newName, int result, IShellItem? newItem) => After(result, item);
        public int PreCopyItem(uint flags, IShellItem item, IShellItem destination, string? newName) => Before(item);
        public int PostCopyItem(uint flags, IShellItem item, IShellItem destination, string? newName, int result, IShellItem? newItem) => After(result, item);
        public int PreDeleteItem(uint flags, IShellItem item) => Before(item);
        public int PostDeleteItem(uint flags, IShellItem item, int result, IShellItem? newItem) => After(result, item);
        public int PreNewItem(uint flags, IShellItem destination, string newName) => Before(destination);
        public int PostNewItem(uint flags, IShellItem destination, string newName, string? templateName, uint attributes, int result, IShellItem? newItem) => After(result, destination);
        public int UpdateProgress(uint totalWork, uint workSoFar)
        {
            if (_state.Phase == FileOperationPhase.Transferring
                && (_batchTotalWork == 0 || _batchStarted))
            {
                if (_batchTotalWork > 0)
                {
                    ulong progress = totalWork == 0 ? 0
                        : (ulong)((decimal)_batchWork * Math.Min(totalWork, workSoFar) / totalWork);
                    OperationProgressMath.ApplyMonotonicWorkProgress(
                        _state, _batchTotalWork, _batchOffset + progress);
                }
                else
                OperationProgressMath.ApplyMonotonicWorkProgress(
                    _state, totalWork, workSoFar);
            }
            Save();
            return CheckControlState();
        }
        public int ResetTimer() => 0;
        public int PauseTimer() => 0;
        public int ResumeTimer() => 0;
    }

    internal sealed class OperationControlProbe
    {
        internal const int CheckIntervalMilliseconds = 75;
        private readonly Func<long> _getTimestamp;
        private readonly Func<bool> _readCancellation;
        private readonly Func<bool> _readPause;
        private readonly CancellationToken _cancellationToken;
        private long _nextCancellationCheckAt;
        private long _nextPauseCheckAt;
        private bool _cancellationRequested;
        private bool _pauseRequested;

        internal OperationControlProbe(Guid operationId,
            Func<long>? getTimestamp = null,
            Func<bool>? readCancellation = null,
            Func<bool>? readPause = null,
            CancellationToken cancellationToken = default)
        {
            _cancellationToken = cancellationToken;
            _getTimestamp = getTimestamp ?? (() => Environment.TickCount64);
            // Resolve the store directory and format the ID once, rather than
            // doing shell-folder lookups and allocating paths on every callback.
            string cancelPath = FileOperationStore.CancelPath(operationId);
            string pausePath = FileOperationStore.PausePath(operationId);
            _readCancellation = readCancellation ?? (() => File.Exists(cancelPath));
            _readPause = readPause ?? (() => File.Exists(pausePath));
        }

        internal bool IsCancellationRequested(bool force = false)
        {
            if (_cancellationToken.IsCancellationRequested) return true;
            if (_cancellationRequested) return true;
            long now = _getTimestamp();
            if (!force && now < _nextCancellationCheckAt) return false;

            _nextCancellationCheckAt = now + CheckIntervalMilliseconds;
            _cancellationRequested = _readCancellation();
            return _cancellationRequested;
        }

        internal bool IsPauseRequested(bool force = false)
        {
            long now = _getTimestamp();
            if (!force && now < _nextPauseCheckAt)
                return _pauseRequested;

            _nextPauseCheckAt = now + CheckIntervalMilliseconds;
            _pauseRequested = _readPause();
            return _pauseRequested;
        }
    }

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IShellItem
    {
        [PreserveSig] int BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int GetParent(out IShellItem parent);
        [PreserveSig] int GetDisplayName(uint sigdnName, [MarshalAs(UnmanagedType.LPWStr)] out string name);
        [PreserveSig] int GetAttributes(uint mask, out uint attributes);
        [PreserveSig] int Compare(IShellItem other, uint hint, out int order);
    }

    [ComImport, Guid("947AAB5F-0A5C-4C13-B4D6-4BF7836FC9F8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperation
    {
        [PreserveSig] int Advise(IFileOperationProgressSink sink, out uint cookie);
        [PreserveSig] int Unadvise(uint cookie);
        [PreserveSig] int SetOperationFlags(uint flags);
        [PreserveSig] int SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string message);
        [PreserveSig] int SetProgressDialog(IntPtr dialog);
        [PreserveSig] int SetProperties(IntPtr properties);
        [PreserveSig] int SetOwnerWindow(IntPtr owner);
        [PreserveSig] int ApplyPropertiesToItem(IShellItem item);
        [PreserveSig] int ApplyPropertiesToItems(IntPtr items);
        [PreserveSig] int RenameItem(IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string name, IFileOperationProgressSink? sink);
        [PreserveSig] int RenameItems(IntPtr items, [MarshalAs(UnmanagedType.LPWStr)] string name);
        [PreserveSig] int MoveItem(IShellItem item, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string? name, IFileOperationProgressSink? sink);
        [PreserveSig] int MoveItems(IntPtr items, IShellItem destination);
        [PreserveSig] int CopyItem(IShellItem item, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string? name, IFileOperationProgressSink? sink);
        [PreserveSig] int CopyItems(IntPtr items, IShellItem destination);
        [PreserveSig] int DeleteItem(IShellItem item, IFileOperationProgressSink? sink);
        [PreserveSig] int DeleteItems(IntPtr items);
        [PreserveSig] int NewItem(IShellItem destination, uint attributes, [MarshalAs(UnmanagedType.LPWStr)] string name, [MarshalAs(UnmanagedType.LPWStr)] string? templateName, IFileOperationProgressSink? sink);
        [PreserveSig] int PerformOperations();
        [PreserveSig] int GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
    }

    [ComVisible(true), Guid("04B0F1A7-9490-44BC-96E1-4296A31252E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IFileOperationProgressSink
    {
        [PreserveSig] int StartOperations();
        [PreserveSig] int FinishOperations(int result);
        [PreserveSig] int PreRenameItem(uint flags, IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string newName);
        [PreserveSig] int PostRenameItem(uint flags, IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string newName, int result, IShellItem? newItem);
        [PreserveSig] int PreMoveItem(uint flags, IShellItem item, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string? newName);
        [PreserveSig] int PostMoveItem(uint flags, IShellItem item, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string? newName, int result, IShellItem? newItem);
        [PreserveSig] int PreCopyItem(uint flags, IShellItem item, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string? newName);
        [PreserveSig] int PostCopyItem(uint flags, IShellItem item, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string? newName, int result, IShellItem? newItem);
        [PreserveSig] int PreDeleteItem(uint flags, IShellItem item);
        [PreserveSig] int PostDeleteItem(uint flags, IShellItem item, int result, IShellItem? newItem);
        [PreserveSig] int PreNewItem(uint flags, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string newName);
        [PreserveSig] int PostNewItem(uint flags, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string newName, [MarshalAs(UnmanagedType.LPWStr)] string? templateName, uint attributes, int result, IShellItem? newItem);
        [PreserveSig] int UpdateProgress(uint totalWork, uint workSoFar);
        [PreserveSig] int ResetTimer();
        [PreserveSig] int PauseTimer();
        [PreserveSig] int ResumeTimer();
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(
        [MarshalAs(UnmanagedType.LPWStr)] string path,
        IntPtr bindContext,
        ref Guid interfaceId,
        [MarshalAs(UnmanagedType.Interface)] out IShellItem item);
}

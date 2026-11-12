namespace MultiExplorer;

/// <summary>Recycle Bin commands offered by the address bar.</summary>
public enum RecycleBinAction
{
    /// <summary>Open the Recycle Bin in a Windows File Explorer window.</summary>
    Open,

    /// <summary>Return every item in the Recycle Bin to its original location.</summary>
    RestoreAll,

    /// <summary>Permanently delete everything in the Recycle Bin.</summary>
    Empty,
}

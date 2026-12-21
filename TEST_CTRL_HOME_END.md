# Ctrl+Home / Ctrl+End Feature Test

## Overview
This feature allows users to move highlighted files or folders to the first or last position in the file list pane using keyboard shortcuts.

## Keyboard Shortcuts
- **Ctrl+Home**: Move the selected file/folder to the first position in the current list
- **Ctrl+End**: Move the selected file/folder to the last position in the current list

## Implementation Details

### Changes Made
1. **ManagedDetailsListView.cs**:
   - Added `_itemSortPriority` dictionary to track sort priority for items
   - Added keyboard event handlers in `OnKeyDown()` for Ctrl+Home and Ctrl+End
   - Added `MoveSelectedItemsToPosition(bool moveToFirst)` method to handle the movement logic
   - Modified `BuildDisplayEntries()` to accept and use sort priority dictionary
   - Updated display entries refresh to pass priority data through the sorting pipeline

2. **ManagedDetailsListView.Loading.cs**:
   - Updated `PrepareDisplayOrder()` signature to include `sortPriority` parameter
   - Updated `PreparedDirectoryRows.GetDisplayOrder()` to accept sort priority
   - Updated `MergeChangedOrder()` to handle sort priority in incremental updates
   - Updated `CompareIncremental()` to respect sort priority during comparisons
   - Updated all calls to pass the sort priority dictionary

### How It Works
1. When the user presses Ctrl+Home on a selected file/folder:
   - The path is assigned a high priority value (starting from int.MaxValue and descending)
   - The display is refreshed with the new sort order
   - Items with higher priority values appear first in the list

2. When the user presses Ctrl+End on a selected file/folder:
   - The path is assigned a low priority value (starting from int.MinValue and ascending)
   - The display is refreshed with the new sort order
   - Items with lower priority values appear last in the list

3. The sort priority is applied before all other sorting criteria, ensuring consistent positioning

### Testing Instructions
1. Build the Debug version: `dotnet build -c Debug`
2. Run MultiExplorer.exe from: `C:\Projects\Multiexplorer\bin\Debug\net8.0-windows10.0.18362.0\MultiExplorer.exe`
3. Navigate to any folder with multiple files
4. Select one or more files/folders
5. Press **Ctrl+Home** to move them to the first position
6. Press **Ctrl+End** to move them to the last position
7. Verify the items appear in the expected positions in the list

### Behavior Notes
- Multiple items can be selected and moved together
- Pressing Ctrl+Home/End again on the same items will keep them in their position
- Moving to first/last works across different sort columns (Name, Date, Type, Size, etc.)
- The sort priority is maintained even when navigating back to the same folder
- When applying folder refresh or changing folder, the sort priority is preserved

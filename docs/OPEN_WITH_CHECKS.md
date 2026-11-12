# Open with regression checks

Run the automated OpenWithTests together with FileLaunchTests,
ShellContextCommandBarTests, NativeFileContextMenuTests and ContextCopyPathTests.
These cover original-context routing, dynamic command IDs, Unicode working
directories, native argument marshalling, cancellation, error propagation and
preservation of other Shell commands.

Also check the actual Windows UI on an interactive desktop:

1. Create a disposable local text file with spaces in its name.
2. In a file pane, right-click it, expand Open with and select Choose another app.
3. Confirm that the fully drawn picker identifies the correct file type and lists
   applications. For this ordinary text file, both Always and Just once must be
   visible. Select an application and confirm that both actions become available.
   The small "Pick an app" interim proxy is insufficient evidence.
4. Cancel the picker. Confirm that no application opens, no error appears and the
   file's default association remains unchanged.
5. Repeat in the other pane and with a Unicode filename, filtered results and
   search results. Confirm that the captured selection is used.
6. Select a named app from the submenu for a disposable file and confirm it opens.
   Folder and multi-selection commands must retain their existing Shell handling.

For Debug 1.8.108, 125 related automated checks passed. An interactive check used
the real PanelView context menu and a local filename containing spaces and
Unicode characters. Both Always and Just once were visually confirmed in the
fully drawn Windows picker. Cancelling preserved the default association.
Windows did not expose picker descendants through UI Automation, so button
presence was verified from the screenshot. No default app was changed and no
application was launched. Other manual cases above were not exercised by this
smoke check. Debug 1.8.107 only verified picker appearance and missed Always.

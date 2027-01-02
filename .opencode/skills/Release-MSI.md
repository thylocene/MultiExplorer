# Release MSI

Update the release notes. Create a new version. Create an updated MSI installer. Make sure to delete any old installer packages.

## Prerequisites

- You are in the `C:\Projects\MultiExplorer` workspace.
- The Debug build has been tested and the changes are committed to source.
- PowerShell 7 (`pwsh.exe`) is available.
- .NET SDK and WiX Toolset Sdk are available (WiX downloads from NuGet on first run).
- `signtool.exe` is available from the Windows SDK for signing (unsigned MSI is still produced if missing).

## Steps

### 1. Delete old installer packages

Remove any existing MSIs and Office-source archives from the installer distribution directory so only the new package remains:

```powershell
Remove-Item -LiteralPath "C:\Projects\MultiExplorer\MultiExplorer.Installer\bin\Release\en-US\MultiExplorer-Setup.msi" -Force
Remove-Item -LiteralPath "C:\Projects\MultiExplorer\MultiExplorer.Installer\bin\Release\en-US\MultiExplorer-Setup-*.msi" -Force
Remove-Item -LiteralPath "C:\Projects\MultiExplorer\MultiExplorer.Installer\bin\Release\en-US\MultiExplorer-Office-Sources-*.zip" -Force
```

Confirm the directory is empty before proceeding.

### 2. Create a new version

Bump the shared version in `Directory.Build.props`:

```xml
<Version>2.0.29</Version>
```

The version is shared by the application and installer so their displayed versions cannot drift.

### 3. Update release notes

Prepend a new entry to `release_notes.txt` above the previous version, using this format:

```
MultiExplorer 2.0.29
Short description: 1 January 2027

Highlights
- Change one.
- Change two.
MultiExplorer 2.0.28
...
```

Keep each bullet concise. End each version block with "Provide a signed self-contained Release MSI and matching Office-source companion." when applicable.

### 4. Update the Help footer

Update the footer in `MultiExplorer.Help.html`:

```html
<footer>MultiExplorer 2.0.29 Help · Updated 1 January 2027</footer>
```

### 5. Build the Release MSI

Run the installer build script (do not skip publishing or signing unless explicitly told):

```powershell
pwsh.exe -NoProfile -File "C:\Projects\MultiExplorer\Build-Installer.ps1"
```

The script:
1. Publishes MultiExplorer as a self-contained ReadyToRun app to `bin\Release\net10.0-windows10.0.18362.0\win-x64\publish\`.
2. Builds the WiX 4 installer project.
3. Validates the MSI payload by extracting and comparing file hashes.
4. Signs the MSI with the existing self-signed `CN=MultiExplorer` code-signing certificate (creating it on first run).
5. Publishes a versioned copy `MultiExplorer-Setup-2.0.29.msi` and verifies the Office-source ZIP `MultiExplorer-Office-Sources-2.0.29.zip`.

### 6. Verify outputs

Confirm the distribution directory contains exactly:

- `MultiExplorer-Setup-2.0.29.msi` (signed)
- `MultiExplorer-Office-Sources-2.0.29.zip` (verified)

```powershell
Get-ChildItem "C:\Projects\MultiExplorer\MultiExplorer.Installer\bin\Release\en-US\" -Name
```

### 7. Record the decision

Append an entry to `docs/DECISIONS.md` following the existing convention:

```
## 2027-01-01 - <short description>

- The user requests a new version, release notes and MSI after testing the Debug changes.
  Advance the shared version, Help footer and release notes to 2.0.29, covering ...
- Build Release only and preserve the tested standard Debug output. Retain the pinned
  self-contained runtime, upgrade family, increasing binary file versions, the existing
  MultiExplorer signing certificate and its trust configuration.
- Verify the fresh package payload, embedded notes, version metadata and signature
  without installing or repairing. Keep one versioned MSI with its matching verified
  Office-source ZIP.
```

## Notes

- Always build Debug first and let the user test it before requesting an MSI.
- Do not override `BaseOutputPath` or `OutputPath`.
- Use the project's standard Debug output under `C:\Projects\MultiExplorer\bin\Debug\net10.0-windows10.0.18362.0\`.
- Always disable .NET CLI telemetry: set `DOTNET_CLI_TELEMETRY_OPTOUT=1`.
- Run PowerShell with `-NoProfile`; prefer `pwsh.exe` over `powershell.exe`.
- Do not install, repair, or remove the application during validation.
- Keep diagnostics and staging under a unique local TEMP directory.

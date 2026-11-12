# Dark-mode disabled-control review

Reviewed: 2 November 2026. Source and Debug version: 1.8.88.

The review reproduced poor disabled-state contrast in the actual WinForms rendering. Setting a
control's ForeColor to the light palette was insufficient because Windows and WinForms override
disabled drawing. Rendering was inspected with bitmap captures rather than property values alone.

## Confirmed findings and changes

| Area                                        | Observed issue                                                                                                   | Change                                                                                      |
| ------------------------------------------- | ---------------------------------------------------------------------------------------------------------------- | ------------------------------------------------------------------------------------------- |
| Labels, links, checkboxes and radio buttons | Disabled text became black or embossed on dark backgrounds.                                                      | Shared disabled-caption drawing uses #B0B0B0 without enabling input.                        |
| Group captions and standard buttons         | Native disabled caption colours bypassed the selected palette.                                                   | Apply the same caption treatment; retain the existing controls and event behavior.          |
| Rounded buttons                             | The previous #808080 caption was substantially dimmer than other readable labels.                                | Raise the disabled foreground to the shared colour while keeping enabled text brighter.     |
| TextBox, MaskedTextBox and numeric entry    | Windows forced dim #6D6D6D text despite the managed ForeColor.                                                   | Draw unavailable edit content with the shared palette, respecting masks and alignment.      |
| RichTextBox                                 | Disabled rendering could revert to a light canvas behind light text.                                             | Draw unavailable content against its themed background without editing the stored document. |
| Dropdowns                                   | Disabled selected text and arrows were too dim; editable dropdowns could retain a light field or selection fill. | Theme the unavailable field and arrow, including its native edit child.                     |
| Toolbar text                                | The stock disabled renderer can override a supplied text colour.                                                 | Draw disabled item labels explicitly with the shared palette.                               |
| File-operation process                      | It has its own theme entry point and would miss a main-window-only fix.                                          | Link and apply the same helper in OperationHost dialogs.                                    |
| Sync checksum option                        | It had a local disabled-checkbox workaround.                                                                     | Use the shared treatment on a normal CheckBox and remove the duplicate painter.             |

The shared foreground has at least 4.5:1 measured contrast against Background, Surface, Window,
NavigationSurface and Filter. Enabled text remains brighter. Enabled checkbox accent colours and
control availability are unchanged.

## Implementation and verification scope

The helper attaches once per supported managed control. Native edit/combo hooks follow handle
creation, recreation and disposal; enabled controls take the existing drawing path. The operation
host compiles the same helper and palette. Drawing resources are disposed after use. Large disabled
edit paints limit rendered text to 32,768 characters per visible line and retain the scrolled text
position.

Checks cover actual rendered foreground pixels, disabled input, re-enabling, text and RTF integrity,
password masks, parent-disabled controls, live theme switches, recreated native handles and toolbar
interaction. Light/dark size and font captures cover 100%, 150%, 200% and 250% scales. Existing
Sync, rounded-button, settings, hotkey, operation-dialog and cross-thread native-theme regressions
are included in the build record.

Verification passed 86 distinct focused cases: the 84-case dialog/theme regression run and two new
long-field scroll cases. The final native-field run repeated its related 15 cases and passed all 17.
The Debug build is provided for user testing; the broader application suite was not rerun for this
visual change.

This review covers application-owned WinForms controls. Shell-owned property/common dialogs retain
their Windows rendering. The application uses a custom calendar and masked time field rather than
the stock DateTimePicker; the latter was only included in the initial control probe. The new custom
drawing is bypassed in Windows high-contrast mode. Visual monitor-to-monitor testing remains useful
because scaled test fixtures do not reproduce every physical monitor configuration.

MSI 1.8.88 was built, signed and validated after Debug testing. All 358 packaged files and 17
installer launch checks passed. See [build details](../BUILD_SUMMARY.txt) for the delivered
artifacts, test results and diagnostic captures.

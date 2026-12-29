# Dark-theme review — 15 December 2026

The review covers application-owned WinForms UI and the file-operation host.
After the review, the user reopened built-in viewer theming. Its window controls,
text/code previews and generated Markdown now follow the application theme,
including syntax colors, line numbers and scrollbars. Authored document/image
colors and Windows-owned system dialogs are preserved.

## Built-in viewer verification

The corrected Debug viewer passed 22 focused checks. C#, PowerShell, plain text
and JSON Lines were opened in both themes and switched live without changing the
text or restarting the renderer. Captured pixels verify the text canvas and
scrollbar gutter, and dark syntax keywords remain readable. Generated Markdown
follows both the initial and changed theme. Authored HTML, rich-text colors and
PDF page colors are preserved. Viewer layout and keyboard checks cover 100%,
150%, 200% and 250% scaling in both themes.

## Shared fixes

| Area | Change and verification |
| --- | --- |
| Find Files Summary | Automatic RichTextBox scrollbars; tested short content, horizontal overflow, vertical overflow, both axes, clearing, resizing and live theme changes. |
| Native text and list scrollbars | Shared dark faces, corners and frames; native thumb tracking, hit testing, keyboard scrolling and accessibility retained. Checked both native bounds and actual screen pixels. |
| Grid scrollbars | Shared automatic registration for ordinary and late-created grids, corner painting, handle recreation and safe disposal. Applies to the main app and operation host. |
| Dropdowns | Shared row highlights and closed arrow-button drawing; editable histories, fixed choices and grid editors included. Existing custom row renderers are preserved. |
| Choices and spinners | Shared checkbox/radio states and numeric arrows; native values, grouped choices and input behavior retained. |
| Tooltips and progress | Reusable renderers replace default light surfaces; progress values, marquee activity and component ownership preserved. |
| Confirmation/error prompts | Dark prompts retain the original button choices, default button, cancel behavior, and selectable text. Light/high-contrast paths retain standard Windows rendering. |
| Theme lifecycle | Added controls and recreated handles receive the current theme automatically. Grid and Share-dialog cleanup were checked through close/dispose cycles. |

## Rendered catalogue

The catalogue constructs and captures Settings (all six tabs), Find Files,
the date picker, hotkey editor, archive creation/extraction/password dialogs,
keyboard shortcuts, deletion confirmation, operation-exit confirmation and
sharing. Layouts are exercised at 100%, 150%, 200% and 250% scaling.

Additional regression suites cover Sync Files, Compare & merge, operation-host
dialogs and error summaries, command menus and arrows, address/history popups,
navigation/list scrollbars, disabled controls, search hits and text/image previews.
The new prompt tests exercise all seven standard button combinations and their
default actions. Read-only scrolling tests verify content remains unchanged.

## Review method and limits

- The catalogue uses synthetic local fixtures under uniquely named system-temp
  directories. No network share, installation, repair, or destructive user-file
  action is part of this review.
- Form renders were supplemented by native scrollbar geometry, transparent hit
  testing, actual scrolling, theme-switching and on-screen pixel checks. A bitmap
  of a form alone does not fully represent native non-client painting.
- The scaling checks are automated layout/scaling checks; they are not a physical
  multi-monitor hardware certification. High-contrast fallback branches are kept,
  but the desktop was not switched into system high-contrast mode during testing.
- The review does not promise that a future control or third-party shell extension
  cannot introduce a new theme defect. Shared automatic hooks and broader state
  coverage address the gaps that the earlier screenshot-specific checks missed.

The application is delivered as the standard Debug build. The test results and
rendered catalogue are retained in the uniquely named local review directory.

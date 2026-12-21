# MultiExplorer domain glossary

## Viewer appearance

The application-selected colors of the built-in viewer's window and preview
content. Text, source-code syntax and generated Markdown follow the current
theme; authored document and image colors are preserved. Viewer appearance
owns the subscriptions that keep those rules applied to the current preview
and releases them when that preview is replaced or closed.

## Theme registration

Discovery of application-owned controls and ownership of the subscriptions that
apply their theme when children are added or native handles are recreated. A
control has one registration whose palette owner follows it between themed
trees. The main application and operation dialogs retain their own palette and
native-window rules; specialized painters retain their input and cleanup logic.

## Folder navigation presentation

The current folder request's visible and usable state: ready rows, a retained
picture of the previous folder, a loading cover, or the native Shell view. One
owner tracks the accepted load, row readiness, retained visuals, input blocking
and cover lifetime for each managed file list. Native and Direct3D rendering
share these rules; enumeration, snapshot caching and pane geometry stay separate.

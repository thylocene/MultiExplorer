# Projects Relationship Graph

[← Back to the assessment index](../assessment.md)

Legend:
📦 SDK-style project
⚙️ Classic project

```mermaid
flowchart LR
    P1["<b>📦&nbsp;MultiExplorer.csproj</b><br/><small>net10.0-windows10.0.18362.0</small>"]
    P2["<b>📦&nbsp;MultiExplorer.Tests.csproj</b><br/><small>net10.0-windows10.0.18362.0</small>"]
    P3["<b>📦&nbsp;MultiExplorer.OperationHost.csproj</b><br/><small>net10.0-windows</small>"]
    P4["<b>📦&nbsp;MultiExplorer.ViewerHost.csproj</b><br/><small>net462</small>"]
    P2 --> P1
    P2 --> P3
    click P1 "projects/MultiExplorer.md"
    click P2 "projects/MultiExplorer.Tests.md"
    click P3 "projects/MultiExplorer.OperationHost.md"
    click P4 "projects/MultiExplorer.ViewerHost.md"

```


# MultiExplorer.Tests\MultiExplorer.Tests.csproj

[← Back to the assessment index](../../assessment.md)

## Project Info

- **Current Target Framework:** net10.0-windows10.0.18362.0✅
- **SDK-style**: True
- **Project Kind:** DotNetCoreApp
- **Dependencies**: 2
- **Dependants**: 0
- **Number of Files**: 234
- **Lines of Code**: 54217
- **Estimated LOC to modify**: 0+ (at least 0.0% of the project)

## Related Projects

**Depends on (2)** — projects this one references:

- [C:\Projects\MultiExplorer\MultiExplorer.csproj](../projects/MultiExplorer.md)
- [C:\Projects\MultiExplorer\MultiExplorer.OperationHost\MultiExplorer.OperationHost.csproj](../projects/MultiExplorer.OperationHost.md)

## Dependency Graph

Legend:
📦 SDK-style project
⚙️ Classic project

```mermaid
flowchart TB
    subgraph current["MultiExplorer.Tests.csproj"]
        MAIN["<b>📦&nbsp;MultiExplorer.Tests.csproj</b><br/><small>net10.0-windows10.0.18362.0</small>"]
        click MAIN "../projects/MultiExplorer.Tests.md"
    end
    subgraph downstream["Dependencies (2)"]
        P1["<b>📦&nbsp;MultiExplorer.csproj</b><br/><small>net10.0-windows10.0.18362.0</small>"]
        P3["<b>📦&nbsp;MultiExplorer.OperationHost.csproj</b><br/><small>net10.0-windows</small>"]
        click P1 "../projects/MultiExplorer.md"
        click P3 "../projects/MultiExplorer.OperationHost.md"
    end
    MAIN --> P1
    MAIN --> P3

```

## API Compatibility

| Category | Count | Impact |
| :--- | :---: | :--- |
| 🔴 Binary Incompatible | 0 | High - Require code changes |
| 🟡 Source Incompatible | 0 | Medium - Needs re-compilation and potential conflicting API error fixing |
| 🔵 Behavioral change | 0 | Low - Behavioral changes that may require testing at runtime |
| ✅ Compatible | 0 |  |
| ***Total APIs Analyzed*** | ***0*** |  |


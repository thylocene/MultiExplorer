# Projects and dependencies analysis

This document provides a comprehensive overview of the projects and their dependencies in the context of upgrading to .NETCoreApp,Version=v10.0.

Detailed findings live alongside this file in `assessment/`. This page is the index: read it first, then open only the documents you need.

## Table of Contents

- [Executive Summary](#executive-summary)
  - [Highlevel Metrics](#highlevel-metrics)
  - [Projects Compatibility](#projects-compatibility)
  - [Package Compatibility](#package-compatibility)
  - [API Compatibility](#api-compatibility)
- [Top API Migration Challenges](#top-api-migration-challenges)
  - [Technologies and Features](#technologies-and-features)
  - [Most Frequent API Issues](#most-frequent-api-issues)
- [Detailed Reports](#detailed-reports)
  - [Projects Relationship Graph](assessment/project-graph.md)
  - [Aggregate NuGet packages details](assessment/nuget/aggregate-packages.md)
  - [Most Frequent API Issues (complete list)](assessment/api-issues/most-frequent-api-issues.md)
  - [Project Details](#project-details)

## Executive Summary

### Highlevel Metrics

| Metric | Count | Status |
| :--- | :---: | :--- |
| Total Projects | 4 | 1 require upgrade |
| Total NuGet Packages | 28 | 2 need upgrade |
| Total Code Files | 566 |  |
| Total Code Files with Incidents | 1 |  |
| Total Lines of Code | 135730 |  |
| Total Number of Issues | 3 |  |
| Proposed Target Framework | net10.0-windows |  |
| Estimated LOC to modify | 0+ | at least 0.0% of codebase |

### Projects Compatibility

| Project | Target Framework | Difficulty | Test Coverage | Package Issues | API Issues | Binding Issues | Est. LOC Impact | Description |
| :--- | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :--- |
| [MultiExplorer.csproj](assessment/projects/MultiExplorer.md) | net10.0-windows10.0.18362.0 | ✅ None | — | 0 | 0 | 0 |  | WinForms, Sdk Style = True |
| [MultiExplorer.OperationHost\MultiExplorer.OperationHost.csproj](assessment/projects/MultiExplorer.OperationHost.md) | net10.0-windows | ✅ None | — | 0 | 0 | 0 |  | WinForms, Sdk Style = True |
| [MultiExplorer.Tests\MultiExplorer.Tests.csproj](assessment/projects/MultiExplorer.Tests.md) | net10.0-windows10.0.18362.0 | ✅ None | — | 0 | 0 | 0 |  | DotNetCoreApp, Sdk Style = True |
| [MultiExplorer.ViewerHost\MultiExplorer.ViewerHost.csproj](assessment/projects/MultiExplorer.ViewerHost.md) | net462 | 🟢 Low | — | 2 | 0 | 0 |  | Wpf, Sdk Style = True |

### Package Compatibility

| Status | Count | Percentage |
| :--- | :---: | :---: |
| ✅ Compatible | 26 | 92.9% |
| ⚠️ Incompatible | 2 | 7.1% |
| 🔄 Upgrade Recommended | 0 | 0.0% |
| ***Total NuGet Packages*** | ***28*** | ***100%*** |

### API Compatibility

| Category | Count | Impact |
| :--- | :---: | :--- |
| 🔴 Binary Incompatible | 0 | High - Require code changes |
| 🟡 Source Incompatible | 0 | Medium - Needs re-compilation and potential conflicting API error fixing |
| 🔵 Behavioral change | 0 | Low - Behavioral changes that may require testing at runtime |
| ✅ Compatible | 0 |  |
| ***Total APIs Analyzed*** | ***0*** |  |

## Top API Migration Challenges

### Technologies and Features

| Technology | Issues | Percentage | Migration Path |
| :--- | :---: | :---: | :--- |

### Most Frequent API Issues

| API | Count | Percentage | Category |
| :--- | :---: | :---: | :--- |

The table above is the top 10. See [the complete list](assessment/api-issues/most-frequent-api-issues.md) for every affected API.

## Detailed Reports

- [Projects Relationship Graph](assessment/project-graph.md)
- [Aggregate NuGet packages details](assessment/nuget/aggregate-packages.md)
- [Most Frequent API Issues (complete list)](assessment/api-issues/most-frequent-api-issues.md)

### Project Details

- [MultiExplorer.csproj](assessment/projects/MultiExplorer.md)
- [MultiExplorer.OperationHost\MultiExplorer.OperationHost.csproj](assessment/projects/MultiExplorer.OperationHost.md)
- [MultiExplorer.Tests\MultiExplorer.Tests.csproj](assessment/projects/MultiExplorer.Tests.md)
- [MultiExplorer.ViewerHost\MultiExplorer.ViewerHost.csproj](assessment/projects/MultiExplorer.ViewerHost.md)



# Changelog

## 2.0.0

### Removed

- **Breaking:** Removed the public Luma Games API. Luma Store is unchanged. The `games` ID remains in the diagnostics format for compatibility.

## 1.1.0

### Added

- Local, host-controlled diagnostics in the Freetime Core 4.2.0 report format, with `Windows` as the platform and no automatic collection or transmission.
- Adaptive WinUI navigation that switches between a bottom bar, rail, and drawer according to available width.
- Reusable Loading, Empty, Offline, and Error status views with optional actions.
- Explicit external browser launch and an optional host callback for blocked top-level WebView2 navigations.

### Changed

- Embedded WebView2 shows document loading states and supports retry after main-document failures.
- Floating navigation respects app and Windows accessibility settings and uses an opaque fallback when glass is disabled.
- Updated the upstream compatibility baseline to Freetime Core 4.2.0. Existing C# entry points are retained. `FreetimeWarn` remains excluded.

## 1.0.0

- Initial NuGet release of the native WinUI 3 port.
- Includes Core preferences, Fluent design and Acrylic navigation, embedded WebView2, donation and wallet helpers, and read-only Luma Store access.
- Provides in-process notifications, game-service contracts for host-provided backends, and Windows update checks without automatic installation.

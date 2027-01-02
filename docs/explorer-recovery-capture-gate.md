# WA-F001 — Explorer Recovery Capture Correctness Gate

**Date:** 2027-01-02  
**Baseline:** `v1.8.0.1` (`8ed6c68`), fresh unit test baseline **415/415 passed**  
**Test Environment:** Windows 11 Build `26300.10251` (26H2), `Shell.Application` + `IVirtualDesktopManager` + `IVirtualDesktopManagerInternal`

## Decision Summary

Existing `ExplorerTabSessionService` and `WindowService` already capture Explorer windows, tabs,
Windows Shell libraries, and inactive virtual desktop windows, and `SaveWorkspaceDialog` already
exposes a non-blocking warning banner with an async **Refresh** button.

However, the prior completeness signal was a single static boolean (`_lastCaptureFailed`), which:

- Could not distinguish `Complete`, `Empty`, `Partial`, `Unavailable`, and `Initializing`.
- Silently returned success when `Shell.Application` was unregistered or failed to activate.
- Silently swallowed per-tab COM exceptions, zero-HWND entries, empty locations, and missing
  `IShellBrowser` tab handles.
- Did not cross-check eligible `CabinetWClass` window handles (or native `ShellTabWindowClass`
  child counts) against `Shell.Application.Windows()`.
- Left `OrderByTabStrip` silent when UI Automation labels did not match or collided across tabs.

Rather than adding a second enumerator or changing manual workspace save semantics, this change
minimally extends the existing capture boundary with an immutable `ExplorerCaptureSummary` and
`ExplorerSessionObservation`.

## Files Changed

- `src/WindowAnchor/Native/NativeMethods.Window.cs` — Added `GetWindowTextLength`.
- `src/WindowAnchor/Services/Explorer/ExplorerTabSessionService.cs` — Added `ExplorerCaptureStatus`,
  `ExplorerCaptureIssueKind`, `ExplorerCaptureIssue`, `ExplorerCaptureSummary`,
  `ExplorerSessionObservation`, `ObserveOpenWindows(...)`, `OrderByTabStripDetailed(...)`,
  `ExplorerTabSessionSnapshotBuilder.Evaluate(...)`, instance-scoped `_lastObservation`, and
  safe `itemIdList != IntPtr.Zero` guard before `Marshal.FreeCoTaskMem`.
- `src/WindowAnchor/Services/System/ServiceBoundaries.cs` — Added `LastExplorerCaptureSummary`
  default property on `IWindowInventory`, deriving `LastExplorerTabCaptureFailed` from `HasWarning`.
- `src/WindowAnchor/Services/Desktop/Native/WindowService.cs` — Filters eligible Explorer handles
  (including Shell-cloaked inactive-desktop windows and excluding hidden cached `CabinetWClass`
  helper windows), calls `ObserveOpenWindows(expectedExplorerHandles)` once per snapshot pass, and
  exposes `LastExplorerCaptureSummary`. Skips COM entirely when zero eligible Explorer windows exist.
- `src/WindowAnchor/Services/Workspace/WorkspaceService.cs` — Proxies `LastExplorerCaptureSummary`.
- `src/WindowAnchor/UI/SaveWorkspaceDialog.xaml` / `.xaml.cs` and `SaveWorkspaceWorkflow.cs` —
  Reuses the existing warning banner to show distinct plain-English messages for `Unavailable`,
  `Initializing`, and `Partial`.
- `src/WindowAnchor/Services/Desktop/VirtualDesktopAssociationService.cs` — Added internal
  `TryRemoveDesktopForSmokeTest` for deterministic cleanup in the live 3-desktop test.
- `tests/WindowAnchor.Tests/ExplorerTabSessionTests.cs` — Added unit tests covering all five
  completeness states, intentional duplicate handling, warning messages, the 4-window/12-tab/3-desktop
  fixture, and a live `WINDOWANCHOR_LIVE_EXPLORER_SMOKE=1` test reproducing issue #25.

## Explicit Non-Goals (Deferred to WA-F002+)

- Background/automatic Explorer autosave, snapshot retention, or tray recovery UI.
- Changing `WindowPolicyEvaluator` minimized-window bounds filtering (tracked separately if needed).
- Rewriting virtual-desktop topology or adding a second Explorer enumerator.
- Changing manual workspace save to block on incomplete Explorer observations.

## Verified Windows 11 Build 26300 Observations

1. **Hidden cached `CabinetWClass` helper window:** Explorer maintains an invisible
   `CabinetWClass` window (`IsVisible = false`, title `This PC - File Explorer`). Because
   `WindowService.SnapshotWindows` builds `expectedExplorerHandles` from policy-eligible windows
   only, this helper window never triggers a false `WindowMissingFromShell` warning.
2. **Separate `explorer.exe` processes:** `Shell.Application.Windows()` returned windows hosted
   across multiple distinct `explorer.exe` PIDs (`8908`, `25720`, `28068`) in addition to the
   shell PID (`39052`).
3. **Multi-tab `WM_CLOSE` behavior:** On Windows 11 26H2 (`26300.10251`), posting `WM_CLOSE` to a
   multi-tab Explorer window closed only the active tab rather than the full window. Test cleanup
   now loops `WM_CLOSE` until the test HWND exits.
4. **UIA `TabItem` visibility on inactive virtual desktops:** On Windows 11 26H2,
   `AutomationElement.FromHandle(hwnd).FindAll(ControlType.TabItem)` returned `0` elements for a
   Shell-cloaked (inactive desktop) library window even though `Shell.Application.Windows()`
   returned all `3` tabs cleanly. `ReadTabStripOrder` now skips UIA for Shell-cloaked windows and
   preserves `ShellWindows` registration order without raising a false `TabStripOrderUncertain`
   warning.
5. **Minimized windows & degraded `ShellWindows` (reporter follow-up on #23/#24):**
   - Minimized windows report iconic `GetWindowRect` bounds (`~160x28 px`), which previously caused
     `WindowPolicyEvaluator.IsLayoutCandidate` (`< 100 px`) to drop them. `ObservedWindow.IsMinimized`
     (`IsIconic`) now exempts all minimized windows from size filtering while `WindowService`
     preserves `ShowCmd = 2` and the restored `rcNormalPosition` rectangle separately. Genuine File
     Explorer windows are also exempt from the `< 100 px` threshold regardless of size.
   - When `Shell.Application.Windows()` is degraded (returns fewer windows/tabs than native
     `CabinetWClass` / `ShellTabWindowClass` enumeration), `ExplorerTabSessionSnapshotBuilder.Evaluate`
     now reports exact unmatched native tab counts (`WindowMissingFromShell` / `TabCountMismatch`)
     and marks the capture `Partial` (`IsComplete = false`).

## Unsupported / Partially Supported Shell Locations

| Location class | Current capture / restore behavior | Notes |
|---|---|---|
| Ordinary filesystem folders (`C:\...`, UNC paths) | Supported | Preserves order, duplicates, active tab. |
| Shell libraries (`shell:::{031E4825-...}\*.library-ms`) | Supported | Preserves namespace parsing name and tab-strip order when labels match uniquely. |
| Named `shell:` folders (e.g. `shell:Downloads`) | Capture supported; `IsAvailableNamespaceLocation` only validates `::{CLSID}` parsing names | Needs dedicated validation before automatic recovery promises preflight checks. |
| Empty / mid-navigation tabs (`LocationURL` and `Folder.Self.Path` empty) | Flagged as `WindowInitializing` or `EmptyLocation` (`IsComplete = false`) | Never committed as complete. |
| Duplicate tabs where an active duplicate collides in UIA labels | Path multiplicity preserved; marked `TabStripOrderUncertain` (`Partial`) | Avoids guessing which duplicate slot is active when UIA names are identical. |
| Distinct folders sharing the exact same display name in a library/shell window | Falls back to `ShellWindows` order; marked `TabStripOrderUncertain` (`Partial`) | Prevents silent reordering loss. |
| Tabs missing `IShellBrowser` tab handle (`tabHandle == IntPtr.Zero`) | Flagged as `MissingTabHandle` (`Partial`) | Active-tab selection cannot be verified reliably. |
| Home / Gallery / Control Panel / MTP / archive virtual views | Best-effort via `Shell:` or `Folder.Self.Path`; empty reads report `Partial` | Verify on reporter's build before guaranteeing recovery. |

## Verification Commands

```powershell
# Unit tests (no desktop mutation)
dotnet test WindowAnchor.sln --no-restore

# Live Windows 11 Explorer smoke tests (creates temporary folders & desktops, cleans up in finally)
$env:WINDOWANCHOR_LIVE_EXPLORER_SMOKE = '1'
dotnet test tests\WindowAnchor.Tests\WindowAnchor.Tests.csproj --no-build --filter "FullyQualifiedName~ExplorerTabSessionTests.Live_"
```

## Repeatable Manual Checklist & Reporter Confirmation (#23 / #24 / #25)

1. **Issue #23 (Library first tab):** Open an Explorer window with `Documents` library as tab 1
   and an ordinary folder as tab 2. Open **Save Workspace**, verify no warning banner appears,
   save with **Save open files**, and confirm tab 1 in the saved workspace is the `.library-ms`
   namespace (not the physical `C:\Users\...\Documents` path).
2. **Issue #24 (Slow startup / reboot):** Sign out/in or restart Explorer while multi-tab windows
   are reopening. Open **Save Workspace** immediately and verify either all windows/tabs appear
   or the `Initializing` warning banner appears with working **Refresh**. Once loading finishes,
   click **Refresh** and confirm the warning clears.
3. **Issue #25 target (4 windows / 12 tabs / 3 desktops):** Arrange 4 independent Explorer windows
   totalling 12 tabs across 3 virtual desktops, including one intentional duplicate folder tab and
   one library first tab. Confirm all 4 windows, all 12 tabs, exact duplicate multiplicity, and
   library first tab are captured without omissions or warnings.
4. **COM failure / partial read:** Confirm that a failed COM read, Explorer restart, or unreadable
   tab sets `LastExplorerCaptureSummary.IsComplete == false` and shows the corresponding banner in
   `SaveWorkspaceDialog` — never silently marked complete (required gate before WA-F002 autosave).
5. **Manual save baseline:** With zero Explorer windows open, confirm **Save Workspace** reports
   `ExplorerCaptureStatus.Empty` with zero COM overhead and saves normally.

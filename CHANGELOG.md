# Changelog

All notable changes to WindowAnchor will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.0.0/).

## [Unreleased]

## [1.8.0.2] - 2027-01-02

### Added
- **Opt-in File Explorer Session Protection (WA-F002–WA-F006)** — Added automatic Explorer
  session autosave (`explorer-recovery/`, isolated from named workspaces and Undo checkpoints) with
  last-known-good protection, pinning, bounded retention (20 snapshots / 7 days / 50 MB),
  Pause/Resume, Clear history, on-demand tray recovery, restart detection with dismissible offer,
  and a compact **Explorer Recovery History** dialog in **Settings → Restore & Switching**.
- **Explorer Capture Completeness Gate (WA-F001)** — Replaced the static boolean capture flag
  with `ExplorerCaptureSummary` (`Complete`, `Empty`, `Partial`, `Unavailable`, `Initializing`),
  cross-checking eligible native `CabinetWClass` windows and `ShellTabWindowClass` counts against
  `Shell.Application.Windows()`.

### Fixed
- **Minimized windows & compact Explorer windows omitted from Save Workspace (#24)** — Exempted
  minimized windows (`IsIconic`) and genuine File Explorer windows from the `< 100 px`
  `GetWindowRect` size filter while keeping `ShowCmd` and restored `rcNormalPosition` intact.
- **Degraded `Shell.Application.Windows()` silently dropping tabs (#24)** — Unmatched native
  Explorer windows and tabs are now reported explicitly with exact unmatched native tab counts
  (`WindowMissingFromShell` / `TabCountMismatch`) and mark the capture `Partial`.
- **Inactive virtual desktop Explorer library tab warnings** — Skipped UIA `TabItem` ordering for
  Shell-cloaked (inactive desktop) Explorer windows on Windows 11 26H2 where UIA returns 0 items.

## [1.8.0.1] - 2027-01-01

### Fixed
- **Closed-browser tab restoration** — When a saved browser (such as Firefox) is closed at the
  start of a restore and a fallback launches it, WindowAnchor now waits up to 10 seconds for a
  registered native-messaging connector pipe to come online and retries the saved browser-session
  restore instead of leaving the action stale with 0 tabs restored.
- **Firefox fallback launch arguments** — Removed Chromium's `--restore-last-session` flag when
  launching Firefox.
- **Versioned executable self-capture** — `SaveWorkspaceDialog` now excludes
  `Environment.ProcessPath` and `WindowAnchor-*` executables so WindowAnchor's own Settings window
  is no longer captured in workspaces.
- **Save-time browser capture warning** — Saving a workspace with **Save open files** enabled and
  selected browser windows now displays a warning when browser tab capture is `Unavailable`,
  `Failed`, or `TimedOut`.

## [1.8.0.0] - 2027-01-01

### Added
- **Unified Restore Progress & Failure Summary** — Replaced the separate chromeless diagnostics
  dialog with an in-place failure/partial-restore summary inside `RestoreProgressWindow`, featuring
  friendly app names, status badges, plain-English reasons, expandable redacted technical details,
  **Copy diagnostics**, and **Retry failed**.
- **Save Workspace Refresh & Explorer Tab Warning** — Added an async **Refresh** button to
  `SaveWorkspaceDialog` (preserving unchecked selections) and a non-blocking warning banner when
  File Explorer tab COM enumeration fails (#24).

### Changed
- **Settings Redesign** — Reorganized `SettingsWindow` into a 4-section left navigation rail
  (**Workspaces** default, **Restore & Switching**, **Browsers & Shortcuts**, **Monitors &
  System**), moved **Help & Guide** to the rail footer, removed the low-contrast blue Help banner,
  added confirmation on single-row workspace deletion, removed the redundant confirmation before
  switching workspaces, and aligned icons and labels across buttons and navigation items.
- **Help & Guide Redesign** — Replaced disconnected floating tabs and cards with connected flowing
  tabs and clearer divider-separated sections in both Light and Dark themes.
- **Compact Restore Preview** — Rebuilt `RestorePlanPreviewDialog` in XAML with 2-line rows,
  friendly monitor names, collapsible per-row details, caution/blocking banners only when relevant,
  and readable virtual desktop move labels.
- **Tray Menu & Theme Tracking** — Consolidated the tray **Workspaces** submenu to one submenu per
  workspace, simplified default user-facing restore modes (**Resume**, **Move existing**,
  **Exact switch**, plus **Preview Only**), and moved live OS Light/Dark theme tracking to a single
  application-level listener.
- **Restore & Maintenance Simplifications** — Added single-HWND revalidation (`TryGetWindowWithPid`),
  UIPI access-denied short-circuiting with zero retries, `SupportsFreshLaunch` on `IAppAdapter`,
  shared `AppAdapterRegistry`, per-stage restore timings, `Info` default diagnostic logging, COM
  cleanup in `VirtualDesktopAssociationService`, and removed unused sync groundwork.
- **Documentation & Tests** — Revamped `README.md` around workspace and session restoration and
  reorganized test files by domain (removing catch-all `Phase4`/`Phase6` files and adding STA UI
  coverage).

### Performance
- **Faster Window Enumeration & Save/Restore** — Added per-pass PID caching and lightweight
  fast-skipping in `WindowInventory`, lazy Explorer COM capture, `QueryExecutablePath` in place of
  `Process.MainModule`, lazy CRC-64 Jump List lookups with cross-save caching and direct stream
  reads, deduplicated/pruned folder fallback search, and instant named-pipe presence checks in
  `BrowserSessionBridge`.

### Fixed
- **Restore Correctness & Safety** — Fixed `ResourcePath` revalidation for VS Code workspaces,
  per-browser-family session filtering in restore approval, missing `MonitorId` tagging in
  `WindowService.GetWindowsWithPids`, redundant virtual-desktop move actions, Explorer exact folder
  path matching vs. leaf-name collisions, immediate cancellation handling across browser restore and
  virtual desktop moves, `SaveProgressWindow` / `RestoreProgressWindow` close safety before first
  render (#16), `NativeMessagingHost` shutdown cancellation and backoff, version-sibling process
  matching, and browser conflict prompt suppression during non-interactive restores.

## [1.7.0.4] - 2026-12-27

### Fixed
- Save Workspace includes eligible File Explorer windows while their captions or tab metadata
  are still loading (#23, #24).
- File Explorer capture preserves Windows Shell library locations and uses the visible order for
  their windows when it can match the tabs uniquely. Newly restored windows containing a library
  start at the first saved tab and restore the active tab separately (#23).

## [1.7.0.3] - 2026-12-06

### Fixed
- Restore can reuse a running Discord window after an update changes its executable path (#22).
- A missing active folder no longer blocks restoration of a multi-tab File Explorer entry (#21).

## [1.7.0.2] - 2026-11-24

### Fixed
- **Browser tab capture and restore (issue #19)** — The desktop app now reads and writes the
  connector's JSON field names, preserving browser profiles, tabs, and tab groups through
  capture and restore. The browser bridge keeps the pipe open until both stream wrappers finish,
  and restore reports when the connector could not process a saved session.

## [1.7.0.1] - 2026-10-28

### Added
- **Complete deterministic restore simulation matrix (WA-046)** — Eight versioned synthetic
  fixtures now cover monitor topology/mapping, mixed DPI, browser/PWA identity, VS Code projects,
  unavailable resources, and logical path aliases. Every valid fixture asserts complete entry-plan
  output; a corrupt-schema fixture proves rejection before planning. The runner remains read-only
  and never discovers or changes the real desktop.
- **Local workspace import/export (WA-033)** — Saved Workspaces now offers per-workspace exact or
  portable/redacted export with explicit metadata categories, plus a staged import preview that
  always creates a separate copy. Transfer schema v1 migrates to v2; changed, malformed, future,
  or oversized files never write local workspace storage.

### Changed
- **Firefox connector published** — The Mozilla-signed
  [WindowAnchor Browser Connector](https://addons.mozilla.org/en-US/firefox/addon/windowanchor-browser-connector/)
  is now available from Firefox Add-ons, and **Set Up Firefox** opens the exact public listing.

### Fixed
- **Restore no longer closes WindowAnchor (issue #16)** — Wait for the progress window's first
  render before running the restore, so WPF UI's title bar cannot access a destroyed window handle
  after a fast restore and unregister the global hotkeys.

## [1.7.0] - 2026-09-29

### Added
- **Virtual desktop topology restore (WA-022/WA-048)** — Windows 10/11 desktop discovery
  automatically includes eligible task windows on inactive desktops.
  Save Workspace groups by desktop and monitor, reading names/order from Explorer's read-only
  registry metadata with an observed-membership fallback; empty desktops remain visible.
  Restore now persists the ordered desktop topology, recreates missing desktops, maps legacy
  desktop IDs, and returns existing or newly launched windows to their mapped desktop automatically.
  The obsolete opt-in toggle was removed. Windows 11 uses build-selected private Shell interfaces
  for 23H2 and 24H2/25H2 because the public manager cannot create desktops or reliably move
  cross-process windows; failures remain non-destructive and are reported as skipped.
  Fixed the disabled-setting gate that previously hid desktop 2 even after the
  Shell-cloaked-window fix.
  Capture and matching also recognize application UIs owned by hidden/zero-area task proxies
  (such as IObit Uninstaller), using the owner's desktop membership without capturing its
  shadow windows. Restore moves both the hidden root-owner and visible Shell views; moving only
  the visible view left an owned application visible on the source desktop. Executable paths use
  limited-information process queries, including where
  enumerating another process's modules is denied. IObit's elevated UI rejects external geometry
  writes; WindowAnchor now records that one capability as a non-fatal warning without retrying or
  misreporting the otherwise successful restore. Close/minimize policies remain unchanged.
- **ATLauncher restore adapter** — Saved ATLauncher Java windows now start through the stable
  `ATLauncher.exe` bootstrapper. The primary window launches it once and the saved console entry
  waits for the same application instance, avoiding invalid bare `javaw.exe` launches.
- **Temporary display recovery (WA-030B)** — After a settled resolution, docking, or monitor
  excursion returns to the prior saved layout, WindowAnchor offers recovery from the tray. Users
  can disable it, keep the default ask-first behavior, or opt into automatic recovery; automatic
  recovery creates an Undo checkpoint and defers while a fullscreen foreground app is active.
- **Windows Terminal tab capture (WA-021)** — A per-tab profile and current directory can be
  confirmed during workspace save. An opt-in PowerShell prompt hook pre-fills tracked tabs using
  `WT_SESSION`/`WT_PROFILE_ID`; a single `wt` launch recreates their tab order and active tab.
  Missing directories are reported before launch; an unresolvable Terminal execution alias is
  attempted through Windows and reported as a launch failure if unavailable. Existing
  prototype saves must be recaptured because they did not contain real per-tab data.

## [1.6.1] - 2026-09-26

### Added
- **Windows 11 File Explorer tab sessions (#15)** — Named workspaces now save every folder tab
  associated with one Explorer window, restore missing tabs into that same revalidated window,
  reselect the saved active tab, and avoid opening duplicate tabs on repeated restores. Explorer
  tab paths remain opt-in with file/folder capture and are removed from portable-redacted exports.
- **VS Code workspace tracking (WA-017)** — High-confidence `.code-workspace` files and project
  folders are captured as explicit editor context, matched before generic title fallback, and
  restored through VS Code's supported new-window or reuse-window CLI behavior. Cursor keeps its
  established registered-handler fallback.
- **Firefox session restoration (WA-018)** — Added a separately packaged Firefox Desktop 142+
  connector with normal-window/tab capture, pinned and active state, tab groups, geometry,
  profile-scoped exact-URL reuse, private-window exclusion, and per-tab failure isolation. The
  package has a fixed Gecko ID, Mozilla native-host registration, explicit data-consent metadata,
  AMO listing metadata, and a warning-free `web-ext` validation path. The public Mozilla-signed
  listing is now live; a multi-profile signed-add-on round trip remains a manual verification gate.
- **Browser profile-aware restore (WA-019)** — Browser sessions now retain an opaque extension-local
  profile key, stable saved session/window linkage, and safe monitor/desktop-entry linkage. Restore
  can reuse an exact matching normal tab only within that profile, always reopen, or leave a
  matching tab untouched for review. `file://` URLs and legacy sessions without profile identity
  always open separately.

### Changed
- **Browser connector protocol v2** — The extension stores only a local opaque profile key, checks
  version compatibility, returns structured profile/conflict outcomes, and never requests account,
  cookie, password, page-content, or browsing-history access.

## [1.6.0] - 2026-09-22

### Added
- **Global keep-open identities (WA-012)** — Stable executable-name or AppUserModelID preferences
  apply the existing never-close policy across workspaces and remain removable in Settings.
- **Active-window rescue (WA-030A)** — The tray can move an insufficiently visible foreground
  window to the nearest current work area using a configurable visible-area threshold while
  preserving restored/maximized behavior.
- **Logical path aliases (WA-032)** — Per-device `${ALIAS}` mappings are captured alongside local
  executable, file, and launch paths and are resolved only after the exact saved path is unavailable.
- **Display topology stabilization (WA-008)** — Startup and display-change restore share a bounded,
  cancellable sampler that waits for monitor identity, geometry, work area, DPI, primary state, and
  orientation to settle before planning.
- **Workspace layout variants (WA-009)** — A logical workspace can persist, select, rename, and
  delete topology-specific placement sets without duplicating shared app/file/browser context.
- **Deterministic restore simulation groundwork (WA-046)** — `--simulate-restore <fixture.json>`
  runs the pure planner against versioned synthetic state and prints a redacted, diffable result.
  The fixture matrix is not yet complete; see `docs/implementation-status.md`.
- **Persistent-app manager** — Settings now presents globally preserved applications in an
  expandable app list with runtime icons, readable names, and one-click remove controls.

### Changed
- **Restore performance fast paths (WA-005A)** — Exact Resume no-ops still revalidate reviewed
  state but perform no mutation or wait. Routine preview/checkpoint defaults are quiet, browser
  checkpoint capture is bounded, and stage timings identify restore cost.
- **Application adapter architecture (WA-016)** — Chromium PWA, dedicated-browser, Explorer-folder,
  and generic Win32 capture/launch behavior now live in independently testable adapter files.
- **Service ownership cleanup** — Capture, desktop/native operations, matching, restore execution,
  storage/repositories/migrations, system integration, and workspace coordination now live in
  logical service subfolders. `WorkspaceService` delegates checkpoint, diagnostics, and layout-
  variant policy to focused collaborators.
- **Transfer and sync groundwork (WA-034, partial)** — The atomic generic folder transport remains
  internal groundwork only. It has no user-facing sync workflow, account integration, or automatic
  cross-device behavior.

### Fixed
- **Checkpoint and Undo hardening (WA-006A)** — Automated coverage verifies durability before
  mutation, failed-checkpoint rejection, conservative reconciliation, and undo-of-undo behavior.
  The ticket's real-Windows Restore/Exact Switch/Undo checklist remains a release gate.
- **Portable export isolation** — Layout variants now receive the same machine-path, monitor,
  browser, title, AUMID, and checkpoint redaction as primary entries.
- **Import name collisions** — An imported workspace with a duplicate display name receives a
  unique imported name instead of entering same-name recapture replacement behavior.
- **Folder sync writes** — Provider files use the shared atomic sibling-temp/replace writer, so a
  failed commit preserves the previous revision.
- **Legacy Store-app restores** — Older captures without an AppUserModelID now derive a stable
  package family from their versioned `WindowsApps` path, allowing a live updated app such as
  Spotify to match and move instead of being reported as missing.
- **Skipped editor entries** — A second VS Code/Cursor entry with only a saved title now explains
  that WindowAnchor cannot safely recreate its file or workspace context or move one live window
  twice. Routine preview remains off for plans that contain only safe skips.

## [1.5.2] - 2026-09-06

### Added
- **Explicit restore modes** — Each workspace can default to Repair, Move Existing, Resume, Launch
  Fresh, Exact Switch, or Preview Only, with one-off “Restore As” commands that do not rewrite the
  saved default.
- **Per-entry restore policy** — Entries can inherit the workspace mode or request reuse,
  launch-if-missing, always-launch-new, never-launch, never-close, or ignore-during-switch behavior.
  Existing workspaces migrate to the compatible Resume/inherit behavior.
- **Update-safe Squirrel executable recovery** — When a saved executable under an `app-<version>`
  directory is missing, WindowAnchor can select the newest immediate version sibling containing the
  exact same executable name inside a recognized Squirrel root. Arbitrary wildcard paths are not
  accepted.
- **First-run onboarding and permanent Help & Guide** — A fresh interactive install explains the
  notification-area workflow and offers direct Save Workspace and Settings actions. The same guide
  remains available from the tray and Settings with reference material for restore modes, entry
  policies, preview/checkpoint options, matching, privacy, browser support, and limitations.
- **Restore workflow preferences** — Settings can independently disable routine restore previews
  and pre-restore recovery checkpoints.

### Changed
- **Consistent restore entry points** — Tray, Settings, and restore hotkeys share the same preview
  policy and stable default-workspace resolution. A disabled routine preview still appears when a
  plan contains ambiguity or blockers that require a user decision.
- **Full reconciliation for Undo** — Undo Last Restore uses switch-style reconciliation so windows
  absent from the checkpoint are closed normally before the checkpoint layout is restored.
- **Settings schema v5** — Preview/checkpoint preferences and first-run completion are versioned.
  Existing installations migrate without receiving surprise onboarding; fresh interactive installs
  see it once, while minimized and native-messaging launches stay silent.
- **Workspace schema v5** — Restore mode and per-entry policy persist with stable workspace/entry
  identities and backward-compatible defaults.
- **Maintainability cleanup** — Oversized orchestration, matching, native-messaging, settings, and
  capture/restore implementations were split behind existing boundaries while preserving the public
  restore pipeline and adding equivalence tests.

### Fixed
- **Discord and other Squirrel apps after updates** — A stale versioned executable path no longer
  becomes a blocking missing resource when a valid newer sibling installation can be resolved.
- **Restore Default hotkey divergence** — Hotkey restores now use the same default-workspace lookup
  and manual preview behavior as tray and Settings restores.
- **Optional low-friction restore** — Users who prefer one-click operation can skip routine review
  and/or checkpoint capture without disabling matching safety, staleness checks, bounded readiness,
  placement verification, or execution serialization.
- **Checkpoint Undo scope** — Recovery now restores the captured desktop context instead of only
  adding/moving saved windows and leaving unrelated windows behind.
- **Adapted edge placement** — Semantic targets use visible DWM frame bounds and compensate for
  invisible resize borders, avoiding the common inset from a monitor edge after topology changes.
- **Native-messaging framing robustness** — Connector framing uses bounded exact reads and rejects
  malformed or oversized messages without partially processing them.

## [1.5.1] - 2026-09-05

### Added
- **Matching confidence and ambiguity resolver** — Deterministic service-layer thresholds now classify exact, strong, probable, ambiguous, missing, and ineligible outcomes. Candidates inside the top-vs-runner-up safety margin receive no automatic HWND assignment.
- **Interactive ambiguity resolution** — Restore Preview exposes candidate title, process/class, monitor, bounds, score, confidence, and evidence; selecting a candidate derives a new immutable plan while preserving session-wide one-HWND ownership.
- **Optional learned matches** — User-approved choices can be persisted by stable workspace/entry IDs plus composite application identity. HWND/PID and title-only hints are never stored, and all remembered choices can be cleared in Settings.
- **Application readiness engine** — Approved launches now progress through `NotStarted`, `ProcessStarted`, `WindowFound`, `Ready`, `TimedOut`, or `Failed` using process existence, safe identity matching, responsiveness, and stable title/class/bounds observations.
- **Adapter readiness strategies** — Application-specific strategies can override the generic stability rule while retaining the shared ambiguity-safe window matcher.
- **Post-restore placement verification** — Assigned windows are re-read after a short settling
  interval and compared with planned normal bounds/state using DPI-aware tolerance. Mismatches use
  bounded same-HWND retries and report `Applied`, `Rejected`, `MovedByApp`, or `WindowGone` with
  retry count and strategy.
- **Placement verification strategies** — Application adapters may override verification delay,
  tolerance, and retry count without bypassing matching or session-wide HWND ownership.
- **Semantic and normalized window layouts** — Workspace schema v4 stores source monitor bounds,
  work areas, DPI, normalized X/Y/W/H, horizontal/vertical anchors, and detected full, half, third,
  centered, or custom layouts alongside legacy exact pixels.
- **Reviewed workspace switching** — Tray, Settings, and switch hotkeys now show the same confidence,
  ambiguity, evidence, and adapted-placement preview used by manual restore.
- **Transactional pre-restore checkpoints** — Restores, adaptive/automatic restores,
  align-and-minimize, workspace switches, and undo capture the current desktop through the shared
  snapshot pipeline and atomically persist it before the first mutation. A failed checkpoint blocks
  the operation without moving, minimizing, closing, or launching anything.
- **Undo Last Restore** — The tray exposes the latest healthy recovery point. Undo restores it
  through the normal planner and first captures a new safety checkpoint, making undo itself
  recoverable.
- **Bounded checkpoint storage** — Versioned recovery metadata and a reconstructable metadata index
  support a default maximum of ten checkpoints retained for seven days. Expired/oldest checkpoints
  are pruned without scanning named workspaces, and corrupt checkpoint files are isolated.
- **Restore progress window** — Manual restore, switch, hotkey restore, and undo now identify the
  active checkpoint, resource, browser, launch, readiness, close-wait, and placement stage, with
  item counts, continuously updating elapsed/limit timing, and safe cancellation.

### Changed
- **Settings schema v3** — Existing settings migrate automatically to the learned-match-capable schema without changing prior preferences.
- **Safer reconciliation** — Legacy and post-launch matching paths now leave close candidates unresolved instead of selecting the lowest HWND.
- **Signal-driven launch reconciliation** — Fixed three-second/two-second restore sleeps were replaced by cancellable 250 ms polling with a 45-second per-entry timeout. Ready entries are positioned immediately while slower entries continue independently, and a wait starts only after a successful launch/browser action related to that entry.
- **Startup restore scheduling** — Startup restore is queued at dispatcher idle instead of imposing an unrelated two-second delay.
- **Topology-aware placement policy** — Identical monitor geometry uses exact saved pixels; changed,
  resized, rotated, taskbar-adjusted, mixed-DPI, or missing-monitor topologies use semantic/normalized
  work-area placement. Legacy rectangles remain supported and are clamped fully on-screen.
- **Destination-window preservation during switching** — Approved target HWNDs remain open and are
  reused; only unrelated close candidates receive `WM_CLOSE`.
- **Pre-cancelled restore safety** — Cancellation before the transaction durability gate now performs
  zero mutation instead of allowing an initial window move.
- **Bounded capture discovery** — Recovery checkpoints use fast title, Explorer-folder, PWA, and
  browser metadata without parsing Jump Lists or recursively scanning user folders. Comprehensive
  named saves retain Jump List discovery and share one five-second Tier-3 folder-search budget
  instead of paying an unbounded cost per window.

### Fixed
- **Slow restore and switch startup** — Pre-restore checkpoints no longer rebuild every Windows
  jump-list or recursively search Documents, Desktop, Downloads, and OneDrive. VS Code/Cursor
  workspace suffixes are no longer mistaken for part of a filename. Transactional checkpoints also
  skip per-application Jump List parsing, preventing a large or locked Chrome list from blocking a switch.
- **Readiness timeout wall clock** — The readiness limit now includes time spent probing windows
  and processes; expensive observations can no longer stretch it beyond its configured 45 seconds.
- **Changeable ambiguity choices** — Selecting a different candidate after initially resolving an
  ambiguous entry now updates the immutable plan and keeps exactly one radio button visibly selected.
- **Expected switch closures marked stale** — Candidate HWNDs intentionally closed by the active
  workspace-switch transaction may disappear without invalidating selected target assignments;
  newly appearing eligible candidates still invalidate the reviewed plan.
- **Background surfaces captured as apps** — Window selection now uses native task semantics
  (`WS_EX_TOOLWINDOW`, `WS_EX_NOACTIVATE`, `WS_EX_APPWINDOW`, ownership, and
  DWM cloaking) instead of product, process, class, or title blacklists. Existing running processes
  with no eligible task window are explained and skipped without a readiness timeout.
- **Unrelated readiness waits** — A successful launch no longer starts polling every passive wait
  in the plan. Each wait is correlated with its own launch, browser-session restore, or a successful
  launch for the same stable application identity.
- **Unsafe duplicate and hosted-window assumptions** — Captured window multiplicity is preserved,
  while session-wide HWND ownership prevents one live window from satisfying multiple entries.
  Cross-process matching requires an exact AppUserModelID within the same package family;
  title-only runtime-host exceptions were removed.
- **Endless switch waiting notifications** — The switch close phase tracks only HWNDs it actually
  asked to close instead of polling the broader transient-risk inventory. A newer switch cancels
  the previous one, execution is serialized, timeout uses wall-clock time, and waiting toasts are
  rate-limited.
- **Missing-monitor off-screen restoration** — Fallback placement is rebased into the selected
  monitor work area and cannot remain fully outside the visible desktop.
- **Target-DPI double scaling** — Planner-produced final coordinates are no longer rescaled using
  the live window's pre-move monitor DPI.
- **Store/MSIX paths invalidated by app updates** — Stale versioned `WindowsApps` executables are
  rebound to the currently registered package and activated through the stable
  `PackageFamilyName!ApplicationId`; the missing old path is now a warning instead of a blocker.

## [1.5.0] - 2026-09-01

### Added
- **Chrome Web Store connector setup** — The published WindowAnchor Browser Connector is now available from the [Chrome Web Store](https://chromewebstore.google.com/detail/windowanchor-browser-conn/liiklnjpifhhmjncifbjjfgplonkkinh). Choosing Set Up Chrome registers the current-user native host for the published extension and opens the store listing.
- **Restore plan preview and per-entry controls** — Manual tray and Settings restores now show exact, adapted, ambiguous, skipped, and missing outcomes before changing the desktop. Individual entries can be disabled without mutating or recomputing the original plan.
- **Stale-preview protection** — Approved HWNDs, candidate inventories, browser capability, executables, files, folders, and URLs are revalidated before execution. A changed preview is rejected with a structured explanation instead of silently replanning or applying stale actions.
- **Pure restore planning and structured execution** — Restore intent is now an immutable, privacy-redactable plan consumed by an executor with per-entry and per-action results.
- **Stable workspace and entry identities** — Versioned workspace/settings schemas migrate legacy data while preserving ID-based references.
- **Privacy-safe diagnostics foundation** — Structured logging classifies and redacts sensitive paths, URLs, titles, identifiers, workspace names, and command lines.

### Changed
- **Safer persistence** — Named workspaces, checkpoints, and temporary captures use isolated typed repositories and atomic file replacement.
- **Testable restore boundaries** — Window inventory, mutation, process launching, browser restoration, resources, and clocks are independently injectable.
- **Manual versus automatic restore flow** — Manual restore commands use preview and approval; startup, display-change, and configured hotkey restores retain the existing one-click behavior.

### Fixed
- **Session-wide HWND ownership** prevents two saved entries from claiming the same live window across restore phases.
- **Browser and web-app identity separation** prevents ordinary browser windows, dedicated-site windows, and installed PWAs from consuming one another's restore slots.
- **Disabled align/minimize entries** remain untouched and protected from the terminal minimize action.
- **Preview button labels** no longer show literal access-key underscore prefixes; Tab, Enter, Escape, and automation behavior remain intact.
- **Verifiable release assets** now include a CI-generated `SHA256SUMS.txt` matching the uploaded executable and browser connector.

## [1.4.2] - 2026-08-29

### Fixed
- **Tray workspace submenu stays open while moving the pointer into it** — The tray-only template uses a stable, slightly overlapping popup together with a 250 ms close grace period. Entering either the header or submenu cancels the pending close, so the left-opening workspace commands remain accessible at normal pointer speeds.

## [1.4.1] - 2026-08-29

### Added
- **Browser extension review submission** — The WindowAnchor browser connector has been submitted for review and is being evaluated for Chrome Web Store distribution.
- **Manual installation flow documented** — Local testing and manual install instructions are now included for the browser connector and the native host registration process.
- **Complete release assets** — GitHub releases now include both the self-contained Windows executable and a browser connector ZIP with the local registration script and instructions.

### Fixed
- **Browser setup is now user-controlled and quiet when incomplete** — Settings detects installed supported browsers and opens the selected browser's extension page for setup. The connector now handles a missing native host without repeated unchecked `Specified native messaging host not found` errors.
- **Browser Extension MVP** — Added a Chromium Manifest V3 connector that captures and restores selected browser tabs, pinned state, tab groups, active tabs, and browser window bounds through the documented native-messaging protocol. Incognito tabs and unsupported/internal URLs are excluded.
- **WindowAnchor notifications can be disabled** — Settings now includes a persisted toggle for the app's system-tray progress and completion messages. This does not change notifications for Windows or other applications.
- **Installed web apps (PWAs) are no longer treated as plain browser windows** — Web apps installed from Chrome, Brave, Edge or another Chromium browser (e.g. Insilico Terminal, aggr.trade) run inside `chrome.exe`/`brave.exe` and use the same window class as a normal browser window. WindowAnchor identified them only by executable + class name, so restoring a layout opened a fresh browser window instead of the app. Every window's `AppUserModelID` is now captured; web-app windows are matched against the Start-Menu shortcut the browser created on install and relaunched through it. Window matching requires an exact `AppUserModelID` match, so a web-app entry can no longer claim a plain browser window (or vice versa).
- **Release workflow permissions and runtime compatibility** — The release job now has narrowly scoped write access, uses current Node 24-compatible GitHub actions, and uploads assets through GitHub CLI instead of the archived upload action.
- **Consistent application version** — Product, assembly, and file versions now report `1.4.1`.
- **OpenMcdf denial-of-service advisories** — Updated OpenMcdf from 3.1.0 to 3.1.4, which includes cycle detection fixes for crafted Compound File Binary inputs.

## [1.4.0] - 2026-08-28

### Added
- **WindowAnchor Browser Connector review submission** — The extension is now submitted for review and the project includes manual installation guidance for local use while the review is pending.
- **Local/manual setup instructions** — Steps for loading the extension locally in Chrome/Edge Developer Mode, registering the native host, and using the desktop app for testing.

### Changed
- **Release messaging updated for review state** — The release notes now explicitly state that the extension is under review and that local/manual installation remains available for users who want to test it before store publication.

### Fixed
- **Manual installation path validated** — Unpacked browser extension setup and native host registration have been tested for a local workflow without requiring the Chrome Web Store.

## [1.3.0] - 2026-03-01

### Added
- **Monitor Renaming** — Assign custom names to monitors in Settings → Monitors. Aliases replace hardware names (e.g. “Generic PnP Monitor”) throughout all dialogs: Save Workspace, Selective Restore, View & Edit Windows. Aliases are keyed by stable EDID-based MonitorId and persist across reboots.
- **Switch Workspace** — Instant context switching: closes all open windows, then restores the target workspace. Available from the workspace context menu (“Switch to Workspace”), the system tray menu (“Switch to: …”), and via the new **Ctrl+Alt+Shift+W** hotkey (switches to the default workspace).
- **Switch to Default hotkey** — New configurable `SwitchDefault` keyboard shortcut (default: Ctrl+Alt+Shift+W) for one-key context switching to the default workspace.
- **Switch Slot hotkeys** — Three new `SwitchSlot1/2/3` keyboard shortcuts (default: Ctrl+Alt+Shift+1/2/3) for one-key context switching to workspace slots 1, 2, and 3 respectively (mirrors the Restore Ctrl+Alt+1/2/3 hotkeys but closes all open windows first).

### Changed
- Settings window now includes a “Monitors” section listing all connected displays with editable alias text fields.
- System tray “Workspaces” submenu now shows both “Restore:” and “Switch to:” entries for each saved workspace.

## [1.2.0] - 2026-03-01

### Added
- **Default Workspace Setting** — Choose what happens when WindowAnchor starts: restore a specific workspace, restore the most recently saved one, ask via a picker dialog, or do nothing. Configured under Settings → Startup.
- **Selective Window Save** — The save dialog now shows a per-window checkbox list grouped by monitor. Password managers (KeePass, 1Password, Bitwarden, etc.) and incognito/private browser windows are unchecked by default.
- **Global Keyboard Shortcuts** — Six built-in hotkeys for quick save, restore default, restore workspace #1/#2/#3, and open settings (default: Ctrl+Alt+S/R/1/2/3/W). Shortcuts are fully customisable in Settings → Keyboard Shortcuts.
- **Workspace Ordering** — Reorder workspaces via Move Up/Move Down in the context menu. The first three workspaces map to the Ctrl+Alt+1/2/3 hotkeys. Slot badges (#1, #2, #3) and a ★ default indicator are displayed in the workspace list.
- **Set as Default from Context Menu** — Right-click any workspace row → "Set as Default" to mark it as the startup workspace, or "Remove as Default" to clear it.
- **Browser Session Restore** — Chromium-based browsers (Chrome, Edge, Opera, Brave) launched without a specific URL now receive `--restore-last-session` to reopen previous tabs.
- **Settings Persistence** — All new settings (startup behaviour, hotkey customisations, workspace order) are saved to `%AppData%\WindowAnchor\settings.json`.

### Changed
- Save Workspace dialog redesigned from per-monitor checkboxes to a per-window checkbox list with smart exclusions.
- Settings window expanded with Startup Behavior, Keyboard Shortcuts, and workspace ordering sections.
- Tray menu and hotkey-based workspace restore now honour the user's custom display order.

## [1.1.1] - 2026-02-20

### Fixed
- Improved JumpList detection for Office Click-to-Run (MS 365) by bypassing `AppVLP.exe` redirection via process-name indexing.
- Added CRC-64/Jones hash lookup for direct per-app Jump List resolution (reliable for non-default handlers).
- Implemented "Tier 1.5" exact-filename matching against a larger (50) Jump List pool to catch files outside the top 10.
- Resolved Phase 2 restore collision where bare exe launches would "steal" DDE slots from pending document launches.
- Fixed Cursor AI editor support (added as Electron candidate for workspace folder promotion).
- Added missing title patterns for Adobe Acrobat, Notepad3, and Atom.
- Added detailed `[FileDetect]` debug diagnostics to `app.log` for troubleshooting file-path extraction.

## [1.1.0] - 2026-02-19

### Added
- Per-monitor workspace save/restore
- File detection via title parsing and jump lists
- Selective restore dialog (choose which monitors to restore)
- Progress window during workspace save

### Changed
- Unified "Monitor Profiles" and "Workspaces" into single feature

## [1.0.0] - 2026-02-18

### Added
- Initial release
- Basic window position save/restore
- Monitor fingerprinting
- System tray integration

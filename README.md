# WindowAnchor

**Save your workspace, not just your window positions.**

WindowAnchor restores your working environment on Windows: applications, window layouts, open documents and folders, browser sessions, File Explorer tabs, Windows Terminal tabs, and virtual desktop assignments.

Save a workspace once, then return to it after a restart, a monitor change, or a switch between projects. WindowAnchor reuses existing windows where appropriate and opens missing resources when supported.

[![Latest release](https://img.shields.io/github/v/release/marvintrvl/WindowAnchor)](https://github.com/marvintrvl/WindowAnchor/releases/latest)
[![Downloads](https://img.shields.io/github/downloads/marvintrvl/WindowAnchor/total)](https://github.com/marvintrvl/WindowAnchor/releases)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue)](LICENSE)

**[Download WindowAnchor](https://github.com/marvintrvl/WindowAnchor/releases/latest)** · [Report a problem](https://github.com/marvintrvl/WindowAnchor/issues) · [Roadmap](Roadmap.md)

![WindowAnchor's saved workspace management screen](docs/screenshots/settings_saved_workspaces.png)

## What can WindowAnchor restore?

| What you save | What WindowAnchor can restore |
| --- | --- |
| Applications | Match existing windows or launch missing applications, depending on the selected restore mode. |
| Window layouts | Window positions, sizes, window states and monitor assignments, including DPI-aware adaptation to changed display arrangements. |
| Documents and folders | Supported document and folder paths, including multiple windows belonging to the same application. |
| File Explorer | Independent Explorer windows, their folder tabs, tab order and active tab. Missing tabs are reconciled without unnecessarily duplicating existing tabs. |
| Chrome and compatible Chromium browsers | Supported browser windows, tabs, active and pinned state, tab groups and profile-aware session matching through the browser connector. |
| Firefox | Supported browser sessions through the Mozilla-signed add-on, including profile-aware tab restoration. |
| Windows Terminal | Confirmed tab profiles, starting directories, tab order and active tab. An optional PowerShell integration helps capture current directories. |
| Visual Studio Code | Supported folders and workspace files. |
| Installed PWAs | Supported Chromium web applications using application-specific identity and launch information. |
| Virtual desktops | Saved desktop assignments; recreation of missing virtual desktops on supported Windows 11 builds. |

WindowAnchor uses application-specific adapters where Windows does not provide a general session API. Support varies by application and Windows build; this is not a full memory snapshot of running programs.

## Get started

1. Download `WindowAnchor-v<version>.exe` from the [latest release](https://github.com/marvintrvl/WindowAnchor/releases/latest). The release also includes `SHA256SUMS.txt` for verification.
2. Run the executable. WindowAnchor operates from the Windows notification area.
3. Arrange your desktop and open the windows, files, folders and tabs you want to keep.
4. Right-click the tray icon, select **Save Workspace**, choose the windows to include, and name the workspace.
5. Restore it from the tray, Settings, or a configured hotkey.

Enable **Save open files** when capturing supported document, folder, Explorer-tab and Terminal-tab context. Browser sessions require the corresponding connector (see below).

![WindowAnchor workspace actions in the system tray](docs/screenshots/tray_workspace_actions.png)

## Choose how a workspace is restored

You do not always want to reopen everything. Each workspace can have its own restore mode and per-entry policies.

| Mode | When to use it |
| --- | --- |
| **Resume** | Return to your saved workspace: reuse matching windows and launch missing applications where supported. |
| **Repair** | Correct the placement of existing windows that have drifted from their saved layout. |
| **Move Existing** | Reposition available windows without launching missing applications. |
| **Launch Fresh** | Prefer opening a distinct window rather than reusing an existing one, where supported. |
| **Exact Switch** | Switch to a different workspace, reconcile unrelated windows and restore the target workspace. A recovery checkpoint is required. |
| **Preview Only** | Inspect the planned operations, missing resources and ambiguous matches without changing the desktop. |

WindowAnchor can ask you to review uncertain matches before making changes. One live window cannot be assigned to multiple saved entries.

## Browser connectors

Both official browser connectors are published and available to install. They are companion extensions for the WindowAnchor desktop application.

| Browser | Download | Setup |
| --- | --- | --- |
| Chrome / Chromium | [Chrome Web Store](https://chromewebstore.google.com/detail/windowanchor-browser-conn/liiklnjpifhhmjncifbjjfgplonkkinh) | **Settings → Browser Integration → Set Up Chrome** |
| Firefox | [Firefox Add-ons](https://addons.mozilla.org/en-US/firefox/addon/windowanchor-browser-connector/) | **Settings → Browser Integration → Set Up Firefox** |

Use the setup action to register WindowAnchor's native messaging host, and install the extension in the relevant browser profile. The Chromium connector also supports compatible browsers such as Edge, Brave and Opera; see the [browser integration guide](docs/browser-integration.md) for setup details.

Browser capture is opt-in through the selected workspace windows. The connectors preserve supported tab URLs, titles, order, active/pinned state, tab groups and browser-window state. They do not capture passwords, cookies, general browsing history, page contents, form data or private/incognito windows. Firefox container identities are not restored.

## Application-specific restoration

### File Explorer

With **Save open files** enabled, WindowAnchor saves the tabs belonging to each selected Explorer window. Restoring a workspace adds missing tab occurrences to the assigned window, preserves unrelated tabs and reselects the saved active tab. Repeating a restore is designed not to create extra copies of already restored tabs.

Windows 11 native tabs and supported Shell locations are handled by the Explorer integration.

### Windows Terminal

Terminal restoration captures confirmed profiles, starting directories, tab order and active selection. To prefill this information from PowerShell tabs:

1. Download `WindowAnchor-Terminal-Integration-<version>.ps1` from the matching desktop release.
2. Place the script in a stable location and add the following line to your PowerShell profile, using its actual saved filename:

```powershell
. 'C:\path\to\WindowAnchor-Terminal-Integration-<version>.ps1'
```

3. Open the profile with `notepad $PROFILE`, save the change and restart the tab. A short `[WA:...]` marker in the title indicates tracking is active.
4. When saving a workspace, use **Configure Terminal tabs** to review or correct profiles and directories.

Windows PowerShell and PowerShell 7 use separate profile files. Untracked cmd, WSL and non-PowerShell tabs require manual values. Removing the profile line disables tracking; old prototype workspace captures should be recreated.

Terminal command history, running programs, split panes and arbitrary shell state are not restored.

## Multiple monitors and virtual desktops

- Save windows across multiple monitors and virtual desktops.
- Restore layouts with DPI-aware placement when resolutions or monitor arrangements change.
- Recreate missing virtual desktops and move matched or launched windows to their saved desktop on supported Windows 11 builds.
- Recover a saved layout after a temporary display change, docking or resolution change.

Virtual-desktop restoration uses build-selected Windows Shell interfaces because the public API does not expose all required operations. It does not delete extra desktops or automatically switch the visible desktop. Unsupported operations are reported rather than silently treated as successful.

## Recovery, privacy and portability

- **Checkpoints and undo:** Exact Switch and Undo require a durable checkpoint before desktop reconciliation. Routine restore checkpoints are optional.
- **Safe window closing:** normal Windows close requests are used; applications are never forcibly terminated.
- **Restore diagnostics:** inspect per-entry results, skipped operations and warnings; diagnostic exports redact sensitive workspace data.
- **Local data:** workspace state is stored in `%AppData%\WindowAnchor`. No account or cloud service is required.
- **Workspace transfer:** export an individual workspace as an exact backup or portable/redacted file. Import preview and category controls help avoid unwanted data disclosure or overwriting existing workspaces. See [workspace import and export](docs/workspace-import-export.md).

Exact exports may contain private paths and browser URLs. Keep them private. Password managers and private browser windows are excluded by default. See the [privacy policy](privacy-policy.md).

## What WindowAnchor cannot restore

WindowAnchor cannot restore arbitrary internal application state that is not exposed by Windows or the application itself. It cannot recover unsaved editor buffers, resume running terminal commands, restore arbitrary dialog state, or reopen proprietary project state without a supported integration.

Some elevated applications can reject external window placement. Virtual desktop and application-specific behavior depends on the Windows build and application capabilities. Windows 11 provides the native Explorer-tab functionality; functionality on older Windows versions differs.

The [implementation and verification status](docs/implementation-status.md) distinguishes automated coverage, live Windows checks and remaining manual verification.

## Build and contribute

The desktop application is written in C# using .NET 8 and WPF. Build and test on Windows with the .NET 8 SDK:

```powershell
dotnet test WindowAnchor.sln --configuration Release

dotnet publish src/WindowAnchor/WindowAnchor.csproj -c Release -r win-x64 `
  --self-contained true -p:PublishSingleFile=true -p:PublishReadyToRun=true
```

See the [build guide](build.md) and [contributing guide](CONTRIBUTING.md) before opening a pull request.

If a restore does not behave as expected, please include your WindowAnchor version, Windows version/build, the application or resource affected, reproduction steps and a redacted diagnostic report in a [GitHub issue](https://github.com/marvintrvl/WindowAnchor/issues).

## Documentation

- [Changelog](CHANGELOG.md)
- [Roadmap](Roadmap.md)
- [Architecture](docs/architecture.md)
- [Implementation and verification status](docs/implementation-status.md)
- [Browser integration](docs/browser-integration.md)
- [Workspace import and export](docs/workspace-import-export.md)
- [Restore simulation](docs/restore-simulation.md)

## License

[MIT License](LICENSE).

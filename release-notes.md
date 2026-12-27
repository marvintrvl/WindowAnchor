# WindowAnchor v1.7.0.4

- Save Workspace lists File Explorer windows even while Windows is still supplying their captions or tab details. [Issue #24](https://github.com/marvintrvl/WindowAnchor/issues/24)
- Save and restore preserve the Documents library as a Windows Shell location. A newly restored Explorer window starts at the first saved tab and then selects the saved active tab. Save the workspace again after updating to capture any previously omitted windows or tabs. [Issue #23](https://github.com/marvintrvl/WindowAnchor/issues/23)

## Downloads

- `WindowAnchor-v1.7.0.4.exe` — self-contained Windows x64 application.
- `WindowAnchor-Browser-Connector-v1.7.0.4.zip` — optional Chromium connector.
- `WindowAnchor-Firefox-Connector-AMO-v1.7.0.4.zip` — unsigned Firefox review and development package. Firefox Release and Beta users can install the [Mozilla-signed connector](https://addons.mozilla.org/en-US/firefox/addon/windowanchor-browser-connector/).
- `WindowAnchor-Terminal-Integration-v1.7.0.4.ps1` — optional PowerShell prompt integration.
- `SHA256SUMS.txt` — checksums for the four versioned downloads.

Windows may show a security prompt for the unsigned executable.

## Updating

1. Exit WindowAnchor from its tray menu.
2. Download `WindowAnchor-v1.7.0.4.exe` and verify its checksum.
3. Replace the previous executable or run the new file directly. If the executable path changes, run the browser setup again so the native host points to the new file.

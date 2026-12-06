# WindowAnchor v1.7.0.3

- Restore can match a running Discord window that still uses an older version from the same installation after an update (#22).
- Restoring a multi-tab Explorer window can continue when its saved active folder is unavailable. WindowAnchor attempts the saved tabs individually and reports any it could not open (#21).

## Downloads

- `WindowAnchor-v1.7.0.3.exe` — self-contained Windows x64 application.
- `WindowAnchor-Browser-Connector-v1.7.0.3.zip` — optional Chromium connector.
- `WindowAnchor-Firefox-Connector-AMO-v1.7.0.3.zip` — unsigned Firefox review and development package. Firefox Release and Beta users can install the [Mozilla-signed connector](https://addons.mozilla.org/en-US/firefox/addon/windowanchor-browser-connector/).
- `WindowAnchor-Terminal-Integration-v1.7.0.3.ps1` — optional PowerShell prompt integration.
- `SHA256SUMS.txt` — checksums for the four versioned downloads.

Windows may show a security prompt for the unsigned executable.

## Updating

1. Exit WindowAnchor from its tray menu.
2. Download `WindowAnchor-v1.7.0.3.exe` and verify its checksum.
3. Replace the previous executable or run the new file directly. If the executable path changes, run the browser setup again so the native host points to the new file.

# Launcher VI InfoHost

This module vendors Dafeiyu-Go's WinUI information window for Launcher VI.

Source repository: `G:/DeepSeek DSH/DSH Works/Project/Dafeiyu-Go/Dafeiyu-Go-DeepSeek-Harness-Click-To-Run`

Source revision: `19ba427d17575aa2465adf3e6619d49cba07694f`, with the source working-tree changes present on November 28, 2026. The copied files are kept under `Shared/` so Launcher VI builds do not depend on the sibling checkout.

`LauncherVI.InfoHost.csproj` builds the helper as a self-contained WinUI process. The main project copies its complete output under `info-host/` after build and publish. `LauncherInfoWindowClient` sends one bounded UTF-8 JSON message through a random, current-user-only named pipe for each notification. The helper displays the message using the source `InfoWindow` animation and closes automatically; the client serializes notifications and terminates an active helper when Launcher VI exits.

The current protocol accepts display-only `Notice` messages. It does not carry commands, remote URLs, credentials, or update instructions. Notifications are muted and auto-dismiss after the normal information-window interval.

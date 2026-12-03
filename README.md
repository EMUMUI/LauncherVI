# LauncherV

Source for the Windows desktop launcher and the companion website console of Ramirinko Launcher VI.

- **Desktop:** C#, .NET 8, WinUI 3 / XAML (Windows x64).
- **Console and public landing page:** Node.js services and plain HTML/CSS/JavaScript.
- **Current app version:** `0.1.2-alpha.4`. Windows assembly and file versions are four-part and follow the project's version mapping rules: they are currently `0.1.2.3`, while the UI badge shows the release tag `0.1.2-alpha.4`.

## Current scope

This repository contains the desktop UI, the account authorization client, connection and personalization settings, the notification info window, the update client/helper, and the Launcher admin console and update service under `server/`. The corresponding features on the Xbox game repository, saves, and game path pages are currently a **safe front-end preview**: demo progress lives only in memory; no candidate repository code is downloaded, extracted, or run, and no user files are modified. Demo state must not be read as a real install or update.

The launcher landing page and the console service can be built and deployed independently; production host configuration, credentials, signing private keys, and actual release packages are not part of the source repository. The update publishing service only accepts packages signed by a trusted signing key, and signing keys must not be stored in this repository.

## Build the desktop app

Environment: Windows, the .NET 8 SDK, and the components required by the Windows App SDK. Using PowerShell:

```powershell
$env:DOTNET_CLI_HOME = Join-Path $PWD '.build-state/dotnet-home'
$env:NUGET_PACKAGES = Join-Path $PWD '.build-state/nuget-packages'
dotnet build .\LauncherVI.csproj -c Debug
```

Build output, the NuGet cache, and test temp files all stay inside the project directory and are excluded by `.gitignore`. Do not commit `bin/`, `obj/`, `.build-state/`, or signed release artifacts to Git.

## Targeted checks

```powershell
node --test .\server\test\server.test.js .\server\test\vi-console.test.js
node --test .\server\updates\test\update-feed.test.js
pwsh -File .\server\updates\test\deploy-plan.test.ps1
```

These tests do not deploy services and do not touch production accounts or production data. The WinUI desktop app can be verified separately with `dotnet build .\LauncherVI.csproj -c Debug`.

## Repository checks

```powershell
dotnet run --project .\tests\repository-builds\RepositoryBuildChecks.csproj -c Debug
dotnet run --project .\tests\adapter-contract\AdapterContractChecks.csproj -c Debug
dotnet run --project .\tests\precompile-progress\PrecompileProgressChecks.csproj -c Debug
```

Expected output, in order: `PASS: 139 repository build checks`, `PASS: 55 adapter contract checks`, `ALL PASS`. These checks run in-process and write nothing outside the project directory.

## Directory overview

- `LauncherVI.csproj`, `launcher-strings.json`, `launcher-defaults.json`, `app.manifest`: desktop project and configuration sources (the JSON is compressed into embedded `Resources/compiled/*.gz`).
- `src/`: desktop client sources, grouped by component.
  - `src/App/`: `App.xaml`, `Program.cs`.
  - `src/MainWindow/`: main window and its partials (home cards, quick entries, account, notifications, theme, updates).
  - `src/Settings/`: settings pane, per-page setting controls, appearance preferences, and focus frosting.
  - `src/Repository/`: repository page and repository picker.
  - `src/Connection/`: connection sources, proxy, and routing.
  - `src/Console/`: in-app log pane.
  - `src/Theme/`: theme packs, playback, keyboard sounds, and tier badges.
  - `src/Engine/`: engine layer (adapter manifests, catalog, builds, network, and similar).
  - `src/Shared/`: shared parts such as the account client, protocol, and window geometry.
- `site/`: static assets for the landing page (`index.html`, `styles.css`, `app.js`).
- `InfoHost/`: notification info window host.
- `Updates/`: signed update manifest verification and the update helper.
- `server/`: Launcher console, public landing page, and read-only update service.
- `tests/`: targeted checks for connection configuration and version display.
- `docs/`: startup logic research notes and protocol documentation.

## Licensing and third-party resources

This repository is licensed under the **PolyForm Noncommercial License 1.0.0** — see [`LICENSE.md`](LICENSE.md). In short: you may read, run, modify and share the code for any noncommercial purpose; you may not use it commercially.

Third-party components keep their own licenses and are not covered by the license above; `InfoHost/THIRD-PARTY-NOTICES.txt` records the notices for the info window. Game-related media and sound effects are not included in the release because redistribution rights could not be confirmed.

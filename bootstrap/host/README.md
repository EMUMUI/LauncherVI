# Launcher VI native apphost

Build after the SDK has produced the original Windows x64 `LauncherVI.exe`. Use a fresh staging path; the caller (not this script) replaces the SDK host in the publish directory after the build and other package checks succeed.

```powershell
& (Join-Path $repoRoot 'bootstrap/host/Build-Host.ps1') `
    -OutputFile $stagedExe -OriginalHost $sdkAppHost -RepoRoot $repoRoot
```

`RepoRoot` is the Launcher VI repository (the directory containing `LauncherVI.csproj`). `LAUNCHER_MINGW_BIN` is optional and takes precedence over `PATH`; if set, it must be the directory containing `g++.exe`. The script requires `x86_64-w64-mingw32`, uses C++17, and copies the original Win32 version, icon, icon group and manifest resources byte for byte, including their resource IDs and languages. No version is hard-coded. This does **not** copy an Authenticode signature; sign the final native executable after resource copying if your release process requires it. Neither the compiler nor the build-time resource copier is shipped.

## Publish contract

- The staged host becomes `LauncherVI.exe`, adjacent to `LauncherVI.dll`, `LauncherVI.deps.json`, `LauncherVI.runtimeconfig.json`, and the flat, self-contained win-x64 .NET runtime. The host calls the package's `hostfxr_main_startupinfo` with its own absolute EXE path, the package directory and the absolute managed DLL path. It does not launch `dotnet.exe`, find a global host, change the launcher working directory or spawn a second Launcher. The original wide arguments and hostfxr return code are preserved.
- `LauncherVI.runtime-files` is a required, packaging-generated list of **only** the flat .NET payload from the pinned official win-x64 runtime ZIP projected into the package (DLLs and optionally `createdump.exe`). Each row is `64 hexadecimal SHA-256 characters + two spaces + filename`; LF and CRLF are accepted, and an initial UTF-8 BOM is optional. List `hostfxr.dll`, `hostpolicy.dll`, `coreclr.dll`, `clrjit.dll` and `System.Private.CoreLib.dll` at a minimum. Do not include app or Windows App SDK files. The host validates the format and checks presence and file attributes; publish/repair are responsible for hash verification and source authenticity. Missing application files or invalid package metadata are not repair triggers.
- Place `LauncherVI.RuntimeRepair.exe` beside the host. It must be a standalone console executable precompiled for the system .NET Framework 4.x (not for the app-local modern .NET runtime it repairs). After native consent (default **No**), the host starts the helper directly by absolute path via `CreateProcessW` with `CREATE_NEW_CONSOLE` so it can show download progress and accept cancellation. It passes only `--install-dir` and the absolute package directory, using that directory as the child working directory. No shell or PowerShell script is invoked. The helper should return `0` only when repair is complete and nonzero on cancellation/failure. The host waits for it, checks the package once more, then loads app-local .NET in the original process only if both succeeded.
- `--launchervi-health-v1` as the first argument preserves the managed update handshake on healthy installs; any bootstrap failure returns without a dialog or an attempted repair. Rollback remains the updater's responsibility. The host neither validates nor logs the pipe arguments.

## No-UI probe

```powershell
$p = Start-Process -FilePath $publishedExe -ArgumentList '--probe-runtime' -Wait -PassThru
$p.ExitCode
```

The sole argument `--probe-runtime` makes an existence-only check; it does not load .NET, show UI, or start repair. If stdout is redirected by the caller it also emits `runtime-probe: <code>` and diagnostic details. A successful probe does not validate binary integrity or run the managed application.

| Code | Meaning before hostfxr runs |
| --- | --- |
| `0` | Probe passed |
| `110` | A listed runtime file is missing |
| `111` | Missing application files, missing repair executable when needed, or invalid/unreadable package files or manifest |
| `112` | User declined repair |
| `113` | Repair process could not complete or the post-repair check failed |
| `114` | Local hostfxr could not be loaded or does not export the required entry point |
| `115` | An unexpected bootstrap error prevented startup |

Once hostfxr runs, its return code takes precedence over this table.

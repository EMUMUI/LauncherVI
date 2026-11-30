# WinUI theme system acceptance report

Date: 2026-11-30
Build: Debug, `net8.0-windows10.0.22621.0`, x64
Evidence root: `.build-state/live-acceptance-20261130/`

## Summary

The final Debug build passed with zero errors. The video presenter teardown now clears the source and detaches the custom `MediaPlayer` before disposal. In the final acceptance run, the launcher intro played fullscreen, then returned to its original 1280x720 window with the title bar restored; the process remained alive and no new WER event was recorded for that build. Both V Legacy and V Classic layered loading reached a drawn first frame that the WinUI host accepted.

The work is not a full release sign-off. Mouse-click skip and audible overlap of rapid UI WAVs were not independently verified. Signed-in account theme entitlement and live playback of IV, V New, Online, and VI were also outside this run.

## Results

| Area | Result | Evidence |
| --- | --- | --- |
| Debug build with WinUI Analyzer 0.8.0 (`PrivateAssets=all`) | PASS, 0 errors; 8 `PRI249 Invalid qualifier: THEME-PLAYER` warnings | `.build-state/review-bin12/` |
| Localized launcher strings | PASS, 253 keys in each of `zh-CN`, `en`, `ja`, `zh-Hant` | Parsed `launcher-strings.json` |
| Interactive XAML automation IDs | PASS, 68 controls scanned; none missing or duplicated | XML scan of project XAML |
| Connection routing smoke | PASS, 17 checks | Temporary net8 harness linked `tests/connection-smoke/Program.cs` |
| Theme store | PASS, all six packages installed, reloaded, and uninstalled | `.build-state/theme-store-acceptance-final/ThemeStoreAcceptance.exe` |
| Renderer JavaScript syntax and V renderer harness | PASS; one first-frame signal, two layers drawn before it, HUD layers present | `node --check`; `.build-state/v-legacy-webview/v-legacy-smoke.mjs` |
| V Legacy live WebView | PASS: `ls14` selected, prepared, drawn, and first frame accepted; two-layer HUD rendered | `.build-state/live-acceptance-20261130/42-v10-game-loading-3s.png`; WinApp debug output |
| V Classic live WebView | PASS: `loadingscreen1` selected, prepared, drawn, and first frame accepted | `.build-state/live-acceptance-20261130/49-vclassic-debug-loading.png`; WinApp debug output |
| V Classic scene loop completeness | PASS by manifest check: all 12 non-opening scenes included; omitted `loadingscreen20` appended | Current `assets/theme-player/v-renderer.js` |
| Launcher intro and title bar | PASS: fullscreen hides title bar; natural 15-second completion restored 1280x720/title bar and process survived | `.build-state/live-acceptance-20261130/51-final-intro-fullscreen.png`, `52-final-intro-restored.png` |
| Space-key intro skip | PASS by window-scoped key injection; fullscreen returned to 1280x720 with process alive | `.build-state/live-acceptance-20261130/41-space-skip-restored.png` |
| Mouse-click intro skip | NOT VERIFIED: desktop automation declined to foreground the non-foreground target window | WinApp UI foreground guard |
| Settings layout and UI sound selector | PASS visually at 1262x711; narrow category/detail layout and separate sound card fit and scroll | `.build-state/live-acceptance-20261130/44-v10-personalization.png`, `45-v10-theme-sound-card.png` |
| Rapid overlapping UI WAV playback | CODE UPDATED, MIX NOT VERIFIED: each trigger owns a separate player; no final loopback capture was made | `LauncherThemeSoundPlayer.cs` |
| Signed-in account color entitlements | NOT TESTED: the isolated account remained signed out | `.build-state/live-acceptance-20261130/44-v10-personalization.png` |

## Corrections made during acceptance

- Reset the custom title-bar registration and `ExtendsContentIntoTitleBar` before entering fullscreen; restore the default presenter on a queued dispatcher turn after playback cleanup.
- Fixed video teardown order: pause when allowed, clear `MediaPlayerElement.Source`, detach via `SetMediaPlayer(null)`, then remove and dispose. If detach fails, retry once and do not dispose a player still attached to the presenter.
- Sent the anonymous JSON heartbeat through the direct cookie-free client because the public proxy allowlist rejects requests with bodies; `InvalidOperationException` now degrades to unavailable presence instead of escaping the UI callback.
- V game loading now skips the authored opening scene, preserves the first manifest order, and appends any declared game scenes omitted from that order.
- Added debug-only stage messages for scene selection, resource readiness, drawing, and host first-frame acceptance.
- Added stable automation IDs to settings and repository flyout controls; added the private WinUI Analyzer package.

## Code review notes

The launcher is WinUI 3, not a WPF migration. The requested PowerToys `wpf-to-winui3-migration` skill was used only as a lifecycle/API reference. The build still reports eight `PRI249` resource-qualifier warnings for `THEME-PLAYER`; they were not suppressed. No Release publish, `dist` rebuild, narrow-window matrix, or High Contrast session was run.

## Evidence chain

| Evidence | Finding | Path |
| --- | --- | --- |
| WER stowed context identified `CMediaPlayerPresenter::UpdateMediaPlayer` with `0x80004004`; source inspection found disposal without detaching the custom player | A native presenter/player lifetime error matched the crash site; teardown order was corrected and the final natural-end run passed | `LauncherThemePlayback.xaml.cs`; final fullscreen/restored screenshots above |
| Real WebView emitted `sceneSelected`, `sceneReady`, `frameDrawn`; C# logged accepted `firstFrame` | Layered V renderers now start at a game scene and avoid the preparation fallback in both tested variants | `assets/theme-player/v-renderer.js`; V screenshots above |
| Six archives installed/reloaded/uninstalled; 17 connection smoke assertions passed | Theme resource/package validation and connection proxy allowlist regressions passed | `.build-state/theme-store-acceptance-final/`; `.build-state/connection-smoke-net8/` |

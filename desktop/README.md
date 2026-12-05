# Deadsmile Games Launcher — Tauri

The new Windows desktop client uses Tauri 2 + Rust for its native host, React + TypeScript + Vite for the interface, and WebView2 for rendering. It replaces the old WinUI frontend without Electron.

The storefront is rebuilt around the supplied Epic Games Store reference: left navigation, compact top bar, Discover/Browse/News, game artwork grid and a right-side filter rail.

## Architecture and data compatibility

- Tauri owns the window lifecycle, deep-link registration, single-instance behavior and the native process boundary.
- Rust exposes a narrow command allowlist and communicates with a bundled, self-contained .NET worker using JSON-lines IPC. The worker reuses the existing `Deadsmile.Core` services.
- Authentication remains in the system browser and uses the existing state + PKCE exchange and `deadsmile://auth/callback`.
- Session cookies continue to use Windows DPAPI and the existing `winui-session.dat` file.
- The application continues using `Documents\Deadsmile Games Launcher`, the same game folders and the Core installation records. Startup scans the current catalog, indexes installed games and uses the existing recovery path for valid backups and legacy slug folders.
- The existing `winui/` project remains available as a rollback/fallback until the Tauri build has passed hands-on Windows 10/11 acceptance.

## Implemented

- [x] Tauri 2 window, native window controls, single-instance handling and `deadsmile://` deep links.
- [x] React storefront matching the supplied Epic layout, with responsive catalog grid, Discover/Browse/News, search, sorting, filters and details.
- [x] Newswire list and article details, screenshots/gallery, game information and rating references.
- [x] Library and wishlist, quick launch, download manager, pause/resume/cancel, install, launch/stop, update check and uninstall.
- [x] Reuse of Core installation scanning, installed-game recovery, safe install records and existing game folders.
- [x] Reuse of cloud-save and achievement services, including conflict alerts in the Tauri UI.
- [x] Browser authentication, PKCE callback, DPAPI session persistence, account profile, email change, privacy, TOTP, active sessions and itch.io connection.
- [x] Pre-registration and launcher release-check flow.
- [x] In-app activity notifications and Windows native notification integration.
- [x] PT-BR, English and Spanish strings for storefront, settings, account, downloads, notifications, forms and accessible labels.
- [x] Bundled .NET worker, JSON-lines RPC smoke test, Rust formatting/tests and Windows installer build workflow.

## Windows acceptance before replacing the fallback

The GitHub Actions workflows verify compilation, the worker RPC startup, Rust tests, security analysis and the WinUI fallback MSIX. Automated CI does not replace interactive acceptance on physical Windows 10/11 systems.

- [ ] Install and launch the packaged Tauri app on Windows 10 and Windows 11, then verify sign-in, sign-out and `deadsmile://` callback with the packaged protocol registration.
- [ ] Verify at least one existing installed game is recovered and can launch; test a fresh authorized download, pause/resume/cancel and uninstall.
- [ ] Verify native notification delivery while minimized, notification permission behavior and achievement/live events.
- [ ] Verify cloud-save conflict alert and recovery with test accounts/saves.
- [ ] Check common window sizes, 100–200% scaling, multiple monitors, keyboard navigation, screen readers and high contrast.
- [ ] Confirm the installer/update/release flow on a real Windows machine before switching the public distribution channel.
- [ ] Retire the WinUI fallback only after the above acceptance has passed.

## Development

On Windows with the .NET 10 SDK, Node 24, Rust stable and the WebView2 runtime:

1. Publish the worker:
   `dotnet publish desktop/worker/Deadsmile.Worker.csproj -c Release -r win-x64 --self-contained true -o desktop/src-tauri/binaries`
2. Install and build the frontend: `cd desktop`, `npm install`, then `npm run build`.
3. Start the desktop app with `npm run tauri dev`.
4. Build the Windows installers with `npm run tauri build`.

The `Build Deadsmile Tauri Launcher` workflow publishes the worker, smoke-tests its RPC, runs the TypeScript/frontend build, checks Rust formatting, runs Rust tests, builds Windows installers and uploads them as an Actions artifact.


## Desktop UI foundation

The desktop interface consumes Epic Design System semantic tokens from `@epicgames/eds-tokens` (MIT) and the Inter typeface from `@epicgames/epic-typeface-inter` (SIL Open Font License 1.1). The launcher’s layout and interactions are implemented independently; it does not use Epic Games marks, logos or brand artwork. This attribution does not imply Epic Games endorsement.

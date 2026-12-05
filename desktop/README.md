# Deadsmile Games Launcher — Tauri rebuild

The replacement desktop client moves the interface away from WinUI and onto the architecture used by the new Epic Games Launcher Preview as documented by technical inspection:

- Tauri 2 + Rust for the desktop window, process boundary and native commands.
- React + TypeScript + Vite for the storefront and account interface.
- WebView2 for the Windows renderer.
- A long-running .NET worker bridge reuses the existing Deadsmile.Core services while they are ported or replaced in the new native host.

The storefront layout is based on the supplied Epic Games Store reference: left navigation, compact top bar, Discover/Browse/News tabs, four-column artwork grid and a right filter rail. This is a new interface, not a reskin of the old WinUI pages.

## Migration guarantee

The existing winui/ project and Deadsmile.Core remain in the repository as the known-good fallback. The new Tauri client is not a replacement release until feature parity has been verified. The worker calls into the current Core for the functions that already exist there, including the secured API client, encrypted browser session, catalog, library sync, downloads, installation, launch/stop, cloud-save lifecycle, achievement polling, wishlist, pre-registration, account settings and itch.io connection status.

## Current implementation

- [x] Tauri 2 window with custom native window controls and deadsmile:// protocol registration.
- [x] React/TypeScript storefront matching the supplied Epic layout.
- [x] Public game catalog, search, sorting, genre/price filters and detail view.
- [x] Newswire list and article details.
- [x] Library, wishlist, downloads drawer and quick-launch rail.
- [x] Rust-to-.NET JSON-lines bridge running as a bundled self-contained worker.
- [x] Reuse the existing Deadsmile.Core API, download, installation, game, cloud-save and achievement services.
- [x] DPAPI-protected session persistence reusing winui-session.dat.
- [x] Browser authentication using the existing state + PKCE exchange and registered deadsmile:// callback.
- [x] Account profile, email-change request, privacy controls, TOTP and active sessions.
- [x] itch.io sync flow, pre-registration, update check and achievement notifications in the app.
- [ ] Run full Windows CI and fix integration/build findings.
- [ ] Visual QA against both supplied screenshots at common desktop and narrow window sizes.
- [ ] Feature-parity audit for avatar upload/cropping, desktop notifications, installed-game recovery, update installation, cloud-save conflict recovery and every localized text path.
- [ ] Only after parity and QA, retire the WinUI executable and make Tauri the only shipping client.

The feature-parity checklist is intentionally conservative: an existing feature is not counted as migrated until the new UI invokes it and its workflow is tested.

## Development

On Windows with the .NET 10 SDK, Node 24, Rust stable and the WebView2 runtime installed:

1. Publish the worker with dotnet publish desktop/worker/Deadsmile.Worker.csproj -c Release -r win-x64 --self-contained true -o desktop/src-tauri/binaries.
2. Install and build the frontend: cd desktop, npm install, then npm run build.
3. Launch the desktop app with npm run tauri dev.
4. Build installers with npm run tauri build.

The Windows workflow publishes the worker, type-checks React, runs Rust tests and builds the NSIS/MSI installers.

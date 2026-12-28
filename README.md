# Nuvio DR — Xbox Dev Mode and PC (UWP)

Native C# / XAML Universal Windows Platform (UWP) port of [NuvioMedia/NuvioTV](https://github.com/NuvioMedia/NuvioTV) designed for **Xbox One / Xbox Series X|S Developer Mode and Windows PC**.

## Fork / Attribution
Nuvio DR is an unofficial **UWP port/fork of [NuvioTV](https://github.com/NuvioMedia/NuvioTV)** by NuvioMedia and its contributors. It is a separate C#/XAML codebase targeting Xbox Developer Mode and Windows PC, tracking upstream Android TV features where they apply.

This project is licensed under the **GNU General Public License v3.0** — see [LICENSE](LICENSE). All upstream design, features, names and original source remain the property of the NuvioTV authors and contributors.

- Upstream repository: https://github.com/NuvioMedia/NuvioTV
- Upstream releases (Android TV reference): https://github.com/NuvioMedia/NuvioTV/releases

## Features
- **Stremio Addon Protocol**: Install, toggle, reorder, and query Stremio addons (`manifest.json`, `catalog`, `meta`, `stream`, `subtitles`), with progressive stream loading and inline `/meta/` stream fallback.
- **Nuvio Account & Multi-Profile Sync**: Sign in via QR device code or email to sync profiles and per-profile Stremio addons.
- **Phone QR Addon Manager**: Built-in LAN web manager on the Addons page so you can paste and manage addon URLs from your phone.
- **Dual Video Player (Native Xbox Hardware + LibVLC Fallback)**:
  - Defaults to Xbox's native `MediaPlayerElement` hardware pipeline for smooth 4K/HEVC playback and stable WASAPI audio.
  - Automatically falls back to `LibVLCSharp.UWP` (`VideoLAN.LibVLC.UWP`) for streams requiring custom proxy headers or unsupported codecs, with a one-click **Player: Native / VLC** toggle in the player OSD.
  - Defaults to English audio and English subtitles (embedded or addon), 75% subtitle scale in VLC, 30-second D-Pad Left/Right skip with toast feedback, audio/subtitle track picker, aspect ratio toggle, and next-episode prompt.
- **10-Foot Xbox Controller UI**: Collapsible left navigation rail, XY directional focus, Reveal focus highlights, active-content focus on navigation, and responsive TV-safe profile picker.
- **Debrid & Trakt**: Real-Debrid, TorBox, and Premiumize torrent/magnet resolution, local watch progress & library, and Trakt OAuth device-code scrobbling.
- **Nuvio Themes**: Live switching between Crimson, Ocean, Violet, Emerald, Amber, Rose, and White with optional AMOLED black background.

- **Linux / CachyOS port**: see [linux/README.md](linux/README.md) for the native Linux desktop port (.NET 8 + Avalonia + mpv, keyboard/mouse and controller, CachyOS/Arch packaging).

## Building & Deploying to Xbox Dev Mode
1. Open `Nuvio DR.sln` in **Visual Studio 2022** with the **Universal Windows Platform development** workload.
2. Restore NuGet packages (`LibVLCSharp.UWP`, `VideoLAN.LibVLC.UWP`, `Microsoft.NETCore.UniversalWindowsPlatform`, `Newtonsoft.Json`, `QRCoder`).
3. Select **Debug | x64** (or **Release | x64**).
4. **Option A — Deploy directly from Visual Studio**:
   - Switch the target to **Remote Machine**, enter your Xbox Dev Mode IP address, and set Authentication Mode to **Universal (Unencrypted Protocol)**.
   - Press **F5** or **Build → Deploy Solution**.
5. **Option B — Package `.msix` for Xbox Device Portal / `WinAppDeployCmd`**:
   - Right-click `Nuvio DR` → **Publish → Create App Packages → Sideloading** (`x64`).
   - Upload the generated `.msix` and `Dependencies\x64` packages via Xbox Device Portal (`https://<xbox-ip>:11443`) or deploy with `WinAppDeployCmd`.
   - Note: the MSBuild `_Test` MSIX is unsigned (`AppxPackageSigningEnabled=false`); sign it with the `CN=NuvioXboxDev` cert (`signtool sign /fd SHA256 /sha1 <thumbprint>`) before portal install **and before publishing it as a GitHub release asset** — the in-app PC updater downloads the asset and opens it with the OS installer, which rejects unsigned packages. PC users also need that cert trusted once in `LocalMachine\TrustedPeople` (in-app updates then upgrade in place, preserving sign-in/data). Xbox updates do not use the packaged installer (loose deploy via WinAppDeployCmd, Option C).

6. **Option C — Loose deploy via WinAppDeployCmd (recommended for updates; preserves login/data)**:
   - Build Release, then copy + register the loose layout with the VS deployment tool (no PIN needed once the device is paired/discovery-enabled):
     - `WinAppDeployCmd deployfiles -file NuvioXbox\bin\x64\Release\ilc\AppxManifest.xml -remotedeploydir NuvioXbox -ip <xbox-ip>`
     - `WinAppDeployCmd registerfiles -remotedeploydir NuvioXbox -ip <xbox-ip>`
   - Verified to preserve sign-in and app data across updates (same mechanism as VS F5 Remote Machine deploy).
   - ⚠️ Do **not** substitute the Device Portal REST loose flow (`POST /api/app/packagemanager/upload` + `POST /api/app/packagemanager/register`) for updates: that register endpoint **wipes package data** (observed: addons reset to defaults, progress deleted, signed out). It remains fine for a first install on a clean console.

### Preserving login & data across updates

- Login tokens/profiles live in `LocalSettings`; settings, addons, library and progress are JSON files in `LocalFolder` (`LocalState`: `nuvio_settings.json`, `nuvio_addons.json`, `nuvio_progress_*.json`). All of it sits in the per-user package data folder keyed by package family (`NuvioMedia.NuvioXbox_3qjdmx82m2dbr`), which stays stable as long as the manifest `Identity Name`/`Publisher` never change.
- **In-place updates preserve data:** VS/WinAppDeployCmd loose deploy over an existing loose install (Options A/C), local `Add-AppxPackage -Register` on PC, and packaged-over-packaged updates. The Device Portal REST `register` endpoint does **not** preserve data (see Option C warning).
- **Uninstall deletes package data** (login included). The OS also blocks packaged↔loose conversion while the other kind is registered, so converting requires an uninstall — treat that as a one-time, data-losing migration.
- Before any uninstall/conversion, back up via Device Portal file API (`GET /api/filesystem/apps/files?knownfolderid=LocalAppData&packagefullname=<full name>` to list, `GET /api/filesystem/apps/file?...&filename=<name>&path=\LocalState\` to download) — copy `LocalState\*.json` and the `Settings` folder (LocalSettings/login).

## Release Notes
See [CHANGELOG.md](CHANGELOG.md).

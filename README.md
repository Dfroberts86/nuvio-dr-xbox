# Nuvio DR — Xbox Dev Mode (UWP)

Native C# / XAML Universal Windows Platform (UWP) port of [NuvioMedia/NuvioTV](https://github.com/NuvioMedia/NuvioTV) designed for **Xbox One / Xbox Series X|S Developer Mode**.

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

## Release Notes
See [CHANGELOG.md](CHANGELOG.md).

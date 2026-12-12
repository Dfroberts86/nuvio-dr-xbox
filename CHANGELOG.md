# Changelog

All notable changes to **Nuvio DR (Xbox Dev Mode)** will be documented in this file.

## [1.4.2] - 2026-12-12

### Added
- **Native Xbox Hardware Video Player (`MediaPlayerElement`)**: Set as the default playback engine for smooth 4K/HEVC decoding and reliable WASAPI audio, with automatic fallback to LibVLC and a **Player: Native / VLC** toggle in the player OSD.
- **Progressive Stream Search**: Stream results now appear as each addon responds instead of waiting for the slowest addon, using cached manifests on initial load and an 18-second per-addon timeout.
- **English Audio & Subtitle Defaults**: Automatically selects English audio and English subtitles (embedded first, then addon subtitles) without overriding manual selections.
- **30-Second D-Pad Skip**: Press D-Pad Left/Right while watching (with OSD hidden) to skip back or forward 30 seconds with a brief timestamp toast.
- **Per-Addon Stream Summary**: Displays stream counts and errors for every queried addon on the stream selection screen.
- **Nuvio Account, Multi-Profile Sync & Phone QR Addon Manager**: Sign in via QR code or email to sync profiles and per-profile addons, or manage addons from your phone over LAN.

### Fixed
- **Profile Selection Crash**: Fixed unhandled `async void` reload races on `HomePage` during profile switches and prevented XAML `<Image>` binding crashes on empty or invalid poster/backdrop URLs via `SafeImageSourceConverter`.
- **Stream Playback Crash (`TargetInvocationException`)**: Removed the conflicting `LibVLCSharp` (`netstandard2.0`) package reference so `LibVLCSharp.UWP`'s `VideoView` assembly is packaged cleanly, and coordinated `VideoView` initialization with `OnNavigatedTo`.
- **Glitchy Audio & Black Video on Xbox**: Added Native Xbox hardware playback, increased LibVLC network/file/live caching (`5000ms` / `3000ms` / `3000ms`), disabled SPDIF passthrough & audio time-stretch (`--no-spdif`, `--no-audio-time-stretch`), scaled VLC subtitles to 75% (`--sub-text-scale=75`), and reduced background progress saves to every 30 seconds.
- **Xbox Controller Navigation & Focus**: Moved focus into active page content instead of leaving focus on the left sidebar, enabled `XYFocusKeyboardNavigation` and `CoreWindow.KeyDown` in the player so the Audio/Subtitles menu and OSD work reliably with the controller.
- **Profile Picker Off-Screen Clipping**: Added TV safe-area padding, responsive avatar sizing, and horizontal scrolling so all profiles fit cleanly on screen.
- **Stremio Protocol Parity**: Matched `NuvioTV` request headers, checked all `stream` resource entries in `manifest.json`, and added inline `/meta/` stream fallback.

# Changelog

All notable changes to **Nuvio (Xbox Dev Mode)** will be documented in this file.

## [1.8.0] - 2026-12-19

### Added
- **Player chapters and Skip Intro (VLC)**: chapter list in the player panel, seek by chapter, and a Skip Intro button when a chapter title is `Intro`, `Opening`, `Opening Credits`, or `Opening Theme`.
- **Audio delay + per-language subtitle offsets**: audio sync controls in the Audio panel, remembered subtitle offsets keyed by language, and persisted audio delay.
- **Player codec badges**: resolution, HDR label, video codec and audio codec shown in the player title area.
- **Subtitle style editor**: font, size, text colour, background, outline thickness and shadow strength with a live preview. VLC applies all settings; native player applies font, size, colour and background.
- **ASS/SSA subtitle handling**: ASS/SSA downloads are preserved raw and the player automatically switches from Native to VLC when a preferred external subtitle requires libass rendering.
- **In-player episode picker/search**: Episodes button for series with a searchable list of episodes, current/watched markers, and navigation to the chosen episode's stream list.
- **Search history and query retention**: per-profile recent searches (8 maximum), click-to-search, remove/clear, and the last query is restored when returning to Search.
- **Play Next source preference**: next-episode stream list sorts matching `BingeGroup` first, then the same addon, before quality/HDR/seed ordering.
- **Auto-fallback on stream start failure**: when a stream cannot be resolved/started (including P2P timeout/unavailable), the next untried sorted candidate is attempted automatically. Toggle in Settings → Playback.
- **Catalog extras correctness**: required catalog extras with defaults are sent automatically; catalogs with unsatisfied required extras are hidden from Home; `extraRequired` and explicit `showInHome` are honored. Discover disables Load More for catalogs without skip support.

### Improved
- **P2P startup and resume**:
  - stable per-hash cache directory under `LocalCacheFolder\NuvioP2PRecent` with fast-resume state, retaining up to four recent torrents so reopening a torrent reuses downloaded pieces;
  - pending per-hash cleanup is awaited only when reopening the same torrent, avoiding manager-registration races;
  - small VLC tail/index range probes get a 400 ms grace period and then pre-empt a blocked main stream read, with timing diagnostics;
  - metadata racing/caching, bounded warmup (~300 ms), narrowed streaming window (`high=2 low=4`), bounded manager stop (~1 s), and more trackers from the prior tuning rounds are now part of this release.

### Removed
- **Brightness UI and controls**: the player brightness button and all brightness adjustment code were removed; playback remains at 100% brightness.

### Fixed
- **Profile picker controller navigation**: D-pad Left/Right now moves between profiles explicitly, A recovers selection if an async profile refresh stole focus, and focus is restored after the profile row reloads.
- **Source switching from the player**: a Sources button saves the current position and returns to the stream list; selecting another source resumes from that saved position.

## [1.7.0] - 2026-12-18

### Added
- **Library Statuses & Filters** *(ported from NuvioTV 1.2.0-beta.7)*: Each saved title now carries a status — Watchlist, Watching, Paused, Dropped, or Completed — shown as a badge on its library card. Filter the Library by status and by type, and press Menu / right-click a card to change status or remove it. Status updates automatically during playback: in-library titles switch to Watching when watched and Completed at 90%; titles manually set to Dropped stay dropped.
- **Mark as Watched on the Details Hero** *(ported from NuvioTV 1.2.0-beta.5)*: A new Watched toggle marks a movie or every episode of a series watched/unwatched, and updates the library entry to Completed or Watchlist.
- **Trakt Completion Threshold Setting** *(ported from NuvioTV 1.2.0-beta.4+)*: The completion threshold used to decide whether a Trakt scrobble stops as a completed play or pauses is now configurable in Settings (50–99%, default 85%) instead of hard-coded.
- **Per-Profile Watch Progress & Library** *(ported from NuvioTV 1.2.0-beta.7)*: Watch progress and library data are now stored per profile as `nuvio_progress_p{N}.json` and `nuvio_library_p{N}.json`, matching the existing per-profile addon sync. Existing global `nuvio_progress.json` / `nuvio_library.json` files are migrated once into the active profile and left in place as a fallback.

### Fixed
- **Controller B Back Navigation**: Gamepad B / hardware Back is now handled at the shell window level with duplicate-event debouncing, so it reliably unwinds navigation even when focus or a page control would otherwise swallow the key; open flyouts/dialogs still receive B first.
- **Faster Uncached Debrid / Torrentio Fallback**: Real-Debrid polling now stops immediately when a torrent is uncached (`downloading` / terminal status) instead of waiting out the full 6-second poll window, so Torrentio streams fall through to TorBox / Premiumize / P2P playback sooner.
- **Debrid Provider Fallback Chain** *(ported from NuvioTV 1.2.0-beta.2)*: When Real-Debrid fails, is uncached, or returns no playable link, resolution now falls through to TorBox, then Premiumize, then built-in P2P instead of stopping silently. Provider failures are summarized in the "Stream Unavailable" message to make troubleshooting easier.
- **Rewatch Progress Reset**: Starting a completed title again resets its local watch progress and moves an in-library entry from Completed back to Watching.

## [1.6.1] - 2026-12-15

### Added
- **Fullscreen Mode (`F11` & UI Buttons)**: Added a global `F11` fullscreen shortcut, a **`Fullscreen` / `Windowed`** toggle in the player OSD, and a **`Toggle Fullscreen (F11)`** button in Settings → Appearance.
- **Parallel P2P Metadata Prefetch**: Races `.torrent` metadata lookups in parallel (1.8s cap) with local caching and prefetches the top 2 Torrentio streams while browsing, cutting P2P warmup down to a 512 KB header-only buffer.

### Fixed
- **D-Pad Left/Right 30s Skip**: Added `PreviewKeyDown` handling with `GamepadDPadLeft`/`GamepadDPadRight` priority before `XYFocusKeyboardNavigation` and a hidden `PlayerFocusSink` so D-Pad 30-second skips work reliably without using the left thumbstick, and fixed VLC seeking when stream duration is not yet known.
- **VLC Audio Stutters**: Restored `--no-audio-time-stretch` and `--clock-jitter=0` in LibVLC with `6000ms` P2P / `4500ms` direct network caching for smooth audio.
- **Addon Manager Controller Focus & Toggle Persistence**: Replaced `ListView` with `ItemsControl` + deterministic Up/Down row focus stepping, left-aligned action controls (`On/Off`, `▲ Move Up`, `▼ Move Down`, `Remove`), and prevented template-binding `Toggled` events from resetting addons to Off across updates.

## [1.6.0] - 2026-12-14

### Added
- **Built-In P2P Torrent Streaming (Torrentio Without Debrid)**: Integrated `MonoTorrent 2.0.7` in sequential streaming mode with a local `127.0.0.1` HTTP Range server (`206 Partial Content` + `Accept-Ranges: bytes`), fast HTTP `.torrent` metadata lookup (`itorrents.org` / `torrage.info` with automatic BEP-9 fallback), DHT pre-warming, curated public tracker injection, 1.5 MB head warmup, live peer/speed status, automatic temp-cache cleanup on exit, and a **Built-In P2P Torrent Streaming** toggle in Settings.
- **Seed-Count Stream Sorting**: Parses Torrentio seed counts (`👤`) so highest-seeded streams appear first within each resolution/HDR tier.
- **Automatic Cinemeta Catalog Fallback**: Home and Discover automatically fall back to Cinemeta (`v3-cinemeta.strem.io`) whenever enabled addons provide no catalogs (such as when using Torrentio as the top/only addon), plus a 10-second per-addon manifest timeout and live Discover reload on addon changes.
- **Full Windows PC Mouse, Keyboard & Xbox Controller Support**: Added a pointer input layer (`InputCatcher`) and keyboard controls (`Enter`, `Up`, `Down`, `M`, `Escape`, `Space`, `Left`/`Right`) in `PlayerPage` so mouse, keyboard, and Xbox controllers all work seamlessly when testing or watching on Windows 10/11 as well as Xbox.

## [1.5.2] - 2026-12-14

### Improved & Fixed
- **Lower Xbox RAM Usage via Image Decode Sizing**: Posters and thumbnails now decode at `320px` logical width and the Home hero backdrop decodes at `1920px` physical width instead of decoding full 2K/4K source images.
- **Crash-Safe Atomic JSON Writes & Suspend Flush**: `SettingsService` now writes to a `.tmp` file and atomically replaces the target via `MoveAndReplaceAsync`, guards against pre-init overwrites, and flushes settings during `OnSuspending`.
- **Serialized Supabase Token Refresh**: Added a lock with double-checked expiry in `NuvioAccountService` so concurrent requests cannot rotate the same refresh token and sign the user out.
- **Trakt 401 Auto-Refresh & Retry**: Automatically refreshes expired Trakt access tokens and retries scrobbles once on `401 Unauthorized`.
- **Cleaner Xbox Back-Button Navigation**: Switching top-level sidebar sections now clears `ContentFrame.BackStack` so pressing **B** doesn't walk back through previously visited sidebar tabs.
- **Discover Paging & Duplicate-Page Guard**: Prevents concurrent paging races, handles mid-load catalog resets, and stops paging when an addon ignores `skip` and returns duplicate items.
- **Addon Manager Serialized Reloads & Focus Restore**: Queues overlapping addon reloads and restores controller focus to the same addon row after refresh.
- **Filtered-Empty Stream Message**: Shows a clear filter-mismatch message on `StreamSelectionPage` when a filter hides all available streams.
- **Project Config Cleanup**: Removed `<Prefer32Bit>` from x64/ARM64 configs and `<UseDotNetNativeToolchain>` from `Debug|ARM64`.

## [1.5.1] - 2026-12-14

### Added
- **Xbox System Language Audio & Subtitle Defaults**: Automatically detects the Xbox's system language (`GlobalizationPreferences.Languages`) and uses it for both Native track selection and LibVLC `--audio-language` / `--sub-language` instead of hardcoding English.
- **Next-Episode Stream Preloading** *(ported from NuvioTV 1.2.0-beta.6)*: Silently prefetches the next episode's streams into the 5-minute cache 60 seconds before an episode ends so **Up Next** launches immediately.
- **Series Episode Fallback Across Meta Addons** *(ported from NuvioTV 1.2.0-beta.6)*: Automatically queries the next enabled meta addon if the primary addon returns no episodes for a series.
- **"In Library" Bookmark Badge** *(ported from NuvioTV 1.2.0-beta.6)*: Displays a top-left bookmark badge on Home, Discover, and Search poster cards already saved in your Library.
- **Spoiler Protection for Unwatched Episodes** *(ported from NuvioTV 1.2.0-beta.6)*: Added a Settings toggle to mask unwatched episode thumbnails on the Detail page.

### Fixed
- **Subtitle Formatting Artifacts (`/` and Raw Tags)**: Replaced Native UWP `PlatformPresented` subtitles with a clean bottom-center XAML subtitle overlay (`ApplicationPresented`) that strips raw HTML/WebVTT tags (`<i>`, `</i>`, `</font>`, `</c>`), ASS `{\...}` override blocks, stray `/i` fragments, and HTML entities. Also downloads and sanitizes external addon `.srt`/`.vtt` subtitles before passing them to LibVLC.
- **Non-ASCII HTTP Header Sanitization** *(ported from NuvioTV 1.2.0-beta.6)*: Strips non-ASCII and control characters from addon `ProxyHeaders` before passing them to LibVLC.

## [1.5.0] - 2026-12-13

### Added
- **HDMI Resolution & HDR/Dolby Vision Stream Prioritization**: Detects the Xbox's HDMI output height (`HdmiDisplayInformation`) and supported HDR10 / Dolby Vision modes, sorting exact-resolution streams first and prioritizing dynamic range to match your TV (demoting unsupported Dolby Vision-only streams on HDR10/SDR TVs).
- **Stream Card Badges, 5-Minute Cache & Auto-Play Best Stream**: Stream rows now display `DV`, `HDR10`, `DV • HDR10`, and file size (`GB`/`MB`) badges, cache fetched streams for 5 minutes for instant back-navigation, and support an optional **Auto-Play Best Stream** toggle in Settings.
- **Automatic HDMI HDR / Dolby Vision Mode Switching**: Automatically requests the matching Xbox HDMI HDR10 or Dolby Vision mode when playing HDR streams on supported TVs and restores SDR on exit (configurable in Settings).
- **Subtitle Sync Offset**: Added `-0.5s` / `Reset` / `+0.5s` sync controls inside the Player Subtitles panel.
- **"Up Next" Episode Countdown**: Displays a bottom-right 10-second countdown card during the final 30 seconds of a TV episode with **Play Now** and **Dismiss**.
- **Default Player Engine Setting**: Choose between `Auto (Native + VLC Fallback)`, `VLC`, or `Native` in Settings.
- **Continue Watching Context Actions**: Press **Menu** on any Continue Watching card on Home to **Resume**, **Restart from Beginning**, **Mark as Watched**, or **Remove from Continue Watching**.
- **Compact Floating Sidebar & Synced Profile Switcher**: Redesigned the left sidebar into a compact floating card scaled for 1080p–4K TVs, with a clickable active-profile avatar button at the top synced from the Nuvio account avatar catalog.
- **Live Brightness / Gamma Boost & Anti-Dimming**: Added a `DisplayRequest` keep-awake lock during playback and a saved **`Bright: 100%`** cycle button (`100%`–`145%`, `85%`) in the player OSD.

### Changed & Fixed
- **App Branding & Tile Icons**: Renamed app display name from `Nuvio DR` to **Nuvio** and enlarged square tile icons.
- **Automatic VLC Fallback for Unsupported Native Codecs**: Detects unsupported video/audio codecs, `VideoTrack.OpenFailed`, and zero-frame video (`NaturalVideoWidth == 0`) in Xbox's native player and automatically switches to VLC instead of staying on a black screen.
- **VLC Smoothness & Overlay Fixes**: Removed the full-screen `#88000000` OSD tint, fixed OSD auto-hide timing, removed conflicting `--avcodec-threads=4` with `d3d11va`, re-enabled `--audio-time-stretch`, and throttled buffering UI updates.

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

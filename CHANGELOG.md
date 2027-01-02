# Changelog

All notable changes to **Nuvio (Xbox Dev Mode)** will be documented in this file.

## [1.9.23] - 2027-01-01

### Added
- **Linux .deb and AppImage packages**: releases now ship `Nuvio-Linux-x64.deb` and `Nuvio-Linux-x64.AppImage` (with SHA-256 files) alongside the tarball, built automatically by CI for every tagged release.
- **Episode air dates (Linux and Xbox)**: episode cards show formatted air dates (`Aired December 15, 2026`, `Airs Tomorrow`, `Airs in 5 days`, `Unavailable`), the player episode panel and stream-selection header include air dates, episode search matches dates, and the Detail "Next Up" line shows upcoming dates. Unaired episodes are never auto-played, preloaded, or auto-advanced into.
- **Rotating hero carousel**: Home cycles through up to 5 featured titles every 10 seconds with prev/next arrows and clickable dots (Linux arrows show on hover; Xbox arrows are always visible for gamepad). Manual navigation resets the timer.
- **Full-bleed hero art**: the Home hero backdrop now runs all the way to the left edge of the window on Linux and Xbox, with the floating sidebar rail drawn on top.

### Changed
- **Performance pass**: viewport-lazy poster loading with resized decode buckets and a bounded LRU image cache; windowed Home/Detail/Library rendering; catalog/meta response caches with in-flight coalescing; off-UI-thread JSON parsing; queued async diagnostics logging; compact settings/progress JSON; debounced remote progress pushes; indexed progress/library lookups; pooled torrent-server buffers; parallel CI jobs with NuGet caching.
- **Linux progress saving**: local saves every 30 seconds (was 15s), with remote sync debounced to the latest snapshot.

### Fixed
- **Security/thread-safety**: stream/subtitle URLs are redacted in logs (scheme+host only); Linux config/state files are owner-only (0600/0700); progress flush is bounded so a slow sync server can't stall player exit; settings indexes are lock-guarded against concurrent mutation; cached metadata is cloned and profile/addon-scoped; caches clear on addon changes; event-handler leaks on Home/Settings/Search/Discover fixed.
- **Cancellation**: manifest/catalog semaphore waits and fetches now honor caller cancellation (search no longer leaves queued requests running).
- **Self-update safety**: Linux updates stage and swap the whole install directory with rollback; Xbox MSIX downloads stream to a temp file and verify SHA-256 when the release provides a checksum.
- **Linux lazy images**: fixed posters never loading when an image arranged to zero size before its source was set.
- **Linux installer**: fixed publish/icon paths in `install-local.sh`; the launcher now finds `~/.dotnet/dotnet` from desktop sessions.

## [1.9.22] - 2026-12-31

### Added
- **Embedded Linux player with Xbox-style UI**: replaced the external mpv window with an in-app LibVLC player, fullscreen immersive layout, complete OSD transport controls, Xbox-style track/chapter/episode panels, buffering stats, seek toasts, error fallback, keyboard and controller support, external add-on subtitles, subtitle/audio sync controls, Up Next countdown, chapters, Skip Intro/Auto-Skip Intro/Outro, Trakt scrobbling and progress resume/saving.
- **Automatic subtitle sync for add-on subtitles (Linux and Xbox)**: matches OpenSubtitles/add-on files against embedded subtitle timings (Linux) or LibVLC-decoded audio callbacks (Xbox), detects constant offsets and PAL/NTSC frame-rate stretching, retimes subtitle files automatically when needed, and includes a manual **Auto Sync** button. Low-confidence matches are rejected instead of applying a wrong offset.
- **Stream selection improvements**: defaults to **5 streams per addon** (configurable) so one addon cannot crowd out the others, and ranks **direct HTTP streams above P2P/torrent sources** on both Linux and Xbox.
- **Profile picker + PIN support on Linux**: startup “Who's watching?” picker, profile PIN verification, profile switching from the sidebar/Settings, and routing multi-profile QR sign-in through the picker.
- **Card context menus on Linux**: Add/Remove Library, Continue Watching resume/restart/mark watched/remove, Library statuses and watched/unwatched actions, accessible with right-click or controller Menu.
- **Linux Settings parity**: preferred subtitle/audio language, subtitle appearance preview, audio/subtitle delay, network buffer, P2P cache clearing, Auto-Skip Intro/Outro, Trakt scrobbling toggle and Ask Profile at Launch.
- **New Home UI on Linux and Xbox**: full-bleed cinematic hero with logo/title, type/genres/runtime/year metadata, resume time-left line, cleaner Continue Watching cards with remaining-time badges and progress bars, and updated poster styling.
- **CachyOS/Arch desktop launcher**: install-local and current user installation now include a working `nuvio.desktop` entry and icon so Nuvio is searchable from the application launcher.

### Fixed
- **Player exit/back loops**: backing out of a stream no longer reloads and auto-plays the stream list again; very short/broken streams no longer trigger repeated next-episode auto-advance.
- **Esc exits playback**: Esc now leaves the stream directly and returns to the stream list on Linux (and exits directly on UWP).
- **Player seek indicator clipping**: increased slider height and bottom inset so the seek/location thumb is no longer cut off on Linux.
- **Subtitle auto-sync reliability**: fixed PGS timing extraction, empty-window matches, timestamp retiming and embedded-vs-external timing boundaries; added safe rejection for uncertain matches.

## [1.9.21] - 2026-12-30

### Added
- **Linux in-app updater**: Settings → About now has **Check for Updates**, and Home automatically checks GitHub once every 24 hours and shows an update prompt with the latest release notes. **Update Now** downloads the Linux package, verifies its SHA-256 checksum, installs it and restarts Nuvio. GitHub Actions now publishes `Nuvio-Linux-x64.tar.gz` and its `.sha256` with each tagged release.
- **Linux Nuvio QR sign-in**: the Account page now shows a QR code, sign-in link, one-time code and **Get a new code**, matching the Xbox device-code flow.
- **Linux profile pictures and startup sync**: profile avatars now display in the sidebar and Settings, and profiles, addons, watch progress and collections refresh on launch.
- **Linux Xbox branding**: the original Nuvio DR mark/wordmark is used for the window and taskbar icon, sidebar branding, About page and installed desktop icon.

### Fixed
- **Linux Playback settings**: controls are now real toggle switches in compact left-aligned rows instead of full-width On/Off buttons.
- **Linux Home hero**: matches the Xbox full-bleed hero layout with gradient scrim, metadata line and bottom-left actions.
- **Linux sidebar profile**: shows the active profile's name next to its avatar.

## [1.9.20.3] - 2026-12-30

### Fixed
- **P2P stream ordering** now ranks seeder count immediately after display resolution matching (before HDR/DV, direct/preferred checks) so healthy high-seed torrents are prioritized within the matching resolution tier. Failed peer diagnostics now log full peer `IP:port` URIs.

## [1.9.20.2] - 2026-12-30

### Improved
- **P2P peer discovery/throughput (Xbox and Linux)**: enabled port forwarding and local peer discovery, raised connection limits to 200 connections / 80 half-open dials, added 12 more public trackers, widened the streaming look-ahead after the first media chunk, added peer connect/disconnect/failure diagnostics, and changed the live speed readout to a real-time 0.5-second delta instead of MonoTorrent's 12-second rolling average.

## [1.9.20.1] - 2026-12-30

### Fixed
- **Max Streams to Show** now limits only the number of best-matching stream results displayed (default 20) while still searching every enabled addon; the previous 1.9.20 build mistakenly used that setting to limit how many addons were queried. Updated Xbox and Linux labels/descriptions accordingly.

## [1.9.20] - 2026-12-30

### Added
- **Xbox Start/Menu title actions**: press Start/Menu (or right-click) on Home, Continue Watching, Search, Discover, and collection title cards to add/remove from Library; the Library menu now includes Mark as Watched/Unwatched, status changes, and Remove from Library.
- **Configurable stream/Home limits**: Settings → Playback → Stream Selection → Max Streams to Show (default 20) — all enabled addons are still searched, but only the top N best-matching streams are shown; Settings → Content Discovery → Home → Max Home Catalog Rows (default 30) makes large addon collections load substantially faster.
- **Track retention**: player remembers manual audio/subtitle selections (including external subtitles and Off) across Native ↔ VLC fallback and engine rebuilds.

### Improved
- **Xbox 4K/HDR**: enabled the `hevcPlayback` capability, unlocking 4K/HEVC, HDR10/Dolby Vision display modes, and the 3.25 GB memory allocation; display detection now includes SMPTE 2084; stream sorting matches display resolution before HDR/DV and shows the actual sort policy.
- **Home & Details performance**: staged Home rehydration avoids return-to-Home crashes; Home catalog rows are bounded by the new limit; Details progress matching for long series runs off the UI thread with cached lookups.
- **Stream results UI**: compact addon summary (top contributors + clearer “no streams / errored/timed out” counts) instead of a wall of addon statuses; failed Discover pages stop retrying.
- **UI polish**: recent-search chips wrap correctly without overlap; profile avatars preload to remove the fallback flash; fixed mojibake labels; movie Details show Resume; player text buttons are no longer clipped.

### Fixed
- Recent-search errors are caught instead of crashing; playback errors return to the current episode's stream list on Back; stale manifest failures are cached for 15 minutes across restarts (Refresh/Reload retries); Linux/CachyOS parity for applicable changes and version bumped to 1.9.20.

## [1.9.19] - 2026-12-29

### Fixed
- **HDR/Dolby Vision not switching (issue #3)**: a DV-only stream on a TV without low-latency DV support never switched the display out of SDR, because the HDR10 fallback only ran for streams also labelled HDR10. DV streams now fall back to HDR10 (Eotf2084) switching, the chosen mode prefers the refresh rate closest to current, and the outcome is logged. Stream sorting also now detects DV/HDR10 capability across all supported display modes instead of only modes at the current UI height, so 4K SDR is no longer prioritised over DV on a 4K HDR TV running the UI at 1080p; HDR/DV stream prioritisation is only applied when the Auto-Switch Xbox TV Mode to HDR / Dolby Vision setting is enabled.
- **100+ addons crashing/slow and not loading (issue #2)**: manifest fetches are capped at 6 concurrent (was all at once), concurrent requests for the same manifest are coalesced, failures are negative-cached for 60s instead of being re-requested by every page, catalog fetches are capped at 8 concurrent with a 15s timeout, and the Addons page now shows the actual manifest error (timeout/HTTP) instead of a generic message.
- **Home screen addon rows appearing slowly**: Home waited for every catalog of every addon before showing anything, and addon manifests were re-fetched over the network on every cold launch before catalogs could even start. Manifests are now disk-cached (served immediately, refreshed in the background when older than 6 hours) and catalog rows render progressively as each one arrives, in their original order.
- **Subtitles (issue #1 follow-up)**: the 40-item cap was already removed in 1.9.17; non-preferred subtitles are now sorted alphabetically by language after the preferred group, and each subtitle addon gets a 12s timeout so one hung addon can't delay all external subtitles.
- **Linux port parity**: ported addon manifest/catalog concurrency limits, disk manifest cache, negative caching, progressive Home rows, addon manifest error details, add-addon validation, and the 12s subtitle-addon timeout to the Linux/CachyOS client.
- **Linux mpv window behavior**: the Nuvio window now minimizes while external mpv playback is active and restores automatically when mpv exits or falls back to another stream.
- **Linux UI pass**: Xbox-style compact floating sidebar (expands on focus/hover, profile avatar/profile cycling, fullscreen hides rail), persistent window size/state, bottom controller hint bar, toast notifications, focus/hover card styling and poster placeholders; Discover searchable/filterable catalog picker with genre filter, pagination and "See all" deep links from Home; Stream Selection addon/quality/sort filters, HDR-aware sorting (when "Prefer HDR / Dolby Vision Streams" is on), addon result summary and hover/focus cards; Home skeleton loading, unavailable-addon notice and row counts; Library status tabs/sort/quick actions; Search debounce, progressive per-addon results and clear history; Detail episode filter, progress bars, Next Up/Resume line, collapsible synopsis, season/episode focus handling; Collections source tabs/counts/breadcrumb; mpv start-fullscreen option; Appearance theme picker, profile switcher, Trakt sign-in UI and clear Continue Watching in Settings. Linux MPRIS/media-key support works when the user installs `mpv-mpris` (external mpv loads user scripts normally).

## [1.9.18] - 2026-12-28

### Added
- **Nuvio Collections (read-only)** on Xbox and Linux: collections synced per profile from the Nuvio account (including Ultra MAX-managed collections) now appear as Home rows with folder cards and a folder detail screen. Addon catalog sources resolve titles directly from installed addons; TMDB-backed sources (`LIST`, `COLLECTION`, `PERSON`, `DIRECTOR`, `COMPANY`, `NETWORK`, `DISCOVER` with filters/sorting) and Trakt list sources are supported with user-configurable credentials in Settings. Collections are cached per profile and refresh on sign-in, profile switch, Home refresh, or sync.
- **Settings aligned with NuvioTV**: category rail grouped into YOU (Account, Profiles), LOOK (Appearance), WATCH (Content Discovery, Playback), SERVICES (Integration, Tracking), and SYSTEM (Advanced, About); Playback organized into Player, Stream Selection, Up Next, Skip Segments, Subtitles, Buffer & Network, and P2P sections. TMDB integration moved under Integration and Trakt under Tracking. Linux got the matching category layout for applicable sections.
- **Trakt Client ID field** now saves independently for public Trakt list collections.

### Fixed
- **Ultra MAX / multi-row catalogs on Home**: removed the 4-catalog-per-addon cap that hid most Ultra MAX Home rows; all Home-eligible catalogs are now shown.
- **Audio stutter after long pause/resume**: after pausing 20+ seconds, resuming performs a small VLC/native resync seek (or audio-track nudge for non-seekable streams) to flush stale buffers and reset the audio clock, and avoids reapplying audio/subtitle delays on every resume.

## [1.9.17] - 2026-12-27

### Fixed
- **Torrentio seeders priority restored**: Torrentio titles format the seeder count as `👤 1061` (with a space), but the parser only matched `👤1061`, so `SeedCount` was always 0 and seeders were never used for sorting. The parser now accepts the space and P2P streams are ordered by seeder count before resolution (dynamic range and direct HTTP playability still come first), so the highest-seed Torrentio streams are selected/auto-played first.
- **Faster metadata/prefetch**: public `.torrent` cache timeout increased from 1.8 s to 4.5 s (and HTTP client 3 s → 5 s), so prefetching top streams has a much better chance of caching metadata locally instead of falling back to a ~15–20 s BEP-9 metadata exchange on play.
- **Adaptive streaming look-ahead**: P2P streaming window now scales with piece size (2–6 high-priority / 4–12 low-priority pieces, ~8 MB high look-ahead) instead of a fixed 2/4, giving small-piece torrents more parallel piece requests while keeping large-piece torrents narrow.
- **Subtitle menu ordering**: preferred-language subtitles (native, embedded and addon) are now listed first in the player's subtitle picker, with "Off" pinned at the top; the 40-item cap on addon subtitles was removed so every available subtitle is selectable.

## [1.9.16] - 2026-12-27

### Fixed
- **Torrentio/P2P playback aborted too early**: the first-byte auto-fallback watchdog used a flat 20 s timeout, which killed slow swarms while their first piece was still downloading (the 1.9.15 log showed peers delivering 0.1 MB/s being dropped right before data arrived). It now waits 20 s with no peers, 40 s with connected-but-silent peers, and 90 s when data is actually moving; slow streams get time to start, while dead swarms still auto-fallback.

## [1.9.15] - 2026-12-27

### Updated from NuvioTV 1.2.0-beta.10
- **Next Up vs. older resume**: a newer completed episode now supersedes an older in-progress episode on the Details Play/Next Up choice (E3 left half-watched, E5 finished → Next Up E6); a partial episode watched after the latest completion still resumes.
- **Chapter skipping**: numbered opening/ending chapters with song titles now match (`OP`, `Opening 4 - "..."`, `ED`, `Ending 13 - "..."`); `End/Closing Credits` chapters up to 15 minutes are accepted as credits (OP/ED remain capped at 4 minutes), and post-credits chapters are excluded.
- **Up Next card after credits**: a short tail after a credits chapter now shows the next-episode card once the credits end instead of skipping it; an explicit post-credits chapter holds the card until it finishes.
- **Details navigation**: pressing Up from the first episode row focuses the selected season tab.
- **Mark as Watched**: marking a whole show watched only adds missing episodes; already-completed episodes keep their timestamps.
- **User-Agent**: outbound requests now identify as `NuvioTV/<version>` (addons, metadata, Trakt, Debrid, account, subtitles, updater, torrent metadata).
- Added GPL-3.0 `LICENSE` and fork/attribution notice for upstream NuvioTV. Android-only beta.10 items (frame-rate/interlaced matching, Amlogic/OMX decoders, Compose focus/animation, plugins/usenet, localization, AutoSync) are not applicable to this UWP port.

## [1.9.14] - 2026-12-27

### Fixed
- **Xbox exit after leaving a title (Batman: Knightfall)**: Detail → Home no longer closes the app. Home now releases its heavy visual tree while another page is active and rehydrates from cached data; Detail's episode list is a virtualizing `ListView` (hero/seasons in its Header) so large seasons no longer realize every episode/thumbnail at once; late async meta fetches after leaving Detail are skipped; Detail/Home/Player/StreamSelection trim memory under pressure and background/suspend releases cached visuals.
- **Season switching focus**: changing seasons in a series keeps focus on the season selector and preserves scroll position instead of jumping to the Back button/top; Mark as Watched keeps its button focus.
- **Home navigation focus**: Down from Continue Watching lands on the first catalog row even after Home rehydration; the default hero focus retries after layout; Search gives initial focus to the search box; shell focus recovery handles `ItemsControl` focus and avoids the scrollbar.
- **Stream manifest failures**: addon manifest fetches now time out at 15 s with the actual error reason shown on the stream page and logged (`[addon] manifest ...`); URL path tokens are redacted from logs/names; metadata/subtitle-only addons no longer clutter the stream summary.
- **P2P stalls**: torrent streams that deliver no media data within 20 s now return to stream selection and auto-fallback to the next stream candidate (or show a clear message) instead of waiting indefinitely.
- **Repeated artwork loads**: Home caches its hero bitmap across visits, duplicate Detail preview/meta poster/backdrop loads are skipped, poster/episode tile decode sizes are right-sized, and a bounded tile cache deduplicates repeated URLs.

### Added
- Player/StreamSelection/background memory diagnostics with before/after GC logging, dual UI/background heartbeats after Detail→Home, image Opened/Failed logging, unhandled-exception hooks, Native subtitle cue-timing diagnostics, and runtime A/B switches via `LocalState\diag-flags.json`.

## [1.9.6] - 2026-12-25

### Added
- Diagnostic tracing for a title-specific Detail-page crash investigation (no user-facing changes).

## [1.9.9] - 2026-12-25

### Fixed
- **Crash when opening series title screens**: a self-recursive progress lookup introduced with the Play Next matching change overflowed the stack on the first episode (e.g. Harry Potter). Fixed; title screens open normally. (1.9.6.0–1.9.8.0 were internal diagnostic builds for this investigation.)

## [1.9.5] - 2026-12-25

### Changed
- Branding updated to “Nuvio for Xbox (Dev Mode) and PC” (About page, package description, README/GitHub). Release MSIX assets are now signed for the in-app PC updater.

## [1.9.4] - 2026-12-25

### Added
- **Update notification with What's New**: the update dialog (and Settings → About status) now shows the release notes. On PC the dialog offers **Update Now**, which downloads the release MSIX inside the app and opens the installer (sign-in and data preserved on in-place upgrade); on Xbox it opens the release page for sideloading.

## [1.9.3] - 2026-12-25

### Added
- **Continue Watching syncs across devices** via your Nuvio account (same account and profile): progress pulls on sign-in/launch/profile switch and pushes on every save; removals and resets sync too. (1.9.2.0 was an internal test build for this and is not a public release.)

### Fixed
- **Primary Play continues from the last watched episode**: after finishing an episode, Play now offers the next episode even if earlier episodes are unwatched (previously it fell back to Play First Episode). Progress matching also falls back to season/episode numbers for synced entries.
- **Episode completion at natural end**: the saved position no longer regresses to ~0 when the player resets its clock at end-of-stream, so finished episodes stay marked completed.

## [1.9.1] - 2026-12-25

### Improved
- **VLC is now the default player** (Settings → Playback → “Auto (VLC + Native Fallback)”): Auto starts in VLC and falls back to the Native player once if VLC fails to start; the OSD engine button still switches manually.
- **B button behavior**: on top-level screens other than Home, B now goes to Home; on Home it asks for exit confirmation (“Close Nuvio?”). Navigation from a title via B no longer risks closing the app, and dialog focus stays inside dialogs.

### Fixed
- **Default audio language**: VLC now retries the preferred-audio selection until the track list is populated, and track Id 0 is no longer excluded; the language preference only counts exact two-letter codes as explicit (matching what the settings combo displays). Native selects the preferred track while Paused before first playback, which MediaPlayer honors.
- **Dialog navigation**: D-pad/joystick moves between dialog buttons instead of yanking focus to the page behind.

### Added
- **Settings Pass 2**: Auto-Skip Intro and Auto-Skip Outro/Credits toggles (VLC chapter-based), and a Network Buffer (seconds) setting for VLC streaming cache.
- **Check for Updates** (Settings → About) with a Home prompt when a newer GitHub release is available.
- Developer credit: Dfroberts86 (About page and package publisher).

### Removed
- D-pad/arrow Left/Right seeking in the player (OSD buttons navigate when the OSD is open; ±30s buttons and LB/RB seek remain).

## [1.9.0] - 2026-12-22

Ported from **NuvioTV 1.2.0-beta.9** (focus/badge correctness fixes):

### Improved
- **Settings matched to Android TV organization**: restructured into upstream groups — YOU (Account, Profiles), LOOK (Appearance), WATCH (Content Discovery, Playback with Player / Stream Selection / Up Next / P2P subsections, Subtitles), SERVICES (Integration/Debrid, Tracking/Trakt), SYSTEM (Advanced, About) — keeping Xbox/UWP-specific settings (HDMI HDR switching, D3D11 hardware decoding, Native/VLC engine choice, fullscreen, who's-watching at launch). Added: preferred subtitle language (System default preserves current system-language behaviour), five upstream accent themes (Gold, Jade, Arctic Blue, Graphite, Rose Gold), Manage Addons shortcut, Clear Continue Watching (with confirmation), and version/licence info in About.
- **Two-step Back in the player + reliable 5s auto-hide**: with the player menu open, the first B press closes the menu and a second exits playback (with the menu hidden, B still exits in one press). The 5-second OSD auto-hide timer now re-arms while buffering/opening or while a track panel is open instead of expiring once before playback reaches Playing, so the UI reliably closes 5 seconds after playback starts and after 5 seconds without input.
- **Player UI matches Android TV `PlayerControlsOverlay`**: the OSD top toolbar is gone (gradient + exit arrow only); title, episode line and codec badges now sit bottom-left above a full-width progress bar; controls are icon-only circular buttons (play/pause, next episode, ±30s, subtitles, audio, chapters, sources, episodes, aspect, engine, fullscreen) in a bottom-left/right row with `position / duration` at the far right, mirroring upstream ordering. Native subtitle overlay clearance raised to sit above the transport bar, as upstream does. All existing controls, handlers and focus behaviour are unchanged — layout/visuals only.

### Fixed
- **Primary Play resumes the right episode**: on a series Details page, the primary button now launches the most recently partially watched episode (resuming its saved position), or the first not-yet-completed episode if none is partial, instead of always playing the first episode. The button label reflects the target (Resume SxxExx / Play Next / Play First).
- **Auto-Play Best Stream now applies to torrent sources**: autoplay previously only considered direct-HTTP streams, so Torrentio (magnet/torrent) titles always fell through to the stream list even with the setting on. It now launches the best-sorted stream that is directly playable, debrid-resolvable, or P2P-streamable. The Details primary button is also labelled “Play” instead of “Choose Stream” for movies.
- **Mouse-click focus loss in the player**: clicking the video to hide the OSD left keyboard/gamepad focus on the now-hidden Play/Pause button, stranding controller navigation. The click/move paths now go through `HideOsdKeepFocus()`/`ShowOsdWithFocus()`, and the shell restores frame focus if a directional/A press arrives with nothing in the frame focused (diagnostic log confirmed the stranded element was a `ScrollViewer` after a click).
- **Profile picker focus at launch**: the target profile button now also takes focus on Loaded (in addition to the deferred dispatch), so controller focus survives the background profile refresh rebuilding the buttons.
- **Continue Watching shows one card per series**: the most recently watched partial episode per series is kept, instead of one card per watched episode.
- **Continue Watching focus retention**: Home now tracks the focused Continue Watching card by ID and restores focus (scrolling it into view) when progress refresh moves it — e.g. to the front after autoplay returns from the player — instead of losing focus to the hero button.
- **Return focus to Home/Details**: returning to Home restores focus to the previously focused catalog or Continue Watching item; returning to a series Details page from the player/streams reopens on the played episode's season with that episode focused, instead of resetting to Season 1 and the Play button.
- **Library badge freshness**: poster "in library" bookmark badges are now live-updating (`MetaPreview.IsInLibrary` raises change notifications and Home/Discover/Search refresh them on library/profile changes), so badges stay correct after adding/removing from the Library and after profile switches on the cached Home page.
- **External subtitle handling (VLC/native)**: preferred ASS/SSA auto-switch to VLC now happens at most once per playback; re-selecting an already-applied external subtitle no longer adds duplicate VLC slaves or native timed-text sources; a failed external subtitle download no longer marks the preference applied — the previous subtitle stays active, the track panel stays open (manual picks), and a failure toast is shown.
- **Library status menu focus**: opening a library card's status menu lands focus on the current status; pressing End in the Library grid jumps to the last card.

### Improved
- **Details opening**: the loading ring is delayed ~300 ms so fast/cached meta loads open without a spinner flash.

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

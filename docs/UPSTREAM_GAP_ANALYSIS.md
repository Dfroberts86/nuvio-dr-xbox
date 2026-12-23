# Nuvio Xbox vs. NuvioTV upstream — gap analysis

_Generated 2026-12-18. Upstream: [NuvioMedia/NuvioTV](https://github.com/NuvioMedia/NuvioTV)._

## 1. Version baseline

| | Version | Date | Notes |
|---|---|---|---|
| NuvioTV stable | **1.1.1** | 2026-11-21 | Current "Latest" release; only 3 fixes over 1.1.0 |
| NuvioTV beta | **1.2.0-beta.9** | 2026-12-20 | `dev` branch, `versionName = "1.2.0-beta.9"` |
| Nuvio Xbox | **1.9.0.0** | 2026-12-22 | Based on 1.1.1 + selected 1.2.0-beta features through beta.9 focus/badge fixes |

The Xbox port already contains these beta.6 items (per `CHANGELOG.md`):

- Next-episode stream preloading
- Series episode fallback across meta addons
- "In Library" poster badge
- Spoiler blur for unwatched episodes
- Non-ASCII HTTP header sanitization

**Implemented in 1.7.0 (Tier 1 data & fixes, from the 1.2.0 beta line):**

- Per-profile watch progress and library isolation, with one-time legacy migration
- Library statuses (watchlist / watching / paused / dropped / completed), status and type filters, context-menu status editing, and auto-updates from playback
- Configurable Trakt completion threshold
- Details-hero Mark as Watched toggle for movies and series
- Debrid fallback chain diagnostics (Real-Debrid → TorBox → Premiumize → P2P)

Everything else below is the remaining delta to **1.2.0-beta.8**.

### Implemented locally in 1.9.0 (not pushed yet)

Local commit pending: beta.9 focus/badge fixes — Continue Watching focus retention by item ID after progress-driven reorder, Home focus restore on back-navigation, Details return-to-episode-row (season + focused episode) via `DetailNavigationArgs.FocusEpisodeId`, live library badge updates across poster actions/profile switches, external ASS switch-once + duplicate-slave/source dedupe + download-failure rollback, Library status-menu current-item focus and End-key jump, and a delayed Details loading ring. Skipped deliberately: MDBList v2 scrobbles (no MDBList integration), localization/RTL (no `.resw` framework), AutoSync fixes (no AutoSync), Compose/perf/plugin items.

### Implemented locally in 1.8.0 (not pushed yet)

Local commit `54d893c` adds: chapters + chapter-title Skip Intro (VLC), audio delay, codec badges, per-language subtitle offsets, subtitle style editor, ASS/SSA → VLC fallback, in-player episode search picker, search history + query retention, BingeGroup/addon Play Next preference, catalog required-extra defaults/eligibility and Discover skip gate, P2P cached-piece reuse, bounded pending cleanup and tail-probe preemption. Brightness UI was removed and brightness is fixed at 100%.

Still missing from the tables below: in-player source switching with position carry, episode calendar/premieres, Trakt/MDBList ratings, updater/localization, and larger integrations. Automatic fallback on initial stream-start failure is implemented in the settings toggle; mid-playback failure fallback is not. Rows overlapping with the list above reflect the pre-1.8.0 baseline.

### Stack differences (why some things don't port 1:1)

| Area | NuvioTV | Nuvio Xbox |
|---|---|---|
| Language / UI | Kotlin, Jetpack Compose, TV Material 3 | C# 8, XAML, UWP |
| Player | Media3/ExoPlayer + libmpv + libass | `MediaPlayerElement` + LibVLCSharp |
| Torrents | Nuvio Engine (Rust sidecar) | MonoTorrent + local HTTP range server |
| Storage | Room + DataStore, per-profile | JSON files in `ApplicationData`, global |
| Updates | In-app APK downloader | MSIX sideload / GitHub Actions |
| Platform APIs | Android TV channels, HDMI modes, MediaSession | Xbox HDMI modes, gamepad, UWP suspension |

**Legend:** ✅ already present · 🟡 partial · ❌ missing · ➖ not applicable / not worth porting
**Fit:** how valuable this is specifically on an Xbox UWP app · **Effort:** S < 1 day, M 2–4 days, L 1–2 weeks, XL multi-week

---

## 2. Player & subtitles

| Upstream feature (release) | Status | Fit | Effort | Notes |
|---|---|---|---|---|
| Chapters + chapter titles (1.1.0, beta.1) | ❌ | High | M | LibVLC exposes `TitleCount`/`ChapterCount`/`Chapter`; native `MediaPlayerElement` does not. Add an OSD chapter list and a "next chapter" seek for VLC; parse chapters for native only if needed. |
| Skip Intro from chapter titles (1.1.0) | ❌ | High | M | Builds on chapters. Detect intro/outro chapter names (`Intro`, `Opening`, `Ending`, `Credits`) and show a Skip button. |
| AniSkip / Anime-Skip (1.1.0, beta.7) | ❌ | Low–Med | L | Requires IMDb/TMDB → MAL mapping plus the AniSkip API. Niche on Xbox. |
| Audio delay / sync, scoped per language (1.1.0) | ❌ | High | S | LibVLCSharp `MediaPlayer.AudioDelay`; native engine has no equivalent. Reuse the existing subtitle-sync OSD pattern. |
| Night mode audio + LFE downmix (1.1.0) | ❌ | Med | M | LibVLC audio filters. Worth adding only if users report loud-action mixes. |
| Player video/audio codec badges (1.1.0) | ❌ | High | S | Read track info from `MediaPlaybackItem` / LibVLC tracks and render chips next to the engine button. |
| Frame-rate matching (1.1.0) | ❌ | Low | ➖ | UWP cannot switch the Xbox refresh rate per stream. |
| Controls dim on HDR (1.1.0) | ❌ | Low | S | Cosmetic; easy once HDR state is known (already detected for HDMI switching). |
| True-black letterbox bars (1.1.0) | ❌ | Low | S | Native player already letterboxes black; low value. |
| Subtitle style editor: font, size, color, background, outline, shadow, live preview (1.1.0, beta.1) | ❌ | High | M | Apply to the XAML subtitle overlay (`TextBlock` + outline), and pass `--sub-text-*` / `--freetype-*` options to LibVLC. Big visual win, low risk. |
| Separate subtitle style for HDR / Dolby Vision (1.1.0) | ❌ | Med | S | Once the style model exists, store two presets and pick by stream HDR type. |
| ASS/SSA rendering and sizing (1.1.0, beta.4) | 🟡 | High | M | VLC already renders ASS natively; the native engine strips tags. Detect `.ass`/`.ssa` and auto-select VLC, or add an "ASS Render Mode" setting. |
| Subtitle AutoSync (audio-based) (1.1.0) | ❌ | Med | XL | Upstream does local audio alignment; porting that to C# is a research project. Prefer manual sync + remembered per-language offsets. |
| Subtitle sync panel + long-press CC (beta.7) | 🟡 | High | S | Sync buttons exist (`-0.5 / Reset / +0.5`); add a proper panel and controller long-press. |
| Subtitle format badge + addon label in list (beta.3, beta.4) | ❌ | Med | S | Show `SRT`/`ASS`/`PGS` and the addon name. |
| Subtitle charset detection / RTL fixes (beta.7) | ❌ | Med | M | Upstream reads Serbian Latin as windows-1250, repairs RTL punctuation. Only needed if you target those languages. |
| In-player episode search / next-episode picker (beta.2) | ❌ | High | M | Upstream shows a loading screen while searching episodes inside the player. Very useful on TV. |
| Random episode / shuffle (1.1.0) | ❌ | Med | S | Add a shuffle action on series details; persist per-series shuffle state. |
| Play Next prefers current addon / binge group (beta.7) | ❌ | High | S | `StreamBehaviorHints.BingeGroup` is already parsed. Use it when choosing the next source. |
| Keep playback position when switching source (1.1.1, beta.4) | ❌ | High | M | There is no in-player source switcher today. Add one and carry `PositionMs` into the new stream. |
| Restore episode after process death (1.1.1) | ❌ | Med | M | UWP suspension/termination: persist the active player args and offer "Resume last episode" on relaunch. |
| Post-play screen + long-press Back to exit (1.1.0) | 🟡 | Med | S | The Up Next countdown exists; add a proper end screen with replay / next / back. |
| Auto-fallback to the next stream on failure (beta.1, beta.2) | ❌ | High | M | Today a failed stream only shows "Try another stream source". Upstream falls back past unresolvable debrid results and next matching source. |
| ClearKey DRM via addon keys (beta.5) | ❌ | Low | L | Rare in this ecosystem; UWP DRM plumbing is awkward. |
| Dolby Vision RPU metadata (MEL/FEL, CM version) (beta.6) | ❌ | Low | L | Requires HEVC RPU parsing; diagnostic-only value. |
| HLS SPS/PPS, MPEG-TS frame-rate, HTTP/2 426 fixes (beta.1, beta.7) | ➖ | — | — | VLC handles these; not applicable to the native pipeline. |

---

## 3. Details, library & discovery

| Upstream feature (release) | Status | Fit | Effort | Notes |
|---|---|---|---|---|
| Library statuses: watchlist / watching / paused / dropped, filters, auto-update from playback, cross-device sync (beta.7) | 🟡 | High | M–L | Local statuses, library filters, context menu and auto-update from playback are in 1.7.0; cross-device sync is not implemented yet. |
| Per-profile isolation of progress, watched badges, library, shuffle, hero backdrop (beta.7) | ✅ | High | M | 1.7.0 scopes progress, library and addons per profile and migrates legacy files to the active profile. Hero backdrop is not persisted, so there is nothing to scope there. |
| Episode calendar + premieres (beta.5, beta.6) | ❌ | High | M–L | Upstream has `core/calendar` + Trakt/Cinemeta sources. Could reuse your Trakt token and Cinemeta. |
| Trailers: background/details playback, 4K toggle, subtitles, addon direct trailer URLs (1.1.0, beta.1–4) | ❌ | Med | L | Stremio `meta.trailers` gives YouTube IDs. Full YouTube extraction (upstream `InAppYouTubeExtractor`) is hard in UWP; start with addon-provided trailer URLs and/or a WebView. |
| Ambient mode slideshow (1.1.0) | ❌ | Med | M | Idle timer + backdrop slideshow from library/trending. Low risk, nice TV feel. |
| Collections / custom folders / import-export (1.1.0, beta.3) | ❌ | Med | L | Big UI feature; valuable for large libraries. |
| Home layouts: Modern / Classic / Grid, landscape posters, poster labels (1.1.0, beta.5) | ❌ | Med | L | Large UI investment; your current 10-foot layout is already coherent. |
| Custom poster URL patterns per screen (1.1.0) | ❌ | Low | S | Easy once a settings model exists. |
| Hero carousel auto-advance + description auto-scroll + ratings row (beta.5, beta.7) | ❌ | Med | S–M | Nice polish; low risk. |
| Mark watched toggle for a series in the details hero (beta.5) | ✅ | High | S | 1.7.0 adds a Watched toggle for movies and series on the details hero. |
| Ratings from MDBList/Trakt/Simkl, episode ratings, SeriesGraph (beta.3, beta.5, beta.6) | 🟡 | Med | M–L | Only IMDb scalar today. Start with Trakt ratings (token already present), then MDBList. |
| Anime episode remapping (addon ↔ TMDB numbering) (1.1.0) | ❌ | Low–Med | L | Niche; needs numbering tables. |
| Search query retention + search history (beta.7) | 🟡 | High | S | Query is not kept when the field regains focus; no history. |
| Catalog cursor pagination (beta.5) | 🟡 | Med | S | `DiscoverPage` only sends `skip`; honor `extra` cursors when an addon provides them. |
| Catalog order + collections editor (beta.7) | ❌ | Med | M | Reorder Home rows; ties into collections. |
| Stremio player and library-tracking addons (beta.2) | ❌ | Med | M | New resource types beyond catalog/meta/stream/subtitles. |
| Plugin/scraper (Cloudstream) support (1.1.0) | ❌ | Low | XL | Android-specific runtime; not practical in UWP. |
| Scraper logos on plugin streams (beta.8) | ➖ | — | S | `StreamItem.AddonLogo` already exists; only relevant with plugin support. |

---

## 4. Integrations & account

| Upstream feature (release) | Status | Fit | Effort | Notes |
|---|---|---|---|---|
| Jellyfin / Emby (1.1.0) | ❌ | High | L | REST APIs + direct play; easiest big integration and a strong differentiator for local libraries. |
| Plex (beta.3) | ❌ | Med | L | More complex auth/transcoding; do after Jellyfin/Emby. |
| Silo (beta.3) | ❌ | Low | M | Small user base. |
| MDBList (1.1.0) | ❌ | Med | L | OAuth + list sync + ratings. |
| Simkl (1.1.0, beta.4) | ❌ | Med | L | OAuth + scrobble + rewatch + "More Like This". |
| Watch parties (1.1.0) | ❌ | Low | XL | Needs a realtime backend; not a priority for Xbox. |
| Built-in Usenet (1.2.0) | ❌ | Low | XL | NNTP + NZB + RAR + repair engine; far outside the current scope. |
| Trakt: completion threshold, rewatch, persisted episode mappings, per-profile snapshot, resume on stream duration (beta.4–8) | 🟡 | High | M | Scrobbling, 401 refresh and a configurable completion threshold (1.7.0) exist. Rewatch local progress reset is covered; upstream Trakt episode mapping is only used for its bulk sync/history matching, which this port does not implement. |
| TorBox alternative-hash cache + fallback past failed debrid results (beta.2) | ✅ | High | S–M | 1.7.0 makes `DebridService` fall through Real-Debrid → TorBox → Premiumize → P2P after any provider failure and surfaces provider errors in the stream dialog. |
| Nuvio Engine (TorrServer replacement) (1.1.0) | 🟡 | — | — | MonoTorrent + range server is an equivalent approach. |
| In-app updater / silent install (1.1.0) | ❌ | High | M | For sideloaded MSIX, check GitHub Releases and hand off to the installer / Device Portal. |
| Localization (~30 locales upstream) (1.1.0+) | ❌ | High | L | No `.resw` at all. Start with the top 5–8 languages and `x:Uid` on shared strings. |
| Accessibility labels + RTL layout (1.1.0, beta.5) | ❌ | Med | M | Screen-reader labels for settings/addons; RTL only if you localize Arabic/Hebrew. |

---

## 5. Already ported / equivalent — don't redo

- Progressive stream loading, per-addon stream groups, 5-minute stream cache, stream filters, auto-play best stream
- Seed-count sorting, resolution/HDR/Dolby Vision prioritization, HDMI HDR mode switching
- Native player + automatic LibVLC fallback, default engine setting, brightness boost, keep-awake
- 30-second D-pad skip, OSD, audio/subtitle track pickers, aspect ratio, fullscreen
- Up Next countdown + next-episode preload, series fallback across meta addons
- Nuvio account, QR sign-in, multi-profile picker, per-profile addon sync, phone QR addon manager
- Trakt device-code OAuth + scrobbling + 401 refresh
- Real-Debrid / TorBox / Premiumize resolution
- Built-in P2P torrent streaming (Torrentio without debrid), Cinemeta catalog fallback
- Local Continue Watching + library, in-library badge, spoiler blur, themes, AMOLED
- Mouse/keyboard/gamepad input, atomic JSON writes, suspend flush, serialized token refresh

---

## 6. Recommended roadmap

### Tier 1 — quick wins, high value (≈1–2 weeks)

1. **Scope progress/library/settings per profile** — fixes cross-profile data bleed.
2. **Library statuses + filters** (watchlist / watching / paused / dropped, auto-update from playback).
3. **Chapters + Skip Intro (chapter-based) + player codec/format badges** (VLC path first).
4. **Subtitle style editor** (font, size, color, background, outline) + force VLC for ASS.
5. **Audio delay control** + remember per-language subtitle offset.
6. **Play Next: prefer current addon / binge group** + **auto-fallback to next stream on failure**.
7. **Mark watched on details hero**, **search query retention + history**, **catalog cursor pagination**.
8. **Trakt completion threshold + rewatch + episode mapping persistence**; fix **debrid fallback chain**.
9. **Update checker** (GitHub Releases) + **diagnostics log export**.

### Tier 2 — medium (≈3–6 weeks)

10. **Episode calendar + premieres** (Trakt + Cinemeta).
11. **In-player episode search** + **random episode/shuffle** + **post-play screen**.
12. **Ambient mode**.
13. **Trailers** (addon trailer URLs first; YouTube via WebView optional).
14. **Collections** + catalog ordering.
15. **Jellyfin / Emby** direct play.
16. **Localization** (top 5–8 languages) + accessibility labels.

### Tier 3 — big bets

17. MDBList and Simkl integrations.
18. Plex.
19. Home layouts / landscape posters / custom poster patterns.
20. Watch parties.
21. Anime remapping + AniSkip.
22. Full audio AutoSync, Dolby Vision RPU, ClearKey (low ROI).

### Deliberately not worth porting

Frame-rate matching, Bluetooth media controls, Android background APK updates, TorrServer, Android TV launcher channels, Mali/Android 9 fixes, Cloudstream plugins, built-in Usenet, libass/PGS internals, Android HLS extractor fixes.

---

## 7. Project hygiene

- **License:** upstream is **GPL-3.0**; this repository has no `LICENSE` file. Add GPL-3.0 and keep attribution to NuvioTV/NuvioMedia.
- **Tests:** no test project. Add unit tests for `AddonService` parsing, `DebridService` fallback order, stream sorting, and settings migrations.
- **CI:** only Release x64 is built; consider a Debug x64 compile check on PRs and a tagged-release artifact.
- **Versioning:** `Package.appxmanifest` is at `1.7.0.0`; keep `CHANGELOG.md` and the manifest version in sync (e.g. generate both from one source).

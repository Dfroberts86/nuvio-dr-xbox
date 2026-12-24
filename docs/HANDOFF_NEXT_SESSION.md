# Nuvio Xbox — next-session handoff (read this first)

Starter prompt for new session: `Read docs/HANDOFF_NEXT_SESSION.md, verify git status, then continue from "Immediate state". Ask before pushing.`

## Immediate state (verified 2026-12-23)
- Repo: `C:\Users\MrEffy\Documents\Default Project`, branch `main`, HEAD `9543f76` = `origin/main` (0 ahead/behind).
- All v1.9.0.0 work below is **uncommitted** (23 modified files, ~+889/−120). Do not assume it is pushed.
- Last Release x64 build succeeded, was registered from `NuvioXbox\bin\x64\Release\ilc`, launched, and user-verified for player/controller/settings work. App was not running at handoff check; relaunch command is under Build/deploy.
- Version in `NuvioXbox\Package.appxmanifest` = `1.9.0.0`. Release notes draft: top entry in `CHANGELOG.md`. Gap doc updated to upstream beta.9 baseline: `docs\UPSTREAM_GAP_ANALYSIS.md`.

## User workflow rules (important — learned the hard way)
1. **Do not push until user explicitly confirms** after testing. Commit only when told.
2. **One concern per build.** Never bundle input/focus fixes with UI/features. Bundling caused repeated controller regressions and wasted tokens.
3. **Freeze list:** controller/gamepad focus, XY navigation, Back handling, profile picker input, player key handling. Touch only for a reported bug in that exact path, isolated build, with a precise repro (screen + action). If repro is vague, ask one targeted question before editing.
4. **No new window-global key handlers** on pages, and nothing that sets `e.Handled=true` globally without a strict scope guard. (A profile-picker `CoreWindow.KeyDown` fallback was removed because it risked app-wide dead controller.)
5. Visual/XAML-only changes must preserve existing control `x:Name`s, handlers, and focus behaviour unless the task explicitly changes them.
6. Prefer **evidence over guesses**: for input bugs use `LocalState\p2p-startup.log` (`[input] focus recovery: ...` lines). Ask user to repro, then read log.
7. **Speed:** use Debug build for iteration; Release (.NET Native ILC) only when deploying. Keep answers/diffs scoped. Don't re-read whole files/history unless needed.
8. User tests on PC via mouse/keyboard/controller. Preserve `LocalState` on reinstall/re-register (loose-package register does this).

## What v1.9.0.0 (uncommitted) contains
Upstream baseline: NuvioTV **1.2.0-beta.9** (2026-12-20). Stable upstream still 1.1.1.

Player:
- Android-TV-style OSD (`PlayerPage.xaml`): no top toolbar (gradient + exit arrow), title/episode/badges bottom-left, full-width seek bar, icon-only circular buttons, time bottom-right. ±30s buttons are now `◀| 30s` / `30s |▶` (arrow + label).
- Back: menu open → 1st B closes menu, 2nd exits; menu hidden → B exits in one press. Back debounce 250ms→100ms (`MainShellPage`).
- OSD auto-hide: 5s timer re-arms while buffering/opening or track panel open (previously expired once before Playing). Paused keeps controls visible.
- External subs: ASS→VLC auto-switch once per playback; no duplicate VLC slaves/native timed-text sources on re-pick; failed download rolls back (previous sub stays, panel stays open for manual picks, toast shown).
- Mouse-click focus fix: click-hide uses `HideOsdKeepFocus()`, mouse-move wake uses `ShowOsdWithFocus()`.

Navigation/focus (working; freeze — see rules):
- Home: Continue Watching focus tracked by `ContentId|VideoId`, restored/scrolled into view after progress reorder; catalog focus restored only on Back navigation.
- Details: returning from player/streams reopens on played episode's season with episode focused (`DetailNavigationArgs.FocusEpisodeId`); delayed loading ring (~300ms).
- Shell focus recovery (`MainShellPage.MainShell_CoreWindowKeyDown`): directional/A/thumbstick with non-navigable focus now calls `FocusContentArea()`. `IsNavigableFocus` must accept controls anywhere on shell page incl. sidebar (ContentFrame-only check caused sidebar yank-back/flicker — do not revert).
- Profile picker: target button focus on Loaded + deferred dispatch (Normal priority, `FocusState.Keyboard`). Page-local `PreviewKeyDown` remains authoritative.
- Library: status menu focuses current status on open; End key jumps to last card.

Data/UX:
- Continue Watching: one card per series (most recent partial episode per `ContentId`) in `SettingsService.GetContinueWatching()`.
- Details primary Play: launches most-recent partial episode (resume pos applied in `StreamSelectionPage`), else first incomplete, else first. Label: Resume SxxExx / Play Next / Play First / Play (movies).
- Autoplay Best Stream: candidate check (`IsAutoPlayable` in `StreamSelectionPage`) now includes debrid/P2P-resolvable torrent streams, not only direct HTTP.
- Library badges live-update: `MetaPreview` implements `INotifyPropertyChanged` (`RefreshLibraryBadge()`); XAML bindings `Mode=OneWay`; Home/Discover/Search subscribe to `LibraryChanged`.

Settings alignment (done this round):
- `SettingsPage.xaml` restructured to upstream groups: YOU (Account, Profiles) / LOOK (Appearance) / WATCH (Content Discovery, Playback w/ Player·Stream Selection·Up Next·P2P subheads, Subtitles) / SERVICES (Integration/Debrid, Tracking/Trakt) / SYSTEM (Advanced, About). All prior control names/handlers preserved.
- New: Preferred Subtitle Language combo (System default; legacy stored `"eng"` intentionally maps to System — selection writes two-letter codes; player `DetectSystemLanguagePreference` honours explicit codes, single pref drives audio+subtitle tokens on Xbox).
- New theme colours appended to `AppThemeName` (after `White`, keeps serialized ints stable): Gold, Jade, ArcticBlue, Graphite, RoseGold (+ palettes in `ThemeService`).
- New: Manage Addons button (→ sidebar Addons), Clear Continue Watching (confirm dialog → `SettingsService.ClearAllWatchProgressAsync()`), About version (from package) + licence text.
- Kept Xbox-specific: HDMI HDR/DV auto-switch, D3D11 hardware decoding, Native/VLC/Auto engine, F11 fullscreen, who's-watching toggle, Seek Step, spoiler blur (moved to Content Discovery).

## Deliberately NOT ported yet (needs new backend/player features — future passes)
MDBList/Simkl/ratings sources; Jellyfin/Plex/Silo media servers; collections; home layouts/settings styles; app language/localization + app font; HDR subtitle preset; auto-skip intro/outro/recap/credits (manual Skip Intro exists); pause overlay/post-play recommendations; frame-rate matching (impossible on UWP); buffer/cache-size tuning UI; P2P cache clear/profile; advanced Android perf flags (RGB565, hardware bitmaps, fast horizontal nav); update channel/in-app updater; watch parties; Usenet; AniSkip. See `docs\UPSTREAM_GAP_ANALYSIS.md` §6 tiers.

## Build / deploy (exact workflow that works)
MSBuild: `C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\MSBuild.exe`
Project: `NuvioXbox\NuvioXbox.csproj`, Platform x64.

1. Stop app and **verify gone** (running app locks `clrcompression.dll`/`NuvioXbox.exe` → ILC3004): `Get-Process NuvioXbox`; if needed `taskkill /PID <id> /F /T`.
2. Debug (fast iteration): MSBuild `/p:Configuration=Debug /p:Platform=x64 /nologo /v:minimal`
3. Release (deploy only): same with `Release`.
4. Register loose package (preserves LocalState), after ACL reset (Release rebuild strips AppContainer ACLs):
   `icacls "<repo>\NuvioXbox\bin\x64\Release\ilc\*" /reset /T /C /Q`
   `Add-AppxPackage -Register "<repo>\NuvioXbox\bin\x64\Release\ilc\AppxManifest.xml" -ForceApplicationShutdown`
5. Launch: `Start-Process "shell:AppsFolder\NuvioMedia.NuvioXbox_3qjdmx82m2dbr!App"` then verify process + `Get-AppxPackage -Name NuvioMedia.NuvioXbox`.
6. Ask user to smoke-test. Only commit when told; only push when explicitly confirmed.

## Smoke checklist after any deploy
Profile picker (controller) → Home D-pad incl. left into sidebar and back → open title → Play → player: D-pad buttons, Play/Pause, ±30s, Subtitles/Audio panels, B closes menu then exits, OSD auto-hides ~5s, mouse click in window then controller still works → Settings scroll/toggles persist.

## Key files
- Player UI/input: `NuvioXbox\Views\PlayerPage.xaml(.cs)` (freeze input paths)
- Shell/back/focus recovery: `NuvioXbox\Views\MainShellPage.xaml.cs`
- Home/CW focus+badges: `NuvioXbox\Views\HomePage.xaml.cs`, `Models\MediaModels.cs` (`MetaPreview`)
- Details return-focus/Play logic: `NuvioXbox\Views\DetailPage.xaml.cs`
- Settings: `NuvioXbox\Views\SettingsPage.xaml(.cs)`, `Models\UserStateModels.cs` (`AppSettings`), `Services\SettingsService.cs`, `Services\ThemeService.cs`
- P2P diagnostics log (evidence): `%LOCALAPPDATA%\Packages\NuvioMedia.NuvioXbox_3qjdmx82m2dbr\LocalState\p2p-startup.log` (backup: same path + `.bak-20261222`)
- Upstream: https://github.com/NuvioMedia/NuvioTV (branch `dev`, latest release tag checked via `gh release list`)

## Next likely steps (user-driven)
1. User smoke-tests settings alignment + player; fix only reported issues, isolated builds.
2. On user approval: commit v1.9.0.0 (all 23 files + this handoff if desired), then push only on explicit confirmation.
3. Optional follow-ups: settings pass 2 (buffer/cache, auto-skip toggles), MDBList/ratings, media servers — each as its own scoped task.

## Addendum (2026-12-23 later sessions)
- v1.9.0.0 committed/pushed (`f21e29f`); Xbox UI Pass 1 (focus visuals), Pass 2 (Y/View/LB-RB accelerators), Pass 3 (safe-area padding; prompt row added then removed as unwanted) committed/pushed. GitHub Release v1.9.0 published with MSIX asset. Settings → About has Check for Updates (GitHub Releases) with Home prompt. Developer credit: `PublisherDisplayName` + About line = Dfroberts86 (signing Publisher `CN=NuvioXboxDev` unchanged).
- Uncommitted at addendum time: audio-language defaulting fixes in `PlayerPage.xaml.cs` (VLC retry + explicit-code normalization + Native preference/manual-stick fix) and prompt-row removal in `MainShellPage.xaml(.cs)`. VLC defaulting verified fixed on Xbox; Native still selects Italian on an Italian/English title (diagnostics added to the pending fix).
- **Xbox deploy rule (user): ask before deploying to the Xbox; build once when the change set is settled, not after every step.**
- **Data-safe Xbox updates:** never uninstall for updates. Use **WinAppDeployCmd** (`deployfiles` + `registerfiles`, no PIN once paired) — verified to preserve sign-in/addons across re-register, same as VS F5. The Device Portal REST loose `register` endpoint **wipes package data** (observed twice: addons reset to defaults, progress deleted, signed out) despite succeeding as an install — do not use it for updates on a console with data. Packaged↔loose conversion requires uninstall = data loss; back up `LocalState\*.json` + `Settings` folder via Device Portal file API first. Full procedure in `README.md` › Building & Deploying.
- **Xbox deploy rule (user): ask before deploying to the Xbox; build once when the change set is settled, not after every step.** Console currently on loose 1.9.0.0 via WinAppDeployCmd (both users registered).

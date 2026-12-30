# Nuvio for Linux (CachyOS / Arch)

Native Linux desktop port of **Nuvio DR** (the Xbox/PC UWP port of
[NuvioTV](https://github.com/NuvioMedia/NuvioTV)). Built with **.NET 8**, **Avalonia**
and **mpv**, sharing the platform-neutral core logic with the UWP app.

## Status by phase

1. **Core extracted** — `Nuvio.Core` (net8.0): addon protocol, Debrid, Trakt,
   Nuvio account/cloud sync, settings/progress/library JSON storage, P2P torrent
   streaming (MonoTorrent + local HTTP range server), diagnostics. Uses XDG
   directories (`~/.config/nuvio`, `~/.cache/nuvio`, `~/.local/state/nuvio`).
2. **Avalonia shell** — Home, Search, Discover, Library, Addons, Settings,
   Detail (seasons/episodes/Play/Add to Library/Mark as Watched), Stream
   Selection, Player. Dark TV-oriented layout, keyboard/mouse navigation and
   optional SDL2 gamepad navigation.
3. **Player** — external **mpv** window controlled over JSON IPC: progress is
   saved back to Nuvio, P2P streams stop cleanly on exit, failed P2P streams
   auto-fallback to the next source. mpv handles VAAPI/Vulkan decoding,
   subtitles, audio tracks, HDR tone-mapping and network cache.
4. **Account / sync** — Nuvio device-code sign-in in Settings → Account;
   addons, profiles and watch progress sync through `NuvioAccountService`.
5. **Packaging** — `install-local.sh` (per-user install), `packaging/PKGBUILD`
   (Arch/CachyOS package), desktop entry and icon.

## Dependencies (CachyOS)

```bash
sudo pacman -S dotnet-sdk dotnet-runtime mpv sdl2
```

- `mpv` is required for playback.
- `sdl2` enables the optional controller poller (`libSDL2-2.0.so.0`).
- `ffmpeg` is usually already pulled in by mpv.

## Run from source (fast iteration)

```bash
cd linux
dotnet run --project Nuvio.Linux/Nuvio.Linux.csproj -c Debug
```

## Build a self-contained linux-x64 folder

```bash
dotnet publish linux/Nuvio.Linux/Nuvio.Linux.csproj \
  -c Release -r linux-x64 --self-contained true \
  -p:PublishReadyToRun=false -o linux/dist/linux-x64
./linux/dist/linux-x64/nuvio
```

## Install for the current user

```bash
chmod +x linux/install-local.sh
./linux/install-local.sh
~/.local/bin/nuvio
```

This installs to `~/.local/share/nuvio`, creates `~/.local/bin/nuvio` and a
desktop entry/icon.

## Install as an Arch/CachyOS package

From a checkout that includes this directory:

```bash
cd linux/packaging
makepkg -si
```

Or publish to the AUR later; the `PKGBUILD` builds from the GitHub `main` branch.
The package depends on `mpv`, `dotnet-runtime` and `icu`; `sdl2` is optional for
controllers.

## Controls

- **Keyboard/mouse**: click cards/buttons; in mpv: `Space` pause, `←/→` seek,
  `↑/↓` volume, `f` fullscreen, `s` subtitles, `j` audio, `q` quit.
- **Controller**: D-pad/left stick moves focus in Nuvio, **A** activates,
  **B** goes back. In mpv: **A** pause, D-pad seek/volume, **LB/RB** ±30s,
  **Start** fullscreen, **B** exit playback.

## Notes / current limitations

- Playback is external mpv rather than embedded video; the Nuvio window
  minimizes while mpv is active and restores automatically when playback ends
  or falls back to another source. This is deliberate for reliability across
  X11/Wayland and hardware decoding.
- Chapter-based Skip Intro/Auto-Skip Outro are not wired into the Linux mpv
  player yet (UWP has them); planned as a follow-up using mpv's `chapter-list`
  IPC property.
- Linux uses the panel's native HDR support via mpv/KDE; tone-mapping depends
  on the mpv build and desktop compositor.
- The Windows UWP project (`NuvioXbox`) remains the Xbox/PC build target.
- UI includes the Xbox-style floating sidebar, progressive Home rows, searchable
  Discover catalog picker, stream filters/sorting, Library tabs/actions, detail
  episode tools, collection source tabs, theme picker and toasts.
- mpv starts in a separate window; Nuvio minimizes while playback is active and
  restores when mpv exits. Optional desktop media-key/MPRIS support works if
  `mpv-mpris` is installed (mpv loads user scripts normally).

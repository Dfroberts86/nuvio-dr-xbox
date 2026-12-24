# Handoff: Xbox UWP MediaPlayer ignores AudioTracks.SelectedIndex (Native engine wrong-language audio)

Paste everything below the line into DeepSeek and ask it to critique the approach and propose a fix.

---

## Context

- App: **Nuvio Xbox**, a UWP C#/XAML app (.NET Native ILC, old-style csproj) running on Xbox Series in Dev Mode, also tested on Windows PC.
- Player page (`PlayerPage.xaml.cs`, ~2900 lines) has two engines:
  - **Native**: `Windows.Media.Playback.MediaPlayer` (`WinMediaPlayer`) + `MediaPlaybackItem` created from `MediaSource.CreateFromUri(streamUri)`. Stream URIs are debrid/HTTP redirects or a local P2P proxy (`http://127.0.0.1:...`).
  - **VLC**: LibVLCSharp. VLC works correctly, including default audio selection and manual switching. The bug is Native-only.
- Language preference: a single setting `PreferredSubtitleLanguage` (default `"system"`). `DetectSystemLanguagePreference()` builds a token set from the setting (explicit two-letter code) or `GlobalizationPreferences.Languages[0]`, e.g. for English: `en,eng,english`. The same tokens drive subtitle and audio selection in both engines, and VLC gets `--audio-language=<tokens>`.

## Symptom

- Test file: dual-audio MKV, track 0 = Italian (`lang=it`), track 1 = English (`lang=en`), both `FullySupported`. Xbox system language = English; setting = System default.
- **Native plays Italian.** VLC plays English by default and manual switching works in VLC.
- In Native, changing the audio track by any method does not change the rendered audio. Manual selection in our Audio panel also doesn't stick.

## Evidence (diagnostics log from the Xbox, verbatim)

```
15:24:34.142 player: language pref stored=system tokens=en,eng,english
15:24:35.159 player: native audio cur=0 -> target=1 tracks=[0] lang=it label= status=FullySupported; [1] lang=en label= status=FullySupported;
15:24:35.258 player: native player MediaOpened
15:24:35.262 player: native audio pre-play force set index=1 readback=1 state=Paused
```

And in a separate session, manual selection during playback:

```
15:24:43.632 player: native audio set index=1 readback=1 state=Paused
```

`SelectedIndex` reads back as 1 in every timing, but the rendered audio remains track 0 (Italian).

## Code involved (simplified)

```csharp
// MediaPlayer created paused; first Play happens in MediaOpened after selection:
_nativePlayer = new WinMediaPlayer { AutoPlay = false, RealTimePlayback = false };
_nativeItem = new MediaPlaybackItem(_nativeSource);
_nativeItem.AudioTracksChanged += (s, ev) => RunOnUiSafe(() =>
{
    ApplyNativeDefaultTracks();
    ValidateNativeTracks();
});
_nativePlayer.MediaOpened += (s, ev) => RunOnUiSafe(OnNativeMediaOpened);
_nativePlayer.Source = _nativeItem;
// (no Play() here anymore)

private async void OnNativeMediaOpened()
{
    _nativeMediaOpened = true;
    ApplyNativeDefaultTracks();      // sets SelectedIndex while Paused
    ValidateNativeTracks();
    UpdateTrackBadges();
    // force-change: reset then set preferred index
    _nativeItem.AudioTracks.SelectedIndex = -1;
    _nativeItem.AudioTracks.SelectedIndex = pref;   // pref == 1
    _nativePlayer.Play();            // first Play only now
}
```

Preferred-track search (`FindPreferredNativeAudioIndex`): first preferred+supported, then preferred (any support), then first supported, then first track. `IsPreferredLanguageTrack` splits track `Language`/`Label` on non-word chars and checks against tokens `{en, eng, english}`. Track 1 (`lang=en`, empty label, FullySupported) is correctly found.

Manual/pause-set-play helper used for both auto-reassert and manual panel picks:

```csharp
private async Task SetNativeAudioTrackAsync(int index)
{
    bool wasPlaying = player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing;
    if (wasPlaying) player.Pause();
    // wait until Paused (poll 100ms, max 1s)
    try { _nativeItem.AudioTracks.SelectedIndex = -1; } catch { }
    _nativeItem.AudioTracks.SelectedIndex = index;
    if (wasPlaying) player.Play();
}
```

## What has already been tried (all fail identically: readback correct, rendered track stays 0)

1. Set `SelectedIndex` in `AudioTracksChanged` during opening.
2. Set it in `MediaOpened` (player autoplaying).
3. Retry sets at Playing +1s/+2.5s/+5s.
4. Pause → set → resume during playback (manual picks too).
5. `AutoPlay=false`, set while Paused in `MediaOpened` before first `Play()`.
6. Force-change: set `-1` then set preferred index (pre-play in `MediaOpened`, and in the pause-set-play helper).
7. Skipping the initial during-opening set doesn't matter either; every timing above was logged with `readback=1` and correct playback state, yet track 0 renders.

Known related report: microsoft/WindowsAppSDK#4450 ("MediaPlaybackItem.AudioTracks.SelectedIndex is not respected if set too early"; workaround: set it while the session is Paused) — we implemented that workaround and it still does not take effect for this source.

## Questions for DeepSeek

1. What are we missing? Is there a different API/mechanism required to select the rendered audio track on Xbox `MediaPlayer` for a `MediaSource.CreateFromUri` item (e.g. must the item be recreated via `MediaSource.OpenAsync()` first, tracks preselected on a clone, `SetEnabled` equivalent, stream descriptor attributes, or `MediaPlayerElement.TransportControls`)?
2. Could the local-P2P-proxy / redirect URI source type make `SelectedIndex` a no-op (e.g. single MF stream descriptor despite enumerated tracks)? How would we detect that?
3. Is there a reliable way to *verify* which track is actually rendering (vs. the `SelectedIndex` property)?
4. If the platform simply won't switch for this source, is falling back to VLC when the preferred track isn't track 0 the right product workaround, or is there a cleaner option?
5. Please critique our current code path (`PlayerPage.xaml.cs`: `ApplyNativeDefaultTracks`, `FindPreferredNativeAudioIndex`, `SetNativeAudioTrackAsync`, `OnNativeMediaOpened`) and propose a minimal, concrete change — ideally with a small repro/test plan for Xbox.

## Constraints

- Must keep working on Xbox Dev Mode sideloaded UWP (.NET Native ILC build; avoid APIs needing desktop extensions/full-trust).
- VLC engine already works; Native is preferred when it works (HDR/DV pipeline, hardware decoding).
- User language preference is a single setting that drives both audio and subtitles (upstream Nuvio behavior).

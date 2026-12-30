using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Nuvio.Core.Models;
using Nuvio.Core.Services;

namespace Nuvio.Linux;

public sealed class PlayerView : UserControl
{
    private readonly MainWindow _shell;
    private readonly PlayerArgs _args;
    private readonly TextBlock _status;
    private readonly TextBlock _progress;
    private readonly Button _stopButton;
    private MpvController _mpv;
    private bool _finished;
    private bool _failed;
    private long _lastSaveTick;
    private bool _saving;

    public PlayerView(MainWindow shell, PlayerArgs args)
    {
        _shell = shell;
        _args = args;
        _status = Ui.Label("Starting mpv...", 16, true);
        _progress = Ui.Label("", 14, false, Ui.Muted);
        _stopButton = Ui.Btn("Stop playback", () => StopPlayer(), primary: true, width: 180);
        var backBtn = Ui.Btn("Back to streams", () =>
        {
            if (_mpv != null) StopPlayer();
            else _shell.GoBack();
        }, width: 180);

        string episodeLine = (args.Season.HasValue && args.EpisodeNumber.HasValue)
            ? $"S{args.Season:D2}E{args.EpisodeNumber:D2}  •  {args.EpisodeTitle}"
            : "";

        var content = new StackPanel { Spacing = 16, Margin = new Thickness(44, 38, 44, 44) };
        content.Children.Add(Ui.Label("Now Playing", 16, true, Ui.Accent));
        content.Children.Add(Ui.Label(args.Title ?? "Playback", 30, true));
        if (!string.IsNullOrWhiteSpace(episodeLine)) content.Children.Add(Ui.Label(episodeLine, 16, false, Ui.Muted));
        content.Children.Add(_status);
        content.Children.Add(_progress);
        var btnRow = Ui.HRow();
        btnRow.Children.Add(_stopButton);
        btnRow.Children.Add(backBtn);
        content.Children.Add(btnRow);
        content.Children.Add(Ui.Label(
            "Playback runs in a separate mpv window; Nuvio minimizes while mpv is active and returns when it closes. " +
            "Click the mpv window to use keyboard controls " +
            "(Space pause, ←/→ seek, ↑/↓ volume, f fullscreen, s subtitles, j audio, q quit).\n" +
            "Controller still works while minimized: A pause · D-pad seek/volume · B exit · LB/RB ±30s · Start fullscreen.",
            13, false, Ui.Subtle));
        Content = content;

        Loaded += (_, _) => StartPlayer();
    }

    private void StartPlayer()
    {
        try
        {
            TorrentStreamingService.Instance.FirstByteTimeout += OnFirstByteTimeout;
            double startSec = Math.Max(0, _args.StartPositionMs / 1000.0);
            _mpv = new MpvController(_args.StreamUrl, startSec, _args.Title);
            _mpv.ProgressChanged += OnProgressChanged;
            _status.Text = "Playing in mpv window";
            _shell.MinimizeForPlayer();
            _ = WaitExitAsync(_mpv);
        }
        catch (Exception ex)
        {
            P2PDiagnostics.LogException("[linux] mpv start failed", ex);
            try { TorrentStreamingService.Instance.FirstByteTimeout -= OnFirstByteTimeout; } catch { }
            _status.Text = "Could not start mpv. Install it with: sudo pacman -S mpv\n" + ex.Message;
        }
    }

    private void OnProgressChanged(double pos, double dur)
    {
        Dispatcher.UIThread.Post(() =>
        {
            _progress.Text = dur > 0
                ? $"{Ui.FormatTime((long)(pos * 1000))} / {Ui.FormatTime((long)(dur * 1000))}"
                : Ui.FormatTime((long)(pos * 1000));
        });
        if (pos >= 5 && !_saving && Environment.TickCount64 - _lastSaveTick >= 5000)
        {
            _lastSaveTick = Environment.TickCount64;
            _ = SaveProgressAsync(pos, dur, false);
        }
    }

    private async Task WaitExitAsync(MpvController mpv)
    {
        int code = 0;
        try { code = await mpv.ExitTask; } catch { }
        double pos = mpv.PositionSeconds;
        double dur = mpv.DurationSeconds;
        try { TorrentStreamingService.Instance.FirstByteTimeout -= OnFirstByteTimeout; } catch { }
        if (TorrentStreamingService.IsLocalTorrentUrl(_args.StreamUrl))
        {
            try { await TorrentStreamingService.Instance.StopAsync(); } catch { }
        }
        if (pos > 3 && dur > 0)
        {
            bool completed = pos / dur >= 0.90;
            await SaveProgressAsync(pos, dur, completed);
        }
        Dispatcher.UIThread.Post(FinishPlayer);
    }

    private async Task SaveProgressAsync(double posSec, double durSec, bool completed)
    {
        if (_saving) return;
        _saving = true;
        try
        {
            long durMs = durSec > 0 ? (long)(durSec * 1000) : 0;
            long posMs = completed && durMs > 0 ? durMs : (long)(posSec * 1000);
            if (durMs <= 0 || posMs < 5000) return;
            var item = new WatchProgressItem
            {
                ContentId = _args.Meta?.Id ?? _args.VideoId,
                VideoId = _args.VideoId,
                ContentType = _args.ContentType,
                Title = _args.Title,
                EpisodeTitle = _args.EpisodeTitle,
                Season = _args.Season,
                Episode = _args.EpisodeNumber,
                Poster = _args.Meta?.Poster,
                Backdrop = _args.Meta?.DisplayBackdrop,
                PositionMs = posMs,
                DurationMs = durMs,
                LastWatchedUtc = DateTimeOffset.UtcNow
            };
            await SettingsService.Instance.UpsertWatchProgressAsync(item);
            P2PDiagnostics.Log($"[linux] progress saved {posMs}/{durMs} completed={completed}");
        }
        catch (Exception ex)
        {
            P2PDiagnostics.LogException("[linux] save progress failed", ex);
        }
        finally
        {
            _saving = false;
        }
    }

    private void OnFirstByteTimeout(object sender, EventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_finished || _mpv == null) return;
            if (_mpv.PositionSeconds > 0.5) return;
            _failed = true;
            P2PDiagnostics.Log("[linux] P2P first-byte timeout -> auto-fallback");
            try { _mpv.Quit(); } catch { }
        });
    }

    private void StopPlayer()
    {
        try { _mpv?.Quit(); } catch { }
    }

    public bool HandleGamepad(GamepadAction action)
    {
        if (_mpv == null || _finished) return false;
        switch (action)
        {
            case GamepadAction.Accept: _mpv.CyclePause(); return true;
            case GamepadAction.Left: _mpv.SeekRelative(-5); return true;
            case GamepadAction.Right: _mpv.SeekRelative(5); return true;
            case GamepadAction.Up: _mpv.AdjustVolume(5); return true;
            case GamepadAction.Down: _mpv.AdjustVolume(-5); return true;
            case GamepadAction.LeftShoulder: _mpv.SeekRelative(-30); return true;
            case GamepadAction.RightShoulder: _mpv.SeekRelative(30); return true;
            case GamepadAction.Menu: _mpv.ToggleFullscreen(); return true;
            case GamepadAction.Back:
                _mpv.Quit();
                return true;
        }
        return false;
    }

    private void FinishPlayer()
    {
        if (_finished) return;
        _finished = true;
        try { _mpv?.Dispose(); } catch { }
        _mpv = null;
        _shell.ActivePlayer = null;
        _shell.RestoreAfterPlayer();
        if (_failed && _args.Stream != null)
        {
            _shell.ReturnToStreamsAndFallback(_args.Stream);
        }
        else
        {
            _shell.GoBack();
        }
    }
}

using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Nuvio.Core.Services;

namespace Nuvio.Linux;

public sealed class SettingsView : UserControl
{
    private readonly MainWindow _shell;
    private readonly StackPanel _toggles = new() { Spacing = 6 };
    private readonly TextBlock _accountStatus = Ui.Label("", 14, false, Ui.Muted);
    private readonly TextBlock _accountDetail = Ui.Label("", 13, false, Ui.Subtle);
    private bool _signingIn;

    public SettingsView(MainWindow shell)
    {
        _shell = shell;
        var root = new StackPanel { Spacing = 18, Margin = new Thickness(44, 28, 44, 44) };
        root.Children.Add(Ui.Label("Settings", 28, true));

        root.Children.Add(Ui.Label("Playback", 18, true));
        root.Children.Add(_toggles);

        root.Children.Add(Ui.Label("Account", 18, true));
        root.Children.Add(_accountStatus);
        root.Children.Add(_accountDetail);
        var accountButtons = Ui.HRow();
        accountButtons.Children.Add(Ui.Btn("Sign in with Nuvio (device code)", () => _ = StartSignInAsync(), primary: true));
        accountButtons.Children.Add(Ui.Btn("Sign out", () => _ = SignOutAsync()));
        accountButtons.Children.Add(Ui.Btn("Sync progress now", () => _ = SyncAsync()));
        root.Children.Add(accountButtons);

        root.Children.Add(Ui.Label("Linux Player", 18, true));
        root.Children.Add(Ui.Label(
            "Playback uses the external mpv player (mpv must be installed: pacman -S mpv).\n" +
            "mpv keyboard: Space pause · ←/→ seek · ↑/↓ volume · f fullscreen · s subtitles · j audio · q quit.\n" +
            "Controller: A pause · D-pad seek/volume · B exit · X subtitles · Y audio · Start fullscreen.",
            13, false, Ui.Muted));

        root.Children.Add(Ui.Label("About", 18, true));
        root.Children.Add(Ui.Label(
            $"Nuvio DR for Linux {AppInfo.Version}\n" +
            "Unofficial UWP/Linux port of NuvioTV by NuvioMedia (Android TV). GPL-3.0 — see LICENSE in the repository.",
            13, false, Ui.Subtle));

        Content = Ui.PageScroll(root);
        Loaded += (_, _) =>
        {
            BuildToggles();
            RefreshAccount();
        };
    }

    private void BuildToggles()
    {
        Ui.Clear(_toggles);
        var s = SettingsService.Instance.Settings;
        AddToggle("Auto-Play Best Stream", s.AutoPlayBestStream, v => s.AutoPlayBestStream = v);
        AddToggle("Auto-Fallback to Next Stream on Failure", s.AutoFallbackNextStream, v => s.AutoFallbackNextStream = v);
        AddToggle("Built-In P2P Torrent Streaming", s.EnableP2PTorrentStreaming, v => s.EnableP2PTorrentStreaming = v);
        AddToggle("Auto-Play Next Episode", s.AutoPlayNextEpisode, v => s.AutoPlayNextEpisode = v);
        AddToggle("Hardware Decoding (mpv hwdec=auto-safe)", s.HardwareDecoding, v => s.HardwareDecoding = v);
        AddToggle("Blur Unwatched Episode Thumbnails", s.BlurUnwatchedEpisodes, v => s.BlurUnwatchedEpisodes = v);
    }

    private void AddToggle(string label, bool value, Action<bool> setter)
    {
        Button button = null;
        button = Ui.Btn($"{label}: {(value ? "On" : "Off")}", () =>
        {
            bool next = !(button.Content?.ToString()?.EndsWith("On") ?? false);
            setter(next);
            button.Content = $"{label}: {(next ? "On" : "Off")}";
            _ = SettingsService.Instance.SaveSettingsAsync();
        });
        button.HorizontalAlignment = HorizontalAlignment.Stretch;
        button.HorizontalContentAlignment = HorizontalAlignment.Left;
        _toggles.Children.Add(button);
    }

    private void RefreshAccount()
    {
        var account = NuvioAccountService.Instance;
        if (account.IsSignedIn)
        {
            _accountStatus.Text = $"Signed in{(string.IsNullOrWhiteSpace(account.Email) ? "" : " as " + account.Email)}";
            _accountDetail.Text = $"{account.Profiles.Count} profile(s); active profile {account.ActiveProfileIndex}.";
        }
        else
        {
            _accountStatus.Text = "Not signed in";
            _accountDetail.Text = "Sign in to sync profiles, addons and watch progress across devices.";
        }
    }

    private async Task StartSignInAsync()
    {
        if (_signingIn) return;
        _signingIn = true;
        try
        {
            var info = await NuvioAccountService.Instance.StartDeviceLoginAsync();
            _accountStatus.Text = $"Go to {info.VerificationUrl} and enter code {info.UserCode}";
            _accountDetail.Text = $"Or open {info.LinkUrl}";
            using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            await NuvioAccountService.Instance.WaitForDeviceLoginAsync(cts.Token);
            _accountStatus.Text = "Signed in.";
            RefreshAccount();
        }
        catch (Exception ex)
        {
            _accountStatus.Text = "Sign-in failed: " + ex.Message;
        }
        finally
        {
            _signingIn = false;
        }
    }

    private async Task SignOutAsync()
    {
        try { await NuvioAccountService.Instance.SignOutAsync(); } catch { }
        RefreshAccount();
    }

    private async Task SyncAsync()
    {
        try
        {
            await NuvioAccountService.Instance.PullProfilesAsync();
            await NuvioAccountService.Instance.PullProfileAddonsAsync();
            await NuvioAccountService.Instance.PullAndMergeWatchProgressAsync();
            _accountDetail.Text = "Sync complete.";
        }
        catch (Exception ex)
        {
            _accountDetail.Text = "Sync failed: " + ex.Message;
        }
    }
}

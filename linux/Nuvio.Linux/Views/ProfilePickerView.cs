using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Nuvio.Core.Models;
using Nuvio.Core.Services;

namespace Nuvio.Linux;

public sealed class ProfilePickerView : UserControl
{
    private readonly MainWindow _shell;
    private readonly WrapPanel _profilesPanel = new() { Orientation = Orientation.Horizontal };
    private readonly TextBlock _status = Ui.Label("", 14, false, Ui.Muted);
    private readonly Border _pinPanel;
    private readonly TextBox _pinBox = new() { Watermark = "Enter PIN", PasswordChar = '*', MaxLength = 12, Width = 220 };
    private readonly TextBlock _pinStatus = Ui.Label("", 13, false, Ui.Accent);
    private NuvioProfile _pendingProfile;
    private bool _busy;

    public ProfilePickerView(MainWindow shell)
    {
        _shell = shell;
        var title = Ui.Label("Who's watching?", 38, true);
        title.HorizontalAlignment = HorizontalAlignment.Center;
        _status.HorizontalAlignment = HorizontalAlignment.Center;

        _profilesPanel.HorizontalAlignment = HorizontalAlignment.Center;
        var profilesScroll = new ScrollViewer
        {
            Content = _profilesPanel,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            HorizontalAlignment = HorizontalAlignment.Center
        };

        var pinRow = Ui.HRow(10);
        pinRow.HorizontalAlignment = HorizontalAlignment.Center;
        pinRow.Children.Add(_pinBox);
        pinRow.Children.Add(Ui.Btn("Unlock", () => _ = TryUnlockAsync(), primary: true, width: 120));
        pinRow.Children.Add(Ui.Btn("Cancel", HidePin, width: 110));
        var pinStack = new StackPanel { Spacing = 10, HorizontalAlignment = HorizontalAlignment.Center };
        pinStack.Children.Add(Ui.Label("Enter profile PIN", 16, true));
        pinStack.Children.Add(pinRow);
        pinStack.Children.Add(_pinStatus);
        _pinPanel = Ui.Box(pinStack, Ui.Panel, new Thickness(22), 14, new Thickness(0), Ui.Line);
        _pinPanel.HorizontalAlignment = HorizontalAlignment.Center;
        _pinPanel.IsVisible = false;

        var continueBtn = Ui.Btn("Continue to Home", () => _shell.ShowHome(), width: 180);
        continueBtn.HorizontalAlignment = HorizontalAlignment.Center;

        var root = new StackPanel
        {
            Spacing = 26,
            Margin = new Thickness(44, 36, 44, 44),
            HorizontalAlignment = HorizontalAlignment.Center
        };
        root.Children.Add(title);
        root.Children.Add(profilesScroll);
        root.Children.Add(_status);
        root.Children.Add(_pinPanel);
        root.Children.Add(continueBtn);
        Content = Ui.PageScroll(root);

        _pinBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                _ = TryUnlockAsync();
                e.Handled = true;
            }
        };
        Loaded += async (_, _) =>
        {
            RenderProfiles();
            try
            {
                await NuvioAccountService.Instance.PullProfilesAsync();
                RenderProfiles();
            }
            catch
            {
            }
        };
    }

    private void RenderProfiles()
    {
        var account = NuvioAccountService.Instance;
        Ui.Clear(_profilesPanel);
        if (account.Profiles.Count == 0)
        {
            _status.Text = "No profiles found on this account.";
            return;
        }
        _status.Text = "Each profile has its own addons, library and watch progress.";

        int count = account.Profiles.Count;
        double avatarSize = count >= 7 ? 76 : (count >= 5 ? 88 : 110);
        foreach (var profile in account.Profiles)
        {
            var captured = profile;
            var badge = new AvatarBadge(avatarSize, count >= 7 ? 30 : (count >= 5 ? 36 : 44), Ui.Accent);
            badge.Set(profile.Initial, profile.AvatarColorHex, profile.AvatarUrl, Ui.Accent);
            badge.HorizontalAlignment = HorizontalAlignment.Center;

            var stack = new StackPanel { Spacing = 8, Width = avatarSize + 34, HorizontalAlignment = HorizontalAlignment.Center };
            stack.Children.Add(badge);
            var name = Ui.Label(profile.DisplayName, count >= 7 ? 15 : 18, true);
            name.HorizontalAlignment = HorizontalAlignment.Center;
            name.TextAlignment = TextAlignment.Center;
            stack.Children.Add(name);
            if (profile.PinEnabled)
            {
                var locked = Ui.Label("PIN locked", 12, false, Ui.Muted);
                locked.HorizontalAlignment = HorizontalAlignment.Center;
                stack.Children.Add(locked);
            }
            var btn = new Button
            {
                Content = stack,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(2),
                BorderBrush = profile.ProfileIndex == account.ActiveProfileIndex ? Ui.Accent : Brushes.Transparent,
                CornerRadius = new CornerRadius(14),
                Padding = new Thickness(12),
                Margin = new Thickness(8, 4, 8, 8),
                Cursor = new Cursor(StandardCursorType.Hand)
            };
            btn.Click += (_, _) => _ = SelectProfileAsync(captured);
            _profilesPanel.Children.Add(btn);
        }
    }

    private async Task SelectProfileAsync(NuvioProfile profile)
    {
        if (_busy || profile == null) return;
        if (profile.PinEnabled)
        {
            _pendingProfile = profile;
            _pinStatus.Text = string.Empty;
            _pinBox.Text = string.Empty;
            _pinPanel.IsVisible = true;
            Dispatcher.UIThread.Post(() => { try { _pinBox.Focus(); } catch { } }, DispatcherPriority.Background);
            return;
        }
        await ActivateAsync(profile);
    }

    private async Task TryUnlockAsync()
    {
        if (_busy || _pendingProfile == null) return;
        string pin = _pinBox.Text ?? string.Empty;
        if (string.IsNullOrWhiteSpace(pin))
        {
            _pinStatus.Text = "Enter the profile PIN.";
            return;
        }
        _busy = true;
        try
        {
            var result = await NuvioAccountService.Instance.VerifyProfilePinAsync(_pendingProfile.ProfileIndex, pin);
            if (result == null || !result.Unlocked)
            {
                _pinStatus.Text = string.IsNullOrWhiteSpace(result?.Message) ? "Incorrect PIN." : result.Message;
                _pinBox.Text = string.Empty;
                return;
            }
            var profile = _pendingProfile;
            HidePin();
            await ActivateAsync(profile);
        }
        catch (Exception ex)
        {
            _pinStatus.Text = "PIN check failed: " + ex.Message;
        }
        finally
        {
            _busy = false;
        }
    }

    private void HidePin()
    {
        _pinPanel.IsVisible = false;
        _pendingProfile = null;
        _pinStatus.Text = string.Empty;
        _pinBox.Text = string.Empty;
    }

    private async Task ActivateAsync(NuvioProfile profile)
    {
        if (profile == null) return;
        _busy = true;
        try
        {
            var account = NuvioAccountService.Instance;
            await account.SetActiveProfileAsync(profile.ProfileIndex);
            account.ProfilePickedThisRun = true;
            _shell.ShowHome();
        }
        catch (Exception ex)
        {
            _status.Text = "Could not switch profile: " + ex.Message;
            _shell.ShowToast("Profile switch failed: " + ex.Message);
        }
        finally
        {
            _busy = false;
        }
    }
}

using System;
using System.Linq;
using NuvioXbox.Helpers;
using NuvioXbox.Models;
using NuvioXbox.Services;
using Windows.UI;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Navigation;

namespace NuvioXbox.Views
{
    public sealed class DetailNavigationArgs
    {
        public string Id { get; set; }
        public string Type { get; set; }
        public string AddonBaseUrl { get; set; }
        public MetaPreview Preview { get; set; }
        // Set when leaving Details for an episode's streams so returning
        // (back stack reuses this args object) can re-focus that episode row.
        public string FocusEpisodeId { get; set; }
    }

    public sealed class FolderDetailNavigationArgs
    {
        public string CollectionId { get; set; }
        public string FolderId { get; set; }
        public string FolderTitle { get; set; }
    }

    public sealed class StreamNavigationArgs
    {
        public Meta Meta { get; set; }
        public VideoEpisode Episode { get; set; }
        public string VideoId { get; set; }
        public string ContentType { get; set; }
        public string Title { get; set; }
        public string EpisodeTitle { get; set; }
        public int? Season { get; set; }
        public int? EpisodeNumber { get; set; }
        public string PreferredAddonName { get; set; }
        public string PreferredBingeGroup { get; set; }
    }

    public sealed class PlayerNavigationArgs
    {
        public string StreamUrl { get; set; }
        public StreamItem Stream { get; set; }
        public Meta Meta { get; set; }
        public VideoEpisode Episode { get; set; }
        public string VideoId { get; set; }
        public string ContentType { get; set; }
        public string Title { get; set; }
        public string EpisodeTitle { get; set; }
        public int? Season { get; set; }
        public int? EpisodeNumber { get; set; }
        public long StartPositionMs { get; set; }
    }

    public sealed partial class MainShellPage : Page
    {
        public static MainShellPage Current { get; private set; }

        private string _activeSection = "Home";
        private bool _sidebarExpanded;
        private bool _updatePromptShown;
        private bool _updateCheckInFlight;
        private Type _lastNavigatedPageType;
        private long _lastBackHandledTick;
        private long _lastSuccessfulBackTick;
        private long _lastNavigationTick;

        public MainShellPage()
        {
            InitializeComponent();
            Current = this;
            SystemNavigationManager.GetForCurrentView().BackRequested += OnBackRequested;
            Loaded += MainShellPage_Loaded;
            SizeChanged += (s, e) => ApplySidebarWidth();
            Window.Current.CoreWindow.KeyDown += MainShell_CoreWindowKeyDown;
            NuvioAccountService.Instance.AccountChanged += OnAccountChanged;
            RefreshSidebarProfile();
        }

        private void MainShell_CoreWindowKeyDown(CoreWindow sender, KeyEventArgs e)
        {
            // Xbox Start/Menu handling runs before the e.Handled check: XAML can
            // pre-mark GamepadMenu as handled on Xbox before this handler runs.
            if (e.VirtualKey == Windows.System.VirtualKey.GamepadMenu ||
                e.VirtualKey == Windows.System.VirtualKey.Application)
            {
                TryHandleGlobalContextMenu(e);
                return;
            }

            if (e.Handled) return;

            // Focus recovery: a mouse click can leave focus on a non-navigable
            // element (or nowhere), after which XY gamepad navigation is dead.
            // If a directional/A press arrives while focus is not on an
            // interactive control inside the frame, restore focus to the
            // page's first focusable element. Never while a popup/dialog is
            // open: dialog buttons live in the popup root (not a shell-page
            // subtree), so recovery would yank focus behind the dialog.
            var vk = e.VirtualKey;
            if (!HasOpenPopups() &&
                (vk == Windows.System.VirtualKey.GamepadDPadLeft || vk == Windows.System.VirtualKey.GamepadDPadRight ||
                vk == Windows.System.VirtualKey.GamepadDPadUp || vk == Windows.System.VirtualKey.GamepadDPadDown ||
                vk == Windows.System.VirtualKey.GamepadLeftThumbstickLeft || vk == Windows.System.VirtualKey.GamepadLeftThumbstickRight ||
                vk == Windows.System.VirtualKey.GamepadLeftThumbstickUp || vk == Windows.System.VirtualKey.GamepadLeftThumbstickDown ||
                vk == Windows.System.VirtualKey.GamepadRightThumbstickLeft || vk == Windows.System.VirtualKey.GamepadRightThumbstickRight ||
                vk == Windows.System.VirtualKey.GamepadRightThumbstickUp || vk == Windows.System.VirtualKey.GamepadRightThumbstickDown ||
                vk == Windows.System.VirtualKey.GamepadA ||
                vk == Windows.System.VirtualKey.NavigationLeft || vk == Windows.System.VirtualKey.NavigationRight ||
                vk == Windows.System.VirtualKey.NavigationUp || vk == Windows.System.VirtualKey.NavigationDown ||
                vk == Windows.System.VirtualKey.NavigationAccept))
            {
                var focusedEl = Windows.UI.Xaml.Input.FocusManager.GetFocusedElement() as DependencyObject;
                if (!IsNavigableFocus(focusedEl))
                {
                    Control recovered = null;
                    if (focusedEl is ItemsControl itemsControl && IsChildOf(itemsControl, ContentFrame))
                    {
                        recovered = FindFirstFocusableControl(itemsControl);
                        if (recovered != null)
                        {
                            recovered.Focus(FocusState.Programmatic);
                            Services.P2PDiagnostics.Log(
                                $"[input] focus recovery: key={vk} focused=ItemsControl -> child={recovered.GetType().Name} name={recovered.Name}");
                        }
                    }
                    if (recovered == null)
                    {
                        Services.P2PDiagnostics.Log($"[input] focus recovery: key={vk} focused={(focusedEl == null ? "<null>" : focusedEl.GetType().Name)}");
                        FocusContentArea();
                    }
                }
            }
            // Xbox accelerators (Y = Search, View = nav pane, LB/RB = page
            // left/right). Strictly scoped: never on the player or profile
            // picker (they own Y/LB/RB themselves) and never over popups.
            if (TryHandleXboxAccelerator(vk))
            {
                e.Handled = true;
                return;
            }

            if (e.VirtualKey == Windows.System.VirtualKey.F11)
            {
                try
                {
                    var view = Windows.UI.ViewManagement.ApplicationView.GetForCurrentView();
                    if (view.IsFullScreenMode)
                        view.ExitFullScreenMode();
                    else
                        view.TryEnterFullScreenMode();
                    e.Handled = true;
                }
                catch
                {
                }
                return;
            }

            // Controller B / hardware Back should always unwind navigation, even when the
            // focused control or a page overlay would otherwise swallow the key.
            if (e.VirtualKey == Windows.System.VirtualKey.GamepadB ||
                e.VirtualKey == Windows.System.VirtualKey.GoBack)
            {
                Services.P2PDiagnostics.Log(
                    $"[input] back keydown page={ContentFrame.CurrentSourcePageType?.Name} canGo={ContentFrame.CanGoBack} popups={HasOpenPopups()}");
                // Let the system close flyouts / dialogs first.
                if (!HasOpenPopups() && HandleBackNavigation())
                {
                    e.Handled = true;
                }
                else if (!HasOpenPopups() && IsStragglerBack())
                {
                    Services.P2PDiagnostics.Log("[input] back straggler swallowed (corewindow)");
                    e.Handled = true;
                }
                else if (!HasOpenPopups() && HandleTopLevelBack())
                {
                    e.Handled = true;
                }
            }
        }

        private void TryHandleGlobalContextMenu(KeyEventArgs e)
        {
            var focusedElement = Windows.UI.Xaml.Input.FocusManager.GetFocusedElement() as DependencyObject;
            FrameworkElement anchor = null;
            object target = null;
            bool resolved = Helpers.TitleContextMenus.TryResolveFocusedTarget(focusedElement, out anchor, out target);

            var pageType = ContentFrame.CurrentSourcePageType;
            bool popups = HasOpenPopups();
            try
            {
                Services.P2PDiagnostics.Log(
                    $"[input] menu key vk={e.VirtualKey} handled={e.Handled} page={pageType?.Name} " +
                    $"focus={focusedElement?.GetType().Name} data={target?.GetType().Name} resolved={resolved} popups={popups}");
            }
            catch { }

            if (popups || !resolved) return;
            if (pageType == typeof(PlayerPage) || pageType == typeof(ProfilePickerPage)) return;

            if (Helpers.TitleContextMenus.TryShowForFocusedElement(focusedElement))
                e.Handled = true;
        }

        private bool TryHandleXboxAccelerator(Windows.System.VirtualKey vk)
        {
            bool isY = vk == Windows.System.VirtualKey.GamepadY;
            bool isView = vk == Windows.System.VirtualKey.GamepadView;
            bool isLB = vk == Windows.System.VirtualKey.GamepadLeftShoulder;
            bool isRB = vk == Windows.System.VirtualKey.GamepadRightShoulder;
            if (!isY && !isView && !isLB && !isRB) return false;
            if (HasOpenPopups()) return false;

            var pageType = ContentFrame.CurrentSourcePageType;
            if (pageType == typeof(PlayerPage) || pageType == typeof(ProfilePickerPage))
                return false;

            if (isY)
            {
                Services.P2PDiagnostics.Log("[input] accelerator: Y -> Search");
                NavigateSection("Search");
                FocusContentArea();
                return true;
            }

            if (isView)
            {
                Button[] buttons = { NavHome, NavSearch, NavDiscover, NavLibrary, NavAddons, NavSettings };
                foreach (var btn in buttons)
                {
                    if (string.Equals(btn.Tag as string, _activeSection, StringComparison.OrdinalIgnoreCase))
                    {
                        Services.P2PDiagnostics.Log("[input] accelerator: View -> sidebar");
                        btn.Focus(FocusState.Keyboard);
                        return true;
                    }
                }
                return false;
            }

            // LB/RB: page the innermost horizontal ScrollViewer that contains
            // focus. Text-entry and combo/slider controls keep native behaviour.
            var focused = Windows.UI.Xaml.Input.FocusManager.GetFocusedElement() as DependencyObject;
            if (focused == null) return false;
            if (focused is TextBox || focused is PasswordBox || focused is ComboBox || focused is Slider)
                return false;

            var scrollViewer = FindAncestorScrollViewer(focused);
            if (scrollViewer == null) return false;
            if (scrollViewer.HorizontalScrollMode == ScrollMode.Disabled) return false;
            if (scrollViewer.ScrollableWidth <= 0) return false;

            double delta = scrollViewer.ViewportWidth * 0.85 * (isRB ? 1 : -1);
            double target = Math.Max(0, Math.Min(scrollViewer.ScrollableWidth, scrollViewer.HorizontalOffset + delta));
            if (Math.Abs(target - scrollViewer.HorizontalOffset) < 1) return false;

            Services.P2PDiagnostics.Log($"[input] accelerator: {(isRB ? "RB" : "LB")} page -> offset={target:F0}");
            scrollViewer.ChangeView(target, null, null, false);
            FocusVisibleInScrollViewer(scrollViewer, target, isRB);
            return true;
        }

        private static ScrollViewer FindAncestorScrollViewer(DependencyObject el)
        {
            var current = VisualTreeHelper.GetParent(el);
            while (current != null)
            {
                if (current is ScrollViewer sv) return sv;
                current = VisualTreeHelper.GetParent(current);
            }
            return null;
        }

        private static void FocusVisibleInScrollViewer(ScrollViewer scrollViewer, double targetOffset, bool pagingRight)
        {
            Control best = null;
            double bestPrimary = pagingRight ? double.MaxValue : double.MinValue;
            double rightEdge = targetOffset + scrollViewer.ViewportWidth;

            var stack = new System.Collections.Generic.Stack<DependencyObject>();
            stack.Push(scrollViewer);
            while (stack.Count > 0)
            {
                var node = stack.Pop();
                if (node is Control fe && fe.IsTabStop &&
                    fe.Visibility == Visibility.Visible && fe.IsEnabled &&
                    !(node is ScrollViewer) && !(node is ScrollBar))
                {
                    try
                    {
                        var origin = fe.TransformToVisual(scrollViewer).TransformPoint(new Windows.Foundation.Point(0, 0));
                        double x = origin.X;
                        if (pagingRight)
                        {
                            if (x >= targetOffset - 1 && x < bestPrimary)
                            {
                                best = fe;
                                bestPrimary = x;
                            }
                        }
                        else if (x < rightEdge && x > bestPrimary)
                        {
                            best = fe;
                            bestPrimary = x;
                        }
                    }
                    catch
                    {
                    }
                }
                int count = VisualTreeHelper.GetChildrenCount(node);
                for (int i = 0; i < count; i++)
                    stack.Push(VisualTreeHelper.GetChild(node, i));
            }

            try { if (best != null) best.Focus(FocusState.Keyboard); } catch { }
        }

        private static bool HasOpenPopups()
        {
            try
            {
                return VisualTreeHelper.GetOpenPopups(Window.Current).Count > 0;
            }
            catch
            {
                return false;
            }
        }

        private async void OnAccountChanged(object sender, EventArgs e)
        {
            try
            {
                await Dispatcher.RunAsync(CoreDispatcherPriority.Normal, RefreshSidebarProfile);
            }
            catch
            {
            }
        }

        private void RefreshSidebarProfile()
        {
            var account = NuvioAccountService.Instance;
            var profile = account.ActiveProfile;
            if (account.IsSignedIn && profile != null)
            {
                LabelProfile.Text = profile.DisplayName;
                ProfileAvatarInitial.Text = profile.Initial;
                ProfileAvatarBg.Fill = new SolidColorBrush(ParseAvatarColor(profile.AvatarColorHex));

                if (!string.IsNullOrWhiteSpace(profile.AvatarUrl) &&
                    Uri.TryCreate(profile.AvatarUrl, UriKind.Absolute, out var uri))
                {
                    ProfileAvatarBrush.ImageSource = new BitmapImage(uri);
                    ProfileAvatarImageEllipse.Visibility = Visibility.Visible;
                }
                else
                {
                    ProfileAvatarImageEllipse.Visibility = Visibility.Collapsed;
                }
            }
            else
            {
                LabelProfile.Text = account.IsSignedIn ? "Profiles" : "Sign In";
                ProfileAvatarInitial.Text = account.IsSignedIn ? "P" : "?";
                var accent = Application.Current.Resources["NuvioAccentBrush"] as Brush;
                ProfileAvatarBg.Fill = accent ?? new SolidColorBrush(Color.FromArgb(255, 0x2F, 0x6F, 0xED));
                ProfileAvatarImageEllipse.Visibility = Visibility.Collapsed;
            }
        }

        private static Color ParseAvatarColor(string hex)
        {
            if (!string.IsNullOrWhiteSpace(hex))
            {
                string value = hex.Trim().TrimStart('#');
                try
                {
                    if (value.Length == 6)
                    {
                        return Color.FromArgb(255,
                            Convert.ToByte(value.Substring(0, 2), 16),
                            Convert.ToByte(value.Substring(2, 2), 16),
                            Convert.ToByte(value.Substring(4, 2), 16));
                    }
                    if (value.Length == 3)
                    {
                        return Color.FromArgb(255,
                            Convert.ToByte(new string(value[0], 2), 16),
                            Convert.ToByte(new string(value[1], 2), 16),
                            Convert.ToByte(new string(value[2], 2), 16));
                    }
                }
                catch { }
            }
            return Color.FromArgb(255, 0x2F, 0x6F, 0xED);
        }

        private async void MainShellPage_Loaded(object sender, RoutedEventArgs e)
        {
            if (ContentFrame.Content == null)
            {
                var account = NuvioAccountService.Instance;
                if (account.IsSignedIn
                    && account.Profiles.Count > 1
                    && !account.ProfilePickedThisRun
                    && SettingsService.Instance.Settings.AskProfileAtLaunch)
                {
                    NavigateToProfilePicker();
                }
                else
                {
                    NavigateSection("Home");
                    if (account.IsSignedIn)
                    {
                        try
                        {
                            await account.PullProfilesAsync();
                            await account.PullProfileAddonsAsync();
                            await account.PullAndMergeWatchProgressAsync();
                        }
                        catch
                        {
                            // Best-effort sync at launch; keep cached local addons on failure.
                        }
                    }
                }
            }
        }

        private void OnBackRequested(object sender, BackRequestedEventArgs e)
        {
            Services.P2PDiagnostics.Log(
                $"[input] back requested page={ContentFrame.CurrentSourcePageType?.Name} canGo={ContentFrame.CanGoBack} popups={HasOpenPopups()}");
            if (HasOpenPopups()) return;
            if (HandleBackNavigation())
            {
                e.Handled = true;
                return;
            }
            if (IsStragglerBack())
            {
                Services.P2PDiagnostics.Log("[input] back straggler swallowed (backrequested)");
                e.Handled = true;
                return;
            }
            if (HandleTopLevelBack())
            {
                e.Handled = true;
            }
        }

        // The second firing of the same B press (CoreWindow KeyDown and
        // BackRequested both fire) can arrive >100ms later, while the
        // navigation it triggered is still in flight: page type and
        // CanGoBack no longer describe the pre-press screen, and leaving the
        // event unhandled lets the system close the app. Swallow stragglers
        // for a short window after a successful back navigation.
        private bool IsStragglerBack()
        {
            // Only while the frame still reports a non-top-level page: that
            // is the in-flight-navigation window where CanGoBack is already
            // false but the page type has not updated yet. Once the top-level
            // page is current, B must reach the dialog/go-Home logic.
            var t = ContentFrame.CurrentSourcePageType;
            if (t == typeof(HomePage) || t == typeof(SearchPage) ||
                t == typeof(DiscoverPage) || t == typeof(LibraryPage) ||
                t == typeof(AddonManagerPage) || t == typeof(SettingsPage))
                return false;

            long now = Environment.TickCount;
            bool afterBack = _lastSuccessfulBackTick != 0 &&
                             unchecked(now - _lastSuccessfulBackTick) < 3000;
            bool afterNav = _lastNavigationTick != 0 &&
                            unchecked(now - _lastNavigationTick) < 3000;
            return afterBack || afterNav;
        }

        // At a top-level section with nowhere to go back to: Home asks for
        // exit confirmation; any other top-level section goes to Home.
        private bool HandleTopLevelBack()
        {
            var t = ContentFrame.CurrentSourcePageType;
            if (t == typeof(HomePage))
            {
                _ = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal,
                    () => ShowCloseConfirmationAsync());
                return true;
            }
            if (t == typeof(SearchPage) || t == typeof(DiscoverPage) ||
                t == typeof(LibraryPage) || t == typeof(AddonManagerPage) ||
                t == typeof(SettingsPage))
            {
                _ = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal,
                    () => { try { NavigateSection("Home"); } catch { } });
                return true;
            }
            return false;
        }

        private bool _closeDialogShown;

        private async void ShowCloseConfirmationAsync()
        {
            if (_closeDialogShown) return;
            _closeDialogShown = true;
            try
            {
                var dialog = new ContentDialog
                {
                    Title = "Close Nuvio?",
                    Content = "Are you sure you want to close the app?",
                    PrimaryButtonText = "Close",
                    SecondaryButtonText = "Cancel"
                };
                if (await dialog.ShowAsync() == ContentDialogResult.Primary)
                {
                    Application.Current.Exit();
                }
            }
            catch
            {
            }
            finally
            {
                _closeDialogShown = false;
            }
        }

        private bool HandleBackNavigation()
        {
            // CoreWindow KeyDown and SystemNavigationManager.BackRequested can both fire
            // for a single controller B press; debounce so we navigate only once.
            long now = Environment.TickCount;
            if (unchecked(now - _lastBackHandledTick) < 100)
            {
                return true;
            }
            _lastBackHandledTick = now;

            if (ContentFrame.Content is PlayerPage player && player.HandleBackPressed())
            {
                _lastSuccessfulBackTick = now;
                return true;
            }

            if (ContentFrame.CanGoBack)
            {
                // Workaround: Frame.GoBack() returning to a cached Detail/
                // Streams predecessor intermittently kills the app 2-3s after
                // landing (no exception, no dump). Fresh-navigating to the
                // previous section (like the sidebar does) is reliable.
                var currentType = ContentFrame.CurrentSourcePageType;
                if (currentType == typeof(DetailPage) || currentType == typeof(StreamSelectionPage))
                {
                    Services.P2PDiagnostics.Log(
                        $"[input] back fresh-nav to section={_activeSection} from={currentType?.Name}");
                    string section = _activeSection;
                    _ = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () =>
                    {
                        try { NavigateSection(section); } catch { }
                    });
                    _lastSuccessfulBackTick = now;
                    return true;
                }

                Services.P2PDiagnostics.Log(
                    $"[input] back gonack exec from={ContentFrame.CurrentSourcePageType?.Name}");
                // Defer the actual navigation until this KeyDown has finished
                // routing: navigating synchronously mid-tunnel (CoreWindow
                // handler runs first) corrupts the in-flight input/focus
                // routing on Xbox and kills the process seconds later.
                _ = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () =>
                {
                    try
                    {
                        if (ContentFrame.CanGoBack) ContentFrame.GoBack();
                        Services.P2PDiagnostics.Log("[input] back gonack executed");
                    }
                    catch { }
                });
                _lastSuccessfulBackTick = now;
                Services.P2PDiagnostics.Log("[input] back gonack posted");
                return true;
            }

            return false;
        }

        public void NavigateSection(string section)
        {
            _activeSection = section;
            UpdateNavHighlight();

            Type target = typeof(HomePage);
            switch (section)
            {
                case "Search": target = typeof(SearchPage); break;
                case "Discover": target = typeof(DiscoverPage); break;
                case "Library": target = typeof(LibraryPage); break;
                case "Addons": target = typeof(AddonManagerPage); break;
                case "Settings": target = typeof(SettingsPage); break;
                case "Home":
                default:
                    target = typeof(HomePage);
                    break;
            }

            if (ContentFrame.CurrentSourcePageType != target)
            {
                ContentFrame.Navigate(target);
                ContentFrame.BackStack.Clear();
            }
        }

        public void NavigateToDetail(DetailNavigationArgs args)
        {
            ContentFrame.Navigate(typeof(DetailPage), args);
        }

        public void NavigateToCollections()
        {
            ContentFrame.Navigate(typeof(CollectionsPage));
        }

        public void NavigateToFolder(string collectionId, string folderId)
        {
            var folder = CollectionService.Instance.CachedCollections
                ?.SelectMany(c => c.Folders ?? new System.Collections.Generic.List<NuvioCollectionFolder>())
                .FirstOrDefault(f => string.Equals(f.CollectionId, collectionId, StringComparison.OrdinalIgnoreCase)
                                     && string.Equals(f.Id, folderId, StringComparison.OrdinalIgnoreCase));
            ContentFrame.Navigate(typeof(FolderDetailPage), new FolderDetailNavigationArgs
            {
                CollectionId = collectionId,
                FolderId = folderId,
                FolderTitle = folder?.Title
            });
        }

        public void NavigateToStreams(StreamNavigationArgs args)
        {
            ContentFrame.Navigate(typeof(StreamSelectionPage), args);
        }

        public void NavigateToPlayer(PlayerNavigationArgs args)
        {
            ContentFrame.Navigate(typeof(PlayerPage), args);
        }

        public void NavigateToAccount()
        {
            ContentFrame.Navigate(typeof(AccountPage));
        }

        public void NavigateToProfilePicker()
        {
            ContentFrame.Navigate(typeof(ProfilePickerPage));
        }

        public void GoBack()
        {
            // Deferred: callers include KeyDown handlers (mid-routing) and
            // player-exit paths; navigating during input dispatch is unsafe.
            _ = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () =>
            {
                try
                {
                    if (ContentFrame.CanGoBack) ContentFrame.GoBack();
                }
                catch { }
            });
        }

        private void NavProfile_Click(object sender, RoutedEventArgs e)
        {
            SetSidebarExpanded(false);
            if (NuvioAccountService.Instance.IsSignedIn)
            {
                NavigateToProfilePicker();
            }
            else
            {
                NavigateToAccount();
            }
        }

        private void NavButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is string tag)
            {
                NavigateSection(tag);
                FocusContentArea();
            }
        }

        private void Sidebar_GotFocus(object sender, RoutedEventArgs e)
        {
            SetSidebarExpanded(true);
        }

        private void Sidebar_LostFocus(object sender, RoutedEventArgs e)
        {
            var focused = Windows.UI.Xaml.Input.FocusManager.GetFocusedElement() as DependencyObject;
            if (!IsChildOf(focused, SidebarPanel))
            {
                SetSidebarExpanded(false);
            }
        }

        private void SetSidebarExpanded(bool expanded)
        {
            _sidebarExpanded = expanded;
            ApplySidebarWidth();
            var vis = expanded ? Visibility.Visible : Visibility.Collapsed;
            LabelProfile.Visibility = vis;
            LabelHome.Visibility = vis;
            LabelSearch.Visibility = vis;
            LabelDiscover.Visibility = vis;
            LabelLibrary.Visibility = vis;
            LabelAddons.Visibility = vis;
            LabelSettings.Visibility = vis;
        }

        private void ApplySidebarWidth()
        {
            // UWP Effective Pixels scale 1080p (200%) and 4K (400%) to ~960 epx;
            // scaling proportionally to ActualWidth also handles non-standard viewports cleanly.
            double width = ActualWidth > 0 ? ActualWidth : 960;
            double collapsedWidth = Math.Max(42, Math.Min(64, Math.Round(width * 0.045)));
            double expandedWidth = Math.Max(126, Math.Min(184, Math.Round(width * 0.135)));
            SidebarPanel.Width = _sidebarExpanded ? expandedWidth : collapsedWidth;
        }

        private bool IsNavigableFocus(DependencyObject focusedEl)
        {
            if (focusedEl == null) return false;
            // Anywhere on the shell page counts - including the sidebar nav
            // buttons. Requiring ContentFrame here would yank focus back from
            // the sidebar every time the user navigates onto it.
            if (!IsChildOf(focusedEl, this)) return false;
            // Interactive controls that XY navigation can start from. Anything
            // else (Grid, ScrollViewer, Image, video surface, Page/Frame)
            // means a mouse click stranded focus where gamepad nav can't start.
            return IsNavigableElement(focusedEl) || focusedEl is ScrollBar;
        }

        private static bool IsNavigableElement(DependencyObject el)
        {
            return el is ButtonBase
                || el is ListViewItem
                || el is GridViewItem
                || el is TextBox
                || el is PasswordBox
                || el is ComboBox
                || el is Slider
                || el is ToggleSwitch;
        }

        private static Control FindFirstFocusableControl(DependencyObject root)
        {
            if (root == null) return null;
            if (root is Control c && !(root is ScrollBar) && IsNavigableElement(root)
                && c.IsEnabled && c.Visibility == Visibility.Visible)
            {
                return c;
            }
            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                var found = FindFirstFocusableControl(VisualTreeHelper.GetChild(root, i));
                if (found != null) return found;
            }
            return null;
        }

        private static bool IsChildOf(DependencyObject child, DependencyObject parent)
        {
            while (child != null)
            {
                if (child == parent) return true;
                child = VisualTreeHelper.GetParent(child);
            }
            return false;
        }

        private void ContentFrame_Navigated(object sender, NavigationEventArgs e)
        {
            var previousPageType = _lastNavigatedPageType;
            _lastNavigatedPageType = e.SourcePageType;
            _lastNavigationTick = Environment.TickCount;
            Services.P2PDiagnostics.Log(
                $"[input] navigated to={e.SourcePageType?.Name} mode={e.NavigationMode} canGo={ContentFrame.CanGoBack}");
            Services.P2PDiagnostics.LogMemory($"[nav] navigated {e.SourcePageType?.Name} from={previousPageType?.Name ?? "none"}");

            // Detail -> Home is the reported Knightfall exit: run dual heartbeats so
            // the log shows whether the process dies, the UI thread hangs, or memory
            // crosses the Xbox app budget in the 2-3 s after landing.
            if (e.SourcePageType == typeof(HomePage) && previousPageType == typeof(DetailPage))
            {
                Services.P2PDiagnostics.StartHeartbeat("[nav] detail-home", 8000);
            }

            bool isPlayer = e.SourcePageType == typeof(PlayerPage)
                            || e.SourcePageType == typeof(ProfilePickerPage);
            SidebarPanel.Visibility = isPlayer ? Visibility.Collapsed : Visibility.Visible;

            if (e.SourcePageType == typeof(HomePage)) _activeSection = "Home";
            else if (e.SourcePageType == typeof(SearchPage)) _activeSection = "Search";
            else if (e.SourcePageType == typeof(DiscoverPage)) _activeSection = "Discover";
            else if (e.SourcePageType == typeof(LibraryPage)) _activeSection = "Library";
            else if (e.SourcePageType == typeof(AddonManagerPage)) _activeSection = "Addons";
            else if (e.SourcePageType == typeof(SettingsPage)) _activeSection = "Settings";

            UpdateNavHighlight();
            SetSidebarExpanded(false);
            FocusContentArea();

            if (e.SourcePageType == typeof(HomePage))
            {
                _ = MaybePromptForUpdateAsync();
            }
        }

        private async System.Threading.Tasks.Task MaybePromptForUpdateAsync()
        {
            if (_updatePromptShown || _updateCheckInFlight) return;
            if (DiagFlags.SkipUpdateCheck)
            {
                Services.P2PDiagnostics.Log("[update] skipped by SkipUpdateCheck flag");
                return;
            }

            var settings = Services.SettingsService.Instance.Settings;
            if (settings.LastUpdateCheckUtc != DateTimeOffset.MinValue &&
                DateTimeOffset.UtcNow - settings.LastUpdateCheckUtc < TimeSpan.FromHours(24))
                return;

            _updateCheckInFlight = true;
            Services.P2PDiagnostics.Log("[update] check start");
            try
            {
                var info = await Services.UpdateService.CheckAsync();
                Services.P2PDiagnostics.Log(
                    $"[update] check done available={info?.IsUpdateAvailable} latest={info?.LatestVersionText} current={Services.UpdateService.CurrentVersionText}");

                settings.LastUpdateCheckUtc = DateTimeOffset.UtcNow;
                await Services.SettingsService.Instance.SaveSettingsAsync();

                if (info == null || !info.IsUpdateAvailable) return;
                if (string.Equals(settings.DismissedUpdateVersion, info.LatestVersionText, StringComparison.OrdinalIgnoreCase))
                {
                    Services.P2PDiagnostics.Log("[update] prompt skipped (dismissed version)");
                    return;
                }
                if (ContentFrame.CurrentSourcePageType != typeof(HomePage))
                {
                    Services.P2PDiagnostics.Log($"[update] prompt skipped (current page={ContentFrame.CurrentSourcePageType?.Name})");
                    return;
                }
                if (HasOpenPopups())
                {
                    Services.P2PDiagnostics.Log("[update] prompt skipped (popup open)");
                    return;
                }

                _updatePromptShown = true;
                Services.P2PDiagnostics.Log("[update] showing prompt");
                bool opened = await Services.UpdateService.ShowUpdatePromptAsync(info);
                Services.P2PDiagnostics.Log($"[update] prompt closed opened={opened}");
                if (!opened)
                {
                    settings.DismissedUpdateVersion = info.LatestVersionText;
                    await Services.SettingsService.Instance.SaveSettingsAsync();
                }
            }
            catch (Exception ex)
            {
                Services.P2PDiagnostics.LogException("[update] check/prompt failed", ex);
            }
            finally
            {
                _updateCheckInFlight = false;
            }
        }

        public async void FocusContentArea()
        {
            try
            {
                await Dispatcher.RunAsync(CoreDispatcherPriority.Low, () =>
                {
                    if (ContentFrame.Content == null) return;
                    var focused = Windows.UI.Xaml.Input.FocusManager.GetFocusedElement() as DependencyObject;
                    if (focused != null && IsChildOf(focused, ContentFrame))
                        return;

                    var first = FindFirstFocusableControl(ContentFrame) as Control;
                    if (first == null)
                        first = Windows.UI.Xaml.Input.FocusManager.FindFirstFocusableElement(ContentFrame) as Control;
                    first?.Focus(FocusState.Programmatic);
                });
            }
            catch
            {
            }
        }

        private void UpdateNavHighlight()
        {
            var accentBrush = Application.Current.Resources["NuvioAccentBrush"] as Brush;
            var focusBg = Application.Current.Resources["NuvioFocusBackgroundBrush"] as Brush;
            var transparent = new SolidColorBrush(Colors.Transparent);
            var muted = new SolidColorBrush(Color.FromArgb(255, 0xB3, 0xB3, 0xB3));
            var white = new SolidColorBrush(Colors.White);

            Button[] buttons = { NavHome, NavSearch, NavDiscover, NavLibrary, NavAddons, NavSettings };
            foreach (var btn in buttons)
            {
                bool active = string.Equals(btn.Tag as string, _activeSection, StringComparison.OrdinalIgnoreCase);
                btn.Background = active ? (focusBg ?? transparent) : transparent;
                btn.Foreground = active ? (accentBrush ?? white) : muted;
            }
        }
    }
}

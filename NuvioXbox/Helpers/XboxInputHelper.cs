using Windows.System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;

namespace NuvioXbox.Helpers
{
    public static class XboxInputHelper
    {
        public static bool IsConfirmKey(VirtualKey key)
        {
            return key == VirtualKey.Enter || key == VirtualKey.GamepadA || key == VirtualKey.Space;
        }

        public static bool IsBackKey(VirtualKey key)
        {
            return key == VirtualKey.Escape || key == VirtualKey.GamepadB || key == VirtualKey.GoBack;
        }

        public static void ConfigureXboxSafeWindow()
        {
            var view = Windows.UI.ViewManagement.ApplicationView.GetForCurrentView();
            view.SetDesiredBoundsMode(Windows.UI.ViewManagement.ApplicationViewBoundsMode.UseCoreWindow);
        }

        public static void FocusFirstControl(DependencyObject root)
        {
            if (root is Control ctrl && ctrl.IsTabStop && ctrl.Visibility == Visibility.Visible && ctrl.IsEnabled)
            {
                ctrl.Focus(FocusState.Programmatic);
            }
        }
    }
}

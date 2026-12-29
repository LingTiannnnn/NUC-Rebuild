using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace NUCFix.Ui
{
    internal delegate bool ConfirmPrompt(string title, string body, string confirmText, string cancelText);

    internal static class ConfirmDialog
    {
        public static bool Show(Window owner, string title, string body, string confirmText, string cancelText)
        {
            Window dialog = CreateDialog(owner, title, body, confirmText, cancelText);
            return dialog.ShowDialog() == true;
        }

        internal static Window CreateDialog(Window owner, string title, string body, string confirmText, string cancelText)
        {
            Window dialog = new Window();
            dialog.Title = title;
            if (owner != null) dialog.Owner = owner;
            dialog.WindowStyle = WindowStyle.None;
            dialog.ResizeMode = ResizeMode.NoResize;
            dialog.SizeToContent = SizeToContent.WidthAndHeight;
            dialog.WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen;
            dialog.ShowInTaskbar = false;
            dialog.Background = Theme.White;
            dialog.FontFamily = Theme.UiFont;
            dialog.SnapsToDevicePixels = true;
            AutomationProperties.SetAutomationId(dialog, "ConfirmDialog");
            dialog.FocusVisualStyle = null;
            KeyboardNavigation.SetTabNavigation(dialog, KeyboardNavigationMode.None);

            bool multiLine = !string.IsNullOrEmpty(body) && body.IndexOf('\n') >= 0;

            // Keep outer border square because AllowsTransparency stays false (layered WPF
            // windows break WGC capture); inner containers and buttons use restrained radii.
            Border frame = new Border();
            frame.Width = multiLine ? 480 : 400;
            frame.Background = Theme.White;
            frame.BorderBrush = Theme.Muted;
            frame.BorderThickness = new Thickness(1);
            frame.Padding = new Thickness(22, 18, 22, 16);
            frame.SnapsToDevicePixels = true;

            StackPanel content = new StackPanel();

            TextBlock heading = new TextBlock();
            heading.Text = title;
            heading.FontSize = 15;
            heading.FontWeight = FontWeights.Bold;
            heading.Foreground = Theme.Ink;
            content.Children.Add(heading);

            TextBlock text = new TextBlock();
            text.Text = body ?? "";
            text.FontSize = 12;
            text.Foreground = Theme.Ink;
            text.TextWrapping = TextWrapping.Wrap;
            text.LineHeight = 19;
            text.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;

            ScrollViewer scroll = new ScrollViewer();
            scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            scroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            scroll.MaxHeight = 300;
            scroll.Focusable = false;
            Theme.Chrome(scroll);
            scroll.Content = text;

            Border bodyBox = new Border();
            bodyBox.Background = Theme.SurfaceSubtle;
            bodyBox.BorderBrush = Theme.LineSubtle;
            bodyBox.BorderThickness = new Thickness(1);
            bodyBox.CornerRadius = new CornerRadius(4);
            bodyBox.Padding = new Thickness(12, 10, 12, 10);
            bodyBox.Margin = new Thickness(0, 12, 0, 0);
            bodyBox.SnapsToDevicePixels = true;
            bodyBox.Child = scroll;
            content.Children.Add(bodyBox);

            Border divider = new Border();
            divider.Height = 1;
            divider.Background = Theme.LineSubtle;
            divider.Margin = new Thickness(0, 16, 0, 12);
            content.Children.Add(divider);

            StackPanel buttons = new StackPanel();
            buttons.Orientation = Orientation.Horizontal;
            buttons.HorizontalAlignment = HorizontalAlignment.Right;

            Button cancel = Theme.OutlinedButton(cancelText, delegate { dialog.DialogResult = false; });
            cancel.Margin = new Thickness(0, 0, 10, 0);
            cancel.IsCancel = true;
            AutomationProperties.SetAutomationId(cancel, "CancelDefaults");
            buttons.Children.Add(cancel);

            Button confirm = Theme.PrimaryButton(confirmText, delegate { dialog.DialogResult = true; });
            AutomationProperties.SetAutomationId(confirm, "ConfirmDefaults");
            buttons.Children.Add(confirm);

            content.Children.Add(buttons);
            frame.Child = content;
            dialog.Content = frame;
            dialog.Loaded += delegate { cancel.Focus(); };
            return dialog;
        }
    }
}

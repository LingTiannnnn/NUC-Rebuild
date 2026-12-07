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
            Window dialog = new Window();
            dialog.Title = title;
            dialog.Owner = owner;
            dialog.WindowStyle = WindowStyle.None;
            dialog.ResizeMode = ResizeMode.NoResize;
            dialog.SizeToContent = SizeToContent.WidthAndHeight;
            dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            dialog.ShowInTaskbar = false;
            dialog.Background = Theme.Paper;
            dialog.FontFamily = Theme.UiFont;
            AutomationProperties.SetAutomationId(dialog, "ConfirmDialog");
            dialog.FocusVisualStyle = null;
            KeyboardNavigation.SetTabNavigation(dialog, KeyboardNavigationMode.None);

            Border frame = new Border();
            frame.Width = 380;
            frame.Background = Theme.Paper;
            frame.BorderBrush = Theme.Line;
            frame.BorderThickness = new Thickness(1);
            frame.Padding = new Thickness(22, 18, 22, 16);

            StackPanel content = new StackPanel();

            TextBlock heading = new TextBlock();
            heading.Text = title;
            heading.FontSize = 15;
            heading.FontWeight = FontWeights.Bold;
            heading.Foreground = Theme.Ink;
            content.Children.Add(heading);

            TextBlock text = new TextBlock();
            text.Text = body;
            text.FontSize = 12;
            text.Foreground = Theme.Muted;
            text.TextWrapping = TextWrapping.Wrap;
            text.Margin = new Thickness(0, 12, 0, 0);
            content.Children.Add(text);

            StackPanel buttons = new StackPanel();
            buttons.Orientation = Orientation.Horizontal;
            buttons.HorizontalAlignment = HorizontalAlignment.Right;
            buttons.Margin = new Thickness(0, 20, 0, 0);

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

            return dialog.ShowDialog() == true;
        }
    }
}

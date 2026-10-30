using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace NUCFix.Ui
{
    internal static class Theme
    {
        public static readonly SolidColorBrush Ink = Brush(0x22, 0x26, 0x2E);
        public static readonly SolidColorBrush Muted = Brush(0x6B, 0x72, 0x80);
        public static readonly SolidColorBrush Line = Brush(0xE2, 0xE5, 0xEA);
        public static readonly SolidColorBrush Paper = Brush(0xF5, 0xF6, 0xF8);
        public static readonly SolidColorBrush Green = Brush(0x2E, 0x7D, 0x32);
        public static readonly SolidColorBrush Amber = Brush(0xB2, 0x6A, 0x00);
        public static readonly SolidColorBrush Red = Brush(0xC6, 0x28, 0x28);
        public static readonly SolidColorBrush HeaderMuted = Brush(0xAA, 0xB2, 0xC0);
        public static readonly SolidColorBrush BarFill = Brush(0xE9, 0xEA, 0xEC);
        public static readonly SolidColorBrush BarHover = Brush(0xDF, 0xE1, 0xE5);
        public static readonly SolidColorBrush BarPressed = Brush(0xD5, 0xD8, 0xDD);
        public static readonly SolidColorBrush TileHover = Brush(0xFB, 0xFC, 0xFD);
        public static readonly SolidColorBrush TilePressed = Brush(0xF1, 0xF3, 0xF6);
        public static readonly SolidColorBrush PrimaryHover = Brush(0x3A, 0x40, 0x4A);
        public static readonly SolidColorBrush PrimaryPressed = Brush(0x16, 0x19, 0x1F);
        public static readonly SolidColorBrush White = Brushes.White;

        public static readonly FontFamily UiFont = new FontFamily("Microsoft YaHei UI");
        public static readonly FontFamily MonoFont = new FontFamily("Consolas");

        public static SolidColorBrush Brush(byte red, byte green, byte blue)
        {
            return new SolidColorBrush(Color.FromRgb(red, green, blue));
        }

        public static SolidColorBrush LevelBrush(StatusLevel level)
        {
            return level == StatusLevel.Ok ? Green : level == StatusLevel.Wait ? Amber : Red;
        }

        public static Button BarButton(object content, RoutedEventHandler onClick)
        {
            Button button = BaseButton(content, BarFill, Brushes.Transparent, Ink);
            button.BorderThickness = new Thickness(1);
            button.Padding = new Thickness(8, 0, 8, 0);
            button.HorizontalContentAlignment = HorizontalAlignment.Center;
            button.Template = FlatTemplate(BarHover, BarPressed);
            if (onClick != null) button.Click += onClick;
            return button;
        }

        public static Button OutlinedButton(string text, RoutedEventHandler onClick)
        {
            Button button = BaseButton(text, White, Line, Ink);
            button.BorderThickness = new Thickness(1);
            button.Padding = new Thickness(14, 5, 14, 5);
            button.MinWidth = 76;
            button.MinHeight = 32;
            button.HorizontalContentAlignment = HorizontalAlignment.Center;
            button.Template = FlatTemplate(BarHover, BarPressed);
            if (onClick != null) button.Click += onClick;
            return button;
        }

        public static Button PrimaryButton(string text, RoutedEventHandler onClick)
        {
            Button button = BaseButton(text, Ink, Ink, White);
            button.BorderThickness = new Thickness(1);
            button.Padding = new Thickness(14, 5, 14, 5);
            button.MinWidth = 88;
            button.MinHeight = 32;
            button.HorizontalContentAlignment = HorizontalAlignment.Center;
            button.Template = FlatTemplate(PrimaryHover, PrimaryPressed);
            if (onClick != null) button.Click += onClick;
            return button;
        }

        public static Button CardButton(UIElement content, RoutedEventHandler onClick)
        {
            Button button = BaseButton(content, White, Line, Ink);
            button.BorderThickness = new Thickness(1);
            button.Padding = new Thickness(16);
            button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            button.VerticalContentAlignment = VerticalAlignment.Stretch;
            button.Template = FlatTemplate(TileHover, TilePressed);
            if (onClick != null) button.Click += onClick;
            return button;
        }

        public static Border Card(UIElement child)
        {
            Border border = new Border();
            border.Background = White;
            border.BorderBrush = Line;
            border.BorderThickness = new Thickness(1);
            border.Padding = new Thickness(14, 10, 14, 10);
            border.Child = child;
            return border;
        }

        public static Border Badge(string text, SolidColorBrush foreground, SolidColorBrush borderBrush)
        {
            Border badge = new Border();
            badge.Background = Paper;
            badge.BorderBrush = borderBrush;
            badge.BorderThickness = new Thickness(1);
            badge.Padding = new Thickness(6, 2, 6, 2);
            badge.VerticalAlignment = VerticalAlignment.Center;

            TextBlock label = new TextBlock();
            label.Text = text;
            label.FontSize = 10;
            label.Foreground = foreground;
            badge.Child = label;
            return badge;
        }

        private static Button BaseButton(object content, SolidColorBrush background, SolidColorBrush border, SolidColorBrush foreground)
        {
            Button button = new Button();
            button.Content = content;
            button.Background = background;
            button.BorderBrush = border;
            button.Foreground = foreground;
            button.FontFamily = UiFont;
            button.FontSize = 12;
            button.MinHeight = 40;
            button.Cursor = Cursors.Hand;
            button.FocusVisualStyle = null;
            button.SnapsToDevicePixels = true;
            button.VerticalContentAlignment = VerticalAlignment.Center;
            return button;
        }

        // Flat template built in code so the UI stays XAML-free; every state keeps square corners.
        private static ControlTemplate FlatTemplate(SolidColorBrush hover, SolidColorBrush pressed)
        {
            ControlTemplate template = new ControlTemplate(typeof(Button));

            FrameworkElementFactory chrome = new FrameworkElementFactory(typeof(Border));
            chrome.Name = "Chrome";
            chrome.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
            chrome.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
            chrome.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Control.BorderThicknessProperty));
            chrome.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
            chrome.SetValue(UIElement.SnapsToDevicePixelsProperty, true);

            FrameworkElementFactory presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetValue(ContentPresenter.ContentProperty, new TemplateBindingExtension(ContentControl.ContentProperty));
            presenter.SetValue(ContentPresenter.ContentTemplateProperty, new TemplateBindingExtension(ContentControl.ContentTemplateProperty));
            presenter.SetValue(ContentPresenter.HorizontalAlignmentProperty, new TemplateBindingExtension(Control.HorizontalContentAlignmentProperty));
            presenter.SetValue(ContentPresenter.VerticalAlignmentProperty, new TemplateBindingExtension(Control.VerticalContentAlignmentProperty));
            presenter.SetValue(UIElement.SnapsToDevicePixelsProperty, true);

            chrome.AppendChild(presenter);
            template.VisualTree = chrome;

            Trigger hoverTrigger = new Trigger();
            hoverTrigger.Property = UIElement.IsMouseOverProperty;
            hoverTrigger.Value = true;
            hoverTrigger.Setters.Add(new Setter(Border.BackgroundProperty, hover, "Chrome"));
            template.Triggers.Add(hoverTrigger);

            Trigger pressedTrigger = new Trigger();
            pressedTrigger.Property = ButtonBase.IsPressedProperty;
            pressedTrigger.Value = true;
            pressedTrigger.Setters.Add(new Setter(Border.BackgroundProperty, pressed, "Chrome"));
            template.Triggers.Add(pressedTrigger);

            Trigger focusTrigger = new Trigger();
            focusTrigger.Property = UIElement.IsKeyboardFocusedProperty;
            focusTrigger.Value = true;
            focusTrigger.Setters.Add(new Setter(Border.BorderBrushProperty, Ink, "Chrome"));
            template.Triggers.Add(focusTrigger);

            Trigger disabledTrigger = new Trigger();
            disabledTrigger.Property = UIElement.IsEnabledProperty;
            disabledTrigger.Value = false;
            disabledTrigger.Setters.Add(new Setter(UIElement.OpacityProperty, 0.45, "Chrome"));
            template.Triggers.Add(disabledTrigger);

            return template;
        }
    }
}

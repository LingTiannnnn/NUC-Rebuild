using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shapes;

namespace NUCFix.Setup
{
    internal static class SetupTheme
    {
        public static readonly SolidColorBrush Ink = Brush(0x22, 0x26, 0x2E);
        public static readonly SolidColorBrush Muted = Brush(0x6B, 0x72, 0x80);
        public static readonly SolidColorBrush Line = Brush(0xE2, 0xE5, 0xEA);
        public static readonly SolidColorBrush LineSubtle = Brush(0xEC, 0xEF, 0xF3);
        public static readonly SolidColorBrush Paper = Brush(0xF5, 0xF6, 0xF8);
        public static readonly SolidColorBrush CardBg = Brush(0xFF, 0xFF, 0xFF);
        public static readonly SolidColorBrush SurfaceSubtle = Brush(0xF8, 0xF9, 0xFB);
        public static readonly SolidColorBrush Header = Brush(0x22, 0x26, 0x2E);
        public static readonly SolidColorBrush HeaderInk = Brush(0xFF, 0xFF, 0xFF);
        public static readonly SolidColorBrush HeaderMuted = Brush(0xAA, 0xB2, 0xC0);
        public static readonly SolidColorBrush Accent = Brush(0x22, 0x26, 0x2E);
        public static readonly SolidColorBrush AccentInk = Brush(0xFF, 0xFF, 0xFF);
        public static readonly SolidColorBrush PrimaryHover = Brush(0x3A, 0x40, 0x4A);
        public static readonly SolidColorBrush PrimaryPressed = Brush(0x16, 0x19, 0x1F);
        public static readonly SolidColorBrush BarFill = Brush(0xE9, 0xEA, 0xEC);
        public static readonly SolidColorBrush BarHover = Brush(0xDF, 0xE2, 0xE7);
        public static readonly SolidColorBrush BarPressed = Brush(0xD2, 0xD6, 0xDC);
        public static readonly SolidColorBrush Green = Brush(0x2E, 0x7D, 0x32);
        public static readonly SolidColorBrush Amber = Brush(0xB2, 0x6A, 0x00);
        public static readonly SolidColorBrush Red = Brush(0xC6, 0x28, 0x28);
        public static readonly SolidColorBrush RedHover = Brush(0xA6, 0x1E, 0x1E);
        public static readonly SolidColorBrush RedPressed = Brush(0x88, 0x16, 0x16);
        public static readonly SolidColorBrush DangerInk = Brush(0xFF, 0xFF, 0xFF);
        public static readonly SolidColorBrush AmberBg = Brush(0xFF, 0xF8, 0xE6);
        public static readonly SolidColorBrush AmberLine = Brush(0xE6, 0xC2, 0x6E);
        public static readonly SolidColorBrush RedBg = Brush(0xFD, 0xF0, 0xF0);
        public static readonly SolidColorBrush GreenBg = Brush(0xEE, 0xF6, 0xEE);

        public static readonly FontFamily UiFont = new FontFamily("Microsoft YaHei UI");
        public static readonly FontFamily MonoFont = new FontFamily("Consolas");

        public static readonly DependencyProperty HoverBrushProperty =
            DependencyProperty.RegisterAttached("HoverBrush", typeof(SolidColorBrush), typeof(SetupTheme), new PropertyMetadata(null));
        public static readonly DependencyProperty PressedBrushProperty =
            DependencyProperty.RegisterAttached("PressedBrush", typeof(SolidColorBrush), typeof(SetupTheme), new PropertyMetadata(null));
        public static readonly DependencyProperty FocusBrushProperty =
            DependencyProperty.RegisterAttached("FocusBrush", typeof(SolidColorBrush), typeof(SetupTheme), new PropertyMetadata(null));

        public static bool IsDark { get; private set; }

        private sealed class Entry
        {
            public SolidColorBrush Brush;
            public Color Light;
            public Color Dark;
        }

        private static readonly Entry[] Palette;
        private static ControlTemplate _flatButtonTemplate;
        private static ControlTemplate _checkBoxTemplate;

        static SetupTheme()
        {
            Palette = new Entry[]
            {
                MakeEntry(Paper, 0x15, 0x1A, 0x21),
                MakeEntry(CardBg, 0x20, 0x2B, 0x38),
                MakeEntry(SurfaceSubtle, 0x1B, 0x24, 0x30),
                MakeEntry(Ink, 0xE6, 0xEA, 0xF2),
                MakeEntry(Muted, 0xA3, 0xAD, 0xBE),
                MakeEntry(Line, 0x35, 0x42, 0x5A),
                MakeEntry(LineSubtle, 0x2A, 0x36, 0x48),
                MakeEntry(Header, 0x10, 0x16, 0x1E),
                MakeEntry(HeaderInk, 0xF2, 0xF5, 0xFA),
                MakeEntry(HeaderMuted, 0xAA, 0xB2, 0xC0),
                MakeEntry(BarFill, 0x2A, 0x36, 0x46),
                MakeEntry(BarHover, 0x33, 0x41, 0x54),
                MakeEntry(BarPressed, 0x3D, 0x4C, 0x61),
                MakeEntry(PrimaryHover, 0xCB, 0xD5, 0xE4),
                MakeEntry(PrimaryPressed, 0xFF, 0xFF, 0xFF),
                MakeEntry(Green, 0x57, 0xC4, 0x6A),
                MakeEntry(Amber, 0xF8, 0xA7, 0x38),
                MakeEntry(Red, 0xFF, 0x7A, 0x70),
                MakeEntry(RedHover, 0xFF, 0x94, 0x8C),
                MakeEntry(RedPressed, 0xE0, 0x5A, 0x50),
                MakeEntry(DangerInk, 0x18, 0x1C, 0x22),
                MakeEntry(AmberBg, 0x2F, 0x26, 0x16),
                MakeEntry(AmberLine, 0x6B, 0x52, 0x20),
                MakeEntry(RedBg, 0x33, 0x1E, 0x1E),
                MakeEntry(GreenBg, 0x1A, 0x2E, 0x1E)
            };
        }

        private static Entry MakeEntry(SolidColorBrush brush, byte r, byte g, byte b)
        {
            Entry e = new Entry();
            e.Brush = brush;
            e.Light = brush.Color;
            e.Dark = Color.FromRgb(r, g, b);
            return e;
        }

        public static void ApplyFromPrefs()
        {
            ThemeMode mode = ThemePrefs.ReadUiThemeMode();
            bool followAccent = ThemePrefs.ReadUiFollowAccent();
            bool dark = ThemePrefs.ResolveUiDark(mode, ThemePrefs.SystemAppsUseLight());
            RgbColor rawAccent = followAccent ? ThemePrefs.ReadWindowsAccentColor() : default(RgbColor);
            Apply(dark, followAccent, rawAccent);
        }

        public static void Apply(bool dark, bool followAccent, RgbColor rawAccent)
        {
            for (int i = 0; i < Palette.Length; i++)
                Palette[i].Brush.Color = dark ? Palette[i].Dark : Palette[i].Light;

            if (!followAccent)
            {
                Accent.Color = Ink.Color;
                AccentInk.Color = CardBg.Color;
            }
            else
            {
                if (dark)
                {
                    DarkSurfaceSet surfaces = ThemePrefs.DeriveDarkSurfaces(rawAccent);
                    Paper.Color = ToMediaColor(surfaces.Paper);
                    CardBg.Color = ToMediaColor(surfaces.Card);
                    SurfaceSubtle.Color = ToMediaColor(surfaces.SurfaceSubtle);
                    Line.Color = ToMediaColor(surfaces.Line);
                    LineSubtle.Color = ToMediaColor(surfaces.LineSubtle);
                    BarFill.Color = ToMediaColor(surfaces.BarFill);
                    BarHover.Color = ToMediaColor(surfaces.BarHover);
                    BarPressed.Color = ToMediaColor(surfaces.BarPressed);
                }

                AccentSet accent = ThemePrefs.DeriveAccentSet(rawAccent, dark, ToRgb(CardBg.Color));
                Accent.Color = ToMediaColor(accent.Accent);
                AccentInk.Color = ToMediaColor(accent.AccentInk);
                PrimaryHover.Color = ToMediaColor(accent.Hover);
                PrimaryPressed.Color = ToMediaColor(accent.Pressed);
                Header.Color = ToMediaColor(accent.Header);
                HeaderInk.Color = ToMediaColor(accent.HeaderInk);
                HeaderMuted.Color = ToMediaColor(accent.HeaderMuted);
            }

            IsDark = dark;
        }

        public static Border Card(UIElement child)
        {
            Border border = new Border();
            border.Background = CardBg;
            border.BorderBrush = Line;
            border.BorderThickness = new Thickness(1);
            border.Padding = new Thickness(14, 12, 14, 12);
            border.SnapsToDevicePixels = true;
            border.Child = child;
            return border;
        }

        public static Button PrimaryButton(string text, RoutedEventHandler onClick)
        {
            Button button = BaseButton(text, Accent, Accent, AccentInk);
            ApplyState(button, PrimaryHover, PrimaryPressed);
            button.Template = FlatButtonTemplate();
            if (onClick != null) button.Click += onClick;
            return button;
        }

        public static Button OutlinedButton(string text, RoutedEventHandler onClick)
        {
            Button button = BaseButton(text, CardBg, Line, Ink);
            ApplyState(button, BarHover, BarPressed);
            button.Template = FlatButtonTemplate();
            if (onClick != null) button.Click += onClick;
            return button;
        }

        public static Button DangerOutlinedButton(string text, RoutedEventHandler onClick)
        {
            Button button = BaseButton(text, CardBg, Red, Red);
            ApplyState(button, BarHover, BarPressed);
            button.Template = FlatButtonTemplate();
            if (onClick != null) button.Click += onClick;
            return button;
        }

        public static Button DangerPrimaryButton(string text, RoutedEventHandler onClick)
        {
            Button button = BaseButton(text, Red, Red, DangerInk);
            ApplyState(button, RedHover, RedPressed);
            button.Template = FlatButtonTemplate();
            if (onClick != null) button.Click += onClick;
            return button;
        }

        public static CheckBox FlatCheckBox(string text, bool isChecked)
        {
            CheckBox box = new CheckBox();
            box.Content = text;
            box.IsChecked = isChecked;
            box.FontFamily = UiFont;
            box.FontSize = 12.5;
            box.Foreground = Ink;
            box.Background = CardBg;
            box.BorderBrush = Line;
            box.BorderThickness = new Thickness(1);
            box.Cursor = Cursors.Hand;
            box.FocusVisualStyle = null;
            box.VerticalContentAlignment = VerticalAlignment.Center;
            box.Template = CheckBoxTemplate();
            return box;
        }

        public static UIElement CreateLogoMark(double size)
        {
            Canvas canvas = new Canvas();
            canvas.Width = 256;
            canvas.Height = 256;

            Rectangle outer = new Rectangle();
            outer.Width = 192;
            outer.Height = 192;
            outer.RadiusX = 48;
            outer.RadiusY = 48;
            outer.Fill = HeaderInk;
            Canvas.SetLeft(outer, 32);
            Canvas.SetTop(outer, 32);
            canvas.Children.Add(outer);

            Rectangle track = new Rectangle();
            track.Width = 144;
            track.Height = 32;
            track.RadiusX = 16;
            track.RadiusY = 16;
            track.Fill = Header;
            Canvas.SetLeft(track, 56);
            Canvas.SetTop(track, 112);
            canvas.Children.Add(track);

            Ellipse knob = new Ellipse();
            knob.Width = 56;
            knob.Height = 56;
            knob.Fill = Header;
            Canvas.SetLeft(knob, 124);
            Canvas.SetTop(knob, 100);
            canvas.Children.Add(knob);

            Viewbox viewbox = new Viewbox();
            viewbox.Width = size;
            viewbox.Height = size;
            viewbox.Child = canvas;
            viewbox.VerticalAlignment = VerticalAlignment.Center;
            return viewbox;
        }

        private static Button BaseButton(string text, SolidColorBrush background, SolidColorBrush border, SolidColorBrush foreground)
        {
            Button button = new Button();
            button.Content = text;
            button.Background = background;
            button.BorderBrush = border;
            button.Foreground = foreground;
            button.FontFamily = UiFont;
            button.FontSize = 12.5;
            button.MinWidth = 88;
            button.MinHeight = 32;
            button.Padding = new Thickness(14, 5, 14, 5);
            button.BorderThickness = new Thickness(1);
            button.Cursor = Cursors.Hand;
            button.FocusVisualStyle = null;
            button.SnapsToDevicePixels = true;
            button.HorizontalContentAlignment = HorizontalAlignment.Center;
            button.VerticalContentAlignment = VerticalAlignment.Center;
            return button;
        }

        private static void ApplyState(Button button, SolidColorBrush hover, SolidColorBrush pressed)
        {
            button.SetValue(HoverBrushProperty, hover);
            button.SetValue(PressedBrushProperty, pressed);
            button.SetValue(FocusBrushProperty, Accent);
        }

        private static ControlTemplate FlatButtonTemplate()
        {
            if (_flatButtonTemplate != null) return _flatButtonTemplate;

            ControlTemplate template = new ControlTemplate(typeof(Button));
            FrameworkElementFactory root = new FrameworkElementFactory(typeof(Grid));
            root.Name = "Root";

            FrameworkElementFactory bg = new FrameworkElementFactory(typeof(Border));
            bg.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
            bg.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
            bg.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Control.BorderThicknessProperty));
            bg.SetValue(UIElement.SnapsToDevicePixelsProperty, true);

            FrameworkElementFactory hoverTint = new FrameworkElementFactory(typeof(Border));
            hoverTint.Name = "HoverTint";
            hoverTint.SetBinding(Border.BackgroundProperty, StateBinding(HoverBrushProperty));
            hoverTint.SetValue(FrameworkElement.MarginProperty, new TemplateBindingExtension(Control.BorderThicknessProperty));
            hoverTint.SetValue(UIElement.OpacityProperty, 0.0);
            hoverTint.SetValue(UIElement.IsHitTestVisibleProperty, false);

            FrameworkElementFactory pressTint = new FrameworkElementFactory(typeof(Border));
            pressTint.Name = "PressTint";
            pressTint.SetBinding(Border.BackgroundProperty, StateBinding(PressedBrushProperty));
            pressTint.SetValue(FrameworkElement.MarginProperty, new TemplateBindingExtension(Control.BorderThicknessProperty));
            pressTint.SetValue(UIElement.OpacityProperty, 0.0);
            pressTint.SetValue(UIElement.IsHitTestVisibleProperty, false);

            FrameworkElementFactory focusRing = new FrameworkElementFactory(typeof(Border));
            focusRing.Name = "FocusRing";
            focusRing.SetBinding(Border.BorderBrushProperty, StateBinding(FocusBrushProperty));
            focusRing.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Control.BorderThicknessProperty));
            focusRing.SetValue(UIElement.OpacityProperty, 0.0);
            focusRing.SetValue(UIElement.IsHitTestVisibleProperty, false);

            FrameworkElementFactory host = new FrameworkElementFactory(typeof(Border));
            host.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            host.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));

            FrameworkElementFactory presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetValue(ContentPresenter.ContentProperty, new TemplateBindingExtension(ContentControl.ContentProperty));
            presenter.SetValue(ContentPresenter.HorizontalAlignmentProperty, new TemplateBindingExtension(Control.HorizontalContentAlignmentProperty));
            presenter.SetValue(ContentPresenter.VerticalAlignmentProperty, new TemplateBindingExtension(Control.VerticalContentAlignmentProperty));
            presenter.SetValue(UIElement.SnapsToDevicePixelsProperty, true);

            host.AppendChild(presenter);
            root.AppendChild(bg);
            root.AppendChild(hoverTint);
            root.AppendChild(pressTint);
            root.AppendChild(focusRing);
            root.AppendChild(host);
            template.VisualTree = root;

            Trigger hoverTrigger = new Trigger();
            hoverTrigger.Property = UIElement.IsMouseOverProperty;
            hoverTrigger.Value = true;
            hoverTrigger.Setters.Add(new Setter(UIElement.OpacityProperty, 1.0, "HoverTint"));
            template.Triggers.Add(hoverTrigger);

            Trigger pressedTrigger = new Trigger();
            pressedTrigger.Property = ButtonBase.IsPressedProperty;
            pressedTrigger.Value = true;
            pressedTrigger.Setters.Add(new Setter(UIElement.OpacityProperty, 1.0, "PressTint"));
            template.Triggers.Add(pressedTrigger);

            Trigger focusTrigger = new Trigger();
            focusTrigger.Property = UIElement.IsKeyboardFocusedProperty;
            focusTrigger.Value = true;
            focusTrigger.Setters.Add(new Setter(UIElement.OpacityProperty, 1.0, "FocusRing"));
            template.Triggers.Add(focusTrigger);

            Trigger disabledTrigger = new Trigger();
            disabledTrigger.Property = UIElement.IsEnabledProperty;
            disabledTrigger.Value = false;
            disabledTrigger.Setters.Add(new Setter(UIElement.OpacityProperty, 0.45, "Root"));
            template.Triggers.Add(disabledTrigger);

            _flatButtonTemplate = template;
            return template;
        }

        private static ControlTemplate CheckBoxTemplate()
        {
            if (_checkBoxTemplate != null) return _checkBoxTemplate;
            const string markup =
                "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' " +
                "xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='{x:Type CheckBox}'>" +
                "<StackPanel x:Name='Root' Orientation='Horizontal' Background='Transparent' SnapsToDevicePixels='True'>" +
                "<Grid Width='16' Height='16' VerticalAlignment='Center'>" +
                "<Border Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='{TemplateBinding BorderThickness}'/>" +
                "<Border x:Name='Fill' Background='{TemplateBinding Foreground}' Opacity='0'/>" +
                "<Path x:Name='Mark' Data='M 3,8 L 6.5,11.5 L 13,4.5' Stroke='{TemplateBinding Background}' StrokeThickness='2' Opacity='0'/>" +
                "</Grid>" +
                "<ContentPresenter Margin='8,0,0,0' VerticalAlignment='Center' RecognizesAccessKey='True'/>" +
                "</StackPanel>" +
                "<ControlTemplate.Triggers>" +
                "<Trigger Property='IsChecked' Value='True'>" +
                "<Setter TargetName='Fill' Property='Opacity' Value='1'/>" +
                "<Setter TargetName='Mark' Property='Opacity' Value='1'/>" +
                "</Trigger>" +
                "<Trigger Property='IsEnabled' Value='False'>" +
                "<Setter TargetName='Root' Property='Opacity' Value='0.45'/>" +
                "</Trigger>" +
                "</ControlTemplate.Triggers>" +
                "</ControlTemplate>";
            _checkBoxTemplate = XamlReader.Parse(markup) as ControlTemplate;
            return _checkBoxTemplate;
        }

        private static Binding StateBinding(DependencyProperty property)
        {
            return new Binding
            {
                Path = new PropertyPath(property),
                RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent)
            };
        }

        private static SolidColorBrush Brush(byte r, byte g, byte b)
        {
            return new SolidColorBrush(Color.FromRgb(r, g, b));
        }

        private static Color ToMediaColor(RgbColor c)
        {
            return Color.FromRgb(c.R, c.G, c.B);
        }

        private static RgbColor ToRgb(Color c)
        {
            return new RgbColor(c.R, c.G, c.B);
        }
    }
}

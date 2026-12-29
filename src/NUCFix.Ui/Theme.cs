using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;

namespace NUCFix.Ui
{
    internal static partial class Theme
    {
        public static readonly SolidColorBrush Ink = Brush(0x22, 0x26, 0x2E);
        public static readonly SolidColorBrush Muted = Brush(0x6B, 0x72, 0x80);
        public static readonly SolidColorBrush Line = Brush(0xE2, 0xE5, 0xEA);
        public static readonly SolidColorBrush LineSubtle = Brush(0xEC, 0xEF, 0xF3);
        public static readonly SolidColorBrush Paper = Brush(0xF5, 0xF6, 0xF8);
        public static readonly SolidColorBrush SurfaceSubtle = Brush(0xF8, 0xF9, 0xFB);
        public static readonly SolidColorBrush Green = Brush(0x2E, 0x7D, 0x32);
        public static readonly SolidColorBrush Amber = Brush(0xB2, 0x6A, 0x00);
        public static readonly SolidColorBrush Red = Brush(0xC6, 0x28, 0x28);
        // Connection-timeout indicator shares the OSD "off" red in both modes.
        public static readonly SolidColorBrush Alert = Brush(0xE7, 0x48, 0x56);
        public static readonly SolidColorBrush HeaderMuted = Brush(0xAA, 0xB2, 0xC0);
        public static readonly SolidColorBrush BarFill = Brush(0xE9, 0xEA, 0xEC);
        public static readonly SolidColorBrush BarHover = Brush(0xDF, 0xE2, 0xE7);
        public static readonly SolidColorBrush BarPressed = Brush(0xD2, 0xD6, 0xDC);
        public static readonly SolidColorBrush TileHover = Brush(0xF2, 0xF4, 0xF7);
        public static readonly SolidColorBrush TilePressed = Brush(0xE6, 0xE9, 0xEE);
        public static readonly SolidColorBrush PrimaryHover = Brush(0x3A, 0x40, 0x4A);
        public static readonly SolidColorBrush PrimaryPressed = Brush(0x16, 0x19, 0x1F);
        // Header/HeaderInk are separate instances from Ink/White so the header can stay dark
        // while body text inverts.
        public static readonly SolidColorBrush Header = Brush(0x22, 0x26, 0x2E);
        public static readonly SolidColorBrush HeaderInk = Brush(0xFF, 0xFF, 0xFF);
        public static readonly SolidColorBrush White = Brush(0xFF, 0xFF, 0xFF);
        // Tile icons are knocked-out tiles: the glyph shows the card behind them.
        public static readonly SolidColorBrush IconMark = Brush(0x00, 0x00, 0x00);
        // Accent brushes mirror Ink/White when accent following is off, or hold contrast-safe
        // Windows accent colors when enabled. Header status badge fills are transparent when off.
        public static readonly SolidColorBrush Accent = Brush(0x22, 0x26, 0x2E);
        public static readonly SolidColorBrush AccentInk = Brush(0xFF, 0xFF, 0xFF);
        public static readonly SolidColorBrush StatusBadgeFill = AlphaBrush(0, 0, 0, 0);
        public static readonly SolidColorBrush StatusBadgeBorder = AlphaBrush(0, 0, 0, 0);

        public static readonly FontFamily UiFont = new FontFamily("Microsoft YaHei UI");
        public static readonly FontFamily MonoFont = new FontFamily("Consolas");

        // Trigger setters freeze whatever Freezable they resolve when the trigger fires, so state
        // colors must never sit in a Setter. They live in attached properties written as local
        // values on the button; the template reads them through bindings and triggers only move
        // opacity, which keeps every shared brush mutable for Apply.
        public static readonly DependencyProperty HoverBrushProperty =
            DependencyProperty.RegisterAttached("HoverBrush", typeof(SolidColorBrush), typeof(Theme), new PropertyMetadata(null));
        public static readonly DependencyProperty PressedBrushProperty =
            DependencyProperty.RegisterAttached("PressedBrush", typeof(SolidColorBrush), typeof(Theme), new PropertyMetadata(null));
        public static readonly DependencyProperty FocusBrushProperty =
            DependencyProperty.RegisterAttached("FocusBrush", typeof(SolidColorBrush), typeof(Theme), new PropertyMetadata(null));

        private sealed class Entry
        {
            public SolidColorBrush Brush;
            public Color Light;
            public Color Dark;
        }

        private static readonly Entry[] Palette;

        private static bool _hasApplied;
        private static bool _lastDark;
        private static bool _lastFollowAccent;
        private static RgbColor _lastRawAccent;

        public static bool IsDark { get; private set; }
        public static bool FollowAccent { get; private set; }
        public static ThemeMode CurrentMode { get; private set; }

        public static event Action Changed;

        static Theme()
        {
            Palette = new Entry[]
            {
                MakeEntry(Paper, 0x15, 0x1A, 0x21),
                MakeEntry(White, 0x20, 0x2B, 0x38),
                MakeEntry(SurfaceSubtle, 0x1B, 0x24, 0x30),
                MakeEntry(Ink, 0xE6, 0xEA, 0xF2),
                MakeEntry(Muted, 0xA3, 0xAD, 0xBE),
                MakeEntry(Line, 0x35, 0x42, 0x5A),
                MakeEntry(LineSubtle, 0x2A, 0x36, 0x48),
                MakeEntry(Green, 0x57, 0xC4, 0x6A),
                MakeEntry(Amber, 0xF8, 0xA7, 0x38),
                MakeEntry(Red, 0xFF, 0x7A, 0x70),
                MakeEntry(Alert, 0xE7, 0x48, 0x56),
                MakeEntry(HeaderMuted, 0xAA, 0xB2, 0xC0),
                MakeEntry(BarFill, 0x2A, 0x36, 0x46),
                MakeEntry(BarHover, 0x33, 0x41, 0x54),
                MakeEntry(BarPressed, 0x3D, 0x4C, 0x61),
                MakeEntry(TileHover, 0x27, 0x33, 0x43),
                MakeEntry(TilePressed, 0x2F, 0x3D, 0x50),
                MakeEntry(PrimaryHover, 0xCB, 0xD5, 0xE4),
                MakeEntry(PrimaryPressed, 0xFF, 0xFF, 0xFF),
                MakeEntry(Header, 0x10, 0x16, 0x1E),
                MakeEntry(HeaderInk, 0xF2, 0xF5, 0xFA),
                MakeEntry(IconMark, 0xFF, 0xFF, 0xFF)
            };
        }

        private static Entry MakeEntry(SolidColorBrush brush, byte red, byte green, byte blue)
        {
            Entry entry = new Entry();
            entry.Brush = brush;
            entry.Light = brush.Color;
            entry.Dark = Color.FromRgb(red, green, blue);
            return entry;
        }

        // Mutates the shared brush instances in place; every holder (local DP values, template
        // bindings, attached state values) sees the new color without a rebuild.
        public static void Apply(bool dark)
        {
            Apply(dark, false, new RgbColor(0x00, 0x78, 0xD4));
        }

        public static void Apply(bool dark, bool followAccent, RgbColor rawAccent)
        {
            for (int i = 0; i < Palette.Length; i++)
            {
                Palette[i].Brush.Color = dark ? Palette[i].Dark : Palette[i].Light;
            }

            if (!followAccent)
            {
                Accent.Color = Ink.Color;
                AccentInk.Color = White.Color;
                StatusBadgeFill.Color = Color.FromArgb(0, 0, 0, 0);
                StatusBadgeBorder.Color = Color.FromArgb(0, 0, 0, 0);
            }
            else
            {
                if (dark)
                {
                    DarkSurfaceSet surfaces = ThemePrefs.DeriveDarkSurfaces(rawAccent);
                    Paper.Color = ToMediaColor(surfaces.Paper);
                    White.Color = ToMediaColor(surfaces.Card);
                    SurfaceSubtle.Color = ToMediaColor(surfaces.SurfaceSubtle);
                    Line.Color = ToMediaColor(surfaces.Line);
                    LineSubtle.Color = ToMediaColor(surfaces.LineSubtle);
                    BarFill.Color = ToMediaColor(surfaces.BarFill);
                    BarHover.Color = ToMediaColor(surfaces.BarHover);
                    BarPressed.Color = ToMediaColor(surfaces.BarPressed);
                    TileHover.Color = ToMediaColor(surfaces.TileHover);
                    TilePressed.Color = ToMediaColor(surfaces.TilePressed);
                }

                AccentSet accent = ThemePrefs.DeriveAccentSet(rawAccent, dark, ToRgb(White.Color));
                Accent.Color = ToMediaColor(accent.Accent);
                AccentInk.Color = ToMediaColor(accent.AccentInk);
                PrimaryHover.Color = ToMediaColor(accent.Hover);
                PrimaryPressed.Color = ToMediaColor(accent.Pressed);
                Header.Color = ToMediaColor(accent.Header);
                HeaderInk.Color = ToMediaColor(accent.HeaderInk);
                HeaderMuted.Color = ToMediaColor(accent.HeaderMuted);
                StatusBadgeFill.Color = White.Color;
                StatusBadgeBorder.Color = Line.Color;
            }

            IsDark = dark;
            FollowAccent = followAccent;
            _hasApplied = true;
            _lastDark = dark;
            _lastFollowAccent = followAccent;
            _lastRawAccent = rawAccent;

            Action handler = Changed;
            if (handler != null) handler();
        }

        public static bool ApplyFromPrefs()
        {
            return ApplyFromPrefs(false);
        }

        public static bool ApplyFromPrefs(bool force)
        {
            ThemeMode mode = ThemePrefs.ReadUiThemeMode();
            bool followAccent = ThemePrefs.ReadUiFollowAccent();
            bool dark = ThemePrefs.ResolveUiDark(mode, ThemePrefs.SystemAppsUseLight());
            RgbColor rawAccent = followAccent ? ThemePrefs.ReadWindowsAccentColor() : default(RgbColor);
            CurrentMode = mode;

            if (!force && _hasApplied && dark == _lastDark && followAccent == _lastFollowAccent
                && (!followAccent || rawAccent == _lastRawAccent))
            {
                return false;
            }

            Apply(dark, followAccent, rawAccent);
            return true;
        }

        public static bool ReadDarkFlag()
        {
            return ThemePrefs.ResolveUiDark(ThemePrefs.ReadUiThemeMode(), ThemePrefs.SystemAppsUseLight());
        }

        public static void WriteDarkFlag(bool dark)
        {
            ThemePrefs.WriteUiThemeMode(dark ? ThemeMode.Dark : ThemeMode.Light);
        }

        public static SolidColorBrush Brush(byte red, byte green, byte blue)
        {
            return new SolidColorBrush(Color.FromRgb(red, green, blue));
        }

        private static SolidColorBrush AlphaBrush(byte alpha, byte red, byte green, byte blue)
        {
            return new SolidColorBrush(Color.FromArgb(alpha, red, green, blue));
        }

        private static Color ToMediaColor(RgbColor c)
        {
            return Color.FromRgb(c.R, c.G, c.B);
        }

        private static RgbColor ToRgb(Color c)
        {
            return new RgbColor(c.R, c.G, c.B);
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
            ApplyState(button, BarHover, BarPressed);
            button.Template = FlatTemplate(4);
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
            ApplyState(button, BarHover, BarPressed);
            button.Template = FlatTemplate(4);
            if (onClick != null) button.Click += onClick;
            return button;
        }

        public static Button OptionButton(string text, RoutedEventHandler onClick)
        {
            Button button = BaseButton(text, White, Line, Ink);
            button.BorderThickness = new Thickness(1);
            button.Padding = new Thickness(12, 4, 12, 4);
            button.MinWidth = 76;
            button.MinHeight = 30;
            button.Margin = new Thickness(0, 0, 8, 0);
            button.HorizontalContentAlignment = HorizontalAlignment.Center;
            ApplyState(button, BarHover, BarPressed);
            button.Template = FlatTemplate(4);
            if (onClick != null) button.Click += onClick;
            return button;
        }

        public static Button DangerOutlinedButton(string text, RoutedEventHandler onClick)
        {
            Button button = BaseButton(text, White, Red, Red);
            button.BorderThickness = new Thickness(1);
            button.Padding = new Thickness(14, 5, 14, 5);
            button.MinWidth = 88;
            button.MinHeight = 32;
            button.HorizontalContentAlignment = HorizontalAlignment.Center;
            ApplyState(button, BarHover, BarPressed);
            button.Template = FlatTemplate(4);
            if (onClick != null) button.Click += onClick;
            return button;
        }

        public static Button PrimaryButton(string text, RoutedEventHandler onClick)
        {
            Button button = BaseButton(text, Accent, Accent, AccentInk);
            button.BorderThickness = new Thickness(1);
            button.Padding = new Thickness(14, 5, 14, 5);
            button.MinWidth = 88;
            button.MinHeight = 32;
            button.HorizontalContentAlignment = HorizontalAlignment.Center;
            ApplyState(button, PrimaryHover, PrimaryPressed);
            button.Template = FlatTemplate(4);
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
            ApplyState(button, TileHover, TilePressed);
            button.Template = FlatTemplate(6);
            if (onClick != null) button.Click += onClick;
            return button;
        }

        public static Border Card(UIElement child)
        {
            Border border = new Border();
            border.Background = White;
            border.BorderBrush = Line;
            border.BorderThickness = new Thickness(1);
            border.CornerRadius = new CornerRadius(6);
            border.Padding = new Thickness(14, 10, 14, 10);
            border.SnapsToDevicePixels = true;
            border.Child = child;
            return border;
        }

        public static Border SubtleCard(UIElement child)
        {
            Border border = new Border();
            border.Background = SurfaceSubtle;
            border.BorderBrush = LineSubtle;
            border.BorderThickness = new Thickness(1);
            border.CornerRadius = new CornerRadius(6);
            border.Padding = new Thickness(16, 10, 16, 10);
            border.SnapsToDevicePixels = true;
            border.Child = child;
            return border;
        }

        public static Border Badge(string text, SolidColorBrush foreground, SolidColorBrush borderBrush)
        {
            Border badge = new Border();
            badge.Background = Paper;
            badge.BorderBrush = borderBrush;
            badge.BorderThickness = new Thickness(1);
            badge.CornerRadius = new CornerRadius(3);
            badge.Padding = new Thickness(6, 2, 6, 2);
            badge.VerticalAlignment = VerticalAlignment.Center;
            badge.SnapsToDevicePixels = true;

            TextBlock label = new TextBlock();
            label.Text = text;
            label.FontSize = 11;
            label.Foreground = foreground;
            badge.Child = label;
            return badge;
        }

        // State brushes are stored as local attached values on the button. Local values are never
        // sealed/frozen, and the template reads them via bindings, so Apply can keep mutating them.
        private static void ApplyState(Button button, SolidColorBrush hover, SolidColorBrush pressed)
        {
            button.SetValue(HoverBrushProperty, hover);
            button.SetValue(PressedBrushProperty, pressed);
            button.SetValue(FocusBrushProperty, Accent);
        }

        // Keeps option/toggle buttons aligned with PrimaryButton/OutlinedButton so selected
        // buttons also switch border and hover/pressed state brushes without rebuilding them.
        public static void SetOptionSelected(Button button, bool selected)
        {
            if (button == null) return;
            button.Background = selected ? Accent : White;
            button.Foreground = selected ? AccentInk : Ink;
            button.BorderBrush = selected ? Accent : Line;
            ApplyState(button, selected ? PrimaryHover : BarHover, selected ? PrimaryPressed : BarPressed);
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

        private static ControlTemplate _flatTemplate4;
        private static ControlTemplate _flatTemplate6;

        // Flat template built in code so the UI stays XAML-free; inner tint layers use a slightly
        // smaller corner radius so hover/pressed fills never bleed past the 1px outer border.
        // State colors are opaque tint layers whose opacity the triggers move; no brush ever sits
        // in a Setter, because a fired trigger freezes the Freezable it resolves.
        private static ControlTemplate FlatTemplate(double radius)
        {
            if (radius == 4 && _flatTemplate4 != null) return _flatTemplate4;
            if (radius == 6 && _flatTemplate6 != null) return _flatTemplate6;

            double innerRadius = radius > 1 ? radius - 1 : 0;
            ControlTemplate template = new ControlTemplate(typeof(Button));

            FrameworkElementFactory root = new FrameworkElementFactory(typeof(Grid));
            root.Name = "Root";

            FrameworkElementFactory bg = new FrameworkElementFactory(typeof(Border));
            bg.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
            bg.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
            bg.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Control.BorderThicknessProperty));
            bg.SetValue(Border.CornerRadiusProperty, new CornerRadius(radius));
            bg.SetValue(UIElement.SnapsToDevicePixelsProperty, true);

            FrameworkElementFactory hoverTint = new FrameworkElementFactory(typeof(Border));
            hoverTint.Name = "HoverTint";
            hoverTint.SetBinding(Border.BackgroundProperty, StateBinding(HoverBrushProperty));
            hoverTint.SetValue(FrameworkElement.MarginProperty, new TemplateBindingExtension(Control.BorderThicknessProperty));
            hoverTint.SetValue(Border.CornerRadiusProperty, new CornerRadius(innerRadius));
            hoverTint.SetValue(UIElement.OpacityProperty, 0.0);
            hoverTint.SetValue(UIElement.IsHitTestVisibleProperty, false);
            hoverTint.SetValue(UIElement.SnapsToDevicePixelsProperty, true);

            FrameworkElementFactory pressTint = new FrameworkElementFactory(typeof(Border));
            pressTint.Name = "PressTint";
            pressTint.SetBinding(Border.BackgroundProperty, StateBinding(PressedBrushProperty));
            pressTint.SetValue(FrameworkElement.MarginProperty, new TemplateBindingExtension(Control.BorderThicknessProperty));
            pressTint.SetValue(Border.CornerRadiusProperty, new CornerRadius(innerRadius));
            pressTint.SetValue(UIElement.OpacityProperty, 0.0);
            pressTint.SetValue(UIElement.IsHitTestVisibleProperty, false);
            pressTint.SetValue(UIElement.SnapsToDevicePixelsProperty, true);

            FrameworkElementFactory focusRing = new FrameworkElementFactory(typeof(Border));
            focusRing.Name = "FocusRing";
            focusRing.SetBinding(Border.BorderBrushProperty, StateBinding(FocusBrushProperty));
            focusRing.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Control.BorderThicknessProperty));
            focusRing.SetValue(Border.CornerRadiusProperty, new CornerRadius(radius));
            focusRing.SetValue(UIElement.OpacityProperty, 0.0);
            focusRing.SetValue(UIElement.IsHitTestVisibleProperty, false);
            focusRing.SetValue(UIElement.SnapsToDevicePixelsProperty, true);

            FrameworkElementFactory host = new FrameworkElementFactory(typeof(Border));
            host.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            host.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));

            FrameworkElementFactory presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetValue(ContentPresenter.ContentProperty, new TemplateBindingExtension(ContentControl.ContentProperty));
            presenter.SetValue(ContentPresenter.ContentTemplateProperty, new TemplateBindingExtension(ContentControl.ContentTemplateProperty));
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

            if (radius == 4) _flatTemplate4 = template;
            else if (radius == 6) _flatTemplate6 = template;
            return template;
        }

        private static Binding StateBinding(DependencyProperty property)
        {
            return new Binding
            {
                Path = new PropertyPath(property),
                RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent)
            };
        }
    }
}

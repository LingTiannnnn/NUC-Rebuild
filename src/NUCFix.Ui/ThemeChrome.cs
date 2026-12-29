using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Markup;
using System.Windows.Media;

namespace NUCFix.Ui
{
    // Flat templates for the native controls the pages otherwise leave with light system chrome.
    // WPF exposes Track's repeat-button/thumb properties and several ScrollContentPresenter
    // property fields only internally, so these templates are parsed from constant markup at
    // runtime rather than built with FrameworkElementFactory (no .xaml files, no markup build).
    // Every brush reference binds to a local value on the control, so Theme.Apply keeps working.
    internal static partial class Theme
    {
        public static void Chrome(TextBox box)
        {
            if (box == null) return;
            box.Background = White;
            box.BorderBrush = Line;
            box.BorderThickness = new Thickness(1);
            box.Foreground = Ink;
            box.CaretBrush = Ink;
            box.SelectionBrush = Line;
            box.SelectionOpacity = 0.9;
            box.Template = TextBoxTemplate();
            box.FocusVisualStyle = null;
        }

        public static void Chrome(Slider slider)
        {
            if (slider == null) return;
            slider.Background = Line;
            slider.Foreground = Accent;
            slider.Template = SliderTemplate();
            slider.FocusVisualStyle = null;
        }

        public static void Chrome(ScrollViewer view)
        {
            if (view == null) return;
            view.Background = Brushes.Transparent;
            view.Foreground = Muted;
            view.ClipToBounds = true;
            view.Template = ScrollViewerTemplate();
            view.FocusVisualStyle = null;
        }

        private static ControlTemplate _textBoxTemplate;
        private static ControlTemplate _sliderTemplate;
        private static ControlTemplate _scrollViewerTemplate;

        // A ControlTemplate is immutable once sealed and may be shared across controls; cache the
        // parsed instances so every page build does not re-parse the markup.
        private static ControlTemplate TextBoxTemplate()
        {
            if (_textBoxTemplate == null) _textBoxTemplate = Parse<ControlTemplate>(TextBoxMarkup);
            return _textBoxTemplate;
        }

        private static ControlTemplate SliderTemplate()
        {
            if (_sliderTemplate == null) _sliderTemplate = Parse<ControlTemplate>(SliderMarkup);
            return _sliderTemplate;
        }

        private static ControlTemplate ScrollViewerTemplate()
        {
            if (_scrollViewerTemplate == null) _scrollViewerTemplate = Parse<ControlTemplate>(ScrollViewerMarkup);
            return _scrollViewerTemplate;
        }

        private static T Parse<T>(string markup) where T : class
        {
            return XamlReader.Parse(markup) as T;
        }

        private const string TextBoxMarkup =
            "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' " +
            "xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='{x:Type TextBox}'>" +
            "<Border x:Name='Root' SnapsToDevicePixels='True' " +
            "Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' " +
            "BorderThickness='{TemplateBinding BorderThickness}'>" +
            "<ScrollViewer x:Name='PART_ContentHost' Focusable='False' " +
            "HorizontalScrollBarVisibility='Hidden' VerticalScrollBarVisibility='Hidden' " +
            "Margin='{TemplateBinding Padding}' VerticalAlignment='{TemplateBinding VerticalContentAlignment}'/>" +
            "</Border>" +
            "<ControlTemplate.Triggers>" +
            "<Trigger Property='IsEnabled' Value='False'>" +
            "<Setter TargetName='Root' Property='Opacity' Value='0.45'/>" +
            "</Trigger>" +
            "</ControlTemplate.Triggers>" +
            "</ControlTemplate>";

        private const string SliderMarkup =
            "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' " +
            "xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='{x:Type Slider}'>" +
            "<Grid x:Name='Root'>" +
            "<Border Height='4' VerticalAlignment='Center' Background='{TemplateBinding Background}'/>" +
            "<Track x:Name='PART_Track' Orientation='Horizontal' " +
            "Minimum='{TemplateBinding Minimum}' Maximum='{TemplateBinding Maximum}' " +
            "Value='{TemplateBinding Value}'>" +
            "<Track.DecreaseRepeatButton>" +
            "<RepeatButton Focusable='False' Foreground='{TemplateBinding Foreground}' Command='{x:Static Slider.DecreaseLarge}'>" +
            "<RepeatButton.Template><ControlTemplate TargetType='{x:Type RepeatButton}'>" +
            "<Grid Background='Transparent'><Border Height='4' VerticalAlignment='Center' Background='{TemplateBinding Foreground}'/></Grid>" +
            "</ControlTemplate></RepeatButton.Template>" +
            "</RepeatButton>" +
            "</Track.DecreaseRepeatButton>" +
            "<Track.Thumb>" +
            "<Thumb Width='12' Height='18' Focusable='False' Background='{TemplateBinding Foreground}'>" +
            "<Thumb.Template><ControlTemplate TargetType='{x:Type Thumb}'>" +
            "<Border Background='{TemplateBinding Background}'/>" +
            "</ControlTemplate></Thumb.Template>" +
            "</Thumb>" +
            "</Track.Thumb>" +
            "<Track.IncreaseRepeatButton>" +
            "<RepeatButton Focusable='False' Command='{x:Static Slider.IncreaseLarge}'>" +
            "<RepeatButton.Template><ControlTemplate TargetType='{x:Type RepeatButton}'>" +
            "<Border Background='Transparent'/>" +
            "</ControlTemplate></RepeatButton.Template>" +
            "</RepeatButton>" +
            "</Track.IncreaseRepeatButton>" +
            "</Track>" +
            "</Grid>" +
            "<ControlTemplate.Triggers>" +
            "<Trigger Property='IsEnabled' Value='False'>" +
            "<Setter TargetName='Root' Property='Opacity' Value='0.45'/>" +
            "</Trigger>" +
            "</ControlTemplate.Triggers>" +
            "</ControlTemplate>";

        private const string ScrollViewerMarkup =
            "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' " +
            "xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='{x:Type ScrollViewer}'>" +
            "<DockPanel LastChildFill='True'>" +
            "<ScrollBar x:Name='PART_VerticalScrollBar' DockPanel.Dock='Right' Orientation='Vertical' Focusable='False' " +
            "Width='10' MinWidth='10' Background='{TemplateBinding Background}' Foreground='{TemplateBinding Foreground}' " +
            "Value='{TemplateBinding VerticalOffset}' Maximum='{TemplateBinding ScrollableHeight}' " +
            "ViewportSize='{TemplateBinding ViewportHeight}' " +
            "Visibility='{TemplateBinding ComputedVerticalScrollBarVisibility}'>" +
            "<ScrollBar.Template>" + ScrollBarInner + "</ScrollBar.Template>" +
            "</ScrollBar>" +
            "<ScrollBar x:Name='PART_HorizontalScrollBar' DockPanel.Dock='Bottom' Orientation='Horizontal' Focusable='False' " +
            "Height='10' MinHeight='10' Background='{TemplateBinding Background}' Foreground='{TemplateBinding Foreground}' " +
            "Value='{TemplateBinding HorizontalOffset}' Maximum='{TemplateBinding ScrollableWidth}' " +
            "ViewportSize='{TemplateBinding ViewportWidth}' " +
            "Visibility='{TemplateBinding ComputedHorizontalScrollBarVisibility}'>" +
            "<ScrollBar.Template>" + ScrollBarInner + "</ScrollBar.Template>" +
            "</ScrollBar>" +
            "<ScrollContentPresenter x:Name='PART_ScrollContentPresenter' " +
            "Content='{TemplateBinding Content}' ContentTemplate='{TemplateBinding ContentTemplate}' " +
            "CanContentScroll='{TemplateBinding CanContentScroll}' " +
            "Margin='{TemplateBinding Padding}' ClipToBounds='True' SnapsToDevicePixels='True'/>" +
            "</DockPanel>" +
            "</ControlTemplate>";

        // ScrollBar's template body, embedded per-bar because a ControlTemplate cannot be
        // referenced across parsed markup snippets.
        private const string ScrollBarInner =
            "<ControlTemplate TargetType='{x:Type ScrollBar}'>" +
            "<Grid Background='{TemplateBinding Background}'>" +
            "<Track x:Name='PART_Track' Orientation='{TemplateBinding Orientation}' IsDirectionReversed='True' " +
            "Maximum='{TemplateBinding Maximum}' Value='{TemplateBinding Value}' " +
            "ViewportSize='{TemplateBinding ViewportSize}'>" +
            "<Track.DecreaseRepeatButton>" +
            "<RepeatButton Focusable='False' Command='{x:Static ScrollBar.PageUpCommand}'>" +
            "<RepeatButton.Template><ControlTemplate TargetType='{x:Type RepeatButton}'>" +
            "<Border Background='Transparent'/>" +
            "</ControlTemplate></RepeatButton.Template>" +
            "</RepeatButton>" +
            "</Track.DecreaseRepeatButton>" +
            "<Track.Thumb>" +
            "<Thumb Focusable='False' Background='{TemplateBinding Foreground}'>" +
            "<Thumb.Template><ControlTemplate TargetType='{x:Type Thumb}'>" +
            "<Border Background='{TemplateBinding Background}'/>" +
            "</ControlTemplate></Thumb.Template>" +
            "</Thumb>" +
            "</Track.Thumb>" +
            "<Track.IncreaseRepeatButton>" +
            "<RepeatButton Focusable='False' Command='{x:Static ScrollBar.PageDownCommand}'>" +
            "<RepeatButton.Template><ControlTemplate TargetType='{x:Type RepeatButton}'>" +
            "<Border Background='Transparent'/>" +
            "</ControlTemplate></RepeatButton.Template>" +
            "</RepeatButton>" +
            "</Track.IncreaseRepeatButton>" +
            "</Track>" +
            "</Grid>" +
            "<ControlTemplate.Triggers>" +
            "<Trigger Property='Orientation' Value='Vertical'>" +
            "<Setter TargetName='PART_Track' Property='Margin' Value='2,2,2,2'/>" +
            "</Trigger>" +
            "<Trigger Property='Orientation' Value='Horizontal'>" +
            "<Setter TargetName='PART_Track' Property='IsDirectionReversed' Value='False'/>" +
            "<Setter TargetName='PART_Track' Property='Margin' Value='2,2,2,2'/>" +
            "</Trigger>" +
            "</ControlTemplate.Triggers>" +
            "</ControlTemplate>";
    }
}
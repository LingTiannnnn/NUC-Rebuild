using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace NUCFix.Ui
{
    internal sealed class PlaceholderPage
    {
        private TextBlock _title;
        private TextBlock _body;
        private TextBlock _summary;
        private TextBlock _reason;
        private TextBlock _note;
        private Border _badge;
        private TextBlock _badgeText;

        public event Action BackRequested;

        public FrameworkElement Root { get; private set; }
        public string ShownKey { get; private set; }
        public string ShownState { get; private set; }

        public PlaceholderPage()
        {
            BuildLayout();
        }

        public void Show(string key, string title, string summary, string state, bool catalogPresent)
        {
            ShownKey = key;
            ShownState = state;
            _title.Text = title;
            _summary.Text = summary;
            _summary.Visibility = string.IsNullOrEmpty(summary) ? Visibility.Collapsed : Visibility.Visible;

            if (state == "unsupported")
            {
                _badge.Visibility = Visibility.Visible;
                _badge.BorderBrush = Theme.Red;
                _badgeText.Text = "设备不支持";
                _badgeText.Foreground = Theme.Red;
                _body.Text = "本机不支持「" + title + "」的所需能力。";
                _reason.Text = "能力目录中的项目需要本机缺失的特性。";
                _note.Visibility = Visibility.Collapsed;
            }
            else if (state == "unknown")
            {
                _badge.Visibility = Visibility.Visible;
                _badge.BorderBrush = Theme.Muted;
                _badgeText.Foreground = Theme.Muted;
                if (catalogPresent)
                {
                    _badgeText.Text = "特性未知";
                    _body.Text = "Core 未能读取「" + title + "」所需的设备特性。";
                    _reason.Text = "等待 Core 重新读取设备特性。";
                }
                else
                {
                    _badgeText.Text = "目录未知";
                    _body.Text = "Core 未提供「" + title + "」的能力目录。";
                    _reason.Text = "等待 Core 提供能力目录。";
                }
                _note.Visibility = Visibility.Visible;
            }
            else if (state == "ready")
            {
                _badge.Visibility = Visibility.Collapsed;
                _badgeText.Text = "";
                _body.Text = "「" + title + "」的控制项已接管。";
                _reason.Text = "";
                _note.Visibility = Visibility.Collapsed;
            }
            else
            {
                _badge.Visibility = Visibility.Visible;
                _badge.BorderBrush = Theme.Amber;
                _badgeText.Text = "未接管";
                _badgeText.Foreground = Theme.Amber;
                _body.Text = "「" + title + "」的控制项尚未接入。";
                _reason.Text = "";
                _note.Visibility = Visibility.Visible;
            }
            _reason.Visibility = _reason.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        }

        private void BuildLayout()
        {
            Grid root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            Border card = new Border();
            card.Background = Theme.White;
            card.BorderBrush = Theme.Line;
            card.BorderThickness = new Thickness(1);
            card.CornerRadius = new CornerRadius(6);
            card.Margin = new Thickness(18, 14, 18, 0);
            card.Padding = new Thickness(20);
            card.SnapsToDevicePixels = true;

            StackPanel content = new StackPanel();
            content.HorizontalAlignment = HorizontalAlignment.Stretch;

            _badge = Theme.Badge("未接管", Theme.Amber, Theme.Amber);
            _badgeText = _badge.Child as TextBlock;
            _badge.HorizontalAlignment = HorizontalAlignment.Center;
            _badge.Margin = new Thickness(0, 0, 0, 10);
            content.Children.Add(_badge);

            _title = new TextBlock();
            _title.Text = "分组";
            _title.FontSize = 18;
            _title.FontWeight = FontWeights.Bold;
            _title.Foreground = Theme.Ink;
            _title.TextAlignment = TextAlignment.Center;
            content.Children.Add(_title);

            _summary = new TextBlock();
            _summary.FontSize = 12;
            _summary.Foreground = Theme.Muted;
            _summary.TextWrapping = TextWrapping.Wrap;
            _summary.TextAlignment = TextAlignment.Center;
            _summary.Margin = new Thickness(0, 4, 0, 0);
            content.Children.Add(_summary);

            Border divider = new Border();
            divider.Height = 1;
            divider.Background = Theme.LineSubtle;
            divider.Margin = new Thickness(0, 14, 0, 14);
            content.Children.Add(divider);

            _body = new TextBlock();
            _body.FontSize = 13;
            _body.Foreground = Theme.Ink;
            _body.TextWrapping = TextWrapping.Wrap;
            _body.TextAlignment = TextAlignment.Center;
            content.Children.Add(_body);

            _reason = new TextBlock();
            _reason.FontSize = 12;
            _reason.Foreground = Theme.Muted;
            _reason.TextWrapping = TextWrapping.Wrap;
            _reason.TextAlignment = TextAlignment.Center;
            _reason.Margin = new Thickness(0, 6, 0, 0);
            content.Children.Add(_reason);

            _note = new TextBlock();
            _note.Text = "尚未发出任何写请求，请检查与控制服务后端的连接";
            _note.FontSize = 11;
            _note.Foreground = Theme.Muted;
            _note.TextWrapping = TextWrapping.Wrap;
            _note.TextAlignment = TextAlignment.Center;
            _note.Margin = new Thickness(0, 14, 0, 0);
            content.Children.Add(_note);

            Border emptyBox = Theme.SubtleCard(content);
            emptyBox.MaxWidth = 420;
            emptyBox.MinWidth = 320;
            emptyBox.Padding = new Thickness(24, 22, 24, 22);
            emptyBox.HorizontalAlignment = HorizontalAlignment.Center;
            emptyBox.VerticalAlignment = VerticalAlignment.Center;

            Grid centerHost = new Grid();
            centerHost.Children.Add(emptyBox);
            card.Child = centerHost;

            Grid.SetRow(card, 0);
            root.Children.Add(card);

            DockPanel footer = new DockPanel();
            footer.Margin = new Thickness(18, 10, 18, 14);
            footer.LastChildFill = false;

            Button back = Theme.OutlinedButton("返回控制台", delegate { RequestBack(); });
            AutomationProperties.SetAutomationId(back, "PlaceholderBack");
            DockPanel.SetDock(back, Dock.Left);
            footer.Children.Add(back);

            Grid.SetRow(footer, 1);
            root.Children.Add(footer);

            Root = root;
        }

        private void RequestBack()
        {
            Action handler = BackRequested;
            if (handler != null) handler();
        }
    }
}

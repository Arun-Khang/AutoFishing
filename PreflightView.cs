using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace PointKey
{
    internal static class PreflightView
    {
        private const string Ink = "#11233E", Muted = "#526782", Teal = "#08766F", Amber = "#945409", Red = "#AF3B25";

        internal static string Status(CheckState state)
        {
            switch (state)
            {
                case CheckState.Pass: return "정상";
                case CheckState.Warning: return "주의";
                case CheckState.Fail: return "오류";
                case CheckState.Skip: return "생략";
                default: return "미확인";
            }
        }

        private static Brush Paint(string color)
        {
            return (Brush)new BrushConverter().ConvertFromString(color);
        }

        private static TextBlock Text(string value, double size, string color, bool bold = false)
        {
            return new TextBlock {
                Text = value, FontSize = size, Foreground = Paint(color),
                FontWeight = bold ? FontWeights.Bold : FontWeights.Normal,
                VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap
            };
        }

        private static Border Badge(CheckState state, string title)
        {
            string color = state == CheckState.Fail ? Red : state == CheckState.Warning ? Amber :
                state == CheckState.Pass ? Teal : Muted;
            var line = new StackPanel { Orientation = Orientation.Horizontal };
            line.Children.Add(new Border {
                Width = 6, Height = 6, CornerRadius = new CornerRadius(3),
                Background = Paint(color), Margin = new Thickness(0,0,6,0)
            });
            line.Children.Add(Text(title,13,color,true));
            return new Border {
                Child = line, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
                Background = Paint(state == CheckState.Fail ? "#FCE9E2" : state == CheckState.Warning ? "#FFF0D8" :
                    state == CheckState.Pass ? "#D8F2ED" : "#EAF0F5"),
                CornerRadius = new CornerRadius(14), Padding = new Thickness(10,4,10,4)
            };
        }

        private static FrameworkElement Content(Window owner, Preflight report, string error, bool stopped)
        {
            bool blocked = report.Blocked || !string.IsNullOrWhiteSpace(error);
            bool warning = report.Warnings > 0;
            var panel = new StackPanel { Width = 544, Margin = new Thickness(22,18,22,18) };
            var header = new Grid { Margin = new Thickness(0,0,0,16) };
            header.Children.Add(Text("사전 점검",22,Ink,true));
            var status = Badge(stopped ? CheckState.Skip : blocked ? CheckState.Fail : warning ? CheckState.Warning : CheckState.Pass,
                stopped ? "점검 중단" : blocked ? "시작 불가" : warning ? "시작 가능  ·  주의 " + report.Warnings + "건" : "시작 가능");
            status.HorizontalAlignment = HorizontalAlignment.Right;
            header.Children.Add(status);
            panel.Children.Add(header);

            var rows = new StackPanel();
            for (int i = 0; i < report.Labels.Length; ++i)
            {
                var row = new Grid { MinHeight = 40, Margin = new Thickness(0,1,0,1) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(103) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(85) });
                row.ColumnDefinitions.Add(new ColumnDefinition());
                row.Children.Add(Text(report.Labels[i],14,Ink,true));
                var state = report.States[i];
                var badge = Badge(state,Status(state));
                Grid.SetColumn(badge,1);
                row.Children.Add(badge);
                var detail = Text(string.IsNullOrWhiteSpace(report.Details[i]) || report.Details[i] == Status(state) ? "—" : report.Details[i],
                    13,state == CheckState.Fail ? Red : state == CheckState.Warning ? Amber : Muted);
                Grid.SetColumn(detail,2);
                detail.Margin = new Thickness(0,6,0,6);
                row.Children.Add(detail);
                if (i != 0) rows.Children.Add(new Border { Height = 1, Background = Paint("#E6EDF3") });
                rows.Children.Add(row);
            }
            if (!string.IsNullOrWhiteSpace(error) && Array.IndexOf(report.Details,error) < 0)
                rows.Children.Add(new Border {
                    Background = Paint("#FFF2ED"), CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(12,9,12,9), Margin = new Thickness(0,4,0,9),
                    Child = Text(error,13,Red)
                });
            panel.Children.Add(new Border {
                Background = Brushes.White, BorderBrush = Paint("#DCE4ED"), BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(14), Padding = new Thickness(16,4,12,4),
                Child = new ScrollViewer {
                    Content = rows, MaxHeight = Math.Max(175,Math.Min(405,SystemParameters.WorkArea.Height-195)),
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
                }
            });

            var footer = new DockPanel { Margin = new Thickness(0,15,0,0) };
            var close = new Button {
                Content = "닫기", IsCancel = true, IsDefault = true, Width = 88, Height = 35,
                Style = owner.TryFindResource(typeof(Button)) as Style,
                Background = Paint(Teal), Foreground = Brushes.White, BorderBrush = Paint(Teal)
            };
            DockPanel.SetDock(close,Dock.Right);
            footer.Children.Add(close);
            close.Margin = new Thickness(12,0,0,0);
            footer.Children.Add(Text(stopped ? "점검을 중단했습니다. 낚시를 시작하지 않았습니다." :
                blocked ? "오류를 해결한 뒤 다시 점검해 주세요." :
                warning ? "주의 항목을 확인하세요. 낚시는 시작할 수 있습니다." :
                "설정 창에서 시작 버튼이나 F8을 눌러 낚시를 시작하세요.",13,Muted));
            panel.Children.Add(footer);
            return panel;
        }

        internal static void Show(Window owner, Preflight report, string error, bool stopped)
        {
            if (report == null || !owner.IsVisible || owner.Dispatcher.HasShutdownStarted) return;
            var dialog = new Window {
                Owner = owner, Title = "사전 점검  ·  당신이 잠든 사이에", Icon = owner.Icon,
                ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Background = owner.Background, FontFamily = owner.FontFamily, UseLayoutRounding = true,
                SizeToContent = SizeToContent.WidthAndHeight, ResizeMode = ResizeMode.NoResize,
                MaxWidth = SystemParameters.WorkArea.Width - 12, MaxHeight = SystemParameters.WorkArea.Height - 12,
                Content = new Viewbox {
                    StretchDirection = StretchDirection.DownOnly,
                    Child = Content(owner,report,error,stopped)
                }
            };
            TextOptions.SetTextFormattingMode(dialog,TextFormattingMode.Display);
            dialog.ShowDialog();
        }
    }
}

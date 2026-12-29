using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace PointKey
{
    internal static class RunSummary
    {
        private const string Ink = "#11233E", Muted = "#526782", Teal = "#08766F", Blue = "#2964AC";

        private static Brush Paint(string color)
        {
            return (Brush)new BrushConverter().ConvertFromString(color);
        }

        private static TextBlock Text(string value, double size, string color, bool bold = false)
        {
            return new TextBlock {
                Text = value, FontSize = size, Foreground = Paint(color),
                FontWeight = bold ? FontWeights.Bold : FontWeights.Normal,
                VerticalAlignment = VerticalAlignment.Center
            };
        }

        private static string Amount(int? amount, bool signed = false)
        {
            if (!amount.HasValue) return "확인 불가";
            return (signed && amount > 0 ? "+" : "") + amount.Value.ToString("N0", CultureInfo.InvariantCulture);
        }

        private static void Detail(Panel card, string label, string value)
        {
            var row = new Grid { Margin = new Thickness(0,7,0,0) };
            row.Children.Add(Text(label,13,Muted));
            var number = Text(value,14,Ink,true);
            number.HorizontalAlignment = HorizontalAlignment.Right;
            row.Children.Add(number);
            card.Children.Add(row);
        }

        private static Border Metric(bool energy, int? before, int? after, int? change, int? recovered, bool provisional = false)
        {
            var body = new StackPanel();
            var accent = energy ? Teal : Blue;
            string title = energy ? "생명의 기운 총 소모" :
                provisional ? "결정 변동 · 마지막 확인" : change < 0 ? "생명의 결정 보유량 변화" : "생명의 결정 획득";
            body.Children.Add(Text(title,15,Ink,true));
            var number = Text(Amount(change,!energy),change.HasValue ? 30 : 19,change.HasValue ? accent : Muted,true);
            if (change.HasValue) number.FontFamily = new FontFamily("Segoe UI");
            body.Children.Add(new Viewbox {
                Height = 44, Margin = new Thickness(0,3,0,0), StretchDirection = StretchDirection.DownOnly,
                HorizontalAlignment = HorizontalAlignment.Left, Child = number
            });
            body.Children.Add(new Border { Height = 1, Background = Paint("#E1E8EF"), Margin = new Thickness(0,10,0,2) });
            Detail(body,"시작",Amount(before));
            Detail(body,provisional ? "마지막 확인" : "종료",Amount(after));
            if (energy) Detail(body,"회복량",Amount(recovered,true));
            else Detail(body,"집계 대상","귀속 제외");
            return new Border {
                Child = body, CornerRadius = new CornerRadius(14), Background = Brushes.White,
                Padding = new Thickness(18,15,18,17), BorderThickness = new Thickness(1),
                BorderBrush = Paint("#DCE4ED"), Margin = new Thickness(6,0,6,0)
            };
        }

        private static FrameworkElement Content(Window owner, SessionTotals totals, int cycles, int failures,
            int refills, long elapsedMs, bool cancelled, string error)
        {
            bool failed = !string.IsNullOrWhiteSpace(error);
            var panel = new StackPanel { Width = 518, Margin = new Thickness(22,18,22,18) };
            var header = new Grid();
            header.Children.Add(Text("낚시 결과",22,Ink,true));
            header.Children.Add(new Border {
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
                Background = Paint(failed ? "#FCE9E2" : cancelled ? "#E2EAF1" : "#D8F2ED"),
                Padding = new Thickness(12,5,12,5), CornerRadius = new CornerRadius(16),
                Child = Text(failed ? "오류로 중단" : cancelled ? "직접 중단" : "실행 완료",
                    13,failed ? "#AB401F" : cancelled ? Muted : Teal,true)
            });
            panel.Children.Add(header);
            var time = TimeSpan.FromMilliseconds(Math.Max(0L,elapsedMs));
            var line = Text(string.Format("실행 시간 {0:00}:{1:00}:{2:00}    ·    완료 {3:N0}회    ·    실패 {4:N0}회    ·    보충 {5:N0}회",
                (long)time.TotalHours,time.Minutes,time.Seconds,cycles,failures,refills),13,Muted);
            line.Margin = new Thickness(0,6,0,15);
            panel.Children.Add(line);
            var cards = new UniformGrid { Columns = 2, Rows = 1, Margin = new Thickness(-6,0,-6,0) };
            cards.Children.Add(Metric(true,totals.EnergyStart,totals.EnergyEnd,totals.Consumed,totals.Recovered));
            cards.Children.Add(Metric(false,totals.CrystalsStart,totals.CrystalsEnd ?? totals.LastCrystals,totals.LatestGain,null,totals.Provisional));
            panel.Children.Add(cards);
            if (failed)
            {
                var problem = Text(error,13,"#AB401F");
                problem.TextWrapping = TextWrapping.Wrap;
                panel.Children.Add(new ScrollViewer {
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 82,
                    Margin = new Thickness(0,12,0,0), Content = problem
                });
            }

            var footer = new DockPanel { Margin = new Thickness(0,15,0,0) };
            var close = new Button {
                Content = "닫기", IsCancel = true, IsDefault = true, Width = 88, Height = 35,
                Style = owner.TryFindResource(typeof(Button)) as Style,
                Background = Paint(Teal), Foreground = Brushes.White, BorderBrush = Paint(Teal)
            };
            DockPanel.SetDock(close,Dock.Right);
            footer.Children.Add(close);
            string hint = totals.Provisional ? "결정은 마지막으로 확인한 수량까지 반영했습니다." :
                cancelled && !totals.CrystalsEnd.HasValue ? "직접 중단하면 인벤토리에 추가 입력하지 않습니다." :
                !totals.Gained.HasValue || !totals.Consumed.HasValue ? "일부 수치를 읽지 못했습니다. 입력 기록을 확인해 주세요." :
                "총 소모량에는 중간에 회복한 기운이 포함됩니다.";
            var note = Text(hint,13,Muted);
            note.TextWrapping = TextWrapping.Wrap;
            note.Margin = new Thickness(0,0,12,0);
            footer.Children.Add(note);
            panel.Children.Add(footer);
            return panel;
        }

        internal static void Show(Window owner, SessionTotals totals, int cycles, int failures, int refills,
            long elapsedMs, bool cancelled, string error)
        {
            if (totals == null || !owner.IsVisible || owner.Dispatcher.HasShutdownStarted) return;
            var dialog = new Window {
                Owner = owner, Title = "낚시 결과  ·  당신이 잠든 사이에", Icon = owner.Icon,
                ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Background = owner.Background, FontFamily = owner.FontFamily, UseLayoutRounding = true,
                SizeToContent = SizeToContent.WidthAndHeight, ResizeMode = ResizeMode.NoResize,
                MaxWidth = SystemParameters.WorkArea.Width - 12, MaxHeight = SystemParameters.WorkArea.Height - 12,
                Content = new Viewbox {
                    StretchDirection = StretchDirection.DownOnly,
                    Child = Content(owner,totals,cycles,failures,refills,elapsedMs,cancelled,error)
                }
            };
            TextOptions.SetTextFormattingMode(dialog,TextFormattingMode.Display);
            dialog.ShowDialog();
        }
    }
}

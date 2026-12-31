using System;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using D = System.Drawing;

namespace PointKey
{
    internal sealed partial class Controller
    {
        private Key stopKey = Key.F8;
        private bool selectingStop;
        private bool canReadKorean;
        private string Hint { get { return "시작 F8  ·  중단 " + Label(stopKey) + "  ·  창 전환 시 자동 중단"; } }
        private bool AutoRefill { get { return UI<CheckBox>("AutoRecovery").IsChecked == true; } }

        private static string OptionsFile
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "NightFishing","options.txt"); }
        }

        private void Options()
        {
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Fishing.png"))
            using (var bmp = new D.Bitmap(stream))
            {
                var image = ToImage(bmp);
                Main.Icon = image;
                UI<Image>("Logo").Source = image;
            }
            bool enabled = true;
            var castClick = UI<CheckBox>("CastClick");
            try
            {
                if (File.Exists(OptionsFile))
                {
                    string[] options = File.ReadAllLines(OptionsFile);
                    Key key;
                    if (options.Length >= 1 && Enum.TryParse(options[0],out key) && Allowed(key,true)) stopKey = key;
                    if (options.Length >= 2) enabled = options[1] != "off";
                    castClick.IsChecked = options.Length >= 3 && options[2] == "cast";
                }
            }
            catch (Exception e) { if (!(e is IOException || e is UnauthorizedAccessException)) throw; }
            castClick.Click += delegate { SaveOptions(); };
            canReadKorean = KoreanOcr.Available;
            if (!canReadKorean)
            {
                var hint = UI<TextBlock>("RetryHint");
                hint.Text = "재시도에 한국어 OCR 필요";
                hint.Foreground = Paint("#9A4C20");
            }
            var check = UI<CheckBox>("AutoRecovery");
            check.IsEnabled = canReadKorean;
            check.IsChecked = canReadKorean && enabled;
            UpdateRecovery();
            check.Click += delegate { UpdateRecovery(); SaveOptions(); };
            UI<Button>("SetStop").Click += delegate {
                selectingStop = true;
                UI<Button>("SetStop").Content = "키 입력 · Esc 취소";
                UI<Button>("SetStop").Focus();
            };
            UI<Button>("SetStop").LostKeyboardFocus += delegate { if (selectingStop) EndStop(); };
            UI<Button>("CheckRecovery").Click += async delegate { await Act("recovery"); };
            EndStop();
        }

        private void UpdateRecovery()
        {
            var hint = UI<TextBlock>("RecoveryHint");
            hint.Text = !canReadKorean ? "Windows 한국어 OCR을 설치하면 사용할 수 있습니다." :
                AutoRefill ? "중급 물약 최대 사용 · 초과 경고도 자동 확인" : "자동 보충을 껐습니다. 물약을 사용하지 않습니다.";
            hint.Foreground = Paint(AutoRefill ? "#075F5C" : "#526782");
        }

        private void SaveOptions()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(OptionsFile));
                File.WriteAllLines(OptionsFile,new[]{stopKey.ToString(),AutoRefill ? "on" : "off",
                    UI<CheckBox>("CastClick").IsChecked == true ? "cast" : "notice"});
            }
            catch (Exception e)
            {
                if (!(e is IOException || e is UnauthorizedAccessException)) throw;
                Message("설정은 적용했지만 다음 실행을 위해 저장하지 못했습니다.",true);
            }
        }

        private void EndStop()
        {
            selectingStop = false;
            UI<Button>("SetStop").Content = Label(stopKey) + "    변경";
        }

        private static bool Allowed(Key k,bool stop)
        {
            if (k>=Key.A && k<=Key.Z || k>=Key.D0 && k<=Key.D9 || k>=Key.NumPad0 && k<=Key.NumPad9 ||
                k>=Key.F1 && k<=Key.F12 || k>=Key.Left && k<=Key.Down ||
                k==Key.Space || k==Key.Return || k==Key.Tab) return true;
            return stop && (k==Key.Insert || k==Key.Delete || k==Key.Pause || k==Key.Home || k==Key.End ||
                            k==Key.PageUp || k==Key.PageDown || k==Key.Back);
        }

        private void SetSelectedKey(Key k)
        {
            if (k == Key.Escape) { EndStop(); EndKey(); Update(); return; }
            if (Keyboard.Modifiers != ModifierKeys.None || !Allowed(k,selectingStop))
            {
                Message("보조 키 없이 영문, 숫자, 기능 키 또는 방향키 하나를 누르세요. Esc는 취소입니다.",true);
                return;
            }
            if (selectingStop ? k==manualKey : k==stopKey)
            {
                Message("입력 키와 중단 키를 서로 다르게 지정하세요.",true); return;
            }
            if (selectingStop)
            {
                stopKey = k;
                EndStop(); Update(); SaveOptions();
            }
            else { manualKey = k; EndKey(); Update(); }
        }

        private readonly System.Collections.Generic.Queue<KeySample> recentSamples =
            new System.Collections.Generic.Queue<KeySample>();

        private void RememberSamples(Engine engine)
        {
            foreach (var sample in engine.Samples)
            {
                if (recentSamples.Count == 4) recentSamples.Dequeue();
                recentSamples.Enqueue(sample);
            }
        }

        private FrameworkElement Evidence()
        {
            var row = new System.Windows.Controls.Primitives.UniformGrid {
                Rows = 1, Columns = 4, Margin = new Thickness(-3,0,-3,14)
            };
            foreach (var item in recentSamples)
            {
                var source = new BitmapImage();
                using (var input = new MemoryStream(item.Image,false))
                {
                    source.BeginInit();
                    source.CacheOption = BitmapCacheOption.OnLoad;
                    source.StreamSource = input;
                    source.EndInit();
                    source.Freeze();
                }
                var content = new DockPanel();
                var crop = new Image { Source = source, Width = 52, Height = 92,
                    Stretch = System.Windows.Media.Stretch.Uniform, Margin = new Thickness(0,0,7,0) };
                DockPanel.SetDock(crop,Dock.Left);
                content.Children.Add(crop);
                content.Children.Add(new TextBlock { Text = item.Label, VerticalAlignment = VerticalAlignment.Center,
                    FontSize = 12, Foreground = Paint("#11233E"), LineHeight = 21 });
                row.Children.Add(new Border {
                    Background = Paint("#FFFFFF"), BorderBrush = Paint("#DCE4ED"),
                    BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(7), Margin = new Thickness(3,0,3,0), Child = content,
                    ToolTip = item.Label
                });
            }
            return row;
        }

        private Window HistoryWindow()
        {
            var box = new TextBox {
                IsReadOnly = true, IsReadOnlyCaretVisible = true, AcceptsReturn = true,
                TextWrapping = TextWrapping.NoWrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                Background = Paint("#FFFFFF"), Foreground = Paint("#11233E"),
                BorderBrush = Paint("#DCE4ED"), FontSize = 13, Padding = new Thickness(12),
                Text = history.Count == 0 ? "아직 기록이 없습니다. 낚시를 중단하면 여기에 표시됩니다." :
                    string.Join(Environment.NewLine,history)
            };
            var panel = new DockPanel { Margin = new Thickness(20) };
            var heading = new TextBlock { Text = "최근 입력 기록", FontSize = 19,
                FontWeight = FontWeights.Bold, Foreground = Paint("#11233E") };
            DockPanel.SetDock(heading,Dock.Top);
            panel.Children.Add(heading);
            var note = new TextBlock { Text = "최근 300줄과 추가 입력 직전의 느낌표 최대 4개를 표시합니다. 앱을 닫으면 모두 지워집니다.",
                Foreground = Paint("#526782"), TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0,6,0,16) };
            DockPanel.SetDock(note,Dock.Top);
            panel.Children.Add(note);
            bool showImages = recentSamples.Count > 0;
            if (showImages)
            {
                var strip = Evidence();
                strip.Width = 778;
                strip.HorizontalAlignment = HorizontalAlignment.Left;
                var scroll = new ScrollViewer { Content = strip, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
                DockPanel.SetDock(scroll,Dock.Top);
                panel.Children.Add(scroll);
            }
            var close = new Button { Content = "닫기", Width = 84, Height = 32, IsCancel = true,
                HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0,12,0,0) };
            DockPanel.SetDock(close,Dock.Bottom);
            panel.Children.Add(close);
            panel.Children.Add(box);
            var dialog = new Window {
                Owner = Main, Icon = Main.Icon, Title = "입력 기록  ·  당신이 잠든 사이에",
                ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner,
                FontFamily = Main.FontFamily, FontSize = 13, Background = Main.Background,
                Width = Math.Min(850,SystemParameters.WorkArea.Width-12), MinWidth = 410,
                Height = Math.Min(showImages ? 570 : 430,SystemParameters.WorkArea.Height-12), MinHeight = showImages ? 370 : 260,
                Content = panel
            };
            dialog.Loaded += delegate { box.ScrollToEnd(); };
            return dialog;
        }

        private void ShowHistory() { HistoryWindow().ShowDialog(); }

        private async Task InspectRecovery()
        {
            D.Rectangle area;
            using (var frame = Desktop.Snapshot(target,out area))
            {
                string report = await Task.Run(delegate {
                    var finder = new PotionFinder();
                    D.Point point,knob,end;
                    D.Rectangle row,confirmation;
                    if (finder.FindOverflow(frame,out confirmation))
                        return confirmation.IsEmpty ? "회복량 초과 창 판독 불가  ·  문구와 버튼을 확인하세요." :
                            "최대 회복량 초과 창 확인  ·  사용 버튼 인식  ·  클릭하지 않았습니다.";
                    string notice = !canReadKorean ? "한국어 OCR 없음" : new KoreanOcr().Insufficient(frame) ?
                        "부족 문구 있음" : "부족 문구 없음";
                    bool bar = finder.FindBar(frame,out point);
                    string item = "중급 물약 칸 없음";
                    if (finder.FindRow(frame,out row))
                    {
                        item = !finder.FindSlider(frame,row,out knob,out end) ? "수량 막대 확인 필요" :
                            finder.IsMaximum(frame,row) && finder.FindUse(frame,row,out point) ?
                            "중급 최대 · 사용 가능" : "중급 물약 칸 확인";
                    }
                    return notice + "  ·  " + (bar ? "기운 표시 있음" : "기운 표시 없음") + "  ·  " + item;
                });
                if (Desktop.Bounds(target) != area) throw new InvalidOperationException("대상 창의 위치가 바뀌었습니다. 다시 확인해 주세요.");
                Message(report,false);
                UI<TextBlock>("Hint").Text = "화면만 확인했습니다. 닫힌 물약 창이나 표시되지 않은 알림은 감지하지 않습니다.";
            }
        }
    }
}

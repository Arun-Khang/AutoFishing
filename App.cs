using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using D = System.Drawing;
using DI = System.Drawing.Imaging;
using WF = System.Windows.Forms;

[assembly: AssemblyTitle("당신이 잠든 사이에")]
[assembly: AssemblyProduct("당신이 잠든 사이에")]
[assembly: AssemblyVersion("1.22.0.0")]
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

namespace PointKey
{
    internal static class Program
    {
        [STAThread]
        static void Main()
        {
            try
            {
                WF.Application.EnableVisualStyles();
                WF.Application.SetCompatibleTextRenderingDefault(false);
                var application = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
                var controller = new Controller();
                application.Run(controller.Main);
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.GetBaseException().Message, "당신이 잠든 사이에", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }

    internal sealed partial class Controller
    {
        public readonly Window Main;
        private readonly ComboBox targets, accuracy;
        private readonly TextBox limit;
        private readonly List<D.Point> points = new List<D.Point>();
        private D.Size client;
        private Target target;
        private bool changing, listening, busy, hotkey, higherTarget;
        private const int StopId = 2127;
        private IntPtr handle;
        private Engine running;
        private StopOverlay overlay;
        private bool abort;
        private Key manualKey = Key.A;
        private string count = "10", seconds = "600";
        private IMatcher matcher;
        private D.Size markSize;
        private readonly Queue<string> history = new Queue<string>();
        private readonly DispatcherTimer ticker = new DispatcherTimer();
        private const string Title = "당신이 잠든 사이에  ·  1.22";

        public Controller()
        {
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("Main.xaml"))
                Main = (Window)XamlReader.Load(s);
            Rect work = SystemParameters.WorkArea;
            double zoom = Math.Min(1, Math.Min((work.Height-12)/Main.Height, (work.Width-12)/Main.Width));
            Main.Width *= zoom; Main.Height *= zoom;
            Main.SourceInitialized += delegate {
                handle = new WindowInteropHelper(Main).Handle;
                HwndSource.FromHwnd(handle).AddHook(HotKey);
            };
            Main.Closing += OnClosing;
            Main.PreviewKeyDown += Keys;
            Main.Deactivated += delegate { if (listening) EndKey(); if (selectingStop) EndStop(); };
            Main.StateChanged += delegate {
                if (busy && running != null && Main.WindowState == WindowState.Normal) Cancel();
            };
            targets = UI<ComboBox>("Targets");
            accuracy = UI<ComboBox>("Accuracy");
            accuracy.ItemsSource = new [] { "80%", "85%", "90%", "95%", "100%" };
            limit = UI<TextBox>("Limit");
            limit.GotKeyboardFocus += delegate { limit.SelectAll(); };
            limit.PreviewTextInput += delegate(object sender, TextCompositionEventArgs e) {
                foreach (char c in e.Text) if (c < '0' || c > '9') e.Handled = true;
            };
            using (var tile = Samples.SkillSquare()) UI<Image>("SquarePreview").Source = ToImage(tile);
            UI<Button>("Elevate").Click += delegate { RestartWithConsent(); };
            Options();
            BuiltIn();
            targets.SelectionChanged += delegate { if (!changing) SelectTarget(targets.SelectedItem as Target); };
            UI<Button>("Refresh").Click += delegate { Reload(); };
            UI<Button>("Pick").Click += async delegate { await Act("points"); };
            UI<Button>("Clear").Click += delegate { points.Clear(); UpdateMap(); Update(); };
            UI<Button>("SetKey").Click += delegate {
                listening = true; UI<Button>("SetKey").Content = "키를 누르세요   ·   Esc 취소";
                UI<Button>("SetKey").Focus();
            };
            UI<Button>("SetKey").LostKeyboardFocus += delegate { if (listening) EndKey(); };
            UI<RadioButton>("Linked").Checked += delegate { KeyMode(); };
            UI<RadioButton>("Manual").Checked += delegate { KeyMode(); };
            UI<RadioButton>("ByTime").Checked += delegate {
                count = limit.Text; limit.Text = seconds; UI<TextBlock>("Unit").Text = "초";
                UI<TextBlock>("LimitHint").Text = "시작 집계 이후 낚시 대기 시간도 포함합니다.";
            };
            UI<RadioButton>("ByCount").Checked += delegate {
                seconds = limit.Text; limit.Text = count; UI<TextBlock>("Unit").Text = "회";
                UpdateLimitHint();
            };
            UI<Button>("DefaultMark").Click += delegate { BuiltIn(); Update(); };
            UI<Button>("Preflight").Click += async delegate { await Act("preflight"); };
            UI<Button>("History").Click += delegate { ShowHistory(); };
            UI<Button>("Crop").Click += async delegate { await Act("crop"); };
            UI<Button>("LoadImage").Click += delegate { Import(); };
            UI<Button>("Test").Click += async delegate { await Act("test"); };
            UI<Button>("Run").Click += async delegate { await Act("run"); };
            UI<Button>("Guide").Click += delegate { Guide(); };
            ticker.Interval = TimeSpan.FromMilliseconds(250);
            ticker.Tick += delegate {
                if (running == null) return;
                Main.Title = string.Format("당신이 잠든 사이에  ·  {0}  ·  {1} 중단",running.State,Label(stopKey));
                if (overlay == null || !running.FishingStarted) return;
                var live = running.Meters;
                if (live == null) overlay.SetLive(null,0,null,null,null,false,false,D.Rectangle.Empty);
                else overlay.SetLive(running.State,running.Elapsed/1000,
                    live.Energy,live.Consumed,live.Gained,live.EnergyStale,live.CrystalsStale,live.Panel);
            };
            Reload();
            string[] args = Environment.GetCommandLineArgs();
            uint pid;
            if (args.Length == 3 && args[1] == "--select" && uint.TryParse(args[2],out pid))
                foreach (Target win in targets.Items)
                    if (win.Pid == pid) { targets.SelectedItem = win; break; }
        }

        // The production manifest requests elevation on launch. Keep the button
        // as a fallback for locally hosted or custom builds.
        // No settings, input commands or file names are accepted from the old instance.
        private void RestartWithConsent()
        {
            if (busy || target == null || !Desktop.NeedsElevation(target)) { Reload(); return; }
            try
            {
                var info = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = Assembly.GetExecutingAssembly().Location,
                    Arguments = "--select " + target.Pid.ToString(CultureInfo.InvariantCulture),
                    UseShellExecute = true, Verb = "runas"
                };
                using (var other = System.Diagnostics.Process.Start(info))
                    if (other != null) Main.Close();
            }
            catch (Win32Exception ex)
            {
                Message(ex.NativeErrorCode == 1223 ? "권한 변경을 취소했습니다. 키를 보내지 않았습니다." : ex.Message, true);
            }
        }

        private T UI<T>(string name) where T : FrameworkElement { return (T)Main.FindName(name); }
        private bool CenterSignal
        {
            get
            {
                return target != null && (string.Equals(target.Name,"LOSTARK",StringComparison.OrdinalIgnoreCase) ||
                    target.Title.StartsWith("LOST ARK (",StringComparison.OrdinalIgnoreCase));
            }
        }

        private bool Linked { get { return UI<RadioButton>("Linked").IsChecked == true; } }
        private static Brush Paint(string value) { return new SolidColorBrush((Color)ColorConverter.ConvertFromString(value)); }
        private static BitmapImage ToImage(D.Bitmap image)
        {
            using (var stream = new MemoryStream())
            {
                image.Save(stream, DI.ImageFormat.Png); stream.Position = 0;
                var bmp = new BitmapImage();
                bmp.BeginInit(); bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.StreamSource = stream; bmp.EndInit(); bmp.Freeze();
                return bmp;
            }
        }

        private void Reload()
        {
            var windows = Desktop.ListWindows();
            var previous = windows.Find(t => t.SameAs(target));
            changing = true;
            targets.ItemsSource = windows;
            targets.SelectedItem = previous;
            changing = false;
            SelectTarget(previous);
            if (windows.Count == 0) Message("대상 프로그램을 연 다음 새로 고침을 눌러 주세요.", false);
        }

        private void SelectTarget(Target next)
        {
            if (next == null || !next.SameAs(target))
            {
                points.Clear(); client = D.Size.Empty;
            }
            target = next;
            higherTarget = Desktop.NeedsElevation(target);
            targets.ToolTip = target == null ? null : target.Label;
            UI<TextBlock>("Prompt").Visibility = target == null ? Visibility.Visible : Visibility.Collapsed;
            UpdateMap(); Update();
        }

        private void Message(string value, bool error)
        {
            var label = UI<TextBlock>("Message");
            label.Text = value; label.ToolTip = value;
            label.Foreground = Paint(error ? "#AB401F" : "#11233E");
        }

        private void UpdateLimitHint()
        {
            if (UI<RadioButton>("ByCount").IsChecked != true) return;
            UI<TextBlock>("LimitHint").Text = CenterSignal && canReadKorean
                ? "설정한 반복 횟수에 도달하면 자동으로 종료합니다."
                : "두 번의 키 입력을 한 번의 반복으로 봅니다.";
        }

        private void Update()
        {
            UpdateLimitHint();
            UI<CheckBox>("CastClick").IsEnabled = CenterSignal && canReadKorean;
            var retry = UI<TextBlock>("RetryHint");
            retry.Text = CenterSignal
                ? (canReadKorean ? "실패 3초  ·  결과 미확인 20초" : "결과 미확인 시 20초 후 재시도")
                : (canReadKorean ? "실패 시 3초 후 재시도" : "재시도에 한국어 OCR 필요");
            retry.ToolTip = CenterSignal ? "느낌표와 결과 문구를 확인하지 못하면 던진 뒤 20초에 다른 위치로 다시 던집니다." : null;
            UI<TextBlock>("AreaHint").Text = CenterSignal ? "게임 창 중앙만 감지" : target == null ? "인식 기준" : "던진 위치 주변 감지";
            UI<Button>("Pick").ToolTip = CenterSignal ? "던질 곳을 3~5곳 지정하세요. 민트색 사각형은 게임 창 중앙의 감지 범위입니다." :
                "선택한 점에 마우스를 올려 감지 범위를 미리 확인하세요.";
            bool ready = !higherTarget && target != null && points.Count >= 3;
            UI<Button>("Run").Visibility = higherTarget ? Visibility.Collapsed : Visibility.Visible;
            UI<Button>("Elevate").Visibility = higherTarget ? Visibility.Visible : Visibility.Collapsed;
            UI<Button>("Run").IsEnabled = ready;
            UI<Button>("Clear").IsEnabled = points.Count > 0;
            UI<Button>("Preflight").IsEnabled = target != null;
            UI<Button>("CheckRecovery").IsEnabled = UI<Button>("Test").IsEnabled = UI<Button>("Crop").IsEnabled = UI<Button>("Pick").IsEnabled = target != null;
            UI<Button>("Pick").Content = points.Count > 0 ? "위치 수정" : "위치 지정";
            UI<TextBlock>("StateLabel").Text = ready ? "시작 가능" : "설정 대기";
            UI<Border>("StatePill").Background = Paint(ready ? "#D7F3ED" : "#E2EAF1");
            UI<System.Windows.Shapes.Ellipse>("StateDot").Fill = Paint(ready ? "#087E76" : "#71869B");
            UI<TextBlock>("Hint").Text = Hint;
            UI<TextBlock>("Hint").ToolTip = null;
            if (higherTarget)
            {
                UI<TextBlock>("StateLabel").Text = "권한 확인";
                UI<Border>("StatePill").Background = Paint("#FFEDCE");
                UI<System.Windows.Shapes.Ellipse>("StateDot").Fill = Paint("#B36816");
                Message("대상 창만 관리자 권한입니다. 위치 지정 전에 권한을 맞춰 주세요.",true);
                UI<TextBlock>("Hint").Text = "‘관리자로 다시 열기’를 누르면 Windows가 승인을 요청하며 설정은 초기화됩니다.";
                return;
            }
            Message(target == null ? "대상 창을 선택해 주세요." : !ready ? "위치 지정 버튼을 눌러 3~5곳을 선택해 주세요." :
                Linked ? "사전 점검 후 " + Label(manualKey) + " 키로 낚시를 시작합니다." : "직접 지정한 " + Label(manualKey) + " 키를 사용합니다.", false);
        }

        private void UpdateMap()
        {
            var map = UI<Canvas>("Map"); map.Children.Clear();
            UI<TextBlock>("PointCount").Text = points.Count + " / 5곳";
            UI<StackPanel>("EmptyMap").Visibility = points.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            map.Visibility = points.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            for (int i = 0; i < points.Count; ++i)
            {
                D.Point p = points[i];
                var badge = new Border { Width=24, Height=24, Background=Paint("#087E76"), CornerRadius=new CornerRadius(12),
                    BorderBrush=Brushes.White, BorderThickness=new Thickness(1), ToolTip=string.Format("{0}번   X {1}   Y {2}",i+1,p.X,p.Y),
                    Child=new TextBlock { Text=(i+1).ToString(), Foreground=Brushes.White, FontSize=12, FontWeight=FontWeights.Bold,
                        HorizontalAlignment=HorizontalAlignment.Center, VerticalAlignment=VerticalAlignment.Center } };
                Canvas.SetLeft(badge, (map.Width-24)*p.X/client.Width);
                Canvas.SetTop(badge, (map.Height-24)*p.Y/client.Height);
                map.Children.Add(badge);
            }
        }

        private void ApplyMark(D.Bitmap img, string name, bool builtIn)
        {
            if (img.Width < 8 || img.Height < 8 || img.Width > 1024 || img.Height > 1024)
                throw new InvalidOperationException("가로와 세로가 각각 8~1,024픽셀인 이미지를 선택해 주세요.");
            IMatcher next = builtIn ? (IMatcher)new Exclamation(img) : new TemplateMatcher(img);
            UI<Image>("Mark").Source = ToImage(img);
            UI<Image>("Mark").ToolTip = name + "   ·   " + img.Width + " × " + img.Height;
            UI<TextBlock>("MarkName").Text = name;
            UI<Button>("DefaultMark").IsEnabled = !builtIn;
            matcher = next; markSize = img.Size; accuracy.SelectedIndex = 3;
        }

        private void BuiltIn() { using (var b = Samples.Mark()) ApplyMark(b,"금색 느낌표",true); }

        private void Import()
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Filter="이미지 파일|*.png;*.jpg;*.jpeg;*.bmp", Title="추가 입력 이미지 선택" };
            if (dialog.ShowDialog(Main) != true) return;
            try
            {
                using (var bmp = new D.Bitmap(dialog.FileName)) ApplyMark(bmp,Path.GetFileName(dialog.FileName),false);
                Update();
            }
            catch (Exception e) { Message(e is OutOfMemoryException ? "지원되는 이미지 파일을 열어 주세요." : e.Message,true); }
        }

        private void KeyMode()
        {
            EndKey();
            UI<Border>("LinkedPreview").Visibility = Linked ? Visibility.Visible : Visibility.Collapsed;
            UI<TextBlock>("KeyHint").Text = Linked ? "아이콘이 없으면 B를 한 번 누르고 3초 후 다시 찾습니다." : "아이콘을 찾지 않고 선택한 키로 실행합니다.";
            Update();
        }

        private static string Label(Key k)
        {
            if (k >= Key.D0 && k <= Key.D9) return ((int)k-(int)Key.D0).ToString();
            return k == Key.Return ? "Enter" : k==Key.PageUp ? "PageUp" : k==Key.PageDown ? "PageDown" : k.ToString();
        }
        private void EndKey()
        {
            listening = false; UI<Button>("SetKey").Content = Label(manualKey) + "   ·   눌러서 변경";
        }

        private async void Keys(object sender, KeyEventArgs e)
        {
            Key k = e.Key == Key.System ? e.SystemKey : e.Key;
            if (busy) { if (k == stopKey && !e.IsRepeat) Cancel(); return; }
            if (listening || selectingStop)
            {
                e.Handled = true;
                if (!e.IsRepeat) SetSelectedKey(k);
            }
            else if (k == Key.F8 && !e.IsRepeat && Keyboard.Modifiers == ModifierKeys.None)
            {
                e.Handled = true;
                if (higherTarget) { Update(); return; }
                if (UI<Button>("Run").IsEnabled) await Act("run");
                else Message("대상 창과 입력 위치를 먼저 지정해 주세요.",true);
            }
        }

        private void Cancel() { abort = true; if (running != null) running.Stop(); }
        private IntPtr HotKey(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
        {
            if (msg == 0x0312 && w.ToInt32() == StopId) { handled = true; Cancel(); }
            return IntPtr.Zero;
        }
        private void OnClosing(object sender, CancelEventArgs e)
        {
            if (busy) { Cancel(); e.Cancel = true; }
        }

        private async Task FocusTarget(bool minimize)
        {
            Desktop.Activate(target);
            if (minimize) Main.WindowState = WindowState.Minimized;
            else Main.Hide();
            for (int i = 0; i < 25 && !Desktop.IsActive(target) && !abort; ++i) await Task.Delay(40);
            if (abort) return;
            if (!Desktop.IsActive(target))
                throw new InvalidOperationException("대상 창을 활성화할 수 없습니다. 창을 직접 열어 둔 뒤 다시 시도해 주세요.");
            await Task.Delay(330);
            Desktop.DwmFlush();
        }

        private void Pick(bool crop)
        {
            D.Rectangle area;
            using (var image = Desktop.Snapshot(target, out area))
            using (var picker = new Picker(image, area.Location, crop, area.Size == client ? points : null, markSize, CenterSignal))
            {
                if (picker.ShowDialog() != WF.DialogResult.OK) return;
                if (crop)
                {
                    using (var b = image.Clone(picker.Crop, DI.PixelFormat.Format32bppRgb)) ApplyMark(b, "캡처한 이미지",false);
                }
                else
                {
                    points.Clear(); points.AddRange(picker.Points); client = area.Size;
                    UpdateMap();
                }
                Update();
            }
        }

        private string InspectPoints(D.Rectangle area)
        {
            if (points.Count == 0) return null;
            if (area.Size != client) return "창 크기가 바뀌었습니다. 위치를 다시 지정하세요.";
            var bad = new List<string>();
            string reason = null;
            for (int i=0; i<points.Count; ++i)
            {
                var p = new D.Point(area.X + points[i].X, area.Y + points[i].Y);
                string problem = Desktop.PointProblem(target,p);
                if (problem == null) continue;
                if (reason == null) reason = problem;
                bad.Add((i+1).ToString());
            }
            if (bad.Count != 0) return string.Join(", ",bad) + "번 위치 확인  ·  " + reason;
            return "위치 " + points.Count + "곳 가림 없음  ·  실제 마우스 이동과 키 입력은 생략했습니다.";
        }

        private async Task Test(int threshold)
        {
            bool linked = Linked;
            string manual = Label(manualKey);
            D.Rectangle area;
            using (var frame = Desktop.Snapshot(target, out area))
            {
                string mark = null, key = manual;
                var zones = new List<D.Rectangle>();
                if (CenterSignal) zones.Add(Engine.CenterArea(area.Size,markSize));
                else if (area.Size == client)
                    foreach (D.Point p in points) zones.Add(Engine.FishingArea(area.Size,p,markSize));
                bool failed = false;
                bool game = CenterSignal;
                FishingOutcome outcome = FishingOutcome.None;
                await Task.Run(delegate {
                    D.Rectangle hit;
                    mark = zones.Count == 0 ? "위치 지정 후 이미지 확인 가능" : "추가 입력 이미지 없음";
                    foreach (var zone in zones)
                    using (var part = zone.Size == frame.Size ? null : frame.Clone(zone, DI.PixelFormat.Format32bppRgb))
                    {
                        var gold = matcher as Exclamation;
                        if (!(gold != null ? gold.TryFind(part ?? frame, threshold,area.Height,out hit)
                                           : matcher.TryFind(part ?? frame, threshold,out hit))) continue;
                        hit.Offset(zone.Location);
                        if (!Desktop.BelongsTo(target,new D.Point(area.Left+hit.Left+hit.Width/2,area.Top+hit.Top+hit.Height/2))) continue;
                        mark = "추가 입력 이미지 있음";
                        break;
                    }
                    if (canReadKorean)
                    {
                        outcome = new OutcomeReader(game).Find(frame,out hit);
                        if (!hit.IsEmpty && !Desktop.BelongsTo(target,new D.Point(
                            area.Left+hit.Left+hit.Width/2,area.Top+hit.Top+hit.Height/2)))
                            outcome = FishingOutcome.None;
                    }
                    try
                    {
                        if (linked && !SkillCheck.TryVerifyTwice(target,frame,delegate { return false; }))
                        {
                            key = "낚시 아이콘을 찾지 못했습니다. 인식 테스트에서는 B 키를 누르지 않습니다.";
                            failed = true;
                        }
                    }
                    catch (InvalidOperationException e) { key = e.Message; failed = true; }
                });
                Message(failed ? key : (linked ? "아이콘 감지  ·  " : "") +
                    "지정 키 " + key + "  ·  " + mark,failed);
                string diagnosis = InspectPoints(Desktop.Bounds(target));
                var hint = UI<TextBlock>("Hint");
                hint.Text = higherTarget ? "실행 전에 ‘관리자로 다시 열기’로 대상 창과 권한을 맞추세요." :
                    diagnosis ?? (failed ? "테스트 결과  ·  " + mark : "테스트 중에는 키를 누르지 않습니다.");
                if (canReadKorean) hint.Text = (outcome == FishingOutcome.GreatSuccess ? "길드 미션 달성 감지" :
                    outcome == FishingOutcome.Failure ? "실패 문구 감지" : "결과 문구 없음") + "  ·  " + hint.Text;
                hint.ToolTip = hint.Text;
            }
        }


        private async Task Act(string action)
        {
            if (busy || target == null) return;
            bool run = action == "run";
            bool only = action == "preflight";
            var report = (only || run) ? new Preflight() : null;
            bool timed = UI<RadioButton>("ByTime").IsChecked == true;
            int n = 0;
            if (run && (!int.TryParse(limit.Text,NumberStyles.None,CultureInfo.InvariantCulture,out n) || n < 1 ||
                n > (timed ? 86400 : 999999)))
            {
                Message(timed ? "실행 시간은 1~86,400초 사이의 정수로 입력해 주세요." : "반복 횟수는 1~999,999회 사이의 정수로 입력해 주세요.",true);
                limit.Focus(); limit.SelectAll(); return;
            }
            int threshold = 80 + accuracy.SelectedIndex*5;
            int stopVk = KeyInterop.VirtualKeyFromKey(stopKey);
            Engine completed = null;
            string runError = null;
            System.Threading.Mutex session = null;
            bool ocr = canReadKorean;
            busy = true; abort = false;
            try
            {
                if (report != null)
                {
                    if (!Desktop.IsElevated())
                        report.Fail(Preflight.Admin,"관리자 권한으로 다시 실행하세요.");
                    report.Set(Preflight.Admin,CheckState.Pass,"관리자로 실행 중");
                    if (points.Count < 3 || points.Count > 5)
                        report.Fail(Preflight.Points,"위치 지정에서 3~5곳을 선택하세요.");
                    if (manualKey == stopKey || stopVk == 0)
                        report.Fail(Preflight.Stop,"낚시 키와 다른 중단 키를 지정하세요.");
                    if (markSize.Width > client.Width || markSize.Height > client.Height)
                        report.Fail(Preflight.Window,"인식 이미지가 대상 창보다 큽니다.");
                    bool first;
                    session = new System.Threading.Mutex(false,@"Local\NightFishing_Run_" + target.Handle.ToInt64(),out first);
                    if (!first) report.Fail(Preflight.Window,"다른 실행 창에서 이 대상에 입력하고 있습니다.");
                    for (int i=0; i<150 && (Desktop.Down(0x77) || Desktop.Down(stopVk)) && !abort; ++i)
                        await Task.Delay(20);
                    if (abort) return;
                    if (Desktop.Down(0x77) || Desktop.Down(stopVk))
                        report.Fail(Preflight.Stop,"시작 키와 중단 키를 놓은 뒤 다시 시도하세요.");
                    hotkey = Desktop.RegisterHotKey(handle,StopId,0x4000,(uint)stopVk);
                    if (!hotkey) report.Fail(Preflight.Stop,Label(stopKey) + " 등록 실패 · 다른 중단 키를 선택하세요.");
                    report.Set(Preflight.Stop,CheckState.Pass,Label(stopKey) + " 등록 완료");
                    Message("사전 점검 중",false);
                }
                UI<TextBlock>("Hint").Text = Hint;
                UI<TextBlock>("Hint").ToolTip = null;
                await FocusTarget(report != null);
                if (abort) { Message("시작 전에 정지했습니다.",false); return; }
                if (action == "recovery") { await InspectRecovery(); return; }
                if (action == "test") { await Test(threshold); return; }
                if (report == null) { Pick(action == "crop"); return; }

                overlay = new StopOverlay(target.Handle,Label(stopKey));
                overlay.Show();
                ocr = canReadKorean && await Task.Run(delegate {
                    try
                    {
                        // Check that the OCR engine can actually process a bitmap on this worker.
                        return new KoreanOcr().Recognize(new byte[96*36],96,36) != null;
                    }
                    catch (Exception) { return false; }
                });
                if (abort) { Message("사전 점검을 중단했습니다.",false); return; }
                bool gameMark = matcher is Exclamation && CenterSignal;
                var engine = new Engine(target,client,points.ToArray(),KeyInterop.VirtualKeyFromKey(manualKey),
                    timed ? 0 : n, timed ? n*1000L : 0, matcher,threshold,Linked,stopVk,AutoRefill && ocr,
                    ocr,markSize,gameMark ? 2000 : 800,CenterSignal,trackSession: CenterSignal);
                engine.ClickCastAfterSearch = CenterSignal && !only && UI<CheckBox>("CastClick").IsChecked == true;
                running = engine;
                engine.ConfigurePreflight(report,only,delegate(Preflight result) {
                    Main.Dispatcher.Invoke(new Action(delegate { overlay.SetPreflight(result); }));
                },3000);
                ticker.Start();
                await Task.Run((Action)engine.Run);
                Message(engine.Cancelled ? "사용자가 정지했습니다." : only ? "사전 점검을 마쳤습니다." :
                    timed ? "설정한 시간이 지났습니다." : "설정한 반복 횟수에 도달했습니다.",false);
            }
            catch (Exception e)
            {
                runError = e.GetBaseException().Message;
                if (report != null && !report.Blocked && (running == null || !running.FishingStarted))
                    report.Set(Preflight.Window,CheckState.Fail,runError);
                Message(runError,true);
            }
            finally
            {
                if (session != null) session.Dispose();
                if (overlay != null) { overlay.Dispose(); overlay = null; }
                ticker.Stop();
                if (hotkey) { Desktop.UnregisterHotKey(handle,StopId); hotkey=false; }
                if (report != null)
                {
                    foreach (var row in report.Lines()) history.Enqueue(DateTime.Now.ToString("HH:mm:ss.fff") + "    " + row);
                    UI<TextBlock>("Hint").Text = report.Blocked ? "시작하지 않았습니다. 점검 결과를 확인해 주세요." :
                        "사전 점검  ·  주의 " + report.Warnings + "건  ·  세부 내용은 입력 기록에서 확인하세요.";
                }
                if (running != null)
                {
                    completed = running;
                    foreach (string entry in running.History) history.Enqueue(entry);
                    if (running.FishingStarted)
                    {
                        var hint = UI<TextBlock>("Hint");
                        var totals = running.Totals;
                        string details = string.Format("보충 {0}회  ·  {1} 키 {2}번  ·  {3:0.0}초",
                            running.Refills,Label(KeyInterop.KeyFromVirtualKey(running.Key)),running.Total,running.Elapsed/1000.0);
                        hint.Text = totals == null ? details : ResultHint(totals);
                        hint.ToolTip = totals == null ? details : totals.EnergyLine + "\n" + totals.CrystalLine;
                        RememberSamples(running);
                        history.Enqueue(DateTime.Now.ToString("HH:mm:ss.fff") + "    실행 종료  ·  " + details);
                    }
                    running=null;
                }
                while (history.Count > 300) history.Dequeue();
                Main.Title=Title;
                if (!Main.IsVisible) Main.Show();
                if (Main.WindowState == WindowState.Minimized) Main.WindowState = WindowState.Normal;
                Main.Activate();
                busy=false;
            }
            if (report != null && (completed == null || !completed.FishingStarted))
                PreflightView.Show(Main,report,runError,abort || (completed != null && completed.Cancelled));
            else if (completed != null && completed.Totals != null && completed.HasMeasurements)
                RunSummary.Show(Main,completed.Totals,completed.Refills,
                    completed.Elapsed,completed.Cancelled,runError);
        }

        internal static string ResultHint(SessionTotals totals)
        {
            int? gain = totals.LatestGain;
            string label = totals.Provisional ? "결정 변동 (마지막 확인)" : gain < 0 ? "결정 변동" : "결정 획득";
            return "기운 소모 " + SessionTotals.Number(totals.Consumed) + "  ·  " + label + " " +
                (gain > 0 ? "+" : "") + SessionTotals.Number(gain);
        }

        private void Guide()
        {
            MessageBox.Show(Main,
                "1. 관리자 권한을 승인하고 대상 창을 선택하세요. ‘위치 지정’에서 3~5곳을 클릭한 뒤 Enter로 저장합니다. ‘사전 점검’은 필요하면 B와 I, 통합 검색을 사용하지만 낚시나 물약 사용은 하지 않습니다.\n\n" +
                "2. ‘아이콘 + 지정 키’가 기본입니다. 키 버튼을 눌러 낚시 키(기본 A)를 바꾸세요. 처음에 낚시 아이콘이 없으면 B를 한 번 누르고 3초 후 한 번만 다시 찾습니다. 아이콘이 확인되면 지정 키로 시작하고, 없으면 설정 창으로 돌아옵니다. ‘직접 지정’은 아이콘 확인을 생략합니다.\n\n" +
                "3. 로스트아크에서는 어느 위치에 던져도 게임 창 중앙의 민트색 사각형 안에서만 느낌표를 찾습니다. 다른 프로그램은 던진 위치를 기준으로 합니다. ‘인식 테스트’는 키 입력 없이 같은 범위를 검사합니다. 해상도를 바꾸면 위치를 다시 지정하세요. 작은 숫자가 흐리면 게임 UI를 키워 보세요.\n\n" +
                "4. 시작 버튼이나 F8을 누르면 사전 점검 결과가 3초간 표시됩니다. 주의 항목이 있어도 자동으로 시작하며 필수 항목 오류 시 멈춥니다. 다시 누를 때는 원래 위치만 사용합니다. 기본 금색 느낌표는 95%에서 물빛과 크기 변화를 보정하고 흐린 표시의 밝기 차이도 확인합니다. 로스트아크에서는 던진 뒤 1.5초부터 새 표시를 확인하고 2초가 지난 뒤에만 반응합니다. 같은 곳에서 0.06초 이상 간격으로 확인하며 반응 시한은 1.5초입니다. 정상 입력 후 7초를 기다립니다.\n\n" +
                "5. 한국어 OCR로 게임 창 전체에서 결과를 읽습니다. 로스트아크에서 느낌표를 기다리던 중 ‘길드 미션 달성’이 새로 뜨면 추가 입력 없이 7초 후 다음 위치로 이동합니다. 실패 시 3초 후, 던진 뒤 아무 결과도 확인하지 못하면 20초에 다시 던집니다. 시간 종료와 중단 키가 우선합니다.\n\n" +
                "6. 자동 보충을 켜면 ‘생명의 기운이 부족합니다.’ 알림을 Windows 한국어 OCR로 읽습니다. 중급 생명의 기운 회복물약을 최대 수량 사용합니다. ‘최대 회복량 초과’ 창이 뜨면 ‘사용’을 확인하고 남은 물약 창을 Esc로 닫습니다. 초과량을 모두 쓸 때까지 자연 회복은 멈춥니다. 결과가 불분명하면 재사용하지 않습니다. ‘보충 확인’은 화면만 검사합니다.\n\n" +
                "7. 인벤토리가 열려 있으면 그대로 사용합니다. 통합 검색은 중앙과 낚시 위치를 가리지 않게 옆에 두세요. 실행 중 현재 기운과 추정 소모량, 귀속을 뺀 결정 증감을 표시합니다. 검색 후에는 입력란 위 안내 문구를 클릭합니다. 여전히 키가 검색창에 들어가면 03의 ‘검색 후 투척 지점 클릭’을 켜세요. 게임 설정에 따라 이동이나 공격이 발생할 수 있습니다.\n\n" +
                "중단 후 ‘입력 기록’에서 집계와 입력 이유를 확인할 수 있습니다. 앱을 닫으면 기록이 사라집니다.",
                "당신이 잠든 사이에 사용법", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }
}

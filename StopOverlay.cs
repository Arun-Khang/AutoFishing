using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace PointKey
{
    // An independent layered popup. It never owns the target or takes focus.
    internal sealed class StopOverlay : NativeWindow, IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct Rect { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct Blend { public byte Op, Flags, Alpha, Format; }

        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
        [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr window, out Rect rect);
        [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr window, ref Point point);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(Point point, uint flags);
        [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr monitor, int kind, out uint x, out uint y);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hgt, uint flags);
        [DllImport("user32.dll")] private static extern bool UpdateLayeredWindow(IntPtr h, IntPtr screen, ref Point dest, ref Size size,
            IntPtr memory, ref Point src, uint colorKey, ref Blend blend, uint flags);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
        [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);

        private const int Layered = 0x80000, Transparent = 0x20, ToolWindow = 0x80, NoActivate = 0x08000000;
        private readonly IntPtr target;
        private readonly string key;
        private readonly Timer timer = new Timer { Interval = 75 };
        private bool visible, disposed;
        private Size size;
        private Point position;
        private float scale;
        private Preflight report;
        private const int ReportWidth = 490, ReportHeight = 342;
        private const int LiveWidth = 836, LiveHeight = 68, NarrowWidth = 450, NarrowHeight = 124;
        private string liveState;
        private long elapsed;
        private int completed, failed;
        private int? current, spent, net;
        private bool oldEnergy, oldCrystals, narrow;
        private Rectangle reserved;

        public StopOverlay(IntPtr targetWindow, string stopKeyText)
        {
            target = targetWindow;
            key = stopKeyText;
            timer.Tick += RefreshPosition;
        }

        public void Show()
        {
            if (disposed || target == IntPtr.Zero) return;
            if (Handle == IntPtr.Zero)
                CreateHandle(new CreateParams {
                    Style = unchecked((int)0x80000000), // WS_POPUP, initially hidden
                    ExStyle = Layered | Transparent | ToolWindow | NoActivate,
                    Caption = "중단하려면 " + key + " 입력"
                });
            RefreshPosition(null, EventArgs.Empty);
            timer.Start();
        }

        internal void SetPreflight(Preflight value)
        {
            if (disposed) return;
            report = value;
            scale = 0;
            RefreshPosition(null,EventArgs.Empty);
        }

        // Called on the UI thread. Comparing the raw values keeps the 250 ms
        // polling tick allocation-free while the numbers and state are unchanged.
        internal void SetLive(string state, long elapsedSeconds, int cycles, int failures,
            int? energy, int? consumed, int? gained, bool energyStale, bool crystalsStale, Rectangle avoid)
        {
            if (disposed) return;
            if (state == "이미지 대기") state = "입질 대기 중";
            bool changed = state != liveState || elapsedSeconds != elapsed || completed != cycles ||
                failed != failures || energy != current || consumed != spent || gained != net ||
                energyStale != oldEnergy || crystalsStale != oldCrystals;
            if (!changed && avoid == reserved) return;
            liveState = state;
            elapsed = elapsedSeconds;
            completed = cycles;
            failed = failures;
            current = energy;
            spent = consumed;
            net = gained;
            oldEnergy = energyStale;
            oldCrystals = crystalsStale;
            reserved = avoid;
            if (report != null) return;
            if (changed) scale = 0;
            RefreshPosition(null,EventArgs.Empty);
        }

        // Prefer the upper fifth of the client. A low, single-row readout
        // fits above most panels; a narrow two-row version fits beside them.
        private static Point LivePosition(int width, int height, float dpi, Rectangle avoid,
            out float factor, out bool fold)
        {
            int pad = Math.Min((int)Math.Round(9*dpi),Math.Min(width/12,height/18));
            Rectangle edge = new Rectangle(pad,pad,width-2*pad,Math.Max(1,height/5-pad));
            Rectangle room = edge;
            if (!avoid.IsEmpty)
            {
                avoid.Inflate(3,3);
                if (avoid.IntersectsWith(edge))
                {
                    int before = avoid.Left-edge.Left, after = edge.Right-avoid.Right;
                    int side = Math.Max(0,Math.Max(before,after));
                    var beside = new Rectangle(before>=after ? pad : avoid.Right,pad,side,edge.Height);
                    var above = new Rectangle(pad,2,edge.Width,Math.Max(0,avoid.Top-2));
                    var below = new Rectangle(pad,height-height/5,edge.Width,height/5-2);
                    below.Intersect(new Rectangle(0,avoid.Bottom,width,Math.Max(0,height-avoid.Bottom)));
                    room = ReadoutScale(above,dpi,out fold) >= ReadoutScale(beside,dpi,out fold) ? above : beside;
                    if (ReadoutScale(room,dpi,out fold) < Math.Min(.72f*dpi,ReadoutScale(below,dpi,out fold)))
                        room = below;
                    if (room.Width < 8 || room.Height < 2) room = edge;
                }
            }
            factor = ReadoutScale(room,dpi,out fold);
            int w = (int)Math.Round((fold ? NarrowWidth : LiveWidth)*factor);
            int h = (int)Math.Round((fold ? NarrowHeight : LiveHeight)*factor);
            int y = room.Top >= height/2 ? Math.Max(room.Top,height-pad-h) :
                Math.Min(room.Bottom-h,Math.Max(room.Top,pad));
            return new Point(Math.Max(room.Left,Math.Min(room.Right-w,(width-w)/2)),y);
        }

        private static float ReadoutScale(Rectangle area, float dpi, out bool fold)
        {
            float wide = Math.Min(dpi,Math.Min(area.Width/(float)LiveWidth,area.Height/(float)LiveHeight));
            float small = Math.Min(dpi,Math.Min(area.Width/(float)NarrowWidth,area.Height/(float)NarrowHeight));
            fold = small > wide*1.18f;
            return fold ? small : wide;
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x84) { m.Result = new IntPtr(-1); return; } // HTTRANSPARENT
            if (m.Msg == 0x21) { m.Result = new IntPtr(3); return; }  // MA_NOACTIVATE
            base.WndProc(ref m);
        }

        private void Hide()
        {
            if (visible) SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0, 0x97); // hide, no activation or z-order change
            visible = false;
        }

        private void RefreshPosition(object sender, EventArgs args)
        {
            if (disposed || Handle == IntPtr.Zero) return;
            Rect client;
            Point top = Point.Empty;
            if (GetForegroundWindow() != target || !IsWindowVisible(target) || IsIconic(target) ||
                !GetClientRect(target, out client) || !ClientToScreen(target, ref top) ||
                client.Right < 100 || client.Bottom < 44)
            {
                Hide();
                return;
            }
            top.X += client.Right / 2;
            uint dpiX, dpiY;
            float s = GetDpiForMonitor(MonitorFromPoint(top, 2), 0, out dpiX, out dpiY) == 0 ? dpiX / 96f : 1f;
            bool summary = report != null;
            bool live = !summary && liveState != null;
            bool fold = false;
            Point next = Point.Empty;
            if (live)
            {
                next = LivePosition(client.Right,client.Bottom,s,reserved,out s,out fold);
                next.Offset(top.X-client.Right/2,top.Y);
            }
            else s = Math.Min(s,summary
                ? Math.Min((client.Right - 8) / (float)ReportWidth, (client.Bottom - 8) / (float)ReportHeight)
                : Math.Min((client.Right - 8) / 230f, client.Bottom / 65f));
            bool render = s != scale || fold != narrow;
            using (Bitmap image = !render ? null : summary ? DrawReport(report,key,s) :
                live ? DrawLive(s,fold) : Draw(key,s))
            {
                if (render) size = image.Size;
                if (!live) next = new Point(top.X - size.Width/2,top.Y + (summary
                    ? (client.Bottom-size.Height)/2 : (int)Math.Round(10*s)));
                if (render)
                {
                    if (!Present(image, next)) { Hide(); return; }
                    scale = s;
                    narrow = fold;
                }
            }
            if (visible && !render && next == position) return;
            if (GetForegroundWindow() != target) { Hide(); return; }
            // HWND_TOPMOST with SWP_NOACTIVATE | SWP_SHOWWINDOW.
            if (!SetWindowPos(Handle, new IntPtr(-1), next.X, next.Y, size.Width, size.Height, 0x50))
            {
                Hide();
                return;
            }
            visible = true;
            position = next;
        }

        private bool Present(Bitmap image, Point dest)
        {
            IntPtr memory = CreateCompatibleDC(IntPtr.Zero);
            if (memory == IntPtr.Zero) return false;
            IntPtr dib = IntPtr.Zero, old = IntPtr.Zero;
            try
            {
                dib = image.GetHbitmap(Color.FromArgb(0));
                old = SelectObject(memory, dib);
                if (old == IntPtr.Zero) return false;
                Point src = Point.Empty;
                Size pixels = image.Size;
                Blend blend = new Blend { Alpha = 255, Format = 1 };
                return UpdateLayeredWindow(Handle, IntPtr.Zero, ref dest, ref pixels, memory, ref src, 0, ref blend, 2);
            }
            finally
            {
                if (old != IntPtr.Zero) SelectObject(memory, old);
                if (dib != IntPtr.Zero) DeleteObject(dib);
                DeleteDC(memory);
            }
        }

        private static GraphicsPath Rounded(float x, float y, float w, float h, float radius)
        {
            float d = radius * 2;
            var p = new GraphicsPath();
            p.AddArc(x, y, d, d, 180, 90);
            p.AddArc(x+w-d, y, d, d, 270, 90);
            p.AddArc(x+w-d, y+h-d, d, d, 0, 90);
            p.AddArc(x, y+h-d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        private static Bitmap DrawReport(Preflight data, string key, float s)
        {
            var image = new Bitmap((int)Math.Round(ReportWidth*s),(int)Math.Round(ReportHeight*s),PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(image))
            using (var face = Rounded(2,2,ReportWidth-4,ReportHeight-4,17))
            using (var panel = new SolidBrush(Color.FromArgb(249,14,33,56)))
            using (var mint = new SolidBrush(Color.FromArgb(103,241,204)))
            using (var muted = new SolidBrush(Color.FromArgb(190,207,227)))
            using (var amber = new SolidBrush(Color.FromArgb(255,207,125)))
            using (var coral = new SolidBrush(Color.FromArgb(255,160,140)))
            using (var line = new Pen(Color.FromArgb(75,160,196,211)))
            using (var title = new Font("Malgun Gothic",19,FontStyle.Bold,GraphicsUnit.Pixel))
            using (var label = new Font("Malgun Gothic",14,FontStyle.Bold,GraphicsUnit.Pixel))
            using (var detail = new Font("Malgun Gothic",14,GraphicsUnit.Pixel))
            using (var text = new StringFormat { LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter,
                FormatFlags = StringFormatFlags.NoWrap })
            using (var right = new StringFormat(text) { Alignment = StringAlignment.Far })
            {
                g.ScaleTransform(s,s);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.FillPath(panel,face);
                g.DrawPath(line,face);
                g.DrawString("사전 점검",title,Brushes.White,new RectangleF(19,11,165,33),text);
                g.DrawString(data.Warnings > 0 ? "주의 " + data.Warnings + "건" : "점검 완료",label,
                    data.Warnings > 0 ? amber : mint,new RectangleF(205,11,265,33),right);
                g.DrawLine(line,22,53,468,53);
                for (int i=0; i<data.Labels.Length; ++i)
                {
                    var state = data.States[i];
                    var color = state == CheckState.Pass ? mint : state == CheckState.Warning ? amber :
                        state == CheckState.Fail ? coral : muted;
                    int y = 59+28*i;
                    g.DrawString(data.Labels[i],label,Brushes.White,new RectangleF(19,y,95,28),text);
                    g.FillEllipse(color,122,y+11,6,6);
                    g.DrawString(PreflightView.Status(state),label,color,new RectangleF(132,y,58,28),text);
                    g.DrawString(data.Details[i] ?? "",detail,state == CheckState.Warning ? amber : muted,
                        new RectangleF(194,y,276,28),text);
                }
                g.DrawLine(line,22,290,468,290);
                g.DrawString("잠시 후 자동 시작",label,mint,new RectangleF(19,293,195,40),text);
                g.DrawString("중단하려면 " + key + " 입력",label,Brushes.White,new RectangleF(221,293,249,40),right);
            }
            return image;
        }

        private static void Metric(Graphics g, float x, float y, float width, string title,
            int? value, bool old, bool signed, Font label, Font number, Brush ink,
            Brush muted, Brush amber, StringFormat text)
        {
            bool stale = old && value.HasValue;
            if (stale) title = signed ? "결정 · 이전 값" : title == "현재 기운" ? "이전 기운" : "이전 소모";
            g.DrawString(title,label,stale ? amber : muted,new RectangleF(x,y,width,20),text);
            string digits = !value.HasValue ? "미확인" :
                (signed && value > 0 ? "+" : "") + value.Value.ToString("N0",CultureInfo.InvariantCulture);
            var font = !value.HasValue || digits.Length > (width > 130 ? 11 : width > 90 ? 9 : 6) ? label : number;
            g.DrawString(digits,font,!value.HasValue ? muted : stale ? amber : ink,
                new RectangleF(x,y+19,width,28),text);
        }

        private Bitmap DrawLive(float s, bool fold)
        {
            int w = fold ? NarrowWidth : LiveWidth, h = fold ? NarrowHeight : LiveHeight;
            var image = new Bitmap((int)Math.Round(w*s),(int)Math.Round(h*s),PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(image))
            using (var face = Rounded(2,2,w-4,h-4,15))
            using (var panel = new SolidBrush(Color.FromArgb(244,12,31,52)))
            using (var mint = new SolidBrush(Color.FromArgb(102,245,206)))
            using (var blue = new SolidBrush(Color.FromArgb(131,212,255)))
            using (var muted = new SolidBrush(Color.FromArgb(186,204,224)))
            using (var amber = new SolidBrush(Color.FromArgb(255,207,125)))
            using (var line = new Pen(Color.FromArgb(85,154,198,222)))
            using (var label = new Font("Malgun Gothic",12.5f,FontStyle.Bold,GraphicsUnit.Pixel))
            using (var keyFont = new Font("Malgun Gothic",14,FontStyle.Bold,GraphicsUnit.Pixel))
            using (var number = new Font("Segoe UI",19,FontStyle.Bold,GraphicsUnit.Pixel))
            using (var text = new StringFormat { LineAlignment = StringAlignment.Center,
                Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
            using (var center = new StringFormat(text) { Alignment = StringAlignment.Center })
            {
                g.ScaleTransform(s,s);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.FillPath(panel,face);
                g.DrawPath(line,face);
                int y = fold ? 8 : 10;
                g.FillEllipse(mint,19,y+7,7,7);
                float stateWidth = g.MeasureString(liveState,label).Width;
                using (var smaller = stateWidth > 143 ?
                    new Font("Malgun Gothic",Math.Max(10,12.5f*142/stateWidth),FontStyle.Bold,GraphicsUnit.Pixel) : null)
                    g.DrawString(liveState,smaller ?? label,mint,new RectangleF(29,y,146,20),text);
                string clock = string.Format(CultureInfo.InvariantCulture,"{0:00}:{1:00}:{2:00}",
                    elapsed/3600,elapsed/60%60,elapsed%60);
                g.DrawString(clock,number,Brushes.White,new RectangleF(16,y+19,150,28),text);
                g.DrawLine(line,179,y+3,179,y+43);
                Metric(g,191,y,76,"완료",completed,false,false,label,number,Brushes.White,muted,amber,text);
                Metric(g,268,y,76,"실패",failed,false,false,label,number,failed>0 ? amber : Brushes.White,muted,amber,text);
                g.DrawLine(line,345,y+3,345,y+43);

                int left = fold ? 16 : 358, row = fold ? 65 : y;
                if (fold) g.DrawLine(line,19,61,w-19,61);
                Metric(g,left,row,106,"현재 기운",current,oldEnergy,false,label,number,mint,muted,amber,text);
                Metric(g,left+110,row,107,"추정 소모",spent,oldEnergy,false,label,number,Brushes.White,muted,amber,text);
                int box = left + (fold ? 251 : 220);
                using (var card = Rounded(box,row-2,fold ? 167 : 147,52,9))
                using (var tint = new SolidBrush(Color.FromArgb(31,75,169,253)))
                    g.FillPath(tint,card);
                string caption = oldCrystals && net.HasValue ? "결정" :
                    net < 0 ? "결정 변동 · 귀속 제외" : "결정 획득 · 귀속 제외";
                Metric(g,box+8,row,137,caption,net,oldCrystals,true,label,number,blue,muted,amber,text);

                int slot = w-105;
                g.DrawString("중단",label,muted,new RectangleF(slot,y,96,20),center);
                float chip = Math.Min(93,Math.Max(40,g.MeasureString(key,keyFont).Width+13));
                using (var badge = Rounded(slot+(96-chip)/2,y+21,chip,24,6))
                    g.FillPath(mint,badge);
                g.DrawString(key,keyFont,panel,new RectangleF(slot,y+20,96,25),center);
            }
            return image;
        }

        private static Bitmap Draw(string key, float s)
        {
            using (var label = new Font("Malgun Gothic", 14*s, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var centered = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                int chip;
                using (var one = new Bitmap(1,1))
                using (var measure = Graphics.FromImage(one))
                    chip = (int)Math.Ceiling(Math.Max(32*s, measure.MeasureString(key, label).Width+8*s));
                int width = chip + (int)Math.Round(166*s);
                var b = new Bitmap(width, (int)Math.Ceiling(48*s), PixelFormat.Format32bppPArgb);
                using (var g = Graphics.FromImage(b))
                using (var shadow = new SolidBrush(Color.FromArgb(65, 1, 16, 33)))
                using (var navy = new SolidBrush(Color.FromArgb(245, 14, 33, 56)))
                using (var mint = new SolidBrush(Color.FromArgb(103, 241, 204)))
                using (var ring = new Pen(Color.FromArgb(85, 174, 231, 231), s))
                using (var under = Rounded(2*s, 4*s, width-4*s, 42*s, 21*s))
                using (var face = Rounded(2*s, 1*s, width-4*s, 42*s, 21*s))
                using (var badge = Rounded(112*s, 10*s, chip, 24*s, 6*s))
                using (var stop = Rounded(18*s, 17*s, 10*s, 10*s, 2*s))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    g.FillPath(shadow, under);
                    g.FillPath(navy, face);
                    g.DrawPath(ring, face);
                    g.FillPath(mint, stop);
                    g.FillPath(mint, badge);
                    g.DrawString("중단하려면", label, Brushes.White, new PointF(71*s, 21*s), centered);
                    g.DrawString(key, label, navy, new PointF(112*s+chip/2f, 21*s), centered);
                    g.DrawString("입력", label, Brushes.White, new PointF(134*s+chip, 21*s), centered);
                }
                return b;
            }
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            timer.Stop();
            timer.Tick -= RefreshPosition;
            timer.Dispose();
            if (Handle != IntPtr.Zero) DestroyHandle();
        }
    }
}

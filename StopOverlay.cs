using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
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
            s = Math.Min(s,summary
                ? Math.Min((client.Right - 8) / (float)ReportWidth, (client.Bottom - 8) / (float)ReportHeight)
                : Math.Min((client.Right - 8) / 230f, client.Bottom / 65f));
            bool render = s != scale;
            Point next;
            using (Bitmap image = !render ? null : summary ? DrawReport(report,key,s) : Draw(key,s))
            {
                if (render) size = image.Size;
                next = new Point(top.X - size.Width/2,top.Y + (summary
                    ? (client.Bottom-size.Height)/2 : (int)Math.Round(10*s)));
                if (render)
                {
                    if (!Present(image, next)) { Hide(); return; }
                    scale = s;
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

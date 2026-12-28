using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace PointKey
{
    // The bitmap is borrowed from the caller. All coordinates stay in physical client pixels.
    internal sealed class Picker : Form
    {
        readonly Bitmap snapshot;
        readonly Rectangle windowBounds;
        readonly bool cropMode, centerSignal;
        readonly Size markSize;
        int previewPoint = -1;
        readonly List<Rectangle> previousCrops = new List<Rectangle>();
        readonly Rectangle[] buttons = new Rectangle[5];
        const int UndoButton = 0, ClearButton = 1, CancelButtonId = 2, SaveButton = 3, MoveButton = 4;
        static readonly Color Navy = Color.FromArgb(17, 35, 62);
        static readonly Color Teal = Color.FromArgb(8, 126, 118);
        static readonly Color Mint = Color.FromArgb(113, 234, 213);
        Rectangle toolbar;
        bool bottom, compact, dragging;
        int hover = -1, pressed = -1;
        string warning;
        float scale;
        Point anchor, end;
        Font labelFont, titleFont;

        public List<Point> Points { get; private set; }
        public Rectangle Crop { get; private set; }

        public Picker(Bitmap snapshot, Point screenOrigin, bool cropMode, IList<Point> existingPoints, Size? markSize = null, bool centerSignal = false)
        {
            this.snapshot = snapshot;
            this.cropMode = cropMode;
            this.centerSignal = centerSignal && !cropMode;
            this.markSize = markSize ?? Size.Empty;
            windowBounds = new Rectangle(screenOrigin, snapshot.Size);
            Points = new List<Point>();
            Rectangle area = new Rectangle(Point.Empty, snapshot.Size);
            if (!cropMode && existingPoints != null)
                foreach (Point p in existingPoints)
                    if (Points.Count < 5 && area.Contains(p) && !Points.Contains(p)) Points.Add(p);

            Text = cropMode ? "인식 이미지 선택" : "입력 위치 선택";
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            DoubleBuffered = true;
            Bounds = windowBounds;
            Cursor = Cursors.Cross;
            Arrange(1f);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Bounds = windowBounds;
            using (Graphics g = CreateGraphics()) Arrange(g.DpiX / 96f);
            UpdateHover(PointToClient(MousePosition));
            Activate();
            Invalidate();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (labelFont != null) labelFont.Dispose();
                if (titleFont != null) titleFont.Dispose();
            }
            base.Dispose(disposing);
        }

        int Px(int n) { return (int)Math.Round(n * scale); }

        void Arrange(float dpi)
        {
            scale = Math.Min(Math.Max(1f, dpi), Math.Min(snapshot.Width / 320f, snapshot.Height / 200f));
            compact = snapshot.Width < Px(570);
            if (labelFont != null) labelFont.Dispose();
            if (titleFont != null) titleFont.Dispose();
            labelFont = new Font("Malgun Gothic", Px(compact ? 12 : 14), FontStyle.Regular, GraphicsUnit.Pixel);
            titleFont = new Font("Malgun Gothic", Px(compact ? 13 : 15), FontStyle.Bold, GraphicsUnit.Pixel);
            PlaceToolbar();
        }

        void PlaceToolbar()
        {
            int pad = Px(compact ? 8 : 12), gap = Px(compact ? 5 : 8);
            int w = Math.Min(snapshot.Width - 2 * pad, Px(576));
            int h = Px(compact ? 78 : 92);
            int top = bottom ? snapshot.Height - h - pad : pad;
            toolbar = new Rectangle((snapshot.Width - w) / 2, top, w, h);
            int right = toolbar.Right - pad;
            int moveWidth = Px(compact ? 64 : 108);
            buttons[MoveButton] = new Rectangle(right - moveWidth, top + pad, moveWidth, Px(compact ? 25 : 27));
            int left = toolbar.Left + pad, step = (right - left + gap) / 4;
            int bh = Px(compact ? 31 : 34);
            for (int i = 0; i < 4; i++)
            {
                int x = left + step * i;
                buttons[i] = new Rectangle(x, toolbar.Bottom - pad - bh, i == 3 ? right - x : step - gap, bh);
            }
        }

        bool Valid(Rectangle r)
        {
            return r.Width >= 8 && r.Height >= 8 && r.Width <= 1024 && r.Height <= 1024;
        }

        bool EnabledFor(int id)
        {
            if (id == SaveButton) return cropMode ? Valid(Crop) : Points.Count >= 3 && Points.Count <= 5;
            if (id == UndoButton || id == ClearButton) return cropMode ? !Crop.IsEmpty : Points.Count > 0;
            return id >= 0;
        }

        void Apply(int id)
        {
            if (id == CancelButtonId) { DialogResult = DialogResult.Cancel; return; }
            if (dragging || !EnabledFor(id)) return;
            warning = null;
            switch (id)
            {
                case SaveButton: DialogResult = DialogResult.OK; return;
                case MoveButton:
                    bottom = !bottom;
                    PlaceToolbar();
                    break;
                case ClearButton:
                    Points.Clear();
                    previewPoint = -1;
                    Crop = Rectangle.Empty;
                    previousCrops.Clear();
                    break;
                case UndoButton:
                    if (!cropMode) { Points.RemoveAt(Points.Count - 1); previewPoint = -1; }
                    else
                    {
                        Crop = previousCrops[previousCrops.Count - 1];
                        previousCrops.RemoveAt(previousCrops.Count - 1);
                    }
                    break;
            }
            UpdateHover(PointToClient(MousePosition));
            Invalidate();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            switch (keyData)
            {
                case Keys.Escape: Apply(CancelButtonId); return true;
                case Keys.Enter: Apply(SaveButton); return true;
                case Keys.Back: case Keys.Control | Keys.Z: Apply(UndoButton); return true;
                case Keys.Delete: Apply(ClearButton); return true;
                case Keys.Tab: case Keys.Shift | Keys.Tab: Apply(MoveButton); return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        int ButtonAt(Point p)
        {
            for (int i = 0; i < buttons.Length; i++)
                if (buttons[i].Contains(p)) return i;
            return -1;
        }

        int PreviewIndex
        {
            get { return previewPoint >= 0 && previewPoint < Points.Count ? previewPoint : Points.Count-1; }
        }

        Rectangle PreviewArea()
        {
            if (centerSignal) return Engine.CenterArea(snapshot.Size,markSize);
            int i = PreviewIndex;
            return i < 0 ? Rectangle.Empty : Engine.FishingArea(snapshot.Size, Points[i], markSize);
        }

        void UpdateHover(Point p)
        {
            if (!cropMode && !centerSignal && !toolbar.Contains(p))
            {
                int closest = -1, distance = Px(13)*Px(13);
                for (int i = 0; i < Points.Count; i++)
                {
                    int x = Points[i].X-p.X, y = Points[i].Y-p.Y;
                    int d = x*x + y*y;
                    if (d < distance) { closest = i; distance = d; }
                }
                if (closest >= 0 && closest != PreviewIndex)
                {
                    previewPoint = closest;
                    Invalidate();
                }
            }
            int id = ButtonAt(p);
            Cursor = EnabledFor(id) ? Cursors.Hand : toolbar.Contains(p) ? Cursors.Default : Cursors.Cross;
            if (hover == id) return;
            hover = id;
            Invalidate(toolbar);
        }

        Rectangle DragArea(Point p)
        {
            int x = Math.Max(0, Math.Min(snapshot.Width - 1, p.X));
            int y = Math.Max(0, Math.Min(snapshot.Height - 1, p.Y));
            return new Rectangle(Math.Min(x, anchor.X), Math.Min(y, anchor.Y),
                Math.Abs(x - anchor.X) + 1, Math.Abs(y - anchor.Y) + 1);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (dragging) return;
            if (e.Button == MouseButtons.Right) { Apply(UndoButton); return; }
            if (e.Button != MouseButtons.Left) return;
            pressed = ButtonAt(e.Location);
            if (toolbar.Contains(e.Location)) { Invalidate(toolbar); return; }
            if (!ClientRectangle.Contains(e.Location)) return;
            warning = null;
            if (cropMode)
            {
                anchor = end = e.Location;
                dragging = true;
                Capture = true;
                Cursor = Cursors.Cross;
            }
            else if (Points.Contains(e.Location)) warning = "이미 선택한 곳입니다.";
            else if (Points.Count == 5) warning = "최대 5곳입니다.";
            else { Points.Add(e.Location); previewPoint = -1; }
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!dragging) { UpdateHover(e.Location); return; }
            Rectangle dirty = Rectangle.Union(DragArea(end), DragArea(e.Location));
            dirty.Inflate(Px(132), Px(38));
            end = e.Location;
            Invalidate(dirty);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left) return;
            int id = pressed;
            pressed = -1;
            if (dragging)
            {
                previousCrops.Add(Crop);
                Crop = DragArea(e.Location);
                dragging = false;
                Capture = false;
                UpdateHover(e.Location);
                Invalidate();
            }
            else if (id >= 0)
            {
                Invalidate(toolbar);
                if (id == ButtonAt(e.Location)) Apply(id);
            }
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!Capture && (dragging || pressed >= 0))
            {
                dragging = false;
                pressed = -1;
                Invalidate();
            }
        }

        static void Box(Graphics g, Rectangle r, Color color, int radius)
        {
            int d = 2 * radius;
            using (GraphicsPath path = new GraphicsPath())
            using (Brush b = new SolidBrush(color))
            {
                path.AddArc(r.Left, r.Top, d, d, 180, 90);
                path.AddArc(r.Right - d, r.Top, d, d, 270, 90);
                path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
                path.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
                path.CloseFigure();
                g.FillPath(b, path);
            }
        }

        static void Write(Graphics g, string text, Font font, Rectangle r, Color color, bool center)
        {
            TextRenderer.DrawText(g, text, font, r, color,
                TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter |
                TextFormatFlags.EndEllipsis | (center ? TextFormatFlags.HorizontalCenter : TextFormatFlags.Left));
        }

        void DrawToolbar(Graphics g)
        {
            Rectangle shadow = toolbar;
            shadow.Inflate(Px(2), Px(2));
            shadow.Offset(0, Px(2));
            Box(g, shadow, Color.FromArgb(52, Color.Black), Px(15));
            Box(g, toolbar, Navy, Px(13));
            Rectangle title = buttons[MoveButton];
            title.X = buttons[0].Left + Px(2);
            title.Width = Px(compact ? 78 : cropMode ? 102 : 132);
            string heading = cropMode ? "이미지 선택" : (compact ? "위치 " : "좌표 선택   ") + Points.Count + " / 5";
            Write(g, heading, titleFont, title, Mint, false);
            Rectangle info = Rectangle.FromLTRB(title.Right, title.Top, buttons[MoveButton].Left - Px(4), title.Bottom);
            string hint;
            if (cropMode)
                hint = Crop.IsEmpty ? (compact ? "영역을 드래그하세요." : "인식할 부분을 드래그하세요.  (8~1,024 px)")
                    : Valid(Crop) ? Crop.Width + " × " + Crop.Height + " px" + (compact ? "" : "    다시 그려서 변경할 수 있습니다.")
                    : (compact ? "가로·세로 8~1,024 px" : "가로와 세로를 각각 8~1,024 px로 맞추세요.");
            else if (Points.Count < 3)
                hint = (3 - Points.Count) + "곳 이상 " + (Points.Count == 0 ? "" : "더 ") + "클릭하세요.";
            else
            {
                Rectangle zone = PreviewArea();
                hint = (centerSignal ? "중앙 감지  " : (PreviewIndex+1) + "번 감지 범위  ") + zone.Width + " × " + zone.Height +
                    (compact ? "" : " px   ·   우클릭 취소");
            }
            bool bad = warning != null || (cropMode && !Crop.IsEmpty && !Valid(Crop));
            Write(g, warning ?? hint, labelFont, info, bad ? Color.FromArgb(255, 201, 130) : Color.White, false);

            string[] labels = compact
                ? new[] { "되돌리기", "초기화", "취소 Esc", "저장", "이동 Tab" }
                : new[] { "되돌리기", "초기화  Del", "취소  Esc", "저장  Enter", "도구 이동  Tab" };
            for (int i = 0; i < buttons.Length; i++)
            {
                bool active = EnabledFor(i), over = active && hover == i;
                Color fill = i == SaveButton ? (over ? Color.FromArgb(9, 149, 138) : Teal)
                    : (over ? Color.FromArgb(60, 86, 116) : Color.FromArgb(40, 61, 87));
                if (over && pressed == i) fill = ControlPaint.Dark(fill, .15f);
                if (!active) fill = Color.FromArgb(29, 49, 73);
                Box(g, buttons[i], fill, Px(7));
                Write(g, labels[i], i == SaveButton ? titleFont : labelFont, buttons[i],
                    active ? Color.White : Color.FromArgb(134, 156, 179), true);
            }
        }

        void DrawArea(Graphics g, Rectangle r)
        {
            if (r.IsEmpty) return;
            using (Pen outline = new Pen(Navy, Px(4)))
            using (Pen edge = new Pen(!cropMode || Valid(r) ? Mint : Color.Orange, Px(2)))
            {
                Rectangle border = new Rectangle(r.X, r.Y, Math.Max(1, r.Width - 1), Math.Max(1, r.Height - 1));
                g.DrawRectangle(outline, border);
                g.DrawRectangle(edge, border);
            }
            if (!dragging) return;
            int w = Px(128), h = Px(28);
            int x = Math.Max(0, Math.Min(snapshot.Width - w, r.Left));
            int y = r.Top > h + Px(4) ? r.Top - h - Px(4) : Math.Min(snapshot.Height - h, r.Bottom + Px(4));
            Rectangle size = new Rectangle(x, y, w, h);
            Box(g, size, Navy, Px(6));
            Write(g, r.Width + " × " + r.Height + " px", labelFont, size, Color.White, true);
        }

        void DrawPoints(Graphics g)
        {
            List<Rectangle> badges = new List<Rectangle>();
            int radius = Px(14);
            using (Brush teal = new SolidBrush(Teal))
            using (Pen link = new Pen(Teal, Px(4)))
            using (Pen white = new Pen(Color.White, Px(2)))
            {
                for (int i = 0; i < Points.Count; i++)
                {
                    Point p = Points[i];
                    Point center = p;
                    Rectangle badge = Rectangle.Empty;
                    for (int attempt = 0; attempt < 64; attempt++)
                    {
                        double a = attempt * Math.PI / 4;
                        int dist = Px(31 + 18 * (attempt / 8));
                        center = new Point(p.X + (int)(Math.Sin(a) * dist), p.Y - (int)(Math.Cos(a) * dist));
                        badge = new Rectangle(center.X - radius, center.Y - radius, 2 * radius, 2 * radius);
                        Rectangle padded = Rectangle.Inflate(badge, Px(2), Px(2));
                        if (ClientRectangle.Contains(padded) && !toolbar.IntersectsWith(padded)
                            && !badges.Exists(b => b.IntersectsWith(padded)) && !Points.Exists(pt => padded.Contains(pt)))
                            break;
                        if (attempt == 63)
                        {
                            center = new Point(Math.Max(radius, Math.Min(snapshot.Width - radius, p.X)),
                                Math.Max(radius, Math.Min(snapshot.Height - radius, p.Y)));
                            badge = new Rectangle(center.X - radius, center.Y - radius, 2 * radius, 2 * radius);
                        }
                    }
                    badges.Add(badge);
                    g.DrawLine(link, p, center);
                    g.DrawLine(white, p, center);
                    g.FillEllipse(teal, badge);
                    g.DrawEllipse(white, badge);
                    Write(g, (i + 1).ToString(), titleFont, badge, Color.White, true);
                }
                foreach (Point p in Points)
                {
                    Rectangle dot = new Rectangle(p.X - Px(5), p.Y - Px(5), Px(10), Px(10));
                    g.FillEllipse(teal, dot);
                    g.DrawEllipse(white, dot);
                }
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Rectangle r = cropMode ? (dragging ? DragArea(end) : Crop) : PreviewArea();
            g.DrawImageUnscaled(snapshot, 0, 0);
            GraphicsState state = g.Save();
            if (!r.IsEmpty) g.ExcludeClip(r);
            using (Brush dim = new SolidBrush(Color.FromArgb(cropMode ? 80 : 35, Navy)))
                g.FillRectangle(dim, ClientRectangle);
            g.Restore(state);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            DrawArea(g, r);
            if (!cropMode) DrawPoints(g);
            if (!dragging) DrawToolbar(g);
            base.OnPaint(e);
        }
    }
}

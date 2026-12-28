using System;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Threading;

namespace PointKey
{
    internal static class Samples
    {
        public static Bitmap Skill()
        {
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("Skill.png"))
            using (var sample = new Bitmap(s)) return new Bitmap(sample);
        }

        public static Bitmap SkillSquare()
        {
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("SkillSquare.png"))
            using (var sample = new Bitmap(s)) return new Bitmap(sample);
        }

        public static Bitmap Mark()
        {
            var bitmap = new Bitmap(10, 44, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            // 330 foreground features from the user's sample. No background colors are stored.
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("GoldMark.dat"))
            using (var r = new BinaryReader(s))
                while (s.Position < s.Length)
                    bitmap.SetPixel(r.ReadByte(), r.ReadByte(), Color.FromArgb(r.ReadByte(), r.ReadByte(), r.ReadByte()));
            return bitmap;
        }
    }

    // Only icon presence and location are checked. The selected key is
    // owned by the controller and never comes from a screenshot.
    internal static class SkillCheck
    {
        internal static Rectangle Locate(IconFinder finder, Bitmap frame)
        {
            Rectangle box;
            if (finder.TryFind(frame,out box)) return box;
            if (!finder.Ambiguous) return Rectangle.Empty;

            // A second copy can appear in a tooltip. Accept only a unique
            // match in the active skill strip below a unique energy meter.
            Point plus;
            var bar = new PotionFinder();
            if (bar.FindBar(frame,out plus))
            {
                int w = bar.LastBarWidth;
                Rectangle band = Rectangle.FromLTRB(Math.Max(0,plus.X-3*w),plus.Y,
                    Math.Min(frame.Width,plus.X+2*w),Math.Min(frame.Height,plus.Y+w));
                if (band.Width >= 30 && band.Height >= 30)
                using (Bitmap strip = frame.Clone(band,System.Drawing.Imaging.PixelFormat.Format32bppRgb))
                {
                    if (finder.TryFind(strip,out box))
                    {
                        box.Offset(band.Location);
                        return box;
                    }
                }
            }
            throw new InvalidOperationException("같은 아이콘이 여러 곳에 보입니다. 스킬 바 이외의 창을 닫거나 ‘직접 지정’을 선택해 주세요.");
        }

        // Only absence on the first frame may trigger the startup shortcut.
        // An uncertain match, occlusion or a disappearing icon must stop the run.
        internal static bool TryVerifyTwice(Target target, Bitmap frame, Func<bool> cancelled)
        {
            IconFinder finder;
            using (var sample = Samples.Skill()) finder = new IconFinder(sample);
            Rectangle previous = Rectangle.Empty;
            for (int i = 0; i < 2; ++i)
            {
                if (cancelled()) return false;
                Rectangle area = Desktop.Bounds(target);
                if (area.Size != frame.Size) throw new InvalidOperationException("창 크기가 변경되었습니다. 위치를 다시 지정해 주세요.");
                Desktop.Capture(area,frame);
                Rectangle hit = Locate(finder,frame);
                if (Desktop.Bounds(target) != area)
                    throw new InvalidOperationException("아이콘 확인 중 대상 창이 움직였습니다.");
                if (hit.IsEmpty)
                {
                    if (i == 0) return false;
                    throw new InvalidOperationException("확인 중 낚시 아이콘이 사라졌습니다. 화면이 안정된 뒤 다시 시도해 주세요.");
                }
                var center = new Point(area.X+hit.X+hit.Width/2, area.Y+hit.Y+hit.Height/2);
                if (!Desktop.BelongsTo(target,center))
                    throw new InvalidOperationException("아이콘 영역이 가려져 있습니다.");
                if (i != 0 && (Math.Abs(previous.X-hit.X)>2 || Math.Abs(previous.Y-hit.Y)>2 ||
                    Math.Abs(previous.Width-hit.Width)>2 || Math.Abs(previous.Height-hit.Height)>2))
                    throw new InvalidOperationException("스킬 아이콘의 위치나 크기가 바뀌었습니다. 화면이 안정된 뒤 다시 시도해 주세요.");
                previous = hit;
                if (i == 0) Thread.Sleep(90);
            }
            return true;
        }
    }
}

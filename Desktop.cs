using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace PointKey
{
    internal sealed class Target
    {
        internal readonly IntPtr Handle;
        internal readonly uint Pid;
        internal readonly string Name;
        internal readonly string Title;
        public Target(IntPtr handle, uint pid, string name, string title)
        {
            Handle = handle; Pid = pid; Name = name; Title = title;
        }
        public string Label { get { return Name + "   ·   " + Title + "   (PID " + Pid + ")"; } }
        public override string ToString() { return Label; }
        public bool SameAs(Target other)
        {
            return other != null && Handle == other.Handle && Pid == other.Pid;
        }
    }

    internal static class Desktop
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct Rect { public int Left, Top, Right, Bottom; }
        // INPUT on x64: 8-byte aligned union. KEYBDINPUT occupies the start of the union.
        [StructLayout(LayoutKind.Explicit, Size=40)]
        internal struct Input
        {
            [FieldOffset(0)] public uint Type;
            [FieldOffset(8)] public ushort VK;
            [FieldOffset(10)] public ushort Scan;
            [FieldOffset(12)] public uint Flags;
            [FieldOffset(20)] public uint MouseFlags;
        }
        private delegate bool WindowVisitor(IntPtr handle, IntPtr param);
        [DllImport("user32.dll")] private static extern bool EnumWindows(WindowVisitor proc, IntPtr param);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr h, int cmd);
        [DllImport("user32.dll", CharSet=CharSet.Unicode)] private static extern int GetWindowText(IntPtr h, StringBuilder text, int max);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr h, out Rect rect);
        [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr h, ref Point p);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr h, uint flags);
        [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Point p);
        [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point p);
        [DllImport("user32.dll")] private static extern bool GetClipCursor(out Rect clip);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(Point pt, uint flags);
        [DllImport("user32.dll",SetLastError=true)] private static extern bool SetCursorPos(int x, int y);
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll")] private static extern IntPtr GetKeyboardLayout(uint id);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern uint MapVirtualKeyEx(uint code, uint type, IntPtr layout);
        [DllImport("user32.dll",SetLastError=true)] private static extern uint SendInput(uint count, ref Input input, int size);
        [DllImport("user32.dll")] internal static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint key);
        [DllImport("user32.dll")] internal static extern bool UnregisterHotKey(IntPtr h, int id);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr h, uint attr, out int val, int size);
        [DllImport("dwmapi.dll")] internal static extern int DwmFlush();
        [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();

        [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, uint processId);
        [DllImport("advapi32.dll")] private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
        [DllImport("advapi32.dll")] private static extern bool GetTokenInformation(IntPtr token, int infoClass, out int value, int bytes, out int used);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr item);

        // Query only the standard Windows elevation indicator for the selected window.
        internal static bool NeedsElevation(Target target)
        {
            if (target == null || IsElevated()) return false;
            uint id;
            if (GetWindowThreadProcessId(target.Handle,out id) == 0 || id != target.Pid) return false;
            IntPtr proc = OpenProcess(0x1000, false, id); // PROCESS_QUERY_LIMITED_INFORMATION
            if (proc == IntPtr.Zero) return false;
            try
            {
                IntPtr token;
                if (!OpenProcessToken(proc, 8, out token)) return false; // TOKEN_QUERY
                try
                {
                    int elevated, used;
                    return GetTokenInformation(token,20,out elevated,4,out used) && elevated != 0;
                }
                finally { CloseHandle(token); }
            }
            finally { CloseHandle(proc); }
        }

        internal static bool IsElevated()
        {
            using (var identity = System.Security.Principal.WindowsIdentity.GetCurrent())
                return new System.Security.Principal.WindowsPrincipal(identity).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
        }

        internal static List<Target> ListWindows()
        {
            var result = new List<Target>();
            int self;
            using (var p = Process.GetCurrentProcess()) self = p.Id;
            IntPtr shell = GetShellWindow();
            EnumWindows(delegate(IntPtr h, IntPtr param)
            {
                uint pid;
                int cloaked;
                if (!IsWindowVisible(h) || shell == h || GetWindowThreadProcessId(h, out pid) == 0 ||
                    pid == self || pid == 0 || (DwmGetWindowAttribute(h, 14, out cloaked, 4) == 0 && cloaked != 0)) return true;
                var title = new StringBuilder(512);
                if (GetWindowText(h, title, title.Capacity) <= 0) return true;
                string name;
                try { using (var p = Process.GetProcessById((int)pid)) name = p.ProcessName; }
                catch (Exception) { name = "PID " + pid; }
                string t = title.ToString().Trim();
                if (t.Length != 0) result.Add(new Target(h, pid, name, t));
                return true;
            }, IntPtr.Zero);
            result.Sort(delegate(Target x, Target y) { return StringComparer.CurrentCultureIgnoreCase.Compare(x.Label, y.Label); });
            return result;
        }

        private static uint CheckTarget(Target target)
        {
            uint pid;
            uint tid = GetWindowThreadProcessId(target.Handle, out pid);
            if (tid == 0 || pid != target.Pid || !IsWindowVisible(target.Handle))
                throw new InvalidOperationException("대상 창이 닫혔습니다. 목록을 새로 고쳐 다시 선택해 주세요.");
            return tid;
        }

        internal static void Activate(Target target)
        {
            CheckTarget(target);
            if (IsIconic(target.Handle)) ShowWindowAsync(target.Handle, 9);
            SetForegroundWindow(target.Handle);
        }

        internal static bool IsActive(Target target)
        {
            return GetForegroundWindow() == target.Handle && !IsIconic(target.Handle);
        }

        internal static Rectangle Bounds(Target target)
        {
            CheckTarget(target);
            Rect r;
            Point p = Point.Empty;
            if (!IsActive(target)) throw new InvalidOperationException("대상 창이 비활성화되어 멈췄습니다.");
            if (!GetClientRect(target.Handle, out r) || !ClientToScreen(target.Handle, ref p) ||
                r.Right < 32 || r.Bottom < 32)
                throw new InvalidOperationException("대상 창의 크기와 표시 상태를 확인해 주세요.");
            var b = new Rectangle(p.X, p.Y, r.Right, r.Bottom);
            if (!SystemInformation.VirtualScreen.Contains(b))
                throw new InvalidOperationException("대상 창의 내용이 모두 화면 안에 보이도록 옮겨 주세요.");
            return b;
        }

        internal static bool BelongsTo(Target target, Point screenPoint)
        {
            return GetAncestor(WindowFromPoint(screenPoint), 2) == target.Handle;
        }

        internal static void Capture(Rectangle area, Bitmap image)
        {
            using (var g = Graphics.FromImage(image))
                g.CopyFromScreen(area.Location, Point.Empty, area.Size, CopyPixelOperation.SourceCopy);
        }

        internal static Bitmap Snapshot(Target target, out Rectangle b)
        {
            b = Bounds(target);
            if (b.Width < 320 || b.Height < 200)
                throw new InvalidOperationException("대상 창을 가로 320, 세로 200픽셀 이상으로 키워 주세요.");
            var image = new Bitmap(b.Width, b.Height, PixelFormat.Format32bppRgb);
            try
            {
                Capture(b, image);
                if (Bounds(target) != b)
                    throw new InvalidOperationException("대상 창이 움직였습니다. 다시 시도해 주세요.");
                return image;
            }
            catch { image.Dispose(); throw; }
        }

        internal static bool Down(int vk) { return GetAsyncKeyState(vk) < 0; }
        internal static string PointProblem(Target target, Point screenPoint)
        {
            if (MonitorFromPoint(screenPoint,0) == IntPtr.Zero)
                return "화면 밖입니다. 창을 화면 안으로 옮긴 뒤 다시 지정하세요.";
            Rect clip;
            if (GetClipCursor(out clip) && (screenPoint.X < clip.Left || screenPoint.Y < clip.Top ||
                screenPoint.X >= clip.Right || screenPoint.Y >= clip.Bottom))
                return "현재 마우스 이동 범위 밖입니다. 창 모드에서 위치를 다시 지정하세요.";
            IntPtr root = GetAncestor(WindowFromPoint(screenPoint), 2);
            if (root == target.Handle) return null;
            uint pid;
            if (root == IntPtr.Zero || GetWindowThreadProcessId(root,out pid) == 0)
                return "지정 지점의 창을 확인할 수 없습니다. 창 모드에서 다시 시도하세요.";
            string who = "PID " + pid;
            try { using (var p = Process.GetProcessById((int)pid)) who = p.ProcessName; }
            catch (Exception) { }
            return who + " 창이 가리고 있습니다. 겹치는 창을 옮기거나 위치를 바꿔 주세요.";
        }

        internal static string MoveProblem(Point screenPoint)
        {
            if (SetCursorPos(screenPoint.X, screenPoint.Y)) return null;
            int err = Marshal.GetLastWin32Error();
            return err == 5 ? "마우스 이동 권한이 없습니다. 대상 창과 프로그램의 실행 권한을 확인하세요. (오류 5)" :
                "Windows가 마우스 이동을 거부했습니다. (오류 " + err + ") 창 모드와 실행 권한을 확인하세요.";
        }
        internal static Point CursorPosition()
        {
            Point p;
            if (!GetCursorPos(out p))
                throw new InvalidOperationException("던지기 직전의 마우스 위치를 확인할 수 없어 중단했습니다.");
            return p;
        }

        internal static bool At(Point screenPoint)
        {
            Point p;
            return GetCursorPos(out p) && Math.Abs(p.X-screenPoint.X)<=1 && Math.Abs(p.Y-screenPoint.Y)<=1;
        }

        internal static Input ScanCode(Target t, int vk)
        {
            uint code = MapVirtualKeyEx((uint)vk, 4, GetKeyboardLayout(CheckTarget(t)));
            if ((code & 255) == 0 || (code >> 8) == 0xe1)
                throw new InvalidOperationException("이 키보드에서 사용할 수 없는 키입니다. 다른 키를 지정해 주세요.");
            bool extended = (code >> 8) == 0xe0 || (vk >= 0x25 && vk <= 0x28);
            return new Input {Type = 1, Scan = (ushort)(code & 255), Flags = 8u | (extended ? 1u : 0u)};
        }

        // KEYEVENTF_UNICODE sends the exact Korean search string without
        // changing the IME or reading/replacing the user's clipboard.
        internal static Input Unicode(char c)
        {
            return new Input { Type = 1, Scan = c, Flags = 0x0004 };
        }

        internal static void MouseButton(bool release)
        {
            var input = new Input { Type = 0, MouseFlags = release ? 4u : 2u };
            if (SendInput(1,ref input,Marshal.SizeOf(typeof(Input))) != 1)
                throw new InvalidOperationException("Windows에서 마우스 입력을 거부했습니다. 실행 권한을 확인하세요.");
        }

        internal static void Send(Input stroke, bool up)
        {
            if (up) stroke.Flags |= 2;
            if (SendInput(1, ref stroke, Marshal.SizeOf(typeof(Input))) != 1)
                throw new InvalidOperationException("Windows에서 키 입력을 거부했습니다. 대상 창과 실행 권한을 확인해 주세요.");
        }
    }
}

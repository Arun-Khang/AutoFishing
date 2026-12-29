using System;
using System.Collections.Generic;
using System.Drawing;

namespace PointKey
{
    internal enum CheckState { Pending, Pass, Warning, Fail, Skip }

    // The UI checks privileges and actually registers the hotkey. The engine
    // fills the remaining rows from the same frames used to start the run.
    internal sealed class Preflight
    {
        internal const int Admin=0, Window=1, Stop=2, Points=3, Ocr=4, Icon=5, Energy=6, Crystals=7;
        public readonly string[] Labels = { "관리자 권한", "대상 창", "중단 단축키", "낚시 위치",
            "한국어 OCR", "낚시 아이콘", "생명의 기운", "생명의 결정" };
        public readonly string[] Details = new string[8];
        public readonly CheckState[] States = new CheckState[8];
        public bool Blocked { get { return Array.IndexOf(States,CheckState.Fail) >= 0; } }
        public int Warnings { get { return Array.FindAll(States,s=>s==CheckState.Warning).Length; } }

        public Preflight()
        {
            for (int i=0;i<Details.Length;++i) Details[i] = "미확인";
        }
        public void Set(int row, CheckState state, string detail)
        {
            States[row]=state;
            Details[row]=detail;
        }
        public void Fail(int row, string detail)
        {
            Set(row,CheckState.Fail,detail);
            throw new InvalidOperationException(detail);
        }
        public IEnumerable<string> Lines()
        {
            string[] names = { "미확인", "정상", "주의", "중단", "생략" };
            for (int i=0;i<Labels.Length;++i)
                yield return "사전 점검  ·  " + Labels[i] + "  ·  " + names[(int)States[i]] + "  ·  " + Details[i];
        }
    }

    internal sealed partial class Engine
    {
        private Preflight report;
        private bool checkOnly;
        private Action<Preflight> present;
        private int reportMs;
        internal bool FishingStarted { get; private set; }

        internal void ConfigurePreflight(Preflight value, bool only, Action<Preflight> display, int waitMs)
        {
            report = value;
            checkOnly = only;
            present = display;
            reportMs = Math.Max(0,waitMs);
        }

        // Moving the cursor here would change the target before readiness is known.
        private void ProbePoints(Rectangle window)
        {
            var bad = new List<string>();
            var retry = System.Diagnostics.Stopwatch.StartNew();
            while (true)
            {
                string first = null;
                bad.Clear();
                for (int i=0;i<points.Length;++i)
                {
                    Point point = new Point(window.X+points[i].X,window.Y+points[i].Y);
                    string reason = Panel.Contains(points[i]) ? "통합 검색창을 옆으로 옮겨 주세요." :
                        window.Contains(point) ? Desktop.PointProblem(target,point) : "창 밖입니다.";
                    if (reason == null) continue;
                    if (first==null) first=reason;
                    bad.Add((i+1).ToString());
                }
                if (bad.Count < points.Length) break;
                if (retry.ElapsedMilliseconds >= 450)
                    report.Fail(Preflight.Points,"모든 위치 사용 불가 · " + first);
                PauseForUi(window,40);
            }
            string detail = (points.Length-bad.Count) + " / " + points.Length + "곳 사용 가능";
            if (bad.Count > 0) detail += " · " + string.Join(", ",bad) + "번 확인";
            report.Set(Preflight.Points,bad.Count==0 ? CheckState.Pass : CheckState.Warning,detail);
        }

        private void CheckPreparation(Rectangle window)
        {
            state = "사전 점검";
            if (report.Blocked || report.States[Preflight.Admin] != CheckState.Pass ||
                report.States[Preflight.Stop] != CheckState.Pass)
                throw new InvalidOperationException("관리자 권한과 중단 키 등록을 확인하세요.");
            report.Set(Preflight.Window,CheckState.Pass,(centerSignal ? "로스트아크" : "활성 창") +
                " · " + window.Width + " × " + window.Height);
            report.Set(Preflight.Ocr,koreanAvailable ? CheckState.Pass : CheckState.Warning,
                koreanAvailable ? "한국어 인식 가능" : "사용 불가 · 결과 판독과 보충 제한");
            if (!requireIcon) report.Set(Preflight.Icon,CheckState.Skip,"직접 지정 키 사용");
            if (Totals == null)
            {
                report.Set(Preflight.Energy,CheckState.Skip,"로스트아크 전용");
                report.Set(Preflight.Crystals,CheckState.Skip,"로스트아크 전용");
            }
            VerifyPosition(window);
            ProbePoints(window);
        }

        private void CompletePreparation(Rectangle window)
        {
            EnsureSession(window);
            ProbePoints(window);
            if (report.Blocked || Array.IndexOf(report.States,CheckState.Pending)>=0)
                throw new InvalidOperationException("사전 점검을 완료하지 못했습니다.");
            if (checkOnly) return;
            if (present != null)
            {
                state = "사전 점검 완료";
                try
                {
                    present(report);
                    PauseForUi(window,reportMs);
                }
                finally { present(null); }
                // Let the compositor remove the report before a new capture.
                PauseForUi(window,80);
            }
            EnsureSession(window);
            ProbePoints(window);
        }
    }
}

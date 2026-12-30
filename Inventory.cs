using System;
using System.Diagnostics;
using System.Drawing;
using System.Threading;

namespace PointKey
{
    internal sealed partial class Engine
    {
        // Each run remembers which controls were already open. I and Esc are
        // never used as blind toggles to probe state or to dismiss unknown UI.
        private bool ownBag, ownSearch;
        private Rectangle bagButton, crystalField;
        private int? lastCrystal, atCast;
        private int refreshedCast = -1, triedRefresh = -1;
        private string crystalIssue;

        // Enter and the refresh button may leave the game's input caret active.
        // Only a search action can arm a click. Never click to reel in a fish.
        internal bool ClickCastAfterSearch { get; set; }
        private bool clickBeforeCast;

        private void ReleaseFocus(Rectangle window, Bitmap frame, CrystalReader reader,
                                  Rectangle field, bool entered, bool beforeBar = false)
        {
            if (checkOnly && !beforeBar) return;
            if (!beforeBar && ClickCastAfterSearch)
            {
                clickBeforeCast = true;
                Log("통합 검색 유지  ·  다음 투척 지점에서 한 번 클릭 예정");
                return;
            }
            Func<Bitmap,Rectangle> targetArea = delegate(Bitmap image)
            {
                if (entered)
                {
                    if (!reader.HasSearch(image,field)) return Rectangle.Empty;
                }
                else
                {
                    var input = reader.InputField(image);
                    if (input.IsEmpty || !Close(input.Location,field.Location)) return Rectangle.Empty;
                }
                return reader.FocusReleaseArea(image,field);
            };
            var area = Locate(window,frame,targetArea,450);
            if (area.IsEmpty || !VisibleInGame(window,field))
                throw new InvalidOperationException("통합 검색 위쪽 안내 문구를 확인하지 못했습니다. 가림 상태를 확인하거나 ‘검색 후 투척 지점 클릭’을 켜 주세요.");
            if (!ClickVerified(window,frame,SearchNotice,area,targetArea,!preparing))
            {
                if (Finished()) return;
                throw new InvalidOperationException("검색창 입력 상태를 확인하지 못해 스킬 입력을 중단했습니다.");
            }
            if (Locate(window,frame,targetArea,350).IsEmpty)
                throw new InvalidOperationException("클릭 후 검색창 상태를 확인하지 못해 스킬 입력을 중단했습니다.");
            Log("통합 검색 유지  ·  안내 문구 클릭  ·  " + (beforeBar ? "B 키 준비" : "낚시 키 준비"));
        }

        // The B shortcut runs before MeasureStart. Protect an already-open
        // search here too, without closing it or replacing unrelated text.
        private void PrepareBarSwitch(Rectangle window, Bitmap frame)
        {
            if (Totals == null) return;
            using (var reader = new CrystalReader())
            {
                SessionFrame(window,frame);
                if (!reader.SearchOpen(frame)) return;
                if (!koreanAvailable)
                    throw new InvalidOperationException("통합 검색을 닫은 뒤 다시 시작하세요. B 키를 보내지 않았습니다.");
                bool entered;
                Rectangle field = ExistingSearch(window,frame,reader,out entered);
                if (!field.IsEmpty) ReleaseFocus(window,frame,reader,field,entered,true);
            }
        }

        // If another search is visible or the selected term changed, never
        // continue sending skills into an unverified input field.
        private void CheckSkillTarget(Rectangle window, Bitmap frame, Point point, bool response)
        {
            if (Totals == null) return;
            using (var reader = new CrystalReader())
            {
                SessionFrame(window,frame);
                if (crystalField.IsEmpty)
                {
                    if (reader.SearchOpen(frame))
                        throw new InvalidOperationException("통합 검색이 열려 있어 낚시 키를 보내지 않았습니다. 검색창을 닫고 다시 시작하세요.");
                    return;
                }
                if (!VisibleInGame(window,crystalField) || !reader.HasSearch(frame,crystalField))
                {
                    if (reader.SearchOpen(frame) || clickBeforeCast)
                        throw new InvalidOperationException("검색어 또는 검색창 위치가 달라져 낚시 입력을 중단했습니다.");
                    return;
                }
                if (!clickBeforeCast) return;
                if (response) throw new InvalidOperationException("검색 입력 상태가 바뀌어 추가 키 입력을 중단했습니다.");
                EnsureSession(window);
                if (Finished()) return;
                var local = new Point(point.X-window.X,point.Y-window.Y);
                if (!window.Contains(point) || Panel.Contains(local) || !Desktop.At(point) ||
                    Desktop.PointProblem(target,point)!=null)
                    throw new InvalidOperationException("투척 지점을 확인하지 못해 클릭을 중단했습니다.");
                Desktop.MouseButton(false);
                try { PauseForUi(window,50,true); }
                finally { Desktop.MouseButton(true); }
                clickBeforeCast = false;
                Log("통합 검색 유지  ·  낚시 키 입력 전 투척 지점 한 번 클릭");
                PauseForUi(window,180);
                if (Finished()) return;
                SessionFrame(window,frame);
                if (!Desktop.At(point) || Desktop.PointProblem(target,point)!=null || !reader.HasSearch(frame,crystalField))
                    throw new InvalidOperationException("투척 지점 클릭 후 커서나 검색창 상태가 바뀌어 중단했습니다.");
            }
        }

        private void CrystalWarning(string issue)
        {
            crystalIssue = issue;
            Log("결정 집계  ·  " + issue);
        }

        private Rectangle Panel
        {
            get
            {
                if (crystalField.IsEmpty) return Rectangle.Empty;
                double s = crystalField.Width / 132.0;
                return Rectangle.Intersect(new Rectangle(Point.Empty,size),new Rectangle(
                    crystalField.X-(int)Math.Round(20*s),crystalField.Y-(int)Math.Round(115*s),
                    (int)Math.Ceiling(622*s),(int)Math.Ceiling(302*s)));
            }
        }

        private void CheckPanel()
        {
            if (crystalField.IsEmpty) return;
            if (Panel.Contains(size.Width/2,size.Height/2))
                throw new InvalidOperationException("통합 검색이 게임 중앙을 가립니다. 창을 옆으로 옮긴 뒤 다시 시작하세요.");
        }

        private int? ReadCrystalPair(Rectangle window, Bitmap frame, CrystalReader reader, int ms)
        {
            var timer = Stopwatch.StartNew();
            int? prior = null;
            do
            {
                SessionFrame(window,frame);
                if (!VisibleInGame(window,crystalField)) return null;
                int? next = reader.ReadCount(frame,crystalField);
                if (next.HasValue && next == prior) return next;
                prior = next;
                PauseForUi(window,120);
            } while (timer.ElapsedMilliseconds < ms);
            return null;
        }

        // Detect the integrated search UI before looking for the bag icon:
        // the search panel can obscure the inventory underneath.
        private Rectangle ExistingSearch(Rectangle window, Bitmap frame, CrystalReader reader, out bool entered)
        {
            SessionFrame(window,frame);
            Rectangle field = reader.FindEnteredField(frame);
            entered = !field.IsEmpty;
            if (!entered) field = reader.InputField(frame);
            if (field.IsEmpty && reader.SearchOpen(frame))
                throw new InvalidOperationException("다른 검색어가 있거나 검색창을 구분할 수 없습니다. 통합 검색을 비우거나 닫아 주세요.");
            if (!field.IsEmpty && !VisibleInGame(window,field))
                throw new InvalidOperationException("통합 검색을 가린 창을 옮긴 후 다시 시작하세요.");
            return field;
        }

        private Rectangle ExistingBag(Rectangle window, Bitmap frame, CrystalReader reader)
        {
            SessionFrame(window,frame);
            var icon = reader.FindIcon(frame);
            if (!icon.IsEmpty && !VisibleInGame(window,icon))
                throw new InvalidOperationException("인벤토리 돋보기가 가려져 있어 I를 누르지 않았습니다.");
            return icon;
        }

        private int? SearchInventory(Rectangle window, Bitmap frame)
        {
            if (!koreanAvailable) { CrystalWarning("한국어 OCR 필요"); return null; }
            if (stopKey=='I' || vk=='I' || stopKey==13 || vk==13)
            { CrystalWarning("I 또는 Enter 키 중복"); return null; }
            using (var reader = new CrystalReader())
            {
                bool entered;
                Rectangle field = ExistingSearch(window,frame,reader,out entered);
                if (field.IsEmpty)
                {
                    bagButton = ExistingBag(window,frame,reader);
                    if (bagButton.IsEmpty && !reader.AmbiguousIcon)
                    {
                        PauseForUi(window,130);
                        field = ExistingSearch(window,frame,reader,out entered);
                        if (field.IsEmpty) bagButton = ExistingBag(window,frame,reader);
                    }
                }

                if (field.IsEmpty)
                {
                    if (reader.AmbiguousIcon)
                        throw new InvalidOperationException("인벤토리 돋보기가 여러 개 보여 I를 누르지 않았습니다. 겹친 창을 확인하세요.");
                    if (bagButton.IsEmpty)
                    {
                        SessionKey(window,'I');
                        bagButton = Locate(window,frame,reader.FindIcon,2200);
                        if (bagButton.IsEmpty)
                        {
                            CrystalWarning("I 입력 후 돋보기 미확인 · 재입력 생략");
                            return null;
                        }
                        ownBag = true;
                        Log("인벤토리 열기  ·  I 한 번 입력");
                    }
                    else Log("기존 인벤토리 사용  ·  I 입력 생략");

                    ClickVerified(window,frame,BagLens,bagButton,delegate(Bitmap image) {
                        return reader.FindIconAtHover(image,bagButton);
                    },false,reader.FindIcon);
                    field = Locate(window,frame,reader.InputField,1050);
                    entered = field.IsEmpty;
                    if (entered) field = Locate(window,frame,reader.FindEnteredField,1000);
                    if (field.IsEmpty)
                    {
                        if (reader.SearchOpen(frame))
                            throw new InvalidOperationException("검색어가 남아 있어 변경하지 않았습니다. 통합 검색을 비워 주세요.");
                        CrystalWarning("검색 입력란 미확인");
                        RestoreInventory(window,frame,reader);
                        return null;
                    }
                    ownSearch = true;
                }
                else Log("기존 통합 검색 사용  ·  I와 돋보기 입력 생략");

                crystalField = field;
                Log("통합 검색  ·  " + AreaLabel(field) + (entered ? "  ·  기존 검색어" : "  ·  입력란"));
                if (entered)
                {
                    // The existing panel may contain cached numbers from a prior
                    // session. Refresh the verified result without retyping.
                    SessionFrame(window,frame);
                    var button = reader.RefreshButton(frame,field);
                    if (!VisibleInGame(window,button))
                        throw new InvalidOperationException("검색 결과의 돋보기를 확인할 수 없습니다. 통합 검색을 확인하세요.");
                    ClickVerified(window,frame,RefreshLens,button,delegate(Bitmap image) { return reader.RefreshButton(image,field); });
                    Log("기존 검색 결과 갱신  ·  검색어 재입력 생략");
                }
                else
                {
                    Func<Bitmap,Rectangle> inputArea = delegate(Bitmap image) { return reader.InputClickArea(image,field); };
                    var input = Locate(window,frame,inputArea,450);
                    if (input.IsEmpty) throw new InvalidOperationException("검색 입력란의 빈 공간을 확인하지 못했습니다.");
                    ClickVerified(window,frame,SearchBox,input,inputArea);
                    foreach (char c in "생명의 결정")
                    {
                        EnsureSession(window);
                        Tap(Desktop.Unicode(c));
                        PauseForUi(window,18);
                    }
                    PauseForUi(window,180);
                    var clear = new Point(window.X+field.Right+field.Width/2,window.Y+field.Top+field.Height/2);
                    EnsureSession(window);
                    if (window.Contains(clear) && Desktop.PointProblem(target,clear)==null) Desktop.MoveProblem(clear);
                    if (!WaitForQuery(window,frame,reader,field))
                    {
                        CrystalWarning("검색어 미확인 · Enter 생략");
                        if (!reader.InputField(frame).IsEmpty || !reader.SearchOpen(frame))
                            RestoreInventory(window,frame,reader);
                        else throw new InvalidOperationException("입력된 검색어를 확인하지 못했습니다. 통합 검색을 닫은 후 다시 시작하세요.");
                        return null;
                    }
                    SessionKey(window,13);
                }
                PauseForUi(window,350);
                int? result = ReadCrystalPair(window,frame,reader,3000);
                if (!result.HasValue) CrystalWarning("귀속 제외 수량 미확인");
                if (result.HasValue || !ownSearch)
                {
                    try
                    {
                        CheckPanel();
                        if (report != null) ProbePoints(window);
                    }
                    catch (InvalidOperationException)
                    {
                        if (!cancelled && Desktop.IsActive(target)) RestoreInventory(window,frame,reader);
                        throw;
                    }
                }
                if (!checkOnly && (result.HasValue || !ownSearch))
                    ReleaseFocus(window,frame,reader,field,true);
                if (checkOnly || !result.HasValue) RestoreInventory(window,frame,reader);
                else
                {
                    lastCrystal = result;
                    Log("일반 결정 수량 추적  ·  통합 검색 유지");
                }
                return result;
            }
        }

        // Refresh only a verified button, after a catch with no observed
        // change. No retyping, I, Esc or clicks while following the bite.
        private void RefreshIfNeeded(Rectangle window, Bitmap frame, bool final)
        {
            if (crystalField.IsEmpty || !lastCrystal.HasValue || !atCast.HasValue ||
                lastCrystal!=atCast || refreshedCast==sequence.CastId ||
                (sequence.Stage!=Phase.Cooldown && sequence.Stage!=Phase.MissionComplete)) return;
            long left = sequence.ResumeAt - Elapsed;
            if (!final && (left>2600 || left<1400 || sequence.CheckingLastResult || triedRefresh==sequence.CastId)) return;
            triedRefresh = sequence.CastId;
            using (var reader = new CrystalReader())
            {
                SessionFrame(window,frame);
                var button = reader.RefreshButton(frame,crystalField);
                if (!VisibleInGame(window,button) || !VisibleInGame(window,crystalField)) return;
                if (!final && Finished()) return;
                if (!ClickVerified(window,frame,RefreshLens,button,delegate(Bitmap image) {
                    return reader.RefreshButton(image,crystalField);
                },!final)) return;
                refreshedCast = sequence.CastId;
                Log("보상 반영 확인  ·  통합 검색 한 번 새로 고침");
                if (final) PauseForUi(window,320);
                else if (!Finished()) ReleaseFocus(window,frame,reader,crystalField,true);
            }
        }

        private void RestoreInventory(Rectangle window, Bitmap frame, CrystalReader reader)
        {
            if (cancelled) return;
            if (ownSearch && !crystalField.IsEmpty)
            {
                for (int attempt=0;attempt<2;attempt++)
                {
                    SessionFrame(window,frame);
                    var empty = reader.InputField(frame);
                    if (!VisibleInGame(window,crystalField) ||
                        (!reader.HasSearch(frame,crystalField) && (empty.IsEmpty || !Close(empty.Location,crystalField.Location)))) break;
                    SessionKey(window,27);
                    PauseForUi(window,180);
                }
                SessionFrame(window,frame);
                if (reader.SearchOpen(frame) || reader.HasSearch(frame,crystalField))
                    throw new InvalidOperationException("통합 검색이 닫히지 않아 추가 입력을 중단했습니다.");
                ownSearch = false;
                crystalField = Rectangle.Empty;
            }
            if (!ownBag) return;
            Rectangle current = Locate(window,frame,reader.FindIcon,650);
            if (current.IsEmpty || !Close(current.Location,bagButton.Location) || reader.SearchOpen(frame)) return;
            SessionKey(window,'I');
            ownBag = false;
            PauseForUi(window,160);
            if (!Locate(window,frame,reader.FindIcon,0).IsEmpty)
                throw new InvalidOperationException("인벤토리가 닫히지 않았습니다. 창 상태를 확인하세요.");
        }

        private void FinishInventory(Rectangle window, Bitmap frame, bool normal)
        {
            if (!Totals.CrystalsStart.HasValue || crystalField.IsEmpty) return;
            if (!normal || cancelled)
            {
                // No input or new search on stop. The result is marked as a
                // last observation instead of claiming a fresh final reading.
                return;
            }
            using (var reader = new CrystalReader())
            {
                Rectangle found = Locate(window,frame,reader.FindEnteredField,500);
                if (!found.IsEmpty) crystalField = found;
                RefreshIfNeeded(window,frame,true);
                Totals.CrystalsEnd = ReadCrystalPair(window,frame,reader,1300);
                if (!Totals.CrystalsEnd.HasValue) CrystalWarning("종료 수량 미확인 · 마지막 관측값만 유지");
                RestoreInventory(window,frame,reader);
            }
        }
    }
}

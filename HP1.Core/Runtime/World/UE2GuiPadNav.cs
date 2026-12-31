// HP3 GAMEPAD IN THE GUI MENUS — IMPROVEMENT, NOT ORIGINAL (D-75 extended to HP3, author 2026-12-13; the scheme below author
// 2026-12-28: DECISIONS.md "HP3 menus: gamepad navigation by rows and columns", audit/DEFERRED_DEBT_2026-10-04.md D-75 "HP3").
// Read-only helpers for UEInput.Hp3Gamepad.cs: which GUI controller takes the keys now, and the page's layout for the pad
// (PadLayout): the d-pad's stops as a grid of rows and columns, and the tab strips the shoulder buttons step. Nothing here
// writes Core state; the cursor moves only through MouseX / MouseY axis events on the shipped path
// (UGUIController::NativeKeyEvent: MouseX += Delta * MenuMouseSens, MouseY -= Delta * MenuMouseSens, then LookUnderCursor).
using System;
using System.Collections.Generic;
using UELib.Core;

namespace HP1.UEScript
{
    public static partial class UE2Gui
    {
        // The controller MasterProcessKeyEvent hands every key to (a GlobalInteractions GUIController with bNativeEvents and
        // bActive): while one is there a menu takes the keys (its NativeKeyEvent answers 1 for every key), else the bindings do.
        public static UEObject ActiveController(UEObject master)
        {
            if (master?.GetProp("GlobalInteractions") is not List<object> g) return null;
            foreach (object o in g)
                if (o is UEObject it && UEInterpreter.ClassIsA(it.Class, "GUIController") && B(it, "bNativeEvents") && B(it, "bActive"))
                    return it;
            return null;
        }

        // The controls of the controller's ActivePage a pad click can operate, centres in the cursor's space (Bounds, as the hit
        // test reads them): a shown component that takes a click — bVisible, bAcceptsInput, not MSAT_Disabled (4), its OnClick
        // or OnMousePressed delegate bound (UGUIComponent::MouseReleased calls OnClick, GUIButton and the input page's key
        // buttons bind it; UGUIComponent::MousePressed calls OnMousePressed, the only handler of the Load / New Game pages' save
        // slots, HPPageLoadGame.InitComponent: btnGame0..5Mask.OnMousePressed = GameButtonOnPressed) — and that the click's own
        // hit test reaches at its centre (UnderCursor of the page, the body LookUnderCursor uses), so covered and pass-through
        // controls drop out. Tree order (the page's Controls, depth first). PadLayout sorts them into stops, tabs and parts.
        public static List<(UEObject C, float X, float Y)> PadTargets(UEObject ctl, IUE2GuiScript script)
            => PadWalk(ctl, script, c => DelegateBound(c, "__OnClick__Delegate") || DelegateBound(c, "__OnMousePressed__Delegate"));

        // NOT ORIGINAL (phone touch controls, author 2026-12-30): the page holds a shown, enabled component that takes a
        // click (PadTargets' test without its hit test, which runs script delegates). Read only; no allocation.
        public static bool HasClickTarget(UEObject page, int depth = 0)
        {
            if (page.GetProp("Controls") is not List<object> kids || depth > 32) return false;
            foreach (object k in kids)
                if (k is UEObject c && B(c, "bVisible")
                    && (B(c, "bAcceptsInput") && Byte(c, "MenuState") != 4 && (DelegateBound(c, "__OnClick__Delegate") || DelegateBound(c, "__OnMousePressed__Delegate"))
                        || HasClickTarget(c, depth + 1)))
                    return true;
            return false;
        }

        // A check's aid (tools/hp3/pad_menu_check.py, read only): the same walk with every mouse handler a component may bind
        // (OnClick, OnMousePressed, OnMouseRelease, OnDblClick), so a control the pad cannot reach shows as one missing from
        // PadLayout's stops, tabs and parts.
        public static List<(UEObject C, float X, float Y)> PadMouseControls(UEObject ctl, IUE2GuiScript script)
            => PadWalk(ctl, script, c => DelegateBound(c, "__OnClick__Delegate") || DelegateBound(c, "__OnMousePressed__Delegate")
                || DelegateBound(c, "__OnMouseRelease__Delegate") || DelegateBound(c, "__OnDblClick__Delegate"));

        static List<(UEObject C, float X, float Y)> PadWalk(UEObject ctl, IUE2GuiScript script, Func<UEObject, bool> handles)
        {
            var found = new List<(UEObject, float, float)>();
            if (ctl is null || O(ctl, "ActivePage") is not UEObject page) return found;
            void Walk(UEObject c, int depth)
            {
                if (c is null || depth > 32) return;
                if (B(c, "bVisible") && B(c, "bAcceptsInput") && Byte(c, "MenuState") != 4 && handles(c))
                {
                    float l = UEValue.AsFloat(Elem(c, "Bounds", 0)), t = UEValue.AsFloat(Elem(c, "Bounds", 1));
                    float r = UEValue.AsFloat(Elem(c, "Bounds", 2)), b = UEValue.AsFloat(Elem(c, "Bounds", 3));
                    float x = (l + r) / 2f, y = (t + b) / 2f;
                    if (r > l && b > t && ReferenceEquals(UnderCursor(page, x, y, script), c)) found.Add((c, x, y));
                }
                if (c.GetProp("Controls") is List<object> kids)
                    foreach (object k in kids) Walk(k as UEObject, depth + 1);
            }
            Walk(page, 0);
            return found;
        }

        // ── The page's layout for the pad (author 2026-12-28) ────────────────────────────────────────────────────────────────
        // A d-pad stop: the control the cursor goes onto (C, at X / Y) and its cell's rectangle in the grid (L, T, R, B); Row /
        // Col its row and column, To the stop a press Up / Right / Down / Left moves to (an index of PadPage.Stops, -1: none).
        public sealed class PadStop
        {
            public UEObject C;
            public float X, Y, L, T, R, B;
            public int Row, Col;
            public readonly int[] To = { -1, -1, -1, -1 };
        }

        // Stops: the d-pad's, in reading order (rows top to bottom, in a row left to right); the first one is the first stop.
        // Tabs: the page's tab strips top to bottom, each left to right with Current the shown tab's index (not clickable);
        // LB / RB step the first strip, LT / RT the second. Parts: click targets a stop stands for (a combo box's text).
        public sealed class PadPage
        {
            public readonly List<PadStop> Stops = new();
            public readonly List<(List<UEObject> Tabs, int Current)> Strips = new();
            public readonly List<UEObject> Parts = new();
        }

        // Two edges of the layout are the same edge when closer than this (GUI units): rectangles the pages lay out from the
        // same fractions differ by float rounding only (a slot's bottom 136 + 128 against its name plate's top 264).
        const float PadEdge = 0.5f;
        static (float L, float T, float R, float B) Rect(UEObject c)
            => (UEValue.AsFloat(Elem(c, "Bounds", 0)), UEValue.AsFloat(Elem(c, "Bounds", 1)), UEValue.AsFloat(Elem(c, "Bounds", 2)), UEValue.AsFloat(Elem(c, "Bounds", 3)));

        // One general rule for every page, from the controls' real geometry (Bounds) and the GUI tree, no page or asset named:
        //   * a tab strip: a shown control that is drawn focused but takes no input (MenuState MSAT_Focused with bAcceptsInput
        //     off: how the pages mark the open tab, HPPageMainMenu's subclasses / Tab_Options.InitComponent:
        //     MenuStateChange(2), bAcceptsInput = false) with the mouse-taking controls of its class beside it in the same
        //     owner — the same top and bottom, not overlapping it. The strip's click targets are the tabs the shoulder buttons
        //     step (a disabled tab is in the strip but is no click target, so no tab to step to); none of the
        //     strip is a d-pad stop;
        //   * a combo box is one stop, its list button (GUIComboBox.MyShowListBtn, the click that shows the list), with the
        //     whole box as its cell; the box's text (Edit: HPGUIComboBox makes its press a no-op) is a part, not a stop;
        //   * every other click target is a stop with its own Bounds as the cell;
        //   * units: stops and the page's other shown mouse-taking controls (plates, frames, disabled parts) that touch or
        //     overlap form one unit (a save slot's picture, the name plate under it and the plate's combo box: one slot, the
        //     stops in it side by side);
        //   * rows: units whose vertical extents overlap (transitively); columns: units whose horizontal extents overlap. A
        //     cell (row, column) holds its stops left to right;
        //   * Left / Right: the previous / next stop of the row. Up / Down: the nearest row above / below whose cell of this
        //     column holds a stop at the same place in the cell. Both are prev / next of one ordered list, so a move and its
        //     opposite always return (no wrap, a press with nothing there does nothing);
        //   * a row no column joins to the rows above (corner buttons beside a block of slots narrower than the page) joins
        //     the row above it by nearness: a stop of it and a stop of the row above that are each the other's horizontally
        //     nearest (the leftmost on a tie) and have no Up / Down link yet link Up / Down.
        public static PadPage PadLayout(UEObject ctl, IUE2GuiScript script)
        {
            var page = new PadPage();
            if (ctl is null || O(ctl, "ActivePage") is not UEObject root) return page;
            var targets = PadTargets(ctl, script);
            bool Target(UEObject c) => targets.Exists(t => ReferenceEquals(t.C, c));

            // the shown tree: tab markers, and every mouse-taking control (the units' glue)
            var shown = new List<UEObject>();
            void Walk(UEObject c, int depth)
            {
                if (c is null || depth > 32 || !B(c, "bVisible")) return;
                if (depth > 0) shown.Add(c);
                if (c.GetProp("Controls") is List<object> kids)
                    foreach (object k in kids) Walk(k as UEObject, depth + 1);
            }
            Walk(root, 0);
            var inStrip = new HashSet<UEObject>(ReferenceEqualityComparer.Instance);
            foreach (UEObject m in shown)
            {
                if (Byte(m, "MenuState") != 2 || B(m, "bAcceptsInput") || O(m, "MenuOwner")?.GetProp("Controls") is not List<object> sibs) continue;
                var mr = Rect(m);
                if (!(mr.R > mr.L && mr.B > mr.T)) continue;
                var strip = new List<UEObject> { m };
                foreach (object o in sibs)
                    if (o is UEObject s && !ReferenceEquals(s, m) && ReferenceEquals(s.Class, m.Class) && B(s, "bVisible") && B(s, "bAcceptsInput") && Rect(s) is var sr
                        && Math.Abs(sr.T - mr.T) < PadEdge && Math.Abs(sr.B - mr.B) < PadEdge && (sr.R <= mr.L + PadEdge || sr.L >= mr.R - PadEdge))
                        strip.Add(s);
                if (strip.Count < 2) continue;
                strip.Sort((a, b) => Rect(a).L.CompareTo(Rect(b).L));
                foreach (UEObject s in strip) inStrip.Add(s);
                page.Strips.Add((strip.FindAll(s => ReferenceEquals(s, m) || Target(s)), 0));
            }
            page.Strips.Sort((a, b) => Rect(a.Tabs[0]).T.CompareTo(Rect(b.Tabs[0]).T));
            for (int i = 0; i < page.Strips.Count; i++)
                page.Strips[i] = (page.Strips[i].Tabs, page.Strips[i].Tabs.FindIndex(s => !Target(s)));

            foreach (var (c, x, y) in targets)
            {
                if (inStrip.Contains(c)) continue;
                var r = Rect(c);
                if (O(c, "MenuOwner") is UEObject box && UEInterpreter.ClassIsA(box.Class, "GUIComboBox") && O(box, "MyShowListBtn") is UEObject btn)
                {
                    if (ReferenceEquals(c, btn)) r = Rect(box);
                    else if (ReferenceEquals(c, O(box, "Edit")) && Target(btn)) { page.Parts.Add(c); continue; }
                }
                page.Stops.Add(new PadStop { C = c, X = x, Y = y, L = r.L, T = r.T, R = r.R, B = r.B });
            }
            int n = page.Stops.Count;
            if (n == 0) return page;

            // units: union of touching rectangles over the stops' cells and the other mouse-taking controls
            var rects = new List<(float L, float T, float R, float B)>();
            foreach (PadStop s in page.Stops) rects.Add((s.L, s.T, s.R, s.B));
            foreach (UEObject c in shown)
                if (B(c, "bAcceptsInput") && !inStrip.Contains(c) && !page.Stops.Exists(s => ReferenceEquals(s.C, c)) && Rect(c) is var r && r.R > r.L && r.B > r.T)
                    rects.Add(r);
            int[] unit = Groups(rects.Count, (a, b) => rects[a].L <= rects[b].R + PadEdge && rects[b].L <= rects[a].R + PadEdge
                && rects[a].T <= rects[b].B + PadEdge && rects[b].T <= rects[a].B + PadEdge);
            var ext = new (float L, float T, float R, float B)[n];
            for (int i = 0; i < n; i++)
            {
                ext[i] = rects[i];
                for (int j = 0; j < rects.Count; j++)
                    if (unit[j] == unit[i])
                        ext[i] = (Math.Min(ext[i].L, rects[j].L), Math.Min(ext[i].T, rects[j].T), Math.Max(ext[i].R, rects[j].R), Math.Max(ext[i].B, rects[j].B));
            }
            int[] row = Ranked(Groups(n, (a, b) => ext[a].T < ext[b].B && ext[b].T < ext[a].B), i => ext[i].T);
            int[] col = Ranked(Groups(n, (a, b) => ext[a].L < ext[b].R && ext[b].L < ext[a].R), i => ext[i].L);
            for (int i = 0; i < n; i++) { page.Stops[i].Row = row[i]; page.Stops[i].Col = col[i]; }
            page.Stops.Sort((a, b) => a.Row != b.Row ? a.Row.CompareTo(b.Row) : a.Col != b.Col ? a.Col.CompareTo(b.Col)
                : a.X != b.X ? a.X.CompareTo(b.X) : a.Y.CompareTo(b.Y));
            // the place of each stop in its cell, then the links
            var place = new int[n];
            for (int i = 1; i < n; i++)
                place[i] = page.Stops[i].Row == page.Stops[i - 1].Row && page.Stops[i].Col == page.Stops[i - 1].Col ? place[i - 1] + 1 : 0;
            for (int i = 0; i < n; i++)
            {
                PadStop s = page.Stops[i];
                if (i + 1 < n && page.Stops[i + 1].Row == s.Row) { s.To[1] = i + 1; page.Stops[i + 1].To[3] = i; }
                for (int j = i + 1; j < n; j++)
                    if (page.Stops[j].Row > s.Row && page.Stops[j].Col == s.Col && place[j] == place[i]) { s.To[2] = j; page.Stops[j].To[0] = i; break; }
            }
            for (int i = 0, end; i < n; i = end)
            {
                for (end = i; end < n && page.Stops[end].Row == page.Stops[i].Row; end++) { }
                int up = i - 1, first = i;
                while (first > 0 && page.Stops[first - 1].Row == page.Stops[up < 0 ? 0 : up].Row) first--;
                bool joined = up < 0;
                for (int j = i; j < end; j++) joined |= page.Stops[j].To[0] >= 0;
                if (joined) continue;
                int Nearest(int from, int a, int b)
                {
                    int best = a;
                    for (int k = a + 1; k < b; k++)
                        if (Math.Abs(page.Stops[k].X - page.Stops[from].X) < Math.Abs(page.Stops[best].X - page.Stops[from].X)) best = k;
                    return best;
                }
                for (int j = i; j < end; j++)
                {
                    int a = Nearest(j, first, up + 1);
                    if (Nearest(a, i, end) == j && page.Stops[a].To[2] < 0) { page.Stops[a].To[2] = j; page.Stops[j].To[0] = a; }
                }
            }
            return page;
        }

        // Connected groups of 0..n-1 under a symmetric relation: each item's group id (its lowest member).
        static int[] Groups(int n, Func<int, int, bool> joined)
        {
            var g = new int[n];
            for (int i = 0; i < n; i++) g[i] = i;
            int Find(int i) { while (g[i] != i) i = g[i] = g[g[i]]; return i; }
            for (int i = 0; i < n; i++)
                for (int j = i + 1; j < n; j++)
                    if (joined(i, j)) { int a = Find(i), b = Find(j); if (a != b) g[Math.Max(a, b)] = Math.Min(a, b); }
            for (int i = 0; i < n; i++) g[i] = Find(i);
            return g;
        }

        // The groups numbered 0, 1, ... by their least key (a row's top, a column's left).
        static int[] Ranked(int[] group, Func<int, float> key)
        {
            var least = new SortedDictionary<int, float>();
            for (int i = 0; i < group.Length; i++)
                least[group[i]] = least.TryGetValue(group[i], out float k) ? Math.Min(k, key(i)) : key(i);
            var order = new List<int>(least.Keys);
            order.Sort((a, b) => least[a] != least[b] ? least[a].CompareTo(least[b]) : a.CompareTo(b));
            var rank = new int[group.Length];
            for (int i = 0; i < group.Length; i++) rank[i] = order.IndexOf(group[i]);
            return rank;
        }

        // The combo box on the active page whose list is open (GUIComboBox.ShowListBox: MyListBox shown, List focused), and its
        // list; none: (null, null). While it is open the pad treats it as modal (UEInput.Hp3Gamepad.cs).
        public static (UEObject Combo, UEObject List) PadOpenList(UEObject ctl)
        {
            (UEObject, UEObject) hit = default;
            void Walk(UEObject c, int depth)
            {
                if (c is null || depth > 32 || hit.Item1 is not null || !B(c, "bVisible")) return;
                if (UEInterpreter.ClassIsA(c.Class, "GUIComboBox") && O(c, "MyListBox") is UEObject lb && B(lb, "bVisible")
                    && O(c, "List") is UEObject list) { hit = (c, list); return; }
                if (c.GetProp("Controls") is List<object> kids)
                    foreach (object k in kids) Walk(k as UEObject, depth + 1);
            }
            if (ctl is not null && O(ctl, "ActivePage") is UEObject page) Walk(page, 0);
            return hit;
        }

        // A slider's point for its current Value: the cursor x a click maps back to it (GUISlider.InternalCapturedMouseMove:
        // Perc = (MouseX - ActualLeft()) / ActualWidth(), Value = (MaxValue - MinValue) * Perc + MinValue, int() for
        // bIntSlider), +0.5 so the int slider's truncation keeps the value, inside Bounds (the hit test misses the right edge); y the vertical centre.
        public static (float X, float Y) PadSliderPoint(UEObject s)
        {
            float min = s.GetF("MinValue"), max = s.GetF("MaxValue"), v = s.GetF("Value");
            float perc = max > min ? Math.Clamp((v - min) / (max - min), 0f, 1f) : 0f;
            float x = ActualLeft(s).ToFloat() + ActualWidth(s).ToFloat() * perc + 0.5f;
            float l = UEValue.AsFloat(Elem(s, "Bounds", 0)), r = UEValue.AsFloat(Elem(s, "Bounds", 2));
            return (Math.Clamp(x, l, Math.Max(l, r - 1f)), (UEValue.AsFloat(Elem(s, "Bounds", 1)) + UEValue.AsFloat(Elem(s, "Bounds", 3))) / 2f);
        }

        // The centre of a shown list's row of item `item` (GUIVertList.InternalOnClick: row = int(MouseY - ClientBounds[1]),
        // item = Top + row / ItemHeight, so a click there picks that item); null while the list has no drawn rows (ItemsPerPage 0)
        // or the item is out of view.
        public static (float X, float Y)? PadListRow(UEObject list, int item)
        {
            int per = list.GetI("ItemsPerPage"), h = list.GetI("ItemHeight");
            int row = item - list.GetI("Top");
            if (per <= 0 || h <= 0 || row < 0 || row >= per) return null;
            float l = UEValue.AsFloat(Elem(list, "ClientBounds", 0)), t = UEValue.AsFloat(Elem(list, "ClientBounds", 1));
            float r = UEValue.AsFloat(Elem(list, "ClientBounds", 2));
            return ((l + r) / 2f, t + row * h + h / 2f);
        }

        // The cursor's point is inside the control's Bounds.
        public static bool PadInside(UEObject c, float x, float y)
            => x >= UEValue.AsFloat(Elem(c, "Bounds", 0)) && x <= UEValue.AsFloat(Elem(c, "Bounds", 2))
               && y >= UEValue.AsFloat(Elem(c, "Bounds", 1)) && y <= UEValue.AsFloat(Elem(c, "Bounds", 3));

        // A key the control's own keyboard path takes (GUIComponent::NativeKeyEvent's OnKeyEvent(Key, IST_Press, 0), the call a
        // focused control gets): IK_Left / IK_Right step a GUISlider (InternalOnKeyEvent -> Adjust -> OnChange).
        public static bool PadKey(UEObject c, byte key, IUE2GuiScript script)
            => DelegateBound(c, "__OnKeyEvent__Delegate") && UEValue.ToBool(script.Delegate(c, "OnKeyEvent", new object[] { key, (byte)1, 0f }));
    }
}

// NOT ORIGINAL (author 2026-12-29, DECISIONS "Phones: one Options button", mockup A's "sheet" frame): the sheet the start
// screen's "Settings" opens on the right, over the dimmed stage — "This game" (the language when the edition has several,
// the mods of HP1 / HP2, the run journal,
// Reset Settings) and "HPEngine" (the on-screen controls' editor, About). A row opens the same
// page or dialog as before; Back from it returns here, on that row. "Done", B / Escape / the system's Back, the pad's
// Start or a tap beside the sheet close it.
using System.Globalization;
using HPEngine.Launcher;
using HPEngine.Packaging;

namespace HPEngine
{
    static unsafe partial class MobileShell
    {
        static float _sheetX;   // the sheet's left edge in the frame on the screen; 0 until it is composed: nothing is beside it

        static void OpenSheet() { _page = Page.Sheet; _focus = null; _sheetX = 0; _dirty = true; }

        static void StartButton(string by)
        {
            if (_page == Page.Main || Hp2Page) Activate(Items.Find(i => i.Id == "options"), by);
            else if (_page == Page.Sheet) Back(by);
        }

        // What a finger or the mouse is on: an item, or the dimmed stage beside the open sheet.
        static string Pressable(float x, float y) => At(x, y)?.Id ?? (_page == Page.Sheet && x < _sheetX ? "outside" : null);

        static void Release(float x, float y, string by)
        {
            if (At(x, y) is { } it) Activate(it, by);
            else Back(by + " beside the sheet");
        }

        // Up and Down walk "Done" and the rows that can be used, without a wrap; Left and Right do nothing.
        static void StepSheet(int dir, string by)
        {
            if (dir is not (0 or 2)) return;
            var list = Items.Where(i => i.Enabled).ToList();
            int i = list.FindIndex(x => x.Id == _focus) + (dir == 2 ? 1 : -1);
            if (i >= 0 && i < list.Count) Focus(list[i].Id, by);
        }

        static void ComposeSheet(Arrangement at)
        {
            float k = at.K;
            var pal = Palettes[_sel];
            var game = _games[_sel];
            var info = Info();
            float padL = (at.Tablet ? 32 : 22) * k, padR = MathF.Max(padL, _safe.R + 6 * k), content = (at.Tablet ? 416 : 368) * k;
            float x0 = _sheetX = MathF.Max(0, MathF.Round(_w - padL - content - padR)), x = x0 + padL;
            content = MathF.Min(content, _w - x - padR);
            for (int j = 0; j < _h; j++)
            {
                for (int i = 0; i < (int)x0; i++) Blend(i, j, default, 0.45f);
                for (int i = (int)x0; i < _w; i++) Blend(i, j, pal.Mid, 1f);
            }
            Round(x0, 0, MathF.Max(1, k), _h, 0, White, 0.18f);

            float y = _safe.T + (at.Tablet ? 36 : 14) * k, h = 44 * k;
            int headPx = (int)MathF.Round(28 * k), donePx = (int)MathF.Round(15 * k);
            Text(Tr.T("Settings"), x, y + (h - Glyph(true, ' ', headPx).H) / 2, headPx, true, pal.Title);
            string done = Tr.T("Done");
            float dw = Measure(done, donePx, false) + 36 * k;
            Items.Add(new Item { Id = "done", Label = done, X = x + content - dw, Y = y, W = dw, H = h, Kind = Kind.Small });
            y += h + 2 * k;

            int secPx = (int)MathF.Round(12 * k), px = (int)MathF.Round((at.Tablet ? 18 : 16) * k), valuePx = (int)MathF.Round(15 * k);
            bool mods = game.Ready && game.N < 3, language = info.Menu is { Visible: true }, saves = PlatformActions.Current.TransfersSaves;
            // the rows share what is left of a phone's height under the two section heads
            int rows = 4 + (language ? 1 : 0) + (mods ? 1 : 0) + (saves ? 1 : 0) + (TouchEditor ? 1 : 0);
            float left = _h - _safe.B - 6 * k - y - 2 * (16 * k + secPx * 1.3f);
            float rowH = MathF.Min((at.Tablet ? 56 : 45) * k, left / rows - k);
            void Section(string title)
            {
                y += 9 * k;
                Text(title, x + 12 * k, y, secPx, false, pal.Dim);
                y += secPx * 1.3f + 7 * k;   // clear of the first row's ring
            }
            // a label at the left, what it holds (and the mark that it opens something) at the right
            var said = new List<string>();   // for the check's line
            void Row(string id, string label, string value, bool enabled = true, bool opens = true)
            {
                said.Add(value == null ? id : id + "=" + value);
                var it = new Item { Id = id, Label = label, X = x, Y = y, W = content, H = rowH, Enabled = enabled, Kind = Kind.Secondary };
                it.Draw = () =>
                {
                    float r = 10 * k, a = it.Enabled ? 1f : 0.4f;
                    if (Focused(it)) { Ring(it, r); Round(it.X, it.Y, it.W, it.H, r, pal.Mid, 1f); Round(it.X, it.Y, it.W, it.H, r, White, 0.07f); }
                    else Round(it.X, it.Y + it.H - MathF.Max(1, k), it.W, MathF.Max(1, k), 0, White, 0.08f);
                    Text(it.Label, it.X + 12 * k, it.Y + (it.H - Glyph(false, ' ', px).H) / 2, px, false, pal.Text, a);
                    float mark = opens ? 14 * k : 0, right = it.X + it.W - 12 * k;
                    if (opens) Text("›", right - Measure("›", valuePx, false), it.Y + (it.H - Glyph(false, ' ', valuePx).H) / 2, valuePx, false, pal.Dim, a);
                    if (value == null) return;
                    string v = Fit(value, valuePx, it.W - 36 * k - mark - Measure(it.Label, px, false));
                    Text(v, right - mark - Measure(v, valuePx, false), it.Y + (it.H - Glyph(false, ' ', valuePx).H) / 2, valuePx, false, pal.Dim, it.Enabled ? 1f : 0.7f);
                };
                Items.Add(it);
                y += rowH + k;
            }
            Section(Tr.T("This game").ToUpper(CultureInfo.InvariantCulture));
            if (info.Menu is { Visible: true } m) Row("language", Tr.T("Language"), LanguageLabel(m, m.Index));
            if (mods)
                Row("mods", Tr.T("Mods"), info.Mods == 0 ? Tr.T("None") : Tr.F("%@ of %@ on", info.ModsOn.ToString(CultureInfo.InvariantCulture), info.Mods.ToString(CultureInfo.InvariantCulture)));
            bool log = info.Log != null;
            Row("sharelog", Tr.T("Share log"), Tr.T(log ? "last run" : "Play once first"), log, log);
            if (saves) Row("saves", Tr.T("Saved games"), null, game.Ready);
            Row("resetsettings", Tr.T("Reset Settings…"), null, game.Ready);   // the launchers' row
            Section("HPENGINE");
            Row("uilanguage", Tr.T("Launcher language"), Tr.ChoiceLabel(UiChoice()));
            if (TouchEditor) Row("touch", Tr.T("Touch controls"), null);
            Row("about", Tr.T("About"), AppVersion.Current);
            Console.WriteLine($"[Shell] sheet: game {_sel + 1}: {string.Join("; ", said)}");
            if (!Items.Exists(i => i.Id == _focus && i.Enabled)) _focus = Items.Find(i => i.Enabled && i.Id != "done").Id;
        }
    }
}

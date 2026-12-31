// NOT ORIGINAL (author 2026-12-29 / 30): what the start screen's rows and the sheet (MobileShell.Sheet.cs) show of the
// game on the stage — the services' (hpengine/packaging/PhoneFolders.cs, PhoneMods.cs, GameLanguage.cs), read when the
// stage or the game changes and when the app returns to the front, never per frame — the stage's cursor, and what the
// pages behind the sheet share.
using System.Globalization;
using HPEngine.Launcher;
using HPEngine.Packaging;

namespace HPEngine
{
    static unsafe partial class MobileShell
    {
        // What the rows say about the game on the stage. Menu null: the game is not there or its files did not read.
        sealed record StageInfo(int Game, LanguageMenu Menu, int ModsOn, int Mods, string Log);
        static readonly StageInfo[] _info = new StageInfo[3];   // per game: a transition shows two
        static int _infoVersion;
        static void Invalidate() { Array.Clear(_info); _infoVersion++; _mods = null; }

        static StageInfo Info()
        {
            if (_info[_sel] is { } known) return known;
            var game = _games[_sel];
            LanguageMenu menu = null;
            int on = 0, mods = 0;
            string log = null;
            try
            {
                log = PhoneFolders.LastRunLog(_documents, game.N);
                if (game.Ready)
                {
                    menu = GameLanguage.Menu(game.Root, PhoneFolders.DataDir(_documents, game.N));
                    if (game.N < 3) { var rows = new PhoneMods(_documents, game.N, game.Root).Rows(); mods = rows.Count; on = rows.Count(r => r.Enabled); }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Console.Error.WriteLine($"[Shell] game {game.N}: {e.Message}"); }
            return _info[_sel] = new(_sel, menu, on, mods, log);
        }

        static string LanguageLabel(LanguageMenu m, int i) =>
            m.Codes[i] == m.Unavailable && m.Unavailable != null ? Tr.F(GameLanguage.UnavailableLabel, m.Unavailable) : Tr.T(m.Labels[i]);

        // `s` cut at its end, with an ellipsis, to `width`.
        static string Fit(string s, int px, float width)
        {
            if (Measure(s, px, false) <= width) return s;
            int n = s.Length;
            while (n > 0 && Measure(s[..n].TrimEnd() + "…", px, false) > width) n--;
            return s[..n].TrimEnd() + "…";
        }

        // The desktop launchers' "Reset Settings…" for the stage's game, confirmed (packaging/SettingsReset.cs): the video,
        // sound and control settings go back to the game's defaults, saved games and the on-screen controls' layout (the
        // editor has its own Reset) stay.
        static void ComposeResetSettings(Arrangement at) => ComposeConfirm(at, Tr.T("Reset settings?"),
            Tr.T("Video, sound and control settings go back to the game's defaults. Saved games are kept. The old files are moved to HPEngineData/settings-backup."),
            "resetyes", Tr.T("Reset"));

        static void ResetSettings(string by)
        {
            int game = _games[_sel].N;
            try { SettingsReset.Reset(PhoneFolders.Data(_documents, game)); Say("settings reset", $"settings reset: game {game}"); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Console.Error.WriteLine($"[Shell] game {game}: reset settings: {e.Message}"); }
            Invalidate();   // the language row reads the settings
            Back(by);
        }

        // "Share log": the journal of the stage game's last run into the system's share sheet, opened at the item.
        static void ShareLog(Item it)
        {
            LetGo();   // the sheet takes the screen
            string log = PhoneFolders.LastRunLog(_documents, _games[_sel].N);
            if (!PlatformActions.Current.ShareFile(log, new ShareAnchor(it.X / _w, it.Y / _h, it.W / _w, it.H / _h))) { Invalidate(); _dirty = true; }
        }

        // The stage's primary button: HP2's Load Game once a slot is used (else New Game), Play, or the import's button;
        // none: a missing game on a target without an import.
        static Item PrimaryItem() => Items.Find(i => i.Id == "hp2load" && i.Enabled) ?? Items.Find(i => i.Id is "hp2new" or "play" or "import" or "cancel");

        // The stage's cursor, in the layout's order: "Settings", the primary button, the rows, the footer's notice. Up and
        // Down walk it; Left and Right go between HP2's two buttons and otherwise change the game (the tabs: also LB / RB).
        static void StepMain(int dir, string by)
        {
            string at = _focus;
            if (dir is 1 or 3)
            {
                if (at == "options") return;   // alone on its row
                if (dir == 1 && at == "hp2new" && Items.Exists(i => i.Id == "hp2load" && i.Enabled)) Focus("hp2load", by);
                else if (dir == 3 && at == "hp2load") Focus("hp2new", by);
                else Select(_sel + (dir == 1 ? 1 : -1), by);
                return;
            }
            var primary = at is "hp2new" or "hp2load" ? Items.Find(i => i.Id == at) : PrimaryItem();
            var order = new[] { Items.Find(i => i.Id == "options"), primary }.Concat(new[] { "language", "mods", "release" }.Select(id => Items.Find(i => i.Id == id)))
                .Where(i => i is { Enabled: true }).Select(i => i.Id).ToList();
            if (order.Count == 0) return;
            int n = order.IndexOf(at);
            n = n < 0 ? 0 : Math.Clamp(n + (dir == 2 ? 1 : -1), 0, order.Count - 1);
            Focus(order[n], by);
        }

        static void Focus(string id, string by)
        {
            if (_focus == id) return;
            _focus = id; _dirty = true;
            Say("focus by " + by, $"focus {id}, by {by}");
        }

        // ── the other pages: a title and text on the left, a column of buttons on the right, Back under it ──────────
        sealed record PageFrame(bool Tablet, float K, float L, float T, float B, float SideX, float SideW, float TextW);

        static PageFrame PageAt(Arrangement at)
        {
            float k = at.K, r = _w - _safe.R - (at.Tablet ? 44 : 22) * k, sw = (at.Tablet ? 300 : 210) * k, edge = (at.Tablet ? 28 : 18) * k;
            float l = MathF.Max(44 * k, _safe.L + 16 * k);
            return new(at.Tablet, k, l, _safe.T + edge, _h - _safe.B - edge, r - sw, sw, r - sw - 24 * k - l);
        }

        // The page's title (and a note beside it); returns where its content starts.
        static float PageTitle(PageFrame p, string title, string note)
        {
            int px = (int)MathF.Round((p.Tablet ? 46 : 34) * p.K), notePx = (int)MathF.Round(14 * p.K);
            Text(title, p.L, p.T, px, true, Palettes[_sel].Title);
            float h = Glyph(true, ' ', px).H;
            if (note != null) Text(note, p.L + Measure(title, px, true) + 16 * p.K, p.T + h - Glyph(false, ' ', notePx).H - 5 * p.K, notePx, false, Palettes[_sel].Dim);
            return p.T + h + 10 * p.K;
        }

        static float ButtonHeight(PageFrame p) => (p.Tablet ? 52 : 44) * p.K;

        static Item SideButton(PageFrame p, string id, string label, ref float y, bool enabled = true, Kind kind = Kind.Secondary)
        {
            var it = new Item { Id = id, Label = label, X = p.SideX, Y = y, W = p.SideW, H = ButtonHeight(p), Enabled = enabled, Kind = kind };
            Items.Add(it);
            y += it.H + 8 * p.K;
            return it;
        }

        static void BackButton(PageFrame p)
        {
            float w = (p.Tablet ? 140 : 110) * p.K;
            Items.Add(new Item { Id = "back", Label = Tr.T("Back"), X = p.SideX + p.SideW - w, Y = p.B - ButtonHeight(p), W = w, H = ButtonHeight(p), Kind = Kind.Secondary });
        }

        // A row of the side column with its switch at the right.
        static void SwitchRow(PageFrame p, string id, string label, bool on, ref float y)
        {
            float k = p.K;
            int px = (int)MathF.Round(14 * k);
            var lines = Wrap(label, px, false, p.SideW - 74 * k);
            float line = px * 1.3f, h = MathF.Max(ButtonHeight(p), lines.Count * line + 12 * k);
            var it = new Item { Id = id, Label = label, X = p.SideX, Y = y, W = p.SideW, H = h, Kind = Kind.Secondary };
            it.Draw = () =>
            {
                Panel(it, 12 * k);
                float ty = it.Y + (it.H - lines.Count * line) / 2;
                foreach (string l in lines) { Text(l, it.X + 10 * k, ty, px, false, Palettes[_sel].Text); ty += line; }
                Switch(it.X + it.W - 58 * k, it.Y + (it.H - 28 * k) / 2, k, on);
            };
            Items.Add(it);
            y += h + 8 * k;
        }

        static void Switch(float x, float y, float k, bool on)
        {
            Round(x, y, 48 * k, 28 * k, 14 * k, on ? Palettes[_sel].Accent : White, on ? 1f : 0.22f);
            Round(x + (on ? 23 : 3) * k, y + 3 * k, 22 * k, 22 * k, 11 * k, White, 1f);
        }

        // A ghost button's body, with the cursor's ring around it.
        static void Panel(Item it, float radius)
        {
            float k = _k;
            if (Focused(it)) { Ring(it, radius); Round(it.X, it.Y, it.W, it.H, radius, Palettes[_sel].Mid, 1f); }
            Round(it.X, it.Y, it.W, it.H, radius, White, 0.10f);
            Round(it.X, it.Y, it.W, it.H, radius, White, 0.35f, MathF.Max(1, k));
        }

        // The cursor: a 3 px outline 3 px outside, in the game's title colour.
        static void Ring(Item it, float radius)
        {
            float k = _k;
            Round(it.X - 6 * k, it.Y - 6 * k, it.W + 12 * k, it.H + 12 * k, radius + 6 * k, Palettes[_sel].Title, 1f, 3 * k);
        }

        // A straight stroke with round ends, anti-aliased.
        static void Line(float x0, float y0, float x1, float y1, float width, Rgb c, float a)
        {
            float dx = x1 - x0, dy = y1 - y0, len2 = dx * dx + dy * dy, r = width / 2;
            for (int j = (int)MathF.Floor(MathF.Min(y0, y1) - r - 1); j <= (int)MathF.Ceiling(MathF.Max(y0, y1) + r + 1); j++)
                for (int i = (int)MathF.Floor(MathF.Min(x0, x1) - r - 1); i <= (int)MathF.Ceiling(MathF.Max(x0, x1) + r + 1); i++)
                {
                    float t = len2 > 0 ? Math.Clamp(((i + 0.5f - x0) * dx + (j + 0.5f - y0) * dy) / len2, 0, 1) : 0;
                    float px = i + 0.5f - x0 - t * dx, py = j + 0.5f - y0 - t * dy;
                    Blend(i, j, c, Math.Clamp(r + 0.5f - MathF.Sqrt(px * px + py * py), 0f, 1f) * a);
                }
        }
    }
}

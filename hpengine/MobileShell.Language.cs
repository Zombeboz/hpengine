// NOT ORIGINAL (author 2026-12-29, DECISIONS "Phones: start screen additions", mockup B): the game's language — a list over
// the stage (the list page HP1's "Start map" uses too), the choices GameLanguage offers for this game's data. A choice is written to the game's settings overlay
// (packaging/GameLanguage.cs Save); nothing restarts, the next Play reads it.
using HPEngine.Launcher;
using HPEngine.Packaging;

namespace HPEngine
{
    static unsafe partial class MobileShell
    {
        // ── a list over the stage: one choice of several (the language, HP1's start map) ──────────────────────────
        sealed record ListPage(string Title, IReadOnlyList<string> Labels, int Index, Func<int, string> Choose);
        static ListPage _list;
        static Page _listFrom;
        static string _listOpener, _listError;

        // choose: null when done, else the sentence to show under the list.
        static void OpenList(string title, IReadOnlyList<string> labels, int index, string opener, Func<int, string> choose)
        {
            _list = new(title, labels, index, choose);
            _listFrom = _page; _listOpener = opener; _listError = null;
            _page = Page.List; _focus = null; _dirty = true;
        }

        static void ChooseFromList(int i)
        {
            string error = _list.Choose(i);
            if (error != null) { _listError = error; _dirty = true; return; }
            Back("choice");
        }

        static void ComposeList(Arrangement at)
        {
            float k = at.K;
            var pal = Palettes[_sel];
            for (int y = 0; y < _h; y++)
                for (int x = 0; x < _w; x++) Blend(x, y, default, 0.5f);
            int n = _list.Labels.Count;
            float row = 45 * k, head = 62 * k, foot = 62 * k;
            float room = _h - _safe.T - _safe.B - 2 * 14 * k - head - foot;
            int perColumn = Math.Max(1, (int)(room / row)), columns = (n + perColumn - 1) / perColumn, rows = (n + columns - 1) / columns;
            float w = MathF.Min((at.Tablet ? 600 : 420) * k * Math.Max(1, columns * 0.75f), _w - _safe.L - _safe.R - 40 * k), colW = (w - 36 * k) / columns;
            float h = head + rows * row + foot + (_listError != null ? 40 * k : 0);
            float x0 = (_w - w) / 2, y0 = MathF.Max(_safe.T + 8 * k, _safe.T + (_h - _safe.T - _safe.B - h) / 2);
            Round(x0, y0, w, h, 18 * k, pal.Mid, 1f);
            Round(x0, y0, w, h, 18 * k, White, 0.22f, MathF.Max(1, k));
            int headPx = (int)MathF.Round(28 * k), px = (int)MathF.Round(16 * k), smallPx = (int)MathF.Round(13 * k);
            Text(_list.Title, x0 + 24 * k, y0 + 14 * k, headPx, true, pal.Title);
            for (int i = 0; i < n; i++)
            {
                var it = new Item { Id = "row" + i, Label = _list.Labels[i], X = x0 + 18 * k + i / rows * colW, Y = y0 + head + i % rows * row, W = colW - 6 * k, H = row - 4 * k, Kind = Kind.Secondary };
                bool chosen = i == _list.Index;
                it.Draw = () =>
                {
                    float r = 10 * k;
                    if (Focused(it)) { Ring(it, r); Round(it.X, it.Y, it.W, it.H, r, pal.Mid, 1f); }
                    if (chosen || Focused(it)) Round(it.X, it.Y, it.W, it.H, r, White, 0.10f);
                    float cy = it.Y + it.H / 2;
                    Round(it.X + 12 * k, cy - 9 * k, 18 * k, 18 * k, 9 * k, chosen ? pal.Accent : White, chosen ? 1f : 0.5f, 2 * k);
                    if (chosen) Round(it.X + 16.5f * k, cy - 4.5f * k, 9 * k, 9 * k, 4.5f * k, pal.Accent, 1f);
                    Text(it.Label, it.X + 42 * k, it.Y + (it.H - Glyph(false, ' ', px).H) / 2, px, false, pal.Text);
                };
                Items.Add(it);
            }
            float fy = y0 + head + rows * row + 8 * k;
            if (_listError != null)
            {
                foreach (string l in Wrap(_listError, smallPx, false, w - 48 * k)) { Text(l, x0 + 24 * k, fy, smallPx, false, pal.Accent); fy += smallPx * 1.35f; }
                fy += 6 * k;
            }
            string cancel = Tr.T("Cancel");
            float cw = Measure(cancel, px, false) + 44 * k;
            Items.Add(new Item { Id = "back", Label = cancel, X = x0 + w - 18 * k - cw, Y = fy, W = cw, H = 44 * k, Kind = Kind.Secondary });
            _focus ??= "row" + _list.Index;
        }

        // ── the start screen's own language (author 2026-12-30: "a list in Settings as on the desktop"): the launcher's
        // "Launcher language" list — "System" and Tr.Codes, each in its own name; kept in the app's settings ─────────
        const string UiLanguageKey = "ui-language";
        static string _systemLanguage = "en";   // what the phone's entry point said the system prefers

        // The saved choice (null: the system's).
        static string UiChoice() => PlatformActions.Current.Settings(_documents).Get(UiLanguageKey) is string c && Array.IndexOf(Tr.Codes, c) >= 0 ? c : null;

        static void OpenUiLanguages() =>
            OpenList(Tr.T("Launcher language"), Tr.Choices.Select(Tr.ChoiceLabel).ToList(), Array.IndexOf(Tr.Choices, UiChoice()), "uilanguage", ChooseUiLanguage);

        static string ChooseUiLanguage(int i)
        {
            string choice = Tr.Choices[i];
            PlatformActions.Current.Settings(_documents).Set(UiLanguageKey, choice ?? "");
            Tr.Lang = choice ?? _systemLanguage;
            Say("ui language chosen", $"ui language: {choice ?? "the system's"} -> {Tr.Lang}");
            Invalidate();
            return null;
        }

        static void OpenLanguages()
        {
            if (Info().Menu is not { } menu) return;
            var labels = Enumerable.Range(0, menu.Codes.Count).Select(i => LanguageLabel(menu, i)).ToList();
            OpenList(Tr.T("Game language"), labels, menu.Index, "language", ChooseLanguage);
        }

        static string ChooseLanguage(int i)
        {
            var game = _games[_sel];
            if (Info().Menu is not { } menu || i >= menu.Codes.Count) return null;
            string error = null;
            try { if (!GameLanguage.Save(game.Root, menu.Codes[i], PhoneFolders.DataDir(_documents, game.N))) error = "HPEngineData/Default.ini is not writable"; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { error = e.Message; }
            Say("language chosen", $"language: game {game.N}: {menu.Codes[i] ?? "the game's default"}{(error == null ? "" : ": not saved: " + error)}");
            Invalidate();
            return error == null ? null : Tr.F("Could not change game language: %@", PhoneText.Of(error));
        }
    }
}

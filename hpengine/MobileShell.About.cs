// NOT ORIGINAL (author 2026-12-29, DECISIONS "Phones: start screen additions", mockup B): "About" — the version, what the
// program is, its licence and the third-party notices (texts embedded from the repository's own files), the source code,
// and the check for a newer version (packaging/PhoneUpdates.cs) with its switch.
using System.Text;
using HPEngine.Launcher;
using HPEngine.Packaging;
using SDL;

namespace HPEngine
{
    static unsafe partial class MobileShell
    {
        public const string SourceUrl = "https://github.com/artemnikonov/hpengine";

        // The credit of hpengine/TouchIcons/LICENSE.md, as CC BY 3.0 asks: our words in the screen's language, the authors,
        // the site, the licence's name and the addresses as they are.
        static string IconCredit => Tr.F("Button icons by %@ from game-icons.net (%@), licensed under %@ (%@). Modified: recoloured, background removed, rasterised, outlined.",
            "Delapouite, Lorc", "https://game-icons.net", "CC BY 3.0", "https://creativecommons.org/licenses/by/3.0/");

        // ── the check for a newer version ─────────────────────────────────────────────────────────────────────────
        static PhoneUpdates _updates;
        static Task<UpdateResult> _auto, _manual;
        static UpdateResult _manualResult;   // "Check for updates": the last answer while About is up
        static Release _known;               // the release the main screen's line shows; the service decides (Known)
        static bool _autoStarted;

        static void UpdatesOpen()
        {
            _updates = new PhoneUpdates(PlatformActions.Current.Settings(_documents));
            _known = _updates.Known;
            _auto = _manual = null; _manualResult = null; _autoStarted = false;
        }

        // After the first frame is on the screen: the service asks on its own thread, at most once a day.
        static void StartAutomaticCheck()
        {
            if (_autoStarted) return;
            _autoStarted = true;
            _auto = _updates.CheckAutomatically();
        }

        static void PollUpdates()
        {
            if (_manual is { IsCompleted: true }) { _manualResult = _manual.Result; _manual = null; Say("update checked", $"update: checked by hand: {_manualResult.State} {_manualResult.Release?.Version}".TrimEnd()); Refresh(); _dirty = true; }
            if (_auto is { IsCompleted: true }) { Say("update checked automatically", $"update: automatic check: {_auto.Result.State} {_auto.Result.Release?.Version}".TrimEnd()); _auto = null; Refresh(); }
            // the automatic check redraws only when what the screen shows changes (nothing is drawn between a slideshow's pictures)
            void Refresh() { var known = _updates.Known; if (known != _known) { _known = known; _dirty = true; } }
        }

        static bool CheckingForUpdates => _auto != null || _manual != null;

        // ── the pages' buttons ────────────────────────────────────────────────────────────────────────────────────
        static void AboutActivate(string id, string by)
        {
            switch (id)
            {
                case "about": _page = Page.About; _focus = null; _manualResult = null; _dirty = true; break;
                case "check": _manualResult = null; _manual ??= _updates.CheckNow(); _dirty = true; break;
                case "autocheck":
                    _updates.Automatic = !_updates.Automatic; _known = _updates.Known; _dirty = true;
                    Say("update switch", $"update: automatic {(_updates.Automatic ? "on" : "off")}");
                    break;
                case "release": case "releasepage": PlatformActions.Current.OpenUrl((id == "release" ? _known : _manualResult?.Release)?.Page); LetGo(); break;
                case "source": PlatformActions.Current.OpenUrl(SourceUrl); LetGo(); break;
                case "licences": _page = Page.Licences; _focus = null; _scroll = 0; _dirty = true; break;
            }
        }

        static void ComposeAbout(PageFrame p)
        {
            float k = p.K;
            float y = PageTitle(p, "HPEngine", null);
            int px = (int)MathF.Round(15 * k), smallPx = (int)MathF.Round(13 * k);
            void Paragraph(string text, int size, Rgb ink)
            {
                foreach (string l in Wrap(text, size, false, p.TextW)) { Text(l, p.L, y, size, false, ink); y += size * 1.35f; }
                y += 8 * k;
            }
            var pal = Palettes[_sel];
            Paragraph(Tr.F("Version %@", AppVersion.Current), px, pal.Dim);
            Paragraph(Tr.T("HPEngine runs the Harry Potter PC games from your own copies. No game files are included."), px, pal.Text);
            Paragraph(Tr.T("Free software under the GNU GPL v3. It comes with no warranty."), px, pal.Text);
            Paragraph(IconCredit, smallPx, pal.Dim);
            Paragraph("SDL3 (zlib) · SDL3-CS (MIT) · UELib (MIT) · .NET runtime (MIT)", smallPx, pal.Dim);
            Paragraph(Tr.F("Fonts: %@", "Philosopher, Belleza, Cormorant Garamond (SIL OFL 1.1)"), smallPx, pal.Dim);

            float sy = p.T;
            SideButton(p, "check", Tr.T("Check for Updates"), ref sy, _manual == null);
            string answer = _manual != null ? Tr.T("Checking…") : _manualResult?.State switch
            {
                UpdateState.UpToDate => Tr.F("Version %@ is up to date", AppVersion.Current),
                UpdateState.Available => Tr.F("Version %@ is out", _manualResult.Release.Version),
                UpdateState.Failed => Tr.T("Could not check for updates."),
                _ => null,
            };
            if (answer != null)
            {
                foreach (string l in Wrap(answer, smallPx, false, p.SideW)) { Text(l, p.SideX, sy - 4 * k, smallPx, false, pal.Accent); sy += smallPx * 1.35f; }
                if (_manualResult?.State == UpdateState.Available) SideButton(p, "releasepage", Tr.T("Release page"), ref sy);
                else sy += 4 * k;
            }
            SwitchRow(p, "autocheck", Tr.T("Check for new versions automatically"), _updates.Automatic, ref sy);
            SideButton(p, "source", Tr.T("Source code"), ref sy);
            SideButton(p, "licences", Tr.T("All licences"), ref sy);
            BackButton(p);
            _focus ??= "check";
        }

        // ── "All licences": one scrolled text ─────────────────────────────────────────────────────────────────────
        static float _scroll, _scrollMax, _scrollStep;
        static List<(string Line, bool Head)> _licence;
        static (float W, int Px) _licenceFor;

        static string Embedded(string name)
        {
            using var s = typeof(MobileShell).Assembly.GetManifestResourceStream(name) ?? throw new InvalidOperationException("not embedded: " + name);
            return new StreamReader(s, Encoding.UTF8).ReadToEnd();
        }

        // The phone app's parts of THIRD_PARTY_NOTICES.md (its "##" sections; setup's and the desktop launcher's are not in
        // the app), the fonts' licences, then the program's own GPL.
        static IEnumerable<(string, bool)> LicenceSource()
        {
            string[] app = { "SDL3 ", "SDL3-CS", "UELib", ".NET runtime", "Philosopher", "Belleza", "Cormorant", "Touch button icons" };
            bool wanted = false;
            foreach (string raw in Embedded("HPEngine.licences.THIRD_PARTY_NOTICES.md").Split('\n'))
            {
                string line = raw.TrimEnd('\r');
                if (line.StartsWith('#')) wanted = line.StartsWith("## ", StringComparison.Ordinal) && app.Any(a => (line[3..] + " ").StartsWith(a, StringComparison.Ordinal));
                if (wanted && !line.StartsWith("```", StringComparison.Ordinal)) yield return line.StartsWith("## ", StringComparison.Ordinal) ? (line[3..], true) : (line, false);
            }
            foreach (var (title, name) in new[] { ("Philosopher — SIL Open Font License 1.1", "Philosopher"), ("Belleza — SIL Open Font License 1.1", "Belleza"), ("Cormorant Garamond — SIL Open Font License 1.1", "CormorantGaramond") })
            {
                yield return (title, true);
                foreach (string line in Embedded(name == "CormorantGaramond" ? "HPEngine.fonts.CormorantGaramond-OFL.txt" : $"HPEngine.licences.{name}-OFL.txt").Split('\n')) yield return (line.TrimEnd('\r'), false);
                yield return ("", false);
            }
            yield return ("HPEngine — GNU General Public License v3", true);
            foreach (string line in Embedded("HPEngine.licences.LICENSE").Split('\n')) yield return (line.TrimEnd('\r'), false);
        }

        static void ComposeLicences(PageFrame p)
        {
            float k = p.K;
            var pal = Palettes[_sel];
            float y = PageTitle(p, Tr.T("All licences"), Tr.T("swipe, stick or arrows to scroll"));
            float right = _w - _safe.R - (p.Tablet ? 44 : 22) * k - 118 * k, boxW = right - p.L, boxH = p.B - y;
            Round(p.L, y, boxW, boxH, 12 * k, White, 0.06f);
            Round(p.L, y, boxW, boxH, 12 * k, White, 0.22f, MathF.Max(1, k));
            int px = (int)MathF.Round(13 * k);
            float line = px * 1.35f, pad = 14 * k, textW = boxW - 2 * pad - 10 * k;
            if (_licence == null || _licenceFor != (textW, px))
            {
                _licence = new(); _licenceFor = (textW, px);
                foreach (var (text, head) in LicenceSource())
                    if (text.Trim().Length == 0) _licence.Add(("", false));
                    else foreach (string l in Wrap(text.Trim(), px, false, textW)) _licence.Add((l, head));
            }
            float view = boxH - 2 * pad;
            _scrollMax = MathF.Max(0, _licence.Count * line - view);
            _scroll = Math.Clamp(_scroll, 0, _scrollMax);
            _scrollStep = 3 * line;
            for (int i = (int)MathF.Ceiling(_scroll / line); i < _licence.Count && (i + 1) * line - _scroll <= view; i++)
                Text(_licence[i].Line, p.L + pad, y + pad + i * line - _scroll, px, false, _licence[i].Head ? pal.Accent : pal.Text);
            // the scroll bar
            float share = view / MathF.Max(view, _licence.Count * line), thumb = MathF.Max(30 * k, view * share);
            Round(right - 9 * k, y + pad + (view - thumb) * (_scrollMax > 0 ? _scroll / _scrollMax : 0), 4 * k, thumb, 2 * k, White, 0.45f);
            BackButton(p);
            _focus ??= "back";
        }

        static void Scroll(float by, string how)
        {
            float to = Math.Clamp(_scroll + by, 0, _scrollMax);
            if (to == _scroll) return;
            _scroll = to; _dirty = true;
            Say("scroll by " + how, $"{(_page == Page.Mods ? "mods" : "licences")}: scrolled to {to:0} of {_scrollMax:0}, by {how}");
        }

        // A finger dragged, or the mouse's wheel, over a scrolled page. True: the event was the page's.
        static float _dragY;
        static bool ScrollEvent(in SDL_Event e)
        {
            if (_page is not (Page.Licences or Page.Mods)) return false;
            switch ((SDL_EventType)e.type)
            {
                case SDL_EventType.SDL_EVENT_FINGER_DOWN: _dragY = e.tfinger.y * _h; return false;
                case SDL_EventType.SDL_EVENT_FINGER_MOTION:
                    if (_finger is not { } f || f.Id != (ulong)e.tfinger.fingerID) return false;
                    float before = _scroll;
                    Scroll(_dragY - e.tfinger.y * _h, "finger"); _dragY = e.tfinger.y * _h;
                    f.NowX = e.tfinger.x * _w; f.NowY = e.tfinger.y * _h;
                    if (_scroll != before) f.Item = null;   // a drag, not a tap on what is under it
                    return true;
                case SDL_EventType.SDL_EVENT_MOUSE_WHEEL: Scroll(-e.wheel.y * _scrollStep, "wheel"); return true;
                default: return false;
            }
        }
    }
}

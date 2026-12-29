// NOT ORIGINAL (author 2026-12-29, DECISIONS "Phones: start screen additions", mockup B): the Mods page of HP1 and HP2 —
// the list in apply order with a switch, the order and a remove (asked first), each mod's warnings, adding a .zip or a
// folder through the system's picker (with its progress and Cancel), and HP1's "Start map". Every rule is the services'
// (packaging/PhoneMods.cs); the page shows them.
using SDL;
using static SDL.SDL3;
using System.Globalization;
using HPEngine.Launcher;
using HPEngine.Packaging;

namespace HPEngine
{
    static unsafe partial class MobileShell
    {
        sealed record ModsData(int Game, List<ModRow> Rows, Dictionary<string, List<string>> Notes, List<string> Slots, List<(string Mod, string Map)> Maps);
        static ModsData _mods;
        static string _startMap, _modError, _playBlocked;
        static string _removing;
        static ImportJob _modJob;
        static PickedMod _picked;                    // the job's source, released when it ended
        static volatile PickedMod _pickAnswer;       // the picker's answer, taken by the screen's thread
        static long _modShown = -1;

        static PhoneMods Mods() => new(_documents, _games[_sel].N, _games[_sel].Root);

        static ModsData ModsNow()
        {
            if (_mods?.Game == _sel) return _mods;
            try
            {
                var m = Mods();
                _mods = new(_sel, m.Rows(), m.RowNotes(), m.SlotNotices(), m.StartMaps());
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _modError = e.Message; _mods = new(_sel, new(), new(), new(), new()); }
            if (!_mods.Maps.Exists(x => x.Map == _startMap)) _startMap = null;
            return _mods;
        }

        static void ModsChanged() { _playBlocked = null; Invalidate(); _dirty = true; }

        static void PollMods()
        {
            if (_pickAnswer is { } picked)
            {
                _pickAnswer = null;
                if (_modJob == null && picked.Start != null) { _picked = picked; _modError = null; _modJob = picked.Start(Mods()); _modShown = -1; _focus = null; _dirty = true; }
            }
            if (_modJob == null) return;
            if (!_modJob.Finished)
            {
                long shown = _modJob.Total > 0 ? _modJob.Done * 100 / _modJob.Total : 0;
                if (shown != _modShown) { _modShown = shown; _dirty = true; }
                return;
            }
            _modError = _modJob.Error;
            Say(_modJob.Error != null ? "mod refused" : _modJob.Cancelled ? "mod cancelled" : "mod added",
                $"mods: {(_modJob.Error != null ? "not added: " + _modJob.Error : _modJob.Cancelled ? "cancelled, nothing added" : "added " + _modJob.Result)}");
            _picked.Release?.Invoke(); _picked = null; _modJob = null; _focus = null;
            ModsChanged();
        }

        // Why the engine would refuse to start the game here (HP3: this GPU; else the enabled mods): said on the stage
        // instead of starting it.
        static bool Blocked(int game)
        {
            _playBlocked = null;
            if (game == 3)
            {
                if (MissingBc() is not string missing) return false;
                _playBlocked = NoBcSentence;
                _page = Page.Main; _focus = null; _dirty = true;
                Say("play blocked", $"play: game 3 not started: {missing}");
                return true;
            }
            try { _playBlocked = new PhoneMods(_documents, game, _games[game - 1].Root).PlayBlocker(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _playBlocked = e.Message; }
            if (_playBlocked == null) return false;
            _page = Page.Main; _focus = null; _dirty = true;
            Say("play blocked", $"play: game {game} not started: {_playBlocked}");
            return true;
        }

        // NOT ORIGINAL (phones, 2026-12-29): HP3's textures are DXT and the renderer uploads them as BC1/BC2/BC3
        // (Hp3/UE2GpuDevice.cs, which throws without them: the app ended with no word). Asked of the screen's own device,
        // the same backend the game would use. HPENGINE_TEST_NO_BC=1 (a test hook, inert unset): the answer is "missing".
        const string NoBcSentence = "This device's graphics chip cannot read the game's compressed textures, so the game cannot run here.";
        static string MissingBc()
        {
            bool test = Environment.GetEnvironmentVariable("HPENGINE_TEST_NO_BC") == "1";
            foreach (var f in new[] { SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_BC1_RGBA_UNORM, SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_BC2_RGBA_UNORM, SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_BC3_RGBA_UNORM })
                if (test || !SDL_GPUTextureSupportsFormat(_dev, f, SDL_GPUTextureType.SDL_GPU_TEXTURETYPE_2D, SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_SAMPLER))
                    return $"the GPU has no {f} ({SDL_GetGPUDeviceDriver(_dev)}{Renderer.AdapterInfo(_dev)}){(test ? " (HPENGINE_TEST_NO_BC)" : "")}";
            return null;
        }

        static void ModsActivate(string id, string by)
        {
            if (id == "back") { Back(by); return; }
            if (id == "dismiss") { _modError = null; _focus = null; _dirty = true; return; }
            if (id == "cancelmod") { if (_modJob != null) _modJob.Cancel = true; return; }
            if (id is "addzip" or "addfolder")
            {
                _finger = null; _mouseDown = null;   // the picker takes the screen
                PlatformActions.Current.PickMod(id == "addfolder", p => _pickAnswer = p ?? new PickedMod(null, null));
                return;
            }
            var data = ModsNow();
            if (id == "startmap")
            {
                var labels = StartMap.Labels(data.Maps).Prepend(Tr.T(StartMap.Game)).ToList();
                OpenList(Tr.T(StartMap.Title), labels, data.Maps.FindIndex(x => x.Map == _startMap) + 1, "startmap", i =>
                {
                    _startMap = i == 0 ? null : data.Maps[i - 1].Map;
                    Say("start map", $"mods: start map {_startMap ?? "the game's"}");
                    return null;
                });
                return;
            }
            int row = int.Parse(id.AsSpan(2), CultureInfo.InvariantCulture);
            string name = data.Rows[row].Name, what = id[..2];
            if (what == "rm") { _removing = name; _page = Page.ModsRemove; _focus = null; _dirty = true; return; }
            string error = what == "on" ? Mods().SetEnabled(name, !data.Rows[row].Enabled) : Mods().Move(name, what == "up" ? -1 : 1);
            Say("mod " + (what == "on" ? "switched" : "moved"), $"mods: {what} {name}{(error == null ? "" : ": " + error)}");
            _modError = error;
            ModsChanged();
            // the cursor stays on the mod it acted on
            int now = ModsNow().Rows.FindIndex(r => r.Name == name);
            _focus = what + now;
            ModsReveal(now);
        }

        static void RemoveMod(bool yes)
        {
            if (yes) { _modError = Mods().Remove(_removing); Say("mod removed", $"mods: removed {_removing}{(_modError == null ? "" : ": " + _modError)}"); ModsChanged(); }
            _page = Page.Mods; _focus = null; _dirty = true;
        }

        // ── the list's rows, scrolled ─────────────────────────────────────────────────────────────────────────────
        static readonly List<(float Top, float Height)> _modRows = new();
        static float _modView;

        static void ModsReveal(int row)
        {
            if (row < 0 || row >= _modRows.Count) return;
            var (top, h) = _modRows[row];
            _scroll = Math.Clamp(_scroll, top + h - _modView, top);
        }

        // Up and Down on a row keep to the same button of the next row, scrolling the list to it.
        static bool ModsStep(int dir, string by)
        {
            if (dir is not (0 or 2) || _focus is not { Length: > 2 } f || f[..2] is not ("on" or "up" or "dn" or "rm")) return false;
            int row = int.Parse(f.AsSpan(2), CultureInfo.InvariantCulture) + (dir == 2 ? 1 : -1);
            if (row < 0 || row >= ModsNow().Rows.Count) return false;
            ModsReveal(row);
            Compose();
            string want = f[..2] + row;
            Focus(Items.Exists(i => i.Id == want && i.Enabled) ? want : "on" + row, by);
            return true;
        }

        static void ComposeMods(PageFrame p)
        {
            float k = p.K;
            var pal = Palettes[_sel];
            var data = ModsNow();
            _scrollMax = 0;   // the list sets it (the empty page has nothing to drag)
            float y = PageTitle(p, Tr.T("Mods"), Tr.T(_games[_sel].Title));
            int namePx = (int)MathF.Round(16 * k), px = (int)MathF.Round(14 * k), smallPx = (int)MathF.Round(12 * k);
            float listW = p.TextW, bottom = p.B;
            if (_modError != null)
            {
                // the refusal, with its cross
                string said = _modError.StartsWith("Could not", StringComparison.Ordinal) ? PhoneText.Of(_modError) : Tr.F("Could not add the mod: %@", PhoneText.Of(_modError));
                var lines = Wrap(said, px, false, listW - 70 * k);
                float h = MathF.Max(48 * k, lines.Count * px * 1.35f + 16 * k);
                Round(p.L, y, listW, h, 12 * k, pal.Mid, 1f);
                Round(p.L, y, listW, h, 12 * k, Warn, 1f, MathF.Max(1, k));
                float ty = y + (h - lines.Count * px * 1.35f) / 2;
                foreach (string l in lines) { Text(l, p.L + 14 * k, ty, px, false, Warn); ty += px * 1.35f; }
                Items.Add(new Item { Id = "dismiss", Label = "×", X = p.L + listW - 46 * k, Y = y + (h - 40 * k) / 2, W = 40 * k, H = 40 * k, Kind = Kind.Secondary });
                y += h + 8 * k;
            }
            if (_modJob != null)
            {
                Text(Tr.F("Adding %@", _picked.Name), p.L, y, namePx, false, pal.Text);
                y += namePx * 1.5f;
                if (_modJob.Total > 0) { Text(Tr.F("Copying… %@ of %@", GameImport.Megabytes(_modJob.Done), GameImport.Megabytes(_modJob.Total)), p.L, y, px, false, pal.Dim); y += px * 1.5f; }
                float share = _modJob.Total > 0 ? Math.Clamp((float)_modJob.Done / _modJob.Total, 0f, 1f) : 0f;
                Round(p.L, y + 4 * k, listW, 6 * k, 3 * k, White, 0.18f);
                if (share > 0) Round(p.L, y + 4 * k, MathF.Max(6 * k, listW * share), 6 * k, 3 * k, pal.Accent, 1f);
                y += 22 * k;
                Items.Add(new Item { Id = "cancelmod", Label = Tr.T("Cancel"), X = p.L, Y = y, W = 130 * k, H = ButtonHeight(p), Kind = Kind.Secondary });
                y += ButtonHeight(p) + 12 * k;
            }
            foreach (string note in data.Slots)
                foreach (string l in Wrap(PhoneText.Of(note), smallPx, false, listW).AsEnumerable().Reverse()) { bottom -= smallPx * 1.35f; Text(l, p.L, bottom, smallPx, false, Warn); }
            _modView = bottom - y - (data.Slots.Count > 0 ? 6 * k : 0);
            _modRows.Clear();
            if (data.Rows.Count == 0 && _modJob == null)
            {
                string place = _place + (_place.Contains('→') ? $" → {_games[_sel].Folder} → Mods" : $"/{_games[_sel].Folder}/Mods");
                void Line(string text, int size, Rgb ink)
                {
                    foreach (string l in Wrap(text, size, false, listW)) { Text(l, p.L, y, size, false, ink); y += size * 1.35f; }
                    y += 6 * k;
                }
                Line(Tr.T("No mods yet."), namePx, pal.Text);
                Line(Tr.T("Add a mod's .zip or folder, or copy the mod's folder into"), px, pal.Text);
                Line(place, px, pal.Accent);
                Line(Tr.T("Unpack .7z and .rar first. A mod's installer (.exe) is never run."), px, pal.Dim);
                Line(Tr.T("Mods are experimental: a mod may not work."), px, pal.Dim);
            }
            else ModList(p, data, y, listW, namePx, smallPx);

            float sy = p.T;
            SideButton(p, "addzip", Tr.T("Add .zip…"), ref sy, _modJob == null);
            SideButton(p, "addfolder", Tr.T("Add Folder…"), ref sy, _modJob == null);
            if (data.Rows.Count > 0)
            {
                sy += 4 * k;
                foreach (string l in Wrap(Tr.T("Enabled mods apply in number order: a higher number wins"), smallPx, false, p.SideW)) { Text(l, p.SideX, sy, smallPx, false, pal.Dim); sy += smallPx * 1.35f; }
                sy += 10 * k;
            }
            if (data.Maps.Count > 0)
            {
                var label = Tr.T(StartMap.Title) + ": " + (_startMap ?? Tr.T("Game default"));
                SideButton(p, "startmap", label, ref sy);
            }
            BackButton(p);
            Items[^1].Enabled = _modJob == null;
            _focus ??= _modJob != null ? "cancelmod" : Items.Exists(i => i.Id == "on0") ? "on0" : "addzip";
        }

        static readonly Rgb Warn = new(240, 195, 109);

        static void ModList(PageFrame p, ModsData data, float top, float listW, int namePx, int smallPx)
        {
            float k = p.K, button = 44 * k, gap = 6 * k;
            var pal = Palettes[_sel];
            float textX = 92 * k, textW = listW - textX - 3 * button - 3 * gap - 8 * k;
            var notes = new List<List<(string Line, Rgb Ink)>>();
            float at = 0;
            foreach (var m in data.Rows)
            {
                var lines = new List<(string, Rgb)>();
                void Note(string s, Rgb ink) { foreach (string l in Wrap(s, smallPx, false, textW)) lines.Add((l, ink)); }
                if (m.Scripts) Note(Tr.T("runs scripts"), pal.Dim);   // NOT ORIGINAL (Lua)
                if (m.Refusal != null) Note(PhoneText.Of(m.Refusal), Warn);
                else if (!m.Present) Note(ModsIni.Missing(new[] { new ModEntry(m.Name, true, false) }) ?? "", Warn);
                if (data.Notes.TryGetValue(m.Name, out var own)) foreach (string s in own) Note(PhoneText.Of(s), Warn);
                notes.Add(lines);
                float h = MathF.Max(52 * k, namePx * 1.3f + lines.Count * smallPx * 1.3f + 16 * k);
                _modRows.Add((at, h)); at += h + gap;
            }
            _scrollMax = MathF.Max(0, at - gap - _modView);
            _scroll = Math.Clamp(_scroll, 0, _scrollMax);
            _scrollStep = 58 * k;
            int order = 0;
            for (int i = 0; i < data.Rows.Count; i++)
            {
                var m = data.Rows[i];
                int number = m.Enabled ? ++order : 0;
                var (rowTop, h) = _modRows[i];
                float y = top + rowTop - _scroll;
                if (rowTop < _scroll - 0.5f || rowTop + h - _scroll > _modView + 0.5f) continue;   // only whole rows
                if (m.Enabled) Round(p.L, y, listW, h, 12 * k, White, 0.07f);
                else Round(p.L, y, listW, h, 12 * k, White, 0.18f, MathF.Max(1, k));
                var on = new Item { Id = "on" + i, Label = m.Name, X = p.L + 4 * k, Y = y + 4 * k, W = listW - 3 * button - 3 * gap - 12 * k, H = h - 8 * k, Kind = Kind.Secondary };
                var lines = notes[i];
                on.Draw = () =>
                {
                    if (on.Id == _focus) { Ring(on, 10 * k); Round(on.X, on.Y, on.W, on.H, 10 * k, pal.Mid, 1f); }
                    Switch(p.L + 12 * k, y + (h - 28 * k) / 2, k, m.Enabled);
                    if (number > 0) Text(number.ToString(CultureInfo.InvariantCulture), p.L + 70 * k, y + (h - Glyph(false, ' ', namePx).H) / 2, namePx, false, pal.Accent);
                    float ty = y + (h - namePx * 1.3f - lines.Count * smallPx * 1.3f) / 2;
                    Text(m.Name, p.L + textX, ty, namePx, false, pal.Text, m.Enabled ? 1f : 0.6f); ty += namePx * 1.3f;
                    foreach (var (l, ink) in lines) { Text(l, p.L + textX, ty, smallPx, false, ink); ty += smallPx * 1.3f; }
                };
                Items.Add(on);
                bool earlier = m.Enabled && i > 0 && data.Rows[i - 1].Enabled, later = m.Enabled && i + 1 < data.Rows.Count && data.Rows[i + 1].Enabled;
                float bx = p.L + listW - 3 * button - 2 * gap - 6 * k;
                foreach (var (id, enabled, angle) in new[] { ("up", earlier, 0), ("dn", later, 1), ("rm", true, 2) })
                {
                    var it = new Item { Id = id + i, Label = id, X = bx, Y = y + (h - button) / 2, W = button, H = button, Enabled = enabled && _modJob == null, Kind = Kind.Secondary };
                    it.Draw = () =>
                    {
                        Panel(it, 10 * k);
                        float cx = it.X + it.W / 2, cy = it.Y + it.H / 2, a = it.Enabled ? 1f : 0.3f;
                        if (angle == 2) { Line(cx - 6 * k, cy - 6 * k, cx + 6 * k, cy + 6 * k, 2 * k, pal.Text, a); Line(cx - 6 * k, cy + 6 * k, cx + 6 * k, cy - 6 * k, 2 * k, pal.Text, a); }
                        else
                        {
                            float d = angle == 0 ? -1 : 1;
                            Line(cx - 7 * k, cy - 3.5f * d * k, cx, cy + 3.5f * d * k, 2 * k, pal.Text, a);
                            Line(cx, cy + 3.5f * d * k, cx + 7 * k, cy - 3.5f * d * k, 2 * k, pal.Text, a);
                        }
                    };
                    Items.Add(it);
                    bx += button + gap;
                }
            }
            if (_scrollMax > 0)
            {
                float share = _modView / (_modView + _scrollMax), thumb = MathF.Max(30 * k, _modView * share);
                Round(p.L + listW + 6 * k, top + (_modView - thumb) * _scroll / _scrollMax, 4 * k, thumb, 2 * k, White, 0.45f);
            }
        }

        static void ComposeModsRemove(Arrangement at) =>
            ComposeConfirm(at, Tr.T("Remove mod?"), Tr.F("Remove the mod %@? Its folder is deleted permanently.", _removing), "removeyes", Tr.T("Remove"));

        // A question over the dimmed stage: the answer that acts and "Cancel", the cursor on "Cancel".
        static void ComposeConfirm(Arrangement at, string title, string body, string yesId, string yes)
        {
            float k = at.K;
            var pal = Palettes[_sel];
            int headPx = (int)MathF.Round(28 * k), px = (int)MathF.Round(16 * k);
            float w = MathF.Min(480 * k, _w - _safe.L - _safe.R - 40 * k);
            var lines = Wrap(body, px, false, w - 48 * k);
            float h = 60 * k + lines.Count * px * 1.35f + 76 * k, x0 = (_w - w) / 2, y0 = (_h - h) / 2;
            Round(x0, y0, w, h, 18 * k, pal.Mid, 1f);
            Round(x0, y0, w, h, 18 * k, White, 0.22f, MathF.Max(1, k));
            Text(title, x0 + 24 * k, y0 + 14 * k, headPx, true, pal.Title);
            float y = y0 + 60 * k;
            foreach (string l in lines) { Text(l, x0 + 24 * k, y, px, false, pal.Text); y += px * 1.35f; }
            float bw = (w - 60 * k) / 2;
            Items.Add(new Item { Id = yesId, Label = yes, X = x0 + 24 * k, Y = y + 16 * k, W = bw, H = 44 * k, Kind = Kind.Secondary });
            Items.Add(new Item { Id = "back", Label = Tr.T("Cancel"), X = x0 + 36 * k + bw, Y = y + 16 * k, W = bw, H = 44 * k, Kind = Kind.Secondary });
            _focus ??= "back";
        }
    }
}

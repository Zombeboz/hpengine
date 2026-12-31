// NOT ORIGINAL (the start screen; author 2026-12-30: "no animated swipes"): the change of the game on the stage, following
// the finger or played by time. The numbers are the redesign's prototype B (HP1_archive/mobile_shell_redesign_2026-12-30,
// app.js buildMain / go / onMove / onUp): half a screen of finger is one game; the column slides by half the screen, the
// picture by a fifth; 280 ms with a cubic ease out; with the system's "reduce motion" nothing slides and the blend takes 150 ms.
//
// A display frame of a transition is the GPU's work alone. Each game's stage is composed once on the CPU as layers — the
// overlay (the three fades, the footer, the tabs and "Settings"), the column (title, status, buttons, rows), the plate of
// its tab — beside its picture at the picture's own size, and kept while nothing in them changes. A frame is
//   w0 * (picture0 * (1 - overlay0.a) + overlay0) + w1 * (the same of game 1), then the plates and the columns over it,
// so every fixed part is an exact blend of the two games' stages and stands where the composed frame has it: the end of a
// transition is the composed frame. Between gestures the layers are made ready, one game a loop, and nothing is drawn.
using System.Diagnostics;
using System.Globalization;
using HPEngine.Launcher;
using HPEngine.Packaging;
using SDL;
using static SDL.SDL3;

namespace HPEngine
{
    static unsafe partial class MobileShell
    {
        const float DragSpan = 0.5f, ColumnSpan = 0.5f, PictureSpan = 0.2f;   // shares of the screen's width per game
        const float DragSlop = 10, CommitShare = 0.22f, CommitSpeed = 0.35f;  // mockup pixels; share of a game; mockup pixels a ms
        const double SettleTime = 0.280, SettleTimeReduced = 0.150;
        const double SpeedWindow = 0.080, SpeedStale = 0.090;                 // seconds of the finger's last way that make its speed

        [Flags] enum Part { Picture = 1, Fades = 2, Chrome = 4, Column = 8, All = Picture | Chrome | Column }
        static bool _layoutOnly;               // the stage's items and lines without a pixel
        static byte[] _bare;                   // the composed page without its items

        static float _pos;                     // the stage between the games: 0..2, _sel at rest
        static (float From, double Since, double Time)? _settle;   // Since NaN: the clock starts with its first frame
        static bool _reduced, _moved, _redraw, _shotAsIs, _presented;
        static double _checkTime = double.NaN; // a check's clock, seconds; NaN: the wall's
        static readonly Stopwatch Wall = Stopwatch.StartNew();
        static int _drawn, _drawnForShot;

        static double Now => double.IsNaN(_checkTime) ? Wall.Elapsed.TotalSeconds : _checkTime;
        static bool Dragging => _finger is { Drag: true };
        static bool Moving => _settle is not null || Dragging;
        static bool Animating => _settle is not null || _moved || _redraw || _pressBusy;

        // One transition's journal line.
        static int _motionFrom, _motionFrames, _motionLayers;
        static double _motionLongest;
        static string _motionBy;

        // ── the finger ────────────────────────────────────────────────────────────────────────────────────────────
        static readonly List<(double T, float X)> Way = new();

        static void DragBegin(Touch f, float x)
        {
            f.Drag = true; f.Origin = f.X + MathF.Sign(x - f.X) * DragSlop * _k; f.From = _pos;
            Way.Clear();
            bool running = _settle is not null;
            _settle = null;
            MotionBegin("swipe", running);
            Ensure(_sel - 1, _sel + 1);
        }

        // The stage under the finger: at most one game away from the stage's own; past that, and past the first and the last
        // game, a quarter of the finger's way.
        static void DragTo(Touch f, float x, double at)
        {
            float p = f.From - (x - f.Origin) / (_w * DragSpan), lo = Math.Max(0, _sel - 1), hi = Math.Min(2, _sel + 1);
            if (p < lo) { p = lo + (p - lo) * 0.25f; Fired.Add("drag past the end"); } else if (p > hi) { p = hi + (p - hi) * 0.25f; Fired.Add("drag past the end"); }
            Way.Add((at, x));
            if (p == _pos) return;
            _pos = p; _moved = true;
        }

        // The finger is up: the next game when it went far enough, or fast enough the same way; a fling back returns.
        static void DragEnd(double at)
        {
            float speed = 0;   // mockup pixels a millisecond, to the right
            if (Way.Count > 1 && at - Way[^1].T <= SpeedStale)
            {
                var first = Way.Find(w => Way[^1].T - w.T <= SpeedWindow);
                if (Way[^1].T > first.T) speed = (Way[^1].X - first.X) / _k / (float)((Way[^1].T - first.T) * 1000);
            }
            float d = _pos - _finger.From;   // its own way: a second swipe may catch the stage between two games
            int way = d > 0 ? 1 : -1;
            bool far = MathF.Abs(d) > CommitShare, fast = -way * speed > CommitSpeed, back = way * speed > CommitSpeed;
            int to = (far && !back || fast && d != 0) ? _sel + way : _sel;
            string why = to == _sel || to < 0 || to > 2 ? back && far ? "flung back" : "springs back" : far ? "far enough" : "fast enough";
            Say("drag " + why, string.Create(CultureInfo.InvariantCulture, $"drag: {d:0.00} of a game at {speed:0.00} px/ms: {why}"));
            if (to != _sel && to is >= 0 and <= 2) Select(to, "swipe"); else Settle("swipe");
        }

        // ── the clock ─────────────────────────────────────────────────────────────────────────────────────────────
        static void MotionBegin(string by, bool running)
        {
            if (running) return;
            _reduced = PlatformActions.Current.ReduceMotion;
            _motionFrom = (int)MathF.Round(_pos); _motionFrames = _motionLayers = 0; _motionLongest = 0; _motionBy = by;
        }

        // From where the stage is now to the chosen game. The items are the chosen game's at once: a tap or the pad's A in
        // the middle of it is on what the player sees arriving.
        static void Settle(string by)
        {
            if (!Dragging && _settle is null) MotionBegin(by, false);
            else _motionBy = by;
            _finger = null;
            _settle = (_pos, double.NaN, _reduced ? SettleTimeReduced : SettleTime);
            Relayout();
        }

        // One loop's step; true: there is a frame to draw.
        static bool StepMotion()
        {
            bool draw = _redraw || _moved;
            _redraw = _moved = false;
            if (_page != Page.Main && (Moving || _pos != _sel)) { if (Dragging) _finger = null; EndMotion("cut"); }
            if (_settle is { } s)
            {
                draw = true;
                if (double.IsNaN(s.Since))
                {
                    Ensure(Math.Min((int)MathF.Floor(_pos), _sel), Math.Max((int)MathF.Ceiling(_pos), _sel), keep: _motionFrom);
                    _settle = s = s with { Since = Now };
                }
                float t = Math.Clamp((float)((Now - s.Since) / s.Time), 0f, 1f), u = 1 - t;
                _pos = s.From + (_sel - s.From) * (_reduced ? t : 1 - u * u * u);
                if (t >= 1) EndMotion(_reduced ? "ended, reduced" : "ended");
            }
            else if (!Moving) _pos = _sel;
            return StepPress() || draw;
        }

        static void EndMotion(string how)
        {
            _settle = null; _pos = _sel; _redraw = true;
            Say("motion " + how, string.Create(CultureInfo.InvariantCulture, $"motion {how}: game {_motionFrom + 1} -> {_sel + 1}, by {_motionBy}: {_motionFrames} frames drawn, longest {_motionLongest:0.0} ms, layers made in it: {_motionLayers}"));
        }

        // A check's picture of the screen at rest.
        static void FinishMotion()
        {
            if (_settle is not null) EndMotion("cut");
            if (_pressed is { } p && Held() != p.Id) DropPress();
        }

        static void DrawTimed(bool composed, string shot)
        {
            bool moving = Moving;
            long t0 = Stopwatch.GetTimestamp();
            if (shot != null && !composed && !moving) _drawnForShot++;
            if (shot != null && moving) Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"[Shell] stage at {_pos + 1:0.000}{(_reduced ? ", reduced" : "")}"));
            Draw(composed, shot);
            if (!moving || shot != null) return;
            _motionFrames++;
            _motionLongest = Math.Max(_motionLongest, Stopwatch.GetElapsedTime(t0).TotalMilliseconds);
        }

        // The items of the stage as it will stand, without drawing it.
        static void Relayout()
        {
            var at = Arrange();
            _k = at.K;
            Items.Clear();
            _layoutOnly = true;
            ComposeStage(at, Palettes[_sel]);
            _layoutOnly = false;
            if (!Items.Exists(i => i.Id == _focus && i.Enabled)) _focus = PrimaryItem()?.Id;
            PrintFrame();
        }

        // ── the layers ────────────────────────────────────────────────────────────────────────────────────────────
        // What a game's layers were made from: another value, other layers.
        sealed record LayerKey(int W, int H, int PointsW, int PointsH, (int, int, int, int) Safe, string Lang, int Info, string Hints, string Update, string Blocked, string Import);
        sealed class Layers
        {
            public LayerKey Key; public SDL_GPUTexture* Overlay, Column, Plate;
            public int ColumnW, ColumnY, ColumnH, PlateX, PlateY, PlateW, PlateH;
        }
        static readonly Layers[] _layers = new Layers[3];
        static readonly Dictionary<(string Name, bool Grey), (nint Tex, int W, int H)> PictureTex = new();
        static readonly Dictionary<string, Task<(byte[] Rgba, int W, int H)>> Loading = new();
        static string _fadeFrom;               // the slideshow's picture before the running fade

        static string ShotOf(int g) => _shot[g] ??= StageShot[g];

        static LayerKey KeyOf(int g) => new(_w, _h, _pointsW, _pointsH, _safe, Tr.Lang, _infoVersion, _hints, _known?.Version,
            g == _sel ? _playBlocked : null, _importGame == g ? _import?.Error : null);

        static bool Fresh(int g) => _layers[g]?.Key == KeyOf(g) && PictureTex.ContainsKey((ShotOf(g), !_games[g].Ready));

        // At rest: one game's layers, the stage's own first; true: there was something to do. The neighbours' pictures are
        // read on a worker thread.
        static bool PrepareLayers()
        {
            if (_page != Page.Main || Moving || _dirty || _away || Copying || _finger is not null || _dev == null || PhoneSurface.Gone(_window)) return false;
            foreach (int g in _sel == 1 ? [1, 2, 0] : _sel == 0 ? [0, 1, 2] : new[] { 2, 1, 0 })
            {
                if (Fresh(g)) continue;
                string name = ShotOf(g);
                if (!Pictures.ContainsKey(name))
                {
                    if (!Loading.TryGetValue(name, out var task))
                    {
                        bool tablet = IsTablet(_w, _h, _pointsW, _pointsH);
                        Loading[name] = task = Task.Run(() => ReadPicture(name, tablet));
                    }
                    if (Script.Count == 0 && !task.IsCompleted) continue;
                }
                MakeLayers(g);
                return true;
            }
            return false;
        }

        // The games `from`..`to` have their layers. What the footer says may be behind by the press that started this (the
        // pad's hints): it comes with the resting frame, not at the price of two sets of layers before the first one.
        // keep: the game a transition leaves is shown as it was.
        static void Ensure(int from, int to, int keep = -1)
        {
            for (int g = Math.Max(0, from); g <= Math.Min(2, to); g++)
            {
                var now = KeyOf(g);
                bool good = _layers[g]?.Key is { } k && PictureTex.ContainsKey((ShotOf(g), !_games[g].Ready))
                    && (g == keep ? (k.W, k.H) == (_w, _h) : k with { Hints = now.Hints, Update = now.Update } == now);
                if (!good) { MakeLayers(g); _motionLayers++; }
            }
        }

        static void MakeLayers(int g)
        {
            long t0 = Stopwatch.GetTimestamp();
            var (sel, focus, ring, blocked) = (_sel, _focus, _ring, _playBlocked);
            var items = Items.ToArray();
            var key = KeyOf(g);
            var at = Arrange();
            var pal = Palettes[g];
            float k = at.K;
            if (g != _sel) _playBlocked = null;
            _sel = g; _ring = false;
            var l = _layers[g] ??= new Layers();

            Items.Clear();
            Array.Clear(_px);
            ComposeStage(at, pal, Part.Fades | Part.Chrome);
            DrawItems(at, pal);
            Texture(ref l.Overlay, _w, _h, key.W == l.Key?.W && key.H == l.Key?.H);
            Upload(l.Overlay, _px, _w, 0, 0, _w, _h);

            // the column under the top row, to the footer; a refusal's lines run to the right edge
            Items.Clear();
            Array.Clear(_px);
            ComposeStage(at, pal, Part.Column);
            DrawItems(at, pal);
            int y = (int)((at.Top + at.BarH) * k), w = _playBlocked != null ? _w : Math.Min(_w, (int)MathF.Ceiling((at.X0 + at.ColW + 12) * k)), h = Math.Max(1, (int)(at.FootTop * k) - y);
            bool same = (w, h) == (l.ColumnW, l.ColumnH);
            (l.ColumnW, l.ColumnY, l.ColumnH) = (w, y, h);
            Texture(ref l.Column, w, h, same);
            Upload(l.Column, _px, _w, 0, y, w, h);

            var tab = TabAt(at, g);
            TabPlate(at, pal, g);
            (int px, int py) = ((int)(tab.X * k), (int)(tab.Y * k));
            int pw = Math.Min(_w - px, (int)MathF.Ceiling(tab.W * k) + 2), ph = Math.Min(_h - py, (int)MathF.Ceiling(tab.H * k) + 2);
            same = (pw, ph) == (l.PlateW, l.PlateH);
            (l.PlateX, l.PlateY, l.PlateW, l.PlateH) = (px, py, pw, ph);
            Texture(ref l.Plate, pw, ph, same);
            Upload(l.Plate, _px, _w, px, py, pw, ph);

            bool grey = !_games[g].Ready;
            string name = ShotOf(g);
            if (!PictureTex.ContainsKey((name, grey)))
            {
                var im = Picture(name);
                SDL_GPUTexture* tex = null;
                Texture(ref tex, im.W, im.H, false);
                Upload(tex, grey ? Grey(im.Rgba) : im.Rgba, im.W, 0, 0, im.W, im.H);
                PictureTex[(name, grey)] = ((nint)tex, im.W, im.H);
            }
            foreach (var old in PictureTex.Keys.Where(p => !(Fading && p.Name == _fadeFrom) && !Enumerable.Range(0, 3).Any(i => p.Name == ShotOf(i))).ToArray())
            {
                SDL_ReleaseGPUTexture(_dev, (SDL_GPUTexture*)PictureTex[old].Tex);
                PictureTex.Remove(old);
            }
            l.Key = key;
            (_sel, _focus, _ring, _playBlocked) = (sel, focus, ring, blocked);
            Items.Clear(); Items.AddRange(items);
            Say("layers", string.Create(CultureInfo.InvariantCulture, $"layers: game {g + 1} made in {Stopwatch.GetElapsedTime(t0).TotalMilliseconds:0.0} ms"));
        }

        // CSS grayscale(1), as Backdrop's.
        static byte[] Grey(byte[] rgba)
        {
            var to = new byte[rgba.Length];
            Parallel.For(0, rgba.Length / 4 / 4096 + 1, block =>
            {
                for (int o = block * 16384, end = Math.Min(o + 16384, rgba.Length); o < end; o += 4)
                {
                    to[o] = to[o + 1] = to[o + 2] = (byte)(0.2126f * rgba[o] + 0.7152f * rgba[o + 1] + 0.0722f * rgba[o + 2] + 0.5f);
                    to[o + 3] = 255;
                }
            });
            return to;
        }

        // ── a transition's frame ──────────────────────────────────────────────────────────────────────────────────
        enum Pipe { Overlay, Picture, Over }
        readonly record struct Quad(Pipe Pipe, nint Tex, float X, float Y, float W, float H, float U0, float V0, float U1, float V1, float Rgb, float A);
        static readonly List<Quad> Quads = new();
        const int MostQuads = 32;
        static readonly SDL_GPUGraphicsPipeline*[] _quadPipes = new SDL_GPUGraphicsPipeline*[3];
        static SDL_GPUSampler* _linear;
        static SDL_GPUBuffer* _quadsVb;
        static SDL_GPUTransferBuffer* _quadsUp;

        static void MotionQuads()
        {
            var at = Arrange();
            float p = _pos, c = Math.Clamp(p, 0f, 2f), slide = _reduced ? 0 : 1;
            int a = Math.Min((int)c, 1);
            nint opaque = 0;
            for (int g = a; g <= a + 1; g++)
            {
                float w = g == a ? 1 - (c - a) : c - a;
                if (w <= 0 || _layers[g] is not { } l) continue;
                Quads.Add(new(Pipe.Overlay, (nint)l.Overlay, 0, 0, _w, _h, 0, 0, 1, 1, w, 1));
                bool grey = !_games[g].Ready;
                float light = w * (grey ? 0.70f : 1f), shown = 1;
                void Shown(string name, float share)
                {
                    if (!PictureTex.TryGetValue((name, grey), out var t)) return;
                    var (ox, oy, scale) = PicturePlace(at, name, t.W, t.H);
                    ox += slide * (g - p) * PictureSpan * _w;
                    float pw = t.W * scale, ph = t.H * scale;
                    // past the picture's own edge its mirror image, so that a slide opens no gap
                    Quads.Add(new(Pipe.Picture, t.Tex, 0, 0, _w, _h, -ox / pw, -oy / ph, (_w - ox) / pw, (_h - oy) / ph, light * share, 1));
                    opaque = t.Tex;
                }
                if (Fading && g == _shotGame && _fadeFrom != null && PictureTex.ContainsKey((_fadeFrom, grey)))
                {
                    shown = FadeWeight();
                    Shown(_fadeFrom, 1 - shown);
                }
                Shown(ShotOf(g), shown);
            }
            if (Fading && _shotNow - _fadeSince >= Shots.Fade.TotalSeconds) _fadeSince = double.NaN;
            if (opaque != 0) Quads.Add(new(Pipe.Overlay, opaque, 0, 0, _w, _h, 0, 0, 1, 1, 0, 1));   // the target's alpha back to 1
            float step = (TabAt(at, 1).X - TabAt(at, 0).X) * at.K;
            for (int g = 0; g < 3; g++)
            {
                float near = MathF.Max(0, 1 - MathF.Abs(c - g));
                if (near <= 0 || _layers[g] is not { } l) continue;
                float x = l.PlateX + slide * (Math.Clamp(p, -0.15f, 2.15f) - g) * step;
                Quads.Add(new(Pipe.Over, (nint)l.Plate, x, l.PlateY, l.PlateW, l.PlateH, 0, 0, 1, 1, near, near));
                near = MathF.Max(0, 1 - MathF.Abs(p - g));
                Quads.Add(new(Pipe.Over, (nint)l.Column, slide * (g - p) * ColumnSpan * _w, l.ColumnY, l.ColumnW, l.ColumnH, 0, 0, 1, 1, near, near));
            }
        }

        static void UploadQuads(SDL_GPUCommandBuffer* cmd)
        {
            int n = Math.Min(Quads.Count, MostQuads);
            var v = new Span<float>((void*)SDL_MapGPUTransferBuffer(_dev, _quadsUp, true), n * 48);
            for (int q = 0, o = 0; q < n; q++)
            {
                var d = Quads[q];
                for (int c = 0; c < 6; c++)
                {
                    bool right = c is 1 or 2 or 4, low = c is 2 or 4 or 5;   // (0,0) (1,0) (1,1)  (0,0) (1,1) (0,1)
                    v[o++] = (d.X + (right ? d.W : 0)) / _w; v[o++] = (d.Y + (low ? d.H : 0)) / _h;
                    v[o++] = right ? d.U1 : d.U0; v[o++] = low ? d.V1 : d.V0;
                    v[o++] = d.Rgb; v[o++] = d.Rgb; v[o++] = d.Rgb; v[o++] = d.A;
                }
            }
            SDL_UnmapGPUTransferBuffer(_dev, _quadsUp);
            var cp = SDL_BeginGPUCopyPass(cmd);
            var src = new SDL_GPUTransferBufferLocation { transfer_buffer = _quadsUp };
            var dst = new SDL_GPUBufferRegion { buffer = _quadsVb, size = (uint)(n * 192) };
            SDL_UploadToGPUBuffer(cp, &src, &dst, true);
            SDL_EndGPUCopyPass(cp);
        }

        static void DrawQuads(SDL_GPURenderPass* pass, SDL_GPUTextureSamplerBinding* sb)
        {
            if (Quads.Count == 0) return;
            var vb = new SDL_GPUBufferBinding { buffer = _quadsVb };
            SDL_BindGPUVertexBuffers(pass, 0, &vb, 1);
            for (int q = 0; q < Quads.Count && q < MostQuads; q++)
            {
                SDL_BindGPUGraphicsPipeline(pass, _quadPipes[(int)Quads[q].Pipe]);
                for (int i = 0; i < 4; i++) sb[i] = new SDL_GPUTextureSamplerBinding { texture = (SDL_GPUTexture*)Quads[q].Tex, sampler = _linear };
                SDL_BindGPUFragmentSamplers(pass, 0, sb, _d3d12 ? 4u : 1u);
                SDL_DrawGPUPrimitives(pass, 6, 1, (uint)(q * 6), 0);
            }
        }

        // ── the device's part ─────────────────────────────────────────────────────────────────────────────────────
        static SDL_GPUGraphicsPipeline* BlendPipeline(SDL_GPUGraphicsPipelineCreateInfo ci, SDL_GPUTextureFormat format,
            SDL_GPUBlendFactor src, SDL_GPUBlendFactor dst, SDL_GPUBlendFactor srcA, SDL_GPUBlendFactor dstA)
        {
            var target = new SDL_GPUColorTargetDescription
            {
                format = format,
                blend_state = new SDL_GPUColorTargetBlendState
                {
                    enable_blend = true,
                    src_color_blendfactor = src,
                    dst_color_blendfactor = dst,
                    color_blend_op = SDL_GPUBlendOp.SDL_GPU_BLENDOP_ADD,
                    src_alpha_blendfactor = srcA,
                    dst_alpha_blendfactor = dstA,
                    alpha_blend_op = SDL_GPUBlendOp.SDL_GPU_BLENDOP_ADD,
                },
            };
            ci.target_info = new SDL_GPUGraphicsPipelineTargetInfo { color_target_descriptions = &target, num_color_targets = 1 };
            return SDL_CreateGPUGraphicsPipeline(_dev, &ci);
        }

        static bool OpenMotion(SDL_GPUGraphicsPipelineCreateInfo ci, SDL_GPUTextureFormat format)
        {
            const SDL_GPUBlendFactor one = SDL_GPUBlendFactor.SDL_GPU_BLENDFACTOR_ONE, zero = SDL_GPUBlendFactor.SDL_GPU_BLENDFACTOR_ZERO;
            // the overlay adds its colour and leaves its alpha in the target; the picture under it is added where that alpha lets it
            _quadPipes[(int)Pipe.Overlay] = BlendPipeline(ci, format, one, one, one, zero);
            _quadPipes[(int)Pipe.Picture] = BlendPipeline(ci, format, SDL_GPUBlendFactor.SDL_GPU_BLENDFACTOR_ONE_MINUS_DST_ALPHA, one, zero, one);
            _quadPipes[(int)Pipe.Over] = BlendPipeline(ci, format, one, SDL_GPUBlendFactor.SDL_GPU_BLENDFACTOR_ONE_MINUS_SRC_ALPHA, one, SDL_GPUBlendFactor.SDL_GPU_BLENDFACTOR_ONE_MINUS_SRC_ALPHA);
            const SDL_GPUSamplerAddressMode mirror = SDL_GPUSamplerAddressMode.SDL_GPU_SAMPLERADDRESSMODE_MIRRORED_REPEAT;
            var si = new SDL_GPUSamplerCreateInfo { min_filter = SDL_GPUFilter.SDL_GPU_FILTER_LINEAR, mag_filter = SDL_GPUFilter.SDL_GPU_FILTER_LINEAR, address_mode_u = mirror, address_mode_v = mirror, address_mode_w = mirror };
            _linear = SDL_CreateGPUSampler(_dev, &si);
            var bci = new SDL_GPUBufferCreateInfo { usage = SDL_GPUBufferUsageFlags.SDL_GPU_BUFFERUSAGE_VERTEX, size = MostQuads * 192 };
            _quadsVb = SDL_CreateGPUBuffer(_dev, &bci);
            var tci = new SDL_GPUTransferBufferCreateInfo { usage = SDL_GPUTransferBufferUsage.SDL_GPU_TRANSFERBUFFERUSAGE_UPLOAD, size = bci.size };
            _quadsUp = SDL_CreateGPUTransferBuffer(_dev, &tci);
            return _quadPipes[0] != null && _quadPipes[1] != null && _quadPipes[2] != null && _linear != null && _quadsVb != null && _quadsUp != null;
        }

        // A texture of that size; the one there is kept when it has it.
        static void Texture(ref SDL_GPUTexture* tex, int w, int h, bool same)
        {
            if (tex != null && same) return;
            if (tex != null) SDL_ReleaseGPUTexture(_dev, tex);
            var ci = new SDL_GPUTextureCreateInfo
            {
                type = SDL_GPUTextureType.SDL_GPU_TEXTURETYPE_2D,
                format = SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_R8G8B8A8_UNORM,
                usage = SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_SAMPLER,
                width = (uint)w,
                height = (uint)h,
                layer_count_or_depth = 1,
                num_levels = 1,
            };
            tex = SDL_CreateGPUTexture(_dev, &ci);
        }

        // The rectangle (x, y, w, h) of an image `srcW` pixels wide into the whole texture.
        static void Upload(SDL_GPUTexture* tex, byte[] src, int srcW, int x, int y, int w, int h)
        {
            var tci = new SDL_GPUTransferBufferCreateInfo { usage = SDL_GPUTransferBufferUsage.SDL_GPU_TRANSFERBUFFERUSAGE_UPLOAD, size = (uint)(w * h * 4) };
            var tb = SDL_CreateGPUTransferBuffer(_dev, &tci);
            if (tex == null || tb == null) return;
            var to = new Span<byte>((void*)SDL_MapGPUTransferBuffer(_dev, tb, false), w * h * 4);
            for (int j = 0; j < h; j++) src.AsSpan(((y + j) * srcW + x) * 4, w * 4).CopyTo(to[(j * w * 4)..]);
            SDL_UnmapGPUTransferBuffer(_dev, tb);
            var cmd = SDL_AcquireGPUCommandBuffer(_dev);
            var cp = SDL_BeginGPUCopyPass(cmd);
            var info = new SDL_GPUTextureTransferInfo { transfer_buffer = tb, pixels_per_row = (uint)w, rows_per_layer = (uint)h };
            var reg = new SDL_GPUTextureRegion { texture = tex, w = (uint)w, h = (uint)h, d = 1 };
            SDL_UploadToGPUTexture(cp, &info, &reg, true);
            SDL_EndGPUCopyPass(cp);
            SDL_SubmitGPUCommandBuffer(cmd);
            SDL_ReleaseGPUTransferBuffer(_dev, tb);
        }

        // Another window size: a running transition ends, the layers and the pictures' set are the old size's.
        static void MotionResized()
        {
            LetGo();
            _settle = null; _pos = _sel;
            DropLayers();
        }

        static void DropLayers()
        {
            DropPress();
            for (int g = 0; g < 3; g++)
                if (_layers[g] is { } l)
                {
                    if (l.Overlay != null) SDL_ReleaseGPUTexture(_dev, l.Overlay);
                    if (l.Column != null) SDL_ReleaseGPUTexture(_dev, l.Column);
                    if (l.Plate != null) SDL_ReleaseGPUTexture(_dev, l.Plate);
                    _layers[g] = null;
                }
            foreach (var t in PictureTex.Values) SDL_ReleaseGPUTexture(_dev, (SDL_GPUTexture*)t.Tex);
            PictureTex.Clear();
        }

        static void CloseMotion()
        {
            DropLayers();
            for (int i = 0; i < 3; i++) if (_quadPipes[i] != null) { SDL_ReleaseGPUGraphicsPipeline(_dev, _quadPipes[i]); _quadPipes[i] = null; }
            if (_linear != null) SDL_ReleaseGPUSampler(_dev, _linear);
            if (_quadsVb != null) SDL_ReleaseGPUBuffer(_dev, _quadsVb);
            if (_quadsUp != null) SDL_ReleaseGPUTransferBuffer(_dev, _quadsUp);
        }
    }
}

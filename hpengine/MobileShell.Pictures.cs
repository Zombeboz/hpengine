// NOT ORIGINAL (the start screen): the stage's slideshow — the launcher's set of pictures of the chosen game (Tr.cs Shots),
// the launcher's interval and crossfade. The screen is drawn on demand: the slideshow composes one frame at a change and
// the GPU blends it over the frame before it for the fade's length; between changes nothing is drawn (battery).
using HPEngine.Launcher;
using SDL;
using static SDL.SDL3;

namespace HPEngine
{
    static unsafe partial class MobileShell
    {
        static readonly string[] _shot = new string[3];   // each game's stage picture; null: not shown yet
        static int _shotGame = -1;                        // the game whose picture the interval is counted for
        static double _shotSince, _fadeSince = double.NaN, _shotNow;
        static bool _away, _fadeNext;                     // the app is in the background; the next upload starts a fade
        static int _draws;
        static SDL_GPUTexture* _fromTex;                  // the frame the fade starts from
        static SDL_GPUGraphicsPipeline* _fadePipe;

        static bool Fading => !double.IsNaN(_fadeSince);

        // Each picture's subject: a share of its width (the pictures keep their whole height on every landscape screen, so
        // only the horizontal place is chosen). The phone's stage puts it right of the middle, clear of the title and of
        // the fade from the left.
        const float PhoneAnchor = 0.6f;
        static float FocusX(string name) => name switch
        {
            "hp1-mirror-of-erised" => 0.52f,
            "hp1-library" => 0.55f,
            "hp1-great-staircase-hall" => 0.62f,
            "hp1-norbert-charlie-moon" => 0.68f,
            "hp2-dueling-club" => 0.50f,
            "hp2-tom-riddle" => 0.47f,
            "hp2-lockhart-corridor" => 0.60f,
            "hp2-great-hall-students" => 0.58f,
            "hp3-hagrid-buckbeak" => 0.62f,
            "hp3-express-viaduct" => 0.74f,
            "hp3-boggart-dementor" => 0.56f,
            "hp3-castle-facade" => 0.52f,
            _ => 0.5f,
        };

        // The chosen game's picture now; the first is the arrangement's own (StageShot / TabletShot).
        static string Shot(bool tablet) => _shot[_sel] ??= (tablet ? TabletShot : StageShot)[_sel];

        static void SlideshowEvent(SDL_EventType type)
        {
            if (type is SDL_EventType.SDL_EVENT_DID_ENTER_BACKGROUND or SDL_EventType.SDL_EVENT_WINDOW_MINIMIZED) _away = true;
            else if (type is SDL_EventType.SDL_EVENT_DID_ENTER_FOREGROUND or SDL_EventType.SDL_EVENT_WINDOW_RESTORED) _away = false;
        }

        // One tick at `now` seconds, the launcher's rule (MainWindow.ShotTick): the stage's picture advances to the next of
        // its game's set after Shots.Interval while the stage is seen; a pause, HP2's pages or another game restart it.
        static void Slideshow(double now)
        {
            _shotNow = now;
            if (Fading && (_shotGame != _sel || _page != Page.Main || _away)) _fadeSince = double.NaN;   // what changed composes anew
            if (!Shots.Advances(!_away, false, _page != Page.Main) || _shotGame != _sel || _shot[_sel] is null) { _shotGame = _sel; _shotSince = now; return; }
            if (now - _shotSince < Shots.Interval.TotalSeconds) return;
            _shotSince = now;
            // one stage picture per game stays decoded (6 MB each), not the whole set: it is composed, the fade is the GPU's
            if (!CardShot.Contains(_shot[_sel])) Pictures.Remove(_shot[_sel]);
            _shot[_sel] = Shots.Next(_sel, _shot[_sel]);
            _fadeNext = true; _dirty = true;
            Say("slideshow", $"slideshow: game {_sel + 1} shows {_shot[_sel]}");
        }

        // Before a composed frame is uploaded: at a change of picture the frame on the screen is kept to fade from.
        static void FadeStart()
        {
            _draws++;
            if (!_fadeNext) return;
            _fadeNext = false;
            var t = _frameTex; _frameTex = _fromTex; _fromTex = t;
            _fadeSince = _shotNow;
        }

        // The new frame over the old one at the fade's weight (the launcher's cubic ease in and out); at weight 1, the new
        // frame alone, the fade ends.
        static void FadeOver(SDL_GPURenderPass* pass, SDL_GPUTextureSamplerBinding* sb)
        {
            float t = Math.Clamp((float)((_shotNow - _fadeSince) / Shots.Fade.TotalSeconds), 0f, 1f);
            t = t < 0.5f ? 4 * t * t * t : 1 - MathF.Pow(-2 * t + 2, 3) / 2;
            for (int i = 0; i < 4; i++) sb[i] = new SDL_GPUTextureSamplerBinding { texture = _frameTex, sampler = _sampler };
            SDL_BindGPUGraphicsPipeline(pass, _fadePipe);
            SDL_SetGPUBlendConstants(pass, new SDL_FColor { r = t, g = t, b = t, a = t });
            SDL_BindGPUFragmentSamplers(pass, 0, sb, _d3d12 ? 4u : 1u);
            SDL_DrawGPUPrimitives(pass, 6, 1, 0, 0);
            if (_shotNow - _fadeSince >= Shots.Fade.TotalSeconds) _fadeSince = double.NaN;
        }

        // The screen's pipeline with a blend of source and target by one constant weight.
        static SDL_GPUGraphicsPipeline* FadePipeline(SDL_GPUGraphicsPipelineCreateInfo ci, SDL_GPUTextureFormat format)
        {
            var target = new SDL_GPUColorTargetDescription
            {
                format = format,
                blend_state = new SDL_GPUColorTargetBlendState
                {
                    enable_blend = true,
                    src_color_blendfactor = SDL_GPUBlendFactor.SDL_GPU_BLENDFACTOR_CONSTANT_COLOR,
                    dst_color_blendfactor = SDL_GPUBlendFactor.SDL_GPU_BLENDFACTOR_ONE_MINUS_CONSTANT_COLOR,
                    color_blend_op = SDL_GPUBlendOp.SDL_GPU_BLENDOP_ADD,
                    src_alpha_blendfactor = SDL_GPUBlendFactor.SDL_GPU_BLENDFACTOR_ONE,
                    dst_alpha_blendfactor = SDL_GPUBlendFactor.SDL_GPU_BLENDFACTOR_ZERO,
                    alpha_blend_op = SDL_GPUBlendOp.SDL_GPU_BLENDOP_ADD,
                },
            };
            ci.target_info = new SDL_GPUGraphicsPipelineTargetInfo { color_target_descriptions = &target, num_color_targets = 1 };
            return SDL_CreateGPUGraphicsPipeline(_dev, &ci);
        }
    }
}

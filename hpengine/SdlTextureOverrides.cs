// TEXTURE OVERRIDES ON THE DEVICE (NOT ORIGINAL, D-94; TextureOverrides.cs). One GPU texture per overridden object, shared
// by every draw variant (masked draws alpha-test the file's alpha) and every Texture Detail level (the option does not
// apply to it); block-compressed data goes up as it is. Made where the level's textures are made, behind the loading
// picture; the file's bytes are not kept.
using System;
using System.Diagnostics;
using SDL;
using static SDL.SDL3;

namespace HPEngine
{
    sealed unsafe partial class Renderer
    {
        public TextureOverrides Overrides;   // null: no enabled mod has .dds textures
        // path -> the device texture; 0: refused (said once), the original is drawn
        readonly Dictionary<string, nint> _overrideTex = new(StringComparer.OrdinalIgnoreCase);
        int _overrides, _built; long _overrideBytes; double _overrideMs;
        int _overridesSaid; long _overrideBytesSaid; double _overrideMsSaid;

        nint OverrideFor(string path)
        {
            if (Overrides is null) return 0;
            if (_overrideTex.TryGetValue(path, out nint t)) return t;
            if (_src is null || !Overrides.TryGet(path, out string file)) return 0;
            long t0 = Stopwatch.GetTimestamp();
            _overrideTex[path] = t = Overrides.IsTexture(_src, path) ? LoadOverride(file) : 0;
            if (t != 0) _overrideMs += Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
            // counted like any texture made (PlayBudget "[First]" when it happens in play)
            HP1.UEScript.UESlow.Note("textures", path, t0);
            return t;
        }

        static SDL_GPUTextureFormat OverrideFormat(DdsFormat f) => f switch
        {
            DdsFormat.Bc1 => SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_BC1_RGBA_UNORM,
            DdsFormat.Bc2 => SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_BC2_RGBA_UNORM,
            DdsFormat.Bc3 => SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_BC3_RGBA_UNORM,
            DdsFormat.Bc7 => SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_BC7_RGBA_UNORM,
            DdsFormat.Bgra8 => SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_B8G8R8A8_UNORM,
            _ => SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_R8G8B8A8_UNORM,
        };

        nint LoadOverride(string file)
        {
            nint Skip(string why) { Console.Error.WriteLine(TextureOverrides.Skipped(file, why)); return 0; }
            byte[] bytes;
            try { bytes = File.ReadAllBytes(file); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Skip(e.Message); }
            DdsImage img = DdsImage.Read(bytes, out string why);
            if (img is null) return Skip(why);
            var f = OverrideFormat(img.Format);
            if (!SDL_GPUTextureSupportsFormat(_dev, f, SDL_GPUTextureType.SDL_GPU_TEXTURETYPE_2D, SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_SAMPLER))
                return Skip($"the GPU has no {img.Format}");
            int full = DdsImage.FullLevels(img.Width, img.Height);
            bool build = img.Mips.Length == 1 && full > 1;
            var tex = Tex(f, img.Width, img.Height, img.Mips.Length, SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_SAMPLER);
            if (tex == null) return Skip($"the GPU did not create a {img.Width}x{img.Height} {img.Format} texture");
            long gpu0 = Stopwatch.GetTimestamp();
            if (GpuUpload.Mips(_dev, Driver, tex, f, img.Width, img.Height, img.Mips, img.Mips.Length) is string error)
            { SDL_ReleaseGPUTexture(_dev, tex); return Skip(error); }
            long size = 0; foreach (var m in img.Mips) size += m.Length;
            if (build)
            {
                var chain = BuildChain(tex, img.Width, img.Height, full);
                SDL_ReleaseGPUTexture(_dev, tex);
                _texSize.Remove((nint)tex);
                if (chain == null) return Skip($"the mip chain was not built: {SDL_GetError()}");
                tex = chain;
                size = 0; for (int l = 0; l < full; l++) size += 4L * Math.Max(1, img.Width >> l) * Math.Max(1, img.Height >> l);
                _built++;
            }
            _texGpuTicks += Stopwatch.GetTimestamp() - gpu0;
            _texSize[(nint)tex] = size;   // Tex counted four bytes a texel
            PreparedTextureBytes += size;
            _overrides++; _overrideBytes += size;
            return (nint)tex;
        }

        // A file of one level gets the full chain, as the renderer the packs follow loads it (Kentie d3d10drv v29
        // texconverter.cpp:112-129: D3DX10CreateTextureFromFile with MipLevels = D3DX10_DEFAULT); without it the surface
        // shimmers at a distance where the game's own texture is filtered. The GPU makes it: block data has no
        // SDL_GenerateMipmapsForGPUTexture, so the level is blitted (decoded by the sampler) into an RGBA8 texture, whose
        // mips the GPU then generates. null: the backend refused (SDL_GetError).
        SDL_GPUTexture* BuildChain(SDL_GPUTexture* source, int width, int height, int levels)
        {
            var chain = Tex(SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_R8G8B8A8_UNORM, width, height, levels,
                SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_SAMPLER | SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_COLOR_TARGET);
            if (chain == null) return null;
            var cmd = SDL_AcquireGPUCommandBuffer(_dev);
            var blit = new SDL_GPUBlitInfo
            {
                source = new SDL_GPUBlitRegion { texture = source, w = (uint)width, h = (uint)height },
                destination = new SDL_GPUBlitRegion { texture = chain, w = (uint)width, h = (uint)height },
                load_op = SDL_GPULoadOp.SDL_GPU_LOADOP_DONT_CARE,
                filter = SDL_GPUFilter.SDL_GPU_FILTER_NEAREST,
            };
            SDL_BlitGPUTexture(cmd, &blit);
            SDL_GenerateMipmapsForGPUTexture(cmd, chain);
            if (SDL_SubmitGPUCommandBuffer(cmd)) return chain;
            SDL_ReleaseGPUTexture(_dev, chain);
            return null;
        }

        // The reach list's textures that no draw is known for yet (Core's list): an override is one image for every
        // variant, so it can be made now.
        public void PrepareOverride(string path) => OverrideFor(path);

        // The journal line of a level load: what this load made and what the session holds (nothing is released).
        public string OverrideReport(string map)
        {
            if (Overrides is null) return null;
            string line = FormattableString.Invariant($"{TextureOverrides.Tag}map={map}: {_overrides - _overridesSaid} textures loaded ({(_overrideBytes - _overrideBytesSaid) / 1048576.0:F2} MB of GPU memory, {_overrideMs - _overrideMsSaid:F0} ms); held {_overrides} / {_overrideBytes / 1048576.0:F2} MB ({_built} with a mip chain built here)");
            _overridesSaid = _overrides; _overrideBytesSaid = _overrideBytes; _overrideMsSaid = _overrideMs;
            return line;
        }
    }
}

// NOT ORIGINAL: the phone's on-screen controls over HP3's presented picture (Input/TouchControls.cs: the controls HP1/HP2
// draw in their 2D pass, the same geometry and look, Input/TouchLook.cs). Drawn onto the swapchain after the frame's blit, through the
// engine's 2D shader (Hud/shaders/hud.hlsl, the CanvasTile branch, alpha blended), so the frame (EndFrame's pixels: shots,
// the judges' input) never has them. The buttons' symbols (OverlayDisc.Glyph) are a second draw over the discs, from the
// symbols' texture. Android; iOS still shows UIKit views (ios/Hp3Touch.cs, from PR #49).
using System;
using System.Collections.Generic;
using HP1.Core;
using HP1.UEScript;
using HP1.UEScript.Render;
using HPEngine.Input;
using SDL;
using static SDL.SDL3;

namespace HPEngine.Hp3
{
    public sealed unsafe partial class UE2GpuDevice
    {
        const int TouchMax = 32;                       // discs a frame can show
        readonly List<TouchControls.OverlayDisc> _touch = new();
        readonly float[] _touchVerts = new float[TouchMax * 2 * 6 * 8];   // a disc and its symbol
        readonly Dictionary<SDL_GPUTextureFormat, nint> _touchPipes = new();
        SDL_GPUShader* _touchVs, _touchFs;
        SDL_GPUTexture* _touchLook, _touchGlyphs;
        SDL_GPUSampler* _touchSampler;
        SDL_GPUBuffer* _touchVb;
        SDL_GPUTransferBuffer* _touchUp;
        bool _touchFailSaid;
        public int TouchDraws;                         // frames presented with discs (a check reads it)
        public int TouchSymbols;                       // symbols in the last such frame

        // The discs of the next presented frames, in the frame's pixels (Width x Height); the window thread.
        internal void TouchOverlay(List<TouchControls.OverlayDisc> discs)
        {
            _touch.Clear();
            for (int i = 0; i < discs.Count && i < TouchMax; i++) _touch.Add(discs[i]);
        }

        SDL_GPUShader* TouchShader(SDL_GPUShaderFormat fmt, string stage, string entry, SDL_GPUShaderStage st, uint samplers)
        {
            byte[] code = HPEngine.Shaders.Load("hud", stage, fmt), e = System.Text.Encoding.UTF8.GetBytes(entry + "\0");
            fixed (byte* c = code) fixed (byte* pe = e)
            {
                var ci = new SDL_GPUShaderCreateInfo { code_size = (nuint)code.Length, code = c, entrypoint = pe, format = fmt, stage = st, num_samplers = SetSamplers(samplers), num_uniform_buffers = 1 };
                return SDL_CreateGPUShader(_dev, &ci);
            }
        }

        SDL_GPUTexture* TouchTexture((int W, int H, byte[] Rgba)[] levels)
        {
            var mips = new byte[levels.Length][];
            for (int i = 0; i < mips.Length; i++) mips[i] = levels[i].Rgba;
            return UploadNow(new UE2TextureImage { D3DFormat = UE2TextureData.D3DFMT_A8R8G8B8, Width = levels[0].W, Height = levels[0].H, Mips = mips }, SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_R8G8B8A8_UNORM, false);
        }

        nint TouchPipe(SDL_GPUTextureFormat fmt)
        {
            if (_touchPipes.TryGetValue(fmt, out nint p)) return p;
            if (_touchVs == null)
            {
                var sf = HPEngine.Shaders.Pick(SDL_GetGPUShaderFormats(_dev));
                _touchVs = TouchShader(sf, "vert", "vs_main", SDL_GPUShaderStage.SDL_GPU_SHADERSTAGE_VERTEX, 0);
                _touchFs = TouchShader(sf, "frag", "fs_main", SDL_GPUShaderStage.SDL_GPU_SHADERSTAGE_FRAGMENT, 1);
                _touchLook = TouchTexture(TouchLook.Levels(3));
                _touchGlyphs = TouchTexture(TouchControls.GlyphLevels());
                var bci = new SDL_GPUBufferCreateInfo { usage = SDL_GPUBufferUsageFlags.SDL_GPU_BUFFERUSAGE_VERTEX, size = (uint)(_touchVerts.Length * 4) };
                _touchVb = SDL_CreateGPUBuffer(_dev, &bci);
                var tci = new SDL_GPUTransferBufferCreateInfo { usage = SDL_GPUTransferBufferUsage.SDL_GPU_TRANSFERBUFFERUSAGE_UPLOAD, size = bci.size };
                _touchUp = SDL_CreateGPUTransferBuffer(_dev, &tci);
                var si = new SDL_GPUSamplerCreateInfo
                {
                    min_filter = SDL_GPUFilter.SDL_GPU_FILTER_LINEAR,
                    mag_filter = SDL_GPUFilter.SDL_GPU_FILTER_LINEAR,
                    mipmap_mode = SDL_GPUSamplerMipmapMode.SDL_GPU_SAMPLERMIPMAPMODE_NEAREST,
                    max_lod = 1000,   // SdlHudPass._hudLinear's filter
                    address_mode_u = SDL_GPUSamplerAddressMode.SDL_GPU_SAMPLERADDRESSMODE_CLAMP_TO_EDGE,
                    address_mode_v = SDL_GPUSamplerAddressMode.SDL_GPU_SAMPLERADDRESSMODE_CLAMP_TO_EDGE,
                    address_mode_w = SDL_GPUSamplerAddressMode.SDL_GPU_SAMPLERADDRESSMODE_CLAMP_TO_EDGE,
                };
                _touchSampler = SDL_CreateGPUSampler(_dev, &si);
            }
            if (_touchVs != null && _touchFs != null && _touchLook != null && _touchGlyphs != null && _touchVb != null && _touchUp != null && _touchSampler != null)
            {
                // the 2D pass's vertex (SdlHudPass.EnsureHud): pos, uv, colour; HudBlend.AlphaBlend's factors
                var attrs = stackalloc SDL_GPUVertexAttribute[3];
                attrs[0] = new SDL_GPUVertexAttribute { location = 0, format = SDL_GPUVertexElementFormat.SDL_GPU_VERTEXELEMENTFORMAT_FLOAT2, offset = 0 };
                attrs[1] = new SDL_GPUVertexAttribute { location = 1, format = SDL_GPUVertexElementFormat.SDL_GPU_VERTEXELEMENTFORMAT_FLOAT2, offset = 8 };
                attrs[2] = new SDL_GPUVertexAttribute { location = 2, format = SDL_GPUVertexElementFormat.SDL_GPU_VERTEXELEMENTFORMAT_FLOAT4, offset = 16 };
                var vbd = new SDL_GPUVertexBufferDescription { slot = 0, pitch = 32, input_rate = SDL_GPUVertexInputRate.SDL_GPU_VERTEXINPUTRATE_VERTEX };
                var ctd = new SDL_GPUColorTargetDescription
                {
                    format = fmt,
                    blend_state = new SDL_GPUColorTargetBlendState
                    {
                        enable_blend = true,
                        src_color_blendfactor = SDL_GPUBlendFactor.SDL_GPU_BLENDFACTOR_SRC_ALPHA,
                        dst_color_blendfactor = SDL_GPUBlendFactor.SDL_GPU_BLENDFACTOR_ONE_MINUS_SRC_ALPHA,
                        color_blend_op = SDL_GPUBlendOp.SDL_GPU_BLENDOP_ADD,
                        src_alpha_blendfactor = SDL_GPUBlendFactor.SDL_GPU_BLENDFACTOR_ZERO,
                        dst_alpha_blendfactor = SDL_GPUBlendFactor.SDL_GPU_BLENDFACTOR_ONE,
                        alpha_blend_op = SDL_GPUBlendOp.SDL_GPU_BLENDOP_ADD,
                    },
                };
                var ci = new SDL_GPUGraphicsPipelineCreateInfo
                {
                    vertex_shader = _touchVs,
                    fragment_shader = _touchFs,
                    vertex_input_state = new SDL_GPUVertexInputState { vertex_buffer_descriptions = &vbd, num_vertex_buffers = 1, vertex_attributes = attrs, num_vertex_attributes = 3 },
                    primitive_type = SDL_GPUPrimitiveType.SDL_GPU_PRIMITIVETYPE_TRIANGLELIST,
                    rasterizer_state = new SDL_GPURasterizerState { fill_mode = SDL_GPUFillMode.SDL_GPU_FILLMODE_FILL, cull_mode = SDL_GPUCullMode.SDL_GPU_CULLMODE_NONE },
                    target_info = new SDL_GPUGraphicsPipelineTargetInfo { color_target_descriptions = &ctd, num_color_targets = 1 },
                };
                p = (nint)SDL_CreateGPUGraphicsPipeline(_dev, &ci);
            }
            if (p == 0 && !_touchFailSaid) { _touchFailSaid = true; Console.Error.WriteLine("[HP3] touch overlay refused (the on-screen controls are not drawn): " + SDL_GetError()); }
            return _touchPipes[fmt] = p;
        }

        // Over dst (the swapchain's texture, already holding the frame), between passes of cmd.
        void DrawTouch(SDL_GPUCommandBuffer* cmd, SDL_GPUTexture* dst, SDL_GPUTextureFormat fmt)
        {
            if (!TouchControls.Enabled) return;
            nint pipe = TouchPipe(fmt);   // made with the first presented frame, controls or none in it
            if (pipe == 0 || _touch.Count == 0) return;
            int n = 0;
            void V(float x, float y, float u, float v, float r, float g, float b, float a)
            {
                _touchVerts[n++] = x; _touchVerts[n++] = y; _touchVerts[n++] = u; _touchVerts[n++] = v;
                _touchVerts[n++] = r; _touchVerts[n++] = g; _touchVerts[n++] = b; _touchVerts[n++] = a;
            }
            void Quad(in TouchControls.OverlayDisc d, float half, float u0, float u1, float r, float g, float b, float a)
            {
                float x0 = d.X - half, y0 = d.Y - half, x1 = d.X + half, y1 = d.Y + half;
                V(x0, y0, u0, 0, r, g, b, a); V(x1, y0, u1, 0, r, g, b, a); V(x1, y1, u1, 1, r, g, b, a);
                V(x0, y0, u0, 0, r, g, b, a); V(x1, y1, u1, 1, r, g, b, a); V(x0, y1, u0, 1, r, g, b, a);
            }
            foreach (var d in _touch)
                Quad(d, d.R * TouchLook.Reach, (int)d.Look / (float)TouchLook.LookCount, ((int)d.Look + 1) / (float)TouchLook.LookCount, 1, 1, 1, d.Alpha);
            int discVerts = n / 8;
            var tint = TouchLook.Symbol(3);
            foreach (var d in _touch)
                if (d.Glyph != TouchControls.Glyph.None)   // the cell of AppendOverlay's symbol quad
                    Quad(d, d.R, (int)d.Glyph / (float)TouchControls.GlyphCount, ((int)d.Glyph + 1) / (float)TouchControls.GlyphCount, tint.R, tint.G, tint.B, d.GlyphAlpha);
            TouchSymbols = n / 8 / 6 - _touch.Count;
            new ReadOnlySpan<float>(_touchVerts, 0, n).CopyTo(new Span<float>((void*)SDL_MapGPUTransferBuffer(_dev, _touchUp, true), n));
            SDL_UnmapGPUTransferBuffer(_dev, _touchUp);
            var cp = SDL_BeginGPUCopyPass(cmd);
            var src = new SDL_GPUTransferBufferLocation { transfer_buffer = _touchUp };
            var reg = new SDL_GPUBufferRegion { buffer = _touchVb, size = (uint)(n * 4) };
            SDL_UploadToGPUBuffer(cp, &src, &reg, true);
            SDL_EndGPUCopyPass(cp);
            var ct = new SDL_GPUColorTargetInfo { texture = dst, load_op = SDL_GPULoadOp.SDL_GPU_LOADOP_LOAD, store_op = SDL_GPUStoreOp.SDL_GPU_STOREOP_STORE };
            var pass = SDL_BeginGPURenderPass(cmd, &ct, 1, null);
            SDL_BindGPUGraphicsPipeline(pass, (SDL_GPUGraphicsPipeline*)pipe);
            var vb = new SDL_GPUBufferBinding { buffer = _touchVb };
            SDL_BindGPUVertexBuffers(pass, 0, &vb, 1);
            var tsb = new SDL_GPUTextureSamplerBinding { texture = _touchLook, sampler = _touchSampler };
            BindSamplers(pass, &tsb, 1);
            // the discs are in the frame's pixels; the swapchain may be another size (the vertex stage divides by `screen`)
            float* screen = stackalloc float[4] { Width, Height, 0, 0 };
            float* mode = stackalloc float[4] { 0, 0, 1, 0 };
            SDL_PushGPUVertexUniformData(cmd, 0, (nint)screen, 16);
            SDL_PushGPUFragmentUniformData(cmd, 0, (nint)mode, 16);
            SDL_DrawGPUPrimitives(pass, (uint)discVerts, 1, 0, 0);
            if (n / 8 > discVerts)
            {
                tsb.texture = _touchGlyphs;
                BindSamplers(pass, &tsb, 1);
                SDL_DrawGPUPrimitives(pass, (uint)(n / 8 - discVerts), 1, (uint)discVerts, 0);
            }
            SDL_EndGPURenderPass(pass);
            if (TouchDraws++ == 0) Console.WriteLine($"[HP3] touch overlay: {_touch.Count} discs and {TouchSymbols} symbols drawn over the presented frame (the on-screen controls)");
        }

        void ReleaseTouch()
        {
            foreach (nint p in _touchPipes.Values) if (p != 0) SDL_ReleaseGPUGraphicsPipeline(_dev, (SDL_GPUGraphicsPipeline*)p);
            if (_touchVs != null) SDL_ReleaseGPUShader(_dev, _touchVs);
            if (_touchFs != null) SDL_ReleaseGPUShader(_dev, _touchFs);
            if (_touchLook != null) SDL_ReleaseGPUTexture(_dev, _touchLook);
            if (_touchSampler != null) SDL_ReleaseGPUSampler(_dev, _touchSampler);
            if (_touchGlyphs != null) SDL_ReleaseGPUTexture(_dev, _touchGlyphs);
            if (_touchVb != null) SDL_ReleaseGPUBuffer(_dev, _touchVb);
            if (_touchUp != null) SDL_ReleaseGPUTransferBuffer(_dev, _touchUp);
        }
    }
}

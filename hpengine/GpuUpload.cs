// THE MIP CHAIN COPY INTO A SAMPLED TEXTURE, one owner for block-compressed data: HP3's textures (UE2GpuDevice) and the
// HP1/HP2 .dds overrides (SdlTextureOverrides.cs, D-94).
using System;
using SDL;
using static SDL.SDL3;

namespace HPEngine
{
    static unsafe class GpuUpload
    {
        // mips: face by face, `levels` per face, level 0 of size width x height. null: sent; else why not (the caller
        // releases the texture: its copies did not run). decodeDxt: the D3D format of DXT blocks to decode into the upload
        // buffer for an uncompressed texture f (B8G8R8A8), 0: the mips' bytes as they are.
        public static string Mips(SDL_GPUDevice* dev, string driver, SDL_GPUTexture* tex, SDL_GPUTextureFormat f, int width, int height, byte[][] mips, int levels, int decodeDxt = 0)
        {
            int total = 0;
            for (int i = 0; i < mips.Length; i++) total += decodeDxt == 0 ? mips[i].Length : Math.Max(1, width >> i % levels) * Math.Max(1, height >> i % levels) * 4;
            var tci = new SDL_GPUTransferBufferCreateInfo { usage = SDL_GPUTransferBufferUsage.SDL_GPU_TRANSFERBUFFERUSAGE_UPLOAD, size = (uint)total };
            var tb = SDL_CreateGPUTransferBuffer(dev, &tci);
            byte* map = tb == null ? null : (byte*)SDL_MapGPUTransferBuffer(dev, tb, false);
            // out of memory for its upload buffer: refused with SDL's reason (it was written through a null map)
            if (map == null)
            {
                string why = $"upload buffer: {SDL_GetError()}";
                if (tb != null) SDL_ReleaseGPUTransferBuffer(dev, tb);
                return why;
            }
            int off = 0;
            for (int i = 0; i < mips.Length; i++)
            {
                if (decodeDxt == 0) { mips[i].CopyTo(new Span<byte>(map + off, mips[i].Length)); off += mips[i].Length; continue; }
                int w = Math.Max(1, width >> i % levels), h = Math.Max(1, height >> i % levels);
                if (!HP1.Core.UE2TextureData.DecodeDxt(decodeDxt, w, h, mips[i], new Span<byte>(map + off, w * h * 4)))
                {
                    SDL_UnmapGPUTransferBuffer(dev, tb); SDL_ReleaseGPUTransferBuffer(dev, tb);
                    return $"mip {i}: {mips[i].Length} bytes are less than its {w}x{h} blocks";
                }
                off += w * h * 4;
            }
            SDL_UnmapGPUTransferBuffer(dev, tb);
            var cmd = SDL_AcquireGPUCommandBuffer(dev);
            var cp = SDL_BeginGPUCopyPass(cmd);
            off = 0;
            // Issue #23: D3D12 wants a block-compressed copy footprint in whole blocks (4x4), and this SDL's D3D12 backend
            // passes the region as the footprint; a DXT mip below 4 texels on a side (each DXT chain ends at 2x2 / 1x1) made
            // the command list's Close fail (E_INVALIDARG), so none of the texture's copies ran: the texture stayed zero
            // (hair alpha 0, alpha-tested away; cloaks black). On D3D12 the region is rounded up to whole blocks, as SDL does
            // itself since libsdl-org/SDL 487c3ce6c (issue 15348); Metal and Vulkan take the mip's own size. Each such mip's
            // data is one block row by one block column already (UE2TextureData.CacheMips; DdsImage.MipBytes).
            bool blocks = driver == "direct3d12" && f is SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_BC1_RGBA_UNORM
                or SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_BC2_RGBA_UNORM or SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_BC3_RGBA_UNORM
                or SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_BC7_RGBA_UNORM;
            for (int i = 0; i < mips.Length; i++)
            {
                int w = Math.Max(1, width >> i % levels), h = Math.Max(1, height >> i % levels);
                if (blocks) { w = (w + 3) & ~3; h = (h + 3) & ~3; }
                var info = new SDL_GPUTextureTransferInfo { transfer_buffer = tb, offset = (uint)off };
                var reg = new SDL_GPUTextureRegion { texture = tex, mip_level = (uint)(i % levels), layer = (uint)(i / levels), w = (uint)w, h = (uint)h, d = 1 };
                SDL_UploadToGPUTexture(cp, &info, &reg, false);
                off += decodeDxt == 0 ? mips[i].Length : Math.Max(1, width >> i % levels) * Math.Max(1, height >> i % levels) * 4;
            }
            SDL_EndGPUCopyPass(cp);
            bool sent = SDL_SubmitGPUCommandBuffer(cmd);
            SDL_ReleaseGPUTransferBuffer(dev, tb);
            return sent ? null : $"upload: {SDL_GetError()}";
        }
    }
}

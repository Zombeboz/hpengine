// .DDS HEADER AND MIP CHAIN (NOT ORIGINAL, D-94: texture overrides of an enabled mod, TextureOverrides.cs). Pure: no SDL,
// no file access. Read: DXT1 / DXT3 / DXT5 (BC1 / BC2 / BC3) by FourCC or DX10 header, BC7 by DX10 header, 32-bit BGRA
// and RGBA with an alpha channel. Everything else is refused with a reason; nothing is converted or guessed. An _SRGB
// DXGI format is taken as its UNORM one: the game's textures are sampled in gamma space. The mips are the file's own
// (a file of one level gets its chain on the device, SdlTextureOverrides.cs).
using System;

namespace HPEngine
{
    public enum DdsFormat { Bc1, Bc2, Bc3, Bc7, Bgra8, Rgba8 }

    public sealed class DdsImage
    {
        public DdsFormat Format;
        public int Width, Height;
        public byte[][] Mips;   // largest first

        public const int MaxSide = 16384;
        public static int BlockBytes(DdsFormat f) => f switch { DdsFormat.Bc1 => 8, DdsFormat.Bc2 or DdsFormat.Bc3 or DdsFormat.Bc7 => 16, _ => 0 };
        public static long MipBytes(DdsFormat f, int w, int h) => BlockBytes(f) is int b && b > 0 ? (long)((w + 3) / 4) * ((h + 3) / 4) * b : 4L * w * h;

        // the levels of a full chain, down to 1x1
        public static int FullLevels(int width, int height)
        {
            int n = 1;
            for (int s = Math.Max(width, height); s > 1; s >>= 1) n++;
            return n;
        }

        // null and why: the file is not used.
        public static DdsImage Read(byte[] file, out string why)
        {
            why = null;
            if (file is null || file.Length < 128 || U(file, 0) != 0x20534444 || U(file, 4) != 124 || U(file, 76) != 32)
            { why = "not a .dds file (no DDS header)"; return null; }
            int height = (int)U(file, 12), width = (int)U(file, 16);
            if (width is <= 0 or > MaxSide || height is <= 0 or > MaxSide) { why = $"size {width}x{height} is not usable"; return null; }
            // caps2: cube map 0x200, volume 0x200000
            if ((U(file, 112) & 0x200200) != 0) { why = "a cube or volume texture is not supported"; return null; }
            uint pfFlags = U(file, 80), fourCC = U(file, 84);
            int data = 128;
            DdsFormat format;
            if ((pfFlags & 4) != 0 && fourCC == FourCC("DX10"))
            {
                if (file.Length < 148) { why = "truncated: the DX10 header is cut off"; return null; }
                uint dxgi = U(file, 128), dimension = U(file, 132), cube = U(file, 136), array = U(file, 140);
                if (dimension != 3 || (cube & 4) != 0 || array > 1) { why = "a cube, volume or array texture is not supported"; return null; }
                data = 148;
                switch (dxgi)
                {
                    case 70 or 71 or 72: format = DdsFormat.Bc1; break;
                    case 73 or 74 or 75: format = DdsFormat.Bc2; break;
                    case 76 or 77 or 78: format = DdsFormat.Bc3; break;
                    case 97 or 98 or 99: format = DdsFormat.Bc7; break;
                    case 87 or 90 or 91: format = DdsFormat.Bgra8; break;
                    case 27 or 28 or 29: format = DdsFormat.Rgba8; break;
                    default: why = $"DXGI format {dxgi} is not supported"; return null;
                }
            }
            else if ((pfFlags & 4) != 0)
            {
                if (fourCC == FourCC("DXT1")) format = DdsFormat.Bc1;
                else if (fourCC == FourCC("DXT3")) format = DdsFormat.Bc2;
                else if (fourCC == FourCC("DXT5")) format = DdsFormat.Bc3;
                else { why = $"format {Name(fourCC)} is not supported"; return null; }
            }
            else
            {
                uint bits = U(file, 88), r = U(file, 92), g = U(file, 96), b = U(file, 100), a = U(file, 104);
                bool rgba32 = (pfFlags & 0x41) == 0x41 && bits == 32 && g == 0x0000ff00 && a == 0xff000000;
                if (rgba32 && r == 0x00ff0000 && b == 0x000000ff) format = DdsFormat.Bgra8;
                else if (rgba32 && r == 0x000000ff && b == 0x00ff0000) format = DdsFormat.Rgba8;
                else { why = $"uncompressed {bits}-bit layout is not supported (only 32-bit BGRA or RGBA with alpha)"; return null; }
            }
            // DDSD_MIPMAPCOUNT 0x20000: without it (or with 0) the file holds one level.
            int count = (U(file, 8) & 0x20000) != 0 ? (int)Math.Min(U(file, 28), 32) : 1;
            if (count < 1) count = 1;
            if (count > FullLevels(width, height)) { why = $"{count} mip levels for {width}x{height}"; return null; }
            var mips = new byte[count][];
            long at = data;
            for (int i = 0; i < count; i++)
            {
                long n = MipBytes(format, Math.Max(1, width >> i), Math.Max(1, height >> i));
                if (at + n > file.Length) { why = $"truncated: mip {i} of {count} needs {at + n} bytes, the file has {file.Length}"; return null; }
                mips[i] = file.AsSpan((int)at, (int)n).ToArray();
                at += n;
            }
            return new DdsImage { Format = format, Width = width, Height = height, Mips = mips };
        }

        static uint U(byte[] b, int at) => BitConverter.ToUInt32(b, at);
        static uint FourCC(string s) => (uint)(s[0] | s[1] << 8 | s[2] << 16 | s[3] << 24);
        static string Name(uint c) => c >= 0x20202020 ? new string(new[] { (char)(c & 255), (char)(c >> 8 & 255), (char)(c >> 16 & 255), (char)(c >> 24) }) : "D3DFMT " + c;
    }
}

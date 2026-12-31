// NOT ORIGINAL (the start screen; author 2026-12-29 "add pictures to the second game's slots"): HP2's New Game / Load Game
// slots show the saved game's picture, <slot>/Save0.bmp, as the launcher's cards and HP2's own dialog do
// (Hp2FrontEnd.Slot.Thumb). A used slot without a picture that reads keeps its label alone.
using System.Buffers.Binary;
using HPEngine.Launcher;

namespace HPEngine
{
    static unsafe partial class MobileShell
    {
        // The picture of a slot's button; null: not a slot, a free one, or no picture.
        static (byte[] Rgba, int W, int H)? SlotPicture(Item it)
        {
            if (!it.Id.StartsWith("slot", StringComparison.Ordinal) || _slots[it.Id[^1] - '1'].Thumb is not string thumb) return null;
            string path = new Hp2FrontEnd.Files(Hp2FrontEnd.SaveDir(Beside(_documents))).Host(thumb);
            if (Pictures.TryGetValue(path, out var p)) return p.Rgba is null ? null : p;
            try { p = Bmp(File.ReadAllBytes(path)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or OverflowException)
            {
                Console.Error.WriteLine($"[Shell] slot picture {path}: {e.Message}");
                p = default;
            }
            Pictures[path] = p;
            if (p.Rgba is null) return null;
            Say("slot picture", $"slot picture {path}: {p.W}x{p.H}");
            return p;
        }

        // One slot: a used one shows the saved picture over its whole card (a gradient without one) with its label at the
        // bottom; a free one a dashed card with "Empty".
        static void Slot(Arrangement at, Palette pal, Hp2FrontEnd.Slot s, string section, float x, float y, float w, float h)
        {
            float k = at.K, r = 14 * k;
            string empty = Hp2Word(section, "IDC_SlotEmpty");
            var it = new Item { Id = "slot" + s.N, Label = Hp2FrontEnd.Label(s, empty, Hp2Word(section, "IDC_SlotUsed")), X = x, Y = y, W = w, H = h, R = r, Kind = Kind.Secondary, Enabled = s.Used || _page == Page.Hp2New };
            it.Draw = () =>
            {
                int px = Px(at, at.Tablet ? 16 : 14);
                if (!s.Used)
                {
                    Round(it.X, it.Y, it.W, it.H, r, White, 0.03f);
                    Dashed(it.X, it.Y, it.W, it.H, r, MathF.Max(1, k), 4 * k, pal.Accent, 0.55f);
                    string mid = Fit(empty, px, it.W - 16 * k);
                    Text(mid, it.X + (it.W - Measure(mid, px, false)) / 2, Mid(it.Y + 0.42f * it.H, px), px, false, pal.Dim);
                }
                else if (SlotPicture(it) is { } shot)
                    Image(shot, it.X, it.Y, it.W, it.H, r, 1f, false,
                        (i, j) => (new Rgb(0, 0, 0), 0.85f * Math.Clamp((j + 0.5f - it.Y - 0.55f * it.H) / (0.35f * it.H), 0f, 1f)));
                else
                    for (int j = (int)it.Y; j < (int)(it.Y + it.H); j++)
                        for (int i = (int)it.X; i < (int)(it.X + it.W); i++)
                            Blend(i, j, Mix(pal.Accent, pal.Bottom, 0.75f + 0.25f * (j - it.Y) / it.H), Cover(i + 0.5f, j + 0.5f, it.X, it.Y, it.W, it.H, r));
                if (s.Used) Round(it.X, it.Y, it.W, it.H, r, pal.Accent, 0.55f, MathF.Max(1, k));
                var (label, lpx) = Sized(it.Label, px, it.W - 20 * k);
                Text(label, it.X + 10 * k, Mid(it.Y + it.H - 16 * k, lpx), lpx, false, s.Used ? White : pal.Dim, s.Used ? 1f : 0.6f);
                if (Focused(it)) Ring(it, r);
            };
            Items.Add(it);
        }

        // A Windows bitmap as the games write their pictures: 8 bits with a palette, 24 or 32 bits, not compressed.
        static (byte[] Rgba, int W, int H) Bmp(byte[] file)
        {
            var b = file.AsSpan();
            if (b.Length < 54 || b[0] != 'B' || b[1] != 'M') throw new InvalidDataException("not a BMP file");
            int at = BinaryPrimitives.ReadInt32LittleEndian(b[10..]), header = BinaryPrimitives.ReadInt32LittleEndian(b[14..]);
            int w = BinaryPrimitives.ReadInt32LittleEndian(b[18..]), height = BinaryPrimitives.ReadInt32LittleEndian(b[22..]);
            int bits = BinaryPrimitives.ReadUInt16LittleEndian(b[28..]), compression = BinaryPrimitives.ReadInt32LittleEndian(b[30..]);
            int h = Math.Abs(height);
            if (header < 40 || compression != 0 || bits is not (8 or 24 or 32) || w <= 0 || h <= 0 || w > 4096 || h > 4096)
                throw new InvalidDataException($"BMP {w}x{height}, {bits} bits, compression {compression}: not read");
            int stride = (w * bits + 31) / 32 * 4, palette = 14 + header;
            if (at < 0 || at + (long)stride * h > b.Length) throw new InvalidDataException("BMP cut short");
            var rgba = new byte[w * h * 4];
            for (int y = 0; y < h; y++)
            {
                var row = b.Slice(at + stride * (height > 0 ? h - 1 - y : y), stride);   // a positive height: bottom row first
                for (int x = 0; x < w; x++)
                {
                    var c = bits == 8 ? b.Slice(palette + 4 * row[x], 3) : row.Slice(x * bits / 8, 3);
                    int o = (y * w + x) * 4;
                    rgba[o] = c[2]; rgba[o + 1] = c[1]; rgba[o + 2] = c[0]; rgba[o + 3] = 255;
                }
            }
            return (rgba, w, h);
        }
    }
}

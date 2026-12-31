// NOT ORIGINAL (DECISIONS 2026-12-28 "Phones: an in-engine start screen"): a JPEG reader for the start screen's pictures
// (MobileShell.cs), the launchers' own launcher/shots/wide files as they are. The engine had no JPEG path and takes no library
// for one: this reads what those files are (ITU T.81 Huffman JPEG, 8 bits, baseline or progressive, YCbCr or grey, any
// sampling factors, restart intervals) and refuses anything else by name. Chroma is upsampled by repetition.
// Checked against another decoder by tools/mobile/shell_check.py (the mean difference per channel).
namespace HPEngine
{
    static class Jpeg
    {
        static readonly byte[] ZigZag =
        {
            0, 1, 8, 16, 9, 2, 3, 10, 17, 24, 32, 25, 18, 11, 4, 5, 12, 19, 26, 33, 40, 48, 41, 34, 27, 20, 13, 6, 7, 14, 21, 28,
            35, 42, 49, 56, 57, 50, 43, 36, 29, 22, 15, 23, 30, 37, 44, 51, 58, 59, 52, 45, 38, 31, 39, 46, 53, 60, 61, 54, 47, 55, 62, 63,
        };

        sealed class Huffman
        {
            // T.81 F.2.2.3: the codes of each length are consecutive; MaxCode[l] the largest of length l (-1: none).
            public readonly int[] MinCode = new int[17], MaxCode = new int[18], ValPtr = new int[17];
            public byte[] Values;
        }

        sealed class Component
        {
            public int Id, H, V, Tq, Td, Ta, BlocksW, BlocksH, Pred;
            public short[] Coef;      // BlocksW x BlocksH blocks of 64, natural order
            public byte[] Plane;      // BlocksW*8 x BlocksH*8 samples
        }

        // RGBA rows, top first.
        public static byte[] Decode(byte[] d, out int width, out int height)
        {
            var quant = new ushort[4][];
            var dc = new Huffman[4]; var ac = new Huffman[4];
            Component[] comps = null;
            bool progressive = false;
            int restart = 0, hmax = 1, vmax = 1;
            width = height = 0;
            if (d.Length < 4 || d[0] != 0xFF || d[1] != 0xD8) throw new InvalidDataException("JPEG: no SOI marker");
            int p = 2;
            while (true)
            {
                if (p + 2 > d.Length) throw new InvalidDataException("JPEG: the file ends before EOI");
                if (d[p] != 0xFF) throw new InvalidDataException($"JPEG: no marker at {p}");
                int m = d[p + 1];
                if (m == 0xFF) { p++; continue; }
                if (m == 0xD9) break;
                if (p + 4 > d.Length) throw new InvalidDataException("JPEG: the file ends before EOI");
                int len = (d[p + 2] << 8) | d[p + 3], q = p + 4, end = p + 2 + len;
                switch (m)
                {
                    case 0xDB:
                        while (q < end)
                        {
                            int pq = d[q] >> 4, tq = d[q] & 15; q++;
                            var t = quant[tq] = new ushort[64];
                            for (int i = 0; i < 64; i++) { t[ZigZag[i]] = pq == 0 ? d[q] : (ushort)((d[q] << 8) | d[q + 1]); q += pq == 0 ? 1 : 2; }
                        }
                        break;
                    case 0xC4:
                        while (q < end)
                        {
                            int tc = d[q] >> 4, th = d[q] & 15; q++;
                            var h = new Huffman();
                            int total = 0, code = 0;
                            for (int l = 1; l <= 16; l++)
                            {
                                int n = d[q + l - 1];
                                h.ValPtr[l] = total; h.MinCode[l] = code; h.MaxCode[l] = n == 0 ? -1 : code + n - 1;
                                total += n; code = (code + n) << 1;
                            }
                            q += 16;
                            h.Values = d.AsSpan(q, total).ToArray(); q += total;
                            (tc == 0 ? dc : ac)[th] = h;
                        }
                        break;
                    case 0xC0:
                    case 0xC1:
                    case 0xC2:
                        progressive = m == 0xC2;
                        if (d[q] != 8) throw new InvalidDataException($"JPEG: {d[q]}-bit samples are not read");
                        height = (d[q + 1] << 8) | d[q + 2]; width = (d[q + 3] << 8) | d[q + 4];
                        comps = new Component[d[q + 5]];
                        if (comps.Length != 1 && comps.Length != 3) throw new InvalidDataException($"JPEG: {comps.Length} components are not read");
                        for (int i = 0; i < comps.Length; i++)
                        {
                            comps[i] = new Component { Id = d[q + 6 + 3 * i], H = d[q + 7 + 3 * i] >> 4, V = d[q + 7 + 3 * i] & 15, Tq = d[q + 8 + 3 * i] };
                            hmax = Math.Max(hmax, comps[i].H); vmax = Math.Max(vmax, comps[i].V);
                        }
                        foreach (var c in comps)
                        {
                            c.BlocksW = (width + 8 * hmax - 1) / (8 * hmax) * c.H; c.BlocksH = (height + 8 * vmax - 1) / (8 * vmax) * c.V;
                            c.Coef = new short[c.BlocksW * c.BlocksH * 64];
                        }
                        break;
                    case 0xC3:
                    case 0xC5:
                    case 0xC6:
                    case 0xC7:
                    case 0xC9:
                    case 0xCA:
                    case 0xCB:
                    case 0xCD:
                    case 0xCE:
                    case 0xCF:
                        throw new InvalidDataException($"JPEG: the coding of marker SOF{m - 0xC0} (lossless, hierarchical or arithmetic) is not read");
                    case 0xDD: restart = (d[q] << 8) | d[q + 1]; break;
                    case 0xDA:
                        if (comps == null) throw new InvalidDataException("JPEG: a scan before the frame header");
                        int ns = d[q];
                        var scan = new Component[ns];
                        for (int i = 0; i < ns; i++)
                        {
                            scan[i] = Array.Find(comps, c => c.Id == d[q + 1 + 2 * i]) ?? throw new InvalidDataException("JPEG: a scan names an unknown component");
                            scan[i].Td = d[q + 2 + 2 * i] >> 4; scan[i].Ta = d[q + 2 + 2 * i] & 15;
                        }
                        int ss = d[q + 1 + 2 * ns], se = d[q + 2 + 2 * ns], ah = d[q + 3 + 2 * ns] >> 4, al = d[q + 3 + 2 * ns] & 15;
                        end = Scan(d, end, scan, progressive, ss, se, ah, al, restart, width, height, hmax, vmax, dc, ac);
                        break;
                }
                p = end;
            }
            if (comps == null) throw new InvalidDataException("JPEG: no frame header");
            foreach (var c in comps)
            {
                var t = quant[c.Tq] ?? throw new InvalidDataException("JPEG: a component names a quantization table the file has not");
                c.Plane = new byte[c.BlocksW * 8 * c.BlocksH * 8];
                var block = new float[64];
                for (int by = 0; by < c.BlocksH; by++)
                    for (int bx = 0; bx < c.BlocksW; bx++)
                    {
                        int o = (by * c.BlocksW + bx) * 64;
                        for (int i = 0; i < 64; i++) block[i] = c.Coef[o + i] * t[i];
                        Idct(block);
                        for (int y = 0; y < 8; y++)
                            for (int x = 0; x < 8; x++)
                                c.Plane[(by * 8 + y) * c.BlocksW * 8 + bx * 8 + x] = (byte)Math.Clamp((int)MathF.Round(block[y * 8 + x] + 128f), 0, 255);
                    }
            }
            var rgba = new byte[width * height * 4];
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    int o = (y * width + x) * 4;
                    float Y = Sample(comps[0], x, y, hmax, vmax);
                    if (comps.Length == 1) { rgba[o] = rgba[o + 1] = rgba[o + 2] = (byte)Y; }
                    else
                    {
                        // JFIF: Rec. 601 full range
                        float cb = Sample(comps[1], x, y, hmax, vmax) - 128f, cr = Sample(comps[2], x, y, hmax, vmax) - 128f;
                        rgba[o] = (byte)Math.Clamp((int)MathF.Round(Y + 1.402f * cr), 0, 255);
                        rgba[o + 1] = (byte)Math.Clamp((int)MathF.Round(Y - 0.344136f * cb - 0.714136f * cr), 0, 255);
                        rgba[o + 2] = (byte)Math.Clamp((int)MathF.Round(Y + 1.772f * cb), 0, 255);
                    }
                    rgba[o + 3] = 255;
                }
            return rgba;
        }

        static float Sample(Component c, int x, int y, int hmax, int vmax) => c.Plane[(y * c.V / vmax) * c.BlocksW * 8 + x * c.H / hmax];

        // T.81 A.3.3, the definition as it stands (separable, single precision).
        // cos(n*pi/16) from the nine values of the first quadrant (constants: a picture decoder needs no run-time cosine).
        static readonly double[] Quarter = { 1.0, 0.9807852804032304, 0.9238795325112867, 0.8314696123025452, 0.7071067811865476, 0.5555702330196023, 0.38268343236508984, 0.19509032201612833, 6.123233995736766e-17 };
        static double CosPi16(int n)
        {
            n %= 32; if (n > 16) n = 32 - n;
            return n <= 8 ? Quarter[n] : -Quarter[16 - n];
        }
        static readonly float[] Cos = MakeCos();
        static float[] MakeCos()
        {
            var t = new float[64];
            for (int x = 0; x < 8; x++)
                for (int u = 0; u < 8; u++)
                    t[x * 8 + u] = (float)((u == 0 ? Math.Sqrt(0.5) : 1.0) * 0.5 * CosPi16((2 * x + 1) * u));
            return t;
        }
        static void Idct(float[] b)
        {
            Span<float> tmp = stackalloc float[64];
            for (int v = 0; v < 8; v++)
                for (int x = 0; x < 8; x++)
                {
                    float s = 0;
                    for (int u = 0; u < 8; u++) s += Cos[x * 8 + u] * b[v * 8 + u];
                    tmp[v * 8 + x] = s;
                }
            for (int x = 0; x < 8; x++)
                for (int y = 0; y < 8; y++)
                {
                    float s = 0;
                    for (int v = 0; v < 8; v++) s += Cos[y * 8 + v] * tmp[v * 8 + x];
                    b[y * 8 + x] = s;
                }
        }

        sealed class Bits
        {
            readonly byte[] _d; public int Pos; int _acc, _n;
            public Bits(byte[] d, int pos) { _d = d; Pos = pos; }
            public int Bit()
            {
                if (_n == 0)
                {
                    int b = Pos < _d.Length ? _d[Pos] : 0;
                    if (b == 0xFF)
                    {
                        // a stuffed zero follows a data FF; a marker ends the scan's data (zeros from there on)
                        if (Pos + 1 < _d.Length && _d[Pos + 1] == 0) Pos += 2; else b = 0;
                    }
                    else Pos++;
                    _acc = b; _n = 8;
                }
                return (_acc >> --_n) & 1;
            }
            public int Read(int n) { int v = 0; while (n-- > 0) v = (v << 1) | Bit(); return v; }
            public int Extend(int s) { if (s == 0) return 0; int v = Read(s); return v < 1 << (s - 1) ? v - (1 << s) + 1 : v; }
            public int Decode(Huffman h)
            {
                if (h == null) throw new InvalidDataException("JPEG: a scan names a Huffman table the file has not");
                int code = 0;
                for (int l = 1; l <= 16; l++)
                {
                    code = (code << 1) | Bit();
                    if (h.MaxCode[l] >= 0 && code <= h.MaxCode[l] && code >= h.MinCode[l]) return h.Values[h.ValPtr[l] + code - h.MinCode[l]];
                }
                throw new InvalidDataException("JPEG: a Huffman code of no table entry");
            }
            // a restart marker: the rest of the byte is dropped, RSTn skipped
            public void Restart()
            {
                _n = 0;
                if (Pos + 1 < _d.Length && _d[Pos] == 0xFF && _d[Pos + 1] is >= 0xD0 and <= 0xD7) Pos += 2;
            }
        }

        // The scan's entropy-coded data from `pos`; returns where the next marker is.
        static int Scan(byte[] d, int pos, Component[] scan, bool progressive, int ss, int se, int ah, int al, int restart,
            int width, int height, int hmax, int vmax, Huffman[] dc, Huffman[] ac)
        {
            var bits = new Bits(d, pos);
            int eobrun = 0;
            foreach (var c in scan) c.Pred = 0;
            int todo = restart;
            void Block(Component c, int bx, int by)
            {
                var coef = c.Coef.AsSpan((by * c.BlocksW + bx) * 64, 64);
                if (!progressive)
                {
                    c.Pred += bits.Extend(bits.Decode(dc[c.Td]));
                    coef[0] = (short)c.Pred;
                    for (int k = 1; k < 64;)
                    {
                        int rs = bits.Decode(ac[c.Ta]), r = rs >> 4, s = rs & 15;
                        if (s == 0) { if (r != 15) break; k += 16; continue; }
                        k += r;
                        if (k > 63) throw new InvalidDataException("JPEG: a coefficient run past the block");
                        coef[ZigZag[k++]] = (short)bits.Extend(s);
                    }
                }
                else if (ss == 0)
                {
                    if (ah == 0) { c.Pred += bits.Extend(bits.Decode(dc[c.Td])); coef[0] = (short)(c.Pred << al); }
                    else if (bits.Bit() != 0) coef[0] = (short)(coef[0] | (1 << al));
                }
                else if (ah == 0)
                {
                    // T.81 G.1.2.2: the first pass of an AC band
                    if (eobrun > 0) { eobrun--; return; }
                    for (int k = ss; k <= se;)
                    {
                        int rs = bits.Decode(ac[c.Ta]), r = rs >> 4, s = rs & 15;
                        if (s == 0)
                        {
                            if (r < 15) { eobrun = (1 << r) - 1; if (r > 0) eobrun += bits.Read(r); break; }
                            k += 16;
                        }
                        else
                        {
                            k += r;
                            if (k > 63) throw new InvalidDataException("JPEG: a coefficient run past the block");
                            coef[ZigZag[k++]] = (short)(bits.Extend(s) << al);
                        }
                    }
                }
                else
                {
                    // T.81 G.1.2.3: a refinement pass of an AC band
                    int p1 = 1 << al, m1 = -1 << al, k = ss;
                    void Refine(ref short v) { if (bits.Bit() != 0 && (v & p1) == 0) v += (short)(v >= 0 ? p1 : m1); }
                    if (eobrun == 0)
                        for (; k <= se; k++)
                        {
                            int rs = bits.Decode(ac[c.Ta]), r = rs >> 4, s = rs & 15;
                            if (s != 0) s = bits.Bit() != 0 ? p1 : m1;
                            else if (r != 15) { eobrun = 1 << r; if (r > 0) eobrun += bits.Read(r); break; }
                            for (; k <= se; k++)
                            {
                                ref short v = ref coef[ZigZag[k]];
                                if (v != 0) Refine(ref v);
                                else if (--r < 0) break;
                            }
                            if (s != 0 && k <= se) coef[ZigZag[k]] = (short)s;
                        }
                    if (eobrun > 0)
                    {
                        for (; k <= se; k++) { ref short v = ref coef[ZigZag[k]]; if (v != 0) Refine(ref v); }
                        eobrun--;
                    }
                }
            }
            void Unit()
            {
                if (restart > 0 && --todo == 0)
                {
                    todo = restart; eobrun = 0;
                    foreach (var c in scan) c.Pred = 0;
                    bits.Restart();
                }
            }
            if (scan.Length == 1)
            {
                // a scan of one component: its own blocks, row by row (T.81 A.2.2), not the padding of the interleaved MCUs
                var c = scan[0];
                int w = ((width * c.H + hmax - 1) / hmax + 7) / 8, h = ((height * c.V + vmax - 1) / vmax + 7) / 8;
                for (int by = 0; by < h; by++)
                    for (int bx = 0; bx < w; bx++) { Block(c, bx, by); Unit(); }
            }
            else
            {
                int mw = (width + 8 * hmax - 1) / (8 * hmax), mh = (height + 8 * vmax - 1) / (8 * vmax);
                for (int my = 0; my < mh; my++)
                    for (int mx = 0; mx < mw; mx++)
                    {
                        foreach (var c in scan)
                            for (int v = 0; v < c.V; v++)
                                for (int u = 0; u < c.H; u++) Block(c, mx * c.H + u, my * c.V + v);
                        Unit();
                    }
            }
            // the next marker: the first FF followed by neither a stuffed zero nor a restart marker
            int e = bits.Pos;
            while (e + 1 < d.Length && !(d[e] == 0xFF && d[e + 1] != 0 && d[e + 1] is not (>= 0xD0 and <= 0xD7))) e++;
            return e;
        }
    }
}

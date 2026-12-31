// TEXTURE OVERRIDES (NOT ORIGINAL, D-94): there is no judge of the original; the expectations are the DDS file layout and
// the Kentie d3d10drv naming (texconverter.cpp loadOverride), written as literals. Exit 0: all green; 1: a FAIL.
using System.Diagnostics;
using HP1.UEScript;
using HPEngine;
using HPEngine.Packaging;

static class Program
{
    static int _pass, _fail;
    static void Eq<T>(string name, T got, T want)
    {
        if (EqualityComparer<T>.Default.Equals(got, want)) _pass++;
        else { _fail++; Console.WriteLine($"FAIL {name}: got {got}, expected {want}"); }
    }

    static int Main()
    {
        string here = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(here, "make_dds.py"))) here = Path.GetDirectoryName(here.TrimEnd(Path.DirectorySeparatorChar));
        string tmp = Directory.CreateTempSubdirectory("dds-tests").FullName;
        try
        {
            Dxt();
            Reader(here, tmp);
            Names();
            Mods(Path.Combine(tmp, "game"));
            ClassCheck();
        }
        finally { Directory.Delete(tmp, true); }
        Console.WriteLine($"TextureOverrideTests: {_pass} passed, {_fail} failed");
        return _fail == 0 ? 0 : 1;
    }

    // Core's DXT decoder (the upload to a GPU without BC, DECISIONS 2026-12-30). Expectations: what Metal's own BC decode
    // returned for these blocks (Apple M3 Max, 4x4, blitted 1:1 into B8G8R8A8), not the decoder's output.
    static void Dxt()
    {
        foreach (var (fmt, blocks, bgra) in new[]
        {
            ("DXT1", "1FF8E407E41B4EB1", "FF00FFFF21FF00FFB654ABFF6AAB54FF6AAB54FFB654ABFF21FF00FFFF00FFFFB654ABFF6AAB54FFFF00FFFF21FF00FF21FF00FFFF00FFFF6AAB54FFB654ABFF"),
            ("DXT1", "2109DEB6E41B4EB1", "082408FFF7DBB5FF80805FFF000000000000000080805FFFF7DBB5FF082408FF80805FFF00000000082408FFF7DBB5FFF7DBB5FF082408FF0000000080805FFF"),
            ("DXT3", "1032547698BADCFE2109DEB6E41B4EB1", "08240800F7DBB51156604122A99F7C33A99F7C4456604155F7DBB5660824087756604188A99F7C99082408AAF7DBB5BBF7DBB5CC082408DDA99F7CEE566041FF"),
            ("DXT5", "D31188C6FA7739051FF8E407E41B4EB1", "FF00FFD321FF0011B654ABB86AAB549C6AAB5481B654AB6321FF0048FF00FF2CB654AB2C6AAB5448FF00FF6321FF008121FF009CFF00FFB86AAB5411B654ABD3"),
            ("DXT5", "0DFA88C6FA7739052109DEB6E41B4EB1", "0824080DF7DBB5FA5660413DA99F7C6DA99F7C9A566041CAF7DBB500082408FF566041FFA99F7C00082408CAF7DBB59AF7DBB56D0824083DA99F7CFA5660410D"),
        })
        {
            int d3d = fmt == "DXT1" ? HP1.Core.UE2TextureData.D3DFMT_DXT1 : fmt == "DXT3" ? HP1.Core.UE2TextureData.D3DFMT_DXT3 : HP1.Core.UE2TextureData.D3DFMT_DXT5;
            var o = new byte[64];
            Eq($"{fmt} {blocks} decoded", HP1.Core.UE2TextureData.DecodeDxt(d3d, 4, 4, Convert.FromHexString(blocks), o), true);
            Eq($"{fmt} {blocks} texels (B G R A)", Convert.ToHexString(o), bgra);
        }
        // a 2x2 mip takes its block's top-left texels; data shorter than the blocks is refused
        var small = new byte[16];
        HP1.Core.UE2TextureData.DecodeDxt(HP1.Core.UE2TextureData.D3DFMT_DXT1, 2, 2, Convert.FromHexString("1FF8E407E41B4EB1"), small);
        Eq("DXT1 2x2", Convert.ToHexString(small), "FF00FFFF21FF00FF6AAB54FFB654ABFF");
        Eq("short data", HP1.Core.UE2TextureData.DecodeDxt(HP1.Core.UE2TextureData.D3DFMT_DXT5, 8, 8, new byte[16], new byte[256]), false);
    }

    static void Make(string script, string outDir, params string[] specs)
    {
        var p = new ProcessStartInfo(OperatingSystem.IsWindows() ? "python" : "python3") { ArgumentList = { "-I", Path.Combine(script, "make_dds.py"), outDir } };
        foreach (string s in specs) p.ArgumentList.Add(s);
        p.ArgumentList.Add("--side"); p.ArgumentList.Add("16");
        using var run = Process.Start(p);
        run.WaitForExit();
        if (run.ExitCode != 0) throw new InvalidOperationException("make_dds.py failed");
    }

    static void Reader(string here, string tmp)
    {
        string[] kinds = { "dxt1", "dxt3", "dxt5", "dxt5mask", "bgra", "rgba", "bc7", "truncated", "ati2" };
        Make(here, tmp, kinds.Select(k => k + ":" + k).ToArray());
        byte[] File_(string k) => File.ReadAllBytes(Path.Combine(tmp, k + ".dds"));
        // 16x16 with a full chain: 16, 8, 4, 2, 1. BC1 8 bytes a block, BC2/3/7 16; 32-bit 4 a texel.
        foreach (var (kind, format, sizes) in new[] {
            ("dxt1", DdsFormat.Bc1, "128,32,8,8,8"), ("dxt3", DdsFormat.Bc2, "256,64,16,16,16"), ("dxt5", DdsFormat.Bc3, "256,64,16,16,16"),
            ("dxt5mask", DdsFormat.Bc3, "256,64,16,16,16"), ("bgra", DdsFormat.Bgra8, "1024,256,64,16,4"), ("rgba", DdsFormat.Rgba8, "1024,256,64,16,4"),
            ("bc7", DdsFormat.Bc7, "256,64,16,16,16") })
        {
            DdsImage img = DdsImage.Read(File_(kind), out string why);
            Eq(kind + " read", why, null);
            if (img is null) continue;
            Eq(kind + " format", img.Format, format);
            Eq(kind + " size", (img.Width, img.Height), (16, 16));
            Eq(kind + " mips", string.Join(",", img.Mips.Select(m => m.Length)), sizes);
            // the mips are the file's own bytes, in order, to its end
            Eq(kind + " bytes", img.Mips.SelectMany(m => m).SequenceEqual(File_(kind).Skip(kind == "bc7" ? 148 : 128)), true);
        }
        string Why(byte[] f) { Eq("refused gives no image", DdsImage.Read(f, out string why) is null, true); return why; }
        Eq("truncated", Why(File_("truncated")), "truncated: mip 0 of 5 needs 256 bytes, the file has 192");
        Eq("unsupported FourCC", Why(File_("ati2")), "format ATI2 is not supported");
        Eq("not a dds", Why(new byte[200]), "not a .dds file (no DDS header)");
        Eq("short header", Why(File_("dxt1")[..100]), "not a .dds file (no DDS header)");
        Eq("cut DX10 header", Why(File_("bc7")[..140]), "truncated: the DX10 header is cut off");
        byte[] Patch(string kind, int at, uint value) { var f = File_(kind); BitConverter.GetBytes(value).CopyTo(f, at); return f; }
        Eq("DXGI format not read", Why(Patch("bc7", 128, 83)), "DXGI format 83 is not supported");   // BC5
        Eq("BC7 _SRGB taken as UNORM", DdsImage.Read(Patch("bc7", 128, 99), out _)?.Format, DdsFormat.Bc7);
        Eq("cube map", Why(Patch("dxt1", 112, 0x200)), "a cube or volume texture is not supported");
        Eq("zero width", Why(Patch("dxt1", 16, 0)), "size 0x16 is not usable");
        Eq("too many mips", Why(Patch("dxt1", 28, 9)), "9 mip levels for 16x16");
        Eq("32-bit without alpha", Why(Patch("bgra", 104, 0)), "uncompressed 32-bit layout is not supported (only 32-bit BGRA or RGBA with alpha)");
        Eq("full chain of 16x16", DdsImage.FullLevels(16, 16), 5);
        Eq("full chain of 512x128", DdsImage.FullLevels(512, 128), 10);
        Eq("full chain of 1x1", DdsImage.FullLevels(1, 1), 1);
        Eq("the journal line names the file", TextureOverrides.Skipped("a/b.dds", "why"), "[TextureOverrides] skipped a/b.dds: why (the original texture is drawn)");
    }

    static void Names()
    {
        Eq("group", TextureOverrides.PathOf("Textures/HP_T/Stone/Wall.dds"), "HP_T.Stone.Wall");
        Eq("no group", TextureOverrides.PathOf("Textures/Tut1/Wall.dds"), "Tut1.Wall");
        Eq("two groups", TextureOverrides.PathOf("Textures/HPBase/FXPackage/General/AngryKeys_A00.dds"), "HPBase.FXPackage.General.AngryKeys_A00");
        Eq("space in a package", TextureOverrides.PathOf("Textures/Harry Potter/pillar/wdceil02.dds"), "Harry Potter.pillar.wdceil02");
        Eq("backslashes and case of Textures/.dds", TextureOverrides.PathOf("textures\\HP_T\\Wall.DDS"), "HP_T.Wall");
        Eq("extra map", TextureOverrides.PathOf("Textures/HP_T/Wall.bump.dds"), null);
        Eq("no package folder", TextureOverrides.PathOf("Textures/Wall.dds"), null);
        Eq("not under Textures", TextureOverrides.PathOf("System/HP_T/Wall.dds"), null);

        var index = TextureOverrides.Index(new[] { ("Textures/hp_t/STONE/wall.dds", "first"), ("Textures/HP_T/Stone/Wall.dds", "second"), ("Textures/HP_T/Stone/Wall.height.dds", "x") });
        Eq("one object", index.Count, 1);
        Eq("extra counted", index.Extra, 1);
        Eq("found without regard to case", index.TryGet("Hp_T.stone.WALL", out string file), true);
        Eq("the later file wins", file, "second");
        Eq("no files, no index", TextureOverrides.Index(Array.Empty<(string, string)>()), null);
    }

    static void Mods(string game)
    {
        string data = Path.Combine(game, "HPEngineData");
        void Put(string rel) { string f = Path.Combine(game, rel); Directory.CreateDirectory(Path.GetDirectoryName(f)); File.WriteAllBytes(f, new byte[1]); }
        Put("System/Engine.u");
        Put("Textures/Loose/Unpacked.dds");   // unpacked into the install: not read
        Put("Mods/A/Textures/P/Shared.dds");
        Put("Mods/A/Textures/P/OnlyA.dds");
        Put("Mods/B/textures/p/shared.DDS");
        Put("Mods/B/System/readme.txt");
        Directory.CreateDirectory(data);
        List<(string Rel, string Source)> Listed(string ini)
        {
            File.WriteAllText(Path.Combine(data, "Mods.ini"), ini);
            return ModOverlay.Prepare(game, data).Textures?.ToList() ?? new();
        }
        Eq("no mod enabled: nothing", Listed("").Count, 0);
        var files = Listed("[Mods]\nEnabled=A\nEnabled=B\n");
        Eq("only the mods' .dds under Textures", files.Count, 3);
        var index = TextureOverrides.Index(files);
        Eq("the loose file of the install is not there", index.TryGet("Loose.Unpacked", out _), false);
        index.TryGet("P.Shared", out string shared);
        Eq("the later mod wins", shared?.Contains(Path.Combine("Mods", "B")), true);
        Eq("the file is the mod's own, not the working copy", shared?.Contains("modroot"), false);
    }

    static void ClassCheck()
    {
        string root = Environment.GetEnvironmentVariable("HP1_US");
        if (root is null || !Directory.Exists(Path.Combine(root, "Textures"))) { Console.WriteLine("  class check NOT RUN (no game: set HP1_US)"); return; }
        var src = new UETextureSource(root);
        string plain = "HP_Basic.Floor.Hogfloor_B";
        string fire = src.Paths().First(p => p.StartsWith("FireEng.", StringComparison.OrdinalIgnoreCase) && src.Get(p)?.State == "PROCEDURAL_NO_PIXELS");
        static string Rel(string path) => "Textures/" + path.Replace('.', '/') + ".dds";
        var index = TextureOverrides.Index(new[] { (Rel(plain.ToLowerInvariant()), "a"), (Rel(fire), "b") });
        Eq("class Texture is overridden", index.IsTexture(src, plain), true);
        Eq($"a fire texture is not ({fire})", index.IsTexture(src, fire), false);
        Console.WriteLine($"  class check ran on {plain} and {fire}");
    }
}

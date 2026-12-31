// A mod's mod.ini: how it is read (HPEngine.Lua/ModManifest.cs) and what the host does with it (LuaHost.cs).
using System.Text;
using HPEngine.Lua;

static partial class Program
{
    /// <summary>A mod folder with a non-English name and this mod.ini. Null: without one.</summary>
    static string Folder(string ini, Encoding encoding = null)
    {
        string dir = Path.Combine(_mod, Guid.NewGuid().ToString("N"), "Mód één");
        Directory.CreateDirectory(dir);
        if (ini != null) File.WriteAllText(Path.Combine(dir, "Mod.ini"), ini, encoding ?? new UTF8Encoding(false));
        return dir;
    }

    static string Show(ModManifest m) => string.Join("|", m.Name, m.Version, m.Author, m.Description, string.Join(",", m.Games), m.ApiVersion,
        string.Join(",", m.Requires), m.StopOnError, string.Join(",", m.Hosts));

    static void Manifests()
    {
        const string none = "Mód één||||HP2|1||False|";
        void Reads(string name, string ini, string expected, Encoding encoding = null)
        {
            string got;
            try { got = Show(ModManifest.Read(Folder(ini, encoding))); }
            catch (ManifestException e) { got = e.Message; }
            Check("mod.ini: " + name, got == expected, $"expected {expected}, got {got}");
        }
        Reads("missing", null, none);
        Reads("empty", "", none);
        Reads("all fields, byte order mark, any case", "\r\n; a comment\r\n[mod]\r\nNAME = Más judías; más\r\nVersion=1.2\r\nAuthor=Łucja\r\nDescription=a=b\r\ngame=hp1, HP2\r\nApiVersion=1\r\n"
            + "Requires=One, Zwei drei\r\nOnError=Stop\r\nColour=red\r\n[Network]\r\nHost=Example.com\r\nHost = localhost:8080\r\nHost=[::1]:80\r\nName=x\r\n",
            "Más judías; más|1.2|Łucja|a=b|HP1,HP2|1|One,Zwei drei|True|example.com,localhost:8080,[::1]:80", new UTF8Encoding(true));
        Reads("empty texts", "[Mod]\nName=\nRequires=\n", none);
        Reads("other sections", "Name=a\n[Other]\nName=b\nOnError=x\n", none);
        Reads("control characters and length", $"[Mod]\nName=a\u0007\u001b\u2028\u202e\u200bb\nVersion={new string('v', 300)}\n", $"ab|{new string('v', 200)}|||HP2|1||False|");
        Reads("ApiVersion", "[Mod]\n\nApiVersion=abc", "mod.ini, line 3: ApiVersion must be a whole number from 1, not 'abc'");
        Reads("Game", "[Mod]\nGame=HP2, HP4", "mod.ini, line 2: Game must be HP1, HP2 or HP3, not 'HP4'");
        Reads("no Game", "[Mod]\nGame=", "mod.ini, line 2: Game must be HP1, HP2 or HP3, not ''");
        Reads("OnError", "[Mod]\nOnError=ignore", "mod.ini, line 2: OnError must be continue or stop, not 'ignore'");
        // "me" + "@...": the public export refuses text that looks like an e-mail address
        foreach (string host in new[] { "*.example.com", "https://a.com", "a.com/x", "a.com:0", "a.com:99999", "a.com:", "a b", "::1", "[a.com]", "me" + "@a.com", "" })
            Reads("Host " + host, "[Network]\nHost=" + host, $"mod.ini, line 2: Host must be a name or name:port, not '{host}'");
        Reads("too large", new string(';', 64 * 1024 + 1), "mod.ini cannot be read: 'Mod.ini' is larger than 64 KB");
        Reads("a game twice", "[Mod]\nGame=HP1, hp1", "Mód één||||HP1|1||False|");
        Reads("for a later version, with values of it", "[Mod]\nName=x\nOnError=ask\nGame=HP9\nApiVersion=2\n[Network]\nHost=*", "x||||HP2|2||False|");

        string dir = Folder(null), outside = Path.Combine(Folder(null), "outside.ini");
        File.WriteAllText(outside, "[Mod]\nName=secret");
        try { File.CreateSymbolicLink(Path.Combine(dir, "mod.ini"), outside); }
        catch (IOException) { Console.WriteLine("no file links here: the check of a linked mod.ini did not run"); return; }
        string answer;
        try { answer = ModManifest.Read(dir).Name; }
        catch (ManifestException e) { answer = e.Message; }
        Check("mod.ini: a link", answer == "mod.ini cannot be read: 'mod.ini' goes through a link", answer);
    }

    const string Says = "hp.message('on') hp.on('tick', function() hp.message('tick') end)";

    static void HostRequires()
    {
        // The list of the player: Textures, A, B, C, Late. Off is in the folder but not switched on. Textures and Late have no Lua.
        var folders = new ModFolders(new[] { "Textures", "A", "B", "C", "Late" }, name => name.ToLowerInvariant() is "textures" or "a" or "b" or "c" or "late" or "off");
        Rig Needing(params string[] needs) => new(folders, rig =>
        {
            for (int i = 0; i < needs.Length; i++)
                if (needs[i] != null) rig.Ini(((char)('A' + i)).ToString(), needs[i].StartsWith('[') ? needs[i] : "[Mod]\nRequires=" + needs[i]);
        }, needs.Select(_ => Says).ToArray());

        foreach (var (needs, reason) in new[]
        {
            ("Nobody", "it needs the mod Nobody, which is not installed"), ("off", "it needs the mod off, which is switched off"),
            ("C", "it needs the mod C, which must come before it in the list"), ("Late", "it needs the mod Late, which must come before it in the list"),
            ("b", "it needs itself (Requires in mod.ini)"),
        })
            Said("requires " + needs, Needing(null, needs, null), $"on|Lua mod B not started: {reason}|on");
        Said("requires met, any case, also by a mod without Lua", Needing(null, "a, TEXTURES"), "on|on");

        var rig = Needing("[Mod]\nGame=HP1", "A", "B");
        Said("a skipped mod takes those that need it along", rig, "Lua mod A not started: it is made for HP1, not for HP2|"
            + "Lua mod B not started: it needs the mod A, which was not started|Lua mod C not started: it needs the mod B, which was not started");
        rig.Ini("A", "[Mod]\nName=Fixed");
        rig.Host.Reload("A");
        rig.Tick(0.1f);
        Said("and brings them back", rig, "on|on|on|tick|tick|tick");
        rig.Ini("A", "[Mod]\nApiVersion=9");
        rig.Host.Reload("A");
        rig.Tick(0.1f);
        rig.Said();
        rig.Tick(0.1f);
        Said("all stop again", rig, "");

        rig = Needing(null, "A");
        rig.Edit("A", "error('late')");
        rig.Host.Reload("A");
        rig.Said();
        rig.Tick(0.1f);
        Said("a needed mod that fails later", rig, "Lua mod A stopped: main.lua:1: late|tick");
    }
}

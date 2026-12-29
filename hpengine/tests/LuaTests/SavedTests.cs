// hp.saved (HPEngine.Lua/SavedData.cs, SavedFile.cs): what comes back after saving and loading, whose data it is, and what happens when it goes wrong.
using HPEngine.Lua;

static partial class Program
{
    /// <summary>A mod that runs what Rig.Do gives it, after its first line.</summary>
    static string Obey(string mod = "A", string first = "") => $"{first} hp.on('key', function(file) if file:sub(1, 1) == '{mod}' then require(file) end end)";

    static void SavedValues()
    {
        // Each: code that sets hp.saved.v, and an expression that is true when it came back the same.
        foreach (var (name, set, same) in new[]
        {
            ("numbers", "v = {0, -1.5, 0.1, 2^53 + 2, 2^63, 1e300, 5e-324}", "#v == 7 and v[1] == 0 and v[2] == -1.5 and v[3] == 0.1 and v[4] == 2^53 + 2 and v[5] == 2^63 and v[6] == 1e300 and v[7] == 5e-324"),
            ("numbers JSON does not have", "v = {-0.0, 1/0, -1/0, 0/0}", "1 / v[1] == -1/0 and v[2] == 1/0 and v[3] == -1/0 and v[4] ~= v[4]"),
            ("text", "v = {'', 'é ü 日本', 'a\\0b\\n\"\\\\', '\\255\\254\\128'}", "v[1] == '' and v[2] == 'é ü 日本' and v[3] == 'a\\0b\\n\"\\\\' and v[4] == '\\255\\254\\128'"),
            ("true and false", "v = {true, false}", "v[1] == true and v[2] == false"),
            ("nested tables", "v = {a = {b = {{c = 'deep'}}}, empty = {}}", "v.a.b[1].c == 'deep' and type(v.empty) == 'table' and next(v.empty) == nil"),
            ("numbers and text as keys", "v = {'one', [2.5] = 'x', [-1] = 'y', [2^53] = 'z', [1/0] = 'inf', [true] = 't', ['1'] = 'text', ['$1'] = 'dollar', [''] = 'empty'}",
                "v[1] == 'one' and v[2.5] == 'x' and v[-1] == 'y' and v[2^53] == 'z' and v[1/0] == 'inf' and v[true] == 't' and v['1'] == 'text' and v['$1'] == 'dollar' and v[''] == 'empty'"),
            ("text that looks like a marked number", "v = {['$number'] = 'NaN'}", "v['$number'] == 'NaN'"),
            ("holes", "v = {1, nil, 3, nil, nil, 6}", "v[1] == 1 and v[2] == nil and v[3] == 3 and v[6] == 6"),
            ("a list made backwards", "v = {} for i = 20, 1, -1 do v[i] = i end", "#v == 20 and v[1] == 1 and v[20] == 20"),
            ("one table twice", "v = {} local t = {1} v.a = t v.b = t", "v.a[1] == 1 and v.b[1] == 1"),
        })
        {
            var rig = new Rig(Obey());
            rig.Do("A", $"local v {set} hp.saved.v = v");
            string json = rig.Host.ExportSaved();
            var loaded = new Rig(Obey());
            loaded.Host.ImportSaved(json);
            loaded.Do("A", $"local v = hp.saved.v hp.message(tostring({same}))");
            Said("saved: " + name, loaded, "true");
        }

        var plain = new Rig("hp.saved.gold = 7 hp.saved.seen = {'Dobby', 'Fluffy'}");
        string text = plain.Host.ExportSaved();
        Check("saved: a file for people", text == "{\n  \"A\": {\n    \"gold\": 7,\n    \"seen\": [\n      \"Dobby\",\n      \"Fluffy\"\n    ]\n  }\n}\n", text);
    }

    static void SavedRefusals()
    {
        using var clock = new StoppedClock();   // numbers that share a bucket are slow for the script too
        foreach (var (name, code, message) in new[]
        {
            ("a function", "hp.saved.f = print", "hp.saved.f cannot be saved"),
            ("an actor", "hp.saved.list = {{who = hp.player()}}", "hp.saved.list[1].who cannot be saved"),
            ("a table as key", "hp.saved.t = {[{}] = 1}", "hp.saved.t cannot be saved"),
            ("a table that contains itself", "hp.saved.t = {} hp.saved.t.again = hp.saved.t", "hp.saved.t.again cannot be saved"),
            ("half a character", "hp.saved.s = ('😀'):sub(1, 1)", "hp.saved.s cannot be saved"),
            ("too deep", "local t = hp.saved for i = 1, 32 do t.x = {} t = t.x end", "cannot be saved (more than 32 tables inside each other)"),
            ("too long", "hp.saved.s = ('x'):rep(2^20)", "hp.saved cannot be saved (more than 1 MB)"),
            ("numbers that share a bucket", "hp.saved.ids = {} for i = 1, 12000 do hp.saved.ids[2e10 + i] = true end", "hp.saved.ids cannot be saved"),
            // 2^31 tables if written out.
            ("tables used twice at every level", "local t = {} for i = 1, 30 do t = {t, t} end hp.saved.t = t", "hp.saved cannot be saved (more than 1 MB)"),
        })
        {
            var rig = new Rig(Obey(), Obey("B"));
            rig.Host.LevelStart(false);
            rig.Do("A", "hp.saved.n = 1");
            rig.Host.ExportSaved();
            rig.Do("A", "hp.saved.n = 2");
            rig.Do("A", code);
            rig.Do("B", "hp.saved.n = 3");
            string json = rig.Host.ExportSaved(), said = rig.Said(), error = rig.Host.Mods[0].Error;
            Check("not saved: " + name, error?.Contains(message) == true && said.Contains(message) && rig.State("A") == LuaModState.Running, $"error {error}, shown {said}");
            rig.Host.ImportSaved(json);
            rig.Do("A", "hp.message('A ' .. hp.saved.n)");
            rig.Do("B", "hp.message('B ' .. hp.saved.n)");
            Said("not saved, the others are: " + name, rig, "A 1|B 3");
        }

        var quiet = new Rig(Obey());
        quiet.Do("A", "hp.saved = setmetatable({n = 1}, {__index = error, __pairs = error, __len = error})");
        Check("no script runs while saving", quiet.Host.ExportSaved().Contains("\"n\": 1") && quiet.Host.Mods[0].Error == null, quiet.Host.Mods[0].Error);

        quiet.Do("A", "hp.saved = {} local t = hp.saved for i = 1, 1e6 do t[i] = i end");
        var time = System.Diagnostics.Stopwatch.StartNew();
        quiet.Host.ExportSaved();
        Check("a big table is refused quickly", time.ElapsedMilliseconds < 500 && quiet.Host.Mods[0].Error.Contains("1 MB"), $"{time.ElapsedMilliseconds} ms, {quiet.Host.Mods[0].Error}");
    }

    static void SavedDamage()
    {
        string deep = string.Concat(Enumerable.Repeat("[", 70)) + string.Concat(Enumerable.Repeat("]", 70));
        foreach (var (name, json, whole) in new[]
        {
            ("no JSON", "{\"A\": {", true), ("empty", "", true), ("no table of mods", "[1]", true), ("data that is no table", "{\"A\": 5}", false), ("null", "{\"A\": {\"n\": null}}", false),
            ("too deep", "{\"A\": {\"n\": " + deep + "}}", true), ("too deep for the stack", "{\"A\": " + new string('[', 1 << 20), true), ("a wrong key", "{\"A\": {\"$x\": 1}}", false), ("a number that is none", "{\"A\": {\"n\": {\"$number\": null}}}", false),
            ("half a character", "{\"A\": {\"n\": \"\\ud83d\"}}", false), ("more than a mod can write", "{\"A\": {\"n\": \"" + new string('x', 1 << 20) + "\"}}", false),
        })
        {
            var rig = new Rig(Obey("A", "hp.saved.n = 1"));
            rig.Do("A", "hp.saved.n = 'of the game before'");
            rig.Host.ImportSaved(json);
            rig.Do("A", "hp.message(tostring(hp.saved.n))");
            Said("damaged: " + name, rig, $"The data of {(whole ? "the Lua mods in this save is damaged" : "these Lua mods in this save is damaged: A")}. They start without it.|nil");
        }

        // Something wrong inside the data of one mod.
        var two = new Rig(Obey(), Obey("B"));
        string partly = Path.Combine(_mod, "partly.hp1sav");
        File.WriteAllText(partly + ".lua.json", "{\"A\": {\"$x\": 1}, \"B\": {\"n\": 3}}");
        two.Host.SaveLoaded(partly);
        two.Do("A", "hp.message(tostring(hp.saved.n))");
        two.Do("B", "hp.message(hp.saved.n)");
        Said("one mod's data is damaged", two, "The data of these Lua mods in this save is damaged: A. They start without it.|nil|3");
        Check("the log says whose data it is", two.Log.Any(line => line.EndsWith("They start without it. A: The input string 'x' was not in a correct format.")), string.Join("\n", two.Log));
        two.Host.SaveWritten(partly);
        Check("one mod's data is damaged: the file is set aside", File.ReadAllText(partly + ".lua.json.bad").Contains("$x") && !File.ReadAllText(partly + ".lua.json").Contains("$x"));

        // Keys that each make a table of the library reserve room for thousands of values: gigabytes for all of these.
        string keys = string.Join(",", Enumerable.Range(1, 60_000).Select(i => $"\"${i * 4000}\":1"));
        var hostile = new Rig(Obey());
        long before = GC.GetAllocatedBytesForCurrentThread();
        hostile.Host.ImportSaved("{\"A\": {" + keys + "}}");
        long mb = (GC.GetAllocatedBytesForCurrentThread() - before) >> 20;
        hostile.Do("A", "hp.message(hp.saved[4000 * 60000])");
        Check("a hostile file uses little memory", hostile.Said() == "1" && mb < 100, mb + " MB");

        // Different numbers with the same hash code, in the data of a mod that is not there: each is compared with all before it.
        keys = string.Join(",", Enumerable.Range(1, 40_000).Select(i => 0x40000000L + i)
            .Select(high => $"\"${BitConverter.Int64BitsToDouble(high << 32 | high).ToString("R", System.Globalization.CultureInfo.InvariantCulture)}\":1"));
        string save = Path.Combine(_mod, "hostile.hp1sav");
        File.WriteAllText(save + ".lua.json", "{\"Off\": {" + keys + "}}");
        var time = System.Diagnostics.Stopwatch.StartNew();
        hostile.Host.SaveLoaded(save);
        hostile.Host.SaveWritten(save);
        hostile.Host.SaveWritten(save);
        Check("a hostile file does not stop the game", time.ElapsedMilliseconds < 1000 && hostile.Said().Contains("damaged"), time.ElapsedMilliseconds + " ms");
    }

    static void SavedFiles()
    {
        string folder = Path.Combine(_mod, "saves é"), save = Path.Combine(folder, "save0.hp1sav"), file = save + ".lua.json";
        Directory.CreateDirectory(folder);
        string Files() => string.Join(" ", Directory.EnumerateFileSystemEntries(folder).Select(Path.GetFileName).Order());
        var rig = new Rig(Obey());
        void Now(string name, string n, string files)
        {
            rig.Host.SaveLoaded(save);
            rig.Do("A", "hp.message(tostring(hp.saved.n))");
            Said(name, rig, n);
            Check(name + ": files", Files() == files, Files());
        }

        Now("no file", "nil", "");
        rig.Do("A", "hp.saved.n = 1");
        rig.Host.SaveWritten(save);
        rig.Do("A", "hp.saved.n = 2");
        Now("saved and loaded", "1", "save0.hp1sav.lua.json");

        File.SetAttributes(file, FileAttributes.ReadOnly);
        rig.Do("A", "hp.saved.n = 3");
        rig.Host.SaveWritten(save);
        Now("over a read-only file", "3", "save0.hp1sav.lua.json");

        File.WriteAllBytes(file, new byte[] { (byte)'{', 0xff, (byte)'}' });
        Now("a damaged file stays", "The data of the Lua mods in this save is damaged. They start without it.|nil", "save0.hp1sav.lua.json");
        rig.Do("A", "hp.saved.n = 4");
        rig.Host.SaveWritten(save);
        rig.Host.SaveWritten(save);
        Now("a damaged file is set aside once", "4", "save0.hp1sav.lua.json save0.hp1sav.lua.json.bad");
        Check("the damaged file itself", File.ReadAllBytes(file + ".bad").Length == 3);

        using (var big = File.Create(file)) big.SetLength((16 << 20) + 1);
        Now("a file over 16 MB", "The data of the Lua mods in this save is damaged. They start without it.|nil", "save0.hp1sav.lua.json save0.hp1sav.lua.json.bad");

        // Writing fails: the data of the older save must not turn up in the new one.
        File.WriteAllText(file, "{\"A\": {\"n\": 5}}");
        Directory.CreateDirectory(file + ".tmp");
        rig.Do("A", "hp.saved.n = 6");
        rig.Host.SaveWritten(save);
        string said = rig.Said();
        Check("a save that fails says so", said.StartsWith("The data of the Lua mods could not be saved") && !said.Contains('|'), said);
        Now("a save that fails leaves no old data", "nil", "save0.hp1sav.lua.json.bad save0.hp1sav.lua.json.tmp");
        Directory.Delete(file + ".tmp");

        File.WriteAllText(file, "{\"A\": {\"n\": 5}}");
        rig.Host.SaveWritten(save);
        Check("nothing to save: no file", Files() == "save0.hp1sav.lua.json.bad", Files());
    }
}

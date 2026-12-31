// docs/lua.md and HPEngine.Lua/hp.d.lua name the same commands as the code, with the same parameters.
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using HPEngine.Lua;

static partial class Program
{
    static void Docs()
    {
        string root = Path.GetFullPath("../../../..", SourceFile());
        string docs = Path.Combine(root, "docs/lua.md");
        if (!File.Exists(docs)) docs = Path.Combine(root, "public/docs/lua.md");   // the private tree keeps the public documents there
        string guide = File.ReadAllText(docs), definitions = File.ReadAllText(Path.Combine(root, "HPEngine.Lua/hp.d.lua"));

        // What scripts can reach, asked of a mod.
        using var plain = New();
        using var sandbox = New();
        var mod = new LuaMod(new LuaModSource("A", _mod), new ActorListeners()) { Sandbox = sandbox };
        HpLibrary.Install(new Rig("").Host, mod);
        string[] Names(LuaSandbox of, string code) => of.RunString("local names = {} " + code + " return table.concat(names, ' ')", "test")[0].ToString().Split(' ');
        const string globals = "for name in pairs(_G) do names[#names + 1] = name end";
        var standard = Names(plain, globals);
        var commands = Names(sandbox, "for name, v in pairs(hp) do if type(v) == 'table' then for inner in pairs(v) do names[#names + 1] = 'hp.' .. name .. '.' .. inner end else names[#names + 1] = 'hp.' .. name end end "
                + "if type(hp.saved) == 'table' then names[#names + 1] = 'hp.saved' end if type(vec(0, 0, 0).length) == 'function' then names[#names + 1] = 'vec:length' end")
            .Concat(Names(sandbox, globals).Except(standard).Where(name => name != "hp")).Concat(mod.Objects.MethodNames.Select(name => "actor:" + name)).Concat(HpLibrary.Events).ToHashSet();
        Check("commands were found", commands.Contains("hp.spawn") && commands.Contains("vec") && commands.Contains("hp.http.get") && commands.Contains("actor:move_to"), string.Join(" ", commands));

        // "name" -> "name(a, b)", from the headings of the guide, and from the functions and the listeners of hp.on in the definitions.
        var inGuide = new Dictionary<string, string>();
        var words = new List<string>();
        foreach (Match entry in Regex.Matches(guide.ReplaceLineEndings("\n"), @"^### `(?<name>[\w.:]+)(?<rest>[^`]*)`\n(?<text>.*?)(?=^##|\z)", RegexOptions.Multiline | RegexOptions.Singleline))
        {
            string name = entry.Groups["name"].Value, rest = entry.Groups["rest"].Value;
            if (name.StartsWith("lua")) words.Add(name);
            else inGuide.Add(name, name + rest);
            var table = Regex.Matches(entry.Groups["text"].Value, @"^\| `?([\w.]+)`? \|", RegexOptions.Multiline).Select(row => row.Groups[1].Value).ToList();
            var parameters = rest.StartsWith('(') ? rest.Trim('(', ')').Split(", ", StringSplitOptions.RemoveEmptyEntries) : Regex.Matches(rest, @"<(\w+)>").Select(m => m.Groups[1].Value).ToArray();
            if (parameters.Length > 0) Check("the parameters of " + name, table.FirstOrDefault() == "Parameter" && table.Skip(1).Take(parameters.Length).SequenceEqual(parameters), string.Join(" ", table));
        }
        var defined = Regex.Matches(definitions, @"^function (?<name>[\w.:]+)(?<rest>\([^)]*\)) end", RegexOptions.Multiline)
            .Concat(Regex.Matches(definitions, @"^---@overload fun\(event: ""(?<name>\w+)"", fn: fun(?<rest>\([^)]*\))", RegexOptions.Multiline))
            .Select(m => (Name: Regex.Replace(m.Groups["name"].Value, @"^\w+:", type => type.Value.ToLowerInvariant()), Parameters: Regex.Replace(m.Groups["rest"].Value, @": \w+", ""))).ToDictionary(m => m.Name, m => m.Name + m.Parameters);
        if (definitions.Contains("\nhp.saved = ")) defined["hp.saved"] = "hp.saved";

        void Same(string what, IEnumerable<string> wanted, IEnumerable<string> found)
        {
            var (missing, extra) = (wanted.Except(found).ToArray(), found.Except(wanted).ToArray());
            Check(what, missing.Length + extra.Length == 0, $"missing: {string.Join(" ", missing)}; not in the code: {string.Join(" ", extra)}");
        }
        inGuide.Remove("actor.Property");   // stands for all of them
        foreach (string name in standard) inGuide.Remove(name);   // functions of Lua itself, such as require
        Same("the guide", commands, inGuide.Keys);
        Same("hp.d.lua", commands, defined.Keys);
        Same("the same parameters in both", inGuide.Values, defined.Values);
        Same("the words for the console", LuaDriver.Words, words);
        Gives(definitions + "\nreturn 1", "1", "hp.d.lua is Lua");
    }

    static string SourceFile([CallerFilePath] string path = null) => path;
}

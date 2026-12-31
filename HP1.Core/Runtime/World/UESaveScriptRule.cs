// A SAVE MADE WITH OTHER SCRIPT PACKAGES LOADS WHERE IT WAS SAVED WHEN THE CHANGE CANNOT TOUCH IT (DECISIONS D-95,
// author 2026-12-30, NOT ORIGINAL). The original compares nothing: it loads a save's classes by name against whatever is
// installed (VerifyImport with a null GUID [HP1 Core 0x10149671..0x1014967e]). The port restarted the level as soon as one
// recorded package GUID differed (D-82). Now, and only then, the save-time packages are found on disk (IUEInstalledFiles),
// both versions are read (UEScriptForm.ReadPackage) and the save is admitted when all of this holds for every object:
//   (1) its class exists with the same superclass chain and Within; its state resolves to the same declaration;
//   (2) every saved property that still exists has the same type: kind, array length, enum value names, struct layout,
//       class of a reference (a property the class no longer has is dropped);
//   (3) if its state code still has a position (offset not -1), that state's code is the same, so the offset is too;
//   (4) the start-up events of its class chain, BeginState of its state and every function they can reach are the same.
//       A loaded save skips start-up (LoadMap, bBegunPlay), so what a changed one would have set up is missing;
//   (5) the map file is the same (SHA-256, format 7; older saves: no mod of either side places the map);
//   (8) every save-time package is found, and two different files with its GUID do not differ in anything compared.
// An admitted load then (6) gives a value still equal to its OLD class default the new one, as the original's delta save
// would (config and localized properties keep the saved value: the save-time ini is not known), and (7) rebuilds the probe
// masks for the new class and state, keeping what the script had disabled.
// Left out of (4), see Tolerated: menu, console and viewport classes.
// NOT covered, and not detectable: a value the new code relies on that the old code never kept (a new counter reads 0).
// Events natives raise (Touch, Timer ...), a class held in a variable and given to Spawn, names built in strings are not
// followed either. HP1 only: HP2 scripts carry DebugInfo tokens (UEScriptForm) and its start-up order was not established.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UELib;
using UELib.Core;
using HP1.Core;

namespace HP1.UEScript
{
    // The files a save-time package can be read from: given by the host (UEGameEngine.Boot savedFiles), which knows where
    // mods are kept. Core only asks and reads. dir: a game directory ("System", "Maps").
    public interface IUEInstalledFiles
    {
        // Every file the install and each of its mods, on or off, places in dir.
        IEnumerable<string> All(string dir);
        // File name -> file of dir as the game would find it with exactly these mods on; null: one of them is not there.
        IReadOnlyDictionary<string, string> With(IReadOnlyList<string> mods, string dir);
        // Whether the file is the install's own, not a mod's.
        bool IsStock(string file);
    }

    internal sealed class UESaveScriptRule
    {
        sealed class Refused : Exception { public Refused(int rule, string what) : base($"rule={rule} {what}") { } }

        // Test probe: how many packages this process read for the rule (0 while GUIDs are equal).
        internal static int PackagesRead;

        // ── the scripts of one side ─────────────────────────────────────────────────────────────────────────────────
        sealed class World
        {
            public readonly Dictionary<string, UEScriptNode> Nodes = new(StringComparer.Ordinal);
            readonly Dictionary<string, List<UEScriptNode>> _functions = new(StringComparer.Ordinal);                  // by name
            readonly Dictionary<string, Dictionary<string, List<UEScriptNode>>> _classFunctions = new(StringComparer.Ordinal);   // class -> name
            readonly Dictionary<string, List<string>> _subclasses = new(StringComparer.Ordinal), _chains = new(StringComparer.Ordinal);
            static readonly List<UEScriptNode> None = new();
            static readonly List<string> NoClasses = new();

            public World(IEnumerable<UEScriptPackage> packages)
            {
                foreach (UEScriptPackage p in packages) foreach (UEScriptNode n in p.Nodes) Nodes[n.Path] = n;
                foreach (UEScriptNode n in Nodes.Values)
                    if (n.Kind == "function")
                    {
                        Add(_functions, n.Name, n);
                        string c = ClassOf(n);
                        if (!_classFunctions.TryGetValue(c, out var own)) _classFunctions[c] = own = new(StringComparer.Ordinal);
                        Add(own, n.Name, n);
                    }
                    else if (n.Kind == "class")
                        foreach (string c in Chain(n.Path)) Add(_subclasses, c, n.Path);
            }
            static void Add<T>(Dictionary<string, List<T>> d, string k, T v) { if (!d.TryGetValue(k, out var l)) d[k] = l = new(); l.Add(v); }

            // "engine.actor.idle.beginstate" -> "engine.actor"
            public static string ClassOf(UEScriptNode n)
            {
                int a = n.Path.IndexOf('.'), b = n.Path.IndexOf('.', a + 1);
                return b < 0 ? n.Path : n.Path.Substring(0, b);
            }
            public UEScriptNode this[string path] => path is not null && Nodes.TryGetValue(path, out var n) ? n : null;
            public List<string> Chain(string cls)
            {
                if (_chains.TryGetValue(cls, out var chain)) return chain;
                chain = new();
                for (UEScriptNode c = this[cls]; c is { Kind: "class" } && !chain.Contains(c.Path); c = this[c.Super]) chain.Add(c.Path);
                return _chains[cls] = chain;
            }
            public List<string> Subclasses(string cls) => _subclasses.TryGetValue(cls, out var l) ? l : NoClasses;
            public List<UEScriptNode> Named(string function) => _functions.TryGetValue(function, out var l) ? l : None;
            // Every function of that name an object of the class can run: per class of the chain, global and in any state.
            public IEnumerable<UEScriptNode> Resolve(string cls, string function)
            {
                foreach (string c in Chain(cls))
                    if (_classFunctions.TryGetValue(c, out var own) && own.TryGetValue(function, out var l))
                        foreach (UEScriptNode n in l) yield return n;
            }
            public UEScriptNode State(string cls, string state)
            {
                foreach (string c in Chain(cls)) if (this[c + "." + state] is { Kind: "state" } s) return s;
                return null;
            }
            public bool IsA(string cls, string of) => Chain(cls).Contains(of);
            // The declarations of a property name, most derived first.
            public IEnumerable<UEScriptNode> Properties(string cls, string name)
            {
                foreach (string c in Chain(cls)) if (this[c + "." + name] is { IsProperty: true } p) yield return p;
            }
        }

        readonly World _old, _new;
        readonly HashSet<string> _instances = new(StringComparer.Ordinal);   // the save's classes
        readonly Dictionary<UEScriptNode, bool> _same = new();
        int _functions;
        UESaveScriptRule(World old, World now) { _old = old; _new = now; }

        // ── equality of declarations ────────────────────────────────────────────────────────────────────────────────
        static bool SameProperty(UEScriptNode a, UEScriptNode b) =>
            a.Kind == b.Kind && a.Name == b.Name && a.Dim == b.Dim && a.Flags == b.Flags && a.Refs.AsSpan().SequenceEqual(b.Refs);

        // A function or a state's own code (not its functions): tokens, flags, labels, parameters and locals.
        static bool SameCode(UEScriptNode a, World wa, UEScriptNode b, World wb)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a is null || b is null || a.Damaged is not null || b.Damaged is not null || a.Kind != b.Kind || a.Code != b.Code) return false;
            var pa = a.Children.Select(c => wa[c]).Where(c => c is { IsProperty: true }).ToList();
            var pb = b.Children.Select(c => wb[c]).Where(c => c is { IsProperty: true }).ToList();
            return pa.Count == pb.Count && pa.Zip(pb).All(p => SameProperty(p.First, p.Second));
        }

        // Rule 2's type: what a stored value means. Of the flags only those that decide whether it is stored at all.
        const uint Stored = 0x1000 | 0x2000;   // CPF_Native, CPF_Transient
        static string TypeOf(World w, UEScriptNode p, int depth = 0)
        {
            var s = new System.Text.StringBuilder();
            s.Append(p.Kind).Append('[').Append(p.Dim).Append(']').Append(p.Flags & Stored);
            foreach (string r in p.Refs)
            {
                s.Append('|').Append(r);
                UEScriptNode n = w[r];
                if (n is null || depth > 8) continue;
                if (n.IsProperty) s.Append('<').Append(TypeOf(w, n, depth + 1)).Append('>');   // a dynamic array's element
                else if (n.Kind == "enum") s.Append('(').Append(string.Join(",", n.EnumNames)).Append(')');
                else if (n.Kind == "struct") s.Append(LayoutOf(w, n, depth + 1));
            }
            return s.ToString();
        }
        static string LayoutOf(World w, UEScriptNode st, int depth)
        {
            var s = new System.Text.StringBuilder("{");
            for (UEScriptNode n = st; n is { Kind: "struct" }; n = w[n.Super])
                foreach (string c in n.Children) if (w[c] is { IsProperty: true } m) s.Append(m.Name).Append(':').Append(TypeOf(w, m, depth)).Append(';');
            return s.Append('}').ToString();
        }

        // Two files with one GUID (rule 8): any difference in what is compared above, or in a default.
        static string Difference(UEScriptPackage a, UEScriptPackage b)
        {
            World wa = new(new[] { a }), wb = new(new[] { b });
            foreach (string path in wa.Nodes.Keys.Union(wb.Nodes.Keys))
            {
                UEScriptNode x = wa[path], y = wb[path];
                if (x is null || y is null || x.Kind != y.Kind || x.Super != y.Super || x.Within != y.Within || x.Probe != y.Probe || x.Ignore != y.Ignore
                    || !x.Children.SequenceEqual(y.Children) || !SameCode(x, wa, y, wb) || (x.IsProperty && !SameProperty(x, y))
                    || !(x.EnumNames ?? Array.Empty<string>()).SequenceEqual(y.EnumNames ?? Array.Empty<string>())
                    || !(x.Defaults ?? new()).SequenceEqual(y.Defaults ?? new())) return path;
            }
            return null;
        }

        // ── rule 4: what start-up can reach ─────────────────────────────────────────────────────────────────────────
        // The events a level start or a spawn sends (UELevelRuntime.LevelLoad / ActorLifecycle; order there).
        static readonly string[] StartUp = { "spawned", "prebeginplay", "beginplay", "postbeginplay", "setinitialstate" };
        const int GotoStateNative = 113, SpawnNative = 278;

        sealed class Reach
        {
            readonly World _w; readonly HashSet<(string, UEScriptNode)> _seen = new(); readonly Stack<(string Self, UEScriptNode F)> _todo = new();
            readonly HashSet<string> _started = new(StringComparer.Ordinal);
            public readonly HashSet<string> Found = new(StringComparer.Ordinal); public readonly Queue<string> Fresh = new();
            public Reach(World w) { _w = w; }

            public void Start(string cls) { if (_started.Add(cls)) foreach (string ev in StartUp) Add(cls, _w.Resolve(cls, ev)); }
            // self: the class of the object the function runs on; null: any class that has the function.
            public void Add(string self, IEnumerable<UEScriptNode> functions)
            {
                foreach (UEScriptNode f in functions)
                    if (_seen.Add((self, f))) { _todo.Push((self, f)); if (Found.Add(f.Path)) Fresh.Enqueue(f.Path); }
            }

            public void Run()
            {
                while (_todo.TryPop(out var at))
                {
                    var (self, f) = at;
                    if (f.Damaged is not null) throw new Refused(8, $"function={f.Path} cannot be read: {f.Damaged}");
                    IReadOnlyList<string> here = self is null ? _w.Subclasses(World.ClassOf(f)) : new[] { self };
                    foreach (var (kind, target, native, on) in f.Calls)
                    {
                        IReadOnlyList<string> receivers = on.Kind is UEScriptOn.None or UEScriptOn.Self ? here
                            : TypeClass(_w, on) is string c ? _w.Subclasses(c) : null;   // null: not known
                        if (kind == 'f') { if (_w[target] is { Kind: "function" } one) Add(on.Kind is UEScriptOn.None or UEScriptOn.Self ? self : null, new[] { one }); }
                        else if (kind == 'v')
                        {
                            if (receivers is null) Add(null, _w.Named(target));
                            else foreach (string r in receivers) Add(r, _w.Resolve(r, target));
                        }
                        else if (native == GotoStateNative)
                            foreach (string ev in new[] { "beginstate", "endstate" })
                                if (receivers is null) Add(null, _w.Named(ev)); else foreach (string r in receivers) Add(r, _w.Resolve(r, ev));
                        else if (native == SpawnNative)
                            foreach (string o in f.Objects) if (_w[o] is { Kind: "class" }) Start(o);
                    }
                }
            }
        }

        // The class of a call's receiver by its declared type; null: not known.
        static string TypeClass(World w, UEScriptType t)
        {
            if (t.Kind == UEScriptOn.Class) return t.Path;
            if (t.Kind != UEScriptOn.Variable) return null;
            UEScriptNode p = w[t.Path];
            while (p is { Kind: "arrayproperty" }) p = w[p.Refs[0]];
            return p is { Kind: "objectproperty" } ? p.Refs[0] : p is { Kind: "classproperty" } ? p.Refs[^1] : p is { Kind: "class" } ? p.Path : null;
        }

        // MENU, CONSOLE AND VIEWPORT CODE. UWindow.UWindowBase (every menu window: FEBook, its pages and controls),
        // Engine.Console and Engine.Player (the viewport) and their subclasses: their objects are not in a save
        // (UELevelRuntime.IsRuntimeOwned) and are made anew, by the new code, after the load, so nothing such a function set on
        // its own object is missing. What it can still change is everything else: a changed one is let through only if it names
        // the same variables of other classes and calls the same functions of other classes as before; those are followed and
        // compared as usual. HUD classes are actors, in the save, and are not among these. If the save does hold an object of
        // such a class, that root's classes are compared like any other.
        static readonly string[] MenuRoots = { "uwindow.uwindowbase", "engine.console", "engine.player" };
        List<string> _menuRoots;
        bool Menu(World w, string cls) => _menuRoots.Any(r => w.IsA(cls, r));
        bool Tolerated(UEScriptNode a, UEScriptNode b)
        {
            if (!Menu(a is null ? _new : _old, World.ClassOf(a ?? b))) return false;
            HashSet<string> Outside(World w, UEScriptNode f)
            {
                var s = new HashSet<string>(StringComparer.Ordinal);
                if (f is null) return s;
                foreach (string v in f.Vars) if (w[v] is { } p && w[p.Outer] is { Kind: "class" } && !Menu(w, p.Outer)) s.Add(v);
                foreach (var c in f.Calls)
                    if (c.Kind == 'f' && w[c.Target] is { } g && !Menu(w, World.ClassOf(g))) s.Add(c.Target);
                    else if (c.Kind == 'v' && c.On.Kind is not (UEScriptOn.None or UEScriptOn.Self))
                    {
                        string on = TypeClass(w, c.On);
                        if (on is null ? w.Named(c.Target).Any(x => !Menu(w, World.ClassOf(x))) : !Menu(w, on)) s.Add((on ?? "?") + "." + c.Target);
                    }
                return s;
            }
            return Outside(_old, a).SetEquals(Outside(_new, b));
        }

        void CompareReached(Reach reach, string who)
        {
            reach.Run();
            while (reach.Fresh.TryDequeue(out string path))
            {
                UEScriptNode a = _old[path], b = _new[path];
                if (a is not null && _same.ContainsKey(a)) continue;
                bool same = SameCode(a, _old, b, _new) || Tolerated(a, b);
                if (a is not null) _same[a] = same;
                _functions++;
                if (!same) throw new Refused(4, $"object={who} function={path} {(a is null ? "added" : b is null ? "removed" : "changed")}");
            }
        }

        // ── the verdict ─────────────────────────────────────────────────────────────────────────────────────────────
        // What one saved object needs from the scan (UELevelRuntime.ValidateSavedGameBody).
        internal sealed class SavedObject
        {
            public string Package, Class, State; public List<string> Props = new();
            public string FrameState, FrameOwner; public int Offset; public bool FrameVars;
        }

        // The admitted load's changes to what the save holds (rules 2, 6, 7).
        internal sealed class Admission
        {
            internal readonly Dictionary<string, HashSet<string>> Dropped = new(StringComparer.OrdinalIgnoreCase);           // class -> property
            internal readonly Dictionary<string, Dictionary<string, object[]>> OldDefaults = new(StringComparer.OrdinalIgnoreCase);
            internal readonly Dictionary<string, (ulong Old, ulong New)> Masks = new(StringComparer.OrdinalIgnoreCase);      // class/state
            public string Summary;
            static string Key(string pkg, string cls) => pkg + "." + cls;

            // Rule 7: bits are fixed event names, so what the script had disabled carries over by bit.
            public ulong Probe(string pkg, string cls, string state, ulong stored) =>
                stored == UEProbe.All || !Masks.TryGetValue(Key(pkg, cls) + "/" + state, out var m) ? stored : m.New & ~(m.Old & ~stored);

            // One saved property onto an object that already has its class defaults.
            public void Put(UEObject o, string pkg, string cls, string key, object saved)
            {
                if (Dropped.TryGetValue(Key(pkg, cls), out var gone) && gone.Contains(key)) return;
                if (OldDefaults.TryGetValue(Key(pkg, cls), out var olds) && olds.TryGetValue(key, out object[] old))
                {
                    if (saved is System.Collections.IList list && old.Length > 1)
                    {
                        if (o.Props.TryGetValue(key, out object now) && now is System.Collections.IList fresh)
                            for (int i = 0; i < list.Count && i < old.Length && i < fresh.Count; i++)
                                if (!ReferenceEquals(old[i], Kept) && Same(list[i], old[i])) list[i] = fresh[i];
                    }
                    else if (Same(saved, old[0])) return;
                }
                o.Props.Put(key, saved);
            }

            internal static readonly object Kept = new();   // an array element whose default did not change
            static bool Zero(object v) => v switch
            {
                null => true,
                bool b => !b,
                string s => s.Length == 0 || s.Equals("None", StringComparison.OrdinalIgnoreCase),
                UEName n => n.Value is null || n.Value.Equals("None", StringComparison.OrdinalIgnoreCase),
                UEVector p => p.x == 0 && p.y == 0 && p.z == 0,
                UERotator r => r.Pitch == 0 && r.Yaw == 0 && r.Roll == 0,
                UEPlane p => p.X == 0 && p.Y == 0 && p.Z == 0 && p.W == 0,
                UEObject { IsStruct: true } st => st.Props.All(kv => Zero(kv.Value)),
                System.Collections.IList l => l.Cast<object>().All(Zero),
                int or byte or float or double or long => Convert.ToDouble(v) == 0,
                _ => false,
            };
            internal static bool Same(object a, object b)
            {
                if (a is null || b is null) return Zero(a) && Zero(b);
                if (a is int or byte or float or double or long && b is int or byte or float or double or long) return Convert.ToDouble(a) == Convert.ToDouble(b);
                switch (a)
                {
                    case UEObject { IsStruct: true } x when b is UEObject { IsStruct: true } y:
                        foreach (string k in x.Props.Select(p => p.Key).Union(y.Props.Select(p => p.Key), StringComparer.OrdinalIgnoreCase))
                        {
                            x.Props.TryGetValue(k, out object u); y.Props.TryGetValue(k, out object v);
                            if (!Same(u, v)) return false;
                        }
                        return true;
                    case System.Collections.IList l when b is System.Collections.IList m:
                        return l.Count == m.Count && l.Cast<object>().Zip(m.Cast<object>()).All(p => Same(p.First, p.Second));
                    case UEName or string when b is UEName or string:
                        return string.Equals((a as UEName)?.Value ?? a.ToString(), (b as UEName)?.Value ?? b.ToString(), StringComparison.OrdinalIgnoreCase);
                    case UEResourceRef r when b is UEResourceRef q:
                        return string.Equals(r.ObjectPath ?? r.Name, q.ObjectPath ?? q.Name, StringComparison.OrdinalIgnoreCase);
                    case UClass c when b is UClass d:
                        return string.Equals(c.Name, d.Name, StringComparison.OrdinalIgnoreCase)
                            && string.Equals(c.Package?.PackageName, d.Package?.PackageName, StringComparison.OrdinalIgnoreCase);
                }
                return a.Equals(b);
            }
        }

        // null when refused, with the reason. deps: the save's record; savedMods / mods: the enabled mods then and now;
        // mapHash: the save's (null: a format before 7).
        public static Admission Judge(IUEInstalledFiles files, string mapPath, List<(string Pkg, string Guid)> deps, List<string> savedMods,
            IReadOnlyList<string> mods, string map, byte[] mapHash, List<SavedObject> objects, out string refusal)
        {
            refusal = null;
            var opened = new List<UnrealPackage>();
            try
            {
                CheckMap(files, mapPath, map, mapHash, savedMods, mods);
                string root = Path.GetDirectoryName(Path.GetDirectoryName(Path.GetFullPath(mapPath)));
                var (old, now) = ReadBoth(files, root, deps, savedMods, opened);
                var rule = new UESaveScriptRule(new World(old.Values), new World(now.Values));
                Admission a = rule.Check(objects);
                rule.OldDefaultValues(a, objects, opened);
                return a;
            }
            catch (Refused e) { refusal = e.Message; return null; }
            // Any file of any mod folder can be read here, enabled or not, and a damaged one fails in the package reader in any
            // way: the restart is what this save got before the rule, never a failed load.
            catch (Exception e) when (e is not OutOfMemoryException)
            { refusal = $"rule=8 unreadable: {e.GetType().Name}: {e.Message.Split('\n')[0]}"; return null; }
            finally { foreach (UnrealPackage p in opened) p.Dispose(); }
        }

        static void CheckMap(IUEInstalledFiles files, string mapPath, string map, byte[] mapHash, List<string> savedMods, IReadOnlyList<string> mods)
        {
            if (mapHash is not null)
            {
                if (!mapHash.AsSpan().SequenceEqual(UELevelRuntime.MapHashOf(mapPath))) throw new Refused(5, $"map={map} is another file than when the game was saved");
                return;
            }
            foreach (IReadOnlyList<string> side in new[] { savedMods, mods })
            {
                IReadOnlyDictionary<string, string> maps = files.With(side, "Maps") ?? throw new Refused(8, $"mods={string.Join(",", side)}: one of them is not installed");
                if (!maps.TryGetValue(Path.GetFileName(mapPath), out string f) || !files.IsStock(f))
                    throw new Refused(5, $"map={map} comes from a mod and this save has no record of the file");
            }
        }

        // ── the packages of both sides ──────────────────────────────────────────────────────────────────────────────
        static UEScriptPackage Read(string path, List<UnrealPackage> opened)
        {
            PackagesRead++;
            UnrealPackage pkg = UEPackageOpen.Load(path);
            opened.Add(pkg);
            return UEScriptForm.ReadPackage(pkg, UEPackageBytes.Read(path));
        }

        static bool SameBytes(string a, string b)
        {
            if (string.Equals(UEClassRegistry.PhysicalPath(a), UEClassRegistry.PhysicalPath(b), StringComparison.Ordinal)) return true;
            if (new FileInfo(UEClassRegistry.PhysicalPath(a)).Length != new FileInfo(UEClassRegistry.PhysicalPath(b)).Length) return false;
            return UEPackageBytes.Read(a).AsSpan().SequenceEqual(UEPackageBytes.Read(b));
        }

        static bool IsScript(string file) => Path.GetExtension(file) is string e && (e.Equals(".u", StringComparison.OrdinalIgnoreCase) || e.EndsWith("_u", StringComparison.OrdinalIgnoreCase));

        // Now: the game's System packages. Then: per package, the recorded one by GUID; one the save does not name (none of
        // its objects needs it, start-up code may reach it) is the file the save's own mod list places.
        static (Dictionary<string, UEScriptPackage> Old, Dictionary<string, UEScriptPackage> Now) ReadBoth(IUEInstalledFiles files, string root,
            List<(string Pkg, string Guid)> deps, List<string> savedMods, List<UnrealPackage> opened)
        {
            Dictionary<string, UEScriptPackage> old = new(StringComparer.OrdinalIgnoreCase), now = new(StringComparer.OrdinalIgnoreCase);
            foreach (string f in UEInstallPath.PackageFiles(root, "System")) now[Path.GetFileNameWithoutExtension(f)] = Read(f, opened);
            IReadOnlyDictionary<string, string> then = files.With(savedMods, "System")
                ?? throw new Refused(8, $"mods={string.Join(",", savedMods)}: one of the save's mods is not installed");
            List<string> all = null;
            foreach (var (pkg, guid) in deps)
            {
                if (now.TryGetValue(pkg, out UEScriptPackage current) && current.Guid == guid) { old[pkg] = current; continue; }
                all ??= files.All("System").Where(IsScript).ToList();
                UEScriptPackage found = null;
                var tried = new List<string>();
                foreach (string f in all.Where(f => Path.GetFileNameWithoutExtension(f).Equals(pkg, StringComparison.OrdinalIgnoreCase)))
                {
                    if (tried.Any(t => SameBytes(t, f))) continue;
                    tried.Add(f);
                    using (UnrealPackage head = UEPackageOpen.Load(f)) if (head.GUID != guid) continue;
                    UEScriptPackage p = Read(f, opened);
                    if (found is null) found = p;
                    else if (Difference(found, p) is string at) throw new Refused(8, $"package={pkg} is ambiguous: two files have its GUID and differ in {at}");
                }
                if (found is null && !now.ContainsKey(pkg) && UEInstallPath.MapPackageFile(root, pkg) is not null) continue;   // the map's own classes: rule 5 compared the file
                old[pkg] = found ?? throw new Refused(8, $"package={pkg} of the save is not on this computer");
            }
            // With() lists plain names; which file of a name the game opens (localized first) is UEInstallPath's rule, and
            // the language is today's on both sides.
            foreach (var group in then.Values.Where(IsScript).GroupBy(f => Path.GetFileNameWithoutExtension(f), StringComparer.OrdinalIgnoreCase))
            {
                if (old.ContainsKey(group.Key)) continue;
                string today = now.TryGetValue(group.Key, out UEScriptPackage current) ? Path.GetExtension(current.File) : ".u";
                string f = group.FirstOrDefault(x => Path.GetExtension(x).Equals(today, StringComparison.OrdinalIgnoreCase)) ?? group.First();
                old[group.Key] = current is not null && SameBytes(f, current.File) ? current : Read(f, opened);
            }
            return (old, now);
        }

        // ── rules 1-4, and 2 and 7 for the load ─────────────────────────────────────────────────────────────────────
        Admission Check(List<SavedObject> objects)
        {
            var a = new Admission();
            foreach (SavedObject o in objects) _instances.Add((o.Package + "." + o.Class).ToLowerInvariant());
            _menuRoots = MenuRoots.Where(r => !_instances.Any(c => _old.IsA(c, r))).ToList();
            Reach before = new(_old), after = new(_new);
            var types = new HashSet<string>(StringComparer.Ordinal);
            var checkedClasses = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < objects.Count; i++)
            {
                SavedObject o = objects[i];
                string cls = (o.Package + "." + o.Class).ToLowerInvariant(), who = $"{cls}#{i}", state = o.State?.ToLowerInvariant() ?? "";
                if (_old[cls] is null && _new[cls] is null) continue;   // a class of the map's own package (rule 5)
                bool first = checkedClasses.Add(cls);
                if (first)
                {
                    if (_old[cls] is null) throw new Refused(8, $"object={who} class={cls} is not in the save's own packages");
                    if (_new[cls] is null) throw new Refused(1, $"object={who} class={cls} is gone");
                    if (!_old.Chain(cls).SequenceEqual(_new.Chain(cls))) throw new Refused(1, $"object={who} class={cls} has another superclass");
                    foreach (World w in new[] { _old, _new })
                        foreach (string c in w.Chain(cls)) if (w[c].Damaged is string bad) throw new Refused(8, $"object={who} class={c} cannot be read: {bad}");
                    if (_old[cls].Within != _new[cls].Within) throw new Refused(1, $"object={who} class={cls} has another Within");
                }
                UEScriptNode s0 = null, s1 = null;
                if (state.Length > 0 && state != "none")
                {
                    s0 = _old.State(cls, state); s1 = _new.State(cls, state);
                    if (s1 is null) throw new Refused(1, $"object={who} state={state} is gone");
                    if (s0?.Path != s1.Path) throw new Refused(1, $"object={who} state={state} is another class's state now");
                }
                foreach (string key in o.Props)
                    if (types.Add(cls + "/" + key.ToLowerInvariant())) CheckProperty(a, o, cls, who, key.ToLowerInvariant());
                if (o.FrameState is not null)
                {
                    string owner = _old.Chain(cls).FirstOrDefault(c => c.EndsWith("." + o.FrameOwner.ToLowerInvariant(), StringComparison.Ordinal));
                    UEScriptNode c0 = owner is null ? null : _old[owner + "." + o.FrameState.ToLowerInvariant()], c1 = c0 is null ? null : _new[c0.Path];
                    if (c0 is not { Kind: "state" }) throw new Refused(3, $"object={who} state={o.FrameOwner}.{o.FrameState} is not in the save's own packages");
                    if (c1 is not { Kind: "state" }) throw new Refused(1, $"object={who} state={c0.Path} is gone");
                    if ((o.Offset >= 0 || o.FrameVars) && !SameCode(c0, _old, c1, _new)) throw new Refused(3, $"object={who} state={c0.Path} changed at offset {o.Offset}");
                    ulong m0 = Mask(_old[cls], s0), m1 = Mask(_new[cls], s1);
                    if (m0 != m1) a.Masks[o.Package + "." + o.Class + "/" + o.State] = (m0, m1);
                }
                foreach (var (reach, w) in new[] { (before, _old), (after, _new) })
                {
                    if (first) reach.Start(cls);
                    if (state.Length > 0)   // BeginState of the state the object is in, by the state's own Super chain
                        for (UEScriptNode s = w.State(cls, state); s is { Kind: "state" }; s = w[s.Super])
                            if (w[s.Path + ".beginstate"] is { Kind: "function" } begin) reach.Add(cls, new[] { begin });
                    CompareReached(reach, who);
                }
            }
            int differing = checkedClasses.Count(c => _old.Chain(c).Any(x => Changed(x)));
            a.Summary = $"objects={objects.Count} classes={checkedClasses.Count} classes_differing={differing} functions={_functions}";
            return a;
        }

        static ulong Mask(UEScriptNode cls, UEScriptNode state) => (cls.Probe | (state ?? cls).Probe) & (state ?? cls).Ignore;   // UEProbe.MaskFor

        readonly Dictionary<string, bool> _changed = new(StringComparer.Ordinal);
        bool Changed(string cls)
        {
            if (_changed.TryGetValue(cls, out bool known)) return known;
            UEScriptNode a = _old[cls], b = _new[cls];
            bool Differs(UEScriptNode x, UEScriptNode y) => !ReferenceEquals(x, y) && (y is null || !SameCode(x, _old, y, _new) || (x.IsProperty && TypeOf(_old, x) != TypeOf(_new, y))
                || !x.Children.SequenceEqual(y.Children) || x.Children.Any(c => _old[c] is { } k && (k.Kind is "function" or "state") && Differs(k, _new[c])));
            return _changed[cls] = !ReferenceEquals(a, b) && (Differs(a, b) || a.Children.Any(c => _old[c] is { } k && Differs(k, _new[c]))
                || Enumerable.Range(0, Math.Max(a.Defaults.Count, b.Defaults.Count)).Any(i => i >= a.Defaults.Count || i >= b.Defaults.Count || a.Defaults[i] != b.Defaults[i]));
        }

        // Rule 2 for one property of one class; a name declared twice in the chain has a "Class.Name" key for the hidden one.
        void CheckProperty(Admission a, SavedObject o, string cls, string who, string key)
        {
            int dot = key.LastIndexOf('.');
            string name = key.Substring(dot + 1);
            List<UEScriptNode> was = _old.Properties(cls, name).ToList(), now = _new.Properties(cls, name).ToList();
            if (was.Count == 0) return;                                                 // the port's own record, not a script variable
            if ((was.Count > 1 || now.Count > 1) && !was.Select(p => p.Path).SequenceEqual(now.Select(p => p.Path)))
                throw new Refused(2, $"object={who} property={name} is declared in other classes of the chain");
            UEScriptNode p0 = Declared(was, key, dot), p1 = Declared(now, key, dot);
            string of = o.Package + "." + o.Class;
            if (p1 is null)
            {
                if (!a.Dropped.TryGetValue(of, out var gone)) a.Dropped[of] = gone = new(StringComparer.OrdinalIgnoreCase);
                gone.Add(key);
                return;
            }
            if (!ReferenceEquals(p0, p1) && TypeOf(_old, p0) != TypeOf(_new, p1)) throw new Refused(2, $"object={who} property={p0.Path} has another type");
            // Rule 6: which elements' effective default changed; the values are read afterwards (OldDefaultValues).
            const uint Config = 0x4000, GlobalConfig = 0x40000, Localized = 0x8000;
            if ((p0.Flags & (Config | GlobalConfig | Localized)) != 0) return;
            object[] olds = null;
            for (int i = 0; i < Math.Max(1, p0.Dim); i++)
            {
                var (c0, t0) = Default(_old, cls, p0, i); var (c1, t1) = Default(_new, cls, p1, i);
                if (t0 is null ? t1 is null : t1 is not null && SameTag(c0, t0, c1, t1)) continue;
                olds ??= Enumerable.Repeat(Admission.Kept, Math.Max(1, p0.Dim)).ToArray();
                olds[i] = t0 is null ? null : new Pending(c0, t0);
            }
            if (olds is null) return;
            if (!a.OldDefaults.TryGetValue(of, out var d)) a.OldDefaults[of] = d = new(StringComparer.OrdinalIgnoreCase);
            d[key] = olds;
        }
        static UEScriptNode Declared(List<UEScriptNode> ps, string key, int dot) =>
            dot < 0 ? ps.FirstOrDefault() : ps.FirstOrDefault(p => p.Outer.EndsWith("." + key.Substring(0, dot), StringComparison.Ordinal));

        // The tag that gives the class its default of property p (element i): the nearest class of the chain with one, down to
        // the declaring class; a tag of a class belongs to the declaration that class sees.
        static (UEScriptNode Class, UEScriptTag Tag) Default(World w, string cls, UEScriptNode p, int i)
        {
            foreach (string c in w.Chain(cls))
            {
                if (w.Properties(c, p.Name).FirstOrDefault() == p && w[c].Defaults.FindLast(t => t.Name == p.Name && t.Index == i) is { } tag) return (w[c], tag);
                if (c == p.Outer) break;
            }
            return (null, null);
        }
        // A raw payload (a struct) can hold its package's own indices: equal only within one file. Not equal just means the
        // value is decoded and compared.
        static bool SameTag(UEScriptNode ca, UEScriptTag a, UEScriptNode cb, UEScriptTag b) =>
            a == b && (!a.Raw || ReferenceEquals(ca.Package, cb.Package) || a.Struct is "vector" or "rotator" or "color" or "plane" or "scale" or "floatparams" or "colorparams");

        sealed record Pending(UEScriptNode Class, UEScriptTag Tag);

        // The old defaults as the values a save holds, by the one default decoder (UEObject.DecodeClassDefault). A class of an
        // unchanged file is the loaded one; otherwise the old package is built outside the registry and dropped after the load.
        void OldDefaultValues(Admission a, List<SavedObject> objects, List<UnrealPackage> opened)
        {
            var built = new Dictionary<UEScriptPackage, UnrealPackage>();
            foreach (var olds in a.OldDefaults.Values.SelectMany(d => d.Values))
                for (int i = 0; i < olds.Length; i++)
                {
                    if (olds[i] is not Pending p) continue;
                    UEScriptPackage home = p.Class.Package;
                    if (!built.TryGetValue(home, out UnrealPackage pkg))
                    {
                        pkg = ReferenceEquals(_new[p.Class.Path]?.Package, home) ? UEClassRegistry.Shared.FindPackage(Path.GetFileNameWithoutExtension(home.File)) : null;
                        if (pkg is null) { pkg = opened.First(x => x.FullPackageName == home.File); pkg.InitializePackage(UnrealPackage.InitFlags.All); }
                        built[home] = pkg;
                    }
                    UClass cls = pkg.Exports.Select(e => e.Object as UClass).First(c => c is not null && c.Name.ToString().Equals(p.Class.Name, StringComparison.OrdinalIgnoreCase) && c.Super is not null);
                    olds[i] = UEObject.DecodeClassDefault(cls, p.Tag.Name, p.Tag.Index);
                }
        }
    }
}

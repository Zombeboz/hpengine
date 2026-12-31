// THE NORMAL FORM OF COMPILED SCRIPT: the one reader of a package's script exports from their raw bytes. A package's own
// bytes hold its name, import and export indices and source positions, so a recompiled package differs in every byte while
// its code is the same; the form replaces each index by the full name it stands for. Two users:
//   * UEPortScriptOverrides.TargetScriptHashes: "is this function the shipped one" (OfFunction, 0.4.0);
//   * UESaveScriptRule (D-95): the declarations and code of two versions of the script packages (ReadPackage).
// It reads UE1's token set (package versions 60-99, HP1). HP2's compiler also writes DebugInfo tokens (0x38, which moves
// global function to 0x39 and the casts one up); they are not read here (UESaveScriptRule keeps HP2 out).
// NOT ORIGINAL: a port tool, no original counterpart. The token grammar is UStruct::SerializeExpr's
// [HP1 Core 0x1012bdd0]: a name or object reference is 4 bytes in memory, so equal forms have equal code offsets.
using System;
using System.Collections.Generic;
using System.IO;
using UELib;

namespace HP1.UEScript
{
    // One script declaration (class, state, function, property, enum, struct, const), keyed by its lower-case full path.
    internal sealed class UEScriptNode
    {
        public string Path, Kind, Super, Name, Outer;
        public string Code;                 // state / function: tokens, flags, parameters and locals; class: replication script
        public List<string> Children = new();   // Children / Next order, paths
        public List<(char Kind, string Target, int Native, UEScriptType On)> Calls;   // 'v' by name, 'f' one function, 'n' native
        public HashSet<string> Objects;     // object constants and class literals of the code
        public HashSet<string> Vars;        // instance and default variables the code names
        public ulong Probe, Ignore;         // class, state
        public string Within;               // class
        public int Dim; public uint Flags; public string[] Refs = Array.Empty<string>();   // property
        public string[] EnumNames;
        public List<UEScriptTag> Defaults;  // class
        public UEScriptPackage Package;
        public string Damaged;              // why the export could not be read; its other fields are then empty
        public bool IsProperty => Kind.EndsWith("property", StringComparison.Ordinal);
    }
    // The static type of an expression, as far as finding a call's receiver needs it.
    internal enum UEScriptOn { None, Self, Variable, Class, Unknown }
    internal readonly record struct UEScriptType(UEScriptOn Kind, string Path);
    internal sealed record UEScriptTag(string Name, int Index, int Type, string Struct, string Value, bool Raw);

    internal sealed class UEScriptPackage
    {
        public string File, Guid;
        public readonly List<UEScriptNode> Nodes = new();
    }

    internal sealed class UEScriptForm
    {
        readonly UnrealPackage _pkg; readonly byte[] _b; int _p, _mem; readonly System.Text.StringBuilder _s = new();
        UEScriptNode _node;   // ReadPackage: calls and references are collected here; null: OfFunction, the text only
        UEScriptType _on, _type;
        readonly Dictionary<int, string> _full;   // Full's answers for the package being read
        UEScriptForm(UnrealPackage pkg, byte[] bytes, int at = 0, Dictionary<int, string> full = null) { _pkg = pkg; _b = bytes; _p = at; _full = full ?? new(); }

        int Index()
        {
            byte x = _b[_p++]; bool neg = (x & 0x80) != 0; int v = x & 0x3f;
            if ((x & 0x40) != 0)
                for (int shift = 6; ; shift += 7) { x = _b[_p++]; v |= (x & 0x7f) << shift; if ((x & 0x80) == 0) break; }
            return neg ? -v : v;
        }
        // The full name without the class: "engine.actor.prebeginplay".
        string Full(int r)
        {
            if (r == 0) return "none";
            if (_full.TryGetValue(r, out string known)) return known;
            var parts = new List<string>();
            for (UObjectTableItem t = _pkg.IndexToObjectResource(r); t != null; t = t.Outer) parts.Add(t.ObjectName.ToString());
            if (r > 0) parts.Add(_pkg.PackageName);
            parts.Reverse();
            return _full[r] = string.Join(".", parts).ToLowerInvariant();
        }
        string Path(int r)
        {
            if (r == 0) return "none";
            UObjectTableItem item = _pkg.IndexToObjectResource(r);
            string cls = item is UImportTableItem imp ? imp.ClassName.ToString() : ((UExportTableItem)item).Class?.ObjectName.ToString() ?? "Class";
            return cls.ToLowerInvariant() + "'" + Full(r) + "'";
        }
        void Put(object v) => _s.Append(v).Append('\n');
        byte U8() { _mem += 1; return _b[_p++]; }
        ushort U16() { _mem += 2; ushort v = BitConverter.ToUInt16(_b, _p); _p += 2; return v; }
        uint U32() { _mem += 4; uint v = BitConverter.ToUInt32(_b, _p); _p += 4; return v; }
        string Obj() { _mem += 4; int r = Index(); Put(Path(r)); return _node is null ? null : Full(r); }
        string Name() { _mem += 4; string n = _pkg.Names[Index()].Name; Put("n:" + n.ToLowerInvariant()); return n; }
        void Args() { UEScriptType on = _on; _on = default; while (Expr() != 0x16) { } _on = on; }
        void Call(char kind, string target, int native) => _node?.Calls.Add((kind, target, native, _on));

        int Expr()
        {
            int t = U8(); Put("t" + t.ToString("x2"));
            switch (t)
            {
                case 0x00:
                case 0x01:
                case 0x02:
                case 0x20:
                case 0x29:                      // variables, object const, native parm
                    {
                        string o = Obj();
                        if (_node is null) break;
                        if (t == 0x20) _node.Objects.Add(o); else if (t is 0x01 or 0x02) _node.Vars.Add(o);
                        _type = new(UEScriptOn.Variable, o);
                        break;
                    }
                case 0x04: case 0x0D: case 0x0E: case 0x2D: case 0x37: Expr(); break;       // return, goto label, eat string, bool var, length
                case 0x05: Put(U8()); Expr(); break;                                       // switch
                case 0x06: Put(U16()); break;                                              // jump
                case 0x09: { ushort line = U16(); if (_node is null) Put(line); Expr(); break; }   // assert: its source line is no behaviour
                case 0x07: case 0x15: case 0x18: Put(U16()); Expr(); break;                // jump if not, line number, skip
                case 0x17: _type = new(UEScriptOn.Self, null); break;                      // self
                case 0x08: case 0x0B: case 0x16: case 0x25: case 0x26: case 0x27: case 0x28: case 0x2A: case 0x30: case 0x31: break;
                case 0x0A: { ushort o = U16(); Put(o); if (o != 0xffff) Expr(); break; }    // case
                case 0x0C: while (true) { string n = Name(); Put(U32()); if (n.Equals("None", StringComparison.OrdinalIgnoreCase)) break; } break;
                case 0x0F: case 0x10: case 0x14: case 0x1A: Expr(); Expr(); break;         // let, array elements (index, then the array), let bool
                case 0x11: for (int i = 0; i < 4; i++) Expr(); break;                      // new
                case 0x12:
                case 0x19:                                                      // (class) context: the object, then the member on it
                    {
                        UEScriptType on = _on;
                        _type = default; Expr(); UEScriptType obj = _type;
                        Put(U16()); Put(U8());
                        _on = obj.Kind == UEScriptOn.None ? new(UEScriptOn.Unknown, null) : obj;
                        Expr(); _on = on;
                        break;
                    }
                case 0x13: case 0x2E: { string c = Obj(); Expr(); _type = new(UEScriptOn.Class, c); break; }   // meta cast, dynamic cast
                case 0x36: { string m = Obj(); Expr(); _type = new(UEScriptOn.Variable, m); break; }           // struct member
                case 0x1B: case 0x38: { string n = Name(); Call('v', n.ToLowerInvariant(), 0); Args(); _type = new(UEScriptOn.Unknown, null); break; }   // virtual / global function
                case 0x1C: { string f = Obj(); Call('f', f, 0); Args(); _type = new(UEScriptOn.Unknown, null); break; }                                  // final function
                case 0x1D: case 0x1E: Put(U32()); break;                                   // int / float const
                case 0x1F: { int e = Array.IndexOf(_b, (byte)0, _p); Put(Convert.ToHexString(_b, _p, e - _p)); _mem += e + 1 - _p; _p = e + 1; break; }
                case 0x21: Name(); break;                                                  // name const
                case 0x22: case 0x23: Put(U32()); Put(U32()); Put(U32()); break;           // rotator / vector const
                case 0x24: case 0x2C: Put(U8()); break;                                    // byte consts
                case 0x2F: Expr(); Put(U16()); break;                                      // iterator
                case 0x32: case 0x33: Obj(); Expr(); Expr(); break;                        // struct compare
                case 0x34: { int q = _p; while (_b[q] != 0 || _b[q + 1] != 0) q += 2; Put(Convert.ToHexString(_b, _p, q - _p)); _mem += q + 2 - _p; _p = q + 2; break; }
                default:
                    if (t >= 0x39 && t <= 0x5f) Expr();                                    // UE1 conversion tokens
                    else if (t >= 0x60)                                                    // (extended) native
                    {
                        int native = t;
                        if (t <= 0x6f) { byte low = U8(); Put(low); native = (t - 0x60) * 256 + low; }
                        Call('n', null, native); Args(); _type = new(UEScriptOn.Unknown, null);
                    }
                    else throw new InvalidDataException($"token 0x{t:x2}");
                    break;
            }
            return t;
        }

        void Script()
        {
            int scriptSize = BitConverter.ToInt32(_b, _p); _p += 4;
            Put("size:" + scriptSize);
            while (_mem < scriptSize) Expr();
            if (_mem != scriptSize) throw new InvalidDataException("bytecode ran past ScriptSize");
        }

        void NoneProps() { if (!_pkg.Names[Index()].Name.Equals("None", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("tagged properties on a script export"); }

        // iNative, OperPrecedence, FunctionFlags (, RepOffset): the end of a function export.
        void FunctionTail()
        {
            ushort native = BitConverter.ToUInt16(_b, _p); byte prec = _b[_p + 2]; uint flags = BitConverter.ToUInt32(_b, _p + 3); _p += 7;
            Put($"fn:{native}:{prec}:{flags:x}");
            if ((flags & 0x40) != 0) { Put("rep:" + BitConverter.ToUInt16(_b, _p)); _p += 2; }   // FUNC_Net
        }

        // The compared form of a function export (0.4.0, author 2026-11-15: a package recompiled with the function
        // untouched is not reported). The export's bytes hold the package's own name and object indices and the source
        // position, so the raw bytes differed for every recompiled function (9 of the Unofficial Widescreen Patch's 14
        // HPMenu targets). The form: SuperField, ScriptSize, the bytecode token by token (UE1 token set, package version
        // 64-99) with every object reference as its full path and every name as its text, the function's iNative /
        // OperPrecedence / FunctionFlags (/ RepOffset), and each parameter and local in its Children/Next order (class,
        // name, ArrayDim, PropertyFlags, Category (/ RepOffset), its type's references). Left out: the function's own
        // Next, ScriptText, FriendlyName, Line, TextPos (not behaviour). Same rule, written separately, in
        // audit/mod_compat_override_expect.py (the judge of audit/mod_compat_e2e.sh O). A token stream that does not end
        // exactly at ScriptSize (references count 4 bytes in memory) throws: the caller hashes the raw bytes instead, which
        // match no pinned row, so such a function is reported. read: the bytes of another export of the package.
        public static string OfFunction(UnrealPackage pkg, UExportTableItem fn, byte[] bytes, Func<UExportTableItem, byte[]> read)
        {
            var f = new UEScriptForm(pkg, bytes);
            f.NoneProps();
            int super = f.Index(); f.Index(); f.Index(); int child = f.Index(); f.Index();   // SuperField; Next, ScriptText left out; Children; FriendlyName left out
            f._p += 8;                                                              // Line, TextPos
            f.Put("super:" + f.Path(super));
            f.Script();
            f.FunctionTail();
            if (f._p != bytes.Length) throw new InvalidDataException($"function export has {bytes.Length - f._p} trailing bytes");
            while (child != 0)                                                      // parameters and locals, Children/Next order
            {
                if (child < 0) throw new InvalidDataException("an imported function child");
                UExportTableItem e = pkg.Exports[child - 1];
                byte[] b = read(e);
                var p = new UEScriptForm(pkg, b);
                p.NoneProps(); p.Index(); child = p.Index();                            // SuperField; Next: the following one
                ushort dim = BitConverter.ToUInt16(b, p._p); uint pflags = BitConverter.ToUInt32(b, p._p + 2); p._p += 6;
                string cat = pkg.Names[p.Index()].Name;
                f._s.Append($"prop|{e.Class?.ObjectName}|{e.ObjectName}|{dim}|{pflags:x}|{cat}".ToLowerInvariant());
                if ((pflags & 0x20) != 0) { f._s.Append('|').Append(BitConverter.ToUInt16(b, p._p)); p._p += 2; }   // CPF_Net
                while (p._p < b.Length) f._s.Append('|').Append(p.Path(p.Index()));    // the type's references
                if (p._p != b.Length) throw new InvalidDataException($"property {e.ObjectName} ran past its export");
                f._s.Append('\n');
            }
            return f._s.ToString();
        }

        // ── every script declaration of a package (D-95) ────────────────────────────────────────────────────────────
        // file: the package's bytes. Each export must be read exactly to its end, else the node says Damaged: a shipped file has
        // one (the Russian HPSounds.u: the class export holds sound data), which matters only to who needs that declaration.
        public static UEScriptPackage ReadPackage(UnrealPackage pkg, byte[] file)
        {
            var into = new UEScriptPackage { File = pkg.FullPackageName, Guid = pkg.GUID };
            var full = new Dictionary<int, string>();
            for (int i = 0; i < pkg.Exports.Count; i++)
            {
                UExportTableItem e = pkg.Exports[i];
                string kind = e.Class?.ObjectName.ToString().ToLowerInvariant() ?? "class";
                if (e.SerialSize == 0 || !(kind is "function" or "state" or "struct" or "enum" or "const" or "class" || kind.EndsWith("property", StringComparison.Ordinal))) continue;
                var f = new UEScriptForm(pkg, file, e.SerialOffset, full);
                var n = f._node = new UEScriptNode { Kind = kind, Path = f.Full(i + 1), Name = e.ObjectName.ToString().ToLowerInvariant(), Package = into };
                n.Outer = n.Path.Substring(0, n.Path.Length - n.Name.Length - 1);
                try
                {
                    if (((ulong)e.ObjectFlags & 0x02000000UL) != 0) throw new InvalidDataException("a script export with a state frame");
                    f.Declaration(n, e.SerialOffset + e.SerialSize);
                }
                catch (Exception x) when (x is InvalidDataException or IndexOutOfRangeException or ArgumentException)
                { n = new UEScriptNode { Kind = kind, Path = n.Path, Name = n.Name, Outer = n.Outer, Package = into, Super = "none", Within = "", Damaged = x.Message, Calls = new(), Objects = new(), Vars = new(), Defaults = new() }; }
                into.Nodes.Add(n);
            }
            return into;
        }

        void Declaration(UEScriptNode n, int end)
        {
            if (n.Kind != "class") NoneProps();
            n.Super = Full(Index());
            Index();                                                                    // Next
            if (n.Kind is "function" or "state" or "struct" or "class")
            {
                n.Calls = new(); n.Objects = new(StringComparer.Ordinal); n.Vars = new(StringComparer.Ordinal);
                Index(); int child = Index(); Index(); _p += 8;                         // ScriptText; Children; FriendlyName; Line, TextPos
                for (var at = new UEScriptForm(_pkg, _b, 0, _full); child != 0;)
                {
                    if (child < 0) throw new InvalidDataException("an imported child");
                    n.Children.Add(Full(child));
                    at._p = _pkg.Exports[child - 1].SerialOffset; at.ChildHead(_pkg.Exports[child - 1]); child = at.Index();
                }
                Script();
                if (n.Kind == "function") { Put("super:" + n.Super); FunctionTail(); }
                if (n.Kind is "state" or "class")
                {
                    n.Probe = BitConverter.ToUInt64(_b, _p); n.Ignore = BitConverter.ToUInt64(_b, _p + 8);
                    if (n.Kind == "state") Put("labels:" + BitConverter.ToUInt16(_b, _p + 16));
                    _p += 22;                                                           // LabelTableOffset, StateFlags
                }
                if (n.Kind == "class")
                {
                    _p += 20;                                                           // ClassFlags, ClassGuid
                    for (int k = Index(); k > 0; k--) { Index(); _p += 8; }             // Dependencies
                    for (int k = Index(); k > 0; k--) Index();                          // PackageImports
                    n.Within = Full(Index()); Index();                                  // ClassWithin, ClassConfigName
                    n.Defaults = Tags();
                }
                n.Code = _s.ToString();
            }
            else if (n.Kind == "enum")
            {
                n.EnumNames = new string[Index()];
                for (int k = 0; k < n.EnumNames.Length; k++) n.EnumNames[k] = _pkg.Names[Index()].Name.ToLowerInvariant();
            }
            else if (n.Kind == "const") _p = end;                                       // a compile-time value: the code holds it already
            else
            {
                n.Dim = BitConverter.ToUInt16(_b, _p); n.Flags = BitConverter.ToUInt32(_b, _p + 4); _p += 8;
                Index();                                                                // Category
                if ((n.Flags & 0x20) != 0) _p += 2;                                     // CPF_Net: RepOffset
                var refs = new List<string>();
                while (_p < end) refs.Add(Full(Index()));
                n.Refs = refs.ToArray();
            }
            if (_p != end) throw new InvalidDataException($"read to {_p}, the export ends at {end}");
        }

        // SuperField of a child export: its Next follows.
        void ChildHead(UExportTableItem e)
        {
            if (e.Class is not null) NoneProps();
            Index();
        }

        // FPropertyTag list up to None. A struct's payload stays raw (Raw): it can hold this package's own indices.
        List<UEScriptTag> Tags()
        {
            var tags = new List<UEScriptTag>();
            while (true)
            {
                string name = _pkg.Names[Index()].Name.ToLowerInvariant();
                if (name == "none") return tags;
                byte info = _b[_p++]; int type = info & 0xf; string st = type == 10 ? _pkg.Names[Index()].Name.ToLowerInvariant() : null;
                int size = ((info >> 4) & 7) switch { 0 => 1, 1 => 2, 2 => 4, 3 => 12, 4 => 16, 5 => -1, 6 => -2, _ => -4 };
                if (size == -1) size = _b[_p++];
                else if (size == -2) { size = BitConverter.ToUInt16(_b, _p); _p += 2; }
                else if (size == -4) { size = BitConverter.ToInt32(_b, _p); _p += 4; }
                int index = 0;
                if (type != 3 && (info & 0x80) != 0)
                {
                    byte c = _b[_p];
                    if ((c & 0x80) == 0) { index = c; _p++; }
                    else if ((c & 0xc0) == 0x80) { index = ((c & 0x7f) << 8) | _b[_p + 1]; _p += 2; }
                    else { index = ((c & 0x3f) << 24) | (_b[_p + 1] << 16) | (_b[_p + 2] << 8) | _b[_p + 3]; _p += 4; }
                }
                int at = _p;
                string value = type switch
                {
                    3 => (info & 0x80) != 0 ? "true" : "false",
                    5 => Full(Index()),
                    6 => _pkg.Names[Index()].Name.ToLowerInvariant(),
                    _ => Convert.ToHexString(_b, _p, size),
                };
                _p = at + size;
                tags.Add(new(name, index, type, st, value, type is not (1 or 2 or 3 or 4 or 5 or 6 or 13)));
            }
        }
    }
}

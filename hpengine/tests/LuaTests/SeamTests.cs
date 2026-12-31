// The hook seam of the interpreter (HP1.Core/Runtime/VM/UEScriptHooks.cs), without Lua and without game files: the functions here are put
// together from tokens as the package reader would give them.
using System.Reflection;
using System.Runtime.CompilerServices;
using HP1.UEScript;
using UELib.Core;
using UELib.Flags;
using Tok = UELib.Core.UStruct.UByteCodeDecompiler;

static partial class Program
{
    /// <summary>A class with script functions, an object of it, and an interpreter. Body(...) in a function calls Log or whatever Body is.</summary>
    sealed class Script : IUENativeRegistry
    {
        const int Body = 3000, NativeFlag = 0x400, ParmFlag = 0x80, OutFlag = 0x100;
        public const int Singular = 0x20, Native = NativeFlag;
        static readonly ulong[] FunctionFlags = Map<FunctionFlag>(("Final", 1), ("Defined", 2), ("Singular", 0x20), ("Native", NativeFlag), ("Static", 0x2000));
        static readonly ulong[] PropertyFlags = Map<PropertyFlag>(("Parm", ParmFlag), ("OutParm", OutFlag), ("ReturnParm", 0x400));

        public readonly UEInterpreter Interp = new();
        public readonly UClass Class;
        public readonly UEObject Self;
        public readonly List<string> Log = new();
        /// <summary>What Body(...) does in every function. The default: logs its arguments.</summary>
        public Action<UEObject, object[]> OnBody;

        public Script(string name = "Thing")
        {
            HP1.Core.UEClassRegistry.Shared ??= new HP1.Core.UEClassRegistry();
            Interp.Natives = this;
            Class = new UClass { Name = new UName(name) };
            Self = new UEObject { Class = Class, Interp = Interp };
            OnBody = (_, args) => Log.Add("body " + string.Join(",", args.Select(a => a ?? "none")));
        }

        static ulong[] Map<T>(params (string Name, int Bit)[] flags) where T : struct, Enum
        {
            var map = new ulong[Enum.GetValues<T>().Max(v => Convert.ToInt32(v)) + 1];
            foreach (var (name, bit) in flags) map[Convert.ToInt32(Enum.Parse<T>(name))] = (ulong)bit;
            return map;
        }

        static void SetHidden(object o, string property, object value)
        {
            for (var type = o.GetType(); type != null; type = type.BaseType)
                if (type.GetProperty(property, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly) is { SetMethod: not null } p)
                {
                    p.SetValue(o, value);
                    return;
                }
            throw new MissingMemberException(o.GetType().Name, property);
        }

        /// <summary>An int property: "a", for a parameter "(a", for an out parameter "&amp;a".</summary>
        static UIntProperty Property(string text)
        {
            int flags = text[0] switch { '(' => ParmFlag, '&' => ParmFlag | OutFlag, _ => 0 };
            return new UIntProperty { Name = new UName(text.TrimStart('(', '&')), ArrayDim = 1, PropertyFlags = new((ulong)flags, PropertyFlags),
                DeserializationState = UObject.ObjectState.Deserialized };
        }

        /// <summary>Adds a function. The body gets its properties by name.</summary>
        public UFunction Add(string name, string properties, Func<Func<string, Tok.Token>, IEnumerable<Tok.Token>> body, int flags = 0, UClass owner = null)
        {
            var fields = properties.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Property).ToArray();
            for (int i = 1; i < fields.Length; i++) fields[i - 1].NextField = fields[i];
            var fn = new UFunction { Name = new UName(name), Outer = owner ?? Class, FunctionFlags = new((ulong)flags | 2, FunctionFlags), DeserializationState = UObject.ObjectState.Deserialized };
            if (fields.Length > 0) SetHidden(fn, "Children", fields[0]);
            Tok.Token Local(string variable)
            {
                var token = new Tok.LocalVariableToken();
                SetHidden(token, "Object", fields.Single(f => f.Name.ToString() == variable));
                return token;
            }
            var tokens = body(Local).Append(new Tok.EndOfScriptToken()).ToList();
            for (int i = 0; i < tokens.Count; i++) (tokens[i].Position, tokens[i].Size) = (i, 1);
            fn.ByteCodeManager = (Tok)RuntimeHelpers.GetUninitializedObject(typeof(Tok));   // its constructor asks for a package
            SetHidden(fn.ByteCodeManager, "DeserializedTokens", tokens);
            var to = owner ?? Class;
            fn.NextField = (UField)typeof(UStruct).GetProperty("Children", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).GetValue(to);
            SetHidden(to, "Children", fn);
            return fn;
        }

        public static IEnumerable<Tok.Token> CallBody(params Tok.Token[] args)
            => args.Prepend(new Tok.NativeFunctionToken { NativeItem = new UELib.NativeTableItem { Name = "Body", ByteToken = Body } }).Append(new Tok.EndFunctionParmsToken());
        public static IEnumerable<Tok.Token> Call(UFunction fn, params Tok.Token[] args) => args.Prepend(new Tok.FinalFunctionToken { Function = fn }).Append(new Tok.EndFunctionParmsToken());
        public static IEnumerable<Tok.Token> Let(Tok.Token to, Tok.Token value) => new[] { new Tok.LetToken(), to, value };
        public static IEnumerable<Tok.Token> Return(Tok.Token value = null) => new[] { new Tok.ReturnToken(), value ?? new Tok.NothingToken() };
        public static Tok.Token Instance(string name)
        {
            var token = new Tok.InstanceVariableToken();
            SetHidden(token, "Object", Property(name));
            return token;
        }
        public static Tok.Token Int(int value) => new Tok.IntConstToken { Value = value };

        /// <summary>int name(int a, out int b) { Body(a, b); b = 7; return a; }</summary>
        public UFunction Usual(string name = "Usual", int flags = 0) => Add(name, "(a &b", v => CallBody(v("a"), v("b")).Concat(Let(v("b"), Int(7))).Concat(Return(v("a"))), flags);
        public UFunction Empty(string name, string properties = "") => Add(name, properties, _ => Return());

        /// <summary>The log since the last call of this, joined with |.</summary>
        public string Take()
        {
            string log = string.Join("|", Log);
            Log.Clear();
            return log;
        }

        public string Run(UFunction fn, params object[] args)
        {
            object result = Interp.Invoke(Self, fn, args);
            return $"{Take()} -> {result ?? "none"} ({string.Join(",", args)})";
        }

        UENativeFn IUENativeRegistry.FnByIndex(int index) => index != Body ? null : (_, frame, args) =>
        {
            OnBody(frame.Object, Array.ConvertAll(args, a => a.ToObject()));
            return default;
        };
        UENativeFn IUENativeRegistry.FnByName(string name) => null;
        UENativeHandler IUENativeRegistry.GetByIndex(int index) => null;
        UENativeHandler IUENativeRegistry.GetByName(string name) => null;
        string IUENativeRegistry.NameOfIndex(int index) => null;
        void IUENativeRegistry.OnUnknownNative(int index, string name, string context) => throw new InvalidOperationException($"no native {index} {name}: {context}");
    }

    static void Is(string name, string got, string expected) => Check(name, got == expected, $"expected {expected}, got {got}");

    static void SeamCalls()
    {
        var s = new Script();
        var fn = s.Usual();
        // Through bytecode, with a variable for the out parameter: a compiled call and a final call as Super makes it.
        var caller = s.Add("Caller", "x", v => Script.Let(v("x"), Script.Int(1)).Concat(Script.Call(fn, Script.Int(5), v("x"))).Concat(Script.CallBody(v("x"))).Concat(Script.Return(v("x"))));
        Is("no hook", s.Run(fn, 3, 4), "body 3,4 -> 3 (3,7)");
        Is("no hook, from bytecode", s.Run(caller), "body 5,1|body 7 -> 7 ()");
        Check("no hook is set", !UEScriptHooks.Has(fn));

        void Hook(UEScriptHooks.Hook hook) => UEScriptHooks.Set(fn, hook);
        Hook((interp, self, f, args, original) =>
        {
            s.Log.Add($"hook {ReferenceEquals(interp, s.Interp) && ReferenceEquals(self, s.Self) && ReferenceEquals(f, fn)} {string.Join(",", args)}");
            object result = original();
            s.Log.Add($"after {result} {string.Join(",", args)}");
            return result;
        });
        Check("a hook is set", UEScriptHooks.Has(fn) && !UEScriptHooks.Has(caller) && !UEScriptHooks.Has(null));
        Is("a hook around", s.Run(fn, 3, 4), "hook True 3,4|body 3,4|after 3 3,7 -> 3 (3,7)");
        Is("a hook around, from bytecode", s.Run(caller), "hook True 5,1|body 5,1|after 5 5,7|body 7 -> 7 ()");
        Hook((_, _, _, _, _) => null);
        Is("the body is left out", s.Run(fn, 3, 4), " -> none (3,4)");
        Is("the body is left out, from bytecode", s.Run(caller), "body 1 -> 1 ()");
        Hook((_, _, _, args, _) => { args[1] = 9; return 8; });
        Is("an out parameter and a result of the hook", s.Run(fn, 3, 4), " -> 8 (3,9)");
        Is("an out parameter of the hook, from bytecode", s.Run(caller), "body 9 -> 9 ()");
        UEScriptHooks.Set(fn, (_, _, _, _, _) => 8, wanted: self => self != s.Self);
        Is("a hook that does not want this object", s.Run(fn, 3, 4) + s.Run(caller), "body 3,4 -> 3 (3,7)body 5,1|body 7 -> 7 ()");
        Hook((_, _, _, args, original) => { args[0] = 30; args[1] = 40; original(); args[1] = (int)args[1] + 1; return 1; });
        Is("changed arguments", s.Run(fn, 3, 4), "body 30,40 -> 1 (3,8)");
        Is("changed arguments, from bytecode", s.Run(caller), "body 30,40|body 8 -> 8 ()");
        Hook((_, _, _, args, original) => { original(); args[0] = 6; return original(); });
        Is("the body twice", s.Run(fn, 3, 4), "body 3,4|body 6,7 -> 6 (3,7)");

        object[] kept = null;
        Func<object> late = null;
        Hook((_, _, _, args, original) => { (kept, late) = (args, original); return original(); });
        Is("a hook that keeps what it got", s.Run(caller), "body 5,1|body 7 -> 7 ()");
        Is("a hook that keeps what it got, again", s.Run(caller), "body 5,1|body 7 -> 7 ()");
        Is("the arguments are the hook's own", string.Join(",", kept ?? new object[0]), "5,7");
        Check("original after the hook has returned", Throws<InvalidOperationException>(() => late()));
        Is("and nothing ran", s.Take(), "");

        UEScriptHooks.Clear(fn);
        Check("no hook is set any more", !UEScriptHooks.Has(fn));
        Is("after Clear", s.Run(fn, 3, 4), "body 3,4 -> 3 (3,7)");
        Is("after Clear, from bytecode", s.Run(caller), "body 5,1|body 7 -> 7 ()");
        UEScriptHooks.Clear(fn);
        UEScriptHooks.Clear(null);

        var native = s.Add("Native", "", _ => Script.Return(), Script.Native);
        Check("a native has no hook", Throws<ArgumentException>(() => UEScriptHooks.Set(native, (_, _, _, _, _) => null)) && !UEScriptHooks.Has(native));
        Check("nothing to hook", Throws<ArgumentNullException>(() => UEScriptHooks.Set(null, (_, _, _, _, _) => null)) && Throws<ArgumentNullException>(() => UEScriptHooks.Set(fn, null)));

        // What a script leaves out: the hook gets nothing for it, and a value for a left out out parameter goes nowhere.
        var leaves = s.Add("Leaves", "x", v => Script.Let(v("x"), Script.Int(1)).Concat(Script.Call(fn, new Tok.NothingToken(), new Tok.NothingToken())).Concat(Script.Return(v("x"))));
        Hook((_, _, _, args, original) => { s.Log.Add("hook " + string.Join(",", args.Select(a => a ?? "none"))); original(); args[1] = 9; return null; });
        Is("skipped arguments", s.Run(leaves), "hook none,none|body none,none -> 1 ()");
        UEScriptHooks.Clear(fn);
    }

    /// <summary>HPEngine's own body for a function, until the result is disposed.</summary>
    static IDisposable Replace(UFunction fn, UEPortScriptOverrides.Handler body)
        => (IDisposable)typeof(UEPortScriptOverrides).GetMethod("OverrideForTest", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, new object[] { fn, body });
}

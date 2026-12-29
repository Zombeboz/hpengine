using System;
using System.Collections.Generic;
using System.Linq;
using UELib.Core;

namespace HP1.UEScript
{
    // NOT ORIGINAL (Lua): the one place where outside code can stand in for a script function or wrap it. It is a layer around
    // everything a call does, HPEngine's own replacements (UEPortScriptOverrides) included. Without a hook nothing changes.
    //
    // A hook runs where the function's body would: not for a disabled event and not for a singular function inside itself.
    // Not covered: natives, whose bytecode calls do not pass InvokeV, state code, and BridgeMethods.
    // Set and Clear belong to the game-logic thread, at any time, also inside a hook: a call under way keeps what it started with.
    public static class UEScriptHooks
    {
        /// <summary>
        /// args are the hook's own, as many as the caller gave. A new value in an out parameter's place reaches the caller. The result is
        /// the function's, null for the zero of its type. original() runs the function with what args holds then, puts the out
        /// parameters into args and returns the result. It may be called any number of times, but only until the hook returns.
        /// Nothing is converted: results and new values must have the .NET type of the parameter (int, float, byte, bool, ...). A number from
        /// Lua is a double and has to be converted first. Structures and arrays are copied on the way in and out.
        /// Nothing here stops a hook that calls its own function without end.
        /// </summary>
        public delegate object Hook(UEInterpreter interp, UEObject self, UFunction fn, object[] args, Func<object> original);

        static readonly Dictionary<UFunction, (Hook Hook, Func<UEObject, bool> Wanted)> Hooks = new(UERefComparer<UFunction>.Instance);

        /// <summary>
        /// One hook per function: this one takes the place of an earlier one. fn is the declaration, not another package's import stub of it:
        /// calls through a stub reach the declaration.
        /// wanted: asked before each call with its object, or null for all calls. After a false the call costs almost what it does without a hook.
        /// </summary>
        public static void Set(UFunction fn, Hook hook, Func<UEObject, bool> wanted = null)
        {
            if (fn is null) throw new ArgumentNullException(nameof(fn));
            if (hook is null) throw new ArgumentNullException(nameof(hook));
            if (fn.FunctionFlags.HasFlag(UELib.Flags.FunctionFlag.Native)) throw new ArgumentException($"{fn.Name} is native: script calls to it do not come here", nameof(fn));
            if (UEInterpreter.LoadTokens(fn).Count == 0) throw new ArgumentException($"{fn.Name} has no code: an import stub, not the declaration", nameof(fn));
            Hooks[fn] = (hook, wanted);
            UEInterpreter.HooksChanged(true);
        }

        public static void Clear(UFunction fn)
        {
            if (fn is not null && Hooks.Remove(fn)) UEInterpreter.HooksChanged(Hooks.Count > 0);
        }

        public static bool Has(UFunction fn) => fn is not null && Hooks.ContainsKey(fn);

        [ThreadStatic] static int _running;
        /// <summary>Whether a call that has a hook is under way, also while the function itself runs.</summary>
        public static bool Running => _running > 0;
        internal static void Enter() => _running++;
        internal static void Leave() => _running--;

        internal static Hook Find(UFunction fn, UEObject self)
            => Hooks.TryGetValue(fn, out var entry) && entry.Wanted?.Invoke(self) != false ? entry.Hook : null;

        /// <summary>The classes of a map go with its level; loading it again makes new ones. A hook would keep the old ones in memory.</summary>
        internal static void ForgetReleasedClasses(HashSet<UClass> released)
        {
            foreach (UFunction fn in Hooks.Keys.Where(fn => released.Contains(ClassOf(fn))).ToList()) Clear(fn);

            static UClass ClassOf(UObject o)
            {
                while (o is not (null or UClass)) o = o.Outer;   // a state's function: its Outer is the state
                return (UClass)o;
            }
        }
    }

    public partial class UEInterpreter
    {
        // What InvokeV reads: whether there is any hook, and the memo's sign to ask again. Here and not in UEScriptHooks, so that
        // reading them never checks for a static constructor.
        static bool _anyHook;
        static int _hookVersion;
        /// <summary>The function whose next InvokeV is a hook's original().</summary>
        [ThreadStatic] static UFunction _hookBypass;

        internal static void HooksChanged(bool any)
        {
            _anyHook = any;
            _hookVersion++;
        }

        /// <summary>For places that skip a function because its body is empty: with a hook there is something to run.</summary>
        internal static bool HasHook(UFunction fn) => _anyHook && UEScriptHooks.Has(fn);

        /// <summary>The hook for this call of a function that has one, or null: the call goes on as if there were none.</summary>
        static UEScriptHooks.Hook HookFor(UEObject self, UFunction fn, FnMemo memo, CallPlan plan)
        {
            if (ReferenceEquals(_hookBypass, fn)) { _hookBypass = null; return null; }
            if (ReferenceEquals(_portBypass, fn)) return null;   // HPEngine's own replacement calls the shipped body
            if (self is not null && (!IsProbing(self, memo.ProbeBit(fn, out int bit), bit) || plan.Singular && self.InSingularFunction)) return null;
            return UEScriptHooks.Find(fn, self);
        }

        UEVal InvokeHook(UEObject self, UFunction fn, ParamDesc parameters, UEVal[] args, UEScriptHooks.Hook hook)
        {
            var own = new object[args.Length];   // not from the pool: a hook may keep it
            for (int i = 0; i < own.Length; i++) own[i] = UEValue.CopyValue(args[i]).ToObject();   // by value, as BindParams
            bool running = true;
            object result;
            UEScriptHooks.Enter();
            try
            {
                result = hook(this, self, fn, own, () => running ? InvokeOriginal(self, fn, parameters, own)
                    : throw new InvalidOperationException($"{fn.Name}: original() was called after its hook had ended"));
            }
            finally
            {
                running = false;
                UEScriptHooks.Leave();
            }
            for (int i = 0; i < Math.Min(own.Length, parameters.IsOut.Length); i++)
                if (parameters.IsOut[i]) args[i] = UEVal.FromObject(UEValue.CopyValue(own[i]));
            return UEVal.FromObject(UEValue.CopyValue(result));
        }

        object InvokeOriginal(UEObject self, UFunction fn, ParamDesc parameters, object[] args)
        {
            var vals = Array.ConvertAll(args, a => UEVal.FromObject(UEValue.CopyValue(a)));   // HPEngine's own body may edit a structure in place
            // Without a hook by now (the hook cleared it) nobody would take the bypass, and a later call would.
            if (UEScriptHooks.Has(fn)) _hookBypass = fn;
            UEVal result;
            try { result = InvokeV(self, fn, vals); }
            finally { _hookBypass = null; }
            for (int i = 0; i < Math.Min(args.Length, parameters.IsOut.Length); i++)
                if (parameters.IsOut[i]) args[i] = vals[i].ToObject();
            return UEValue.CopyValue(result).ToObject();   // `return DrawColor;` gives the actor's own structure
        }
    }
}

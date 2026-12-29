using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Threading.Tasks;
using HP1.UEScript;
using global::Lua;
using global::Lua.Platforms;
using global::Lua.Runtime;

namespace HPEngine.Lua
{
    /// <summary>A Lua function held by the host. Only the sandbox that made it can call it.</summary>
    public sealed class LuaFn
    {
        internal readonly LuaSandbox Owner;

        /// <summary>Null once the sandbox is closed, so that a handle the host still holds keeps nothing alive.</summary>
        internal LuaFunction Function;

        internal LuaFn(LuaSandbox owner, LuaFunction function) { Owner = owner; Function = function; }
    }

    /// <summary>
    /// One restricted Lua state for one mod. This is a security boundary: mods come from strangers. A script cannot reach files
    /// (except its own .lua files, through require), processes, the network (except through hp.http, see HttpClientHost) or any .NET object, and is
    /// stopped when it breaks a limit. Use from one thread only.
    ///
    /// How a script is stopped: the library calls <see cref="_hook"/> every few instructions, and every library function starts
    /// with <see cref="Check"/>. Check throws an OperationCanceledException, the one kind pcall and coroutine.resume let through. A call
    /// that ends before its next check is tested when it returns.
    /// Single operations that could run or allocate too much between two checks are bounded on their own: see LuaLibrary.cs and
    /// CodeRewriter.cs.
    ///
    /// The C# stack: Lua functions and metamethods run in one loop, so only library functions (.. is one, see CodeRewriter.cs) and host
    /// functions nest C# calls. At most <see cref="MaxCalls"/> can be inside each other, and each of them
    /// first checks that enough stack is left. The library suspends a coroutine as a chain of async calls and later runs the rest of the
    /// whole chain inside the resume. CoroutineYield therefore allows only one such call (pcall or xpcall) in a suspended coroutine: the
    /// chain has a fixed length, whatever the script does, and <see cref="HasStack"/> before each resume leaves room for it.
    ///
    /// Values: nil, booleans, numbers (double), strings and <see cref="LuaFn"/> pass both ways; a Lua table reaches the host as the
    /// library's LuaTable. A <see cref="ScriptValue"/> passes both ways, but only in the sandbox it was made for. The host may also pass
    /// any number type, Func&lt;object[], object[]&gt; (a function), and IDictionary&lt;string, object&gt; and object[] (copied to a
    /// table). Anything else is refused.
    /// </summary>
    public sealed partial class LuaSandbox : IDisposable
    {
        /// <summary>Instructions between two checks. Low enough that the slowest instructions (copying a full stack of arguments) stay in bounds.</summary>
        const int NormalInterval = 30;
        /// <summary>From this length on, single instructions on a string (hashing, converting to a number) take long enough to check after each one.</summary>
        const int BigString = 1 << 16;
        /// <summary>Lua to host to Lua calls inside each other.</summary>
        const int MaxNesting = 64;
        /// <summary>
        /// Library and host calls inside each other. Each level lets an error pass through several C# exceptions, and the time for that grows
        /// faster than the depth: 2600 levels on an 8 MB stack took 14 seconds, and nothing can interrupt it.
        /// </summary>
        const int MaxCalls = 100;
        /// <summary>
        /// Lua functions inside each other. An error builds a trace of all of them again at every library call it passes: with 15,000 and
        /// MaxCalls together that took up to half a second.
        /// </summary>
        const int MaxLuaCalls = 5000;
        /// <summary>
        /// Stack left for a resume or a host function: this many blocks of 64 KB, on top of the 128 KB that
        /// TryEnsureSufficientExecutionStack asks for.
        /// </summary>
        const int StackBlocks = 4;

        sealed class LimitReached : OperationCanceledException
        {
            public LimitReached(string message) : base(message) { }
        }

        readonly LuaLimits _limits;
        LuaState _state;
        readonly LuaFunction _hook;
        /// <summary>One Lua thread per nesting level, so that an inner call cannot disturb the stack of the outer one.</summary>
        readonly LuaState[] _threads = new LuaState[MaxNesting];
        /// <summary>The handles the host still holds, as a weak set: the values are not used.</summary>
        readonly ConditionalWeakTable<LuaFn, object> _handles = new();
        int _interval = NormalInterval;
        int _depth, _calls;
        int _threadId;
        string _limitReached;
        /// <summary>Why no script may run in this sandbox any more.</summary>
        string _closed;
        bool _ready, _disposed;

        /// <summary>Bytes allocated while this sandbox was running, since its creation and since the last forced collection. Kept by MemoryGuard.</summary>
        internal long Allocated, AllocatedSinceCollection;

        /// <summary>
        /// What this sandbox has used in the outermost callback numbered Callback, up to the last switch. Kept by MemoryGuard. The pause
        /// is the part of the time that was garbage collection.
        /// </summary>
        internal long Callback, CallbackBytes;
        /// <summary>The callback in which it has had its MemoryGuard.Uncharged work.</summary>
        internal long HadUncharged = -1;
        internal TimeSpan CallbackTime, CallbackPause;
        /// <summary>All the time it has run so far, without garbage collection: LuaHost.ReportTime.</summary>
        internal TimeSpan Spent;

        /// <summary>Gets the lines of print. Null: they go to the console.</summary>
        public Action<string> Output { get; set; }

        /// <summary>Gets the exceptions of host functions that were not meant for scripts. Those see no detail of them.</summary>
        internal Action<Exception> Fault { get; set; }

        /// <summary>No script can run in it any more.</summary>
        internal bool IsClosed => _closed != null;

        /// <summary>Whether the code is valid Lua. Runs nothing.</summary>
        internal bool Compiles(string code)
        {
            try { Compile(code, "check"); return true; }
            catch (Exception) { return false; }
        }

        public LuaSandbox(string modDir, LuaLimits limits)
        {
            _limits = limits;
            _modDir = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(modDir));
            // No file system and no standard input/output: a library function that slipped through would find nothing to use.
            _state = LuaState.Create(new LuaPlatform(null, new SystemOsEnvironment(), null, TimeProvider.System));
            _state.MaxCallDepth = MaxLuaCalls;
            _hook = new LuaFunction("limits", (ctx, _) => { Check(); return default; });
            OpenLibraries();
            _ready = true;
            MemoryGuard.Add(this);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Close("stopped: the mod was unloaded");
        }

        /// <summary>Ends the sandbox for good: no script runs in it any more, and what its scripts kept can be freed.</summary>
        internal void Close(string reason)
        {
            _closed ??= reason;
            MemoryGuard.Remove(this);
            if (_depth > 0) return;   // it is running: Check ends that, and Invoke comes back here
            if (_state == null) return;
            _state = null;
            _loaded = null;
            foreach (var (handle, _) in _handles) handle.Function = null;
            Array.Clear(_threads);
            MemoryGuard.ClearLibraryPools();
        }

        void ThrowIfClosed()
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_closed != null) throw new LuaScriptException(_closed, _closed, isLimit: true);
        }

        public void SetGlobal(string name, object value)
        {
            ThrowIfClosed();
            _state.Environment[name] = ToLua(value);
        }

        /// <summary>Runs a file of the mod folder.</summary>
        public object[] RunFile(string relativePath)
        {
            ArgumentNullException.ThrowIfNull(relativePath);
            ThrowIfClosed();
            string name = relativePath.Replace('\\', '/');
            string text;
            try { text = ReadModFile(name); }
            catch (Exception e) { throw new LuaScriptException(e.Message, e.Message); }
            return RunString(text, name);
        }

        /// <summary>Runs code. chunk is the name shown in error messages.</summary>
        public object[] RunString(string code, string chunk)
        {
            ArgumentNullException.ThrowIfNull(code);
            ThrowIfClosed();
            LuaClosure main;
            try { main = Compile(code, chunk); }
            catch (Exception e) { throw new LuaScriptException(e.Message, e.Message); }
            return Invoke(main, Array.Empty<object>());
        }

        public object[] Call(LuaFn fn, params object[] args)
        {
            ArgumentNullException.ThrowIfNull(fn);
            ThrowIfClosed();
            return Invoke(FunctionOf(fn), args ?? Array.Empty<object>());
        }

        LuaFunction FunctionOf(LuaFn fn)
            => fn.Owner == this ? fn.Function : throw new ArgumentException("the function belongs to another sandbox");

        /// <summary>Only a LuaScriptException leaves this, or an exception about what the host itself passed or did.</summary>
        object[] Invoke(LuaFunction function, object[] args)
        {
            var values = Array.ConvertAll(args, ToLua);
            if (_depth > 0 && Environment.CurrentManagedThreadId != _threadId) throw new InvalidOperationException("the sandbox is running on another thread");
            if (_depth == MaxNesting || !HasStack(StackBlocks))
                throw new LuaScriptException("stack overflow (Lua and the game call each other too deeply)", "stack overflow");
            object[] results = null;
            LuaScriptException failure = null;
            if (_depth == 0) StartCounters();
            _depth++;
            var outer = MemoryGuard.Switch(this, enters: _depth == 1);
            try
            {
                using var guard = UEModGuard.Enter();   // the one place where scripts run. Inside: whatever it throws, the rest is put back
                var thread = _threads[_depth - 1] ??= _state.CreateThread();
                Watch(thread);
                var call = thread.CallAsync(function, values);
                if (!call.IsCompleted)
                {
                    // Something may still go on with it later, outside any limit: from now on Check refuses everything.
                    _closed ??= "stopped: a call did not finish; the mod must be loaded again";
                    throw new LimitReached(_closed);
                }
                results = ToHost(call.GetAwaiter().GetResult());
            }
            // Thrown below: a throw inside a catch block keeps the stack of the failed call until someone catches it.
            catch (Exception e)
            {
                _threads[_depth - 1] = null;   // it may still hold frames of the failed call
                failure = ToScriptException(e);
            }
            finally
            {
                // The call may have ended before a check ran. Test what it used while its time and memory are still being counted.
                if (_ready && _limitReached == null && Overrun() is string reason) _limitReached = "stopped: " + reason;
                if (_limitReached != null && !(failure?.Message == _limitReached))
                {
                    results = null;
                    failure = new LuaScriptException(_limitReached, failure == null ? _limitReached : _limitReached + "\n" + failure.Trace, isLimit: true);
                }
                MemoryGuard.Switch(outer);
                _depth--;
                if (_depth == 0) _limitReached = null;
            }
            if (_depth == 0)
            {
                MemoryGuard.AfterCallback(_limits.HeapGrowth);
                if (_closed != null)
                {
                    Close(_closed);
                    // Without the results of the script: they could keep its memory.
                    throw new LuaScriptException(_closed, failure?.Trace ?? _closed, isLimit: true);
                }
            }
            return failure == null ? results : throw failure;
        }

        /// <summary>
        /// Runs work of the game that this mod has to answer for, within the limits of its scripts. They cannot interrupt it: it is over them
        /// when it ends.
        /// </summary>
        internal void RunCharged(Action work)
        {
            ExceptionDispatchInfo fault = null;
            var outer = MemoryGuard.Switch(this, enters: _depth == 0);
            try { work(); }
            catch (Exception e) { fault = ExceptionDispatchInfo.Capture(e); }
            string over = Overrun();
            MemoryGuard.Switch(outer);
            if (over != null) throw new LuaScriptException("stopped: " + over, $"stopped: {over}, in a function of the game with arguments of this mod", isLimit: true);
            fault?.Throw();
        }

        void StartCounters()
        {
            _threadId = Environment.CurrentManagedThreadId;
            _limitReached = null;
        }

        /// <summary>
        /// Whether there is stack for a larger piece of work. Takes the blocks as stack space of its own and asks again at the bottom:
        /// .NET has no portable way to ask for more than its fixed minimum.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining), SkipLocalsInit]
        static unsafe bool HasStack(int blocks)
        {
            if (!RuntimeHelpers.TryEnsureSufficientExecutionStack()) return false;
            if (blocks == 0) return true;
            byte* block = stackalloc byte[64 << 10];
            bool enough = HasStack(blocks - 1);
            System.Threading.Volatile.Write(ref *block, 0);   // keeps the block in use until here
            return enough;
        }

        LuaScriptException ToScriptException(Exception e)
        {
            string message = _limitReached ?? _closed, trace = null;
            bool isLimit = message != null;
            try
            {
                message ??= e is LuaRuntimeException ? WithoutLibraryName(e.Message) : e.Message;
                trace = e switch
                {
                    LuaRuntimeException r => r.LuaTraceback?.ToString(),
                    LuaCanceledException c => c.LuaTraceback?.ToString(),
                    _ => null,
                };
            }
            catch (Exception inner) { message ??= inner.Message; }   // the library builds these texts from the script's values
            return new LuaScriptException(message, trace == null ? message : message + "\n" + trace, isLimit);
        }

        static string WithoutLibraryName(string message)
        {
            const string prefix = "Lua-CSharp: ";
            return message.StartsWith(prefix, StringComparison.Ordinal) ? message.Substring(prefix.Length) : message;
        }

        // ---- limits ----

        void Watch(LuaState state) => state.SetHook(_hook, "", _interval);

        /// <summary>
        /// Ends the callback if it is over a limit. Once over, every later check ends it too, even if host code swallowed the exception.
        /// Lua code that somehow runs outside a callback or on another thread is refused, because no limit would apply to it.
        /// </summary>
        void Check()
        {
            if (!_ready) return;   // the first script in the constructor pays for compiling the interpreter: not limited
            if (_depth == 0 || Environment.CurrentManagedThreadId != _threadId) throw new LimitReached("stopped: running outside its callback");
            if (_limitReached != null || _closed != null) throw new LimitReached(_limitReached ?? _closed);
            if (Overrun() is string reason) Stop(reason);
        }

        /// <summary>The limit that the running sandbox is over, or null.</summary>
        string Overrun()
        {
            var elapsed = CallbackTime + Stopwatch.GetElapsedTime(MemoryGuard.SinceTime, MemoryGuard.Now());
            // Garbage collections stop the game too, and may be caused by it. Those the script causes are bounded by the memory limit.
            if (elapsed.TotalMilliseconds > _limits.CallbackMs && (elapsed - CallbackPause - (MemoryGuard.Paused() - MemoryGuard.SincePause)).TotalMilliseconds > _limits.CallbackMs)
                return $"ran longer than {_limits.CallbackMs} ms";
            if (CallbackBytes + GC.GetAllocatedBytesForCurrentThread() - MemoryGuard.SinceBytes > _limits.CallbackBytes)
                return $"allocated more than {_limits.CallbackBytes >> 20} MB";
            return null;
        }

        void Stop(string reason)
        {
            _limitReached = "stopped: " + reason;
            throw new LimitReached(_limitReached);
        }

        /// <summary>To call before making a string of this length.</summary>
        void CheckString(LuaState state, long length)
        {
            if (length > _limits.MaxString) Stop($"made a string longer than {_limits.MaxString >> 20} MB");
            if (length < BigString || _interval == 1) return;
            _interval = 1;
            Watch(state);
        }

        // ---- values ----

        internal LuaValue ToLua(object value)
        {
            switch (value)
            {
                case null: return LuaValue.Nil;
                case bool b: return b;
                case string s:
                    if (s.Length > _limits.MaxString) throw new CommandException("the string is too long for Lua");
                    if (s.Length >= BigString) _interval = 1;
                    return s;
                case double or float or int or uint or long or ulong or short or ushort or byte or sbyte: return Convert.ToDouble(value);
                case LuaFn fn: return FunctionOf(fn);
                case LuaTable table: return table;
                case ScriptValue v when v.Owner == this: return new LuaValue(v);
                case Func<object[], object[]> function: return HostFunction(function);
                case IDictionary<string, object> entries:
                    var copy = new LuaTable();
                    foreach (var (k, v) in entries) copy[k] = ToLua(v);
                    return copy;
                case object[] items:
                    var list = new LuaTable(items.Length, 0);
                    for (int i = 0; i < items.Length; i++) list[i + 1] = ToLua(items[i]);
                    return list;
                default: throw new ArgumentException($"a {value.GetType().Name} cannot be passed to Lua");
            }
        }

        /// <summary>A text for a table that the host makes itself.</summary>
        internal LuaValue Text(string text) => ToLua(text);

        object[] ToHost(ReadOnlySpan<LuaValue> values)
        {
            var result = new object[values.Length];
            for (int i = 0; i < values.Length; i++) result[i] = ToHost(values[i]);
            return result;
        }

        internal object ToHost(LuaValue value)
        {
            switch (value.Type)
            {
                case LuaValueType.Nil: return null;
                case LuaValueType.Boolean: return value.Read<bool>();
                case LuaValueType.Number: return value.Read<double>();
                case LuaValueType.String: return value.Read<string>();
                case LuaValueType.Table: return value.Read<LuaTable>();
                case LuaValueType.UserData: return value.Read<ILuaUserData>();   // a ScriptValue: scripts can get no other
                case LuaValueType.Function: return Handle(value.Read<LuaFunction>());
                default: throw new CommandException($"a {(value.Type == LuaValueType.Thread ? "coroutine" : value.TypeToString())} cannot be passed to the game");
            }
        }

        /// <summary>
        /// A metatable for script values. Scripts cannot reach it: getmetatable gives them the kind, a string, and setmetatable takes only tables.
        /// </summary>
        internal LuaTable NewMetatable(string kind, params (string Event, Func<object[], object[]> Function)[] events)
        {
            var metatable = new LuaTable { ["__metatable"] = kind };
            foreach (var (name, function) in events) metatable[name] = HostFunction(function);
            return metatable;
        }

        /// <summary>A function of the host as a script function that stays the same one.</summary>
        internal LuaFn NewFunction(Func<object[], object[]> function) => Handle(HostFunction(function));

        LuaFn Handle(LuaFunction function)
        {
            var fn = new LuaFn(this, function);
            _handles.Add(fn, null);
            return fn;
        }

        internal IEnumerable<(object Key, object Value)> Fields(LuaTable table)
        {
            foreach (var (key, value) in table)
                if (value.Type != LuaValueType.Nil) yield return (ToHost(key), ToHost(value));
        }

        /// <summary>The values at 1, 2, 3 and so on, null where one is missing. what: the start of an error message.</summary>
        internal object[] ToList(string what, LuaTable table, int max)
        {
            var items = new List<object>();
            foreach (var (key, value) in table)
            {
                if (value.Type == LuaValueType.Nil) continue;
                if (!key.TryRead(out double at) || at < 1 || at != Math.Floor(at)) throw new CommandException($"{what}: a list has only the keys 1, 2, 3 and so on");
                if (at > max) throw new CommandException($"{what}: the list is too long");
                while (items.Count < at) items.Add(null);
                items[(int)at - 1] = ToHost(value);
            }
            return items.ToArray();
        }

        LuaFunction HostFunction(Func<object[], object[]> function) => new("host", (ctx, _) =>
        {
            Check();
            // The game's own code does not check the stack.
            if (_calls >= MaxCalls || !HasStack(StackBlocks)) throw new LuaRuntimeException(ctx.State, "stack overflow", 1);
            LuaValue[] results = null;
            Exception failure = null;
            _calls++;
            try { results = Array.ConvertAll(function(ToHost(ctx.Arguments)) ?? Array.Empty<object>(), ToLua); }
            catch (Exception e) { failure = e; }
            _calls--;
            Check();   // a limit broken by an inner call ends this one too
            // An inner script error already names its line.
            if (failure is LuaScriptException) throw new LuaRuntimeException(ctx.State, failure.Message, 0);
            if (failure is CommandException) throw new LuaRuntimeException(ctx.State, failure.Message, 1);
            if (failure != null)
            {
                Fault?.Invoke(failure);
                throw new LuaRuntimeException(ctx.State, "a command failed inside the game", 1);
            }
            if (_interval == 1) Watch(ctx.State);   // the inner call may have met a big string
            return new ValueTask<int>(ctx.Return(results));
        });
    }
}

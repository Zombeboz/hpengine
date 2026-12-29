using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using global::Lua;
using global::Lua.Runtime;
using global::Lua.Standard;

namespace HPEngine.Lua
{
    /// <summary>
    /// The functions scripts can use. The list is a whitelist: nothing of the library is visible unless it is named here. Functions
    /// that could run or allocate without bound in a single call are replaced; the rest are the library's, each behind a check.
    /// </summary>
    public sealed partial class LuaSandbox
    {
        /// <summary>Source size and branch count. The compiler cannot be interrupted, and its time grows with the square of the branches.</summary>
        const int MaxSourceBytes = 1 << 20, MaxBranches = 8000;
        /// <summary>Values one call may return (table.unpack, string.byte).</summary>
        const int MaxResults = 100_000;
        const int MaxDateFormat = 256;

        static readonly Regex Branches = new(@"\b(?:and|or|elseif|break|goto)\b|::", RegexOptions.CultureInvariant);

        readonly string _modDir;
        /// <summary>Results of require by path. Not visible to scripts.</summary>
        LuaTable _loaded = new();
        readonly HashSet<string> _loading = new(StringComparer.OrdinalIgnoreCase);
        LuaFunction _toString, _format, _less, _sort, _pcall, _xpcall;
        Random _random = new();

        delegate ValueTask<int> Body(LuaFunctionExecutionContext ctx, CancellationToken cancel);

        void OpenLibraries()
        {
            var env = _state.Environment;
            _state.OpenStringLibrary();   // also gives strings their metatable
            var strings = env["string"].Read<LuaTable>();
            strings.Clear();
            env.Clear();

            var basic = BasicLibrary.Instance;
            env["_G"] = env;
            env["_VERSION"] = "Lua 5.2";
            Add(env, "assert", basic.Assert);
            Add(env, "error", basic.Error);
            Add(env, "getmetatable", basic.GetMetatable);
            Add(env, "ipairs", basic.IPairs);
            Add(env, "next", basic.Next);
            Add(env, "pairs", basic.Pairs);
            Add(env, "pcall", basic.PCall);
            Add(env, "rawequal", basic.RawEqual);
            Add(env, "rawget", basic.RawGet);
            Add(env, "rawlen", basic.RawLen);
            Add(env, "rawset", basic.RawSet);
            Add(env, "select", basic.Select);
            Add(env, "setmetatable", basic.SetMetatable);
            Add(env, "tonumber", basic.ToNumber);
            Add(env, "tostring", basic.ToString);
            Add(env, "type", basic.Type);
            Add(env, "xpcall", basic.XPCall);
            Add(env, "collectgarbage", CollectGarbage);
            Add(env, "print", Print);
            Add(env, "require", Require);
            _toString = env["tostring"].Read<LuaFunction>();
            _pcall = env["pcall"].Read<LuaFunction>();
            _xpcall = env["xpcall"].Read<LuaFunction>();

            var str = StringLibrary.Instance;
            env["string"] = strings;
            Add(strings, "byte", (ctx, cancel) => { CheckByteRange(ctx); return str.Byte(ctx, cancel); });
            Add(strings, "char", str.Char);
            Add(strings, "find", (ctx, _) => new(Find(ctx, "find")));
            Add(strings, "format", Format);
            Add(strings, "gmatch", GMatch);
            Add(strings, "gsub", GSub);
            Add(strings, "len", str.Len);
            Add(strings, "lower", str.Lower);
            Add(strings, "match", (ctx, _) => new(Find(ctx, "match")));
            Add(strings, "rep", Rep);
            Add(strings, "reverse", str.Reverse);
            Add(strings, "sub", str.Sub);
            Add(strings, "upper", str.Upper);
            _format = Checked("format", str.Format);

            var tables = NewLibrary("table");
            var tab = TableLibrary.Instance;
            Add(tables, "concat", TableConcat);
            Add(tables, "insert", TableInsert);
            Add(tables, "pack", tab.Pack);
            Add(tables, "remove", TableRemove);
            Add(tables, "sort", Sort);
            Add(tables, "unpack", TableUnpack);
            _less = Checked("compare", Less);
            _sort = Checked("sort", tab.Sort);

            var maths = NewLibrary("math");
            var math = MathematicsLibrary.Instance;
            maths["pi"] = Math.PI;
            maths["huge"] = double.PositiveInfinity;
            foreach (var (name, body) in new (string, Body)[]
            {
                ("abs", math.Abs), ("acos", math.Acos), ("asin", math.Asin), ("atan", math.Atan), ("atan2", math.Atan2), ("ceil", math.Ceil), ("cos", math.Cos),
                ("cosh", math.Cosh), ("deg", math.Deg), ("exp", math.Exp), ("floor", math.Floor), ("fmod", math.Fmod), ("frexp", math.Frexp), ("ldexp", math.Ldexp),
                ("log", math.Log), ("max", math.Max), ("min", math.Min), ("modf", math.Modf), ("pow", math.Pow), ("rad", math.Rad), ("sin", math.Sin),
                ("sinh", math.Sinh), ("sqrt", math.Sqrt), ("tan", math.Tan), ("tanh", math.Tanh),
                // The library keeps its generator as a userdata global: these do not.
                ("random", RandomNumber), ("randomseed", RandomSeed),
            })
                Add(maths, name, body);

            var oss = NewLibrary("os");
            var os = OperatingSystemLibrary.Instance;
            Add(oss, "clock", os.Clock);
            Add(oss, "time", os.Time);
            Add(oss, "date", (ctx, cancel) =>
            {
                if (ctx.HasArgument(0) && ctx.GetArgument(0).TryRead(out string format) && format.Length > MaxDateFormat)
                    throw BadArgument(ctx.State, 1, "date", "format too long");
                return os.Date(ctx, cancel);
            });

            var coroutines = NewLibrary("coroutine");
            var co = CoroutineLibrary.Instance;
            Add(coroutines, "create", CoroutineCreate);
            Add(coroutines, "resume", CoroutineResume);
            Add(coroutines, "running", co.Running);
            Add(coroutines, "status", co.Status);
            Add(coroutines, "yield", CoroutineYield);
            // wrap is made from our create and resume, so that wrapped coroutines are watched too. yield never tail-calls the library's yield, which
            // fails when resumed after a tail call. Strings get the usual metatable, with the string table as __index (the library uses a function).
            // Running this here also warms up the interpreter.
            const string Prelude = "local create, resume, yield, error = ... "
                + "local function results(ok, ...) if ok then return ... end error((...), 0) end local function all(...) return ... end "
                + "getmetatable('').__index = string "
                + "return function(...) return all(yield(...)) end, "
                + "function(f) local c = create(f) return function(...) return results(resume(c, ...)) end end";
            var made = Invoke(Compile(Prelude, "coroutine"),
                new[] { ToHost(coroutines["create"]), ToHost(coroutines["resume"]), ToHost(coroutines["yield"]), ToHost(env["error"]) });
            coroutines["yield"] = ToLua(made[0]);
            coroutines["wrap"] = ToLua(made[1]);

            LuaTable NewLibrary(string name)
            {
                var table = new LuaTable();
                env[name] = table;
                return table;
            }
        }

        void Add(LuaTable library, string name, Body body) => library[name] = Checked(name, body);

        /// <summary>A library function that first checks the limits and the C# stack, and whose .NET errors become plain Lua errors.</summary>
        LuaFunction Checked(string name, Body body) => new(name, (ctx, cancel) =>
        {
            Check();
            if (_calls >= MaxCalls || !RuntimeHelpers.TryEnsureSufficientExecutionStack()) throw new LuaRuntimeException(ctx.State, "stack overflow", 1);
            ValueTask<int> result;
            _calls++;   // calls on the C# stack now: a suspended call has left it
            try { result = body(ctx, cancel); }
            catch (Exception e) when (!IsLuaError(e)) { throw LuaError(ctx.State, name, e); }
            finally { _calls--; }
            return result.IsCompletedSuccessfully ? result : Finish(ctx.State, name, result);
        });

        static async ValueTask<int> Finish(LuaState state, string name, ValueTask<int> result)
        {
            try { return await result; }
            catch (Exception e) when (!IsLuaError(e)) { throw LuaError(state, name, e); }
        }

        static bool IsLuaError(Exception e) => e is LuaRuntimeException or OperationCanceledException or LuaStackOverflowException;

        static LuaRuntimeException LuaError(LuaState state, string name, Exception e) => new(state, $"bad argument to '{name}' ({e.Message})", 1);

        // ---- arguments ----

        static LuaRuntimeException BadArgument(LuaState state, int number, string function, string problem)
            => new(state, $"bad argument #{number} to '{function}' ({problem})", 1);

        static LuaRuntimeException WrongType(LuaFunctionExecutionContext ctx, int number, string function, string expected)
            => BadArgument(ctx.State, number, function,
                $"{expected} expected, got {(ctx.HasArgument(number - 1) ? ctx.GetArgument(number - 1).TypeToString() : "no value")}");

        static string StringArgument(LuaFunctionExecutionContext ctx, int number, string function)
        {
            var value = ctx.HasArgument(number - 1) ? ctx.GetArgument(number - 1) : LuaValue.Nil;
            if (value.Type == LuaValueType.String) return value.Read<string>();
            return value.Type == LuaValueType.Number ? value.ToString() : throw WrongType(ctx, number, function, "string");
        }

        static double NumberArgument(LuaFunctionExecutionContext ctx, int number, string function, double? missing = null)
        {
            var value = ctx.HasArgument(number - 1) ? ctx.GetArgument(number - 1) : LuaValue.Nil;
            if (value.Type == LuaValueType.Nil && missing is double m) return m;
            return value.TryRead(out double d) ? d : throw WrongType(ctx, number, function, "number");
        }

        static double IntegerArgument(LuaFunctionExecutionContext ctx, int number, string function, double? missing = null)
        {
            double d = NumberArgument(ctx, number, function, missing);
            return double.IsFinite(d) ? Math.Floor(d) : throw BadArgument(ctx.State, number, function, "number has no integer representation");
        }

        static LuaTable TableArgument(LuaFunctionExecutionContext ctx, int number, string function)
            => ctx.HasArgument(number - 1) && ctx.GetArgument(number - 1).TryRead(out LuaTable t) ? t : throw WrongType(ctx, number, function, "table");

        /// <summary>A string position as an index from 0: negative ones count from the end.</summary>
        static double StringIndex(double position, int length) => position > 0 ? position - 1 : position == 0 ? 0 : Math.Max(length + position, 0);

        // ---- basic ----

        ValueTask<int> CollectGarbage(LuaFunctionExecutionContext ctx, CancellationToken cancel)
        {
            // A real collection would stop the game for as long as the script likes.
            bool count = ctx.HasArgument(0) && ctx.GetArgument(0).TryRead(out string option) && option == "count";
            return new(ctx.Return(count ? GC.GetTotalMemory(false) / 1024.0 : 0));
        }

        async ValueTask<int> Print(LuaFunctionExecutionContext ctx, CancellationToken cancel)
        {
            var line = new StringBuilder();
            for (int i = 0; i < ctx.ArgumentCount; i++)
            {
                string text = await Text(ctx.State, ctx.GetArgument(i), cancel);
                CheckString(ctx.State, (long)line.Length + text.Length + 1);
                line.Append(i > 0 ? "\t" : "").Append(text);
            }
            if (Output != null) Output(line.ToString());
            else Console.WriteLine(line);
            return ctx.Return();
        }

        async ValueTask<string> Text(LuaState state, LuaValue value, CancellationToken cancel)
            => value.Type == LuaValueType.String ? value.Read<string>() : (await state.CallAsync(_toString, new[] { value }, cancel))[0].ToString();

        ValueTask<int> RandomNumber(LuaFunctionExecutionContext ctx, CancellationToken cancel)
        {
            double r = _random.NextDouble();
            if (ctx.ArgumentCount == 0) return new(ctx.Return(r));
            double low = 1, high = IntegerArgument(ctx, 1, "random");
            if (ctx.ArgumentCount > 1) (low, high) = (high, IntegerArgument(ctx, 2, "random"));
            if (low > high) throw BadArgument(ctx.State, ctx.ArgumentCount == 1 ? 1 : 2, "random", "interval is empty");
            return new(ctx.Return(Math.Floor(r * (high - low + 1)) + low));
        }

        ValueTask<int> RandomSeed(LuaFunctionExecutionContext ctx, CancellationToken cancel)
        {
            _random = new Random(NumberArgument(ctx, 1, "randomseed").GetHashCode());
            return new(ctx.Return());
        }

        // ---- coroutines ----

        ValueTask<int> CoroutineCreate(LuaFunctionExecutionContext ctx, CancellationToken cancel)
        {
            if (!ctx.HasArgument(0) || !ctx.GetArgument(0).TryRead(out LuaFunction body)) throw WrongType(ctx, 1, "create", "function");
            var coroutine = ctx.State.CreateCoroutine(body, true);
            Watch(coroutine);   // the hook is per coroutine
            return new(ctx.Return(coroutine));
        }

        /// <summary>
        /// Refuses to suspend a coroutine unless its calls are Lua functions called by Lua code, with at most one pcall or xpcall between them.
        /// See the class comment: this is what bounds the stack a resume needs.
        /// </summary>
        ValueTask<int> CoroutineYield(LuaFunctionExecutionContext ctx, CancellationToken cancel)
        {
            var frames = ctx.State.GetCallStackFrames();
            int protectedCalls = 0;
            bool allowed = true;
            for (int i = 0; ctx.State.IsCoroutine && allowed && i < frames.Length; i++)
            {
                // The instruction that made the call: anything but a call means a metamethod or an iterator. A tail call keeps the one of its caller.
                if (i > 0 && frames[i - 1].Function is LuaClosure caller)
                    allowed = caller.Proto.Code[frames[i].CallerInstructionIndex].OpCode is OpCode.Call or OpCode.TailCall;
                bool self = i == frames.Length - 1;
                if (frames[i].Function is LuaClosure || self) continue;
                allowed &= (frames[i].Function == _pcall || frames[i].Function == _xpcall) && ++protectedCalls == 1;
            }
            if (!allowed)
                throw new LuaRuntimeException(ctx.State, "cannot yield here: only one pcall or xpcall may be between coroutine.yield and the start of "
                    + "the coroutine, and no other library function, metamethod or iterator", 2);
            return CoroutineLibrary.Instance.Yield(ctx, cancel);
        }

        ValueTask<int> CoroutineResume(LuaFunctionExecutionContext ctx, CancellationToken cancel)
        {
            if (!HasStack(StackBlocks)) throw new LuaRuntimeException(ctx.State, "stack overflow", 1);
            // Once a big string exists every coroutine needs the short interval, whichever of them made it.
            if (_interval == 1 && ctx.HasArgument(0) && ctx.GetArgument(0).TryRead(out LuaState target)) Watch(target);
            var result = CoroutineLibrary.Instance.Resume(ctx, cancel);
            if (_interval == 1) Watch(ctx.State);
            return result;
        }

        // ---- strings ----

        LuaFunction ConcatFunction(int distance, int count) => Checked("concat", (ctx, cancel) =>
        {
            var operands = ctx.State.Stack.AsSpan().Slice(ctx.FrameBase - distance, count);
            var parts = new string[count];
            long length = 0;
            for (int i = 0; i < count; i++)
            {
                if (operands[i].Type is not (LuaValueType.String or LuaValueType.Number)) return ConcatOther(ctx, operands.ToArray(), cancel);
                parts[i] = operands[i].ToString();
                length += parts[i].Length;
            }
            CheckString(ctx.State, length);
            return new(ctx.Return(string.Concat(parts)));
        });

        /// <summary>Two at a time from the right, as Lua does, for operands with a metamethod. The library raises the error if there is none.</summary>
        async ValueTask<int> ConcatOther(LuaFunctionExecutionContext ctx, LuaValue[] operands, CancellationToken cancel)
        {
            var result = operands[^1];
            for (int i = operands.Length - 2; i >= 0; i--)
            {
                Check();
                if (operands[i].TryRead(out string left) && result.TryRead(out string right)) CheckString(ctx.State, (long)left.Length + right.Length);
                result = await ctx.State.ConcatAsync(new[] { operands[i], result }, cancel);
            }
            return ctx.Return(result);
        }

        void CheckByteRange(LuaFunctionExecutionContext ctx)
        {
            int length = StringArgument(ctx, 1, "byte").Length;
            double first = IntegerArgument(ctx, 2, "byte", 1), last = IntegerArgument(ctx, 3, "byte", first);
            double from = StringIndex(first, length), to = Math.Min(last < 0 ? length + last : last - 1, length - 1);
            if (to - from + 1 > MaxResults) throw new LuaRuntimeException(ctx.State, "too many results to 'byte'", 1);
        }

        ValueTask<int> Rep(LuaFunctionExecutionContext ctx, CancellationToken cancel)
        {
            string s = StringArgument(ctx, 1, "rep");
            string separator = ctx.HasArgument(2) && ctx.GetArgument(2).Type != LuaValueType.Nil ? StringArgument(ctx, 3, "rep") : "";
            double n = IntegerArgument(ctx, 2, "rep");
            if (n <= 0 || s.Length + separator.Length == 0) return new(ctx.Return(""));
            double length = s.Length * n + separator.Length * (n - 1);
            CheckString(ctx.State, length > long.MaxValue / 2 ? long.MaxValue : (long)length);
            if (length == 0) return new(ctx.Return(""));
            return new(ctx.Return(string.Create((int)length, (s, separator), static (all, parts) =>
            {
                // Write "s" + separator once, then keep doubling what is there; the last copy is cut off at the end of s.
                int unit = parts.s.Length + parts.separator.Length;
                parts.s.CopyTo(all);
                if (all.Length > parts.s.Length) parts.separator.CopyTo(all[parts.s.Length..]);
                for (int done = unit; done < all.Length; done *= 2) all[..Math.Min(done, all.Length - done)].CopyTo(all[done..]);
            })));
        }

        /// <summary>The library's format, once the size of its result is known to be in bounds. Widths are at most 99 there.</summary>
        async ValueTask<int> Format(LuaFunctionExecutionContext ctx, CancellationToken cancel)
        {
            var args = ctx.Arguments.ToArray();
            long length = 0;
            for (int i = 0; i < args.Length; i++)
            {
                // Run __tostring here, so that its result is counted.
                if (args[i].TryRead(out LuaTable table) && table.Metatable != null && table.Metatable["__tostring"].Type != LuaValueType.Nil)
                    args[i] = await Text(ctx.State, args[i], cancel);
                if (args[i].TryRead(out string s)) length += s.Length;
                CheckString(ctx.State, length);
            }
            var result = await ctx.State.CallAsync(_format, args, cancel);
            CheckString(ctx.State, result[0].Read<string>().Length);   // %q can make it up to four times longer
            return ctx.Return(result[0]);
        }

        /// <summary>string.find and string.match.</summary>
        int Find(LuaFunctionExecutionContext ctx, string function)
        {
            string s = StringArgument(ctx, 1, function), p = StringArgument(ctx, 2, function);
            double from = StringIndex(IntegerArgument(ctx, 3, function, 1), s.Length);
            if (from > s.Length) return ctx.Return(LuaValue.Nil);
            bool find = function == "find";
            var pattern = new LuaPattern(ctx.State, s, p, Check);
            if (find && (ctx.HasArgument(3) && ctx.GetArgument(3).ToBoolean() || p.AsSpan().IndexOfAny("^$*+?.([%-") < 0))
            {
                int at = pattern.FindPlain((int)from);
                return at < 0 ? ctx.Return(LuaValue.Nil) : ctx.Return(at + 1, at + p.Length);
            }
            bool anchor = p.StartsWith('^');
            for (int start = (int)from; start <= s.Length; start++)
            {
                int end = pattern.MatchAt(start, anchor ? 1 : 0);
                if (end >= 0)
                {
                    var captures = pattern.Captures(start, end, wholeIfNone: !find);
                    return ctx.Return(find ? captures.Prepend(end).Prepend(start + 1).ToArray() : captures);
                }
                if (anchor) break;
            }
            return ctx.Return(LuaValue.Nil);
        }

        ValueTask<int> GMatch(LuaFunctionExecutionContext ctx, CancellationToken cancel)
        {
            string s = StringArgument(ctx, 1, "gmatch"), p = StringArgument(ctx, 2, "gmatch");
            int next = 0;
            return new(ctx.Return(new LuaFunction("gmatch", (inner, _) =>
            {
                Check();
                var pattern = new LuaPattern(inner.State, s, p, Check);
                for (int start = next; start <= s.Length; start++)
                {
                    int end = pattern.MatchAt(start);
                    if (end < 0) continue;
                    next = end == start ? end + 1 : end;
                    return new(inner.Return(pattern.Captures(start, end, wholeIfNone: true)));
                }
                next = s.Length + 1;
                return new(inner.Return(LuaValue.Nil));
            })));
        }

        async ValueTask<int> GSub(LuaFunctionExecutionContext ctx, CancellationToken cancel)
        {
            var state = ctx.State;
            string s = StringArgument(ctx, 1, "gsub"), p = StringArgument(ctx, 2, "gsub");
            var replacement = ctx.HasArgument(2) ? ctx.GetArgument(2) : LuaValue.Nil;
            if (replacement.Type is not (LuaValueType.String or LuaValueType.Number or LuaValueType.Table or LuaValueType.Function))
                throw WrongType(ctx, 3, "gsub", "string/function/table");
            double max = NumberArgument(ctx, 4, "gsub", double.PositiveInfinity);
            string template = replacement.Type is LuaValueType.String or LuaValueType.Number ? replacement.ToString() : null;
            bool anchor = p.StartsWith('^');
            var pattern = new LuaPattern(state, s, p, Check);
            var result = new StringBuilder();
            int at = 0, count = 0;
            while (count < max)
            {
                int end = pattern.MatchAt(at, anchor ? 1 : 0);
                if (end >= 0)
                {
                    count++;
                    if (template != null) Expand(state, pattern, template, s, at, end, result);
                    else
                    {
                        var first = pattern.Capture(0, at, end);
                        var value = replacement.Type == LuaValueType.Table
                            ? await state.GetTableAsync(replacement, first, cancel)
                            : (await state.CallAsync(replacement, pattern.Captures(at, end, wholeIfNone: true), cancel)).FirstOrDefault();
                        if (value.Type is LuaValueType.String or LuaValueType.Number) Append(state, result, value.ToString());
                        else if (value.ToBoolean()) throw new LuaRuntimeException(state, $"invalid replacement value (a {value.TypeToString()})", 1);
                        else Append(state, result, s.AsSpan(at, end - at));
                    }
                }
                if (end > at) at = end;
                else if (at < s.Length) result.Append(s[at++]);
                else break;
                if (anchor) break;
            }
            if (at < s.Length) Append(state, result, s.AsSpan(at));
            CheckString(state, result.Length);
            return ctx.Return(result.ToString(), count);
        }

        /// <summary>Appends a replacement string with its %0 to %9 filled in.</summary>
        void Expand(LuaState state, LuaPattern pattern, string template, string s, int start, int end, StringBuilder result)
        {
            for (int i = 0; i < template.Length;)
            {
                int escape = template.IndexOf('%', i);
                if (escape < 0) escape = template.Length;
                Append(state, result, template.AsSpan(i, escape - i));
                if (escape == template.Length) return;
                char c = escape + 1 < template.Length ? template[escape + 1] : '\0';
                if (c == '%') Append(state, result, "%");
                else if (c == '0') Append(state, result, s.AsSpan(start, end - start));
                else if (char.IsAsciiDigit(c)) Append(state, result, pattern.Capture(c - '1', start, end).ToString());
                else throw new LuaRuntimeException(state, "invalid use of '%' in replacement string", 1);
                i = escape + 2;
            }
        }

        void Append(LuaState state, StringBuilder result, ReadOnlySpan<char> text)
        {
            CheckString(state, (long)result.Length + text.Length);
            Check();
            result.Append(text);
        }

        // ---- tables ----

        // These use the table's real length. The library asks __len, and would believe any number it returns.

        ValueTask<int> TableInsert(LuaFunctionExecutionContext ctx, CancellationToken cancel)
        {
            var table = TableArgument(ctx, 1, "insert");
            int length = table.ArrayLength;
            if (ctx.ArgumentCount is not (2 or 3)) throw new LuaRuntimeException(ctx.State, "wrong number of arguments to 'insert'", 1);
            if (ctx.ArgumentCount == 2)
            {
                table[length + 1] = ctx.GetArgument(1);
                return new(ctx.Return());
            }
            double at = IntegerArgument(ctx, 2, "insert");
            if (at < 1 || at > length + 1) throw BadArgument(ctx.State, 2, "insert", "position out of bounds");
            if (at == length + 1) table[at] = ctx.GetArgument(2);
            else table.Insert((int)at, ctx.GetArgument(2));
            return new(ctx.Return());
        }

        ValueTask<int> TableRemove(LuaFunctionExecutionContext ctx, CancellationToken cancel)
        {
            var table = TableArgument(ctx, 1, "remove");
            int length = table.ArrayLength;
            double at = IntegerArgument(ctx, 2, "remove", length);
            if (ctx.ArgumentCount > 1 && length + 1 != at && (at < 1 || at > length + 1)) throw BadArgument(ctx.State, 2, "remove", "position out of bounds");
            if (at >= 1 && at <= length) return new(ctx.Return(table.RemoveAt((int)at)));
            var value = table[at];
            table[at] = LuaValue.Nil;
            return new(ctx.Return(value));
        }

        ValueTask<int> TableUnpack(LuaFunctionExecutionContext ctx, CancellationToken cancel)
        {
            var table = TableArgument(ctx, 1, "unpack");
            double first = IntegerArgument(ctx, 2, "unpack", 1), last = IntegerArgument(ctx, 3, "unpack", table.ArrayLength);
            if (last - first + 1 > MaxResults) throw new LuaRuntimeException(ctx.State, "too many results to unpack", 1);
            var values = new LuaValue[Math.Max((int)(last - first + 1), 0)];
            for (int i = 0; i < values.Length; i++) values[i] = table[first + i];
            return new(ctx.Return(values));
        }

        ValueTask<int> TableConcat(LuaFunctionExecutionContext ctx, CancellationToken cancel)
        {
            var table = TableArgument(ctx, 1, "concat");
            string separator = ctx.HasArgument(1) && ctx.GetArgument(1).Type != LuaValueType.Nil ? StringArgument(ctx, 2, "concat") : "";
            double first = IntegerArgument(ctx, 3, "concat", 1), last = IntegerArgument(ctx, 4, "concat", table.ArrayLength);
            var result = new StringBuilder();
            for (double i = first; i <= last; i++)
            {
                var value = table[i];
                if (value.Type is not (LuaValueType.String or LuaValueType.Number))
                    throw new LuaRuntimeException(ctx.State, $"invalid value ({value.TypeToString()}) at index {i} in table for 'concat'", 1);
                if (i > first) Append(ctx.State, result, separator);
                Append(ctx.State, result, value.ToString());
            }
            return new(ctx.Return(result.ToString()));
        }

        /// <summary>
        /// The library's sort, always with a comparison function: comparisons are where it can be stopped. A table with a metatable is
        /// sorted as a plain copy, so that the library sees its real length.
        /// </summary>
        async ValueTask<int> Sort(LuaFunctionExecutionContext ctx, CancellationToken cancel)
        {
            var table = TableArgument(ctx, 1, "sort");
            var less = ctx.ArgumentCount > 1 ? ctx.GetArgument(1) : LuaValue.Nil;
            if (less.Type == LuaValueType.Nil) less = _less;
            else if (less.Type != LuaValueType.Function) throw WrongType(ctx, 2, "sort", "function");
            int length = table.ArrayLength;
            var sorted = table;
            if (table.Metatable != null)
            {
                sorted = new LuaTable(length, 0);
                for (int i = 1; i <= length; i++) sorted[i] = table[i];
            }
            await ctx.State.CallAsync(_sort, new[] { sorted, less }, cancel);
            for (int i = 1; sorted != table && i <= length; i++) table[i] = sorted[i];
            return ctx.Return();
        }

        async ValueTask<int> Less(LuaFunctionExecutionContext ctx, CancellationToken cancel)
            => ctx.Return(await ctx.State.LessThanAsync(ctx.GetArgument(0), ctx.GetArgument(1), cancel));

        // ---- source files ----

        LuaClosure Compile(string code, string name)
        {
            string problem = code.Length > MaxSourceBytes ? "the file is too large"
                : code.StartsWith('\u001b') ? "compiled Lua is not allowed"
                : Branches.Count(code) > MaxBranches ? "too many branches (and, or, elseif, break, goto) in one file" : null;
            if (problem != null) throw new LuaCompileException(name, new global::Lua.CodeAnalysis.SourcePosition(1, 0), 0, problem, null);
            if (code.Length >= BigString) _interval = 1;   // it may hold a string that long
            var compiled = _state.Load(code, "@" + name, _state.Environment);
            return new LuaClosure(_state, CodeRewriter.Apply(compiled.Proto, ConcatFunction), _state.Environment);
        }

        string ReadModFile(string name) => ModFiles.Read(_modDir, name, MaxSourceBytes);

        /// <summary>require("file") or require("folder/file"): runs a .lua file of this mod once and returns its result. A dot may stand for the slash.</summary>
        async ValueTask<int> Require(LuaFunctionExecutionContext ctx, CancellationToken cancel)
        {
            string module = StringArgument(ctx, 1, "require"), name = module.Replace('.', '/') + ".lua", key = name.ToLowerInvariant();
            if (_loaded[key].Type != LuaValueType.Nil) return ctx.Return(_loaded[key]);
            if (!_loading.Add(name)) throw new LuaRuntimeException(ctx.State, $"loop in require: '{module}' is still being loaded", 1);
            try
            {
                LuaClosure main;
                try { main = Compile(ReadModFile(name), name); }
                catch (LuaCompileException e) { throw new LuaRuntimeException(ctx.State, e.Message, 0); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    throw new LuaRuntimeException(ctx.State, $"module '{module}' not found: {e.Message}", 1);
                }
                Check();
                var results = await ctx.State.CallAsync(main, new LuaValue[] { module }, cancel);
                var value = results.Length > 0 && results[0].Type != LuaValueType.Nil ? results[0] : true;
                _loaded[key] = value;
                return ctx.Return(value);
            }
            finally { _loading.Remove(name); }
        }
    }
}

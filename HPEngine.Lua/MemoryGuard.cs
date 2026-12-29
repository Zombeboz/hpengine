using System;
using System.Collections.Generic;
using System.Diagnostics;
using global::Lua;
using global::Lua.Platforms;
using global::Lua.Standard;

namespace HPEngine.Lua
{
    /// <summary>
    /// Charges time and allocation to the sandbox that is running, for the limits per callback (LuaSandbox.Check) and for this guard.
    ///
    /// The limits per callback do not stop a script from keeping a little more each time until the process is out of memory. .NET cannot
    /// tell how much one mod keeps, so this watches the managed heap of the whole process. When it has grown too much, the sandbox that has
    /// allocated the most is closed. Every sandbox runs on the game-logic thread, so nothing here is locked.
    /// </summary>
    static class MemoryGuard
    {
        const string Reason = "stopped: the game is using too much memory";
        /// <summary>What all sandboxes must allocate after a trip over the limit before the next one counts.</summary>
        const long BytesBetweenTrips = 256L << 20;
        /// <summary>A forced collection can take a second or more, so a mod must not be able to cause them often.</summary>
        const long MsBetweenCollections = 30_000;

        static readonly List<WeakReference<LuaSandbox>> Live = new();
        static long _baseline = -1, _untilNext, _lastCollection = long.MinValue / 2, _closedAtGc = -1;
        static LuaSandbox _running;
        /// <summary>The number of the outermost callback, one that starts while no sandbox is running, and the highest one so far.</summary>
        static long _callback, _lastCallback;

        // Where the running sandbox's share, not yet charged, began.
        internal static long SinceBytes { get; private set; }
        internal static long SinceTime { get; private set; }
        internal static TimeSpan SincePause { get; private set; }

        /// <summary>The time that tests let pass, in the unit of Stopwatch, or less than 0: the real one.</summary>
        internal static long TestTime = -1;
        /// <summary>The clock of the limits per callback, and the part of its time that was garbage collection.</summary>
        internal static long Now() => TestTime < 0 ? Stopwatch.GetTimestamp() : TestTime;
        internal static TimeSpan Paused() => TestTime < 0 ? GC.GetTotalPauseDuration() : TimeSpan.Zero;

        /// <summary>Milliseconds, for the time between collections. Tests replace it.</summary>
        internal static Func<long> Clock = () => Environment.TickCount64;
        internal static int ForcedCollections { get; private set; }

        public static void Add(LuaSandbox sandbox)
        {
            if (_baseline < 0) _baseline = GC.GetTotalMemory(false);
            Live.RemoveAll(w => !w.TryGetTarget(out _));
            Live.Add(new WeakReference<LuaSandbox>(sandbox));
        }

        public static void Remove(LuaSandbox sandbox) => Live.RemoveAll(w => !w.TryGetTarget(out var s) || s == sandbox);

        /// <summary>
        /// To call when a sandbox starts running, at any depth, and with the returned one when it ends. What was allocated and how long it
        /// took since the last switch is charged to the sandbox that was running, so mods that call each other through the game each pay for
        /// their own. A sandbox's totals for the limits start again with each outermost callback, not with each call into it: one that is
        /// called many times from inside another's callback adds them all up. enters: it was not running yet, at any depth.
        /// </summary>
        public static LuaSandbox Switch(LuaSandbox next, bool enters = false)
        {
            long bytes = GC.GetAllocatedBytesForCurrentThread(), time = Now();
            var pause = Paused();
            var last = _running;
            if (last != null)
            {
                long allocated = bytes - SinceBytes;
                last.Allocated += allocated;
                last.AllocatedSinceCollection += allocated;
                last.CallbackBytes += allocated;
                var took = Stopwatch.GetElapsedTime(SinceTime, time);
                last.CallbackTime += took;
                last.CallbackPause += pause - SincePause;
                last.Spent += took - (pause - SincePause);
                _untilNext -= allocated;
            }
            else _callback = ++_lastCallback;
            if (enters && next.Callback != _callback)
            {
                next.Callback = _callback;
                next.CallbackBytes = 0;
                next.CallbackTime = next.CallbackPause = TimeSpan.Zero;
            }
            _running = next;
            SinceBytes = bytes;
            SinceTime = time;
            SincePause = pause;
            return last;
        }

        /// <summary>
        /// Runs work of the engine that counts for no sandbox, as garbage collections do not: storing a level. Only the first of each
        /// sandbox in an outermost callback: a script that stores the level again and again would otherwise stop the game without reaching a limit.
        /// </summary>
        public static void Uncharged(Action work)
        {
            if (_running == null || _running.HadUncharged == _running.Callback)
            {
                work();
                return;
            }
            _running.HadUncharged = _running.Callback;
            // Not Switch(null): the script would start a new callback after it, with all of its time and memory again.
            Switch(_running);
            try { work(); }
            finally
            {
                SinceBytes = GC.GetAllocatedBytesForCurrentThread();
                SinceTime = Now();
                SincePause = Paused();
            }
        }

        /// <summary>The sandbox that is charged now, or null: the game itself is running.</summary>
        public static LuaSandbox Running => _running;

        /// <summary>
        /// Charges work inside a sandbox to another one, or to none, until it ends: a function of the game that would have run without the
        /// script too. With none it is the game's own, so sandboxes that start in it do so in outermost callbacks of their own. Those that
        /// are waiting for the work go on adding to their totals, also when they are called in it.
        /// </summary>
        public static void Charge(LuaSandbox payer, Action work)
        {
            long callback = _callback;
            var outer = Switch(payer);
            try { work(); }
            finally
            {
                Switch(outer);
                _callback = callback;
            }
        }

        /// <summary>
        /// Takes the present heap as what the game needs. To call after each level load, so that game data loaded later is not held
        /// against mods.
        /// </summary>
        public static void ResetBaseline()
        {
            Collect();
            _baseline = GC.GetTotalMemory(false);
        }

        public static void AfterCallback(long heapGrowth)
        {
            if (_untilNext > 0 || !IsOver()) return;
            // What a closed sandbox kept is still there until a full collection has started after that. Nobody else is to blame for it.
            long lastFull = Math.Max(GC.GetGCMemoryInfo(GCKind.FullBlocking).Index, GC.GetGCMemoryInfo(GCKind.Background).Index);
            bool collect = Clock() - _lastCollection >= MsBetweenCollections;
            if (!collect && lastFull <= _closedAtGc) return;
            _untilNext = BytesBetweenTrips;
            if (collect)
            {
                Collect();
                if (IsOver()) CloseGreediest(s => s.Allocated);
            }
            else
            {
                // Over again so soon: a mod that keeps a lot and makes much garbage would otherwise stop the game for a collection each time.
                CloseGreediest(s => s.AllocatedSinceCollection);
                _lastCollection = Clock();
            }

            bool IsOver() => GC.GetTotalMemory(false) - _baseline > heapGrowth;
        }

        static void Collect()
        {
            GC.Collect();
            ForcedCollections++;
            _lastCollection = Clock();
            foreach (var w in Live)
                if (w.TryGetTarget(out var s)) s.AllocatedSinceCollection = 0;
        }

        static void CloseGreediest(Func<LuaSandbox, long> allocated)
        {
            LuaSandbox greediest = null;
            foreach (var w in Live)
                if (w.TryGetTarget(out var s) && (greediest == null || allocated(s) > allocated(greediest))) greediest = s;
            greediest?.Close(Reason);
            _closedAtGc = GC.CollectionCount(0);   // counts every collection, like Index
        }

        /// <summary>
        /// LuaCSharp 0.5.8 keeps up to 64 used execution contexts and coroutine stacks for reuse without clearing them, and through them all
        /// memory of the last states that ran. Takes more than 64 of each at once in an empty state, which replaces what they point to.
        /// </summary>
        public static void ClearLibraryPools()
        {
            using var empty = LuaState.Create(new LuaPlatform(null, new SystemOsEnvironment(), null, TimeProvider.System));
            empty.OpenBasicLibrary();
            empty.OpenCoroutineLibrary();
            const string Use = "local all = {} for i = 1, 70 do all[i] = coroutine.create(function() local x = coroutine.yield() end) coroutine.resume(all[i]) end "
                + "for i = 1, 70 do coroutine.resume(all[i]) end";
            empty.DoStringAsync(Use, "@clear").GetAwaiter().GetResult();
        }
    }
}

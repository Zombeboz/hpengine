#if IOS
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Foundation;
using UIKit;
using HPEngine.Input;

namespace HPEngine
{
    static unsafe partial class Program
    {
        static string[] iosArgs;

        static int RunIos(string[] args)
        {
            string framework = Path.Combine(NSBundle.MainBundle.BundlePath, "Frameworks", "SDL3.framework", "SDL3");
            nint sdl = NativeLibrary.Load(framework);
            NativeLibrary.SetDllImportResolver(typeof(SDL.SDL3).Assembly,
                (name, _, _) => name == "SDL3" ? sdl : 0);
            // The .NET iOS host passes Main no arguments; the launch arguments (Xcode scheme, devicectl) are in NSProcessInfo.
            iosArgs = args.Length > 0 ? args : NSProcessInfo.ProcessInfo.Arguments.Skip(1).ToArray();
            // Landscape only, as Info.plist. Without it SDL (3.4.16 UIKit_ComputeViewFrame) judges the orientation by
            // statusBarOrientation, which a scene-based app does not report, and swapped the landscape window to portrait
            // (1640x2360 drawn into a 2360x1640 screen: shifted, black bars, edges cut off).
            SDL.SDL3.SDL_SetHint("SDL_ORIENTATIONS", "LandscapeLeft LandscapeRight");
            // Touches are the on-screen controls (Input/TouchControls.cs), not also a mouse: SDL's emulated mouse would turn
            // and click as well.
            SDL.SDL3.SDL_SetHint("SDL_TOUCH_MOUSE_EVENTS", "0");
            // ...and a mouse (an iPad's pointer) is not also a finger (from PR #49).
            SDL.SDL3.SDL_SetHint("SDL_MOUSE_TOUCH_EVENTS", "0");

            // SDL owns UIApplicationMain and calls the engine on UIKit's main thread.
            var runApp = (delegate* unmanaged[Cdecl]<int, byte**, delegate* unmanaged[Cdecl]<int, byte**, int>, void*, int>)
                NativeLibrary.GetExport(sdl, "SDL_RunApp");
            return runApp(0, null, &IosMain, null);
        }

        // What the process may still take (iOS's own figure) and what the collector holds: a start that runs out of memory
        // says which limit it met (a free signing team cannot have the increased-memory entitlements, Signing.xcconfig).
        [DllImport("/usr/lib/libSystem.dylib")] static extern nuint os_proc_available_memory();
        [DllImport("/usr/lib/libSystem.dylib", SetLastError = true)] static extern nint mmap(nint addr, nuint length, int prot, int flags, int fd, long offset);
        [DllImport("/usr/lib/libSystem.dylib")] static extern int munmap(nint addr, nuint length);
        // The largest block of address space the process can still reserve (nothing is committed; released at once).
        static long LargestReservable()
        {
            long best = 0;
            for (long size = 1L << 38; size >= 1L << 26; size >>= 1)
            {
                nint at = mmap(0, (nuint)size, 0 /* PROT_NONE */, 0x1002 /* MAP_PRIVATE | MAP_ANON */, -1, 0);
                if (at != -1) { munmap(at, (nuint)size); best = size; break; }
            }
            return best;
        }
        // task_info(TASK_VM_INFO): the first two fields are virtual_size and region_count (mach/task_info.h).
        [DllImport("/usr/lib/libSystem.dylib")] static extern uint mach_task_self();
        [DllImport("/usr/lib/libSystem.dylib")] static extern int task_info(uint task, int flavor, ulong* info, ref int count);
        static string VmLine()
        {
            ulong* info = stackalloc ulong[64]; int count = 64 * 2;   // in 32-bit words
            if (task_info(mach_task_self(), 22 /* TASK_VM_INFO */, info, ref count) != 0) return "task_info failed";
            long free = 0; int blocks = 0; var held = new System.Collections.Generic.List<(nint, nuint)>();
            for (long size = 1L << 32; size >= 1L << 24; size >>= 1)
                for (;;)
                {
                    nint at = mmap(0, (nuint)size, 0, 0x1002, -1, 0);
                    if (at == -1) break;
                    held.Add((at, (nuint)size)); free += size; blocks++;
                    if (blocks > 4096) break;
                }
            foreach (var (at, size) in held) munmap(at, size);
            return FormattableString.Invariant($"address space in use {(long)info[0] >> 20} MB in {(int)info[1]} regions, still reservable {free >> 20} MB in {blocks} blocks");
        }
        // The process's address space by the tag of each region (mach/vm_statistics.h VM_MEMORY_*: 0 untagged mmap, 1-11
        // malloc, 21 IOKit, 30 stack, 88 IOAccelerator ...) and by whether it can be read: a diagnosis of what takes it.
        [DllImport("/usr/lib/libSystem.dylib")] static extern int mach_vm_region_recurse(uint task, ref ulong address, ref ulong size, ref uint depth, byte* info, ref int count);
        static System.Collections.Generic.List<(ulong From, ulong To)> s_launchRanges;
        // What appeared since launch: address ranges that were free at launch, adjacent ones joined, by tag and access.
        static string RegionsLine()
        {
            var now = new System.Collections.Generic.List<(ulong From, ulong To, string Key, long Resident)>();
            byte* info = stackalloc byte[128];
            ulong address = 0; uint depth = 0; uint task = mach_task_self();
            for (int guard = 0; guard < 400000; guard++)
            {
                ulong size = 0; int count = 19;   // VM_REGION_SUBMAP_INFO_COUNT_64
                if (mach_vm_region_recurse(task, ref address, ref size, ref depth, info, ref count) != 0) break;
                if (*(int*)(info + 48) != 0) { depth++; continue; }   // is_submap: look inside
                int protection = *(int*)info; uint tag = *(uint*)(info + 20); long resident = *(uint*)(info + 24);
                string key = "tag " + tag + (protection == 0 ? " reserved" : protection == 1 ? " read-only" : (protection & 4) != 0 ? " code" : "");
                now.Add((address, address + size, key, resident * 16384));
                address += size;
            }
            if (s_launchRanges == null)
            {
                s_launchRanges = new();
                foreach (var r in now)
                    if (s_launchRanges.Count > 0 && s_launchRanges[^1].To == r.From) s_launchRanges[^1] = (s_launchRanges[^1].From, r.To);
                    else s_launchRanges.Add((r.From, r.To));
                // The runs of regions between 64 GB and 512 GB, where the collector's heap lies: each with its parts by access.
                var parts = new System.Collections.Generic.List<string>();
                foreach (var l in s_launchRanges)
                {
                    if (l.From < 0x1000000000UL || l.From >= 0x8000000000UL) continue;
                    long reserved = 0, open = 0;
                    foreach (var r in now) if (r.From >= l.From && r.To <= l.To) { if (r.Key.EndsWith(" reserved")) reserved += (long)(r.To - r.From); else open += (long)(r.To - r.From); }
                    parts.Add(FormattableString.Invariant($"0x{l.From:X}..0x{l.To:X} = {(long)(l.To - l.From) >> 20} MB (reserved {reserved >> 20}, open {open >> 20})"));
                }
                return s_launchRanges.Count + " ranges recorded; between 64 GB and 512 GB: " + string.Join(", ", parts.Take(20));
            }
            // Runs of adjacent regions outside every launch range.
            var runs = new System.Collections.Generic.List<(ulong From, ulong To, long Resident, string Keys)>();
            var byKey = new System.Collections.Generic.Dictionary<string, (long Size, int Count, long Resident)>();
            foreach (var r in now)
            {
                bool old = false;
                foreach (var l in s_launchRanges) if (r.From >= l.From && r.To <= l.To) { old = true; break; }
                if (old) continue;
                byKey.TryGetValue(r.Key, out var v); byKey[r.Key] = (v.Size + (long)(r.To - r.From), v.Count + 1, v.Resident + r.Resident);
                if (runs.Count > 0 && runs[^1].To == r.From)
                    runs[^1] = (runs[^1].From, r.To, runs[^1].Resident + r.Resident, runs[^1].Keys.Contains(r.Key) ? runs[^1].Keys : runs[^1].Keys + "+" + r.Key);
                else runs.Add((r.From, r.To, r.Resident, r.Key));
            }
            return "outside the launch ranges: " + string.Join("; ", byKey.OrderByDescending(kv => kv.Value.Size).Take(8)
                    .Select(kv => FormattableString.Invariant($"{kv.Key}: {kv.Value.Size >> 20} MB in {kv.Value.Count} regions, resident {kv.Value.Resident >> 20} MB")))
                + " | largest runs: " + string.Join(", ", runs.OrderByDescending(l => l.To - l.From).Take(14)
                    .Select(l => FormattableString.Invariant($"{(long)(l.To - l.From) >> 20} MB at 0x{l.From:X} resident {l.Resident >> 20} MB ({l.Keys})")));
        }
        static void MemoryLine(string when)
        {
            var gc = GC.GetGCMemoryInfo();
            Console.WriteLine(FormattableString.Invariant($"[iOS] memory at {when}: the system still gives {(long)os_proc_available_memory() >> 20} MB; collector: limit {gc.TotalAvailableMemoryBytes >> 20} MB, high load at {gc.HighMemoryLoadThresholdBytes >> 20} MB, heap {gc.HeapSizeBytes >> 20} MB, committed {gc.TotalCommittedBytes >> 20} MB, in use at the last collection {(gc.HeapSizeBytes - gc.FragmentedBytes) >> 20} MB; process {Environment.WorkingSet >> 20} MB; largest address block still free {LargestReservable() >> 20} MB; {VmLine()}"));
            Console.WriteLine($"[iOS] address space at {when}: " + RegionsLine());
            {
                object small = new object(); byte[] large = new byte[200000]; byte[] pinned = GC.AllocateArray<byte>(64, pinned: true);
                Console.WriteLine(FormattableString.Invariant($"[iOS] managed objects at {when}: small 0x{(ulong)*(nint*)System.Runtime.CompilerServices.Unsafe.AsPointer(ref small):X}, large 0x{(ulong)*(nint*)System.Runtime.CompilerServices.Unsafe.AsPointer(ref large):X}, pinned 0x{(ulong)*(nint*)System.Runtime.CompilerServices.Unsafe.AsPointer(ref pinned):X}; collections {GC.CollectionCount(0)}/{GC.CollectionCount(1)}/{GC.CollectionCount(2)}"));
                var mi = GC.GetGCMemoryInfo(GCKind.Any);
                Console.WriteLine(FormattableString.Invariant($"[iOS] last collection at {when}: generation {mi.Generation}, compacted {mi.Compacted}, concurrent {mi.Concurrent}, memory load {mi.MemoryLoadBytes >> 20} MB, fragmented {mi.FragmentedBytes >> 20} MB, promoted {mi.PromotedBytes >> 20} MB, sizes after ") + string.Join("/", mi.GenerationInfo.ToArray().Select(g => (g.SizeAfterBytes >> 20).ToString())) + " MB");
            }
            if (when == "launch")
                Console.WriteLine("[iOS] collector settings: " + string.Join(", ", GC.GetConfigurationVariables().Select(kv => kv.Key + "=" + (kv.Value is long or ulong or int ? string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0}", kv.Value) : kv.Value?.ToString()))));
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
        static int IosMain(int argc, byte** argv)
        {
            int status;
            try
            {
                Console.WriteLine($"[iOS] launch arguments: {(iosArgs.Length == 0 ? "none" : string.Join(' ', iosArgs))}");
                MemoryLine("launch");
            new System.Threading.Thread(() => { foreach (int at in new[] { 12, 30, 90 }) { System.Threading.Thread.Sleep((at == 12 ? 12 : at == 30 ? 18 : 60) * 1000); MemoryLine(at + " s"); } }) { IsBackground = true }.Start();
                // The player's layout of the on-screen controls (the start screen's editor, TouchEditor.cs), kept per kind of device (phone / tablet).
                var defaults = NSUserDefaults.StandardUserDefaults;
                string key = "TouchLayout.v1." + UIDevice.CurrentDevice.UserInterfaceIdiom;
                TouchControls.Layout = new TouchLayout(defaults.StringForKey(key), value => defaults.SetString(value, key));
                if (iosArgs.Contains("--root") || iosArgs.Contains("--selftest-gpu")) status = Run(iosArgs);
                else
                {
                    // The start screen (MobileShell.cs): the games in this app's folder in Files (hp1, hp2, hp3), Play, and
                    // the layout editor behind its "Touch controls" item.
                    MobileShell.TouchEditor = true;
                    bool pad = UIDevice.CurrentDevice.UserInterfaceIdiom == UIUserInterfaceIdiom.Pad;
                    status = RunMobileShell(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), iosArgs,
                        $"Files → On My {(pad ? "iPad" : "iPhone")} → HPEngine", NSLocale.PreferredLanguages.FirstOrDefault());
                }
            }
            catch (Exception error)
            {
                // Managed exceptions cannot cross the native SDL_main callback.
                Console.Error.WriteLine(error);
                MemoryLine("failure");
                // Which kind of request the failing process still gets (diagnosis of the out-of-memory failure).
                string Try(string what, Action act) { try { act(); return what + " ok"; } catch (Exception e) { return what + " FAILS (" + e.GetType().Name + ")"; } }
                var probes = new System.Collections.Generic.List<string>
                {
                    Try("native 256 MB written", () => { byte* m = (byte*)System.Runtime.InteropServices.NativeMemory.Alloc(256u << 20); for (long i = 0; i < 256L << 20; i += 16384) m[i] = 1; System.Runtime.InteropServices.NativeMemory.Free(m); }),
                    Try("managed small x100000", () => { var keep = new object[100000]; for (int i = 0; i < keep.Length; i++) keep[i] = new byte[64]; GC.KeepAlive(keep); }),
                    Try("managed 1 MB", () => GC.KeepAlive(new byte[1 << 20])),
                    Try("managed 40 MB", () => GC.KeepAlive(new byte[40 << 20])),
                    Try("full blocking collection", () => GC.Collect(2, GCCollectionMode.Forced, true, true)),
                    Try("managed small after it", () => { var keep = new object[100000]; for (int i = 0; i < keep.Length; i++) keep[i] = new byte[64]; GC.KeepAlive(keep); }),
                    Try("managed 40 MB after it", () => GC.KeepAlive(new byte[40 << 20])),
                };
                Console.WriteLine("[iOS] requests after the failure: " + string.Join("; ", probes));
                MemoryLine("after the probes");
                status = 1;
            }
            // SDL's UIKit delegate deliberately keeps UIApplication alive when SDL_main returns, and the engine has one
            // session per process: without this the app stays up showing its last frame (from PR #49, which ended the
            // process only after status 0; a failed start left the same frozen frame, so every status ends it — a start-up
            // failure has shown its own dialog by now, FatalDialog).
            QueuedWriter.Drain();
            Environment.Exit(status);
            return status;
        }
    }
}
#endif

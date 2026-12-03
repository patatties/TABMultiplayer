using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace TABMultiplayer.Determinism
{
    /// <summary>
    /// Our own build of the game's physics library (native\, tools\build-physics.ps1; user, 2026-12-02): Chipmunk 7.0.0 with
    /// the game's wrapper functions, proven bit-identical to the original in a side-by-side harness, but with a fixed order
    /// of the separation callbacks and one portable cos/sin/pow, so every PC computes the same physics whatever its CPU.
    /// It is embedded in TABMultiplayer.dll, so the mod's build id covers it: the lobby's build check makes sure every
    /// player has the same one. At mod start it is written to Mods\TABMultiplayer\physics[.iN]\TABMP-Physics.dll and
    /// loaded before the game loads its own: the game's P/Invoke calls then bind to ours (same module name). The game
    /// folder is not changed. ini OwnPhysics = false keeps the game's library (for comparisons).
    /// </summary>
    internal static class OwnPhysics
    {
        private const string Resource = "TABMultiplayer.DXPhysicsNative.dll";

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr LoadLibraryW(string path);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string name);
        [DllImport("kernel32.dll", CharSet = CharSet.Ansi)] private static extern IntPtr GetProcAddress(IntPtr module, string name);

        /// <summary>True when the game runs on our physics library.</summary>
        public static bool Active { get; private set; }

        /// <summary>For the lobby: "own:&lt;hash&gt;" or "orig". Players must match (a PC that could not load ours computes differently).</summary>
        public static string Tag { get; private set; } = "orig";

        public static void Load(string modPath)
        {
            try
            {
                bool wanted = true;
                try { wanted = Config.Load(modPath).OwnPhysics; } catch { }
                if (!wanted) { Log.Info("OwnPhysics: off (ini OwnPhysics = false): the game's own physics library"); return; }
                if (GetModuleHandleW("DXPhysicsNative.dll") != IntPtr.Zero) { Log.Error("OwnPhysics: the game's physics library is already loaded; keeping it"); return; }
                byte[] dll;
                using (Stream s = typeof(OwnPhysics).Assembly.GetManifestResourceStream(Resource))
                {
                    if (s == null) { Log.Error("OwnPhysics: this build has no physics library inside (tools\\build-physics.ps1 before building)"); return; }
                    var m = new MemoryStream();
                    s.CopyTo(m);
                    dll = m.ToArray();
                }
                string hash;
                using (var sha = SHA256.Create()) hash = BitConverter.ToString(sha.ComputeHash(dll)).Replace("-", "").Substring(0, 12);
                string dir = Path.Combine(modPath, "physics" + Instance.FileSuffix);
                // Its own file name: something in the game process patches "DXPhysicsNative.dll + 0x13b3" by module name (5 NOPs:
                // it switches off the original's anti-tamper call there). Under the same name, the first loaded module, ours, got
                // those NOPs in the middle of cpMomentForPoly: crashes with optimised builds (2026-12-02, found with cdb).
                string path = Path.Combine(dir, "TABMP-Physics.dll");
                Directory.CreateDirectory(dir);
                if (!File.Exists(path) || !Same(File.ReadAllBytes(path), dll)) File.WriteAllBytes(path, dll);
                IntPtr h = LoadLibraryW(path);
                if (h == IntPtr.Zero)
                {
                    Log.Error("OwnPhysics: Windows did not load " + path + " (error " + Marshal.GetLastWin32Error() + "; Smart App Control?): the game's own library is used");
                    return;
                }
                if (GetProcAddress(h, "TABMP_MathMode") == IntPtr.Zero) { Log.Error("OwnPhysics: " + path + " is not our build"); return; }
                // The game's P/Invoke loads its library by full path from the game folder, next to ours. So load that one
                // first and point each of its exports at ours (12 bytes: mov rax, address; jmp rax). Whatever binds to it
                // then runs our code. Only in memory: the file in the game folder is not changed.
                string original = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "DXPhysicsNative.dll");
                IntPtr orig = LoadLibraryW(original);
                if (orig == IntPtr.Zero) { Log.Error("OwnPhysics: could not load the game's library " + original + " to redirect it"); return; }
                if (!Redirect(orig, h)) return;
                Active = true;
                _own = h;
                ApplyOptions(modPath);
                Tag = "own:" + hash;
                Log.Info("OwnPhysics: our physics library is loaded (" + hash + ", " + path + ")");
            }
            catch (Exception ex) { Log.Error("OwnPhysics: could not load our physics library; the game's own is used", ex); }
        }

        /// <summary>Every export of the game's physics library (all 44, checked against its export table, 2026-12-02).</summary>
        private static readonly string[] Exports =
        {
            "Sumar", "Space_IsLocked", "Space_Step", "Space_Create", "Space_GetBodiesInArea", "Space_GetBodiesInRadius",
            "Space_GetBodiesInRadiusFast", "Space_GetNearestBody", "Space_RayCast", "Space_GetAvailableSpace",
            "Space_SetCollisionCallback", "Space_SetSeparationCallback", "Body_AddSensor", "Body_Create", "Body_CreateCircle",
            "Body_CreateRectangle", "Body_GetShape", "Shape_GetUserData", "Body_Dispose", "Body_SetSize", "Body_GetSize",
            "Body_SetAngle", "Body_GetAngle", "Body_SetPosition", "Body_GetPosition", "Body_SetVelocity", "Body_GetVelocity",
            "Body_SetCollisionCallbackType", "Body_SetMass", "Body_GetMass", "Body_SetForce", "Body_GetForce",
            "Body_ApplyImpulseAtWorldPoint", "Body_ApplyForceAtWorldPoint", "Body_SetType", "Body_GetType", "Body_GetUserData",
            "Body_SetUserData", "Body_GetCategoryMask", "Body_GetCollisionMask", "Body_SetCollisionMask", "Body_SetCategoryMask",
            "Body_Collides", "Algo",
        };

        [DllImport("kernel32.dll")] private static extern bool VirtualProtect(IntPtr address, UIntPtr size, uint protect, out uint old);
        [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll")] private static extern bool FlushInstructionCache(IntPtr process, IntPtr address, UIntPtr size);

        /// <summary>All or nothing: first find every pair, then write the jumps.</summary>
        private static bool Redirect(IntPtr orig, IntPtr own)
        {
            var from = new IntPtr[Exports.Length];
            var to = new IntPtr[Exports.Length];
            for (int i = 0; i < Exports.Length; i++)
            {
                from[i] = GetProcAddress(orig, Exports[i]);
                to[i] = GetProcAddress(own, Exports[i]);
                if (from[i] == IntPtr.Zero || to[i] == IntPtr.Zero)
                {
                    Log.Error("OwnPhysics: export " + Exports[i] + " missing (" + (from[i] == IntPtr.Zero ? "game's" : "ours") + "); nothing redirected");
                    return false;
                }
            }
            for (int i = 0; i < Exports.Length; i++)
            {
                var jump = new byte[12];
                jump[0] = 0x48; jump[1] = 0xB8;                                   // mov rax, imm64
                BitConverter.GetBytes(to[i].ToInt64()).CopyTo(jump, 2);
                jump[10] = 0xFF; jump[11] = 0xE0;                                 // jmp rax
                if (!VirtualProtect(from[i], (UIntPtr)12, 0x40, out uint old)) { Log.Error("OwnPhysics: cannot write " + Exports[i]); return false; }
                Marshal.Copy(jump, 0, from[i], 12);
                VirtualProtect(from[i], (UIntPtr)12, old, out _);
                FlushInstructionCache(GetCurrentProcess(), from[i], (UIntPtr)12);
            }
            Log.Info("OwnPhysics: the game's " + Exports.Length + " physics functions now run our library");
            return true;
        }

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void OptionsFn(float hashDim, int hashCount);

        /// <summary>Our library's options, before the game creates its space. They change the simulation: test keys for now.</summary>
        private static void ApplyOptions(string modPath)
        {
            Config c = Config.Load(modPath);
            IntPtr f = GetProcAddress(_own, "TABMP_Options");
            if (f == IntPtr.Zero) return;
            Marshal.GetDelegateForFunctionPointer<OptionsFn>(f)(c.TestPhysicsHashDim, c.TestPhysicsHashCount);
            if (c.TestPhysicsHashDim > 0) Log.Info("OwnPhysics: spatial hash, cell size " + c.TestPhysicsHashDim + ", table " + c.TestPhysicsHashCount);
        }

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void StepProfileFn([Out] double[] values);
        private static StepProfileFn _stepProfile;
        private static IntPtr _own;
        private static readonly string[] Phases = { "reset", "positions", "shape boxes", "find pairs", "contact graph", "old arbiters",
            "prestep", "velocities", "cached impulses", "solver", "post-solve" };

        /// <summary>Profiler: milliseconds per native step for each phase of our library's step (since the last call).</summary>
        public static void LogStepProfile(long tick)
        {
            if (!Active) return;
            try
            {
                if (_stepProfile == null)
                {
                    IntPtr f = GetProcAddress(_own, "TABMP_StepProfile");
                    if (f == IntPtr.Zero) return;
                    _stepProfile = Marshal.GetDelegateForFunctionPointer<StepProfileFn>(f);
                }
                var v = new double[12];
                _stepProfile(v);
                double steps = Math.Max(1, v[11]);
                var parts = new System.Text.StringBuilder();
                for (int i = 0; i < Phases.Length; i++) parts.Append(Phases[i]).Append('=').Append((v[i] / steps).ToString("0.00")).Append(i < Phases.Length - 1 ? ", " : "");
                Log.Info("Physics step phases at tick " + tick + " (ms per step, " + v[11] + " steps): " + parts);
                IntPtr fd = GetProcAddress(_own, "TABMP_DisposeProfile");
                if (fd != IntPtr.Zero)
                {
                    var d = new double[4];
                    Marshal.GetDelegateForFunctionPointer<StepProfileFn>(fd)(d);
                    Log.Info("Physics body disposes (ms per step): shapes (arbiter filter + index) " + (d[0] / steps).ToString("0.00")
                             + ", body array " + (d[1] / steps).ToString("0.00") + ", " + (d[2] / steps).ToString("0.0") + " bodies per step, "
                             + d[3] + " cached arbiters");
                }
            }
            catch (Exception ex) { Log.Error("OwnPhysics: step profile failed", ex); }
        }

        private static bool Same(byte[] a, byte[] b)
        {
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }
    }
}

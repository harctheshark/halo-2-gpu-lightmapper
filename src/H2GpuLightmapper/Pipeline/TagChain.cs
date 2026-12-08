// r31 (dev, 2026-11-30): the bake route without the 2004 tool's capture ("captureless"). The tags-only chain (tagchain_app.py + the shared chain's
// steps 01-23) makes the run folder a capture would make, from the TAGS, in the worker's farm folder; the bake program then runs with -SkipCapture.
// It is the default for the bakes it was proven on (a new lightmap at Super or Custom, no AO, no light probes, none of the options listed in
// RouteWhyNot). Anything else -- and any refusal or failure of the chain -- runs the capture path exactly as 1.5.1 does; the log says why in one line.
// Overlap (default on): the bake program starts as soon as chain step 20 has put the run folder in the farm, with H2LM_SKEL_WAIT naming a marker
// file; chain steps 21-23 run beside its GPU phases and the marker says 'ok' before the tag writer reads the skeleton cache.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using H2GpuLightmapper.App;
using H2GpuLightmapper.Core.Payload;
using H2GpuLightmapper.Core.Util;

namespace H2GpuLightmapper.Pipeline
{
    /// <summary>The captureless decision of one bake (made by the session before planning; printed by the plan).</summary>
    public sealed class TagChainPlan
    {
        /// <summary>True = the tags-only chain runs first and the bake program gets -SkipCapture; false = the capture path (Why says why).</summary>
        public bool Use;
        public string Why;
        /// <summary>The chain folder (tagchain_app.py + proto\ ...), its driver and the Python that runs it (the app's own runtime python, -s -B).</summary>
        public string Dir, Driver, PyExe;
        public List<string> PyArgs = new List<string>();
        /// <summary>The engine install the chain's guard reads (INST: engine_custom\v043-tagwriter and the guard's engine scripts; read only).</summary>
        public string InstDir;
        public bool Overlap;
        /// <summary>The chain's private scratch folder (a direct child of the farm root), its run name, and the marker file of the overlap.</summary>
        public string SandboxRoot, Name, Marker;
        public int TimeoutMs;
        /// <summary>1.7.0 Draft Super: the chain runs with --modern (it skips the guard and the radiance-lattice steps the path tracer does not use) and quality super.</summary>
        public bool Modern;

        /// <summary>probeReady (1.6.0, r59): the bake also makes the light probes on this capture -> the chain writes the mip-0 sky cube (--probe-ready), as a capture made with GPULM_SKY_HI=1 does.</summary>
        public List<string> Args(BakeOptions o, string root, string farm, bool probeReady = false)
        {
            var a = new List<string>(PyArgs) { Driver, "--tags", Path.Combine(root, "tags"), "--scenario", o.ScenarioRel, "--bsp", o.Bsp, "--quality", Modern ? "super" : o.QualityToken };
            if (o.Quality == Quality.Custom)
            {
                a.Add("--photons"); a.Add(o.Photons.ToString(CultureInfo.InvariantCulture));
                a.Add("--mc"); a.Add(o.Rays.ToString(CultureInfo.InvariantCulture));
            }
            a.Add("--farm"); a.Add(farm);
            a.Add("--sbroot"); a.Add(SandboxRoot);
            a.Add("--name"); a.Add(Name);
            a.Add("--inst"); a.Add(InstDir);
            a.Add("--root"); a.Add(root);
            a.Add("--jobs"); a.Add(TagChain.ChainJobs.ToString(CultureInfo.InvariantCulture));       // r51: the overlap with 4 chain lanes is what was measured (all 28 A maps start the GPU before the capture route)
            if (Overlap) { a.Add("--overlap"); a.Add("--marker"); a.Add(Marker); }
            if (probeReady) a.Add("--probe-ready");
            if (Modern) a.Add("--modern");
            return a;
        }

        public JObj ToJson()
        {
            var j = new JObj().Add("use", Use).Add("why", Why).Add("dir", Dir).Add("driver", Driver).Add("py", PyExe).Add("inst", InstDir).Add("overlap", Overlap)
                .Add("sandbox", SandboxRoot).Add("marker", Marker).Add("timeoutS", (long)(TimeoutMs / 1000));
            if (Modern) j.Add("modern", true);        // only a Draft Super plan has the key: the other qualities' plan dumps stay byte-identical
            return j;
        }
    }

    /// <summary>1.6.0: one switch per option that the bake from the tags may or may not carry. true = the option runs on the captureless route
    /// (its proof landed); false = the capture path, with the reason RouteWhyNot prints. Not switchable: a .map bake, --capture-path, a bake with the fixes OFF (BakeOptions.Fixes, dev-only --dev-no-fixes; user decision r55: the Plucker fix is always on, so this is always the capture path), and the modes
    /// that make no new capture (reuse, AO only, seam stitch only, light probes only). RELEASE VALUES = the proven set (Super / Custom, no option).
    /// Flip a constant in <see cref="Release"/> when its proof lands; for a proof run set settings.json "tagChainRouteAllow" to a comma list of
    /// the names below (low, ao, probes, sceneryperm, exactvl, stitch, fillholes, directsamples) -- no rebuild.</summary>
    public sealed class RouteSwitches
    {
        public bool Low, Ao, Probes, SceneryPermutationFix, ExactVertexLighting, StitchSeams, FillWideHoles, DirectSamples;

        /// <summary>The values a release ships with.</summary>
        // 1.6.0 option proofs (tests/rel160, r55, through the app on rc160p: captureless vs --capture-path, same lightmap md5 and normalised stage files, no fallback, the bake program started at chain step 20):
        //   PASSED -> true: Ao (colossus, forerunner_sample), ExactVertexLighting, StitchSeams, FillWideHoles (both maps), DirectSamples (cyclotron Custom, K=2).
        //   Low = true (r58: captureless == capture route on box, gemini, ascension, s084; chain 54_01); Probes = true (r58 / r59: triplicate, the SH lightmap equal to the capture route's with the overlap; chain 58_02 + the engine of 59_01);
        //   SceneryPermutationFix = false: its chain support is still being built (r57); it ships on the capture path.
        public static RouteSwitches Release
        {
            get
            {
                return new RouteSwitches
                {
                    Low = true, Ao = true, Probes = true, SceneryPermutationFix = false, ExactVertexLighting = true,
                    StitchSeams = true, FillWideHoles = true, DirectSamples = true,
                };
            }
        }

        public static RouteSwitches Parse(string list)
        {
            var s = Release;
            if (string.IsNullOrWhiteSpace(list)) return s;
            foreach (var raw in list.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                switch (raw.Trim().ToLowerInvariant())
                {
                    case "low": s.Low = true; break;
                    case "ao": s.Ao = true; break;
                    case "probes": s.Probes = true; break;
                    case "sceneryperm": s.SceneryPermutationFix = true; break;
                    case "exactvl": s.ExactVertexLighting = true; break;
                    case "stitch": s.StitchSeams = true; break;
                    case "fillholes": s.FillWideHoles = true; break;
                    case "directsamples": s.DirectSamples = true; break;
                    case "all": s.Low = s.Ao = s.Probes = s.SceneryPermutationFix = s.ExactVertexLighting = s.StitchSeams = s.FillWideHoles = s.DirectSamples = true; break;
                }
            }
            return s;
        }
    }

    public static class TagChain
    {
        public const string SettingRouteAllow = "tagChainRouteAllow";
        /// <summary>Chain lanes (the driver's --jobs). 4 = the driver's default and what r51 measured (user, Q12).</summary>
        public const int ChainJobs = 4;

        public const string DriverName = "tagchain_app.py";
        /// <summary>Where the payload carries the chain: INST\tagchain\ (tagchain_app.py, proto\, rng_re\, tagwriter\, data\). Dev: --dev-tagchain DIR or settings.json "devTagChainDir".</summary>
        public const string InstFolder = "tagchain";
        public const string SettingDir = "devTagChainDir", SettingOverlap = "tagChainOverlap", SettingTimeout = "tagChainTimeoutMin",
                            SettingSandbox = "devTagChainSandbox";
        public const int DefaultTimeoutMin = 30;
        /// <summary>The bake program's variable for the overlap (engine r28 patch, in the RC engine): the marker file the tag writer waits for.</summary>
        public const string SkelWaitVar = "H2LM_SKEL_WAIT";
        public const string FallbackPrefix = "captureless bake not used: ";

        /// <summary>Null = the options allow the route; else the plain reason the capture path runs.</summary>
        public static string RouteWhyNot(BakeOptions o, bool probePath, RouteSwitches switches = null)
        {
            if (o.CapturePath) return "the old capture path was chosen (" + BakeOptions.CapturePathLabel + " / --capture-path)";
            if (o.IsMapBake) return "a bake from a .map file uses the capture path";
            if (o.Mode == BakeMode.AoOnly || o.Mode == BakeMode.SeamStitch || o.Mode == BakeMode.Probes) return "this mode bakes no new lightmap";
            if (o.ReuseCapture) return "an existing capture is reused";
            // 1.6.0: every option below has ONE switch in RouteSwitches (false = the capture path, with the reason); flip it when its proof lands
            var sw = switches ?? RouteSwitches.Release;
            if (o.Quality == Quality.Low && !sw.Low) return "Low quality is not proven with a capture made from the tags yet (Super and Custom are)";
            if (o.Ao && !sw.Ao) return "ambient occlusion is not proven with a capture made from the tags yet";
            if (probePath && !sw.Probes) return "light probes are not proven with a capture made from the tags yet";
            if (o.SceneryPermutationFix && !sw.SceneryPermutationFix) return BakeOptions.SceneryPermutationFixLabel + " changes the capture; it is not proven with a capture made from the tags yet";
            if (o.ExactVertexLighting && !sw.ExactVertexLighting) return BakeOptions.ExactVertexLightingLabel + " is not proven with a capture made from the tags yet";
            if (o.StitchSeams && !sw.StitchSeams) return BakeOptions.StitchSeamsLabel + " is not proven with a capture made from the tags yet";
            if (o.FillWideHoles && !sw.FillWideHoles) return BakeOptions.FillWideHolesLabel + " is not proven with a capture made from the tags yet";
            if (o.DirectSamplesEffective > 1 && !sw.DirectSamples) return "extra direct light samples are not proven with a capture made from the tags yet";
            if (!o.Fixes) return "the Plücker and Scenery fixes are off (dev): the chain makes the capture of the fixed configuration only";
            return null;
        }

        /// <summary>The chain folder this build uses: --dev-tagchain, else settings.json devTagChainDir, else INST\tagchain (null when none holds the driver).</summary>
        public static string LocateDir(AppHost host, string instDir, out string looked)
        {
            var cands = new List<string>();
            if (!string.IsNullOrEmpty(host.Config.TagChainDir)) cands.Add(host.Config.TagChainDir);
            string s = SettingString(host, SettingDir);
            if (!string.IsNullOrEmpty(s)) cands.Add(s);
            if (!string.IsNullOrEmpty(instDir)) cands.Add(Path.Combine(instDir, InstFolder));
            looked = string.Join("; ", cands);
            foreach (var c in cands)
            {
                try
                {
                    string d = Path.GetFullPath(c);
                    if (File.Exists(Path.Combine(d, DriverName)) && File.Exists(Path.Combine(d, "proto", "e2e_nocap.py"))) return d;
                }
                catch (Exception) { }
            }
            return null;
        }

        /// <summary>The app's own runtime python (RT\py310-...\py.exe: Python 3.10 + numpy, the one that runs the engine's scripts); null when the payload has none.
        /// The chain runs on it with -s -B (no user site-packages, no bytecode files); it never needs the py launcher or a system Python.</summary>
        public static string LocatePython(ResolvedRuntime rt)
        {
            string p = rt == null ? null : rt.PyExe;
            return !string.IsNullOrEmpty(p) && File.Exists(p) ? Path.GetFullPath(p) : null;
        }

        public static TagChainPlan Decide(AppHost host, ResolvedRuntime rt, BakeOptions o, bool probePath, int? worker, string runDir)
        {
            var t = new TagChainPlan();
            t.Why = RouteWhyNot(o, probePath, RouteSwitches.Parse(SettingString(host, SettingRouteAllow)));
            if (t.Why != null || !worker.HasValue || rt == null) { if (t.Why == null) t.Why = "no lightmap worker"; return t; }
            string looked;
            t.Dir = LocateDir(host, rt.InstDir, out looked);
            if (t.Dir == null) { t.Why = "the tags-only chain is not part of this build (looked in: " + looked + ")"; return t; }
            t.Driver = Path.Combine(t.Dir, DriverName);
            t.PyExe = LocatePython(rt);
            if (t.PyExe == null) { t.Why = "the app's Python that runs the tags-only chain was not found"; return t; }
            t.PyArgs.Add("-s"); t.PyArgs.Add("-B");
            t.InstDir = rt.InstDir;
            bool ov = true;
            try { var v = host.LoadSettings()[SettingOverlap]; if (v is bool b) ov = b; } catch (Exception) { }
            t.Overlap = ov && !o.NoOverlap;
            int w = worker.Value;
            // the chain's scratch: NOT under the farm root (the chain's skeleton step refuses inputs that lie in a capture / tool-run folder, and the
            // farm root is one); short on purpose (the chain's deepest paths come close to 260 characters). Dev: settings.json devTagChainSandbox.
            string sbParent = SettingString(host, SettingSandbox);
            if (string.IsNullOrEmpty(sbParent)) sbParent = Path.Combine(rt.Work, "_tagchain");
            string k = (w % 100).ToString(CultureInfo.InvariantCulture);
            t.SandboxRoot = Path.Combine(sbParent, "s" + k);
            t.Name = "a" + k;
            t.Marker = Path.Combine(runDir ?? rt.Farms, "tagchain_ready.txt");
            int min = DefaultTimeoutMin;
            try { var v = host.LoadSettings()[SettingTimeout]; if (v is long l && l > 0 && l < 600) min = (int)l; } catch (Exception) { }
            t.TimeoutMs = min * 60 * 1000;
            t.Use = true;
            return t;
        }

        /// <summary>1.7.0 Draft Super: the chain is the ONLY route (never the capture path). Use = false with the plain reason when the chain, the app's Python or the lightmap
        /// worker is missing; the session then refuses the bake before anything is written. No overlap (the path tracer needs the whole run folder).</summary>
        public static TagChainPlan DecideDraft(AppHost host, ResolvedRuntime rt, BakeOptions o, int? worker, string runDir, bool dryRun = false)
        {
            var t = new TagChainPlan { Modern = true };
            if (!worker.HasValue || rt == null) { t.Why = "no lightmap worker"; return t; }
            string looked;
            t.Dir = LocateDir(host, rt.InstDir, out looked);
            if (t.Dir == null && dryRun && host.Manifest != null && host.Manifest.InstComponent.Has(InstFolder + "/" + DriverName)) t.Dir = Path.Combine(rt.InstDir, InstFolder);       // a dry run does not unpack the runtime
            if (t.Dir == null) { t.Why = "Draft Super needs the tags-only chain, which is not part of this build (looked in: " + looked + ")"; return t; }
            t.Driver = Path.Combine(t.Dir, DriverName);
            t.PyExe = LocatePython(rt);
            if (t.PyExe == null && dryRun && !string.IsNullOrEmpty(rt.PyExe)) t.PyExe = rt.PyExe;
            if (t.PyExe == null) { t.Why = "the app's Python that runs the tags-only chain was not found"; return t; }
            t.PyArgs.Add("-s"); t.PyArgs.Add("-B");
            t.InstDir = rt.InstDir;
            t.Overlap = false;
            int w = worker.Value;
            string sbParent = SettingString(host, SettingSandbox);
            if (string.IsNullOrEmpty(sbParent)) sbParent = Path.Combine(rt.Work, "_tagchain");
            string k = (w % 100).ToString(CultureInfo.InvariantCulture);
            t.SandboxRoot = Path.Combine(sbParent, "s" + k);
            t.Name = "a" + k;
            t.Marker = Path.Combine(runDir ?? rt.Farms, "tagchain_ready.txt");
            int min = DefaultTimeoutMin;
            try { var v = host.LoadSettings()[SettingTimeout]; if (v is long l && l > 0 && l < 600) min = (int)l; } catch (Exception) { }
            t.TimeoutMs = min * 60 * 1000;
            t.Use = true;
            return t;
        }

        private static string SettingString(AppHost host, string key)
        {
            try { return host.LoadSettings()[key] as string; } catch (Exception) { return null; }
        }
    }
}

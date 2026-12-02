using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using H2GpuLightmapper.App;
using H2GpuLightmapper.Core.Util;
using H2GpuLightmapper.Pipeline;
using static H2GpuLightmapper.Tests.Program;

namespace H2GpuLightmapper.Tests
{
    /// <summary>
    /// r31 (dev): the bake from the tags ("captureless") is the default where it was proven; everything else, and a build without the chain, keeps the
    /// capture path. Pure tests of the route rule and the argv, plus dry runs (no process is started by a dry run).
    /// </summary>
    internal static class CapturelessTests
    {
        public static IEnumerable<KeyValuePair<string, Action>> All()
        {
            yield return T("captureless r31: the route rule (Super / Custom lightmap only; the capture path for Low, AO, probes, reuse, the experimental options, --capture-path)", Route);
            yield return T("captureless r31: -SkipCapture goes where GpuBakeArgs puts it (after -Quality Q, after -WriteBack); the capture argv is never changed", SkipArg);
            yield return T("captureless r33: the chain's command line = the app's runtime python with -s -B, the driver, then --inst (the engine install) and --root (the H2EK folder); never the py launcher", ChainArgs);
            yield return T("captureless r31 dry: no chain in the build = the capture path with the reason; a chain folder (--dev-tagchain) = from the tags (overlap on, -SkipCapture in the captureless argv only); --no-overlap; --capture-path; both together refused", DryPlans);
        }

        private const string Cyc = @"scenarios\multi\cyclotron\cyclotron";

        private static void Route()
        {
            var none = new RouteSwitches();      // every switch false = the historic expectations; the release values are checked at the end
            var o = BakeOptions.Defaults();
            o.Mode = BakeMode.Lightmap;
            Assert.True(TagChain.RouteWhyNot(o, false, none) == null, "Super Lightmap Only takes the route");
            o.Quality = Quality.Custom;
            Assert.True(TagChain.RouteWhyNot(o, false, none) == null, "Custom takes the route");
            o.Quality = Quality.Low;
            Assert.Contains(TagChain.RouteWhyNot(o, false, none) ?? "", "Low quality", "Low: the capture path");
            o.Quality = Quality.Super;
            Assert.Contains(TagChain.RouteWhyNot(o, true, none) ?? "", "light probes", "probes: the capture path");
            var a = BakeOptions.Defaults(); a.Ao = true;
            Assert.Contains(TagChain.RouteWhyNot(a, false, none) ?? "", "ambient occlusion", "AO: the capture path");
            var c = BakeOptions.Defaults(); c.CapturePath = true;
            Assert.Contains(TagChain.RouteWhyNot(c, false, none) ?? "", "old capture path", "--capture-path: the capture path");
            var r = BakeOptions.Defaults(); r.ReuseCapture = true;
            Assert.True(TagChain.RouteWhyNot(r, false, none) != null, "reuse: no new capture");
            foreach (var set in new Action<BakeOptions>[] { x => x.ExactVertexLighting = true, x => x.StitchSeams = true, x => x.SceneryPermutationFix = true, x => x.FillWideHoles = true, x => x.Fixes = false })
            {
                var x = BakeOptions.Defaults(); set(x);
                Assert.True(TagChain.RouteWhyNot(x, false, none) != null, "an unproven option keeps the capture path: " + x.Summary());
            }
            var s = BakeOptions.Defaults(); s.Responsive = true;
            Assert.True(TagChain.RouteWhyNot(s, false, none) == null, "Keep PC responsive does not change the capture: the route stays");
            // 1.6.0: one switch per option; the release values are the proven set; Plucker fix OFF (dev) is NOT switchable (always the capture path)
            var all = RouteSwitches.Parse("all");
            foreach (var set in new Action<BakeOptions>[] { x => x.Quality = Quality.Low, x => x.Ao = true, x => x.ExactVertexLighting = true, x => x.StitchSeams = true, x => x.SceneryPermutationFix = true, x => x.FillWideHoles = true })
            {
                var x = BakeOptions.Defaults(); set(x);
                Assert.True(TagChain.RouteWhyNot(x, false, none) != null, "the release switches keep the option on the capture path");
                Assert.True(TagChain.RouteWhyNot(x, false, all) == null, "flipping its switch lets it take the route: " + x.Summary());
            }
            var pr = BakeOptions.Defaults();
            Assert.True(TagChain.RouteWhyNot(pr, true, none) != null && TagChain.RouteWhyNot(pr, true, all) == null, "probes: one switch");
            var nf = BakeOptions.Defaults(); nf.Fixes = false;
            Assert.True(TagChain.RouteWhyNot(nf, false, all) != null, "the Plucker fix OFF always uses the capture path, whatever the switches");
            Assert.True(RouteSwitches.Parse("low, stitch").Low && RouteSwitches.Parse("low,stitch").StitchSeams && RouteSwitches.Parse("low").Ao == RouteSwitches.Release.Ao, "the allow list names the switches");
                    // the release values: every option the proofs did not pass stays on the capture path; Scenery Multi Permutation Fix waits for its chain support
            Assert.True(!RouteSwitches.Release.SceneryPermutationFix, "Scenery Multi Permutation Fix: capture path in this release");
            Assert.True(RouteSwitches.Release.Low && RouteSwitches.Release.Probes, "r58 / r59: Low and light probes run from the tags in this release");
            var lo = BakeOptions.Defaults(); lo.Quality = Quality.Low;
            Assert.True(TagChain.RouteWhyNot(lo, false) == null && TagChain.RouteWhyNot(BakeOptions.Defaults(), true) == null, "Low and probes take the route with the release switches");
            var rd = BakeOptions.Defaults(); rd.SceneryPermutationFix = true;
            Assert.True(TagChain.RouteWhyNot(rd, false) != null, "the release rule keeps it on the capture path");
        }

        private static void ChainArgs()
        {
            var o = BakeOptions.Defaults(); o.ScenarioRel = Cyc; o.Bsp = "cyclotron";
            var t = new TagChainPlan { Driver = @"X:\inst\tagchain\tagchain_app.py", PyExe = @"X:\rt\py310\py.exe", InstDir = @"X:\inst", SandboxRoot = @"X:\w\_tagchain\s0", Name = "a0",
                                       Overlap = false };
            t.PyArgs.Add("-s"); t.PyArgs.Add("-B");
            var a = t.Args(o, @"X:\H2EK", @"X:\farms\farm_w200");
            Assert.Seq(new[] { "-s", "-B", @"X:\inst\tagchain\tagchain_app.py" }, a.Take(3).ToList(), "interpreter flags, then the driver");
            int i = a.IndexOf("--inst");
            Assert.True(i > 0 && a[i + 1] == @"X:\inst", "--inst names the engine install");
            i = a.IndexOf("--root");
            Assert.True(i > 0 && a[i + 1] == @"X:\H2EK", "--root names the H2EK folder");
            Assert.True(!a.Contains("-3.10"), "no py launcher switch");
            t.Overlap = true; t.Marker = @"X:\run\tagchain_ready.txt";
            a = t.Args(o, @"X:\H2EK", @"X:\farms\farm_w200");
            Assert.True(a.Contains("--overlap") && a.Contains("--marker"), "overlap adds its switches");
            Assert.True(!a.Contains("--probe-ready"), "no probe-ready switch by default");
            var ap = t.Args(o, @"X:\H2EK", @"X:armsarm_w200", true);
            Assert.True(ap.Contains("--probe-ready") && ap.Contains("--overlap") && ap.Contains("--marker"), "light probes: the chain makes the mip-0 sky cube AND keeps the overlap");
            i = a.IndexOf("--jobs");
            Assert.True(i > 0 && a[i + 1] == "4", "the chain runs with 4 lanes (r51)");
        }

        private static void SkipArg()
        {
            var o = BakeOptions.Defaults(); o.ScenarioRel = Cyc; o.Bsp = "cyclotron";
            var a = BakePlanner.GpuBakeArgs(o, 200, false, false);
            var b = BakePlanner.GpuBakeArgs(o, 200, false, true);
            Assert.Seq(b, BakePlanner.WithSkipCapture(a), "WithSkipCapture(capture argv) == GpuBakeArgs(..., skipCapture: true)");
            var aw = BakePlanner.GpuBakeArgs(o, 200, true, false);
            var bw = BakePlanner.GpuBakeArgs(o, 200, true, true);
            Assert.Seq(bw, BakePlanner.WithSkipCapture(aw), "with -WriteBack too");
            Assert.Seq(b, BakePlanner.WithSkipCapture(b), "an argv that has it already is unchanged");
            Assert.True(!a.Contains("-SkipCapture"), "the input list is not changed");
        }

        private static JObj Plan(TestRoot r, params string[] extra)
        {
            var l = C.Base("bake");
            l.AddRange(new[] { "--h2ek", r.Root, "--scenario", Cyc, "--bsp", "cyclotron", "--mode", "lightmap", "--no-install", "--dry-run", "--json" });
            l.AddRange(extra);
            var res = C.Run(l, 120000);
            if (res.Exit != 0) throw new TestFailure("dry run failed: " + res);
            return res.Json();
        }

        private static void DryPlans()
        {
            var r = C.NewRoot();
            // 1. the test payload has no INST\tagchain and no dev setting: the capture path, the reason in the plan
            var p = Plan(r);
            var cl = p.Obj("captureless");
            Assert.True(cl != null && cl.Bool("use") == false, "no chain: not used");
            Assert.Contains(cl.Str("why") ?? "", "not part of this build", "the reason");
            var g = p.Arr("steps").OfType<JObj>().First(s => s.Str("id") == "gpu-bake");
            Assert.True(!g.Obj("params").Has("captureless"), "the bake step carries no captureless part");
            // 2. a chain folder: the route is taken
            string chain = C.Sb.Dir("fake_tagchain");
            Directory.CreateDirectory(Path.Combine(chain, "proto"));
            File.WriteAllText(Path.Combine(chain, TagChain.DriverName), "# stand-in: a dry run starts nothing\n");
            File.WriteAllText(Path.Combine(chain, "proto", "e2e_nocap.py"), "# stand-in\n");
            p = Plan(r, "--dev-tagchain", chain);
            cl = p.Obj("captureless");
            Assert.True(cl != null && cl.Bool("use") == true && cl.Bool("overlap") == true, "a chain: from the tags, overlap on");
            string py = cl.Str("py") ?? "";
            Assert.True(py.EndsWith("py.exe", StringComparison.OrdinalIgnoreCase) && (py.IndexOf(@"\rt\", StringComparison.OrdinalIgnoreCase) >= 0 || py.IndexOf("py310-np226", StringComparison.OrdinalIgnoreCase) >= 0) && py.IndexOf(@"\Windows\py.exe", StringComparison.OrdinalIgnoreCase) < 0,
                "the chain runs on the app's own runtime python (RT\\...\\py.exe), not the system launcher: " + py);
            Assert.True(!string.IsNullOrEmpty(cl.Str("inst")), "the engine install is passed to the chain");
            g = p.Arr("steps").OfType<JObj>().First(s => s.Str("id") == "gpu-bake");
            var args = g.Arr("args").Select(x => (string)x).ToList();
            var cargs = g.Obj("params").Arr("capturelessArgs").Select(x => (string)x).ToList();
            Assert.True(!args.Contains("-SkipCapture"), "the step's own argv is the capture path's (the fallback)");
            Assert.Seq(BakePlanner.WithSkipCapture(args), cargs, "the captureless argv = the same with -SkipCapture");
            Assert.True(p.Arr("notes").Cast<string>().Any(n => n.StartsWith("bake from the tags", StringComparison.Ordinal)), "the plan says it");
            // 3. --no-overlap
            p = Plan(r, "--dev-tagchain", chain, "--no-overlap");
            Assert.True(p.Obj("captureless").Bool("overlap") == false, "--no-overlap");
            // 4. --capture-path: not used, the reason names the switch
            p = Plan(r, "--dev-tagchain", chain, "--capture-path");
            Assert.True(p.Obj("captureless").Bool("use") == false, "--capture-path: not used");
            Assert.Contains(p.Obj("captureless").Str("why") ?? "", BakeOptions.CapturePathLabel, "the reason names the setting");
            // 5. both: refused before anything
            var l = C.Base("bake");
            l.AddRange(new[] { "--h2ek", r.Root, "--scenario", Cyc, "--bsp", "cyclotron", "--dry-run", "--capture-path", "--no-overlap" });
            var res = C.Run(l, 120000);
            Assert.Eq(2, res.Exit, "--capture-path with --no-overlap is an argument error: " + res);
        }
    }
}

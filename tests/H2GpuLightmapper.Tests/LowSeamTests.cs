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
    /// 1.8.0 -- the EXPERIMENTAL option "Fewer lightmap seams" (--low-seam-charts): the tags-only chain cuts the lightmap patches with our own charter. It exists only
    /// in the chain, so nothing may silently bake with the original tool's patches instead. (The charter itself: tests\lowseam\check_charts.py on a run folder.)
    /// </summary>
    internal static class LowSeamTests
    {
        public static IEnumerable<KeyValuePair<string, Action>> All()
        {
            yield return T("low seam: off = no trace in the plan; on = the note, options.lowSeamCharts, the chain's --low-seam-charts, no other argv changes", Plans);
            yield return T("low seam: refused (exit 2) with no chain in the build, with --capture-path, with the scenery permutation fix, from a .map; a warning in AO only / Lightprobes", Refusals);
            yield return T("low seam: the tool write-back can never take over (-NoAutoFallback with -WriteBack only)", NoFallback);
            yield return T("low seam: a capture is reused only by a bake with the same setting; AO only and the probe worker do not compare it; an older record counts as off", Record);
            yield return T("low seam: the window box (label, tooltip, off by default, greyed for a .map)", Window);
        }

        private const string Cyc = @"scenarios\multi\cyclotron\cyclotron";

        private static string Chain()
        {
            string chain = C.Sb.Dir("fake_tagchain_lowseam");
            Directory.CreateDirectory(Path.Combine(chain, "proto"));
            File.WriteAllText(Path.Combine(chain, TagChain.DriverName), "# stand-in: a dry run starts nothing\n");
            File.WriteAllText(Path.Combine(chain, "proto", "e2e_nocap.py"), "# stand-in\n");
            return chain;
        }

        private static List<string> Line(TestRoot r, params string[] extra)
        {
            var l = C.Base("bake");
            l.AddRange(new[] { "--h2ek", r.Root, "--scenario", Cyc, "--bsp", "cyclotron", "--no-install", "--dry-run", "--json" });
            l.AddRange(extra);
            return l;
        }

        private static JObj Plan(TestRoot r, params string[] extra)
        {
            var res = C.Run(Line(r, extra), 120000);
            if (res.Exit != 0) throw new TestFailure("dry run failed: " + res);
            return res.Json();
        }

        private static List<string> Args(JObj p, string id) { return p.Arr("steps").OfType<JObj>().First(s => s.Str("id") == id).Arr("args").Select(x => (string)x).ToList(); }

        private static void Plans()
        {
            var r = C.NewRoot(); string chain = Chain();
            var off = Plan(r, "--mode", "lightmap", "--dev-tagchain", chain);
            var on = Plan(r, "--mode", "lightmap", "--dev-tagchain", chain, "--low-seam-charts");
            Assert.Eq(false, off.Obj("options").Bool("lowSeamCharts"), "off");
            Assert.Eq(true, on.Obj("options").Bool("lowSeamCharts"), "on");
            Assert.True(!off.Arr("notes").Cast<string>().Any(n => n.Contains("fewer lightmap seams")), "off: no note");
            Assert.True(on.Arr("notes").Cast<string>().Any(n => n.StartsWith(BakeOptions.LowSeamNote, StringComparison.Ordinal)), "on: the note");
            Assert.Seq(Args(off, "gpu-bake"), Args(on, "gpu-bake"), "the bake program's argv is the same: the chain makes the patches");
            var o = BakeOptions.Defaults(); o.ScenarioRel = Cyc; o.Bsp = "cyclotron";
            var t = new TagChainPlan { Driver = @"X:\d.py", PyExe = @"X:\py.exe", InstDir = @"X:\inst", SandboxRoot = @"X:\s0", Name = "a0" };
            var a = t.Args(o, @"X:\H2EK", @"X:\f");
            o.LowSeamCharts = true;
            Assert.Seq(a.Concat(new[] { "--low-seam-charts" }).ToList(), t.Args(o, @"X:\H2EK", @"X:\f"), "the chain's argv + --low-seam-charts");
            t.Modern = true;
            Assert.True(t.Args(o, @"X:\H2EK", @"X:\f").Contains("--low-seam-charts"), "Draft Super too");
            Assert.Contains(o.Summary(), "fewer seams on (experimental)", "the summary says it");
        }

        private static void Refusals()
        {
            var r = C.NewRoot(); string chain = Chain();
            Action<string, string, string[]> refused = (what, text, extra) =>
            {
                var res = C.Run(Line(r, extra), 120000);
                Assert.True(res.Exit == 2 && res.ToString().Contains(text), what + ": exit 2 and '" + text + "': " + res);
            };
            refused("no chain in this build", "not part of this build", new[] { "--mode", "lightmap", "--low-seam-charts" });
            refused("the old capture path", "cannot be combined with the old capture path", new[] { "--mode", "lightmap", "--dev-tagchain", chain, "--low-seam-charts", "--capture-path" });
            refused("the scenery permutation fix", "cannot be combined with " + BakeOptions.SceneryPermutationFixLabel, new[] { "--mode", "lightmap", "--dev-tagchain", chain, "--low-seam-charts", "--scenery-permutation-fix" });
            var m = BakeOptions.Defaults(); m.MapPath = @"X:\maps\a.map"; m.Root = r.Root; m.LowSeamCharts = true;
            Assert.True(m.Validate(true).Contains(BakeOptions.LowSeamNotMap), "a .map: refused");
            foreach (var mode in new[] { "ao", "probes" })
            {
                var p = Plan(r, "--mode", mode, "--dev-probes", "--probe-points", "11", "--low-seam-charts");
                Assert.True(p.Arr("warnings").Cast<string>().Any(w => w.StartsWith(BakeOptions.LowSeamLabel + " has no effect in this mode", StringComparison.Ordinal)), mode + ": the warning");
            }
        }

        private static void NoFallback()
        {
            var o = BakeOptions.Defaults(); o.ScenarioRel = Cyc; o.Bsp = "cyclotron";
            Assert.True(!BakePlanner.GpuBakeArgs(o, 200, true, true).Contains("-NoAutoFallback"), "off: the fallback stays");
            o.LowSeamCharts = true;
            Assert.True(BakePlanner.GpuBakeArgs(o, 200, true, true).Contains("-NoAutoFallback"), "on: no tool write-back");
            Assert.True(!BakePlanner.GpuBakeArgs(o, 200, false, false).Contains("-NoAutoFallback"), "a stage-only bake has no fallback to switch off");
        }

        private static void Record()
        {
            string root = C.Sb.Dir("lowseam_rec"), farm = Path.Combine(root, "farm_w200");
            Directory.CreateDirectory(farm);
            foreach (var f in new[] { "surface_lights.bin", "tbuf_sorted.bin" }) File.WriteAllText(Path.Combine(farm, f), "x");
            File.WriteAllText(Path.Combine(farm, "capture_id.json"), "{\"soup_crc32\": \"0x1234abcd\"}");
            var o = BakeOptions.Defaults();
            Func<bool, BakeMode, bool, CaptureIdentity> id = (on, mode, sky) => { o.LowSeamCharts = on; o.Mode = mode; return CaptureIdentity.For(o, null, root, InstLayout.GpuBake, sky, "tt"); };
            Assert.Eq(null, id(true, BakeMode.AoOnly, false).LowSeamCharts, "AO only: not compared (it checks the installed lightmap's patches itself)");
            Assert.Eq(null, id(true, BakeMode.Standard, true).LowSeamCharts, "the probe worker: not compared");
            Assert.Eq((bool?)true, id(true, BakeMode.Lightmap, false).LowSeamCharts, "a lightmap bake: compared");
            Func<CaptureIdentity, string> why = want => { var v = CaptureRecord.Evaluate(farm, want, @"scenarios\m\m\m", "m", false, () => new TagsFingerprint()); return v.Allowed ? "" : v.Reason; };
            foreach (bool made in new[] { false, true })
            {
                Assert.Eq(null, CaptureRecord.Write(farm, id(made, BakeMode.Lightmap, false), @"scenarios\m\m\m", "m", 200, "r", new TagsFingerprint(), DateTime.Now), "record");
                Assert.Eq(made, CaptureRecord.Read(farm).Bool("lowSeamCharts"), "in the record");
                Assert.NotContains(why(id(made, BakeMode.Lightmap, false)), BakeOptions.LowSeamLabel, "same setting: not refused for it");
                Assert.Contains(why(id(!made, BakeMode.Lightmap, false)), BakeOptions.LowSeamLabel, "the other setting: refused, by name");
                Assert.NotContains(why(id(!made, BakeMode.AoOnly, false)), BakeOptions.LowSeamLabel, "AO only takes either");
            }
            Assert.Eq(null, CaptureRecord.Write(farm, id(false, BakeMode.Lightmap, false), @"scenarios\m\m\m", "m", 200, "r", new TagsFingerprint(), DateTime.Now), "record");
            string text = File.ReadAllText(CaptureRecord.PathIn(farm));
            File.WriteAllText(CaptureRecord.PathIn(farm), System.Text.RegularExpressions.Regex.Replace(text, "\"lowSeamCharts\"\\s*:\\s*(true|false),?", ""));
            Assert.NotContains(why(id(false, BakeMode.Lightmap, false)), BakeOptions.LowSeamLabel, "an older record + off");
            Assert.Contains(why(id(true, BakeMode.Lightmap, false)), BakeOptions.LowSeamLabel, "an older record + on: refused");
        }

        private static void Window()
        {
            string x = File.ReadAllText(Path.Combine(C.Project, @"src\H2GpuLightmapper\MainWindow.xaml")), cs = File.ReadAllText(Path.Combine(C.Project, @"src\H2GpuLightmapper\MainWindow.xaml.cs"));
            int i = x.IndexOf("<CheckBox x:Name=\"LowSeamCheck\"", StringComparison.Ordinal);
            Assert.True(i > x.IndexOf("x:Name=\"AdvancedSettings\"", StringComparison.Ordinal), "in the Advanced settings");
            string tag = x.Substring(i, x.IndexOf("/>", i, StringComparison.Ordinal) - i);
            Assert.Contains(tag, "Content=\"" + BakeOptions.LowSeamLabel + "\"", "the label is the constant");
            Assert.NotContains(tag, "IsChecked", "off by default");
            Assert.Contains(cs, "Text = BakeOptions.LowSeamTip", "the tooltip is the constant");
            Assert.Contains(cs, "o.LowSeamCharts = LowSeamCheck.IsChecked == true && !IsMapSource;", "the box reaches the bake; never for a .map");
            Assert.Contains(cs, "LowSeamCheck.IsEnabled = !IsMapSource;", "greyed for a .map");
        }
    }
}

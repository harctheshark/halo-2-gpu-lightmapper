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
    /// 1.7.0 Draft Super: a fast path-traced bake (the tags-only chain with --modern, modern_pt.exe, build_vertdir, lm_tagwriter --stitch-seams), never the 2004 tool, never
    /// the capture path. Pure tests of the option refusals and the chain argv; dry runs of the plan; end-to-end bakes in a sandbox H2EK with stand-ins for the four tools
    /// (fixtures\fake_draft_tools.py) and the real lmw_install; the "no DirectX ray tracing" paths (simulated and reported by the path tracer's --check-dxr).
    /// </summary>
    internal static class DraftTests
    {
        public static IEnumerable<KeyValuePair<string, Action>> All()
        {
            yield return T("draft 1.7.0 options: every option Draft Super cannot honour is refused with one plain line ('Draft Super: ...'); the plain Draft options and every other quality stay valid", Refusals);
            yield return T("draft 1.7.0 chain argv: --modern adds the switch and runs quality super; the plan JSON of the chain carries 'modern' only for Draft", ChainArgs);
            yield return T("draft 1.7.0 dry: the plan = chain --modern, modern_pt --run, build_vertdir --stamp, lm_tagwriter --stitch-seams, lmw_validate, stage check, final stage copy (+ backup / install / verify); no bake program; the Super plan has no draft key", DryPlan);
            yield return T("draft 1.7.0 CLI: --quality draft parses; --photons with it, AO, probes mode, --capture-path, --reuse-capture, a .map ... are refused (exit 2) in plain words; a payload without the path tracer is refused", CliRefusals);
            yield return T("draft 1.7.0 no DXR: --dev-simulate-no-dxr refuses (dry run and real run) before anything is written; a GPU whose --check-dxr says no refuses before the chain starts", NoDxr);
            yield return T("draft 1.7.0 window: the in-process DXR probe (which hides / shows Draft Super) gives the same yes / no as the real modern_pt.exe --check-dxr on this PC", ProbeAgrees);
            yield return T("draft 1.7.0 e2e stage only: chain, path tracer, vertdir, writer, validate run in order (no bake program, no tool), the stage is copied to the run's final_stage, the live tags are untouched", EndToEndStageOnly);
            yield return T("draft 1.8.0 e2e: a warning of the tags-only chain is a visible warning and is in the run summary; a clean bake says nothing", ChainWarnings);
            yield return T("draft 1.7.0 e2e install: the stage is installed with the real lmw_install (backup first) and verified; every child ran with no GPULM_ variables", EndToEndInstall);
            yield return T("draft 1.8.0 light probes: dry plan and e2e on triplicate (11 points) in both modes: the complete probe-ready chain, the draft lightmap, then the Super probe pass on the same run folder, merged into the stage and installed", Probes);
            yield return T("draft 1.7.0 e2e failures: a failing chain / path tracer / writer / missing stage stops the bake (exit 3), never falls back to the capture path, and writes nothing to the tags", Failures);
        }

        private const string Cyc = @"scenarios\multi\cyclotron\cyclotron";
        private static string _pd, _pdNoDxr;
        private static string Payload { get { return _pd ?? (_pd = C.BuildPayload(C.Sb.Dir("payload_draft"), draftEngine: 1)); } }
        private static string PayloadNoDxr { get { return _pdNoDxr ?? (_pdNoDxr = C.BuildPayload(C.Sb.Dir("payload_draft_nodxr"), draftEngine: 2)); } }

        private static BakeOptions Draft()
        {
            var o = BakeOptions.Defaults();
            o.Root = @"X:\H2EK"; o.ScenarioRel = Cyc; o.Bsp = "cyclotron"; o.Quality = Quality.Draft; o.Mode = BakeMode.Lightmap;
            return o;
        }

        private static void Refusals()
        {
            var ok = Draft();
            Assert.Eq(0, ok.Validate(false).Count, "plain Draft Super lightmap options are valid (no Custom engine needed): " + string.Join("; ", ok.Validate(false)));
            Assert.True(ok.IsDraft && ok.QualityToken == "draft" && BakeOptions.DraftLabel == "Draft Super", "token and label");
            var std = Draft(); std.Mode = BakeMode.Standard;
            Assert.Eq(0, std.Validate(false).Count, "Standard mode is valid (1.8.0: a BSP with probe points gets its light probes in both modes)");
            var cases = new Dictionary<string, Action<BakeOptions>>
            {
                { "AO", o => o.Ao = true },
                { "AO only", o => { o.Mode = BakeMode.AoOnly; o.Ao = true; } },
                { "light probes", o => o.Mode = BakeMode.Probes },
                { "seam stitch only", o => o.Mode = BakeMode.SeamStitch },
                { "old capture path", o => o.CapturePath = true },
                { "reuse capture", o => o.ReuseCapture = true },
                { "no overlap", o => o.NoOverlap = true },
                { "scenery permutation fix", o => o.SceneryPermutationFix = true },
                { "fill wide holes", o => o.FillWideHoles = true },
                { "rebake hint", o => o.RebakeHint = true },
                { "force compat", o => o.ForceCompat = true },
                { "responsive", o => o.Responsive = true },
                { "direct samples", o => { o.DirectSamplesOptIn = true; o.DirectSamples = 4; } },
                { "photons", o => o.Photons = 30000000 },
                { "rays", o => o.Rays = 8 },
                { "fixes off", o => o.Fixes = false },
                { "a .map bake", o => { o.MapPath = @"X:\maps\m.map"; o.ScenarioRel = null; } },
            };
            foreach (var kv in cases)
            {
                var o = Draft(); kv.Value(o);
                var e = o.Validate(true);
                Assert.True(e.Any(x => x.StartsWith("Draft Super: ", StringComparison.Ordinal)), "refused with a plain Draft Super line: " + kv.Key + " -> " + string.Join(" | ", e));
                Assert.True(e.Where(x => x.StartsWith("Draft Super: ", StringComparison.Ordinal)).All(x => !x.Contains("\n")), "one line each: " + kv.Key);
            }
            // the same options on the other qualities are not Draft's business
            var sup = BakeOptions.Defaults(); sup.Root = @"X:\H2EK"; sup.ScenarioRel = Cyc; sup.Bsp = "cyclotron"; sup.Ao = true; sup.CapturePath = true; sup.ExactVertexLighting = true;
            Assert.True(!sup.Validate(false).Any(x => x.IndexOf("Draft", StringComparison.Ordinal) >= 0), "Super keeps its options");
            Assert.True(BakeOptions.DraftTip.Contains("RTX 20-series") && BakeOptions.DraftTip.StartsWith("Fast path-traced preview bake. Not faithful to the original tool.", StringComparison.Ordinal), "the tooltip text");
        }

        private static void ChainArgs()
        {
            var o = Draft();
            var t = new TagChainPlan { Driver = @"X:\inst\tagchain\tagchain_app.py", PyExe = @"X:\rt\py.exe", InstDir = @"X:\inst", SandboxRoot = @"X:\w\_tagchain\s0", Name = "a0", Modern = true };
            t.PyArgs.Add("-s"); t.PyArgs.Add("-B");
            var a = t.Args(o, @"X:\H2EK", @"X:\farms\farm_w200");
            int q = a.IndexOf("--quality");
            Assert.True(q > 0 && a[q + 1] == "super", "the chain runs the super quality (the quality token of Draft is never given to it)");
            Assert.True(a.Contains("--modern") && !a.Contains("--overlap") && !a.Contains("--probe-ready"), "--modern, no overlap");
            var ap = t.Args(o, @"X:\H2EK", @"X:\farms\farm_w200", true);
            Assert.True(ap.Contains("--probe-ready") && !ap.Contains("--modern") && ap[ap.IndexOf("--quality") + 1] == "super", "1.8.0: with light probes the chain is complete (the probe pass needs what --modern leaves out) and probe-ready");
            Assert.True(t.ToJson().Bool("modern") == true, "the plan JSON names it");
            var s = BakeOptions.Defaults(); s.ScenarioRel = Cyc; s.Bsp = "cyclotron";
            var plain = new TagChainPlan { Driver = t.Driver, PyExe = t.PyExe, InstDir = t.InstDir, SandboxRoot = t.SandboxRoot, Name = "a0" };
            Assert.True(!plain.Args(s, @"X:\H2EK", @"X:\farms\farm_w200").Contains("--modern") && !plain.ToJson().Has("modern"), "Super's chain argv and plan JSON are unchanged");
        }

        private static List<string> Cli(string payload, TestRoot r, bool dry, params string[] extra)
        {
            var res = Run(payload, r, dry, extra);
            return new List<string> { res.Exit.ToString(), res.Out + "\n" + res.Err };
        }

        private static CliResult Run(string payload, TestRoot r, bool dry, params string[] extra)
        {
            var l = C.Base("bake"); l[l.IndexOf("--payload-dir") + 1] = payload;
            l.AddRange(new[] { "--h2ek", r.Root, "--scenario", Cyc, "--bsp", "cyclotron", "--mode", "lightmap" });
            if (dry) l.AddRange(new[] { "--dry-run", "--json" });
            else l.AddRange(new[] { "--dev-skip-preflight", "--dev-skip-gpucheck", "--lock-wait-min", "1", "--lock-poll-s", "0.5" });
            l.AddRange(extra);
            return C.Run(l, dry ? 120000 : 300000);
        }

        private static List<JObj> Steps(JObj p) { return p.Arr("steps").OfType<JObj>().ToList(); }
        private static List<string> Args(JObj s) { return s.Arr("args").Select(x => (string)x).ToList(); }

        private static void DryPlan()
        {
            var r = C.NewRoot();
            var res = Run(Payload, r, true, "--quality", "draft", "--no-install");
            Assert.Eq(0, res.Exit, "Draft dry run: " + res);
            var p = res.Json();
            var ids = Steps(p).Select(s => s.Str("id")).ToList();
            Assert.Seq(new[] { "map-query", "draft-chain", "draft-pt", "draft-vertdir", "draft-writer", "validate-final", "stage-check", "copy-final-stage" }, ids, "the stage-only Draft plan");
            Assert.True(!ids.Contains("gpu-bake") && !ids.Contains("gpu-bake-fallback"), "no bake program, no capture-path fallback step");
            Assert.True(p.Obj("options").Str("quality") == "draft", "the options say draft");
            var draft = p.Obj("draft");
            Assert.True(draft != null && draft.Bool("notCpuFaithful") == true && (draft.Str("modernPt") ?? "").EndsWith(@"modern\modern_pt.exe", StringComparison.OrdinalIgnoreCase), "the draft key names the path tracer");
            var chain = Steps(p).First(s => s.Str("id") == "draft-chain");
            Assert.True(Args(chain).Contains("--modern") && Args(chain).Contains("--farm"), "the chain argv");
            var pt = Steps(p).First(s => s.Str("id") == "draft-pt");
            Assert.Seq(new[] { "--run", p.Str("out") }, Args(pt), "modern_pt --run FARM");
            var vd = Steps(p).First(s => s.Str("id") == "draft-vertdir");
            Assert.True(Args(vd).Last() == "--stamp" && Args(vd).Contains(p.Str("out")), "build_vertdir FARM --stamp");
            var wr = Steps(p).First(s => s.Str("id") == "draft-writer");
            var wa = Args(wr);
            Assert.True(wa.Contains("--stitch-seams") && wa.Contains("--tool") && wa.Contains("--run-dir") && wa[wa.IndexOf("--stage") + 1].EndsWith("tagw_stage", StringComparison.OrdinalIgnoreCase), "the writer argv");
            Assert.Eq(@"scenarios\multi\cyclotron\cyclotron_cyclotron_lightmap", wa[wa.IndexOf("--lightmap-name") + 1], "the lightmap name");
            foreach (var s in Steps(p).Where(x => x.Str("kind") == "process"))
                Assert.True(!(s.Str("exe") ?? "").EndsWith("tool_fast.exe", StringComparison.OrdinalIgnoreCase) && !(s.Str("exe") ?? "").EndsWith("tool.exe", StringComparison.OrdinalIgnoreCase), "no step runs the 2004 tool: " + s.Str("id"));
            Assert.True(p.Arr("uiSteps").Cast<string>().SequenceEqual(new[] { "Preflight", "Capture", "GpuBake", "TagWriter" }), "the UI steps: " + string.Join(",", p.Arr("uiSteps").Cast<string>()));
            // with install: the backup first, the install and the verify last
            var inst = Run(Payload, r, true, "--quality", "draft").Json();
            var iids = Steps(inst).Select(s => s.Str("id")).ToList();
            Assert.True(iids[0] == "map-query" && iids[1] == "backup" && iids.Skip(iids.Count - 2).SequenceEqual(new[] { "install", "verify" }), "install plan: " + string.Join(",", iids));
            // Super: the plan keeps no trace of Draft
            var sup = Run(Payload, r, true, "--quality", "super", "--no-install").Json();
            Assert.True(!sup.Has("draft") && !Steps(sup).Any(s => s.Str("id").StartsWith("draft-", StringComparison.Ordinal)), "the Super plan has no draft key and no draft step");
        }

        private const string Tri = @"scenarios\multi\triplicate\triplicate";

        private static CliResult RunTri(TestRoot r, bool dry, string mode, params string[] extra)
        {
            var l = C.Base("bake"); l[l.IndexOf("--payload-dir") + 1] = Payload;
            l.AddRange(new[] { "--h2ek", r.Root, "--scenario", Tri, "--bsp", "triplicate", "--mode", mode, "--quality", "draft", "--dev-probes" });
            if (dry) l.AddRange(new[] { "--dry-run", "--json", "--probe-points", "11" });
            else l.AddRange(new[] { "--dev-skip-preflight", "--dev-skip-gpucheck", "--lock-wait-min", "1", "--lock-poll-s", "0.5" });
            l.AddRange(extra);
            return C.Run(l, dry ? 120000 : 300000);
        }

        private static void Probes()
        {
            foreach (var mode in new[] { "lightmap", "standard" })
            {
                var r = C.NewRoot();
                var res = RunTri(r, true, mode);
                Assert.Eq(0, res.Exit, mode + ": Draft on a probe BSP plans: " + res);
                var p = res.Json();
                Assert.Seq(new[] { "map-query", "backup", "draft-chain", "draft-pt", "draft-vertdir", "draft-writer", "validate-final", "stage-check", "copy-final-stage", "probe-bake", "sh-merge", "validate-final", "install", "verify" },
                           Steps(p).Select(s => s.Str("id")).ToList(), mode + ": the plan");
                var chain = Args(Steps(p).First(s => s.Str("id") == "draft-chain"));
                Assert.True(chain.Contains("--probe-ready") && !chain.Contains("--modern"), mode + ": the complete, probe-ready chain");
                var pb = Args(Steps(p).First(s => s.Str("id") == "probe-bake"));
                string wn = p.Long("worker").ToString();
                Assert.True(pb[pb.IndexOf("--quality") + 1] == "super" && pb.Contains("--skip-capture") && !pb.Contains("--reuse-lattice"), mode + ": the probe pass runs at Super on the run folder and makes its own lattice");
                Assert.True(pb[pb.IndexOf("--farm") + 1] == p.Str("out") && pb[pb.IndexOf("--worker") + 1] == wn && !p.Long("probeWorker").HasValue, mode + ": the same run folder, no probe worker");

                string before = SafeFs.Md5File(r.TriLtmp);
                var run = RunTri(r, false, mode);
                Assert.Eq(0, run.Exit, mode + ": Draft bake with light probes: " + run);
                Assert.Seq(new[] { "tagchain", "modern_pt", "build_vertdir", "lm_tagwriter", "lmw_validate", "gpu_lightprobes", "gpu_bake", "sh_stage", "lmw_validate" }, Tools(r), mode + ": the calls in order");
                byte[] b = File.ReadAllBytes(r.TriLtmp);
                Assert.True(SafeFs.Md5File(r.TriLtmp) != before && System.Text.Encoding.ASCII.GetString(b, b.Length - 8, 8) == "SHSHSHSH", mode + ": the installed lightmap holds the baked probes");
                Assert.True(System.Text.Encoding.ASCII.GetString(b, 0, 10) == "FAKE DRAFT", mode + ": and is the draft lightmap");
            }
        }

        private static void CliRefusals()
        {
            var r = C.NewRoot();
            var ok = Cli(Payload, r, true, "--quality", "draft");
            Assert.Eq("0", ok[0], "--quality draft parses: " + ok[1]);
            Assert.Eq("0", Cli(Payload, r, true, "--quality", "draft", "--exact-vertex-lighting")[0], "1.8.0: the old --exact-vertex-lighting flag is accepted everywhere and changes nothing");
            var photons = Cli(Payload, r, true, "--quality", "draft", "--photons", "30000000");
            Assert.Eq("2", photons[0], "--photons with Draft is an argument error");
            var bad = new[]
            {
                new[] { "--ao" }, new[] { "--capture-path" }, new[] { "--reuse-capture" }, new[] { "--scenery-permutation-fix" }, new[] { "--fill-wide-holes" },
                new[] { "--responsive" }, new[] { "--no-overlap" }, new[] { "--rebake-hint" }, new[] { "--force-compat" }, new[] { "--direct-samples", "4" },
            };
            foreach (var extra in bad)
            {
                var a = new List<string> { "--quality", "draft" }; a.AddRange(extra);
                var c = Cli(Payload, r, true, a.ToArray());
                Assert.Eq("2", c[0], string.Join(" ", extra) + " is refused: " + c[1]);
                Assert.Contains(c[1], "Draft Super", "the line names Draft Super (" + string.Join(" ", extra) + ")");
            }
            // modes that bake no lightmap: the lightmap mode is the only one besides Standard
            var l = C.Base("bake"); l[l.IndexOf("--payload-dir") + 1] = Payload;
            l.AddRange(new[] { "--h2ek", r.Root, "--scenario", Cyc, "--bsp", "cyclotron", "--mode", "probes", "--quality", "draft", "--dry-run", "--json" });
            var probes = C.Run(l, 120000);
            Assert.Eq(2, probes.Exit, "--mode probes with Draft: " + probes);
            // a payload without the path tracer (the default test payload): refused with the reason
            var np = Cli(C.PayloadDir, r, true, "--quality", "draft");
            Assert.Eq("2", np[0], "no path tracer in the payload: " + np[1]);
            Assert.Contains(np[1], "path tracer", "the reason");
        }

        private static string[] Tools(TestRoot r) { return r.Calls().Where(c => c.Str("tool") != "scan_scenery").Select(c => c.Str("tool")).ToArray(); }

        private static void NoDxr()
        {
            // 1. simulated: a dry run and a real run refuse in one line, before the preflight / unpack / any write
            var r = C.NewRoot();
            var dry = Cli(Payload, r, true, "--quality", "draft", "--dev-simulate-no-dxr");
            Assert.Eq("2", dry[0], "simulated no DXR, dry run: " + dry[1]);
            Assert.Contains(dry[1], "ray tracing", "the reason names ray tracing");
            var real = Cli(Payload, r, false, "--quality", "draft", "--no-install", "--dev-simulate-no-dxr");
            Assert.Eq("2", real[0], "simulated no DXR, real run: " + real[1]);
            Assert.True(r.Calls().Count == 0, "nothing was started");
            Assert.True(!Directory.Exists(Path.Combine(r.Work, "_runtime")) && !Directory.Exists(r.Farm(200)), "nothing was unpacked or created");
            // Super is not affected by the simulation
            var sup = Cli(Payload, r, true, "--quality", "super", "--dev-simulate-no-dxr");
            Assert.Eq("0", sup[0], "Super does not need DXR: " + sup[1]);
            // 2. a GPU without DXR 1.1: modern_pt --check-dxr exits 1; the bake stops before the chain
            var r2 = C.NewRoot();
            string live = File.ReadAllText(r2.CycLtmp);
            var res = Run(PayloadNoDxr, r2, false, "--quality", "draft", "--no-install");
            Assert.Eq(2, res.Exit, "no DXR 1.1: " + res);
            Assert.Contains(res.Out + res.Err, "ray tracing", "the reason names ray tracing");
            Assert.True(r2.Calls().Count == 0, "the capability check is the app's own call (no logged tool ran: no chain, no bake program)");
            Assert.Eq(live, File.ReadAllText(r2.CycLtmp), "the live lightmap is untouched");
        }

        private static void ProbeAgrees()
        {
            string mp = Path.Combine(C.Project, @"build\modern_pt\modern_pt.exe");
            if (!File.Exists(mp)) throw new TestSkip("no build\\modern_pt\\modern_pt.exe to compare with");
            var p = DxrProbe.Check();
            Assert.True(!p.Inconclusive, "the probe ran: " + p.Text);
            var psi = new System.Diagnostics.ProcessStartInfo(mp, "--check-dxr") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = Path.GetDirectoryName(mp) };
            using (var pr = System.Diagnostics.Process.Start(psi))
            {
                string o = pr.StandardOutput.ReadToEnd() + pr.StandardError.ReadToEnd();
                Assert.True(pr.WaitForExit(60000), "modern_pt --check-dxr finished");
                Assert.Eq(pr.ExitCode == 0, p.Ok, "probe '" + p.Text + "' vs modern_pt (exit " + pr.ExitCode + ") '" + o.Trim() + "'");
            }
        }

        private static List<JObj> Calls(TestRoot r, string tool) { return r.Calls().Where(c => c.Str("tool") == tool).ToList(); }
        private static List<string> Argv(JObj c) { return c.Arr("argv").Select(x => (string)x).ToList(); }

        private static string FinalStage(TestRoot r)
        {
            var d = Directory.Exists(r.Work) ? Directory.GetDirectories(r.Work, "final_stage", SearchOption.AllDirectories).FirstOrDefault() : null;
            if (d == null) throw new TestFailure("no final_stage folder under " + r.Work);
            return d;
        }

        private static void EndToEndStageOnly()
        {
            var r = C.NewRoot();
            string before = File.ReadAllText(r.CycLtmp);
            var res = Run(Payload, r, false, "--quality", "draft", "--no-install");
            Assert.Eq(0, res.Exit, "Draft stage-only bake: " + res);
            var tools = Tools(r);
            // the check-dxr call of the app's capability test comes first; then the four tools and the validator, in order
            Assert.Seq(new[] { "tagchain", "modern_pt", "build_vertdir", "lm_tagwriter", "lmw_validate" }, tools, "the calls in order");
            Assert.True(!tools.Contains("gpu_bake"), "no bake program ran");
            Assert.True(r.Calls().All(c => c.Bool("has_gpulm") != true && c.Str("tool") != "gpu_bake"), "no GPULM_ variable reached any child");
            Assert.True(Argv(Calls(r, "modern_pt")[0]).Contains("--run"), "the path tracer ran --run on the worker folder (the capability check is the app's own call)");
            var chain = Argv(Calls(r, "tagchain")[0]);
            Assert.True(chain.Contains("--modern") && chain[chain.IndexOf("--quality") + 1] == "super" && !chain.Contains("--overlap"), "the chain ran --modern, quality super, no overlap");
            var wr = Argv(Calls(r, "lm_tagwriter")[0]);
            Assert.True(wr.Contains("--stitch-seams"), "the writer stitches the seams");
            Assert.Eq(@"scenarios\multi\cyclotron\cyclotron_cyclotron_lightmap", wr[wr.IndexOf("--lightmap-name") + 1], "--lightmap-name");
            Assert.True(wr[wr.IndexOf("--tool") + 1].EndsWith("tool_fast.exe", StringComparison.OrdinalIgnoreCase), "--tool is only an argument (nothing ever ran the tool: no 'tool' call was logged)");
            string fin = FinalStage(r);
            Assert.True(File.Exists(Path.Combine(fin, "tagw_report.json")) && Directory.GetFiles(fin, "*.scenario_structure_lightmap").Length == 1, "the final stage holds the writer's set");
            Assert.Eq(before, File.ReadAllText(r.CycLtmp), "the live lightmap is untouched by a stage-only bake");
            Assert.Contains(res.Out, "Draft Super", "the run says what it is");
        }

        private static void ChainWarnings()
        {
            var r = C.NewRoot();
            r.Control("draft_chain=warn");
            var res = Run(Payload, r, false, "--quality", "draft", "--no-install");
            Assert.Eq(0, res.Exit, "the bake still ends as done: " + res);
            Assert.Contains(res.Out, @"the texture X:\tags\wall.bitmap is read differently", "the texture warning reaches the log");
            Assert.Contains(res.Out, "WARNING from the capture made from the tags: 07_other: *** a warning the app does not know", "an unknown chain warning is shown too");
            string st = Directory.GetFiles(r.Work, "status.json", SearchOption.AllDirectories).Select(File.ReadAllText).FirstOrDefault() ?? "";
            Assert.Contains(st, "qualityWarnings", "status.json lists it");
            Assert.Contains(st, "1 texture is read differently than the original tool reads it", "and the run summary says it");
            var r2 = C.NewRoot();
            var clean = Run(Payload, r2, false, "--quality", "draft", "--no-install");
            Assert.True(clean.Exit == 0 && !clean.Out.Contains("read differently") && !Directory.GetFiles(r2.Work, "status.json", SearchOption.AllDirectories).Any(f => File.ReadAllText(f).Contains("qualityWarnings")), "a clean bake says nothing");
        }

        private static void EndToEndInstall()
        {
            var r = C.NewRoot();
            string before = File.ReadAllText(r.CycLtmp);
            var res = Run(Payload, r, false, "--quality", "draft");
            Assert.Eq(0, res.Exit, "Draft install bake: " + res);
            string now = File.ReadAllText(r.CycLtmp);
            Assert.True(now != before && now.StartsWith("FAKE DRAFT cyclotron_cyclotron_lightmap.scenario_structure_lightmap", StringComparison.Ordinal) && now.EndsWith("stitch=True", StringComparison.Ordinal), "the live lightmap is the Draft stage: " + now);
            Assert.True(File.ReadAllText(Path.Combine(r.CycDir, "cyclotron_cyclotron_lightmap_radiance_bitmaps_0.bitmap")) == "LIVE radiance cyclotron", "the radiance bitmap is untouched");
            Assert.True(Directory.Exists(Path.Combine(r.Work, "_TAGBAK_ui")) && Directory.GetDirectories(Path.Combine(r.Work, "_TAGBAK_ui")).Length == 1, "the live set was backed up first");
            Assert.True(!Tools(r).Contains("gpu_bake"), "no bake program ran");
        }

        private static void Failures()
        {
            var cases = new[]
            {
                new { Knob = "draft_chain=fail", Why = "tags-only chain", Calls = new[] { "tagchain" } },
                new { Knob = "draft_pt=fail", Why = "path tracer", Calls = new[] { "tagchain", "modern_pt" } },
                new { Knob = "draft_vertdir=fail", Why = "build_vertdir", Calls = new[] { "tagchain", "modern_pt", "build_vertdir" } },
                new { Knob = "draft_writer=fail", Why = "tag writer", Calls = new[] { "tagchain", "modern_pt", "build_vertdir", "lm_tagwriter" } },
                new { Knob = "draft_writer=6", Why = "4096", Calls = new[] { "tagchain", "modern_pt", "build_vertdir", "lm_tagwriter" } },
                new { Knob = "draft_writer=nostage", Why = "stage", Calls = new[] { "tagchain", "modern_pt", "build_vertdir", "lm_tagwriter", "lmw_validate" } },
            };
            foreach (var c in cases)
            {
                var r = C.NewRoot();
                string before = File.ReadAllText(r.CycLtmp);
                r.Control(c.Knob);
                var res = Run(Payload, r, false, "--quality", "draft");
                Assert.Eq(3, res.Exit, c.Knob + ": the bake fails: " + res);
                Assert.Contains(res.Out + res.Err, c.Why, c.Knob + ": the reason says what failed");
                Assert.Seq(c.Calls, Tools(r), c.Knob + ": the calls (nothing after the failing step, never a bake program)");
                Assert.Eq(before, File.ReadAllText(r.CycLtmp), c.Knob + ": the live lightmap is untouched");
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using H2GpuLightmapper.App;
using H2GpuLightmapper.Cli;
using H2GpuLightmapper.Core.Run;
using H2GpuLightmapper.Core.Safety;
using H2GpuLightmapper.Core.Util;
using H2GpuLightmapper.Pipeline;
using static H2GpuLightmapper.Tests.Program;

namespace H2GpuLightmapper.Tests
{
    /// <summary>In-process unit tests of the exe's own classes (options, CLI parsing, planner argv, capture record + reuse gate,
    /// tags fingerprint, history / ETA, map-query parsing).</summary>
    internal static class UnitTests
    {
        public static IEnumerable<KeyValuePair<string, Action>> All()
        {
            yield return T("unit: option defaults reset every launch (Super / Standard / AO off 1.0 0.5 / new capture / install)", Defaults);
            yield return T("unit: option validation (ranges, Custom flag, AO in Probes, workers 149 / 60)", Validation);
            yield return T("unit: scenario normalisation + AO tag + custom chunk", Helpers);
            yield return T("unit: CLI parsing (strict: unknown option, missing value, --photons without custom)", CliParsing);
            yield return T("unit: gpu_bake argv = run_bake.ps1's production order (+ P2 custom last)", GpuBakeArgs);
            yield return T("unit: X1 GPU limits (VRAM part sizing, 24 GB = production argv, D3D11 cap on small cards) + probe-count limit + gpucheck VRAM + NormalizeRoot", X1Limits);
            yield return T("unit 0.6.10: 8 GB sizing uses the engine's 1.5 GiB reserve (13,265,749 rows), the lattice notice states the measured need", Lv8GbSizing);
            yield return T("unit 0.6.10: Custom photon guard: 8 GB allows up to 100 M, 6 GB refuses 100 M saying 57 M fit (warns above that), 4 GB refuses 50 M; Super / 24 GB never", LvCustomPhotonGuard);
            yield return T("unit: capture record + reuse gate rules (crc, quality, P / MC, fixes, binaries, probes, tags)", ReuseGate);
            yield return T("unit: tags fingerprint excludes this BSP's outputs, Sapien auto-backups and the tool's temp_scenario scratch; diff lists changes", Fingerprint);
            yield return T("unit: after our install only the .scenario line is restamped; other changes keep warning", Restamp);
            yield return T("unit 0.6.6: reuse gate is content-aware (identical re-save ignored, old records keep mtime) and relevance-aware (only bake-relevant changes ask)", ReuseContent066);
            yield return T("unit 0.6.6: relevance = scenario folder / BSP / scenery-shader-light-sky tags / the bitmaps + render_models the tag-reference walk reaches", Relevance066);
            yield return T("unit 1.8.0: reuse check follows the scenario's resource files into other folders, and what is placed only there; other maps' resource files do not ask", ReuseResources180);
            yield return T("unit 1.8.0: a capture made with other capture code (or before 1.8.0) is refused; the id follows chain / hook / engine scripts / tag writer only", ReuseCaptureCode180);
            yield return T("unit 1.8.0: quality fallbacks (directions, texture, probes, constants, unknown chain warnings) are recognised, one warning each, and summed up", QualityWarnings180);
            yield return T("unit: history + Custom ETA scaling", HistoryEta);
            yield return T("unit: map-query result parsing", MapQueryParse);
            yield return T("unit 1.0: map query: empty instanced geometry (emptyInstances / clusters / bspError parsed, absent in an old result, never part of Ok) + the warning texts (0 / 1 / 6 names, 1 cluster vs many)", MapQueryEmptyInstances);
            yield return T("unit 1.0: map query run on a production BSP (read only): no empty instanced geometry, the BSP's clusters counted", MapQueryEmptyInstancesRealNone);
            yield return T("unit 1.0: map query run on H2LM_TEST_EMPTYINST_SCENARIO (read only; skipped when unset): its empty instanced geometry is found", MapQueryEmptyInstancesRealSome);
            yield return T("unit 0.6.4: cross-folder BSP picker: every structure_bsps entry by tag path, other folders labelled 'name  (from folder)', old engine keeps the beside-the-scenario list, ambiguity / missing tag notes, options (BspRel validation, summary, tag file)", CrossFolderPicker);
            yield return T("unit 0.6.4: cross-folder BSP engine gate (the engine's parameter list declares -WriterOnly and -ToolOverlay): new engine supported, older engine / Custom engine / no payload refused with the plain sentence", CrossFolderGate);
            yield return T("unit 0.6.4: write-back fallback detector: the engine's three direct->tool lines (and a tool->direct one) are recognised, ordinary lines and the shell's own warning are not; warning + summary texts", FallbackDetect);
            yield return T("unit 0.6.6: tolerated stage deviation: lmw_validate WARN / 'filled N uncovered texel(s)' lines are recognised (one warning per kind, own text ignored, ordinary lines not); OUT\\tagw_validate.json with failed checks is a stage problem, WARN-only / clean / stale / missing is not", StageWarningDetect);
            yield return T("unit: review fixes: on-disk case, install-without-layer flags, the undo time rule, --probes-fallback", ReviewFixes);
            yield return T("unit: V6 --install-retries: parsing (ranges, needs an install) + the Retry answers (N yes, then no; a cancel ends the wait)", InstallRetries);
            yield return T("unit: X2 Keep PC responsive: unticked argv byte-identical, ticked = + -Responsive last on every gpu_bake argv (36 combinations), --responsive, labels", X2Responsive);
            yield return T("unit: W2 2004 Exact Vertex Lighting?: unticked argv byte-identical, ticked = + -ExactVertexLighting last on every gpu_bake argv (72 combinations, with and without -Responsive), --exact-vertex-lighting, labels", W2ExactVertex);
            yield return T("unit: Scenery Multi Permutation Fix: unticked argv byte-identical, ticked = + -SceneryOwnPermutationOnly last on every gpu_bake argv (144 combinations), --scenery-permutation-fix, labels, summary", SceneryPermArgv);
            yield return T("unit 0.6.5: the python driver marker (SPLIT_BSP_SUPPORT = 1): column 0, comment allowed, not a longer name / other value / indented / string-embedded, fails closed", SplitBspMarker);
            yield return T("unit: Scenery Multi Permutation Fix engine gate: param-block parser (comments / strings / types), the real engines' param blocks, the payload gate (Super, Custom), disabled-when-unsupported", SceneryPermEngineGate);
            yield return T("unit: Scenery Multi Permutation Fix capture identity: a capture is reusable only by a bake with the same setting (older records count as off; the probe capture never carries it)", SceneryPermCaptureIdentity);
            yield return T("unit: W2 run folder label (<= 20 chars), tagbak, and Undo / the Logs button keep working for OLD-style run folders (<ts>_<leaf>_<bsp>, tag_backup_before_writeback)", W2RunFolders);
            yield return T("unit: X2 live VRAM sizing: a normal desktop (<= 3 GiB held) = today's argv on every card; a game on top shrinks the parts with a note; gpucheck live figures", X2LiveVram);
            yield return T("unit: X2 TDR message: the three device-loss signatures -> the plain explanation (parser, log file, composition)", X2TdrMessage);
            yield return T("unit: U3 the direct writer's pre-flight refusal is recognised only before any phase (not a later failure, a cancel, an exit 0)", DirectWriterCannotRun);
        }

        // ------------------------------------------------------------------ X2: Keep PC responsive / live VRAM / TDR message

        private static void X2Responsive()
        {
            var o = BakeOptions.Defaults(); o.ExactVertexLighting = false /* the base argv; the default adds one switch, see GpuBakeArgs */; o.ScenarioRel = @"scenarios\multi\cyclotron\cyclotron"; o.Bsp = "cyclotron";
            Assert.Eq(false, o.Responsive, "default: unticked");
            Assert.True(!o.Summary().Contains("responsive"), "unticked: the summary says nothing");
            var six = GpuLimits.Compute(6L << 30, "t", 0);                 // -MaxCallsPerPart and -BufCapMB present
            int combos = 0;
            foreach (var lim in new GpuLimits[] { null, GpuLimits.Compute(25310527488L, "t", 0), six })
                foreach (bool wb in new[] { true, false })
                    foreach (bool sc in new[] { true, false })
                        foreach (var q in new[] { Quality.Low, Quality.Super, Quality.Custom })
                        {
                            o.Quality = q; o.Photons = 20000000; o.Rays = 8;
                            o.Responsive = false;
                            var off = BakePlanner.GpuBakeArgs(o, 200, wb, sc, lim);
                            Assert.True(!off.Contains("-Responsive"), "unticked: no -Responsive");
                            o.Responsive = true;
                            var on = BakePlanner.GpuBakeArgs(o, 200, wb, sc, lim);
                            Assert.Seq(off.Concat(new[] { "-Responsive" }).ToList(), on, "ticked = the unticked argv + -Responsive LAST (wb " + wb + ", skip " + sc + ", " + q + ")");
                            combos++;
                        }
            Assert.Eq(36, combos, "36 argv combinations compared");
            // the unticked argv is the literal production one (byte-for-byte what 0.6.2 builds)
            o.Responsive = false; o.Quality = Quality.Super;
            Assert.Seq(new[] { "-Scenario", @"scenarios\multi\cyclotron\cyclotron", "-Bsp", "cyclotron", "-Worker", "200", "-Quality", "super", "-WriteBack", "-SceneryFix", "-PluckerFix", "-WriteBackMode", "direct" },
                       BakePlanner.GpuBakeArgs(o, 200, true, false), "unticked production argv");
            o.Responsive = true;
            Assert.Contains(o.Summary(), "responsive on", "the summary (plan + log) says 'responsive on'");
            // CLI
            var a = P("--h2ek", @"C:\H2", "--scenario", "s", "--bsp", "b", "--responsive");
            var co = CliMain.BakeOptionsFrom(a);
            Assert.Eq(0, a.Errors.Count, "no errors: " + string.Join("; ", a.Errors));
            Assert.Eq(true, co.Responsive, "--responsive");
            Assert.Eq(false, CliMain.BakeOptionsFrom(P("--h2ek", @"C:\H2", "--scenario", "s", "--bsp", "b")).Responsive, "absent: off");
            // the labels the window shows
            Assert.Eq("Keep PC responsive - Slower Bakes!", BakeOptions.ResponsiveLabel, "label");
            Assert.Eq("Splits the GPU work into short pieces so your desktop, videos and games stay smooth while it bakes. The lightmap is identical; the bake takes longer.", BakeOptions.ResponsiveTip, "tooltip");
        }

        // ------------------------------------------------------------------ Scenery Multi Permutation Fix (Experimental Improvement)

        private const string ScenerySwitch = "-SceneryOwnPermutationOnly";

        private static void SceneryPermArgv()
        {
            var o = BakeOptions.Defaults(); o.ScenarioRel = @"scenarios\multi\cyclotron\cyclotron"; o.Bsp = "cyclotron";
            Assert.Eq(false, o.SceneryPermutationFix, "default: unticked");
            Assert.True(!o.Summary().Contains("permutation"), "unticked: the summary says nothing");
            var six = GpuLimits.Compute(6L << 30, "t", 0);
            int combos = 0;
            foreach (var lim in new GpuLimits[] { null, GpuLimits.Compute(25310527488L, "t", 0), six })
                foreach (bool wb in new[] { true, false })
                    foreach (bool sc in new[] { true, false })
                        foreach (var q in new[] { Quality.Low, Quality.Super, Quality.Custom })
                            foreach (bool resp in new[] { false, true })
                                foreach (bool evl in new[] { false, true })
                                {
                                    o.Quality = q; o.Photons = 20000000; o.Rays = 8; o.Responsive = resp; o.ExactVertexLighting = evl;
                                    o.SceneryPermutationFix = false;
                                    var off = BakePlanner.GpuBakeArgs(o, 200, wb, sc, lim);
                                    Assert.True(!off.Contains(ScenerySwitch), "unticked: no " + ScenerySwitch);
                                    o.SceneryPermutationFix = true;
                                    var on = BakePlanner.GpuBakeArgs(o, 200, wb, sc, lim);
                                    Assert.Seq(off.Concat(new[] { ScenerySwitch }).ToList(), on, "ticked = the unticked argv + " + ScenerySwitch + " LAST (wb " + wb + ", skip " + sc + ", " + q + ", resp " + resp + ", evl " + evl + ")");
                                    combos++;
                                }
            Assert.Eq(144, combos, "144 argv combinations compared");
            o.SceneryPermutationFix = false; o.ExactVertexLighting = false; o.Responsive = false; o.Quality = Quality.Super;
            Assert.Seq(new[] { "-Scenario", @"scenarios\multi\cyclotron\cyclotron", "-Bsp", "cyclotron", "-Worker", "200", "-Quality", "super", "-WriteBack", "-SceneryFix", "-PluckerFix", "-WriteBackMode", "direct" },
                       BakePlanner.GpuBakeArgs(o, 200, true, false), "unticked production argv (byte-identical to 0.6.3)");
            o.SceneryPermutationFix = true; o.Responsive = true; o.ExactVertexLighting = true;
            var all = BakePlanner.GpuBakeArgs(o, 200, true, false);
            Assert.Seq(new[] { "-Responsive", "-ExactVertexLighting", ScenerySwitch }, all.Skip(all.Count - 3).ToList(), "after the other two Advanced options");
            Assert.Contains(o.Summary(), "scenery multi permutation fix on", "the summary (plan + log header) says so");
            // CLI
            var a = P("--h2ek", @"C:\H2", "--scenario", "s", "--bsp", "b", "--scenery-permutation-fix");
            var co = CliMain.BakeOptionsFrom(a);
            Assert.Eq(0, a.Errors.Count, "no errors: " + string.Join("; ", a.Errors));
            Assert.Eq(true, co.SceneryPermutationFix, "--scenery-permutation-fix");
            Assert.True(!co.Responsive && co.ExactVertexLighting, "independent of the other two (exact vertex lighting is on by default since 1.7.4)");
            Assert.Eq(false, CliMain.BakeOptionsFrom(P("--h2ek", @"C:\H2", "--scenario", "s", "--bsp", "b")).SceneryPermutationFix, "absent: off");
            Assert.True(CliMain.Usage.Contains("--scenery-permutation-fix") && CliMain.Usage.Contains("Needs engine 0.6.4 or newer"), "the usage text lists the flag and the engine requirement");
            // the window's texts, exactly
            Assert.Eq("Scenery Multi Permutation Fix (Experimental Improvement)", BakeOptions.SceneryPermutationFixLabel, "label");
            Assert.Eq("Needs engine 0.6.4 or newer.", BakeOptions.SceneryPermutationFixNeedsEngine, "suffix of the disabled tooltip");
            Assert.Eq("SceneryOwnPermutationOnly", BakeOptions.SceneryPermutationFixSwitch, "the engine-side switch name");
            Assert.Eq("Fallback for scenery that draws more than one shape from one tag, e.g. a rock whose shape changes when you move it, or a lifepod placed with a named variant like 'crashed'. "
                      + "Only the shape the game actually draws casts shadows, ground hidden inside scenery is filled from its surroundings, and a variant's own pieces get lit instead of rendering black. "
                      + "Differs from the 2004 tool on purpose. Most maps never need this: giving each shape its own scenery tag avoids the problem.", BakeOptions.SceneryPermutationFixTip, "tooltip");
        }

        private static string Script(params string[] lines) { return string.Join("\r\n", lines); }

        private static void SplitBspMarker()
        {
            Func<string, bool> has = s => Core.Payload.EngineSwitches.HasPyMarker(s, BakeOptions.SplitBspMarker);
            Assert.Eq("SPLIT_BSP_SUPPORT", BakeOptions.SplitBspMarker, "the marker name the drivers carry");
            Assert.True(has("import os\nSPLIT_BSP_SUPPORT = 1\nx = 2\n"), "plain line");
            Assert.True(has("import os\r\nSPLIT_BSP_SUPPORT = 1         # marker (0.6.5)\r\nx = 2\r\n"), "CRLF + trailing comment");
            Assert.True(has("SPLIT_BSP_SUPPORT=1"), "no spaces, last line without newline");
            Assert.True(!has("SPLIT_BSP_SUPPORT = 0\n"), "other value");
            Assert.True(!has("SPLIT_BSP_SUPPORT = 10\n"), "1 followed by a digit is another value");
            Assert.True(!has("SPLIT_BSP_SUPPORT_X = 1\n"), "a longer name");
            Assert.True(!has("MY_SPLIT_BSP_SUPPORT = 1\n"), "a longer name (prefix)");
            Assert.True(!has("    SPLIT_BSP_SUPPORT = 1\n"), "indented (inside a function / block)");
            Assert.True(!has("# SPLIT_BSP_SUPPORT = 1\n"), "a comment");
            Assert.True(!has("x = 'SPLIT_BSP_SUPPORT = 1'\n"), "inside a string");
            Assert.True(!has(""), "empty"); Assert.True(!has(null), "null");
            // the real 0.6.4 drivers (read-only, when present) do not carry it
            string ao = Path.Combine(C.MineGlw, @"_research\ao\gpu_ao.py");
            if (File.Exists(ao)) Assert.True(!has(File.ReadAllText(ao)), "production gpu_ao.py (0.6.4 base) has no marker");
        }

        private static void SceneryPermEngineGate()
        {
            // 1.0: an engine's switches are read from its parameter list (bake_params.txt: "Name<TAB>type" per line), not parsed out of a script
            Func<string, bool> decl = s => Core.Payload.EngineSwitches.DeclaresSwitch(s, "SceneryOwnPermutationOnly");
            // declared, in the shapes a list can have
            Assert.True(decl("Scenario\tstring\nSceneryOwnPermutationOnly\tswitch\nResponsive\tswitch\n"), "declared");
            Assert.True(decl("# bake_params.txt: the parameters the program takes\r\nWorker\tint\r\nSceneryOwnPermutationOnly\tswitch\r\n"), "a comment line, CRLF line ends");
            Assert.True(decl("sceneryownpermutationonly\tSWITCH"), "case-insensitive name and type");
            Assert.True(decl("-SceneryOwnPermutationOnly\tswitch"), "a leading dash is tolerated");
            Assert.True(decl("SceneryOwnPermutationOnly switch"), "a space instead of the tab");
            Assert.True(decl("\n\n  SceneryOwnPermutationOnly\tswitch  \n"), "blank lines and surrounding blanks");
            Assert.Eq("int", Core.Payload.EngineSwitches.ParseParams("A\tInt\nB\tSWITCH\n#C\tint\nGPULM_COMPAT\tenv")["a"], "ParseParams: a type is read lower-case, names case-insensitively");
            Assert.Eq(3, Core.Payload.EngineSwitches.ParseParams("A\tInt\nB\tSWITCH\n#C\tint\nGPULM_COMPAT\tenv").Count, "ParseParams: the comment line is not a parameter, an env line is an entry");
            Assert.Eq(0, Core.Payload.EngineSwitches.ParseParams(null).Count, "ParseParams: null -> an empty list");
            // NOT declared
            Assert.True(!decl("Responsive\tswitch\nExactVertexLighting\tswitch\n"), "an older engine");
            Assert.True(!decl("# SceneryOwnPermutationOnly\tswitch arrives in 0.6.4\nResponsive\tswitch\n"), "named only in a comment");
            Assert.True(!decl("SceneryOwnPermutationOnly\tstring\n"), "listed, but not as a switch");
            Assert.True(!decl("SceneryOwnPermutationOnly\tenv\n"), "an environment variable line is not a switch");
            Assert.True(!decl("SceneryOwnPermutationOnlyX\tswitch\n"), "a longer name is not the name");
            Assert.True(!decl("XSceneryOwnPermutationOnly\tswitch\n"), "a name that merely ends in it is not the name");
            Assert.True(!decl("SceneryOwnPermutationOnly\tswitch\textra\n"), "a malformed line (three fields) is ignored");
            Assert.True(!decl("SceneryOwnPermutationOnly\n"), "a name without a type is ignored");
            Assert.True(!decl("SceneryOwnPermutationOnly\tstring\nSceneryOwnPermutationOnly\tswitch\n"), "the first entry of a name wins");
            Assert.True(!decl(""), "empty list");
            Assert.True(!decl(null), "null list (no parameter list: fails closed)");
            // the production engine's parameter list (read-only, when this PC has one): the engine takes the switches the shell passes
            string prod = Path.Combine(C.MineGlw, @"engine_v373\bake_params.txt");
            if (File.Exists(prod))
            {
                string t = File.ReadAllText(prod);
                Assert.True(Core.Payload.EngineSwitches.DeclaresSwitch(t, "Responsive") && Core.Payload.EngineSwitches.DeclaresSwitch(t, "ExactVertexLighting"), "production engine_v373 declares -Responsive and -ExactVertexLighting");
                Assert.True(decl(t), "production engine_v373 (0.6.4 and newer) declares -SceneryOwnPermutationOnly");
            }
            // (no production check otherwise: the engine's script is not parsed any more, and the 0.6.3 / dev engine scripts the old checks read have no parameter list)
            // the payload gate (in-process: AppHost over the test payloads; nothing extracted, nothing started)
            var good = AppHost.Create(new HostConfig { PayloadDir = C.PayloadDir });
            Assert.True(good.HasPayload, "test payload loads: " + good.PayloadError);
            var o = BakeOptions.Defaults();
            Assert.Eq(null, good.SceneryPermutationFixWhy(o), "a payload whose engine_v373 declares it: supported");
            var old = AppHost.Create(new HostConfig { PayloadDir = C.BuildPayload(C.Sb.Dir("payload_nosp"), sceneryEngine: false) });
            string why = old.SceneryPermutationFixWhy(o);
            Assert.True(why != null, "an older engine: not supported");
            Assert.Contains(why, "Needs engine 0.6.4 or newer.", "the plain reason ends with the engine requirement");
            Assert.Contains(why, "engine_v373/h2lm-bake.exe", "and names the engine's bake program");
            Assert.Contains(why, "-SceneryOwnPermutationOnly", "and the parameter");
            // Custom runs engine_custom: that engine decides for Custom
            var mixed = AppHost.Create(new HostConfig { PayloadDir = C.BuildPayload(C.Sb.Dir("payload_nosp_custom"), customEngine: true, customSceneryEngine: false) });
            var oc = BakeOptions.Defaults(); oc.Quality = Quality.Custom;
            Assert.Eq(null, mixed.SceneryPermutationFixWhy(BakeOptions.Defaults()), "Super: engine_v373 declares it");
            string cwhy = mixed.SceneryPermutationFixWhy(oc);
            Assert.True(cwhy != null && cwhy.Contains("engine_custom/h2lm-bake.exe") && cwhy.Contains("Needs engine 0.6.4 or newer."), "Custom: engine_custom lacks it -> refused, naming engine_custom: " + cwhy);
            var both = AppHost.Create(new HostConfig { PayloadDir = C.BuildPayload(C.Sb.Dir("payload_sp_custom"), customEngine: true) });
            Assert.Eq(null, both.SceneryPermutationFixWhy(oc), "Custom with a declaring engine_custom: supported");
            // no payload at all: never supported
            var none = AppHost.Create(new HostConfig { PayloadDir = Path.Combine(C.Sb.Dir("payload_empty")) });
            Assert.True(!none.HasPayload && none.SceneryPermutationFixWhy(o) != null, "no payload: not supported");
        }

        private static void SceneryPermCaptureIdentity()
        {
            var sb = C.Sb.Dir("unit_reuse_scn");
            string root = Path.Combine(sb, "H2");
            Directory.CreateDirectory(Path.Combine(root, @"tags\scenarios\m\m"));
            File.WriteAllText(Path.Combine(root, @"tags\scenarios\m\m\m.scenario"), "s");
            var set = TagSet.For(root, @"scenarios\m\m\m", "m");
            string farm = Path.Combine(sb, "farm_w200");
            Directory.CreateDirectory(farm);
            File.WriteAllText(Path.Combine(farm, "capture_id.json"), "{\"soup_crc32\": \"ABCD1234\"}");
            Func<TagsFingerprint> tags = () => TagsFingerprint.Compute(root, set);
            Func<bool, CaptureIdentity> id = scn => { var i = Id(); i.SceneryPermutationFix = scn; return i; };
            Func<CaptureIdentity, ReuseVerdict> eval = want => CaptureRecord.Evaluate(farm, want, @"scenarios\m\m\m", "m", false, tags);
            Assert.Eq(null, CaptureRecord.Write(farm, id(false), @"scenarios\m\m\m", "m", 200, "run1", tags(), DateTime.Now), "capture made without the option");
            Assert.True(eval(id(false)).Allowed, "off -> off: reusable");
            var r = eval(id(true));
            Assert.True(!r.Allowed && r.Reason.Contains("made without") && r.Reason.Contains("Scenery Multi Permutation Fix"), "off -> on: refused, says why: " + r.Reason);
            Assert.Eq(null, CaptureRecord.Write(farm, id(true), @"scenarios\m\m\m", "m", 200, "run2", tags(), DateTime.Now), "capture made WITH the option");
            Assert.True(eval(id(true)).Allowed, "on -> on: reusable");
            r = eval(id(false));
            Assert.True(!r.Allowed && r.Reason.Contains("this bake has it off"), "on -> off: refused, says why: " + r.Reason);
            Assert.Eq(true, CaptureRecord.Read(farm).Bool("sceneryPermutationFix"), "the record carries sceneryPermutationFix");
            // an OLDER record (before this option existed) has no key: it counts as off
            var j = CaptureRecord.Read(farm);
            string text = File.ReadAllText(CaptureRecord.PathIn(farm));
            File.WriteAllText(CaptureRecord.PathIn(farm), System.Text.RegularExpressions.Regex.Replace(text, "\"sceneryPermutationFix\"\\s*:\\s*(true|false),?", ""));
            Assert.True(CaptureRecord.Read(farm) != null && !CaptureRecord.Read(farm).Has("sceneryPermutationFix"), "key removed from the record");
            Assert.True(eval(id(false)).Allowed, "older record + off: reusable (old captures are not invalidated)");
            Assert.True(!eval(id(true)).Allowed, "older record + on: refused");
            // the identity a bake builds: the lightmap capture carries the option, the probe worker's own SKY_HI capture never does
            var o = BakeOptions.Defaults(); o.SceneryPermutationFix = true;
            Assert.Eq(true, CaptureIdentity.For(o, null, root, InstLayout.GpuBake, false).SceneryPermutationFix, "lightmap capture: on");
            Assert.Eq(false, CaptureIdentity.For(o, null, root, InstLayout.GpuBake, true).SceneryPermutationFix, "probe capture (SKY_HI): never");
            o.SceneryPermutationFix = false;
            Assert.Eq(false, CaptureIdentity.For(o, null, root, InstLayout.GpuBake, false).SceneryPermutationFix, "off: off");
        }

        private static void W2ExactVertex()
        {
            var o = BakeOptions.Defaults(); o.ScenarioRel = @"scenarios\multi\cyclotron\cyclotron"; o.Bsp = "cyclotron";
            Assert.Eq(true, o.ExactVertexLighting, "1.8.0: always on");
            Assert.True(!o.Summary().Contains("exact vertex"), "on is simply how it bakes: the summary says nothing");
            var six = GpuLimits.Compute(6L << 30, "t", 0);
            int combos = 0;
            foreach (var lim in new GpuLimits[] { null, GpuLimits.Compute(25310527488L, "t", 0), six })
                foreach (bool wb in new[] { true, false })
                    foreach (bool sc in new[] { true, false })
                        foreach (var q in new[] { Quality.Low, Quality.Super, Quality.Custom })
                            foreach (bool resp in new[] { false, true })
                            {
                                o.Quality = q; o.Photons = 20000000; o.Rays = 8; o.Responsive = resp;
                                o.ExactVertexLighting = false;
                                var off = BakePlanner.GpuBakeArgs(o, 200, wb, sc, lim);
                                Assert.True(!off.Contains("-ExactVertexLighting"), "unticked: no -ExactVertexLighting");
                                o.ExactVertexLighting = true;
                                var on = BakePlanner.GpuBakeArgs(o, 200, wb, sc, lim);
                                Assert.Seq(off.Concat(new[] { "-ExactVertexLighting" }).ToList(), on, "ticked = the unticked argv + -ExactVertexLighting LAST (wb " + wb + ", skip " + sc + ", " + q + ", responsive " + resp + ")");
                                combos++;
                            }
            Assert.Eq(72, combos, "72 argv combinations compared");
            o.ExactVertexLighting = false; o.Responsive = false; o.Quality = Quality.Super;
            Assert.Seq(new[] { "-Scenario", @"scenarios\multi\cyclotron\cyclotron", "-Bsp", "cyclotron", "-Worker", "200", "-Quality", "super", "-WriteBack", "-SceneryFix", "-PluckerFix", "-WriteBackMode", "direct" },
                       BakePlanner.GpuBakeArgs(o, 200, true, false), "unticked production argv (byte-identical to 0.6.2)");
            Assert.Contains(o.Summary(), "exact vertex lighting OFF (dev)", "only the dev switch-off is named");
            o.ExactVertexLighting = true;
            var a = P("--h2ek", @"C:\H2", "--scenario", "s", "--bsp", "b", "--exact-vertex-lighting");
            var co = CliMain.BakeOptionsFrom(a);
            Assert.Eq(0, a.Errors.Count, "no errors: " + string.Join("; ", a.Errors));
            Assert.Eq(true, co.ExactVertexLighting, "--exact-vertex-lighting");
            Assert.Eq(false, co.Responsive, "independent of --responsive");
            Assert.Eq(true, CliMain.BakeOptionsFrom(P("--h2ek", @"C:\H2", "--scenario", "s", "--bsp", "b")).ExactVertexLighting, "1.7.4: absent = on");
            Assert.True(!CliMain.Usage.Contains("exact-vertex-lighting"), "the usage text no longer offers it");
        }

        private static void W2RunFolders()
        {
            Assert.Eq("cyclotron_cyclotron", RunFolder.Label("cyclotron", "cyclotron"), "19 chars: whole");
            Assert.Eq("triplicate_triplicat", RunFolder.Label("triplicate", "triplicate"), "cut to 20");
            Assert.Eq(20, RunFolder.Label(new string('a', 40), "b").Length, "never more than 20");
            Assert.Eq("a_b", RunFolder.Label("a", "b"), "short");
            Assert.Eq("a_b_c", RunFolder.Label("a:b", "c"), "sanitized (the invalid ':')");
            Assert.Eq(new string('x', 19), RunFolder.Label(new string('x', 19) + ".", "q"), "no trailing dot after the cut");
            Assert.Eq("_", RunFolder.Label("", ""), "empty names give '_' (never an empty folder name)");
            Assert.Eq("20261020_123456_cyclotron_cyclotron", RunFolder.TagFor(new DateTime(2026, 10, 20, 12, 34, 56), @"scenarios\multi\cyclotron\cyclotron", "cyclotron"), "TagFor");
            Assert.Eq("tagbak", RunFolder.BackupDirName, "new backup subfolder");
            Assert.Eq("tag_backup_before_writeback", RunFolder.LegacyBackupDirName, "old backup subfolder");
            // NameMatches: both styles
            Assert.True(RunFolder.NameMatches("20261020_123456_cyclotron_cyclotron", @"scenarios\multi\cyclotron\cyclotron", "cyclotron"), "new style");
            Assert.True(RunFolder.NameMatches("20261015_101010_triplicate_triplicate", @"scenarios\multi\triplicate\triplicate", "triplicate"), "old style (whole leaf_bsp)");
            Assert.True(RunFolder.NameMatches("20261020_123456_triplicate_triplicat", @"scenarios\multi\triplicate\triplicate", "triplicate"), "new style (cut)");
            Assert.True(!RunFolder.NameMatches("20261020_123456_cyclotron_cyclotron", @"scenarios\multi\triplicate\triplicate", "triplicate"), "another map");
            // Undo / history: old-style and new-style run folders side by side in one work folder (the test sandbox is cleaned by the harness)
            const string Cyc = @"scenarios\multi\cyclotron\cyclotron";
            string tmp = C.Sb.Dir("w2");                // short on purpose: MAX_PATH
            {
                string work = Path.Combine(tmp, "GPU Work");
                string oldRun = Path.Combine(RunFolder.RunsDir(work), "20261015_101010_cyclotron_cyclotron");
                string newRun = Path.Combine(RunFolder.RunsDir(work), "20261020_101010_cyclotron_cyclotron");
                Func<string, string, DateTime, string> mk = (run, sub, started) =>
                {
                    string bak = Path.Combine(run, sub);
                    Directory.CreateDirectory(bak);
                    File.WriteAllText(Path.Combine(bak, "_install_manifest.json"), "{\"made\": \"" + started.AddSeconds(2).ToString("yyyyMMdd_HHmmss") + "\"}");
                    File.WriteAllText(Path.Combine(bak, "t.bitmap"), "x");
                    var st = new RunStatus { RunDir = run, RunTag = Path.GetFileName(run), Scenario = Cyc, Bsp = "cyclotron", State = RunState.Done, InstallBackupDir = bak, StartedUtc = started.ToUniversalTime() };
                    st.Save();
                    return bak;
                };
                string oldBak = mk(oldRun, "tag_backup_before_writeback", new DateTime(2026, 10, 15, 10, 10, 10, DateTimeKind.Local));
                var only = CliMain.LastInstall(work, Cyc, "cyclotron");
                Assert.True(only != null && only.InstallBackupDir == oldBak, "an OLD-style run folder (0.6.2) still offers its install backup for Undo: " + (only == null ? "null" : only.InstallBackupDir));
                string newBak = mk(newRun, "tagbak", new DateTime(2026, 10, 20, 10, 10, 10, DateTimeKind.Local));
                var both = CliMain.LastInstall(work, Cyc, "cyclotron");
                Assert.True(both != null && both.InstallBackupDir == newBak, "the newer run (tagbak) wins: " + (both == null ? "null" : both.InstallBackupDir));
                foreach (var f in Directory.GetFiles(newBak)) File.Delete(f);
                Directory.Delete(newBak);
                var back = CliMain.LastInstall(work, Cyc, "cyclotron");
                Assert.True(back != null && back.InstallBackupDir == oldBak, "with the new backup gone, the old-style one is the last install again");
            }
        }

        private static void X2LiveVram()
        {
            const long D = 25310527488L;                 // the RTX 4090's dedicated_video_memory
            const long GiB = 1L << 30;
            var o = BakeOptions.Defaults(); o.ExactVertexLighting = false /* the base argv; the default adds one switch, see GpuBakeArgs */; o.ScenarioRel = @"scenarios\multi\cyclotron\cyclotron"; o.Bsp = "cyclotron";
            var plain = GpuLimits.Compute(D, "t", 0);
            // ---- 'normal' (other programs <= 3 GiB): exactly today's limits, notes and argv, on every card size
            foreach (long other in new long[] { 0, 1 * GiB, 2 * GiB, 3 * GiB, 3 * GiB - 1 })
            {
                var g = GpuLimits.Compute(D, "t", 0, other);
                Assert.Eq(plain.MaxCallsPerPart, g.MaxCallsPerPart, "4090, other use " + other + ": same -MaxCallsPerPart");
                Assert.Eq(plain.BufCapMB, g.BufCapMB, "same -BufCapMB");
                Assert.Seq(plain.Notes, g.Notes, "same notes (nothing about other programs)");
                Assert.True(!g.EffectiveVramBytes.HasValue, "no effective-VRAM override");
                foreach (bool wb in new[] { true, false })
                    Assert.Seq(BakePlanner.GpuBakeArgs(o, 200, wb, false), BakePlanner.GpuBakeArgs(o, 200, wb, false, g), "argv unchanged (wb " + wb + ")");
            }
            foreach (long card in new long[] { 8000000000L, 12000000000L, 16000000000L, 6L << 30 })
            {
                var base1 = GpuLimits.Compute(card, "t", 0);
                var idle = GpuLimits.Compute(card, "t", 0, 3 * GiB);
                Assert.Eq(base1.MaxCallsPerPart, idle.MaxCallsPerPart, "card " + card + ": a normal desktop changes nothing");
                Assert.Seq(base1.Notes, idle.Notes, "card " + card + ": same notes");
            }
            // this PC at the time of the build: ~3.2 GiB used system-wide, budget 24,505,221,120 -> still the production argv
            long? now = GpuLimits.ComputeOtherUse(D, 24505221120L, 0, 3438923776L);
            Assert.Eq((long?)3438923776L, now, "system counter beats the budget-implied 0.75 GiB");
            Assert.Eq(0L, GpuLimits.Compute(D, "t", 0, now).MaxCallsPerPart, "4090 with a 3.2 GiB desktop: argv unchanged");
            // ---- another program holds a lot: the parts shrink, with the plain note
            var game = GpuLimits.Compute(D, "t", 0, 12 * GiB);
            Assert.True(game.MaxCallsPerPart > 0 && game.MaxCallsPerPart < GpuLimits.PlannerCapRows, "4090 + 12 GiB held: -MaxCallsPerPart " + game.MaxCallsPerPart);
            Assert.Eq((long?)(D - 9 * GiB), game.EffectiveVramBytes, "sized for the VRAM left after the 3 GiB a desktop is allowed");
            Assert.True(game.Notes.Any(n => n.StartsWith("12,288 MiB of VRAM is in use by other programs; parts sized for 14,", StringComparison.Ordinal)), "note: " + string.Join(" | ", game.Notes));
            var ag = BakePlanner.GpuBakeArgs(o, 200, false, false, game);
            Assert.Seq(BakePlanner.GpuBakeArgs(o, 200, false, false), ag.Take(ag.IndexOf("-MaxCallsPerPart")).ToList(), "the production argv is the prefix");
            Assert.Eq(game.MaxCallsPerPart.ToString(), ag[ag.IndexOf("-MaxCallsPerPart") + 1], "value");
            Assert.Eq(0, game.BufCapMB, "D3D11's per-resource limit belongs to the adapter, not to what others hold");
            // monotone: the more others hold, the smaller the parts; never below the 1 M floor; a nearly full card warns
            long prev = long.MaxValue;
            foreach (int g2 in new[] { 6, 9, 12, 16, 20 })
            {
                var x = GpuLimits.Compute(D, "t", 0, (long)g2 * GiB);
                long m = x.MaxCallsPerPart > 0 ? x.MaxCallsPerPart : GpuLimits.PlannerCapRows;
                Assert.True(m <= prev, "monotone at " + g2 + " GiB held");
                prev = m;
            }
            var nearly = GpuLimits.Compute(D, "t", 0, 23 * GiB);
            Assert.True(nearly.MaxCallsPerPart > 1000000L && nearly.MaxCallsPerPart < GpuLimits.TinyRows && nearly.Notes.Any(n => n.StartsWith("WARNING ")), "a card nearly full: tiny parts with a warning: " + nearly.MaxCallsPerPart);
            var full = GpuLimits.Compute(D, "t", 0, 24 * GiB);
            Assert.True(full.MaxCallsPerPart == 1000000L && full.Notes.Any(n => n.StartsWith("WARNING ")), "a card full: the 1 M floor with a warning");
            // a 16 GB card with a game on top is cut further than the same card idle
            Assert.True(GpuLimits.Compute(16000000000L, "t", 0, 9 * GiB).MaxCallsPerPart < GpuLimits.Compute(16000000000L, "t", 0).MaxCallsPerPart, "16 GB + game < 16 GB idle");
            // unknown live figure = today
            Assert.Seq(plain.Notes, GpuLimits.Compute(D, "t", 0, null).Notes, "not measured: unchanged");
            // ---- ComputeOtherUse
            Assert.Eq((long?)null, GpuLimits.ComputeOtherUse(null, null, null, null), "nothing known -> null");
            Assert.Eq((long?)5000L, GpuLimits.ComputeOtherUse(null, null, null, 5000L), "system counter only");
            Assert.Eq((long?)(2 * GiB), GpuLimits.ComputeOtherUse(24 * GiB, 22 * GiB, 0, null), "budget only: dedicated - budget");
            Assert.Eq((long?)(2 * GiB), GpuLimits.ComputeOtherUse(24 * GiB, 22 * GiB + 100, 100, null), "the process's own use is not 'other'");
            Assert.Eq((long?)(10 * GiB), GpuLimits.ComputeOtherUse(24 * GiB, 22 * GiB, 0, 10 * GiB), "the larger of the two");
            Assert.Eq((long?)0L, GpuLimits.ComputeOtherUse(24 * GiB, 30 * GiB, 0, null), "a budget above the dedicated size: 0, never negative");
            // ---- gpucheck JSON: the live figures of the default adapter
            string js = "{\"adapters\":[{\"luid\":\"0:2\",\"software\":false,\"dedicated_video_memory\":" + D
                        + ",\"video_memory\":{\"queried\":true,\"budget\":24505221120,\"current_usage\":4096,\"available_for_reservation\":12386828288,\"current_reservation\":0,\"system_dedicated_usage\":3412492288}}],"
                        + "\"default_adapter\":{\"luid\":\"0:2\",\"name\":\"X\",\"feature_level\":\"12_1\"},\"verdict\":{\"ok\":true}}";
            var gc = Core.Preflight.GpuCheck.Parse(js, 0);
            Assert.Eq((long?)24505221120L, gc.LiveBudgetBytes, "budget");
            Assert.Eq((long?)4096L, gc.LiveProcessUsageBytes, "process usage");
            Assert.Eq((long?)3412492288L, gc.SystemDedicatedUsageBytes, "system dedicated usage");
            var old = Core.Preflight.GpuCheck.Parse(js.Replace("\"video_memory\"", "\"video_memory_x\""), 0);
            Assert.True(!old.LiveBudgetBytes.HasValue && !old.SystemDedicatedUsageBytes.HasValue && old.DedicatedVideoMemoryBytes == D, "an older gpucheck (no live figures): dedicated only");
            // the REAL gpucheck.exe 1.1.0 output recorded on the dev PC (build\gpucheck\gpucheck_<host>.json): the parser reads its live figures
            foreach (var real in System.IO.Directory.GetFiles(System.IO.Path.Combine(C.Project, @"build\gpucheck"), "gpucheck_*.json").Where(x => !x.Contains("_plain_")))
            {
                string txt = System.IO.File.ReadAllText(real);
                if (!txt.Contains("\"video_memory\"")) continue;
                var rg = Core.Preflight.GpuCheck.Parse(txt, 0);
                Assert.True(rg.DedicatedVideoMemoryBytes > 0 && rg.LiveBudgetBytes > 0 && rg.LiveBudgetBytes <= rg.DedicatedVideoMemoryBytes, "real JSON: dedicated " + rg.DedicatedVideoMemoryBytes + ", budget " + rg.LiveBudgetBytes);
                Assert.True(rg.SystemDedicatedUsageBytes.HasValue, "real JSON: the system-wide counter is there");
                var other = GpuLimits.ComputeOtherUse(rg.DedicatedVideoMemoryBytes, rg.LiveBudgetBytes, rg.LiveProcessUsageBytes, rg.SystemDedicatedUsageBytes);
                Assert.True(other.HasValue && other.Value >= 0 && other.Value < rg.DedicatedVideoMemoryBytes, "real JSON: other use " + other);
            }
            var failed = Core.Preflight.GpuCheck.Parse(js.Replace("\"queried\":true", "\"queried\":false").Replace("\"system_dedicated_usage\":3412492288", "\"system_dedicated_usage\":null"), 0);
            Assert.True(!failed.LiveBudgetBytes.HasValue && !failed.SystemDedicatedUsageBytes.HasValue, "query failed / counter null: no figures");
        }

        private static void X2TdrMessage()
        {
            const string expect = "Windows reset the GPU because one GPU step ran too long (a TDR). Try \"Keep PC responsive - Slower Bakes!\", close other GPU programs, or report your GPU.";
            Assert.Eq(expect, DeviceLoss.Explanation, "the exact sentence");
            Assert.True(DeviceLoss.IsDeviceLossLine("DIRECT: *** GPU CAST DEVICE REMOVED (0x887A0006)"), "banner at the start");
            Assert.True(DeviceLoss.IsDeviceLossLine("   DIRECT: *** GPU CAST DEVICE REMOVED"), "leading blanks");
            Assert.True(DeviceLoss.IsDeviceLossLine("the GPU device was RESET by Windows (TDR)"), "TDR sentence anywhere");
            Assert.True(DeviceLoss.IsDeviceLossLine("fullgpu: DXGI_ERROR_DEVICE_HUNG during Dispatch"), "DEVICE_HUNG anywhere");
            Assert.True(!DeviceLoss.IsDeviceLossLine("x DIRECT: *** GPU CAST DEVICE REMOVED"), "the banner only counts at the start of the line");
            Assert.True(!DeviceLoss.IsDeviceLossLine("DIRECT: *** GPU CAST started") && !DeviceLoss.IsDeviceLossLine("") && !DeviceLoss.IsDeviceLossLine(null) && !DeviceLoss.IsDeviceLossLine("device removed"), "ordinary lines");
            Assert.Eq("plain", DeviceLoss.Compose("plain", false), "no device loss: the text is unchanged");
            var c = DeviceLoss.Compose("the bake stopped (exit 1): x", true);
            Assert.True(c.StartsWith(expect, StringComparison.Ordinal) && c.EndsWith("the bake stopped (exit 1): x", StringComparison.Ordinal), "explanation first, the technical reason kept: " + c);
            // the parser collects them from either stream
            var p = new ProgressParser();
            p.Feed("[3] GPU BAKE", false);
            Assert.True(!p.DeviceLost, "none yet");
            p.Feed("DIRECT: *** GPU CAST DEVICE REMOVED (hung)", false);
            p.Feed("h2lm-bake: DEVICE_HUNG", true);
            Assert.Eq(2, p.DeviceLossLines.Count, "both streams");
            Assert.True(p.DeviceLost, "flag");
            Assert.True(DeviceLoss.AnyDeviceLoss(new[] { "a", "b was RESET by Windows (TDR)" }) && !DeviceLoss.AnyDeviceLoss(new[] { "a", "b" }) && !DeviceLoss.AnyDeviceLoss(null), "AnyDeviceLoss");
            // a log file (the AO driver's own log)
            string f = System.IO.Path.Combine(C.Sb.Dir("x2_tdr"), "drv.log");
            System.IO.File.WriteAllText(f, "tracing\nDIRECT: *** GPU CAST DEVICE REMOVED\nexit 3\n");
            Assert.True(DeviceLoss.FileHasDeviceLoss(f), "log file with the banner");
            System.IO.File.WriteAllText(f, "tracing\nexit 3\n");
            Assert.True(!DeviceLoss.FileHasDeviceLoss(f) && !DeviceLoss.FileHasDeviceLoss(f + ".missing") && !DeviceLoss.FileHasDeviceLoss(null), "clean / missing / null");
        }

        private static void DirectWriterCannotRun()
        {
            Func<int, bool, string[], string[], ProcOutcome> oc = (exit, cancelled, outLines, errLines) =>
            {
                var p = new ProgressParser();
                foreach (var l in outLines) p.Feed(l, false);
                foreach (var l in errLines) p.Feed(l, true);
                var o = new ProcOutcome { ExitCode = exit, Cancelled = cancelled, Parser = p };
                if (!o.Ok && !o.Cancelled) o.FailureReason = p.FailureReason();
                return o;
            };
            // pwsh's error block for gpu_bake's `throw $m` (run_bake's reason rule takes the "| message" line)
            var err = new[] { "Exception: C:\\x\\gpu_bake.ps1:702", "Line |", " 702 |          else { throw $m } } }", "     |                 ~~~~~~~~",
                              "     | -WriteBackMode direct cannot run: C:\\x\\v043-tagwriter\\lm_tagwriter.py" };
            Assert.True(BakeSession.DirectWriterCannotRun(oc(1, false, new[] { "fake gpu_bake: s / b" }, err)), "the pre-flight refusal before any phase");
            // a long message wrapped over two lines: the signature is in an earlier error line
            var wrapped = new[] { "Exception: x", "     | -WriteBackMode direct cannot run: a very long list of missing", "     | files and more" };
            Assert.True(BakeSession.DirectWriterCannotRun(oc(1, false, new string[0], wrapped)), "found in any error line");
            Assert.True(!BakeSession.DirectWriterCannotRun(oc(1, false, new[] { "[1] CAPTURE - x" }, err)), "a phase ran: not the pre-flight");
            Assert.True(!BakeSession.DirectWriterCannotRun(oc(0, false, new string[0], err)), "exit 0");
            Assert.True(!BakeSession.DirectWriterCannotRun(oc(1, true, new string[0], err)), "cancelled");
            Assert.True(!BakeSession.DirectWriterCannotRun(oc(1, false, new string[0], new[] { "Exception: x", "     | PHASE 3: something else" })), "another failure");
            Assert.True(!BakeSession.DirectWriterCannotRun(null), "no outcome");
        }

        private static void InstallRetries()
        {
            Func<string[], CliArgs> p = a => CliArgs.Parse(new[] { "--cli", "bake" }.Concat(a).ToArray(), 2,
                new HashSet<string> { "--h2ek", "--scenario", "--bsp", "--install-retries", "--install-retry-wait-s" }, new HashSet<string> { "--no-install", "--ao" });
            var a1 = p(new[] { "--h2ek", "x", "--scenario", "s", "--bsp", "b", "--ao", "--install-retries", "2", "--install-retry-wait-s", "5" });
            var o1 = CliMain.BakeOptionsFrom(a1);
            var r1 = CliMain.InstallRetryFrom(a1, o1);
            Assert.Eq(0, a1.Errors.Count, "valid: " + string.Join("; ", a1.Errors));
            Assert.Eq(2, r1.Retries, "retries");
            Assert.Eq(5, r1.WaitSeconds, "wait");
            var a0 = p(new[] { "--h2ek", "x", "--scenario", "s", "--bsp", "b" });
            var r0 = CliMain.InstallRetryFrom(a0, CliMain.BakeOptionsFrom(a0));
            Assert.Eq(0, r0.Retries, "default: no retry");
            Assert.Eq(CliMain.DefaultInstallRetryWaitS, r0.WaitSeconds, "default wait");
            foreach (var bad in new[]
            {
                new[] { "--install-retries", "21" }, new[] { "--install-retries", "-1" }, new[] { "--install-retries", "1", "--install-retry-wait-s", "0" },
                new[] { "--install-retry-wait-s", "5" }, new[] { "--install-retries", "1", "--no-install" },
            })
            {
                var ab = p(new[] { "--h2ek", "x", "--scenario", "s", "--bsp", "b" }.Concat(bad).ToArray());
                CliMain.InstallRetryFrom(ab, CliMain.BakeOptionsFrom(ab));
                Assert.True(ab.Errors.Count > 0, "refused: " + string.Join(" ", bad));
            }
            var pr = new Prompt { Kind = PromptKind.InstallRetry, Title = "The lightmap files are in use", Message = "INSTALL: REFUSED ...\n\nRetry the install?" };
            int slept = 0;
            var pol = new CliMain.InstallRetryPolicy { Retries = 2, WaitSeconds = 1, Sleep = t => { slept++; System.Threading.Thread.Sleep(5); } };
            Assert.True(pol.Answer(pr, () => false), "retry 1: yes");
            Assert.True(slept > 0, "it waited before retry 1");
            Assert.True(pol.Answer(pr, () => false), "retry 2: yes");
            Assert.True(!pol.Answer(pr, () => false), "retries used up: no");
            Assert.Eq(2, pol.Used, "used");
            var none = new CliMain.InstallRetryPolicy();
            Assert.True(!none.Answer(pr, () => false), "no flag: no");
            var pc = new CliMain.InstallRetryPolicy { Retries = 1, WaitSeconds = 3600, Sleep = t => { throw new InvalidOperationException("must not wait after a cancel"); } };
            Assert.True(pc.Answer(pr, () => true), "a cancel ends the wait at once (yes: BakeSession's ThrowIfCancelled then stops the run as CANCELLED)");
        }

        private static void ReviewFixes()
        {
            // finding 22: canonical case from the folder listing
            var sb = C.Sb.Dir("unit_case");
            string root = Path.Combine(sb, "H2");
            Directory.CreateDirectory(Path.Combine(root, @"tags\scenarios\Multi\cyclotron"));
            File.WriteAllText(Path.Combine(root, @"tags\scenarios\Multi\cyclotron\Cyclotron.scenario"), "s");
            File.WriteAllText(Path.Combine(root, @"tags\scenarios\Multi\cyclotron\cyclotron.scenario_structure_bsp"), "b");
            Assert.Eq(@"scenarios\Multi\cyclotron\Cyclotron", BakeOptions.CanonicalScenario(root, @"SCENARIOS\multi\CYCLOTRON\cyclotron"), "every segment in its on-disk case");
            Assert.Eq(null, BakeOptions.CanonicalScenario(root, @"scenarios\multi\nope\nope"), "missing -> null");
            Assert.Eq("cyclotron", BakeOptions.CanonicalBsp(Path.Combine(root, @"tags\scenarios\Multi\cyclotron"), "CYCLOTRON"), "BSP from the listing");
            // finding 9: each dropped layer needs its own flag
            var o = BakeOptions.Defaults();
            var both = new Prompt { Kind = PromptKind.InstallWithoutLayer, DropsAo = true, DropsProbes = true };
            Assert.True(!BakeSession.FlagsAllowInstallWithoutLayer(o, both), "no flags: no");
            o.AoFallback = AoFallback.InstallWithoutAo;
            Assert.True(!BakeSession.FlagsAllowInstallWithoutLayer(o, both), "--ao-fallback alone never drops the probes");
            Assert.True(BakeSession.FlagsAllowInstallWithoutLayer(o, new Prompt { Kind = PromptKind.InstallWithoutLayer, DropsAo = true }), "AO only: --ao-fallback is enough");
            o.ProbesFallback = AoFallback.InstallWithoutAo;
            Assert.True(BakeSession.FlagsAllowInstallWithoutLayer(o, both), "both flags: yes");
            Assert.Eq("--ao-fallback install + --probes-fallback install", BakeSession.FallbackFlagsText(both), "named");
            var a = P("--h2ek", "x", "--scenario", "s", "--bsp", "b", "--probes-fallback", "install");
            Assert.Eq(AoFallback.InstallWithoutAo, CliMain.BakeOptionsFrom(a).ProbesFallback, "--probes-fallback parsed");
            // finding 4: an install backup counts for a run only when its install happened at / after the run's start
            string bak = C.Sb.Dir("unit_undo_bak");
            var start = DateTime.UtcNow;
            File.WriteAllText(Path.Combine(bak, "_install_manifest.json"), "{\"made\": \"" + start.ToLocalTime().AddMinutes(-30).ToString("yyyyMMdd_HHmmss") + "\"}");
            Assert.True(!CliMain.InstalledSince(bak, start), "an older install's backup (the shared OUT folder) does not count");
            File.WriteAllText(Path.Combine(bak, "_install_manifest.json"), "{\"made\": \"" + start.ToLocalTime().AddMinutes(5).ToString("yyyyMMdd_HHmmss") + "\"}");
            Assert.True(CliMain.InstalledSince(bak, start), "an install during the run counts");
        }

        private static void Defaults()
        {
            var o = BakeOptions.Defaults();
            Assert.Eq(Quality.Super, o.Quality, "quality");
            Assert.Eq(BakeMode.Standard, o.Mode, "mode");
            Assert.Eq(false, o.Ao, "ao");
            Assert.Eq(1.0, o.AoStrength, "strength");
            Assert.Eq(0.5, o.AoExponent, "exponent");
            Assert.Eq(50000000L, o.Photons, "photons");
            Assert.Eq(16, o.Rays, "rays");
            Assert.Eq(false, o.ReuseCapture, "reuse");
            Assert.Eq(false, o.StageOnly, "stage only");
            Assert.Eq(true, o.Fixes, "fixes always on");
            Assert.Eq("s10e05", o.AoTag, "default AO tag");
            Assert.Eq(512L, BakeOptions.RaysPerCall(16), "16 -> 512 rays per call");
            Assert.Eq(8192L, BakeOptions.RaysPerCall(64), "64 -> 8192");
            Assert.Eq(128L, BakeOptions.RaysPerCall(8), "super 128");
        }

        private static BakeOptions Ok() { var o = BakeOptions.Defaults(); o.Root = @"C:\x"; o.ScenarioRel = @"scenarios\multi\a\a"; o.Bsp = "a"; return o; }

        private static void Validation()
        {
            Assert.Eq(0, Ok().Validate(false).Count, "defaults valid");
            var c = Ok(); c.Quality = Quality.Custom;
            Assert.Contains(string.Join("|", c.Validate(false)), "N3 guarded fullgpu", "custom refused when the payload has no guarded engine");
            Assert.Eq(0, c.Validate(true).Count, "custom 50M/16 valid with the guarded engine");
            c.Photons = 999999; Assert.Contains(string.Join("|", c.Validate(true)), "photons", "photons low");
            c.Photons = 100000001; Assert.Contains(string.Join("|", c.Validate(true)), "photons", "photons high");
            c.Photons = 100000000; c.Rays = 65; Assert.Contains(string.Join("|", c.Validate(true)), "gather rays", "rays high");
            c.Rays = 0; Assert.Contains(string.Join("|", c.Validate(true)), "gather rays", "rays low");
            c.Rays = 64; Assert.Eq(0, c.Validate(true).Count, "100M / 64 valid");
            c.Photons = 1000000; c.Rays = 1; Assert.Eq(0, c.Validate(true).Count, "1M / 1 valid");
            var a = Ok(); a.Ao = true; a.AoStrength = 0; Assert.Contains(string.Join("|", a.Validate(false)), "strength", "strength 0");
            a.AoStrength = 2.0; a.AoExponent = 8.5; Assert.Contains(string.Join("|", a.Validate(false)), "exponent", "exponent 8.5");
            a.AoExponent = 0.1; Assert.Eq(0, a.Validate(false).Count, "2.0 / 0.1 valid");
            a.Mode = BakeMode.Probes; Assert.Contains(string.Join("|", a.Validate(false)), "Lightprobes", "AO refused in probes mode");
            var w = Ok(); w.Worker = 149; Assert.Contains(string.Join("|", w.Validate(false)), "149", "149 refused");
            w.Worker = 60; Assert.Contains(string.Join("|", w.Validate(false)), "200-299", "research worker refused");
            w.Worker = 210; w.ProbeWorker = 210; Assert.Contains(string.Join("|", w.Validate(false)), "differ", "same probe worker refused");
            var b = Ok(); b.Bsp = @"..\x"; Assert.True(b.Validate(false).Count > 0, "bsp with a path refused");
        }

        private static void Helpers()
        {
            Assert.Eq(@"scenarios\multi\cyclotron\cyclotron", BakeOptions.NormalizeScenario(@"C:\H2", "scenarios/multi/cyclotron/cyclotron.scenario"), "slashes + ext");
            Assert.Eq(@"scenarios\multi\cyclotron\cyclotron", BakeOptions.NormalizeScenario(@"C:\H2", @"C:\H2\tags\scenarios\multi\cyclotron\cyclotron.scenario"), "full path");
            Assert.Eq(null, BakeOptions.NormalizeScenario(@"C:\H2", @"C:\Other\tags\x\y.scenario"), "outside tags");
            Assert.Eq(null, BakeOptions.NormalizeScenario(@"C:\H2", @"scenarios\..\..\x"), "dot-dot");
            var o = BakeOptions.Defaults(); o.AoStrength = 0.75; o.AoExponent = 1.0;
            Assert.Eq("s075e10", o.AoTag, "0.75 / 1.0");
            o.AoStrength = 1.25; o.AoExponent = 0.5;
            Assert.Eq("s125e05", o.AoTag, "1.25 / 0.5 (the research tag)");
            Assert.Eq(4096, BakeOptions.CustomChunk(8), "MC 8 -> 4096 (= super's 16 8 4096)");
            Assert.Eq(1024, BakeOptions.CustomChunk(16), "MC 16 -> 1024");
            Assert.Eq(64, BakeOptions.CustomChunk(64), "MC 64 -> 64");
            Assert.Eq("super", Mk(Quality.Custom).AoTraceQuality, "custom traces at super");
            Assert.Eq("low", Mk(Quality.Low).AoTraceQuality, "low traces at low");
            Assert.True(BakeSession.PathTextProblem(@"C:\H2 {x}") != null, "braces refused");
            Assert.True(BakeSession.PathTextProblem(@"C:\H2 [x]") != null, "brackets refused");
            Assert.True(BakeSession.PathTextProblem("C:\\H2\u00e9") != null, "non-ASCII refused");
            Assert.Eq(null, BakeSession.PathTextProblem(@"C:\Steam Library\H2EK"), "plain path ok");
        }

        private static BakeOptions Mk(Quality q) { var o = BakeOptions.Defaults(); o.Quality = q; return o; }

        private static CliArgs P(params string[] a)
        {
            var args = new[] { "--cli", "bake" }.Concat(a).ToArray();
            var x = CliArgs.Parse(args, 2, new HashSet<string> { "--h2ek", "--scenario", "--bsp", "--quality", "--photons", "--rays", "--mode", "--ao-strength", "--ao-exponent", "--ao-fallback", "--probes-fallback", "--worker", "--probe-worker" },
                                  new HashSet<string> { "--ao", "--reuse-capture", "--no-install", "--yes", "--responsive", "--exact-vertex-lighting", "--scenery-permutation-fix", "--dev-no-fixes", "--reuse-unrecorded" });
            return x;
        }

        private static void CliParsing()
        {
            var a = P("--h2ek", @"C:\H2", "--scenario", "s", "--bsp", "b", "--quality", "custom", "--photons", "75,000,000", "--rays", "32", "--mode", "probes", "--no-install");
            var o = CliMain.BakeOptionsFrom(a);
            Assert.Eq(0, a.Errors.Count, "no errors: " + string.Join("; ", a.Errors));
            Assert.Eq(Quality.Custom, o.Quality, "custom");
            Assert.Eq(75000000L, o.Photons, "photons with separators");
            Assert.Eq(32, o.Rays, "rays");
            Assert.Eq(BakeMode.Probes, o.Mode, "probes");
            Assert.Eq(true, o.StageOnly, "--no-install");
            var b = P("--h2ek", "x", "--scenario", "s", "--bsp", "b", "--photons", "5");
            CliMain.BakeOptionsFrom(b);
            Assert.Contains(string.Join("|", b.Errors), "only valid with --quality custom", "--photons without custom");
            var c = P("--h2ek", "x", "--scenario", "s", "--bsp", "b", "--bogus");
            Assert.Contains(string.Join("|", c.Errors), "unknown option --bogus", "unknown option");
            var d = P("--h2ek");
            Assert.Contains(string.Join("|", d.Errors), "needs a value", "missing value");
            var e = P("--h2ek", "x", "--scenario", "s", "--bsp", "b", "--quality", "ultra");
            CliMain.BakeOptionsFrom(e);
            Assert.Contains(string.Join("|", e.Errors), "must be one of", "bad choice");
            var f = P("--h2ek", "x", "--scenario", "s", "--bsp", "b", "--ao-strength", "1.5");
            CliMain.BakeOptionsFrom(f);
            Assert.Contains(string.Join("|", f.Errors), "need --ao", "AO numbers without --ao");
            var g = P("--h2ek=x", "--scenario=s", "--bsp=b", "--ao", "--ao-strength=1.25", "--ao-exponent", "2");
            var go = CliMain.BakeOptionsFrom(g);
            Assert.Eq(0, g.Errors.Count, "--name=value form");
            Assert.Eq(1.25, go.AoStrength, "strength");
        }

        private static void GpuBakeArgs()
        {
            var o = BakeOptions.Defaults(); o.ExactVertexLighting = false /* the base argv; the default adds one switch, see GpuBakeArgs */; o.ScenarioRel = @"scenarios\multi\cyclotron\cyclotron"; o.Bsp = "cyclotron";
            Assert.Seq(new[] { "-Scenario", @"scenarios\multi\cyclotron\cyclotron", "-Bsp", "cyclotron", "-Worker", "200", "-Quality", "super", "-WriteBack", "-SceneryFix", "-PluckerFix", "-WriteBackMode", "direct" },
                       BakePlanner.GpuBakeArgs(o, 200, true, false), "production install argv");
            var od = BakeOptions.Defaults(); od.ScenarioRel = o.ScenarioRel; od.Bsp = o.Bsp;
            Assert.Seq(BakePlanner.GpuBakeArgs(o, 200, true, false).Concat(new[] { "-ExactVertexLighting" }).ToList(), BakePlanner.GpuBakeArgs(od, 200, true, false), "1.8.0 default = the base argv + -ExactVertexLighting");
            o.Quality = Quality.Low;
            Assert.Seq(new[] { "-Scenario", @"scenarios\multi\cyclotron\cyclotron", "-Bsp", "cyclotron", "-Worker", "201", "-Quality", "low", "-SkipCapture", "-SceneryFix", "-PluckerFix", "-WriteBackMode", "direct" },
                       BakePlanner.GpuBakeArgs(o, 201, false, true), "low stage-only reuse argv");
            o.Quality = Quality.Custom; o.Photons = 20000000; o.Rays = 8;
            Assert.Seq(new[] { "-Scenario", @"scenarios\multi\cyclotron\cyclotron", "-Bsp", "cyclotron", "-Worker", "202", "-Quality", "custom", "-WriteBack", "-SceneryFix", "-PluckerFix", "-WriteBackMode", "direct", "-Photons", "20000000", "-MCSamples", "8" },
                       BakePlanner.GpuBakeArgs(o, 202, true, false), "custom 20M/8 argv");
            o.Fixes = false; o.Quality = Quality.Super;
            Assert.Seq(new[] { "-Scenario", @"scenarios\multi\cyclotron\cyclotron", "-Bsp", "cyclotron", "-Worker", "203", "-Quality", "super", "-WriteBackMode", "direct" },
                       BakePlanner.GpuBakeArgs(o, 203, false, false), "dev no-fixes argv");
        }

        // 0.6.10: the sizing uses the engine's 1.5 GiB desktop reserve; an 8 GB card gets the engine's own figure (vram_plan.h part_rows_limit: 13,265,749 rows at 8192 MiB)
        private static void Lv8GbSizing()
        {
            Assert.Eq(1.5 * 1073741824.0, GpuLimits.DesktopReserveBytes, "reserve = 1.5 GiB (the engine's)");
            Assert.Eq(3.0 * 1073741824.0, GpuLimits.NormalOtherUseBytes, "a normal desktop's allowance stays 3 GiB");
            var g8 = GpuLimits.Compute(8192L << 20, "t", 0);
            Assert.Eq(13265749L, g8.MaxCallsPerPart, "8192 MiB: the same -MaxCallsPerPart the engine plans on its own (0.6.11: unchanged by the engine's +256 MiB envelope constant, a separate per-part check)");
            Assert.True(g8.Notes.Any(n => n.Contains("small slice of the map") && n.Contains("1.5-3.5 GiB")), "the lattice note states the measured need");
            Assert.True(!g8.Notes.Any(n => n.Contains("6-14 GiB")), "the old 6-14 GiB notice is gone");
            Assert.True(!GpuLimits.Compute(24L << 30, "t", 0).Notes.Any(n => n.Contains("photon lattice")), "a 24 GiB card: no lattice note");
        }

        // 0.6.10: Custom quality guard -- a photon count the card's memory cannot hold is refused before anything starts, saying what fits; never silently lowered
        private static void LvCustomPhotonGuard()
        {
            foreach (long ph in new[] { 1000000L, 20000000L, 50000000L, 100000000L })
            {
                var g8 = GpuLimits.Compute(8192L << 20, "t", ph);
                Assert.True(g8.CustomRefusal == null, "8 GB card, " + ph + " photons: allowed (measured: 100 M fits)");
                Assert.True(!g8.Notes.Any(n => n.StartsWith("WARNING Custom")), "8 GB card, " + ph + " photons: no warning");
            }
            var g6 = GpuLimits.Compute(6144L << 20, "t", 100000000L);
            Assert.True(g6.CustomRefusal != null, "6 GB card, 100 M photons: refused");
            Assert.True(g6.CustomRefusal.Contains("most this card handles is about 57,458,333 photons") && g6.CustomRefusal.EndsWith("Nothing was started."), "says what fits: " + g6.CustomRefusal);
            Assert.Eq(57458333L, g6.CustomPhotonsFitCount, "fit count");
            var g6w = GpuLimits.Compute(6144L << 20, "t", 70000000L);
            Assert.True(g6w.CustomRefusal == null && g6w.Notes.Any(n => n.StartsWith("WARNING Custom quality with 70,000,000 photons")), "6 GB, 70 M: a warning, not a refusal");
            Assert.True(GpuLimits.Compute(6144L << 20, "t", 50000000L).CustomRefusal == null, "6 GB, 50 M (the default): allowed");
            Assert.True(GpuLimits.Compute(4096L << 20, "t", 50000000L).CustomRefusal != null, "4 GB, 50 M: refused");
            Assert.True(GpuLimits.Compute(24L << 30, "t", 100000000L).CustomRefusal == null, "24 GB: never");
            Assert.True(GpuLimits.Compute(6144L << 20, "t", 0).CustomRefusal == null, "Low / Super (photons 0): never");
            Assert.True(GpuLimits.Compute(1L << 30, "t", 100000000L).CustomRefusal == null, "an integrated GPU is not sized");
        }

        private static void X1Limits()
        {
            const long GB24 = 25310527488L;             // the RTX 4090's gpucheck figure (dedicated_video_memory)
            var o = BakeOptions.Defaults(); o.ExactVertexLighting = false /* the base argv; the default adds one switch, see GpuBakeArgs */; o.ScenarioRel = @"scenarios\multi\cyclotron\cyclotron"; o.Bsp = "cyclotron";
            // ---- 24 GB: nothing is passed, the argv is byte-for-byte the production one
            var big = GpuLimits.Compute(GB24, "t", 0);
            Assert.Eq(0L, big.MaxCallsPerPart, "24 GB: no -MaxCallsPerPart");
            Assert.Eq(0, big.BufCapMB, "24 GB: no -BufCapMB");
            Assert.True(!big.Changes, "24 GB changes nothing");
            foreach (bool wb in new[] { true, false })
                foreach (bool sc in new[] { true, false })
                    Assert.Seq(BakePlanner.GpuBakeArgs(o, 200, wb, sc), BakePlanner.GpuBakeArgs(o, 200, wb, sc, big), "24 GB argv == production (wb " + wb + ", skip " + sc + ")");
            Assert.True(GpuLimits.Compute(24L << 30, "t", 0).MaxCallsPerPart == 0, "a 24 GiB card (25.77 GB) too");
            Assert.True(GpuLimits.Compute(20L << 30, "t", 0).MaxCallsPerPart == 0 || GpuLimits.Compute(20L << 30, "t", 0).MaxCallsPerPart > 40000000L, "20 GiB: at most a mild cap");
            // ---- smaller cards: the rows fit LIMITS.md 8.2 (16 GB ~37 M, 12 GB ~26 M, 8 GB ~15 M) less the 10% margin
            long r16 = GpuLimits.Compute(16000000000L, "t", 0).MaxCallsPerPart, r12 = GpuLimits.Compute(12000000000L, "t", 0).MaxCallsPerPart, r8 = GpuLimits.Compute(8000000000L, "t", 0).MaxCallsPerPart;
            Assert.True(r16 > 30000000L && r16 < 37000000L, "16 GB rows " + r16);
            Assert.True(r12 > 21000000L && r12 < 26000000L, "12 GB rows " + r12);
            Assert.True(r8 > 11000000L && r8 < 15000000L, "8 GB rows " + r8);
            Assert.True(r16 > r12 && r12 > r8, "monotone");
            Assert.Eq(0, GpuLimits.Compute(8L << 30, "t", 0).BufCapMB, "an 8 GiB card: D3D11 allows 2048 MB > 1792, no -BufCapMB");
            // Custom: the photon budget is an upper bound of the stored photons -> fewer rows
            Assert.True(GpuLimits.Compute(16000000000L, "t", 100000000L).MaxCallsPerPart < r16, "Custom 100 M photons leaves fewer rows");
            // ---- under ~7 GiB: D3D11's documented per-resource limit (a quarter of the VRAM) is below 1792 MiB
            Assert.Eq(1536, GpuLimits.Compute(6L << 30, "t", 0).BufCapMB, "6 GiB: -BufCapMB 1536");
            Assert.Eq(1024, GpuLimits.Compute(4L << 30, "t", 0).BufCapMB, "4 GiB: -BufCapMB 1024");
            Assert.Eq(1792, GpuLimits.D3d11ResourceLimitMB(7L << 30), "7 GiB is exactly the default cap");
            Assert.Eq(2048, GpuLimits.D3d11ResourceLimitMB(24L << 30), "capped at 2048");
            var six = GpuLimits.Compute(6L << 30, "t", 0);
            var a6 = BakePlanner.GpuBakeArgs(o, 200, false, false, six);
            Assert.True(a6.IndexOf("-MaxCallsPerPart") > 0 && a6.IndexOf("-BufCapMB") > a6.IndexOf("-MaxCallsPerPart"), "both passed on a 6 GiB card: " + string.Join(" ", a6));
            Assert.Seq(BakePlanner.GpuBakeArgs(o, 200, false, false), a6.Take(a6.IndexOf("-MaxCallsPerPart")).ToList(), "the production argv is the prefix");
            // unknown / tiny / integrated: nothing is passed
            Assert.True(!GpuLimits.Compute(null, null, 0).Changes && !GpuLimits.Compute(512L << 20, "t", 0).Changes && !GpuLimits.Compute(0, "t", 0).Changes, "unknown / integrated: unchanged");
            // ---- light probes: tail rows 98,304 per point against the GQ buffer (68 B per row)
            Assert.Eq(27633061L, GpuLimits.CapRows(1792), "1,792 MiB / 68 B");
            Assert.Eq(281, GpuLimits.MaxProbePoints(1792), "281 points at the default cap (LIMITS.md: ~270-281)");
            Assert.Eq(642, GpuLimits.MaxProbePoints(4095), "~640 at -BufCapMB 4095");
            Assert.True(!GpuLimits.CheckProbes(11).Refuse && !GpuLimits.CheckProbes(11).Marginal, "11 points (triplicate) fine");
            Assert.True(!GpuLimits.CheckProbes(281).Refuse && GpuLimits.CheckProbes(281).Marginal, "281: allowed but marginal");
            // rc069_a2: the engine bakes more than 281 points in exact batches; only Halo 2's own ceiling (1,024 per BSP) refuses
            Assert.True(!GpuLimits.CheckProbes(282).Refuse && GpuLimits.CheckProbes(282).Batched && GpuLimits.CheckProbes(282).Batches == 2, "282: not refused, 2 batches");
            Assert.True(!GpuLimits.CheckProbes(562).Refuse && GpuLimits.CheckProbes(562).Batches == 2 && GpuLimits.CheckProbes(563).Batches == 3, "562 = 2 x 281, 563 needs 3 batches");
            Assert.True(!GpuLimits.CheckProbes(1024).Refuse && GpuLimits.CheckProbes(1024).Batches == 4, "1,024 (Halo 2's own limit) is allowed: 4 batches");
            Assert.True(GpuLimits.CheckProbes(1025).Refuse && GpuLimits.CheckProbes(5000).Refuse, "1,025 / 5,000 refused (more than Halo 2 allows)");
            Assert.True(!GpuLimits.CheckProbes(281).Batched && GpuLimits.CheckProbes(11).Batches == 1, "281 and below: one pass");
            Assert.Contains(GpuLimits.CheckProbes(300).Message, "2 batches", "the notice names the batch count");
            Assert.Contains(GpuLimits.CheckProbes(1025).Message, "at most 1,024", "the refusal names Halo 2's limit");
            Assert.Contains(GpuLimits.CheckProbes(1025).Message, "Remove some light probe points", "the refusal says what to do");
            Assert.True(!GpuLimits.CheckProbes(270).Marginal && GpuLimits.CheckProbes(271).Marginal && !GpuLimits.CheckProbes(271).Refuse, "marginal band = the last 11 points (271-281)");
            // ---- gpucheck JSON: the default adapter's dedicated memory (never the software adapter)
            string js = "{\"adapters\":[{\"luid\":\"0:1\",\"software\":true,\"dedicated_video_memory\":0},{\"luid\":\"0:2\",\"software\":false,\"dedicated_video_memory\":" + GB24
                        + "},{\"luid\":\"0:3\",\"software\":false,\"dedicated_video_memory\":134217728}],\"default_adapter\":{\"luid\":\"0:2\",\"name\":\"X\",\"feature_level\":\"12_1\"},\"verdict\":{\"ok\":true}}";
            var gc = Core.Preflight.GpuCheck.Parse(js, 0);
            Assert.Eq((long?)GB24, gc.DedicatedVideoMemoryBytes, "the default adapter's VRAM");
            Assert.Eq((long?)134217728L, Core.Preflight.GpuCheck.Parse(js.Replace("\"luid\":\"0:2\",\"name\"", "\"luid\":\"0:3\",\"name\""), 0).DedicatedVideoMemoryBytes, "matched by luid, not by position");
            Assert.Eq((long?)null, Core.Preflight.GpuCheck.Parse("{\"verdict\":{\"ok\":true}}", 0).DedicatedVideoMemoryBytes, "absent -> null");
            // ---- roots: a drive root keeps its backslash, every other root loses it
            Assert.Eq(@"D:\", Core.Payload.ShellPaths.NormalizeRoot(@"D:\"), "D:\\ stays");
            Assert.Eq(@"D:\", Core.Payload.ShellPaths.NormalizeRoot("D:/"), "D:/ -> D:\\");
            Assert.Eq(@"D:\H2EK", Core.Payload.ShellPaths.NormalizeRoot(@"D:\H2EK\"), "a folder loses its trailing backslash");
            Assert.Eq(@"D:\GPU Work", Core.Payload.ShellPaths.WorkOf(@"D:\"), "WORK of a drive root is the drive root plus GPU Work");
            Assert.Eq(@"D:\H2EK\GPU Work", Core.Payload.ShellPaths.WorkOf(@"D:\H2EK\"), "WORK of a folder");
            Assert.Eq(@"D:\tags\scenarios\x", Path.Combine(Core.Payload.ShellPaths.NormalizeRoot(@"D:\"), "tags", @"scenarios\x"), "joins never give 'D:tags'");
            // the scenario normaliser strips the tags prefix at a drive root too
            Assert.Eq(@"scenarios\multi\cyclotron\cyclotron", BakeOptions.NormalizeScenario(@"D:\", @"D:\tags\scenarios\multi\cyclotron\cyclotron.scenario"), "NormalizeScenario at a drive root");
        }

        private static CaptureIdentity Id(string q = "super", long? p = null, int? mc = null, bool sky = false)
        {
            var id = new CaptureIdentity { Quality = q, Photons = p, Mc = mc, SkyHi = sky, Plucker = true, Scenery = true, AppVersion = "t" };
            id.Binaries["estimatorDll"] = "aa"; id.Binaries["fullgpu"] = "bb"; id.Binaries["gpuBake"] = "cc"; id.Binaries["toolFast"] = "dd"; id.Binaries["boundsDb"] = "ee";
            return id;
        }

        private static void ReuseGate()
        {
            var sb = C.Sb.Dir("unit_reuse");
            string root = Path.Combine(sb, "H2");
            Directory.CreateDirectory(Path.Combine(root, @"tags\scenarios\m\m"));
            File.WriteAllText(Path.Combine(root, @"tags\scenarios\m\m\m.scenario"), "s");
            File.WriteAllText(Path.Combine(root, @"tags\other.scenery"), "o");
            var set = TagSet.For(root, @"scenarios\m\m\m", "m");
            string farm = Path.Combine(sb, "farm_w200");
            Func<TagsFingerprint> tags = () => TagsFingerprint.Compute(root, set);
            var v = CaptureRecord.Evaluate(farm, Id(), @"scenarios\m\m\m", "m", false, tags);
            Assert.Contains(v.Reason, "no capture yet", "no farm");
            Directory.CreateDirectory(farm);
            File.WriteAllText(Path.Combine(farm, "capture_id.json"), "{\"soup_crc32\": \"ABCD1234\"}");
            v = CaptureRecord.Evaluate(farm, Id(), @"scenarios\m\m\m", "m", false, tags);
            Assert.Contains(v.Reason, "no standalone capture record", "legacy farm never offered");
            v = CaptureRecord.Evaluate(farm, Id(), @"scenarios\m\m\m", "m", false, tags, true);
            Assert.True(v.Allowed && v.Unrecorded, "dev --reuse-unrecorded");
            Assert.Eq(null, CaptureRecord.Write(farm, Id(), @"scenarios\m\m\m", "m", 200, "run1", tags(), DateTime.Now), "record written");
            v = CaptureRecord.Evaluate(farm, Id(), @"scenarios\m\m\m", "m", false, tags);
            Assert.True(v.Allowed && !v.TagsChanged, "matching record: " + v.Reason);
            // V5 (gate T4 finding): an older record whose fingerprint still lists the tool's scratch file is not "tags changed"
            var oldStyle = TagsFingerprint.FromLinesPublic(tags().Lines.Concat(new[] { "temp_scenario\\sapien_temp_scenario_0.scenario\t5\t1" })
                                                                      .OrderBy(l => l, StringComparer.OrdinalIgnoreCase).ToList());
            Assert.Eq(null, CaptureRecord.Write(farm, Id(), @"scenarios\m\m\m", "m", 200, "run1b", oldStyle, DateTime.Now), "an older-style record");
            v = CaptureRecord.Evaluate(farm, Id(), @"scenarios\m\m\m", "m", false, tags);
            Assert.True(v.Allowed && !v.TagsChanged, "only the tool's scratch line differs -> no confirmation: " + string.Join("|", v.ChangedTags));
            Assert.Contains(CaptureRecord.Evaluate(farm, Id("low"), @"scenarios\m\m\m", "m", false, tags).Reason, "this bake is low", "quality mismatch");
            Assert.Contains(CaptureRecord.Evaluate(farm, Id(), @"scenarios\m\m\m", "x", false, tags).Reason, "holds a capture of", "other bsp");
            var other = Id(); other.Binaries["fullgpu"] = "zz";
            Assert.Contains(CaptureRecord.Evaluate(farm, other, @"scenarios\m\m\m", "m", false, tags).Reason, "fullgpu", "binary mismatch named");
            var nofix = Id(); nofix.Plucker = false;
            Assert.Contains(CaptureRecord.Evaluate(farm, nofix, @"scenarios\m\m\m", "m", false, tags).Reason, "fixes", "fixes mismatch");
            Assert.Contains(CaptureRecord.Evaluate(farm, Id(sky: true), @"scenarios\m\m\m", "m", true, tags).Reason, "not made for light probes", "not probe-ready");
            // custom P / MC
            Assert.Eq(null, CaptureRecord.Write(farm, Id("custom", 50000000, 16), @"scenarios\m\m\m", "m", 200, "run2", tags(), DateTime.Now), "custom record");
            Assert.True(CaptureRecord.Evaluate(farm, Id("custom", 50000000, 16), @"scenarios\m\m\m", "m", false, tags).Allowed, "custom same P/MC");
            Assert.Contains(CaptureRecord.Evaluate(farm, Id("custom", 50000000, 32), @"scenarios\m\m\m", "m", false, tags).Reason, "MC 32", "custom other MC");
            Assert.Contains(CaptureRecord.Evaluate(farm, Id("custom", 60000000, 16), @"scenarios\m\m\m", "m", false, tags).Reason, "60,000,000", "custom other P");
            // crc changed underneath
            File.WriteAllText(Path.Combine(farm, "capture_id.json"), "{\"soup_crc32\": \"FFFF0000\"}");
            Assert.Contains(CaptureRecord.Evaluate(farm, Id("custom", 50000000, 16), @"scenarios\m\m\m", "m", false, tags).Reason, "changed after it was recorded", "crc mismatch");
            // probes record + tags change -> allowed but needs confirmation
            File.WriteAllText(Path.Combine(farm, "sky_tex_hi.bin"), "s"); File.WriteAllText(Path.Combine(farm, "lp_globals.bin"), "g");
            Assert.Eq(null, CaptureRecord.Write(farm, Id(sky: true), @"scenarios\m\m\m", "m", 200, "run3", tags(), DateTime.Now), "probe record");
            Assert.True(CaptureRecord.Evaluate(farm, Id(sky: true), @"scenarios\m\m\m", "m", true, tags).Allowed, "probe-ready");
            File.WriteAllText(Path.Combine(root, @"tags\other.scenery"), "o changed");
            File.WriteAllText(Path.Combine(root, @"tags\new.scenery"), "n");
            v = CaptureRecord.Evaluate(farm, Id(sky: true), @"scenarios\m\m\m", "m", true, tags);
            Assert.True(v.Allowed && v.TagsChanged, "tags changed: still allowed, needs confirmation");
            Assert.Eq(2, v.ChangedTagsTotal, "2 changed");
            Assert.Contains(string.Join("|", v.ChangedTags), "changed  other.scenery", "changed listed");
            Assert.Contains(string.Join("|", v.ChangedTags), "added    new.scenery", "added listed");
            // superseded aside, never deleted
            var moved = CaptureRecord.SupersedeExisting(farm, DateTime.Now);
            Assert.Eq(2, moved.Count, "record + tsv renamed aside");
            Assert.True(!File.Exists(CaptureRecord.PathIn(farm)) && moved.All(File.Exists), "renamed, not deleted");
        }

        private static void Fingerprint()
        {
            var sb = C.Sb.Dir("unit_fp");
            string root = Path.Combine(sb, "H2");
            string d = Path.Combine(root, @"tags\scenarios\m\m");
            Directory.CreateDirectory(d);
            foreach (var n in new[] { "m.scenario", "m_m_lightmap.scenario_structure_lightmap", "m_m_lightmap_bitmaps.bitmap", "m_m_lightmap.scenario_structure_lightmap.gpulm_replaced_1",
                                      "m_x_lightmap.scenario_structure_lightmap", "m (auto-backup thu oct 8).scenario" })
                File.WriteAllText(Path.Combine(d, n), n);
            var set = TagSet.For(root, @"scenarios\m\m\m", "m");
            var fp = TagsFingerprint.Compute(root, set);
            var names = fp.Lines.Select(l => l.Split('\t')[0]).ToList();
            Assert.Seq(new[] { @"scenarios\m\m\m.scenario", @"scenarios\m\m\m_x_lightmap.scenario_structure_lightmap" }, names, "only the scenario + the OTHER bsp's lightmap");
            File.WriteAllText(Path.Combine(d, "m_m_lightmap_bitmaps.bitmap"), "rebaked");
            Assert.Eq(fp.Md5, TagsFingerprint.Compute(root, set).Md5, "this BSP's own outputs never change the fingerprint");
            File.WriteAllText(Path.Combine(d, "m.scenario"), "edited");
            Assert.True(fp.Md5 != TagsFingerprint.Compute(root, set).Md5, "a scenario edit does");
            // V5 (gate T4 finding): tags\temp_scenario (the tool's scratch; every capture writes sapien_temp_scenario_0.scenario
            // there) is never fingerprinted -- only that TOP-level folder
            string t0 = TagsFingerprint.Compute(root, set).Md5;
            Directory.CreateDirectory(Path.Combine(root, @"tags\temp_scenario\scenarios"));
            File.WriteAllText(Path.Combine(root, @"tags\temp_scenario\sapien_temp_scenario_0.scenario"), "scratch");
            File.WriteAllText(Path.Combine(root, @"tags\temp_scenario\scenarios\x.scenario"), "scratch 2");
            Assert.Eq(t0, TagsFingerprint.Compute(root, set).Md5, "tags\\temp_scenario is not fingerprinted");
            Directory.CreateDirectory(Path.Combine(root, @"tags\scenarios\temp_scenario"));
            File.WriteAllText(Path.Combine(root, @"tags\scenarios\temp_scenario\x.tag"), "a real folder of the same name deeper down");
            Assert.True(t0 != TagsFingerprint.Compute(root, set).Md5, "only the top-level temp_scenario is skipped");
            Assert.True(TagsFingerprint.IsToolScratch("temp_scenario\\a.scenario\t1\t2") && !TagsFingerprint.IsToolScratch("scenarios\\temp_scenario\\x.tag"), "IsToolScratch");
        }

        private static void Restamp()
        {
            var sb = C.Sb.Dir("unit_restamp");
            string root = Path.Combine(sb, "H2");
            string d = Path.Combine(root, @"tags\scenarios\m\m");
            Directory.CreateDirectory(d);
            File.WriteAllText(Path.Combine(d, "m.scenario"), "s");
            File.WriteAllText(Path.Combine(root, @"tags\other.scenery"), "o");
            var set = TagSet.For(root, @"scenarios\m\m\m", "m");
            string farm = Path.Combine(sb, "farm_w200");
            Directory.CreateDirectory(farm);
            File.WriteAllText(Path.Combine(farm, "capture_id.json"), "{\"soup_crc32\": \"ABCD1234\"}");
            Func<TagsFingerprint> tags = () => TagsFingerprint.Compute(root, set);
            Assert.Eq(null, CaptureRecord.Write(farm, Id(), @"scenarios\m\m\m", "m", 200, "r", tags(), DateTime.Now), "record");
            File.WriteAllText(Path.Combine(d, "m.scenario"), "s + the lightmap reference our install added");
            File.SetLastWriteTimeUtc(Path.Combine(d, "m.scenario"), DateTime.UtcNow.AddMinutes(1));
            Assert.True(CaptureRecord.Evaluate(farm, Id(), @"scenarios\m\m\m", "m", false, tags).TagsChanged, "the scenario edit shows");
            Assert.True(CaptureRecord.RestampFiles(farm, root, new[] { @"scenarios\m\m\m.scenario" }), "restamped");
            var v = CaptureRecord.Evaluate(farm, Id(), @"scenarios\m\m\m", "m", false, tags);
            Assert.True(v.Allowed && !v.TagsChanged, "our own install no longer reads as a change: " + string.Join("; ", v.ChangedTags));
            Assert.Eq(tags().Md5, CaptureRecord.Read(farm).Obj("tags").Str("md5"), "restamped md5 == a fresh fingerprint");
            File.WriteAllText(Path.Combine(root, @"tags\other.scenery"), "o changed by the user");
            Assert.True(!CaptureRecord.RestampFiles(farm, root, new[] { @"scenarios\m\m\m.scenario" }), "nothing to restamp for the scenario");
            v = CaptureRecord.Evaluate(farm, Id(), @"scenarios\m\m\m", "m", false, tags);
            Assert.True(v.TagsChanged && v.ChangedTags.Single().Contains("other.scenery"), "a user change keeps warning: " + string.Join("; ", v.ChangedTags));
        }

        private static void Touch(string f, int minutes) { File.SetLastWriteTimeUtc(f, File.GetLastWriteTimeUtc(f).AddMinutes(minutes)); }

        /// <summary>A tiny map: the scenario names a shader, the shader names the bitmap "used"; "unused" is referenced by nobody.</summary>
        private static string Map066(string sb, out TagSet set, out string farm)
        {
            string root = Path.Combine(sb, "H2");
            string t = Path.Combine(root, "tags");
            Directory.CreateDirectory(Path.Combine(t, @"scenarios\m\m"));
            Directory.CreateDirectory(Path.Combine(t, @"shaders"));
            Directory.CreateDirectory(Path.Combine(t, @"bitmaps"));
            Directory.CreateDirectory(Path.Combine(t, @"sounds"));
            var L1 = System.Text.Encoding.GetEncoding(28591);
            File.WriteAllBytes(Path.Combine(t, @"scenarios\m\m\m.scenario"), L1.GetBytes("HDR base_mapshaders\\s1\0 tail bsp\0"));
            File.WriteAllText(Path.Combine(t, @"scenarios\m\m\m.scenario_structure_bsp"), "bsp");
            File.WriteAllText(Path.Combine(t, @"scenarios\m\m\m.scenario_ai_resource"), "ai");
            File.WriteAllBytes(Path.Combine(t, @"shaders\s1.shader"), L1.GetBytes("base_mapbitmaps\\used\0 more"));
            File.WriteAllText(Path.Combine(t, @"bitmaps\used.bitmap"), "bitmap-used-0");
            File.WriteAllText(Path.Combine(t, @"bitmaps\unused.bitmap"), "bitmap-unused-0");
            File.WriteAllText(Path.Combine(t, @"sounds\a.sound"), "snd-0");
            File.WriteAllText(Path.Combine(t, @"scenery1.scenery"), "scen-0");
            set = TagSet.For(root, @"scenarios\m\m\m", "m");
            farm = Path.Combine(sb, "farm_w200");
            Directory.CreateDirectory(farm);
            File.WriteAllText(Path.Combine(farm, "capture_id.json"), "{\"soup_crc32\": \"ABCD1234\"}");
            return root;
        }

        private static void Relevance066()
        {
            TagSet set; string farm;
            string root = Map066(C.Sb.Dir("unit_rel066"), out set, out farm);
            var fp = TagsFingerprint.Compute(root, set);
            var ctx = TagRelevanceCtx.Build(root, @"scenarios\m\m\m", "m", fp.Lines.Select(TagsFingerprint.KeyOf));
            Assert.True(ctx.Used != null && ctx.Used.Contains(@"bitmaps\used.bitmap") && !ctx.Used.Contains(@"bitmaps\unused.bitmap"), "the walk reaches scenario -> shader -> bitmap, not the unreferenced one: " + (ctx.Used == null ? "null" : string.Join(",", ctx.Used)));
            Assert.True(ctx.IsRelevant(@"scenarios\m\m\m.scenario") && ctx.IsRelevant(@"scenarios\m\m\m.scenario_structure_bsp"), "scenario + bsp");
            Assert.True(!ctx.IsRelevant(@"scenarios\m\m\m.scenario_ai_resource"), "AI resource in the scenario folder: not relevant");
            Assert.True(ctx.IsRelevant(@"scenery1.scenery") && ctx.IsRelevant(@"shaders\s1.shader"), "scenery / shader anywhere");
            Assert.True(ctx.IsRelevant(@"bitmaps\used.bitmap") && !ctx.IsRelevant(@"bitmaps\unused.bitmap"), "a bitmap only if the map uses it");
            Assert.True(!ctx.IsRelevant(@"sounds\a.sound"), "a sound: not relevant");
            // the walk failed (no scenario readable): every bitmap / render_model counts
            var c2 = TagRelevanceCtx.Build(root, @"scenarios\nope\x", "m", fp.Lines.Select(TagsFingerprint.KeyOf));
            Assert.True(c2.Used == null && c2.IsRelevant(@"bitmaps\unused.bitmap"), "no walk -> all bitmaps relevant (0.6.5 behaviour)");
        }

        private static void ReuseResources180()
        {
            string root = Path.Combine(C.Sb.Dir("unit_res180"), "H2");
            string t = Path.Combine(root, "tags");
            var L1 = System.Text.Encoding.GetEncoding(28591);
            Action<string, string[]> tag = (rel, refs) =>
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(t, rel)));
                File.WriteAllBytes(Path.Combine(t, rel), L1.GetBytes("HEAD\0" + string.Concat(refs.Select(r => "\x01" + r + "\0")) + "tail"));
            };
            tag(@"scenarios\copy\copy.scenario", new[] { @"scenarios\copy\copy", @"scenarios\orig\resources\orig" });
            tag(@"scenarios\copy\copy.scenario_structure_bsp", new string[0]);
            tag(@"scenarios\orig\resources\orig.scenario_scenery_resource", new[] { @"scenery\b\b" });
            tag(@"scenarios\orig\resources\orig.scenario_ai_resource", new string[0]);
            tag(@"scenarios\else\resources\else.scenario_scenery_resource", new[] { @"scenery\c\c" });
            foreach (var n in new[] { "b", "c" })
            {
                tag(@"scenery\" + n + @"\" + n + ".scenery", new[] { @"scenery\" + n + @"\" + n });
                tag(@"scenery\" + n + @"\" + n + ".model", new[] { @"scenery\" + n + @"\" + n });
                tag(@"scenery\" + n + @"\" + n + ".render_model", new string[0]);
            }
            var fp = TagsFingerprint.Compute(root, TagSet.For(root, @"scenarios\copy\copy", "copy"));
            var ctx = TagRelevanceCtx.Build(root, @"scenarios\copy\copy", "copy", fp.Lines.Select(TagsFingerprint.KeyOf));
            Assert.True(ctx.Used != null && ctx.Resources != null, "the walk ran");
            Assert.True(ctx.IsRelevant(@"scenarios\orig\resources\orig.scenario_scenery_resource"), "the resource file in another folder that the scenario uses");
            Assert.True(ctx.IsRelevant(@"scenery\b\b.render_model"), "a model placed only through it");
            Assert.True(!ctx.IsRelevant(@"scenarios\orig\resources\orig.scenario_ai_resource"), "its AI resource: not relevant");
            Assert.True(!ctx.IsRelevant(@"scenarios\else\resources\else.scenario_scenery_resource") && !ctx.IsRelevant(@"scenery\c\c.render_model"), "another map's resource file and its model: not relevant");
            var c2 = TagRelevanceCtx.Build(root, @"scenarios\nope\x", "m", fp.Lines.Select(TagsFingerprint.KeyOf));
            Assert.True(c2.IsRelevant(@"scenarios\else\resources\else.scenario_scenery_resource"), "no walk -> every resource file counts");
        }

        private static void ReuseCaptureCode180()
        {
            Func<string, string, H2GpuLightmapper.Core.Payload.PayloadComponent> inst = (changed, md5) => new H2GpuLightmapper.Core.Payload.PayloadComponent
            {
                Files = new[] { "tagchain/proto/a.py", "osoyoos/H2ToolHooks.dll", "engine_v373/sky_gate.py", "engine_v373/v043-tagwriter/lmw_skeleton.py", "_research/ao/gpu_ao.py", "engine_v373/v041-fullgpu/fullgpu.exe" }
                    .Select(p => new H2GpuLightmapper.Core.Payload.PayloadFile { Path = p, Md5 = p == changed ? md5 : "00" }).ToList()
            };
            string b = CaptureIdentity.CaptureCodeId(inst(null, null));
            Assert.True(!string.IsNullOrEmpty(b) && CaptureIdentity.CaptureCodeId(inst("x", "11")) == b, "stable");
            foreach (var p in new[] { "tagchain/proto/a.py", "osoyoos/H2ToolHooks.dll", "engine_v373/sky_gate.py", "engine_v373/v043-tagwriter/lmw_skeleton.py" })
                Assert.True(CaptureIdentity.CaptureCodeId(inst(p, "11")) != b, "follows " + p);
            Assert.Eq(b, CaptureIdentity.CaptureCodeId(inst("_research/ao/gpu_ao.py", "11")), "AO is not capture code");
            Assert.Eq(null, CaptureIdentity.CaptureCodeId(null), "no payload");
            TagSet set; string farm;
            string root = Map066(C.Sb.Dir("unit_code180"), out set, out farm);
            Func<TagsFingerprint> tags = () => TagsFingerprint.Compute(root, set);
            Func<string, CaptureIdentity> id = c => { var i = Id(); i.AppVersion = "1.7.9"; if (c != null) i.Binaries[CaptureIdentity.CaptureCodeKey] = c; return i; };
            Func<string, ReuseVerdict> eval = c => CaptureRecord.Evaluate(farm, id(c), @"scenarios\m\m\m", "m", false, tags);
            Assert.Eq(null, CaptureRecord.Write(farm, id("aa"), @"scenarios\m\m\m", "m", 200, "r1", tags(), DateTime.Now), "record with the id");
            Assert.True(eval("aa").Allowed, "same code: reusable");
            var v = eval("bb");
            Assert.True(!v.Allowed && v.Reason.Contains("1.7.9") && v.Reason.Contains("new capture"), "other code: refused, says why: " + v.Reason);
            Assert.Eq(null, CaptureRecord.Write(farm, id(null), @"scenarios\m\m\m", "m", 200, "r2", tags(), DateTime.Now), "an older record without the id");
            v = eval("bb");
            Assert.True(!v.Allowed && v.Reason.Contains("different code"), "older record: refused: " + v.Reason);
        }

        private static void QualityWarnings180()
        {
            var d = QualityWarning.Detect("      *** shared-edge direction pooling unavailable (OSError: no edgepool) -- vertdir.bin lookup used");
            Assert.True(d != null && d.Kind == "directions" && !d.FromChain, "directions");
            Assert.Eq("OSError: no edgepool", d.Detail, "the reason");
            var d2 = QualityWarning.Detect("*** shared-edge direction pooling unavailable (RuntimeError: exit (3)) -- vertdir.bin lookup used");
            Assert.Eq("RuntimeError: exit (3)", d2.Detail, "brackets in the reason");
            Assert.Eq(d.Key, d2.Key, "one warning per run");
            var x = QualityWarning.Detect("TAGCHAIN-WARN 05_lightproto: [bitmaps2d] *** re-processed bitmap group NOT modelled (type 1, keyed plate False, held format 10): C:\\k\\tags\\a (b)\\wall.bitmap -- its tag pixels are decoded instead, which is NOT what the tool holds");
            Assert.True(x != null && x.Kind == "texture" && x.FromChain && x.Detail == "C:\\k\\tags\\a (b)\\wall.bitmap", "chain texture: " + (x == null ? "null" : x.Detail));
            var y = QualityWarning.Detect("TAGCHAIN-WARN 07_x: [bitmaps2d] *** re-processed bitmap group NOT modelled (bitmaps 2, 8x8 vs plate 9x9, blur 0): D:\\t\\floor.bitmap -- its tag pixels are decoded instead, which is NOT what the tool holds");
            Assert.True(y.Key != x.Key, "another texture is another warning");
            var p = QualityWarning.Detect("WARNING: lightenv_shadow.exe not found: the point / spot light near-point terms are LEFT OUT of the probes");
            Assert.True(p != null && p.Kind == "probes", "probes");
            var k = QualityWarning.Detect("      CULLMARK: could not read the root constants of C:\\a.tag (bad) -- defaults 1.0 / 0.0 / 4.5");
            Assert.True(k != null && k.Kind == "constants", "constants");
            var pa = QualityWarning.Detect("[tagwriter    1.2s] *** WARNING: no scenario found: the \"lightmaps smooth palettes with neighbors\" flag is unknown, palettes built without it");
            Assert.True(pa != null && pa.Kind == "palettes" && QualityWarning.Detect(QualityWarning.WarningText(pa)) == null && QualityWarning.Summary(new[] { pa }).Count == 1, "palettes");
            var o = QualityWarning.Detect("TAGCHAIN-WARN 09_y: *** something new");
            Assert.True(o != null && o.Kind == "other", "unknown chain warning");
            foreach (var s in new[] { null, "", "TAGCHAIN-STEP 05 0 1.2", "*** something new", "[main] sun: this map has no sun, so there is nothing to do (normal)" })
                Assert.True(QualityWarning.Detect(s) == null, "not a quality warning: " + s);
            foreach (var w in new[] { d, x, p, k, o })
                Assert.True(QualityWarning.Detect(QualityWarning.WarningText(w)) == null && QualityWarning.Detect("*** " + QualityWarning.WarningText(w)) == null, "own text ignored: " + w.Kind);
            var sum = QualityWarning.Summary(new[] { o, x, y, p, d, k });
            Assert.Eq(4, sum.Count, "directions, textures, probes, constants; the unknown one is in the log only: " + string.Join(" | ", sum));
            Assert.True(sum.Any(z => z.Contains("2 textures are")), "two textures in one sentence");
            Assert.Eq(0, QualityWarning.Summary(new QualityWarningInfo[0]).Count, "a clean bake says nothing");
        }

        private static void ReuseContent066()
        {
            TagSet set; string farm;
            string root = Map066(C.Sb.Dir("unit_reuse066"), out set, out farm);
            string t = Path.Combine(root, "tags");
            Func<TagsFingerprint> tags = () => TagsFingerprint.Compute(root, set);
            Func<ReuseVerdict> eval = () => CaptureRecord.Evaluate(farm, Id(), @"scenarios\m\m\m", "m", false, tags);
            // record with hashes: the whole-fingerprint md5 equals a plain Compute of the same state (the hash column is not part of it)
            var fh = TagsFingerprint.ComputeWithHashes(root, set, @"scenarios\m\m\m", "m");
            Assert.Eq(tags().Md5, fh.Md5, "hash column is outside the whole-fingerprint md5");
            Assert.True(fh.HashedCount >= 5 && fh.Lines.Any(l => l.StartsWith("bitmaps\\used.bitmap\t")) && fh.Lines.Single(l => l.StartsWith("bitmaps\\unused.bitmap\t")).Split('\t').Length == 3,
                        "hashes on the relevant files only: " + fh.HashedCount);
            Assert.Eq(null, CaptureRecord.Write(farm, Id(), @"scenarios\m\m\m", "m", 200, "r1", fh, DateTime.Now), "record with hashes");
            Assert.True(eval().Allowed && !eval().TagsChanged, "nothing changed");
            // (1) Sapien re-saves the scenario + a shader + the used bitmap with IDENTICAL bytes: mtime moves, content equal -> not a change
            foreach (var f in new[] { @"scenarios\m\m\m.scenario", @"shaders\s1.shader", @"bitmaps\used.bitmap", "scenery1.scenery" }) Touch(Path.Combine(t, f), 1);
            var v = eval();
            Assert.True(v.Allowed && !v.TagsChanged && v.ChangedTagsTotal == 0, "identical re-saves do not ask: " + string.Join("; ", v.ChangedTags));
            Assert.Eq(4, v.IdenticalResaves, "four identical re-saves counted");
            // (2) a relevant change (same size, different bytes, mtime moved) asks
            File.WriteAllText(Path.Combine(t, "scenery1.scenery"), "scen-1"); Touch(Path.Combine(t, "scenery1.scenery"), 2);
            v = eval();
            Assert.True(v.TagsChanged && v.ChangedTagsTotal == 1 && v.ChangedTags.Single() == "changed  scenery1.scenery", "same-size content change is a change: " + string.Join("; ", v.ChangedTags));
            File.WriteAllText(Path.Combine(t, "scenery1.scenery"), "scen-0"); Touch(Path.Combine(t, "scenery1.scenery"), 2);
            // (3) not bake-relevant changes are information only: a sound, the AI resource, a bitmap the map does not use
            File.WriteAllText(Path.Combine(t, @"sounds\a.sound"), "snd-CHANGED-longer");
            File.WriteAllText(Path.Combine(t, @"scenarios\m\m\m.scenario_ai_resource"), "ai2");
            File.WriteAllText(Path.Combine(t, @"bitmaps\unused.bitmap"), "bitmap-unused-1-longer");
            File.WriteAllText(Path.Combine(t, @"sounds\new.sound"), "n");
            v = eval();
            Assert.True(v.Allowed && !v.TagsChanged, "unrelated changes never ask: " + string.Join("; ", v.ChangedTags));
            Assert.Eq(4, v.InfoTagsTotal, "four info-only changes");
            Assert.Contains(string.Join("|", v.InfoTags), "changed  bitmaps\\unused.bitmap", "the unused bitmap is listed as info");
            Assert.Contains(v.Describe(), "info only", "Describe says so");
            // (4) the used bitmap really changes (bigger): relevant
            File.WriteAllText(Path.Combine(t, @"bitmaps\used.bitmap"), "bitmap-used-1-longer");
            v = eval();
            Assert.True(v.TagsChanged && v.ChangedTags.Single() == @"changed  bitmaps\used.bitmap", "a used bitmap change asks: " + string.Join("; ", v.ChangedTags));
            File.WriteAllText(Path.Combine(t, @"bitmaps\used.bitmap"), "bitmap-used-0"); Touch(Path.Combine(t, @"bitmaps\used.bitmap"), 3);
            // (5) an OLD record (no hash column) keeps the mtime behaviour for the relevant files: a touched scenery asks; the relevance split still applies
            File.WriteAllText(Path.Combine(t, @"sounds\a.sound"), "snd-0"); File.Delete(Path.Combine(t, @"sounds\new.sound"));
            File.WriteAllText(Path.Combine(t, @"scenarios\m\m\m.scenario_ai_resource"), "ai");
            File.WriteAllText(Path.Combine(t, @"bitmaps\unused.bitmap"), "bitmap-unused-0");
            Assert.Eq(null, CaptureRecord.Write(farm, Id(), @"scenarios\m\m\m", "m", 200, "r2", TagsFingerprint.Compute(root, set), DateTime.Now), "an old-style record (no hashes)");
            Assert.Eq(0L, CaptureRecord.Read(farm).Obj("tags").Long("hashed") ?? -1L, "hashed = 0");
            Touch(Path.Combine(t, "scenery1.scenery"), 5);
            v = eval();
            Assert.True(v.TagsChanged && v.ChangedTags.Single() == "changed  scenery1.scenery" && v.IdenticalResaves == 0, "old record: mtime-only change still asks: " + string.Join("; ", v.ChangedTags));
            Touch(Path.Combine(t, @"sounds\a.sound"), 5);
            v = eval();
            Assert.Eq(1, v.InfoTagsTotal, "old record: an unrelated touch is info only");
            // (6) our own install restamps the scenario line and a hashed record keeps its hash column
            Assert.Eq(null, CaptureRecord.Write(farm, Id(), @"scenarios\m\m\m", "m", 200, "r3", TagsFingerprint.ComputeWithHashes(root, set, @"scenarios\m\m\m", "m"), DateTime.Now), "hashed record again");
            File.WriteAllText(Path.Combine(t, @"scenarios\m\m\m.scenario"), "HDR base_mapshaders\\s1\0 tail bsp\0 + lightmap ref");
            Assert.True(CaptureRecord.RestampFiles(farm, root, new[] { @"scenarios\m\m\m.scenario" }), "restamped");
            var fp2 = TagsFingerprint.Load(Path.Combine(farm, CaptureRecord.TagsFileName));
            Assert.True(fp2.Lines.Single(l => l.StartsWith("scenarios\\m\\m\\m.scenario\t")).Split('\t').Length == 4, "the restamped scenario line kept a content hash");
            Assert.Eq(tags().Md5, CaptureRecord.Read(farm).Obj("tags").Str("md5"), "restamped md5 == a fresh fingerprint");
            v = eval();
            Assert.True(v.Allowed && !v.TagsChanged, "after the restamp: no change: " + string.Join("; ", v.ChangedTags));
        }

        private static void HistoryEta()
        {
            var h = new List<HistoryEntry>
            {
                new HistoryEntry { Scenario = "s", Bsp = "b", Quality = "super", State = "DONE", StartedUtc = DateTime.UtcNow.AddDays(-1), Seconds = 1000,
                                   Steps = new Dictionary<string, double> { { "Capture", 100 }, { "GpuBake", 600 } } },
                new HistoryEntry { Scenario = "s", Bsp = "b", Quality = "super", State = "DONE", Reuse = true, StartedUtc = DateTime.UtcNow, Seconds = 50 },
            };
            string basis;
            var eta = History.CustomEta(h, "s", "b", 40000000, 16, out basis);
            // capture 100 * 2 + bake 600 * 4 + rest 300 = 2900
            Assert.True(eta.HasValue && Math.Abs(eta.Value - 2900) < 1e-6, "ETA " + eta);
            Assert.Contains(basis, "scaled from the Super run", "basis");
            Assert.True(History.CustomEta(h, "s", "other", 1, 1, out basis) == null, "no super run -> unknown");
            Assert.Eq(50.0, History.PlainEta(h, "s", "b", "super").Value, "plain ETA = last finished");
        }

        private const string Tut = @"scenarios\solo\01a_tutorial", Spc = @"scenarios\solo\01b_spacestation";

        private static void CrossFolderPicker()
        {
            string root = C.Sb.Dir("unit_xbsp");
            Action<string> mk = rel => { string p = Path.Combine(root, "tags", rel); Directory.CreateDirectory(Path.GetDirectoryName(p)); File.WriteAllText(p, "x"); };
            string scen = Spc + @"\01b_spacestation";
            mk(scen + ".scenario");
            mk(Spc + @"\01_bsp_2.scenario_structure_bsp");
            mk(Spc + @"\01outro_bsp.scenario_structure_bsp");
            mk(Tut + @"\01_bsp_0.scenario_structure_bsp");
            mk(Tut + @"\01_bsp_1.scenario_structure_bsp");
            var refs = new[] { Tut + @"\01_bsp_0", Tut + @"\01_bsp_1", Spc + @"\01_bsp_2", Spc + @"\01outro_bsp", Tut + @"\missing_bsp" };
            List<string> notes;
            // an engine that resolves the BSP from the scenario: every referenced BSP, other folders labelled
            var c = MapQuery.BspChoices(root, scen, refs, null, out notes);
            Assert.Seq(new[] { "01_bsp_0  (from " + Tut + ")", "01_bsp_1  (from " + Tut + ")", "01_bsp_2", "01outro_bsp" }, c.Select(x => x.Label).ToList(), "labels, in the scenario's order");
            Assert.Seq(new[] { "01_bsp_0", "01_bsp_1", "01_bsp_2", "01outro_bsp" }, c.Select(x => x.Name).ToList(), "the plain name is what gpu_bake -Bsp gets");
            Assert.Eq(Tut + @"\01_bsp_1", c[1].Rel, "the tag path of an other-folder BSP");
            Assert.True(c[0].CrossFolder && c[1].CrossFolder && !c[2].CrossFolder && !c[3].CrossFolder && c[2].Rel == null, "beside-the-scenario entries carry no path (every pre-0.6.4 bake)");
            Assert.Eq("01_bsp_1  (from scenarios\\solo\\01a_tutorial)", c[1].ToString(), "the exact label the user sees");
            Assert.Eq(1, notes.Count, "one note: " + string.Join(" | ", notes));
            Assert.Contains(notes[0], "missing_bsp", "the missing tag is named");
            Assert.Contains(notes[0], "does not exist", "and said to be missing");
            // an older engine: the pre-0.6.4 list (only a BSP file beside the scenario) + a plain note naming the others
            var o = MapQuery.BspChoices(root, scen, refs, BakeOptions.CrossFolderBspNeedsEngine, out notes);
            Assert.Seq(new[] { "01_bsp_2", "01outro_bsp" }, o.Select(x => x.Label).ToList(), "old engine: only the BSPs beside the scenario");
            Assert.True(o.All(x => !x.CrossFolder), "no other-folder entry");
            Assert.Eq(1, notes.Count, "one plain message");
            Assert.Contains(notes[0], "3 BSP(s) in other folders", "counts the ones it cannot offer");
            Assert.Contains(notes[0], "01_bsp_1 (" + Tut + ")", "names them with their folder");
            Assert.Contains(notes[0], "needs engine 0.6.4 or newer", "and says what is needed");
            // two entries with one name in different folders: the engine refuses them, so the picker does not offer them
            mk(@"scenarios\solo\other\01_bsp_1.scenario_structure_bsp");
            var amb = MapQuery.BspChoices(root, scen, refs.Concat(new[] { @"scenarios\solo\other\01_bsp_1" }), null, out notes);
            Assert.True(!amb.Any(x => x.Name == "01_bsp_1"), "ambiguous name not offered");
            Assert.True(notes.Any(n => n.Contains("2 structure_bsps entries named 01_bsp_1")), "and explained: " + string.Join(" | ", notes));
            // no usable reference: the folder listing, as before
            var folderList = MapQuery.Bsps(root, scen).ToArray();       // the folder listing's own order (ordinal, ignoring case)
            Assert.Seq(new[] { "01_bsp_2", "01outro_bsp" }.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray(), folderList, "the folder listing");
            Assert.Seq(folderList, MapQuery.BspChoices(root, scen, null, null, out notes).Select(x => x.Label).ToList(), "no references: the folder listing");
            Assert.Seq(folderList, MapQuery.BspChoices(root, scen, new[] { Tut + @"\missing_bsp" }, null, out notes).Select(x => x.Label).ToList(), "only a missing reference: the folder listing");
            // a referenced BSP that is ALSO copied beside the scenario: the referenced one (other folder) is what is offered
            mk(Spc + @"\01_bsp_1.scenario_structure_bsp");
            var dup = MapQuery.BspChoices(root, scen, refs, null, out notes);
            Assert.True(dup.Single(x => x.Name == "01_bsp_1").CrossFolder, "the copy beside the scenario does not hide the referenced BSP");

            // the map query's JSON carries the references
            var mi = MapQuery.Parse(new[] { "MAPQUERY {\"bsps\": [\"01_bsp_0\"], \"bspRefs\": [\"scenarios\\\\solo\\\\01a_tutorial\\\\01_bsp_0\", \"scenarios\\\\solo\\\\01a_tutorial\\\\01_bsp_1\"], \"points\": 0, \"pointsError\": null, \"ltmpExists\": false, \"envs\": null, \"groups\": null, \"envsError\": null}" }, 0, "");
            Assert.True(mi.Ok, "ok");
            Assert.Seq(new[] { Tut + @"\01_bsp_0", Tut + @"\01_bsp_1" }, mi.BspRefs, "bspRefs parsed, full paths");
            Assert.Seq(new[] { "01_bsp_0" }, mi.Bsps, "bsps unchanged (leaf names)");
            Assert.Eq(0, MapQuery.Parse(new[] { "MAPQUERY {\"bsps\": [], \"points\": 0, \"pointsError\": null, \"ltmpExists\": false}" }, 0, "").BspRefs.Count, "an old-format result has no refs");
            Assert.Contains(MapQuery.Code, "out['bspRefs'].append", "the snippet collects the full tag paths");

            // options
            var bo = BakeOptions.Defaults(); bo.Root = root; bo.ScenarioRel = scen; bo.Bsp = "01_bsp_1";
            Assert.Eq(0, bo.Validate(true).Count, "no BspRel: valid");
            Assert.Eq(null, bo.BspRel, "default: beside the scenario");
            Assert.Eq(Path.Combine(root, "tags", Spc, "01_bsp_1.scenario_structure_bsp"), bo.BspTagFile(Path.Combine(root, "tags", Spc)), "no BspRel: the file beside the scenario");
            bo.BspRel = Tut + @"\01_bsp_1";
            Assert.Eq(0, bo.Validate(true).Count, "an other-folder BSP path: valid");
            Assert.Eq(Path.Combine(root, "tags", Tut, "01_bsp_1.scenario_structure_bsp"), bo.BspTagFile(Path.Combine(root, "tags", Spc)), "BspRel: that tag");
            Assert.Contains(bo.Summary(), "BSP from " + Tut, "the options line says where the BSP is");
            Assert.True(!BakeOptions.Defaults().Summary().Contains("BSP from"), "default: nothing said");
            bo.BspRel = @"..\x\01_bsp_1"; Assert.True(bo.Validate(true).Any(e => e.Contains("not a plain tags-relative path")), "leaving the tags folder is refused");
            bo.BspRel = Tut + @"\other"; Assert.True(bo.Validate(true).Any(e => e.Contains("does not end in the BSP name")), "the path must end in the BSP name");
            bo.BspRel = @"C:\x\01_bsp_1"; Assert.True(bo.Validate(true).Count > 0, "a rooted path is refused");
            Assert.Eq(Tut, BakeOptions.BspFolder(Tut + @"\01_bsp_1"), "BspFolder");
            Assert.Eq("", BakeOptions.BspFolder("01_bsp_1"), "BspFolder of a bare name");
        }

        private static void CrossFolderGate()
        {
            var good = AppHost.Create(new HostConfig { PayloadDir = C.BuildPayload(C.Sb.Dir("payload_xbsp_gate"), crossBspEngine: true) });
            Assert.True(good.HasPayload, "payload loads: " + good.PayloadError);
            var o = BakeOptions.Defaults();
            Assert.Eq(null, good.CrossFolderBspWhy(o), "an engine whose parameter list declares -WriterOnly and -ToolOverlay: supported");
            var old = AppHost.Create(new HostConfig { PayloadDir = C.PayloadDir });
            string why = old.CrossFolderBspWhy(o);
            Assert.True(why != null, "the default (0.6.3-shaped) test engine: not supported");
            Assert.Contains(why, BakeOptions.CrossFolderBspNeedsEngine, "ends with the plain requirement");
            Assert.Contains(why, "Baking a BSP from another folder needs engine 0.6.4 or newer.", "the exact sentence");
            Assert.Contains(why, "engine_v373/h2lm-bake.exe", "names the engine's bake program");
            Assert.Contains(why, "-WriterOnly", "and the missing parameter");
            // Custom runs engine_custom: that engine decides for Custom
            var cust = AppHost.Create(new HostConfig { PayloadDir = C.BuildPayload(C.Sb.Dir("payload_xbsp_gate_c"), customEngine: true, crossBspEngine: true) });
            var oc = BakeOptions.Defaults(); oc.Quality = Quality.Custom;
            Assert.Eq(null, cust.CrossFolderBspWhy(oc), "Custom with a declaring engine_custom: supported");
            var none = AppHost.Create(new HostConfig { PayloadDir = Path.Combine(C.Sb.Dir("payload_xbsp_gate_none")) });
            Assert.True(!none.HasPayload && none.CrossFolderBspWhy(o) != null, "no payload: not supported");
            // the BSP selection is the only thing it gates: Compatibility mode and the Scenery fix gates are independent
            Assert.Eq(null, good.SceneryPermutationFixWhy(o), "independent of the scenery gate");
            Assert.True(good.CompatEngineWhy(o) != null, "independent of the compat gate (this payload has no compat engine)");
        }

        private static void StageWarningDetect()
        {
            // the exact engine 0.6.6 texts
            var v = StageWarning.Detect("         WARN  set.d.uv_on_alpha255                                       WARNING: 1 of 44171 lit UVs are not on an alpha-255 texel (tolerated: <= 16); cluster lit UVs 35571/35572, definition lit UVs 8599/8599 on alpha-255 texels");
            Assert.True(v != null && v.Kind == "validate", "lmw_validate WARN line");
            Assert.Contains(v.Detail, "set.d.uv_on_alpha255: 1 of 44171 lit UVs", "check name + detail without the WARNING: prefix");
            var v2 = StageWarning.Detect("      *** lmw_validate: set.d.uv_on_alpha255: WARNING: 1 of 44171 lit UVs are not on an alpha-255 texel (tolerated: <= 16); x");
            Assert.True(v2 != null && v2.Kind == "validate" && v2.Key == v.Key, "the gpu_bake Note form: same kind");
            var f = StageWarning.Detect("[tagwriter   10.8s] *** WARNING: filled 2 uncovered texel(s) under lit vertex UVs from their covered neighbours (page, x, y: [(17, 167, 179)])");
            Assert.True(f != null && f.Kind == "fill", "writer fill line");
            Assert.Contains(f.Detail, "filled 2 uncovered texel(s)", "count carried");
            var f2 = StageWarning.Detect("      *** tag writer: filled 2 uncovered texel(s) under lit vertex UVs from their covered neighbours (page, x, y: [])");
            Assert.True(f2 != null && f2.Key == f.Key, "the Note form of the fill: same kind");
            Assert.True(v.Key != f.Key, "two kinds, two warnings");
            // not warnings
            Assert.True(StageWarning.Detect("14 checks, 0 failed, 1 warning(s): set.d.uv_on_alpha255  (1.9 s)") == null, "the summary line");
            Assert.True(StageWarning.Detect("   *** FAIL  set.d.uv_on_alpha255      cluster lit UVs 9/100") == null, "a FAIL is not a tolerated deviation");
            Assert.True(StageWarning.Detect("      *** tag writer FAILED: lmw_validate.py --check-set REFUSED the stage") == null, "a refusal");
            Assert.True(StageWarning.Detect("uncovered texels under lit UVs: none to fill") == null && StageWarning.Detect("") == null && StageWarning.Detect(null) == null, "none / empty");
            string w = StageWarning.WarningText(f);
            Assert.True(w.StartsWith(StageWarning.WarnPrefix, StringComparison.Ordinal), "warning text: " + w);
            Assert.True(StageWarning.Detect(w) == null && StageWarning.Detect("*** " + w) == null, "own warning ignored");
            Assert.Contains(StageWarning.SummaryText(f), "installed with a tolerated deviation", "summary sentence");
            // OUT\tagw_validate.json decides a stage-only result
            string dir = Path.Combine(Path.GetTempPath(), "h2lm_vp_" + Guid.NewGuid().ToString("N"));
            string stage = Path.Combine(dir, "tagw_stage");
            Directory.CreateDirectory(stage);
            try
            {
                string rep = Path.Combine(stage, "tagw_report.json");
                File.WriteAllText(rep, "{\"status\":\"written\"}");
                string vj = Path.Combine(dir, "tagw_validate.json");
                Assert.True(BakeSession.ValidateProblem(rep) == null, "no gate json: no problem");
                File.WriteAllText(vj, "{\"failed\":[],\"warnings\":[{\"check\":\"set.d.uv_on_alpha255\",\"detail\":\"x\"}]}");
                Assert.True(BakeSession.ValidateProblem(rep) == null, "WARN only: the stage installs");
                File.WriteAllText(vj, "{\"failed\":[\"set.d.uv_on_alpha255\",\"set.d.checksum\"],\"warnings\":[]}");
                string why = BakeSession.ValidateProblem(rep);
                Assert.True(why != null && why.StartsWith("lmw_validate refused the stage: set.d.uv_on_alpha255, set.d.checksum", StringComparison.Ordinal), "failed checks: " + why);
                Assert.True(BakeSession.ValidateProblem(rep, DateTime.UtcNow.AddHours(1)) == null, "a gate json older than the run is stale, not this run's");
                File.WriteAllText(vj, "not json");
                Assert.True(BakeSession.ValidateProblem(rep) == null, "unreadable: the older rule (the report) stands");
            }
            finally
            {
                try
                {
                    foreach (var fl in Directory.GetFiles(stage)) File.Delete(fl);
                    foreach (var fl in Directory.GetFiles(dir)) File.Delete(fl);
                    Directory.Delete(stage);
                    Directory.Delete(dir);
                }
                catch (Exception) { }
            }
        }

        private static void FallbackDetect()
        {
            // the exact texts of engine 0.6.4 gpu_bake.ps1 (all printed by its Note function as "      *** <text>")
            var a = WriteBackFallback.Detect("      *** direct tag writer FAILED -- falling back to the tool write-back: PHASE 4a: the skeleton tool run failed (exit 1)");
            Assert.True(a != null && a.Direction == FallbackDirection.DirectToTool && !a.HeadsUp, "FAILED -- falling back: direct -> tool, an actual fallback");
            Assert.Eq("PHASE 4a: the skeleton tool run failed (exit 1)", a.Why, "the engine's reason");
            var b = WriteBackFallback.Detect(@"      *** -WriteBackMode direct cannot run: C:\x\v043-tagwriter\lm_tagwriter.py; a py with numpy -- using -WriteBackMode tool");
            Assert.True(b != null && b.Direction == FallbackDirection.DirectToTool && !b.HeadsUp, "cannot run -- using tool: direct -> tool");
            Assert.Eq(@"C:\x\v043-tagwriter\lm_tagwriter.py; a py with numpy", b.Why, "the missing pieces");
            var h = WriteBackFallback.Detect("      *** tag writer: the skeleton run did not start (boom) -- phase 4a will fall back");
            Assert.True(h != null && h.HeadsUp && h.Direction == FallbackDirection.DirectToTool && h.Why == "boom", "the heads-up before the fallback");
            Assert.True(h.Key != a.Key, "a heads-up and the fallback are different warnings");
            var r = WriteBackFallback.Detect("      *** falling back to the direct tag writer: tool write-back refused");
            Assert.True(r != null && r.Direction == FallbackDirection.ToolToDirect, "the opposite direction is recognised too");
            // not fallbacks
            Assert.True(WriteBackFallback.Detect("      *** tag writer FAILED: fake skeleton refused") == null, "a stage-only writer failure has no fallback");
            Assert.True(WriteBackFallback.Detect("[4] WRITE-BACK - inject the GPU lighting into the tool and let it save the tag") == null, "a phase banner");
            Assert.True(WriteBackFallback.Detect("      *** GPULM_COMPAT=1: the FP32-only double-single (df64) kernel set is FORCED") == null, "another note");
            Assert.True(WriteBackFallback.Detect("") == null && WriteBackFallback.Detect(null) == null && WriteBackFallback.Detect("   ") == null, "empty");
            // the shell's own warning is never detected again (its reason text can contain the engine's phrase)
            string w = WriteBackFallback.WarningText(a);
            Assert.True(w.StartsWith("WARNING: the lightmap write-back fell back from the DIRECT tag writer to the older TOOL write-back", StringComparison.Ordinal), "warning text: " + w);
            Assert.Contains(w, "PHASE 4a: the skeleton tool run failed (exit 1)", "carries the engine's reason");
            Assert.Contains(w, "ambient occlusion and light probes are not applied by this path", "says what it means");
            Assert.True(WriteBackFallback.Detect("*** " + w) == null && WriteBackFallback.Detect(w) == null, "own warning ignored");
            var self = new FallbackInfo { Direction = FallbackDirection.DirectToTool, Why = "direct tag writer FAILED -- falling back to the tool write-back: x" };
            Assert.True(WriteBackFallback.Detect("*** " + WriteBackFallback.WarningText(self)) == null, "even when the reason contains the phrase");
            Assert.Contains(WriteBackFallback.WarningText(h), "is about to fall back", "heads-up wording");
            Assert.Contains(WriteBackFallback.WarningText(r), "fell back from the TOOL write-back to the DIRECT tag writer", "reverse wording");
            Assert.Eq("WARNING: the write-back fell back from the DIRECT tag writer to the TOOL write-back (PHASE 4a: the skeleton tool run failed (exit 1))", WriteBackFallback.SummaryText(a), "summary sentence");
            Assert.Eq("WARNING: the write-back fell back from the TOOL write-back to the DIRECT tag writer (tool write-back refused)", WriteBackFallback.SummaryText(r), "reverse summary");
        }

        private static void MapQueryParse()
        {
            var mi = MapQuery.Parse(new[] { "noise", "MAPQUERY {\"bsps\": [\"a\", \"b\"], \"points\": 11, \"pointsError\": null, \"ltmpExists\": true, \"envs\": 11, \"groups\": 1, \"envsError\": null}" }, 0, "");
            Assert.True(mi.Ok, "ok");
            Assert.Eq(11, mi.Points.Value, "points");
            Assert.Eq(11, mi.Envs.Value, "envs");
            Assert.Seq(new[] { "a", "b" }, mi.Bsps, "bsps");
            var bad = MapQuery.Parse(new[] { "Traceback..." }, 1, "boom");
            Assert.True(!bad.Ok && bad.Error.Contains("boom"), "no result line");
            Assert.True(MapQuery.Code.IndexOf('"') < 0, "the snippet has no double quote (argv-safe)");
            // 1.4.2: the lightmap each structure_bsps entry references; a reference to another name / folder is repointed by the bake
            Assert.True(mi.LtmpBsps.Count == 0 && mi.LightmapRefOf("a") == null && mi.LightmapRepointNote(@"scenarios\multi\a\a", "a") == null, "an old-format result: not known, no note");
            Assert.Eq(@"scenarios\custom\gpu\bm\bm_bm_lightmap", MapInfo.BakedLightmapRef(@"scenarios/custom/gpu/bm/bm.scenario".Replace(".scenario", ""), "bm"), "the baked lightmap's tag path");
            Assert.Eq("s_b_lightmap", MapInfo.BakedLightmapRef("s", "b"), "a scenario at the tags root");
            Func<string, string, MapInfo> lm = (bsps, refs) => MapQuery.Parse(new[] { "MAPQUERY {\"bsps\": [], \"points\": 0, \"pointsError\": null, \"ltmpExists\": false, \"ltmpBsps\": [" + bsps + "], \"ltmpRefs\": [" + refs + "]}" }, 0, "");
            var other = lm("\"scenarios\\\\custom\\\\gpu\\\\bm\\\\bm\", \"scenarios\\\\custom\\\\gpu\\\\bm\\\\bm_b\"", "\"scenarios\\\\multi\\\\bm\\\\bm_bm_lightmap\", \"\"");
            Assert.Eq(@"scenarios\multi\bm\bm_bm_lightmap", other.LightmapRefOf("BM"), "the entry's reference (BSP name: case ignored)");
            Assert.Eq("", other.LightmapRefOf("bm_b"), "an entry without a lightmap yet");
            Assert.True(other.LightmapRefOf("nope") == null && other.LightmapRefOf("") == null, "no such entry / no BSP");
            string note = other.LightmapRepointNote(@"scenarios\custom\gpu\bm\bm", "bm");
            Assert.True(note != null && note.Contains(@"scenarios\multi\bm\bm_bm_lightmap") && note.Contains(@"scenarios\custom\gpu\bm\bm_bm_lightmap") && note.Contains("as the original tool does"), "another folder: the note names both paths: " + note);
            Assert.True(other.LightmapRepointNote(@"scenarios\custom\gpu\bm\bm", "bm_b") == null, "no lightmap yet (a first bake): no note");
            var same = lm("\"scenarios\\\\multi\\\\bm\\\\bm\"", "\"SCENARIOS\\\\multi\\\\BM\\\\bm_bm_lightmap\"");
            Assert.True(same.LightmapRepointNote(@"scenarios\multi\bm\bm", "bm") == null, "the same reference (case ignored): no note");
            var twice = lm("\"a\\\\bm\", \"b\\\\bm\"", "\"x\", \"y\"");
            Assert.True(twice.LightmapRefOf("bm") == null && twice.LightmapRepointNote("a\\s", "bm") == null, "two entries name the BSP: not decided here");
            Assert.True(lm("\"a\\\\bm\"", "").LtmpBsps.Count == 0, "lists of different length are not taken");
            Assert.Contains(MapQuery.Code, "out['ltmpRefs'].append", "the snippet collects the lightmap references");
        }

        // ------------------------------------------------------------------ 1.0: empty instanced geometry (a % object holding only +portal faces)

        private const string MqBase = "\"bsps\": [\"b\"], \"bspRefs\": [\"scenarios\\\\multi\\\\b\\\\b\"], \"points\": 0, \"pointsError\": null, \"ltmpExists\": false, \"envs\": null, \"groups\": null, \"envsError\": null";

        private static MapInfo Mq(string extra) { return MapQuery.Parse(new[] { "MAPQUERY {" + MqBase + (extra == null ? "" : ", " + extra) + "}" }, 0, ""); }

        private static MapInfo WithEmpty(int? clusters, params string[] names) { return new MapInfo { EmptyInstances = names.ToList(), Clusters = clusters }; }

        private static void MapQueryEmptyInstances()
        {
            // parsing: present
            var one = Mq("\"emptyInstances\": [\"portals\"], \"clusters\": 1, \"bspError\": null");
            Assert.True(one.Ok, "ok");
            Assert.Seq(new[] { "portals" }, one.EmptyInstances, "emptyInstances");
            Assert.Eq(1, one.Clusters.Value, "clusters");
            Assert.True(one.BspError == null, "no bspError");
            var none = Mq("\"emptyInstances\": [], \"clusters\": 28, \"bspError\": null");
            Assert.Eq(0, none.EmptyInstances.Count, "none");
            Assert.Eq(28, none.Clusters.Value, "28 clusters");
            // an older payload's result: no keys -> empty list, nulls, still Ok
            var old = Mq(null);
            Assert.True(old.Ok && old.EmptyInstances != null && old.EmptyInstances.Count == 0 && old.Clusters == null && old.BspError == null, "old result: empty list, nulls, ok");
            Assert.True(old.EmptyInstanceWarning() == null && old.EmptyInstanceShort() == null, "old result: no warning");
            // the BSP could not be read: an error string, nulls, still Ok (the query never fails because of this part)
            var err = Mq("\"emptyInstances\": null, \"clusters\": null, \"bspError\": \"TagIOError: bad tag\"");
            Assert.True(err.Ok, "a BSP read error does not fail the query");
            Assert.True(err.EmptyInstances != null && err.EmptyInstances.Count == 0 && err.Clusters == null, "error: empty list, no clusters");
            Assert.Eq("TagIOError: bad tag", err.BspError, "bspError");
            Assert.True(err.EmptyInstanceWarning() == null, "error: no warning");
            // Ok does not depend on the new fields
            var failed = Mq("\"emptyInstances\": [\"x\"], \"clusters\": 1, \"bspError\": null");
            failed.PointsError = "boom";
            Assert.True(!failed.Ok, "Ok still follows Error / PointsError");

            // the texts: 0 names
            Assert.True(WithEmpty(1).EmptyInstanceWarning() == null && WithEmpty(1).EmptyInstanceShort() == null, "0 names: null");
            // 1 name, 1 cluster vs 28
            const string body = " An object whose name starts with % is exported as instanced geometry; faces in it that use only +portal (or another non-rendered material) are dropped, so they do not work as portals. The map still bakes. To make the portals work, move those faces into the level mesh (an object without the % prefix) and import the level again.";
            Assert.Eq("instanced geometry \"%portals\" has no visible geometry." + body + " This BSP has 1 cluster, so no portal is in effect.", WithEmpty(1, "portals").EmptyInstanceWarning(), "1 name, 1 cluster");
            Assert.Eq("instanced geometry \"%portals\" has no visible geometry." + body, WithEmpty(28, "portals").EmptyInstanceWarning(), "1 name, 28 clusters: no cluster sentence");
            Assert.Eq("instanced geometry \"%portals\" has no visible geometry." + body, WithEmpty(null, "portals").EmptyInstanceWarning(), "clusters unknown: no cluster sentence");
            Assert.Eq("WARNING: \"%portals\" has no visible geometry (portals in instanced geometry do not work; the map still bakes)", WithEmpty(1, "portals").EmptyInstanceShort(), "short, 1 name");
            // 6 names: 5 listed, then "and 1 more"; an unnamed one is "instance #index"
            var six = WithEmpty(28, "a", "b", "#2", "d", "e", "f");
            Assert.Eq("instanced geometry \"%a\", \"%b\", instance #2, \"%d\", \"%e\" and 1 more have no visible geometry." + body, six.EmptyInstanceWarning(), "6 names, 28 clusters");
            Assert.Eq("instanced geometry \"%a\", \"%b\", instance #2, \"%d\", \"%e\" and 1 more have no visible geometry." + body + " This BSP has 1 cluster, so no portal is in effect.", WithEmpty(1, "a", "b", "#2", "d", "e", "f").EmptyInstanceWarning(), "6 names, 1 cluster");
            Assert.Eq("WARNING: \"%a\", \"%b\", instance #2, \"%d\", \"%e\" and 1 more have no visible geometry (portals in instanced geometry do not work; the map still bakes)", six.EmptyInstanceShort(), "short, 6 names");

            // the snippet: no new argument, the tags root is found from the scenario's own path, a BSP read error is caught
            Assert.Contains(MapQuery.Code, "os.path.basename(tp).lower() == 'tags'", "the tags root is the scenario's nearest 'tags' ancestor");
            Assert.Contains(MapQuery.Code, "out['bspError'] = '%s: %s' % (type(e).__name__, e)", "a BSP read error is caught");
            Assert.Seq(new[] { "-B", "-c", MapQuery.Code, "t", "s", "b", "l" }, MapQuery.Args("t", "s", "b", "l"), "the argv is unchanged");
        }

        private static string MqTagIoDir()
        {
            string d = C.Sb.Dir("mq_tagio");
            foreach (var f in new[] { C.FxTagIo, C.FxTagDefs })
            {
                string dst = Path.Combine(d, Path.GetFileName(f));
                if (!File.Exists(dst)) File.Copy(f, dst);
            }
            return d;
        }

        private static MapInfo RunMq(string scenarioFile, string bsp)
        {
            string dir = MqTagIoDir();
            var args = MapQuery.Args(dir, scenarioFile, bsp, Path.Combine(dir, "no_such.scenario_structure_lightmap"));
            return MapQuery.Run(C.PyExe, args, dir, H2Lm.Proc.ChildEnvironment.FromCurrentProcess());
        }

        private static void MapQueryEmptyInstancesRealNone()
        {
            string scen = Path.Combine(C.MineRoot, @"tags\scenarios\multi\cyclotron\cyclotron.scenario");
            if (!File.Exists(scen) || !File.Exists(Path.ChangeExtension(scen, ".scenario_structure_bsp"))) throw new TestSkip("no cyclotron scenario / BSP under the --mine root");
            var mi = RunMq(scen, "cyclotron");
            Assert.True(mi.Ok, "ok: " + mi.Error + mi.PointsError);
            Assert.True(mi.BspError == null, "the BSP was read: " + mi.BspError);
            Assert.Eq(0, mi.EmptyInstances.Count, "no empty instanced geometry");
            Assert.True(mi.Clusters.HasValue && mi.Clusters.Value > 1, "clusters counted: " + mi.Clusters);
            Assert.True(mi.EmptyInstanceWarning() == null, "no warning");
            // 1.4.2: the query reports the lightmap the scenario's entry references; a baked production map references the lightmap a bake writes
            Assert.True(mi.LtmpBsps.Count >= 1 && mi.LtmpBsps.Count == mi.LtmpRefs.Count, "lightmap references reported: " + mi.LtmpBsps.Count);
            string lref = mi.LightmapRefOf("cyclotron");
            Assert.True(lref != null, "the cyclotron entry's lightmap reference was read");
            if (lref.Length > 0)
            {
                Assert.Eq(MapInfo.BakedLightmapRef(@"scenarios\multi\cyclotron\cyclotron", "cyclotron").ToLowerInvariant(), lref.ToLowerInvariant(), "it is the lightmap a bake writes");
                Assert.True(mi.LightmapRepointNote(@"scenarios\multi\cyclotron\cyclotron", "cyclotron") == null, "no repoint note");
                Assert.True(mi.LightmapRepointNote(@"scenarios\custom\copy\cyclotron", "cyclotron") != null, "seen from a copy in another folder: the note");
            }
            // a BSP the scenario does not reference: an error string, the query still ok
            var other = RunMq(scen, "no_such_bsp");
            Assert.True(other.Ok && other.BspError != null && other.EmptyInstances.Count == 0 && other.Clusters == null, "unknown BSP: error string, ok: " + other.BspError);
            // no BSP asked (the scenario-only query): nothing read, no error
            var sc = RunMq(scen, "");
            Assert.True(sc.Ok && sc.BspError == null && sc.EmptyInstances.Count == 0 && sc.Clusters == null, "scenario-only query");
        }

        private static void MapQueryEmptyInstancesRealSome()
        {
            string scen = Environment.GetEnvironmentVariable("H2LM_TEST_EMPTYINST_SCENARIO");
            if (string.IsNullOrEmpty(scen)) throw new TestSkip("set H2LM_TEST_EMPTYINST_SCENARIO to a .scenario whose BSP has instanced geometry with no visible geometry (H2LM_TEST_EMPTYINST_BSP: the BSP name, default the scenario's name)");
            if (!File.Exists(scen)) throw new TestSkip("no " + scen);
            string bsp = Environment.GetEnvironmentVariable("H2LM_TEST_EMPTYINST_BSP");
            if (string.IsNullOrEmpty(bsp)) bsp = Path.GetFileNameWithoutExtension(scen);
            var mi = RunMq(scen, bsp);
            Assert.True(mi.Ok, "ok: " + mi.Error + mi.PointsError);
            Assert.True(mi.BspError == null, "the BSP was read: " + mi.BspError);
            Assert.True(mi.EmptyInstances.Count >= 1, "empty instanced geometry found: " + mi.Raw);
            Assert.True(mi.Clusters.HasValue && mi.Clusters.Value >= 1, "clusters counted");
            Assert.True(mi.EmptyInstanceWarning() != null && mi.EmptyInstanceShort().StartsWith("WARNING: ", StringComparison.Ordinal), "warning texts");
            Console.WriteLine("    " + mi.Raw);
        }
    }
}

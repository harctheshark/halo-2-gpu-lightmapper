// S3.1-S3.4 option -> pipeline mapping (FINAL_DESIGN section 5). Pure: builds the step list from the options and the resolved
// context; starts nothing, writes nothing. The same plan is printed by --dry-run and executed by BakeSession.
//
//   Lightmap Only, AO off     gpu_bake -Scenario S -Bsp B -Worker N -Quality Q [-SkipCapture] -SceneryFix -PluckerFix
//                             -WriteBackMode direct   = the production run_bake.ps1 argv WITHOUT -WriteBack (stage only).
//                             Stage-only (R1): a 'written' tagw_report.json made by this run is required (stage-check), else
//                             the run FAILS. Install (U3, was -WriteBack = gpu_bake's own [4b] install, which had no Retry):
//                             stage-or-tool-fallback = that same 'written' stage -> the SHELL installs OUT\tagw_stage with the
//                             command [4b] runs (the engine's own lmw_install.py, --backup-dir OUT\tag_backup_before_writeback,
//                             --auto-backup-root WORK\_TAGBAK_auto, --marker OUT\writeback_in_progress.txt), with Retry; no
//                             stage -> the production tool write-back fallback: the -WriteBack argv with -SkipCapture on this
//                             capture ([4a] again, then the tool's [4], as production falls back). A gpu_bake that refuses
//                             the stage-only bake because the direct writer cannot run at all -> the full -WriteBack argv.
//   Lightmap Only, AO on      gpu_bake stage-only -> OUT\skeleton + a 'written' tagw_report.json (else: the map fell back to the
//                             tool writer, AO needs the direct writer) -> gpu_ao trace (quality low->low, super/custom->super) ->
//                             apply --strength X --exponent Y --overwrite -> stage -> the shell installs OUT\ao\sXeY\tagw_stage.
//   AO only (0.6.8 xc8)       no lighting is baked: the lightmap that is already installed gets ambient occlusion added.
//                             [gpu_bake -CaptureOnly when the capture is new: phase 1 only] -> gpu_ao trace (the same AO trace) -> ao_existing.py stage
//                             (decodes the installed set, applies the full bake's occlusion to its pixels, regenerates P8, validates) -> OUToonly\sXeY\stage
//                             -> copy-final-stage -> install (backup first) -> verify. Refuses when the set is missing / does not match the BSP / already has AO.
//   Standard, no probe points identical to Lightmap Only.
//   Standard, probe points    lightmap stage-only in worker N (+ optional AO) -> copy the final stage to RUN\final_stage -> probe
//                             worker M: gpu_lightprobes (its own GPULM_SKY_HI capture, or a probe-ready reuse) --ltmp-src
//                             RUN\final_stage\<ltmp> -> sh_stage merge -> ONE lmw_install of RUN\final_stage.
//   Lightprobes only          ltmp-only backup -> copy of the live ltmp -> probe worker M: gpu_lightprobes -> sh_stage single ->
//                             live-ltmp-unchanged check -> ltmp-only install.
//   Custom P / MC             gpu_bake -Quality custom -Photons P -MCSamples MC (P2: the osoy_launch 'cuban' row on every custom
//                             tool run, incl. the tool write-back fallback -- U3: every fallback argv the shell builds carries
//                             -Photons / -MCSamples too); gpu_lightprobes --quality custom --photons --mc-samples.
//   Install                   py lmw_install.py install --stage RUN\final_stage --target-dir <tagdir> --backup-dir RUN\tagbak
//                             --marker WORK\standalone\markers\install_wNN.json (0.6.8 bounded temp: every mode installs from the KEEP copy of
//                             the final stage, the backup and the marker are in KEEP, never in the farm, which lives in WORK\Temp (safe to delete)
//                             and may be deleted at any moment; _TAGBAK_auto is retired in the shell's install -- no --auto-backup-root).
//   Farms                     0.6.8: OUT = <farm root>\farm_wNN, the farm root = WORK\Temp (safe to delete) when the payload's engine takes
//                             H2LM_FARMS (MANIFEST features.farms), else WORK (the 0.6.7 layout).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using H2GpuLightmapper.App;
using H2GpuLightmapper.Core.Payload;
using H2GpuLightmapper.Core.Preflight;
using H2GpuLightmapper.Core.Run;
using H2GpuLightmapper.Core.Safety;
using H2Lm.Proc;

namespace H2GpuLightmapper.Pipeline
{
    public sealed class PlanInput
    {
        public BakeOptions O;
        public string AppVersion, PayloadSource;
        public PayloadManifest Manifest;
        public ResolvedRuntime Rt;
        public ChildEnvironment Env;
        public string RunDir;
        /// <summary>Milestone 3 (.map bake): the overlay work folder (H2LM_WORK). gpu_lightprobes.py refuses a --farm that is not directly under H2LM_WORK, so its --farm is the
        /// overlay's farm_wNN junction (to the same real folder); every path the shell reads stays the real one. Null for every scenario bake.</summary>
        public string OverlayWork;
        public bool RunDirPredicted;
        public int? Worker, ProbeWorker;
        public string WorkerNote, ProbeWorkerNote;
        public int ProbePoints;
        public bool ProbePointsAssumed;
        /// <summary>X1: the adapter limits decided by the session (null = nothing passed: the production argv).</summary>
        public GpuLimits Limits;
        /// <summary>Compatibility mode (DF64): the kernel set the session decided (Unknown = the GPU is not known: dry run / GPU check skipped) and whether
        /// every engine the bake runs has the mode.</summary>
        public PrecisionMode Precision;
        public bool EngineHasCompat;
        /// <summary>X1: the probe-count preflight found the BSP close to the GPU probe pass's limit.</summary>
        public string ProbeWarning;
        public bool ReuseLightmap, ReuseProbe;
        public string LightmapReuseNote, ProbeReuseNote;
        /// <summary>1.4.0 (BakeOptions.ProbeOwnCapture is the opt-out): the light probes of a Standard bake run on the LIGHTMAP worker's capture. The lightmap
        /// capture is made (or was made: a reuse) with the probes' sky cube, the lightmap gpu_bake gets -KeepLattice, the probe driver gets the lightmap worker
        /// with --skip-capture --reuse-lattice, and there is no probe worker. Decided by the session (engine-gated).</summary>
        public bool SingleCapture;
        /// <summary>r31: the captureless decision (TagChain.Decide); null = not decided (the capture path, as before).</summary>
        public TagChainPlan TagChain;
        /// <summary>1.7.0 Draft Super: what is known about DirectX ray tracing when the plan is built (the device line modern_pt --check-dxr printed, or the dry run's note).</summary>
        public string DraftDxr;
    }

    public static class BakePlanner
    {
        public const int MapQueryTimeoutMs = 120000;
        public const int ShStageTimeoutMs = 10 * 60 * 1000;

        /// <summary>Does this option set bake light probes? (Probes mode always; Standard and, since 1.8.0, Lightmap Only when the BSP
        /// has probe points: an ordinary `tool lightmaps` run computes them too, lightmaps.cpp compute_light_probes. Any quality, Draft Super included.)</summary>
        public static bool NeedsProbes(BakeOptions o, int points) { return o.Mode == BakeMode.Probes || ((o.Mode == BakeMode.Standard || o.Mode == BakeMode.Lightmap) && points > 0); }
        /// <summary>Does it use the lightmap worker N? (everything but Probes mode)</summary>
        public static bool NeedsLightmapWorker(BakeOptions o) { return o.Mode != BakeMode.Probes; }
        /// <summary>Does it need the map query (probe points / environments)? (every mode that bakes a lightmap or probes)</summary>
        public static bool NeedsMapQuery(BakeOptions o) { return o.Mode != BakeMode.AoOnly && o.Mode != BakeMode.SeamStitch; }

        /// <summary>INST-relative bake program (h2lm-bake.exe) for the quality: Custom uses engine_custom (N3 guarded fullgpu) when the payload has it.</summary>
        public static string GpuBakeRel(BakeOptions o, PayloadManifest m)
        {
            if (o.Quality == Quality.Custom && m != null && m.InstComponent.Has(InstLayout.GpuBakeCustom)) return InstLayout.GpuBakeCustom;
            return InstLayout.GpuBake;
        }

        /// <param name="farmRoot">the folder that holds the workers: ResolvedRuntime.Farms (WORK\Temp (safe to delete) or WORK).</param>
        public static string FarmDir(string farmRoot, int w) { return Path.Combine(farmRoot, "farm_w" + w.ToString("D2", CultureInfo.InvariantCulture)); }

        /// <summary>The bake program's own arguments in the old launcher's order (+ the P2 custom parameters last).</summary>
        public static List<string> GpuBakeArgs(BakeOptions o, int worker, bool writeBack, bool skipCapture, GpuLimits limits = null)
        {
            var a = new List<string> { "-Scenario", o.ScenarioRel, "-Bsp", o.Bsp, "-Worker", worker.ToString(CultureInfo.InvariantCulture), "-Quality", o.QualityToken };
            if (writeBack) a.Add("-WriteBack");
            if (skipCapture) a.Add("-SkipCapture");
            if (o.Fixes) { a.Add("-SceneryFix"); a.Add("-PluckerFix"); }
            a.Add("-WriteBackMode"); a.Add("direct");
            if (o.Quality == Quality.Custom)
            {
                a.Add("-Photons"); a.Add(o.Photons.ToString(CultureInfo.InvariantCulture));
                a.Add("-MCSamples"); a.Add(o.Rays.ToString(CultureInfo.InvariantCulture));
            }
            // X1: sized for the adapter's VRAM. Both are 0 on a 24 GB card (the planner's own cap binds first), so that argv is unchanged.
            if (limits != null && limits.MaxCallsPerPart > 0) { a.Add("-MaxCallsPerPart"); a.Add(limits.MaxCallsPerPart.ToString(CultureInfo.InvariantCulture)); }
            if (limits != null && limits.BufCapMB > 0) { a.Add("-BufCapMB"); a.Add(limits.BufCapMB.ToString(CultureInfo.InvariantCulture)); }
            // X2: "Keep PC responsive - Slower Bakes!": the engine's own switch (it sets GPULM_RESPONSIVE=1 for its fullgpu runs). Last, and only
            // when ticked, so an unticked bake's argv is exactly what it was before this option.
            if (o.Responsive) a.Add("-Responsive");
            // the tool's per-vertex visibility gate (lm_tagwriter --exact-vertex-lighting): always on since 1.8.0 (dev: --no-exact-vertex-lighting). Every
            // gpu_bake the plan builds writes the direct-writer stage, so every one gets it.
            if (o.ExactVertexLighting) a.Add("-ExactVertexLighting");
            // 1.5 "Stitch lightmap seams (Experimental)": the engine's opt-in switch (lm_tagwriter --stitch-seams). Every gpu_bake writes the direct-writer
            // stage, so every one gets it; unticked = no byte of the argv changes. (Seam stitch only runs no gpu_bake that writes a lightmap.)
            if (o.StitchSeams && o.Mode != BakeMode.SeamStitch) a.Add("-" + BakeOptions.StitchSeamsSwitch);
            // 1.8.0 "Fewer lightmap seams": the engine's own tool write-back would write the ORIGINAL tool's patches, so it must stop instead
            if (writeBack && o.LowSeamApplies) a.Add("-NoAutoFallback");
            // "Scenery Multi Permutation Fix (Experimental Improvement)": the engine's opt-in switch. Only ever reached for an engine that declares it
            // (BakeSession.Prepare refuses otherwise; AppHost.SceneryPermutationFixWhy); the capture and the write-back both need it, so every
            // gpu_bake of the bake (incl. the tool write-back fallback argv) gets it. Unticked = no byte of the argv changes.
            if (o.SceneryPermutationFix) a.Add("-" + BakeOptions.SceneryPermutationFixSwitch);
            // 1.4.0 "Fill wide dark holes": the engine's opt-in parameter (engine-gated like the switch above). Unticked = no byte of the argv changes.
            if (o.FillWideHoles) { a.Add("-" + BakeOptions.FillWideHolesParam); a.Add(BakeOptions.FillWideHolesPasses.ToString(CultureInfo.InvariantCulture)); }
            return a;
        }

        /// <summary>r31: the capture path's bake argv with -SkipCapture where GpuBakeArgs puts it (right after -Quality Q, or after -WriteBack).</summary>
        public static List<string> WithSkipCapture(IList<string> args)
        {
            var a = new List<string>(args);
            if (a.Contains("-SkipCapture")) return a;
            int q = a.IndexOf("-Quality");
            int at = q >= 0 ? q + 2 : a.Count;
            if (at < a.Count && a[at] == "-WriteBack") at++;
            a.Insert(Math.Min(at, a.Count), "-SkipCapture");
            return a;
        }

        /// <summary>The read-only map query (probe points by lp_probes.py's rule, lighting environments, the BSP list).</summary>
        public static PlanStep MapQueryStep(ResolvedRuntime rt, string root, BakeOptions o)
        {
            var set = TagSet.For(root, o.ScenarioRel, o.Bsp);
            var s = new PlanStep
            {
                Id = StepIds.MapQuery, UiStep = StepId.Preflight, Kind = PlanStepKind.Process, Title = "map query (read-only): probe points, lighting environments, BSPs",
                FileName = rt.PyExe, Cwd = rt.Work, TimeoutMs = MapQueryTimeoutMs,
            };
            s.Args.AddRange(MapQuery.Args(Path.Combine(rt.InstDir, InstLayout.TagIoDir), set.ScenarioFile, o.Bsp, Path.Combine(set.TagDir, set.LtmpName)));
            s.Params.Add("when", "before planning: decides whether light probes are baked");
            return s;
        }

        public static BakePlan Build(PlanInput pi)
        {
            var o = pi.O;
            var rt = pi.Rt;
            var set = TagSet.For(rt.Root, o.ScenarioRel, o.Bsp);
            var p = new BakePlan
            {
                Options = o, AppVersion = pi.AppVersion, PayloadSource = pi.PayloadSource, Rt = rt, Env = pi.Env,
                Root = rt.Root, Work = rt.Work, InstDir = rt.InstDir, SlotBase = rt.SlotBase, RunDir = pi.RunDir, RunDirPredicted = pi.RunDirPredicted,
                Worker = pi.Worker, ProbeWorker = pi.ProbeWorker, WorkerNote = pi.WorkerNote, ProbeWorkerNote = pi.ProbeWorkerNote,
                ProbePoints = pi.ProbePoints, ProbePointsAssumed = pi.ProbePointsAssumed,
                ProbePath = NeedsProbes(o, pi.ProbePoints), Install = !o.StageOnly,
                ReuseLightmapCapture = pi.ReuseLightmap, ReuseProbeCapture = pi.ReuseProbe,
                LightmapReuseNote = pi.LightmapReuseNote, ProbeReuseNote = pi.ProbeReuseNote,
                LtmpName = set.LtmpName, TagDir = set.TagDir,
            };
            string engineRel = GpuBakeRel(o, pi.Manifest);
            p.Engine = InstLayout.Full(rt.InstDir, engineRel);
            string engineDir = Path.GetDirectoryName(p.Engine);
            if (o.Quality == Quality.Custom) p.CustomGuarded = engineRel == InstLayout.GpuBakeCustom;
            if (o.Quality == Quality.Custom && engineRel == InstLayout.GpuBake)
                p.Warnings.Add("UNGUARDED Custom (dev --dev-custom-unguarded): this payload has no engine_custom with the N3 palloc guard, so Custom runs engine_v373's fullgpu -- a uint32 photon-count wrap would NOT be caught; evidence from this run is marked guarded=false");
            p.Limits = pi.Limits;
            p.Precision = pi.Precision; p.EngineHasCompat = pi.EngineHasCompat;
            if (pi.Precision == PrecisionMode.Compat)
                p.Notes.Add("compatibility mode (DF64): this GPU has no FP64, so fullgpu runs its FP32-only double-single kernels (chosen by the engine itself; nothing is passed). Experimental: the lightmap matched full precision in testing; the bake may be slower");
            else if (pi.Precision == PrecisionMode.CompatForced)
                p.Notes.Add(BakeOptions.ForceCompatNote + "; the lightmap matched full precision in testing; the bake may be slower");
            if (o.IsDraft)
            {
                p.Notes.Add(BakeOptions.DraftNote);
                p.Notes.Add("Draft Super runs no bake program for the lightmap and never the 2004 tool: the tags-only chain makes the run folder, modern_pt.exe path-traces the lightmap on the GPU (DirectX ray tracing), "
                            + "build_vertdir and the direct tag writer (with seam stitching) write the stage; the install gates are the same as every other bake's. Super stays the exact tier.");
                if (p.ProbePath)
                    p.Notes.Add("this BSP has light probe points: the chain makes the full run folder and, after the lightmap, the bake program computes the light probes at Super quality (the only part of Draft Super it runs)");
            }
            else if (pi.Precision == PrecisionMode.Unknown && pi.EngineHasCompat)
                p.Notes.Add("precision is decided by the GPU when the bake starts: gpucheck reports it and fullgpu picks the kernels; a GPU without FP64 runs in Compatibility mode (DF64)");
            if (pi.Limits != null)
                foreach (var ln in pi.Limits.Notes)
                {
                    if (ln.StartsWith("WARNING ", StringComparison.Ordinal)) p.Warnings.Add(ln.Substring(8)); else p.Notes.Add(ln);
                }
            if (!string.IsNullOrEmpty(pi.ProbeWarning)) p.Warnings.Add(pi.ProbeWarning);
            if (!o.Fixes) p.Warnings.Add("the Plücker and Scenery fixes are OFF (dev flag): this is not the validated configuration");
            if (o.Responsive)
                p.Notes.Add("responsive on (\"" + BakeOptions.ResponsiveLabel + "\"): every gpu_bake gets -Responsive; the GPU work is split into short pieces so the desktop stays smooth, the lightmap is identical, the bake takes longer"
                            + (o.Ao || NeedsProbes(o, pi.ProbePoints) ? "; the AO trace and the light probe bake are run by driver scripts that cannot take the switch, so they get GPULM_RESPONSIVE=1 in their environment instead" : ""));
            if (!o.ExactVertexLighting && !o.IsDraft)
                p.Notes.Add(BakeOptions.ExactVertexLightingOffNote + ": the tag writer does not re-run the tool's per-vertex visibility gate, so vertex-lit records are less exact");
            if (o.SceneryPermutationFix)
            {
                p.Notes.Add(BakeOptions.SceneryPermutationFixNote + " (\"" + BakeOptions.SceneryPermutationFixLabel + "\"): every gpu_bake gets -" + BakeOptions.SceneryPermutationFixSwitch
                            + "; the capture records the shape the tool picked for each scenery placement, so a capture is only reusable by a bake with the same setting");
                if (o.Mode == BakeMode.Probes)
                    p.Warnings.Add(BakeOptions.SceneryPermutationFixLabel + " has no effect in Lightprobes mode: no lightmap is baked, so no gpu_bake gets the switch");
                else if (o.Ao || NeedsProbes(o, pi.ProbePoints))
                    p.Warnings.Add(BakeOptions.SceneryPermutationFixLabel + " is not passed to the " + (o.Ao ? "AO trace" : "") + (o.Ao && NeedsProbes(o, pi.ProbePoints) ? " or the " : "")
                                   + (NeedsProbes(o, pi.ProbePoints) ? "light probe bake" : "") + " (driver scripts that run their own engine copy and cannot take the switch): "
                                   + "that part still sees every shape of a multi permutation scenery tag, and the combination is untested");
            }
            if (o.FillWideHoles)
            {
                if (o.Mode == BakeMode.Probes || o.Mode == BakeMode.AoOnly || o.Mode == BakeMode.SeamStitch)
                    p.Warnings.Add(BakeOptions.FillWideHolesLabel + " has no effect in this mode: no lightmap is baked");
                else
                    p.Notes.Add(BakeOptions.FillWideHolesNote + " (\"" + BakeOptions.FillWideHolesLabel + "\"): every gpu_bake gets -" + BakeOptions.FillWideHolesParam + " "
                                + BakeOptions.FillWideHolesPasses.ToString(CultureInfo.InvariantCulture) + "; after the tool's two fill passes the holes still open are filled inward with the average of their filled neighbours");
            }
            if (o.StitchSeams && o.Mode != BakeMode.SeamStitch)
            {
                if (o.Mode == BakeMode.Probes || o.Mode == BakeMode.AoOnly)
                    p.Warnings.Add(BakeOptions.StitchSeamsLabel + " has no effect in this mode: no lightmap is written (the mode \"Seam stitch only\" stitches the lightmap that is installed)");
                else
                    p.Notes.Add(BakeOptions.StitchSeamsNote + " (\"" + BakeOptions.StitchSeamsLabel + "\"): every gpu_bake gets -" + BakeOptions.StitchSeamsSwitch
                                + (o.Ao ? "; the AO layer's stage (gpu_ao stage) gets --stitch-seams" : "") + "; a tool write-back fallback is not stitched");
            }
            if (o.LowSeamCharts)
            {
                if (!o.LowSeamApplies)
                    p.Warnings.Add(BakeOptions.LowSeamLabel + " has no effect in this mode: no lightmap is baked");
                else
                    p.Notes.Add(BakeOptions.LowSeamNote + " (\"" + BakeOptions.LowSeamLabel + "\"): "
                                + (pi.ReuseLightmap ? "the reused capture was made with it" : "the chain gets " + TagChain.LowSeamArg)
                                + "; if the bake from the tags or the direct tag writer cannot run, the bake stops (no capture path, no tool write-back)");
            }
            string runDir = pi.RunDir;
            string work = rt.Work;
            string py = rt.PyExe;

            if (NeedsMapQuery(o)) p.Add(MapQueryStep(rt, rt.Root, o));
            if (pi.ProbePointsAssumed && NeedsMapQuery(o)) p.Notes.Add("the probe-point count is ASSUMED for this dry run; the real run decides it from step " + p.Find(StepIds.MapQuery).Index);

            if (o.Mode == BakeMode.AoOnly) AddAoPrecheck(p, pi);
            if (o.Mode == BakeMode.SeamStitch) AddStitchPrecheck(p, pi, set, engineDir);
            if (p.Install)
            {
                var b = p.Add(new PlanStep { Id = StepIds.Backup, UiStep = StepId.Backup, Kind = PlanStepKind.Shell, Title = "back up the live lightmap set to _TAGBAK_ui (md5-verified)" });
                b.Params.Add("kind", o.Mode == BakeMode.Probes ? "LtmpOnly" : "LightmapSet").Add("tagDir", set.TagDir).Add("prefix", set.Prefix)
                        .Add("into", TagBackup.UiRoot(work) + "\\" + set.Leaf + "_" + o.Bsp + "_<yyyyMMdd_HHmmss>");
            }

            string rest = null;              // where the installed / final stage comes from
            if (o.IsDraft)
            {
                rest = AddDraft(p, pi, set, engineDir);
                p.FinalStage = rest;
                if (p.Install)
                {
                    int dn = pi.Worker.Value;
                    p.InstallStage = rest;
                    p.Marker = StartupRecovery.InstallMarkerPath(work, dn);
                    p.InstallBackupDir = Path.Combine(runDir, RunFolder.BackupDirName);
                    p.LmwInstallPy = Path.Combine(engineDir, "v043-tagwriter", "lmw_install.py");
                }
            }
            else if (o.Mode == BakeMode.AoOnly)
            {
                rest = AddAoOnly(p, pi, set, engineDir);
                p.FinalStage = rest;
                if (p.Install)
                {
                    p.InstallStage = rest;
                    p.Marker = StartupRecovery.InstallMarkerPath(work, pi.Worker.Value);
                    p.InstallBackupDir = Path.Combine(runDir, RunFolder.BackupDirName);
                    p.LmwInstallPy = rt.LmwInstallPy;
                }
            }
            else if (o.Mode == BakeMode.SeamStitch)
            {
                rest = AddSeamStitch(p, pi, set, engineDir);
                p.FinalStage = rest;
                if (p.Install)
                {
                    p.InstallStage = rest;
                    p.Marker = StartupRecovery.InstallMarkerPath(work, pi.Worker.Value);
                    p.InstallBackupDir = Path.Combine(runDir, RunFolder.BackupDirName);
                    p.LmwInstallPy = rt.LmwInstallPy;
                }
            }
            else if (o.Mode != BakeMode.Probes)
            {
                int n = pi.Worker ?? throw new InvalidOperationException("no lightmap worker");
                string outN = FarmDir(rt.Farms, n);
                p.Out = outN;
                // U3: gpu_bake always bakes stage-only. With install and no AO / probe layer the SHELL installs the direct writer's
                // stage (the [4b] command, with Retry); gpu_bake -WriteBack (the production argv) runs only as the tool write-back
                // fallback. Before U3 that plan ran gpu_bake -WriteBack, whose [4b] lmw_install failed the whole run on a held file.
                bool shellInstallsLightmap = p.Install && !o.Ao && !p.ProbePath;
                var args = GpuBakeArgs(o, n, false, pi.ReuseLightmap, pi.Limits);
                // 1.4.0 single capture: the probe pass of this run reuses this bake's photon cast and lattice (only this step's argv gets the switch:
                // the tool write-back fallback argv ends the run before any probe pass)
                bool single = pi.SingleCapture && p.ProbePath;
                p.SingleCapture = single;
                if (single) args.Add("-" + BakeOptions.SingleCaptureSwitches[0]);
                var spec = BakeInvocation.GpuBake(WithScript(rt, p.Engine), pi.Env, args);   // refuses -?, -Cleanup, a worker outside 200-299 / 149
                var g = p.Add(new PlanStep
                {
                    Id = StepIds.GpuBake, UiStep = pi.ReuseLightmap ? StepId.Derive : StepId.Capture, Kind = PlanStepKind.Process,
                    Title = "h2lm-bake farm_w" + n.ToString("D2", CultureInfo.InvariantCulture) + (shellInstallsLightmap ? " (stage only; the shell installs its stage)" : " (stage only)")
                            + (single ? (pi.ReuseLightmap ? "; the capture is probe-ready" : "; the capture is made probe-ready (" + BakeOptions.SkyHiEnvVar + ")") + ", the lattice is kept for the probe pass" : ""),
                    FileName = spec.FileName, Cwd = spec.Cwd, CaptureWorker = n, CaptureOut = outN, FreshCapture = !pi.ReuseLightmap,
                    SkyHi = single,
                });
                g.Args.AddRange(spec.Args);
                if (!pi.ReuseLightmap && pi.TagChain != null)
                {
                    // r31: the captureless route. The argv above stays the capture path's (the fallback); the session runs the chain first and
                    // then this argv with -SkipCapture on the chain's run folder
                    p.Captureless = pi.TagChain;
                    if (pi.TagChain.Use)
                    {
                        g.Title += "; captureless: the tags-only chain makes the capture's files, then -SkipCapture" + (pi.TagChain.Overlap ? " (the bake starts at chain step 20)" : "");
                        g.Params.Add("captureless", pi.TagChain.ToJson())
                                .Add("capturelessArgs", WithSkipCapture(g.Args).Cast<object>().ToList())
                                .Add("ifChainFails", "one line says why, then this step's own argv (the capture path, as 1.5.1) runs on a cleared worker folder");
                        p.Notes.Add("bake from the tags: the capture's files are made from the tags (no 2004 tool capture, no tool skeleton run); the lightmap is the same");
                    }
                    else p.Notes.Add("capture path: " + pi.TagChain.Why);
                }
                if (single)
                {
                    // the capture tool's own switch: one more sky cube (mip 0) beside the gather's; nothing the lightmap reads changes
                    if (!pi.ReuseLightmap) g.EnvExtra[BakeOptions.SkyHiEnvVar] = "1";
                    p.Notes.Add(BakeOptions.SingleCaptureNote);
                }
                if (shellInstallsLightmap)
                    g.Params.Add("shellInstalls", true)
                            .Add("ifDirectWriterCannotRun", "gpu_bake refuses a stage-only bake up front when the direct writer cannot run at all; the production "
                                 + "-WriteBack argv switches to the tool write-back there, so the shell then runs it: " + string.Join(" ", GpuBakeArgs(o, n, true, pi.ReuseLightmap, pi.Limits)));
                rest = Path.Combine(outN, "tagw_stage");

                if (!p.Install && !o.Ao && !p.ProbePath)
                {
                    // R1 fix (false DONE): without -WriteBack gpu_bake has no fallback and exits 0 even when [4a] failed, so the
                    // stage-only result is checked here (AO / probe plans check it in stage-ready)
                    var c = p.Add(new PlanStep { Id = StepIds.StageCheck, UiStep = StepId.TagWriter, Kind = PlanStepKind.Shell, Title = "require the direct writer's stage (a 'written' tagw_report.json made by this run)" });
                    c.Params.Add("report", Path.Combine(outN, "tagw_stage", "tagw_report.json"))
                            .Add("else", "the direct tag writer did not produce a stage: the run FAILS (nothing was written to the tags)");
                }
                if (shellInstallsLightmap)
                {
                    // U3: the stage gpu_bake's [4b] would have installed -> the shell's install (Retry); none -> the production fallback
                    var f = p.Add(new PlanStep
                    {
                        Id = StepIds.StageOrToolFallback, UiStep = StepId.TagWriter, Kind = PlanStepKind.Shell,
                        Title = "require the direct writer's stage (a 'written' tagw_report.json made by this run) -> the shell installs it; none -> the production tool write-back fallback",
                    });
                    f.Params.Add("report", Path.Combine(outN, "tagw_stage", "tagw_report.json"))
                            .Add("else", "the direct tag writer made no stage: gpu_bake -WriteBack (the production argv) with -SkipCapture on this capture runs [4a] again and "
                                 + "then the tool write-back [4], as production falls back; it installs itself (no Retry there) and the run ends after its Verify")
                            .Add("fallbackArgs", GpuBakeArgs(o, n, true, true, pi.Limits).Cast<object>().ToList());
                }
                if (o.Ao || p.ProbePath)
                {
                    var r = p.Add(new PlanStep { Id = StepIds.StageReady, UiStep = StepId.TagWriter, Kind = PlanStepKind.Shell, Title = "require the direct writer's stage (OUT\\skeleton + a 'written' tagw_report.json)" });
                    r.Params.Add("skeleton", Path.Combine(outN, "skeleton")).Add("report", Path.Combine(outN, "tagw_stage", "tagw_report.json"))
                            .Add("else", "the map fell back to the tool writer: " + (o.Ao ? "AO" : "light probes") + " need(s) the direct writer -- offer to install without " + (o.Ao ? "AO" : "probes")
                                 + " (production argv, -SkipCapture -WriteBack)");
                }
                if (o.Ao)
                {
                    string drv = InstLayout.Full(rt.InstDir, InstLayout.AoDriver);
                    string aoEng = InstLayout.Full(rt.InstDir, InstLayout.AoEngineDir);
                    var common = new List<string> { "--farm", outN, "--worker", n.ToString(CultureInfo.InvariantCulture), "--scenario", o.ScenarioRel, "--bsp", o.Bsp, "--engine", aoEng };
                    var tr = p.Add(new PlanStep { Id = StepIds.AoTrace, UiStep = StepId.AO, Kind = PlanStepKind.Process, Title = "gpu_ao trace (dev_AO gpu_bake -AOOnly on the capture, quality " + o.AoTraceQuality + ")", FileName = py, Cwd = work });
                    tr.Args.Add(drv); tr.Args.Add("trace"); tr.Args.AddRange(common); tr.Args.Add("--quality"); tr.Args.Add(o.AoTraceQuality);
                    if (o.Fixes) { tr.Args.Add("--plucker-fix"); tr.Args.Add("--scenery-fix"); }
                    if (o.Responsive) tr.EnvExtra["GPULM_RESPONSIVE"] = "1";    // X2: the gpu_ao driver runs gpu_bake -AOOnly itself and has no -Responsive argument
                    var ap = p.Add(new PlanStep { Id = StepIds.AoApply, UiStep = StepId.AO, Kind = PlanStepKind.Process, Title = "gpu_ao apply (strength " + Num(o.AoStrength) + ", exponent " + Num(o.AoExponent) + ")", FileName = py, Cwd = work });
                    ap.Args.Add(drv); ap.Args.Add("apply"); ap.Args.AddRange(common);
                    ap.Args.AddRange(new[] { "--tag", o.AoTag, "--strength", Num(o.AoStrength), "--exponent", Num(o.AoExponent), "--overwrite" });
                    var st = p.Add(new PlanStep { Id = StepIds.AoStage, UiStep = StepId.AO, Kind = PlanStepKind.Process, Title = "gpu_ao stage (lm_tagwriter + lmw_validate -> OUT\\ao\\" + o.AoTag + "\\tagw_stage)", FileName = py, Cwd = work });
                    st.Args.Add(drv); st.Args.Add("stage"); st.Args.AddRange(common); st.Args.AddRange(new[] { "--tag", o.AoTag, "--overwrite" });
                    if (o.ExactVertexLighting) st.Args.Add("--exact-vertex-lighting");        // W2 (0.6.3): the AO layer final stage is written by gpu_ao stage (P6b), not by gpu_bake
                    if (o.StitchSeams) st.Args.Add("--stitch-seams");                         // 1.5: likewise the seam stitch (P6f)
                    rest = Path.Combine(outN, "ao", o.AoTag, "tagw_stage");
                    p.Notes.Add("ambient occlusion is an artistic layer, not CPU-faithful");
                }
                if (p.ProbePath)
                {
                    string fin = Path.Combine(runDir, "final_stage");
                    var cp = p.Add(new PlanStep { Id = StepIds.CopyFinalStage, UiStep = StepId.ProbeCapture, Kind = PlanStepKind.Shell, Title = "copy the final stage to RUN\\final_stage (the files tagw_report.json lists, md5-verified)" });
                    cp.Params.Add("from", rest).Add("to", fin);
                    AddProbesIntoStage(p, pi, set, fin, engineDir);
                    rest = fin;
                }
                if (!p.ProbePath)
                {
                    // 0.6.8 bounded temp: the final stage leaves the farm (which may be deleted at any moment) for KEEP RUN\final_stage before
                    // anything reads it again: the install's source, the stage-only result and a .map bake's injection source are that copy
                    string fin = Path.Combine(runDir, "final_stage");
                    var cp = p.Add(new PlanStep { Id = StepIds.CopyFinalStage, UiStep = StepId.TagWriter, Kind = PlanStepKind.Shell, Title = "copy the final stage to RUN\\final_stage (the files tagw_report.json lists, md5-verified; the farm is temporary)" });
                    cp.Params.Add("from", rest).Add("to", fin);
                    rest = fin;
                }
                p.FinalStage = rest;
                if (p.Install)
                {
                    p.InstallStage = rest;
                    p.Marker = StartupRecovery.InstallMarkerPath(work, n);
                    // 0.6.8: the backup goes to the run's own RUN\tagbak (KEEP) in every mode; Lightmap Only / Standard without a layer keep the
                    // baking engine's own lmw_install.py (the one gpu_bake's [4b] runs), the layers use the payload's
                    p.InstallBackupDir = Path.Combine(runDir, RunFolder.BackupDirName);
                    p.LmwInstallPy = shellInstallsLightmap ? Path.Combine(engineDir, "v043-tagwriter", "lmw_install.py") : rt.LmwInstallPy;
                }
            }
            else
            {
                string live = Path.Combine(runDir, "live_ltmp", set.LtmpName);
                var cl = p.Add(new PlanStep { Id = StepIds.CopyLiveLtmp, UiStep = StepId.Backup, Kind = PlanStepKind.Shell, Title = "copy the live lightmap tag to RUN\\live_ltmp (md5-verified)" });
                cl.Params.Add("from", Path.Combine(set.TagDir, set.LtmpName)).Add("to", live);
                AddProbeBake(p, pi, set, live, engineDir);
                string pr = Path.Combine(runDir, "probes");
                string ps = Path.Combine(runDir, "probe_stage");
                var sg = p.Add(new PlanStep { Id = StepIds.ShSingle, UiStep = StepId.Probes, Kind = PlanStepKind.Process, Title = "sh_stage single (a one-ltmp stage; only the SH fields may differ)", FileName = py, Cwd = work, TimeoutMs = ShStageTimeoutMs });
                sg.Args.AddRange(new[] { InstLayout.Full(rt.InstDir, InstLayout.ShStage), "single", "--stage", ps, "--src", live, "--sh", Path.Combine(pr, set.LtmpName),
                                         "--probes", Path.Combine(pr, "probes.bin"), "--h2-root", rt.Root, "--name", set.LtmpName });
                // check-set reads a whole set: the one-ltmp stage + COPIES of the live bitmaps it will be installed beside
                string chk = Path.Combine(runDir, "probe_stage_check");
                var asm = p.Add(new PlanStep { Id = StepIds.AssembleCheckSet, UiStep = StepId.Probes, Kind = PlanStepKind.Shell, Title = "the set lmw_validate checks: the probe stage's ltmp + copies of the live bitmaps (md5-verified)" });
                asm.Params.Add("ltmp", Path.Combine(ps, set.LtmpName)).Add("truecolor", Path.Combine(set.TagDir, set.Prefix + "_truecolor_bitmaps.bitmap"))
                          .Add("p8", Path.Combine(set.TagDir, set.Prefix + "_bitmaps.bitmap")).Add("to", chk);
                AddValidate(p, rt, set, o, chk, Path.Combine(runDir, "probe_stage_validate.json"), "the probe stage (with the live bitmaps)");
                p.FinalStage = ps;
                if (p.Install)
                {
                    var ck = p.Add(new PlanStep { Id = StepIds.CheckLiveLtmp, UiStep = StepId.Install, Kind = PlanStepKind.Shell, Title = "the live lightmap tag is still the one the probes were written into" });
                    ck.Params.Add("live", Path.Combine(set.TagDir, set.LtmpName)).Add("report", Path.Combine(ps, "tagw_report.json")).Add("copy", live);
                    p.InstallStage = ps;
                    p.Marker = StartupRecovery.InstallMarkerPath(work, pi.ProbeWorker.Value);
                    p.InstallBackupDir = Path.Combine(runDir, RunFolder.BackupDirName);
                    p.LmwInstallPy = rt.LmwInstallPy;
                }
            }

            if (p.InstallStage != null)
            {
                var ins = p.Add(new PlanStep { Id = StepIds.Install, UiStep = StepId.Install, Kind = PlanStepKind.Shell, Title = "lmw_install.py install (TAG WRITE: a cancel waits for it)", TagWrite = true });
                ins.FileName = py;
                ins.Cwd = work;
                ins.Args.AddRange(TagInstaller.InstallArgs(new InstallRequest
                {
                    LmwInstallPy = p.LmwInstallPy ?? rt.LmwInstallPy, Stage = p.InstallStage, TargetDir = set.TagDir, BackupDir = p.InstallBackupDir,
                    AutoBackupRoot = null, Marker = p.Marker,          // 0.6.8: _TAGBAK_auto retired in the shell's install (the run's tagbak + _TAGBAK_ui are the backups)
                }));
                ins.Params.Add("stage", p.InstallStage).Add("targetDir", set.TagDir).Add("backupDir", p.InstallBackupDir).Add("marker", p.Marker)
                          .Add("onExit2", "nothing changed, the stage is kept: Retry after closing Sapien / Guerilla").Add("onExit1", "offer lmw_install restore from the backup dir");
                if (o.Mode != BakeMode.Probes && !o.Ao && !p.ProbePath && !o.IsDraft)
                    ins.Params.Add("same", "gpu_bake's [4b] lmw_install.py (its own $TW copy) on the KEEP copy of its stage, backup RUN\\tagbak, marker in KEEP; with Retry");
            }
            if (p.Install)
            {
                var v = p.Add(new PlanStep { Id = StepIds.Verify, UiStep = StepId.Verify, Kind = PlanStepKind.Shell, Title = "verify: install marker gone, the installed files equal the stage, radiance bitmaps unchanged" });
                v.Params.Add("marker", p.Marker).Add("tagDir", set.TagDir);
            }
            else p.Notes.Add("stage only: nothing is written to the tags; the final stage is " + p.FinalStage);
            // Compatibility mode (DF64): --force-compat gives every step that runs the GPU engine GPULM_COMPAT=1 (BakeSession refused it up front on an
            // engine that does not validate the variable, so it is only ever reached for an engine that does). Without it nothing is added: the engine
            // picks the kernel set by the GPU itself.
            if (o.ForceCompat)
            {
                foreach (var s in p.Steps) ApplyCompatEnv(o, s);
                var fb = p.Find(StepIds.StageOrToolFallback);
                if (fb != null) fb.Params.Add("fallbackEnv", GpuCheck.CompatEnvVar + "=1");
            }
            ApplyRebakeHint(o, p, pi.ReuseLightmap);        // 0.6.8 Advanced "Re-bake speedup" (off: nothing added)
            ApplyDirectSamples(o, p);                        // 0.6.12 Advanced "Extra direct light samples" + the Custom box (off / x1: nothing added)
            ApplyWriteP8(o, p);                              // 1.7.2 Advanced "Also Write P8 Pallets?" (off: nothing added)
            return p;
        }

        /// <summary>1.7.2 "Also Write P8 Pallets?" (--write-p8, default off): H2LM_WRITE_P8=1 on EVERY Process step of the plan (whatever its kind: the
        /// lightmap bake, the AO stage, AO only, Seam stitch only, the Draft writer, the light probes). The tag writer reads the variable wherever it runs
        /// (gpu_bake, gpu_ao and the other driver scripts start it as a child and pass their environment on), so the step that writes the lightmap is
        /// covered without naming it; the variable means nothing to the other steps. Off: nothing is set (the environment is exactly as before).</summary>
        public static void ApplyWriteP8(BakeOptions o, BakePlan p)
        {
            if (!o.WriteP8) return;
            int n = 0;
            foreach (var s in p.Steps) if (ApplyWriteP8(o, s)) n++;
            var fb = p.Find(StepIds.StageOrToolFallback);
            if (fb != null) fb.Params.Add("fallbackWriteP8Env", BakeOptions.WriteP8EnvVar + "=1");     // the session's tool write-back fallback step gets it too
            if (n > 0) p.Notes.Add(BakeOptions.WriteP8Note + ": every engine process gets " + BakeOptions.WriteP8EnvVar + "=1");
        }

        /// <summary>The same for one step (the session's own steps, e.g. the tool write-back fallback): H2LM_WRITE_P8=1 on a Process step when the option
        /// is on. True when the variable was set.</summary>
        public static bool ApplyWriteP8(BakeOptions o, PlanStep s)
        {
            if (o == null || !o.WriteP8 || s == null || s.Kind != PlanStepKind.Process) return false;
            s.EnvExtra[BakeOptions.WriteP8EnvVar] = "1";
            return true;
        }

        /// <summary>0.6.12 "Extra direct light samples" (the Advanced opt-in + Custom's "Direct light samples ×" box / --direct-samples N): GPULM_DIRECT_SAMPLE_MUL=N on
        /// the gpu_bake steps of a CUSTOM-quality bake. The engine then runs each sun / sky-light pass and the surface-light class N times with different seeds and
        /// averages them. Off, N = 1, or another quality: nothing is set (the argv and the environment are exactly as before). A tick without Custom quality is
        /// reported as a warning, never silently dropped.</summary>
        public static void ApplyDirectSamples(BakeOptions o, BakePlan p)
        {
            if (!o.DirectSamplesOptIn) return;
            if (o.Quality != Quality.Custom) { p.Warnings.Add(BakeOptions.DirectSamplesLabel + " has no effect: it applies to Custom quality only"); return; }
            int k = o.DirectSamplesEffective;
            if (k <= 1) return;
            int n = 0;
            foreach (var s in p.Steps)
                if (s.Kind == PlanStepKind.Process && s.Id == StepIds.GpuBake) { s.EnvExtra[BakeOptions.DirectSamplesEnvVar] = k.ToString(System.Globalization.CultureInfo.InvariantCulture); n++; }
            if (n > 0) p.Notes.Add(o.DirectSamplesNote);
        }

        /// <summary>0.6.8 "Re-bake speedup" (--rebake-hint, default off): GPULM_SKY_HINT=1 on the gpu_bake steps of a bake that reuses its lightmap
        /// capture (the farm's skychain_hint.txt is the previous bake's chain of THIS capture; the engine refuses a hint with another S_cast).
        /// Off, or a fresh capture: nothing is set (the argv and environment are exactly as before).</summary>
        public static void ApplyRebakeHint(BakeOptions o, BakePlan p, bool reuseLightmap)
        {
            if (!o.RebakeHint) return;
            if (!reuseLightmap) { p.Warnings.Add(BakeOptions.RebakeHintLabel + " has no effect: this bake makes a new capture (it only speeds up 'Reuse existing capture')"); return; }
            int n = 0;
            foreach (var s in p.Steps)
                if (s.Kind == PlanStepKind.Process && s.Id == StepIds.GpuBake) { s.EnvExtra[BakeOptions.RebakeHintEnvVar] = "1"; n++; }
            if (n > 0) p.Notes.Add(BakeOptions.RebakeHintNote);
        }

        /// <summary>--force-compat: GPULM_COMPAT=1 on a step that runs the GPU engine (gpu_bake, its tool write-back fallback, the AO trace and the light
        /// probe driver, which run gpu_bake / fullgpu themselves). Other steps (tag writer, installs, sh_stage) never get it.</summary>
        public static void ApplyCompatEnv(BakeOptions o, PlanStep s)
        {
            if (!o.ForceCompat || s == null || s.Kind != PlanStepKind.Process) return;
            if (s.Id == StepIds.GpuBake || s.Id == StepIds.GpuBakeFallback || s.Id == StepIds.AoTrace || s.Id == StepIds.ProbeBake)
                s.EnvExtra[GpuCheck.CompatEnvVar] = "1";
        }

        /// <summary>AO only, first step: the gates that need no capture (ao_existing.py precheck). A refusal here costs no backup and no GPU time.</summary>
        private static void AddAoPrecheck(BakePlan p, PlanInput pi)
        {
            var o = pi.O;
            var rt = pi.Rt;
            string drv = InstLayout.Full(rt.InstDir, InstLayout.AoDriver);
            var s = p.Add(new PlanStep
            {
                Id = StepIds.AoPrecheck, UiStep = StepId.Preflight, Kind = PlanStepKind.Process, FileName = rt.PyExe, Cwd = rt.Work,
                Title = "ao_existing precheck (read-only): the installed lightmap exists, has no AO yet, and belongs to this BSP",
            });
            s.Args.Add(InstLayout.Full(rt.InstDir, InstLayout.AoExisting)); s.Args.Add("precheck");
            s.Args.AddRange(new[] { "--scenario", o.ScenarioRel, "--bsp", o.Bsp, "--engine", InstLayout.Full(rt.InstDir, InstLayout.AoEngineDir), "--ao-dir", Path.GetDirectoryName(drv),
                                    "--h2-root", rt.Root, "--tool", Path.Combine(rt.Root, "tool_fast.exe"), "--records", AoRecords.PathFor(rt.Work) });
            if (o.AoForce) s.Args.Add("--force");
        }

        /// <summary>The AO-only steps (0.6.8 xc8). Returns the stage folder the shell copies and installs. The capture (geometry only) is new unless the plan reuses one; the
        /// AO trace is the full bake's own; ao_existing.py then adds the occlusion to the lightmap that is installed now. The install record check is ao_existing's too
        /// (it gets the record file and --force); the session checks it up front as well, so a refusal costs no GPU time.</summary>
        private static string AddAoOnly(BakePlan p, PlanInput pi, TagSet set, string engineDir)
        {
            var o = pi.O;
            var rt = pi.Rt;
            int n = pi.Worker ?? throw new InvalidOperationException("no lightmap worker");
            string outN = FarmDir(rt.Farms, n);
            p.Out = outN;
            if (!pi.ReuseLightmap)
            {
                var args = GpuBakeArgs(o, n, false, false, pi.Limits);
                args.Remove("-ExactVertexLighting");               // no tag writer runs in AO only
                args.Remove("-" + BakeOptions.StitchSeamsSwitch);   // 1.5: likewise
                args.Add("-CaptureOnly");
                var spec = BakeInvocation.GpuBake(WithScript(rt, p.Engine), pi.Env, args);
                var g = p.Add(new PlanStep
                {
                    Id = StepIds.GpuBake, UiStep = StepId.Capture, Kind = PlanStepKind.Process,
                    Title = "h2lm-bake farm_w" + n.ToString("D2", CultureInfo.InvariantCulture) + " (capture only: AO only needs the geometry; no lighting is baked)",
                    FileName = spec.FileName, Cwd = spec.Cwd, CaptureWorker = n, CaptureOut = outN, FreshCapture = true,
                });
                g.Args.AddRange(spec.Args);
            }
            string drv = InstLayout.Full(rt.InstDir, InstLayout.AoDriver);
            string aoEng = InstLayout.Full(rt.InstDir, InstLayout.AoEngineDir);
            string py = rt.PyExe, work = rt.Work;
            var common = new List<string> { "--farm", outN, "--worker", n.ToString(CultureInfo.InvariantCulture), "--scenario", o.ScenarioRel, "--bsp", o.Bsp, "--engine", aoEng };
            var tr = p.Add(new PlanStep { Id = StepIds.AoTrace, UiStep = StepId.AO, Kind = PlanStepKind.Process, Title = "gpu_ao trace (dev_AO gpu_bake -AOOnly on the capture, quality " + o.AoTraceQuality + ")", FileName = py, Cwd = work });
            tr.Args.Add(drv); tr.Args.Add("trace"); tr.Args.AddRange(common); tr.Args.Add("--quality"); tr.Args.Add(o.AoTraceQuality);
            if (o.Fixes) { tr.Args.Add("--plucker-fix"); tr.Args.Add("--scenery-fix"); }
            if (o.Responsive) tr.EnvExtra["GPULM_RESPONSIVE"] = "1";
            string ax = InstLayout.Full(rt.InstDir, InstLayout.AoExisting);
            var ex = p.Add(new PlanStep
            {
                Id = StepIds.AoExisting, UiStep = StepId.AO, Kind = PlanStepKind.Process, FileName = py, Cwd = work,
                Title = "ao_existing stage (strength " + Num(o.AoStrength) + ", exponent " + Num(o.AoExponent) + "): add the AO to the installed lightmap -> OUT\\aoonly\\" + o.AoTag + "\\stage (nothing installed)",
            });
            ex.Args.Add(ax); ex.Args.Add("stage");
            ex.Args.AddRange(new[] { "--farm", outN, "--scenario", o.ScenarioRel, "--bsp", o.Bsp, "--engine", aoEng, "--ao-dir", Path.GetDirectoryName(drv), "--h2-root", rt.Root,
                                     "--tool", Path.Combine(rt.Root, "tool_fast.exe"), "--strength", Num(o.AoStrength), "--exponent", Num(o.AoExponent), "--tag", o.AoTag, "--overwrite",
                                     "--records", AoRecords.PathFor(rt.Work) });
            if (o.AoForce) ex.Args.Add("--force");
            p.Notes.Add("AO only: no lighting is baked -- the lightmap installed now (ours, the stock tool's or Bungie's) keeps its light; ambient occlusion is an artistic layer, not CPU-faithful, and it is added once (an install record stops a second AO on the same lightmap)");
            p.Notes.Add("AO only changes the lightmap bitmaps (truecolor + P8) and the vertex-lit instance records; the geometry, UVs and per-vertex directions of the installed lightmap are kept");
            var cp = p.Add(new PlanStep { Id = StepIds.CopyFinalStage, UiStep = StepId.TagWriter, Kind = PlanStepKind.Shell, Title = "copy the final stage to RUN\\final_stage (the files tagw_report.json lists, md5-verified; the farm is temporary)" });
            string fin = Path.Combine(p.RunDir, "final_stage");
            cp.Params.Add("from", Path.Combine(outN, "aoonly", o.AoTag, "stage")).Add("to", fin);
            return fin;
        }

        /// <summary>1.5 Seam stitch only: the arguments seam_stitch.py precheck / stage share (the installed set, its BSP, the engine folder whose
        /// v043-tagwriter holds lmw_stitch.py and lmw_validate.py, and the tool for the field-definition pin).</summary>
        private static List<string> StitchArgs(PlanInput pi, TagSet set, string engineDir)
        {
            return new List<string> { "--tag-dir", set.TagDir, "--prefix", set.Prefix, "--bsp-file", pi.O.BspTagFile(set.TagDir), "--engine", engineDir,
                                      "--tool", Path.Combine(pi.Rt.Root, "tool_fast.exe") };
        }

        /// <summary>1.5 Seam stitch only, first step: seam_stitch.py precheck (read-only: the installed lightmap exists, parses and belongs to this BSP).
        /// A refusal here costs no backup.</summary>
        private static void AddStitchPrecheck(BakePlan p, PlanInput pi, TagSet set, string engineDir)
        {
            var s = p.Add(new PlanStep
            {
                Id = StepIds.StitchPrecheck, UiStep = StepId.Preflight, Kind = PlanStepKind.Process, FileName = pi.Rt.PyExe, Cwd = pi.Rt.Work,
                Title = "seam_stitch precheck (read-only): the installed lightmap exists and belongs to this BSP",
            });
            s.Args.Add(InstLayout.Full(pi.Rt.InstDir, InstLayout.SeamStitch)); s.Args.Add("precheck");
            s.Args.AddRange(StitchArgs(pi, set, engineDir));
        }

        /// <summary>1.5 Seam stitch only (EXPERIMENTAL): no capture, no GPU. seam_stitch.py stage stitches the seams of the lightmap that is installed
        /// now (only the RGB of texels next to seams changes, in both bitmaps; the lightmap tag is copied as it is) and validates the stage
        /// (lmw_validate --check-set); the stage then leaves the farm for RUN\final_stage and is installed like any other (backup first).</summary>
        private static string AddSeamStitch(BakePlan p, PlanInput pi, TagSet set, string engineDir)
        {
            var rt = pi.Rt;
            int n = pi.Worker ?? throw new InvalidOperationException("no lightmap worker");
            string outN = FarmDir(rt.Farms, n);
            p.Out = outN;
            string so = Path.Combine(outN, "seamstitch");
            var s = p.Add(new PlanStep
            {
                Id = StepIds.SeamStitch, UiStep = StepId.TagWriter, Kind = PlanStepKind.Process, FileName = rt.PyExe, Cwd = rt.Work,
                Title = "seam_stitch stage: stitch the seams of the installed lightmap -> OUT\\seamstitch\\stage (nothing installed)",
            });
            s.Args.Add(InstLayout.Full(rt.InstDir, InstLayout.SeamStitch)); s.Args.Add("stage");
            s.Args.AddRange(StitchArgs(pi, set, engineDir));
            s.Args.AddRange(new[] { "--out", so, "--overwrite" });
            p.Notes.Add("Seam stitch only (EXPERIMENTAL): no lighting is baked -- the lightmap installed now (ours, the stock tool's or Bungie's) keeps its light; the texels "
                        + "next to its seams are changed so both sides of every seam on a flat or gently curved surface agree. Not the original tool's output.");
            p.Notes.Add("Seam stitch only changes the two lightmap bitmaps (truecolor + P8) and nothing else; the lightmap tag, its UVs and palettes are kept");
            var cp = p.Add(new PlanStep { Id = StepIds.CopyFinalStage, UiStep = StepId.TagWriter, Kind = PlanStepKind.Shell, Title = "copy the final stage to RUN\\final_stage (the files tagw_report.json lists, md5-verified; the farm is temporary)" });
            string fin = Path.Combine(p.RunDir, "final_stage");
            cp.Params.Add("from", Path.Combine(so, "stage")).Add("to", fin);
            return fin;
        }

        public const int DraftStepTimeoutMs = 30 * 60 * 1000;

        /// <summary>1.7.0 Draft Super: no bake program. After the optional backup: the tags-only chain with --modern (run folder in the worker folder), modern_pt.exe --run
        /// (the DirectX ray tracing path tracer fills the result files), build_vertdir.py --stamp (per-vertex directions), lm_tagwriter.py --stitch-seams (the stage in
        /// OUT\tagw_stage; --tool is only md5-pinned, never run), then the same install gates as every bake: lmw_validate --check-set, the stage check, the verified copy to
        /// RUN\final_stage (the install's and the stage-only result's source). Returns RUN\final_stage.</summary>
        private static string AddDraft(BakePlan p, PlanInput pi, TagSet set, string engineDir)
        {
            var o = pi.O;
            var rt = pi.Rt;
            int n = pi.Worker ?? throw new InvalidOperationException("no lightmap worker");
            string outN = FarmDir(rt.Farms, n);
            p.Out = outN;
            p.SingleCapture = p.ProbePath;      // the probe pass runs on this run folder; there is never a probe worker
            var tc = pi.TagChain;
            if (tc == null || !tc.Use || !tc.Modern) throw new InvalidOperationException("Draft Super needs the tags-only chain: " + (tc == null ? "not decided" : tc.Why));
            p.Captureless = tc;
            string modern = InstLayout.Full(rt.InstDir, InstLayout.ModernPt);
            p.DraftModernPt = modern;
            p.Engine = modern;          // no bake program runs: the engine line of the plan names the path tracer
            p.DraftDxrNote = pi.DraftDxr ?? "checked when the bake starts (modern_pt.exe --check-dxr)";
            string wn = n.ToString("D2", CultureInfo.InvariantCulture);
            string stage = Path.Combine(outN, "tagw_stage");

            var c = p.Add(new PlanStep
            {
                Id = StepIds.DraftChain, UiStep = StepId.Capture, Kind = PlanStepKind.Process, FileName = tc.PyExe, Cwd = tc.Dir, TimeoutMs = tc.TimeoutMs,
                Title = "tags-only chain" + (p.ProbePath ? ", complete and probe-ready" : " --modern") + ": the run folder from the tags into farm_w" + wn + " (no tool capture; never the capture path)",
            });
            c.Args.AddRange(tc.Args(o, rt.Root, outN, p.ProbePath));
            c.Params.Add("farm", outN).Add("sandbox", tc.SandboxRoot).Add("env", "the shell's own environment without the pipeline / Python variables (the chain's)")
                    .Add("onFail", "the bake stops; Draft Super never falls back to the capture path");

            var pt = p.Add(new PlanStep
            {
                Id = StepIds.DraftPt, UiStep = StepId.GpuBake, Kind = PlanStepKind.Process, FileName = modern, Cwd = rt.Work, TimeoutMs = DraftStepTimeoutMs,
                Title = "modern_pt.exe --run farm_w" + wn + ": the DirectX ray tracing path tracer fills the lightmap's result files",
            });
            pt.Args.AddRange(new[] { "--run", outN });

            var vd = p.Add(new PlanStep
            {
                Id = StepIds.DraftVertdir, UiStep = StepId.TagWriter, Kind = PlanStepKind.Process, FileName = rt.PyExe, Cwd = rt.Work, TimeoutMs = DraftStepTimeoutMs,
                Title = "build_vertdir.py --stamp: the per-vertex directions of farm_w" + wn,
            });
            vd.Args.AddRange(new[] { "-B", InstLayout.Full(rt.InstDir, InstLayout.BuildVertdir), outN, "--stamp" });

            var wr = p.Add(new PlanStep
            {
                Id = StepIds.DraftWriter, UiStep = StepId.TagWriter, Kind = PlanStepKind.Process, FileName = rt.PyExe, Cwd = rt.Work, TimeoutMs = DraftStepTimeoutMs,
                Title = "lm_tagwriter.py --stitch-seams: the direct tag writer -> OUT\\tagw_stage (nothing is installed)",
            });
            string scenDir = BakeOptions.BspFolder(o.ScenarioRel);
            wr.Args.AddRange(new[] { "-B", Path.Combine(engineDir, "v043-tagwriter", "lm_tagwriter.py"), "--run-dir", outN, "--skeleton", Path.Combine(outN, "skeleton"), "--stage", stage,
                                     "--bsp", o.BspTagFile(set.TagDir), "--scenario", set.ScenarioFile, "--tags-root", Path.Combine(rt.Root, "tags"),
                                     "--tool", Path.Combine(rt.Root, "tool_fast.exe"), "--threads", "4", "--lightmap-name", (scenDir.Length > 0 ? scenDir + "\\" : "") + set.Prefix, "--stitch-seams" });
            wr.Params.Add("tool", "--tool is only md5-pinned by the writer (the field definitions' identity); no tool program is ever started");

            AddValidate(p, rt, set, o, stage, Path.Combine(outN, "tagw_validate.json"), "the Draft Super stage").UiStep = StepId.TagWriter;
            var chk = p.Add(new PlanStep { Id = StepIds.StageCheck, UiStep = StepId.TagWriter, Kind = PlanStepKind.Shell, Title = "require the direct writer's stage (a 'written' tagw_report.json made by this run)" });
            chk.Params.Add("report", Path.Combine(stage, "tagw_report.json")).Add("else", "the run FAILS (nothing was written to the tags)");

            string fin = Path.Combine(p.RunDir, "final_stage");
            var cp = p.Add(new PlanStep { Id = StepIds.CopyFinalStage, UiStep = StepId.TagWriter, Kind = PlanStepKind.Shell, Title = "copy the final stage to RUN\\final_stage (the files tagw_report.json lists, md5-verified; the farm is temporary)" });
            cp.Params.Add("from", stage).Add("to", fin);
            if (p.ProbePath) AddProbesIntoStage(p, pi, set, fin, engineDir);        // after the copy: the probe pass rewrites result files of the run folder
            return fin;
        }

        /// <summary>Review fix (finding 21): py INST\engine_v373\v043-tagwriter\lmw_validate.py --check-set DIR --bsp &lt;live bsp&gt;
        /// --json F -- the same gate gpu_bake's Invoke-TagWriterStage runs on its own stage; nothing is installed unless it exits 0.</summary>
        private static PlanStep AddValidate(BakePlan p, ResolvedRuntime rt, TagSet set, BakeOptions o, string dir, string json, string what)
        {
            var v = p.Add(new PlanStep
            {
                Id = StepIds.ValidateFinal, UiStep = StepId.Probes, Kind = PlanStepKind.Process, Title = "lmw_validate --check-set on " + what + " (the install gate)",
                FileName = rt.PyExe, Cwd = rt.Work, TimeoutMs = ShStageTimeoutMs,
            });
            v.Args.AddRange(new[] { InstLayout.Full(rt.InstDir, InstLayout.LmwValidate), "--check-set", dir, "--bsp", o.BspTagFile(set.TagDir), "--json", json });
            v.Params.Add("onFail", "nothing is installed; the stage is kept");
            return v;
        }

        /// <summary>The light probes of a lightmap bake: the probe pass on the final stage's lightmap tag, the merge into that stage, the install gate.</summary>
        private static void AddProbesIntoStage(BakePlan p, PlanInput pi, TagSet set, string fin, string engineDir)
        {
            var rt = pi.Rt;
            AddProbeBake(p, pi, set, Path.Combine(fin, set.LtmpName), engineDir);
            string pr = Path.Combine(p.RunDir, "probes");
            var m = p.Add(new PlanStep { Id = StepIds.ShMerge, UiStep = StepId.Probes, Kind = PlanStepKind.Process, Title = "sh_stage merge (only the SH fields may differ)", FileName = rt.PyExe, Cwd = rt.Work, TimeoutMs = ShStageTimeoutMs });
            m.Args.AddRange(new[] { InstLayout.Full(rt.InstDir, InstLayout.ShStage), "merge", "--stage", fin, "--sh", Path.Combine(pr, set.LtmpName), "--probes", Path.Combine(pr, "probes.bin"), "--h2-root", rt.Root });
            AddValidate(p, rt, set, pi.O, fin, Path.Combine(p.RunDir, "final_stage_validate.json"), "the merged final stage");
        }

        private static void AddProbeBake(BakePlan p, PlanInput pi, TagSet set, string ltmpSrc, string engineDir)
        {
            var o = pi.O;
            var rt = pi.Rt;
            // 1.4.0 single capture: the probe pass runs on the lightmap worker's folder (its capture, its kept lattice); there is no probe worker.
            bool single = p.SingleCapture;
            int m = single ? (pi.Worker ?? throw new InvalidOperationException("no lightmap worker")) : (pi.ProbeWorker ?? throw new InvalidOperationException("no probe worker"));
            Guards.AssertWorker(m);
            string outM = FarmDir(rt.Farms, m);
            p.OutProbe = outM;
            string pr = Path.Combine(p.RunDir, "probes");
            bool skip = single || pi.ReuseProbe;
            var s = p.Add(new PlanStep
            {
                Id = StepIds.ProbeBake, UiStep = StepId.ProbeCapture, Kind = PlanStepKind.Process, ProbeWorker = true,
                Title = o.IsDraft ? "gpu_lightprobes.py on the run folder of farm_w" + m.ToString("D2", CultureInfo.InvariantCulture) + " (made from the tags; Super quality)"
                      : single ? "gpu_lightprobes.py on the lightmap capture of farm_w" + m.ToString("D2", CultureInfo.InvariantCulture) + " (no second capture; the lightmap bake's photon cast and lattice are reused)"
                               : "gpu_lightprobes.py probe worker farm_w" + m.ToString("D2", CultureInfo.InvariantCulture) + (pi.ReuseProbe ? " (probe-ready capture reused)" : " (its own GPULM_SKY_HI capture)"),
                FileName = rt.PyExe, Cwd = rt.Work, SideLog = Path.Combine(pr, "gpu_bake.log"),
                CaptureWorker = m, CaptureOut = outM, FreshCapture = !skip, SkyHi = true,
            });
            s.Args.AddRange(new[] { InstLayout.Full(rt.InstDir, InstLayout.ProbeDriver), "--scenario", o.ScenarioRel, "--bsp", o.Bsp,
                                    "--worker", m.ToString(CultureInfo.InvariantCulture), "--quality", o.IsDraft ? "super" : o.QualityToken });
            if (o.Quality == Quality.Custom)
                s.Args.AddRange(new[] { "--photons", o.Photons.ToString(CultureInfo.InvariantCulture), "--mc-samples", o.Rays.ToString(CultureInfo.InvariantCulture) });
            if (skip) s.Args.Add("--skip-capture");
            if (single && !o.IsDraft) s.Args.Add("--reuse-lattice");        // Draft Super: no lightmap bake ran here, so there is no kept lattice; the probe pass makes its own
            // 0.6.8: with the farms in Temp the probe driver's --farm is the real farm (P5c checks it against H2LM_FARMS); only the 0.6.7 layout of a
            // .map bake still names the overlay work folder's farm junction (the driver then checks it against H2LM_WORK)
            s.Args.AddRange(new[] { "--stage", engineDir, "--ltmp-src", ltmpSrc, "--out", pr, "--h2-root", rt.Root, "--farm", pi.OverlayWork != null && !rt.FarmsInTemp ? FarmDir(pi.OverlayWork, m) : outM });
            if (o.Fixes) { s.Args.Add("--plucker-fix"); s.Args.Add("--scenery-fix"); }
            if (o.Responsive) s.EnvExtra["GPULM_RESPONSIVE"] = "1";             // X2: gpu_lightprobes.py runs gpu_bake itself and has no -Responsive argument
            s.Params.Add("adds", "GPULM_PROBES=RUN\\probes\\probes.bin and GPULM_SKY_HI=1 for its gpu_bake only (the lightmap capture never sees SKY_HI)");
        }

        private static ResolvedRuntime WithScript(ResolvedRuntime rt, string script)
        {
            return new ResolvedRuntime
            {
                AppVersion = rt.AppVersion, Root = rt.Root, Work = rt.Work, InstDir = rt.InstDir, SlotBase = rt.SlotBase,
                PyDir = rt.PyDir, PyExe = rt.PyExe, MapbakeDir = rt.MapbakeDir, MapbakePy = rt.MapbakePy, BakeExe = script,
                LmwInstallPy = rt.LmwInstallPy, BoundsDb = rt.BoundsDb, ScanSceneryPy = rt.ScanSceneryPy, GpuCheckExe = rt.GpuCheckExe, FarmRoot = rt.FarmRoot,
            };
        }

        public static string Num(double v) { return v.ToString("0.0#####", CultureInfo.InvariantCulture); }
    }
}

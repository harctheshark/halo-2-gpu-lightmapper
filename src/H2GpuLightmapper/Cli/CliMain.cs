// S2.5 the same-exe CLI (FINAL_DESIGN section 4): "H2 GPU Lightmapper.exe --cli <verb> ...". It never creates a window: output
// goes to inherited pipes / a redirect file, or the parent console (AttachConsole), never AllocConsole (S0.1 ConsoleHost).
// Exit codes: 0 ok, 2 refused before any write (bad arguments too), 3 failed, 4 cancelled.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using H2GpuLightmapper.App;
using H2GpuLightmapper.Core.Discovery;
using H2GpuLightmapper.Core.Payload;
using H2GpuLightmapper.Core.Preflight;
using H2GpuLightmapper.Core.Run;
using H2GpuLightmapper.Core.Safety;
using H2GpuLightmapper.Core.Util;
using H2GpuLightmapper.Pipeline;
using H2Lm.Proc;
using Json = H2GpuLightmapper.Core.Util.Json;

namespace H2GpuLightmapper.Cli
{
    public static partial class CliMain
    {
        public const int ExitOk = 0, ExitRefused = 2, ExitFailed = 3, ExitCancelled = 4;

        private static readonly string[] HostValues = { "--payload-dir", "--localappdata", "--alias-localappdata", "--alias-volume-root", "--rt-py", "--dev-h2conv-home", "--dev-tagchain" };
        // --dev-custom: accepted and IGNORED since 0.6.1 (Custom needs no switch; old scripts keep working)
        private static readonly string[] HostSwitches = { "--dev-custom", "--dev-custom-unguarded", "--dev-probes", "--dev-simulate-no-dxr" };

        public const string Usage =
@"H2 GPU Lightmapper -- command line (the same exe as the window; no window opens)

  ""H2 GPU Lightmapper.exe"" --cli bake --h2ek DIR --scenario S --bsp B
        [--quality low|super|custom|draft] [--photons N --rays M [--direct-samples K]] [--mode standard|probes|lightmap|ao|stitch]
        [--ao [--ao-strength X] [--ao-exponent Y]] [--force] [--reuse-capture] [--capture-path] [--no-overlap] [--no-install] [--yes]
        [--ao-fallback stop|install] [--probes-fallback stop|install] [--install-retries N [--install-retry-wait-s S]]
        [--responsive] [--scenery-permutation-fix] [--stitch-seams] [--write-p8]
        [--dry-run [--json] [--probe-points N] [--assume-vram-mb N [--assume-other-vram-mb N]]]
  ""H2 GPU Lightmapper.exe"" --cli bake --h2ek DIR --map FILE.map [--bsp B] [--map-out OUT.map] [--vista-out yes|no] [--sky-cubemap SKY=BITMAP|none|auto ...]
        [--quality low|super|custom] [--photons N --rays M [--direct-samples K]] [--mode standard|probes|lightmap] [--ao [--ao-strength X --ao-exponent Y]]
        [--responsive] [--scenery-permutation-fix] [--stitch-seams] [--write-p8] [--dry-run [--json]]
        --direct-samples K (1-64, Custom quality only, opt-in): each sun, sky-light and surface-light pass runs K times with different random numbers and
        the results are averaged, which smooths grain in direct light (K = 4 halves it; those passes take K times as long). Same lighting, less grain;
        not the 2004 tool's exact noise pattern.
        Bakes the lightmap straight from a compiled .map (an MCC map built with the Halo 2 Editing Kit, self-contained; or a Vista map, below) and writes a COPY of the
        map with only the lightmap and its bitmap replaced, next to the input as <name>_gpulm.map (or --map-out; the input is never modified, an earlier output is set
        aside as .old_<time>). The map's lightmapper inputs are read into a temporary folder under the work folder (removed after the run) and baked in a real-copy overlay of
        the kit; the live tags are not written. Stock maps (compressed, textures.dat) are refused. Ambient occlusion (--ao), light probes (--mode standard or lightmap on a
        BSP with probe points, or --mode probes = the lightmap tag only changes) and the quality options work as for a scenario.
        --bsp is needed when the scenario has several. A sky with cube map power scale > 0 but no cube map reference (compiled maps
        lose it) takes the automatic choice: your kit's own copy of that sky decides (its cube map, or none when it has none), else the kit's sky with the same
        sky model; with neither it is left empty with a warning (about 30% darker on headlong);
        --sky-cubemap <sky tag name or its last part>=<cube-map bitmap tag path | none | auto> sets it per sky (repeatable).
        A Vista map (cache v8): converted to MCC form with h2conv, baked like an MCC map, injected into an MCC copy; --vista-out yes (the default) then converts
        the result back to a Vista map = <name>_gpulm.map; --vista-out no keeps the MCC map = <name>_gpulm_mcc.map.
  ""H2 GPU Lightmapper.exe"" --cli import-structure --path LEVEL.ASS|FOLDER [--tool tool|tool_fast] [--h2ek DIR] [--bsp B] [--log FILE] [--cancel-file F]
        [--no-backup] [--then-bake BAKE-OPTIONS...]
        Imports a level's geometry (the structure BSP) = ""tool structure-new <level> <bsp>"" for <kit>\data\<level>\structure\<bsp>.ASS, with tool's output in a
        pipe and no console window (several times faster than in a console window, the same tags). This WRITES the BSP tag and the scenario in the kit's tags.
        --path: the .ASS file, or the level's data folder (--bsp picks one when it has several). --tool: tool.exe (default) or tool_fast.exe of that kit
        (tool_fast is faster, but its collision BSP can differ slightly from tool's). --h2ek is taken from the path when left out. --log FILE saves the output.
        Before tool runs, the BSP tag and the scenario are copied to WORK\_TAGBAK_ui\<scenario>_<bsp>_before_import_<yyyyMMdd_HHmmss>
        (the oldest and the newest 5 per BSP are kept); if that fails nothing is imported. --no-backup skips it.
        --then-bake: everything after it goes to the bake (""--cli bake"" with this kit, scenario and BSP), only when the import succeeded.
        Exit 0 imported (and baked), 2 refused before anything ran, 3 failed, 4 cancelled. --import-structure PATH is the same as import-structure --path PATH.
  ""H2 GPU Lightmapper.exe"" --cli restore --h2ek DIR --scenario S --bsp B [--list | --from BACKUP | --undo-last-install] [--dry-run]
  ""H2 GPU Lightmapper.exe"" --cli restore --h2ek DIR --recover
  ""H2 GPU Lightmapper.exe"" --cli cleanup-alias --h2ek DIR   (removes the H2GLM\<k6> short-path link to that H2EK's work folder)
  ""H2 GPU Lightmapper.exe"" --cli cleanup --h2ek DIR [--dry-run] [--legacy] [--json]
        Empties the temporary folder GPU Work\Temp (folders a running bake holds are kept): the workers, kept captures
        and .map bake folders. --legacy instead lists the folders earlier versions (0.6.7 and older) left in their work folder -- this app's
        workers with a capture, _mapbake, the skeleton overlays of those workers, _TAGBAK_auto, old runtimes -- and removes exactly those
        (--dry-run: list only). A worker folder this app did not create is never listed. Refused while a bake runs on that H2EK.
  ""H2 GPU Lightmapper.exe"" --cli doctor [--h2ek DIR] [--json] [--repair] [--no-gpu] [--no-extract]
  ""H2 GPU Lightmapper.exe"" --cli scan-scenery-fix --h2ek DIR [--scenario S]   (Scan and Build Scenery Fix Dependencies: adds the scenery
        models the database SceneryFixDependencies.db in the H2EK folder does not know yet; every bake also does this for its own scenario)
  ""H2 GPU Lightmapper.exe"" --cli cancel --h2ek DIR          (cancels the bake running on that H2EK, in any window)
  ""H2 GPU Lightmapper.exe"" --cli status --h2ek DIR

  --mode ao = AO only: no lighting is baked. The lightmap that is ALREADY in the tags (made by this program, the stock tool or Bungie) gets ambient occlusion added
  (--ao-strength / --ao-exponent as for --ao; --ao is implied). It makes a capture of the geometry (or --reuse-capture), traces the occlusion, applies it to the installed
  lightmap's pixels (truecolor, its P8 bitmap, vertex-lit records) and installs the result like any bake (the current set is backed up first). It stops, in words and
  without writing anything, when the scenario / BSP has no lightmap yet, the lightmap does not belong to the BSP or its pixels do not match the geometry, or when the
  install record says AO is in it already (a second AO would darken the same places twice): --force adds it again anyway. Not for a .map bake.
  --mode stitch = Seam stitch only (EXPERIMENTAL): no lighting is baked and no capture is made. The seams of the lightmap that is ALREADY in the tags are
  stitched (the texels next to its seams change so both sides of every seam on a flat or gently curved surface agree; only the two lightmap bitmaps
  change) and the result is installed like any bake (the current set is backed up first). It stops, in words and without writing anything, when the
  scenario / BSP has no lightmap yet or the lightmap does not belong to the BSP. Not the original tool's output; not for a .map bake.
  --quality draft = Draft Super (1.7.0): a fast, fully path-traced lightmap (DirectX ray tracing) built from your tags. NOT faithful to the original tool
  (Super is the exact tier). Needs a DirectX 12 GPU with ray tracing tier 1.1 (RTX 20-series / RX 6000 or newer); without one it is refused before anything
  is written. It bakes the lightmap and its light probes; AO, --mode ao|stitch|probes, a .map bake, --capture-path, --reuse-capture,
  --scenery-permutation-fix, --fill-wide-holes, --rebake-hint and the Custom settings are refused with one line each; it never falls back to another path.
  Defaults (reset every launch): --quality super, --mode standard, AO off (strength 1.0, exponent 0.5), a new capture, install.
  AO and light probes need the direct tag writer's stage; when a map falls back to the tool writer the bake stops (exit 3),
  or with --ao-fallback install (AO) / --probes-fallback install (light probes: they are NOT baked and their values are wrong)
  the lightmap is installed WITHOUT them (the production write-back on the same capture); each dropped layer needs its flag.
  Light probes (Standard or Lightmap Only on a probe BSP, --mode probes) need a build whose payload passed gate T4 for its engine (MANIFEST
  features.probes; dev: --dev-probes); without it a probe BSP is refused, because its light probes would be wrong.
  Restore picks the newest backup that differs from the live set; --list shows them all, --from NAME picks one.
  --reuse-capture with changed tags since the capture needs --yes (the changed tags are listed).
  --install-retries N (0-20, default 0): when the shell's install finds the lightmap files in use (Sapien / Guerilla holds one;
  lmw_install exit 2, nothing changed), wait S seconds (--install-retry-wait-s, 1-3600, default 30) and retry, up to N times --
  the window asks ""Retry?"" instead. With 0 the run fails and the stage is kept. Every mode installs through the shell: Lightmap
  Only / Standard bake stage-only and the shell runs the lmw_install command gpu_bake's [4b] would run. Only the tool write-back
  fallback (a map whose direct tag writer makes no stage: gpu_bake -WriteBack -SkipCapture on the same capture) installs inside
  gpu_bake, without a retry.
  A bake that installs is refused (exit 2) while a lightmap file it replaces is open in another program (Sapien / Guerilla).
  --no-install (stage only) fails (exit 3) unless the direct tag writer wrote a stage in this run (tagw_report.json 'written').
  --recover: a tool write-back marker whose lightmap set is proven unchanged (md5 = the copy saved before the write-back) is set
  aside as .verified_<time> and nothing is restored; otherwise the newest differing backup is restored.
  Custom (EXPERIMENTAL): photons 1,000,000-100,000,000 (default 50,000,000), rays (MC samples) 1-64 (default 16). It runs the N3
  guarded fullgpu (engine_custom) and needs no switch; it is validated only at Super's own values (20,000,000 / 8). Other values are
  untested and can bake for hours (100,000,000 photons / 64 rays took 1.4 hours on cyclotron on an RTX 4090) and need much more VRAM.
  A payload without engine_custom refuses Custom (exit 2) unless --dev-custom-unguarded.
  --responsive = the window's Advanced settings ""Keep PC responsive - Slower Bakes!"": every gpu_bake of the bake gets -Responsive (the GPU work
  is split into short pieces so the desktop, videos and games stay smooth; the lightmap is identical, the bake takes longer). Off = the
  argv is exactly what it was before the option existed. The AO trace and the light probe bake run through driver scripts; they get
  GPULM_RESPONSIVE=1 in their environment.
  --low-seam-charts = the window's Advanced settings ""Fewer lightmap seams (Experimental)"": the lightmap patches are cut by our own charter instead of
  the original tool's, so there are far fewer seams. Not the original tool's layout. It needs the bake from the tags (not --map, not --capture-path); if
  that cannot run, the bake stops instead of using the tool's patches. --reuse-capture needs a capture made with the same setting.
  --stitch-seams = the window's Advanced settings ""Stitch lightmap seams (Experimental)"": every gpu_bake of the bake gets -StitchSeams and the AO
  layer's stage gets --stitch-seams: the tag writer changes the texels next to lightmap seams so both sides agree, which removes the hard straight lines
  a coarse lightmap shows where two lightmap patches meet on a flat surface (shadows elsewhere keep their sharpness). Not the original tool's output.
  Off = the argv is exactly what it was before the option existed.
  --write-p8 = the window's Advanced settings ""Also Write P8 Pallets?"": every engine process of the bake gets H2LM_WRITE_P8=1 in its environment (the
  argv is unchanged), so the tag writer also writes the exact 8-bit palette (P8) copy of the lightmap (up to about a minute longer on big maps). Sapien and
  MCC draw the truecolor lightmap and never read P8 (an original-Xbox leftover). Off (the default) = nothing is added and the tag writer writes a one-colour
  placeholder P8 instead.
  --scenery-permutation-fix = the window's Advanced settings ""Scenery Multi Permutation Fix (Experimental Improvement)"": every gpu_bake of the bake gets
  -SceneryOwnPermutationOnly (a fallback for scenery that draws more than one shape from one tag: only the shape the game draws casts shadows, ground hidden
  inside scenery is filled from its surroundings, a variant's own pieces get lit; it differs from the 2004 tool on purpose, and a capture is reusable only by a
  bake with the same setting). Needs engine 0.6.4 or newer: when the payload's engine does not take that parameter the bake is refused (exit 2),
  also with --dry-run, and the parameter is never passed. Off = the argv is exactly what it was before the option existed.
  Precision (Compatibility mode, DF64): automatic, there is no option. A GPU with FP64 (NVIDIA, AMD) runs the engine's native FP64 kernels; a GPU
  without FP64 (Intel integrated / Arc, Qualcomm Adreno) runs its FP32-only double-single (DF64) kernels, which the engine picks itself. Needs engine
  0.6.4 or newer (it validates GPULM_COMPAT); with an older engine a GPU without FP64 is refused, as before. The window, the bake log,
  the plan (--dry-run, --json) and the run summary all state it as ""Precision: ..."". Experimental: results matched full precision in testing; may be slower.
  --force-compat (testing only, not in the window): run the DF64 kernels on a GPU that has FP64 too (every GPU step gets GPULM_COMPAT=1). Refused (exit 2),
  also with --dry-run, when the engine has no Compatibility mode; GPULM_COMPAT is never passed to such an engine.
  --assume-no-fp64 (dry run only): plan as if the GPU had no FP64 (a real run asks gpucheck): the Compatibility-mode plan, or the plain refusal on an old engine.
  --assume-other-vram-mb N (dry run, with --assume-vram-mb): video memory other programs are assumed to hold. A real run measures it with
  gpucheck and sizes the parts (-MaxCallsPerPart) for what is left when it is more than a normal desktop's 3 GiB.
  --dry-run prints the exact child argv / environment / working folder of every step and starts nothing, writes nothing.
  Bake from the tags (default for a new lightmap at Super or Custom without AO or light probes): the tags-only chain builds the capture's files from
  your tags instead of running the 2004 tool, and the bake program skips its capture. The lightmap is the same. If the chain cannot do this map, the
  bake says why in one line and makes the capture with the tool, as 1.5.1 did. --capture-path = the window's Advanced settings ""Use the old capture
  path (slower)"": always the tool's capture. --no-overlap: the bake program waits until the whole chain is done (by default it starts while the
  chain finishes its last steps).
  Exit codes: 0 ok, 2 refused before any write, 3 failed, 4 cancelled.

  dev: --worker N --probe-worker M (200-299) [--dev-custom-unguarded] --dev-probes --dev-no-fixes
       --dev-skip-preflight (tool_fast's identity is still checked) --dev-skip-gpucheck
       --reuse-unrecorded --lock-wait-min N --lock-poll-s N --cancel-file F
       --payload-dir DIR --localappdata DIR --alias-localappdata DIR --alias-volume-root DIR --rt-py DIR --dev-tagchain DIR";

        public static int Run(string[] args)
        {
            string mode = Ui.ConsoleHost.Attach();
            if (args.Contains("--dry-run")) Core.Payload.WorkMigration.ReadOnly = true;   // a dry run writes nothing: no folder move either
            try { return Dispatch(args); }
            catch (Exception e)
            {
                Console.Error.WriteLine("H2 GPU Lightmapper: internal error: " + e);
                return ExitFailed;
            }
            finally { Console.Out.Flush(); Console.Error.Flush(); GC.KeepAlive(mode); }
        }

        private static int Dispatch(string[] args)
        {
            int start = Array.IndexOf(args, "--cli") + 1;
            string verb = start < args.Length ? args[start] : null;
            switch (verb)
            {
                case "bake": return Bake(args, start);
                case "restore": return Restore(args, start);
                case "doctor": return Doctor(args, start);
                case "scan-scenery-fix": return ScanSceneryFix(args, start);
                case "cancel": return Cancel(args, start);
                case "status": return Status(args, start);
                case "cleanup-alias": return CleanupAlias(args, start);
                case "cleanup": return Cleanup(args, start);
                case "import-structure": return ImportStructure(args, start);
                case "--import-structure": return ImportStructure(ImportAlias(args, start), start);
                case null: case "help": case "--help": case "-h": case "/?":
                    Console.WriteLine(Usage);
                    return verb == null ? ExitRefused : ExitOk;
                default:
                    Console.Error.WriteLine("unknown verb '" + verb + "'");
                    Console.WriteLine(Usage);
                    return ExitRefused;
            }
        }

        private static CliArgs ParseFor(string[] args, int start, IEnumerable<string> values, IEnumerable<string> switches, IEnumerable<string> multi = null)
        {
            return CliArgs.Parse(args, start, new HashSet<string>(values.Concat(HostValues)), new HashSet<string>(switches.Concat(HostSwitches)), multi == null ? null : new HashSet<string>(multi));
        }

        public static HostConfig HostConfigFrom(CliArgs a)
        {
            return new HostConfig
            {
                PayloadDir = a.Get("--payload-dir"), LocalAppData = a.Get("--localappdata"), AliasLocalAppData = a.Get("--alias-localappdata"),
                AliasVolumeRoot = a.Get("--alias-volume-root"), RtPyDir = a.Get("--rt-py"), DevH2convHome = a.Get("--dev-h2conv-home"), TagChainDir = a.Get("--dev-tagchain"),
                DevCustomUnguarded = a.Has("--dev-custom-unguarded"), DevProbes = a.Has("--dev-probes"), SimulateNoDxr = a.Has("--dev-simulate-no-dxr"),
            };
        }

        private static int ArgErrors(CliArgs a)
        {
            if (a.Errors.Count == 0) return -1;
            foreach (var e in a.Errors) Console.Error.WriteLine("argument error: " + e);
            Console.Error.WriteLine("(--cli help for the usage)");
            return ExitRefused;
        }

        // ------------------------------------------------------------------ bake

        public static BakeOptions BakeOptionsFrom(CliArgs a)
        {
            var o = BakeOptions.Defaults();
            o.Root = a.Get("--h2ek");
            o.ScenarioRel = a.Get("--scenario");
            o.Bsp = a.Get("--bsp");
            // milestone 2: --map FILE.map instead of --scenario (the .map path); --sky-cubemap only exists there
            string mp = a.Get("--map");
            if (mp != null) o.MapPath = mp;
            o.MapOut = a.Get("--map-out");
            foreach (var sc in a.GetAll("--sky-cubemap"))
            {
                int eq = sc.IndexOf('=');
                if (eq <= 0 || eq == sc.Length - 1) { a.Errors.Add("--sky-cubemap expects <sky>=<bitmap tag path | none | auto> (got '" + sc + "')"); continue; }
                o.SkyCubemaps.Add(new KeyValuePair<string, string>(sc.Substring(0, eq).Trim(), sc.Substring(eq + 1).Trim()));
            }
            string vo = a.Get("--vista-out");
            if (vo != null)
            {
                if (mp == null) a.Errors.Add("--vista-out is only for --map (a Vista map)");
                else if (vo.Equals("yes", StringComparison.OrdinalIgnoreCase) || vo.Equals("no", StringComparison.OrdinalIgnoreCase)) { o.VistaOutGiven = true; o.VistaOut = vo.Equals("yes", StringComparison.OrdinalIgnoreCase); }
                else a.Errors.Add("--vista-out expects yes or no (got '" + vo + "')");
            }
            if (mp != null)
            {
                // milestone 3: a Vista map (cache v8) is read through its MCC form; its default output name depends on --vista-out
                try { var hi = MapHeaderInfo.Read(mp.Trim().Trim('"')); o.MapIsVista = hi.Error == null && hi.IsVista; } catch (Exception) { }
            }
            if (mp == null && o.MapOut != null) a.Errors.Add("--map-out is only for --map");
            if (mp == null && o.SkyCubemaps.Count > 0) a.Errors.Add("--sky-cubemap is only for --map (a scenario bake has no sky cube-map choice)");
            if (mp != null && !string.IsNullOrWhiteSpace(o.ScenarioRel)) a.Errors.Add("give --scenario or --map, not both");
            string q = a.Choice("--quality", "super", "low", "super", "custom", "draft");
            o.Quality = q == "low" ? Quality.Low : q == "custom" ? Quality.Custom : q == "draft" ? Quality.Draft : Quality.Super;
            var p = a.GetLong("--photons");
            var r = a.GetInt("--rays");
            if ((p.HasValue || r.HasValue) && o.Quality != Quality.Custom) a.Errors.Add("--photons / --rays are only valid with --quality custom");
            if (p.HasValue) o.Photons = p.Value;
            if (r.HasValue) o.Rays = r.Value;
            string m = a.Choice("--mode", "standard", "standard", "probes", "lightmap", "ao", "stitch");
            o.Mode = m == "probes" ? BakeMode.Probes : m == "lightmap" ? BakeMode.Lightmap : m == "ao" ? BakeMode.AoOnly : m == "stitch" ? BakeMode.SeamStitch : BakeMode.Standard;
            o.Ao = a.Has("--ao") || o.Mode == BakeMode.AoOnly;          // AO only is AO: --ao is implied (and may be given)
            o.AoForce = a.Has("--force");
            var s = a.GetDouble("--ao-strength");
            var x = a.GetDouble("--ao-exponent");
            if ((s.HasValue || x.HasValue) && !o.Ao) a.Errors.Add("--ao-strength / --ao-exponent need --ao");
            if (s.HasValue) o.AoStrength = s.Value;
            if (x.HasValue) o.AoExponent = x.Value;
            o.ReuseCapture = a.Has("--reuse-capture");
            o.CapturePath = a.Has("--capture-path");          // r31: the old capture path (no tags-only chain); Advanced "Use the old capture path (slower)"
            o.NoOverlap = a.Has("--no-overlap");              // r31: the bake program waits for the whole tags-only chain
            if (o.NoOverlap && o.CapturePath) a.Errors.Add("--no-overlap is for a bake from the tags (not with --capture-path)");
            o.StageOnly = a.Has("--no-install");
            o.AcceptChangedTags = a.Has("--yes");
            o.AoFallback = a.Choice("--ao-fallback", "stop", "stop", "install") == "install" ? AoFallback.InstallWithoutAo : AoFallback.Stop;
            o.ProbesFallback = a.Choice("--probes-fallback", "stop", "stop", "install") == "install" ? AoFallback.InstallWithoutAo : AoFallback.Stop;
            o.Worker = a.GetInt("--worker");
            o.ProbeWorker = a.GetInt("--probe-worker");
            o.ProbeOwnCapture = a.Has("--probe-own-capture");      // 1.4.0 dev opt-out: the probe worker makes its own capture (the flow before 1.4.0)
            o.Fixes = !a.Has("--dev-no-fixes");
            o.Responsive = a.Has("--responsive");
            o.ExactVertexLighting = !a.Has("--no-exact-vertex-lighting");     // 1.8.0: always on; the off switch is for A/B tests, --exact-vertex-lighting is still accepted (old scripts) and changes nothing
            if (a.Has("--exact-vertex-lighting") && a.Has("--no-exact-vertex-lighting")) a.Errors.Add("--exact-vertex-lighting and --no-exact-vertex-lighting cannot both be given");
            o.SceneryPermutationFix = a.Has("--scenery-permutation-fix");
            o.StitchSeams = a.Has("--stitch-seams");             // 1.5: -StitchSeams on the lightmap bakes (Advanced "Stitch lightmap seams (Experimental)")
            o.LowSeamCharts = a.Has("--low-seam-charts");        // 1.8.0: our own charter in the tags-only chain (Advanced "Fewer lightmap seams (Experimental)")
            o.WriteP8 = a.Has("--write-p8");                     // 1.7.2: H2LM_WRITE_P8=1 on every engine process (Advanced "Also Write P8 Pallets?")
            o.FillWideHoles = a.Has("--fill-wide-holes");          // 1.4.0: -FillWideHoles 16 on the lightmap bakes (Advanced "Fill wide dark holes")
            o.RebakeHint = a.Has("--rebake-hint");        // 0.6.8: GPULM_SKY_HINT=1 on reuse bakes (Advanced "Re-bake speedup")
            var ds = a.GetInt("--direct-samples");          // 0.6.12: the opt-in direct sample multiplier (Custom quality only: BakeOptions.Validate refuses it otherwise)
            if (ds.HasValue) { o.DirectSamplesOptIn = true; o.DirectSamplesGiven = true; o.DirectSamples = ds.Value; }
            o.ForceCompat = a.Has("--force-compat");
            o.ReuseUnrecorded = a.Has("--reuse-unrecorded");
            if (o.ReuseUnrecorded && !o.ReuseCapture) a.Errors.Add("--reuse-unrecorded needs --reuse-capture");
            if (o.ReuseUnrecorded && !o.Worker.HasValue && o.Mode != BakeMode.Probes) a.Errors.Add("--reuse-unrecorded needs --worker N (the farm whose capture is reused)");
            if (string.IsNullOrWhiteSpace(o.Root)) a.Errors.Add("--h2ek DIR is required");
            if (mp == null && string.IsNullOrWhiteSpace(o.ScenarioRel)) a.Errors.Add("--scenario S (or --map FILE.map) is required");
            if (mp == null && string.IsNullOrWhiteSpace(o.Bsp)) a.Errors.Add("--bsp B is required");
            return o;
        }

        private static readonly string[] BakeValues = { "--h2ek", "--scenario", "--bsp", "--map", "--map-out", "--vista-out", "--quality", "--photons", "--rays", "--direct-samples", "--mode", "--ao-strength", "--ao-exponent", "--ao-fallback", "--probes-fallback",
            "--worker", "--probe-worker", "--dev-max-calls", "--probe-points", "--assume-vram-mb", "--assume-other-vram-mb", "--lock-wait-min", "--lock-poll-s", "--cancel-file", "--install-retries", "--install-retry-wait-s", "--dev-simulate-quarantine" };
        private static readonly string[] BakeSwitches = { "--ao", "--force", "--reuse-capture", "--capture-path", "--no-overlap", "--no-install", "--yes", "--responsive", "--exact-vertex-lighting", "--no-exact-vertex-lighting", "--scenery-permutation-fix", "--stitch-seams", "--low-seam-charts", "--write-p8", "--rebake-hint", "--probe-own-capture", "--fill-wide-holes", "--force-compat", "--assume-no-fp64", "--dry-run", "--json", "--dev-no-fixes", "--dev-skip-preflight", "--dev-skip-gpucheck", "--reuse-unrecorded", "--dev-keep-mapbake-temp", "--dev-no-stage" };
        private static readonly string[] BakeMulti = { "--sky-cubemap" };

        private static int Bake(string[] args, int start)
        {
            var a = ParseFor(args, start + 1, BakeValues, BakeSwitches, BakeMulti);
            var o = BakeOptionsFrom(a);
            var so = new SessionOptions
            {
                DryRun = a.Has("--dry-run"), SkipPreflight = a.Has("--dev-skip-preflight"), SkipGpuCheck = a.Has("--dev-skip-gpucheck"),
                AssumeProbePoints = a.GetInt("--probe-points"), AssumeVramMB = a.GetInt("--assume-vram-mb"), AssumeOtherVramUseMB = a.GetInt("--assume-other-vram-mb"), CancelFile = a.Get("--cancel-file"),
                AssumeNoFp64 = a.Has("--assume-no-fp64"), KeepMapTemp = a.Has("--dev-keep-mapbake-temp"), NoStage = a.Has("--dev-no-stage"), DevMaxCalls = a.GetInt("--dev-max-calls"),
                DevSimulateQuarantine = a.Get("--dev-simulate-quarantine"),
            };
            bool json = a.Has("--json");
            var lw = a.GetDouble("--lock-wait-min");
            var lp = a.GetDouble("--lock-poll-s");
            if (lw.HasValue) so.LockWait = TimeSpan.FromMinutes(Math.Max(0, lw.Value));
            if (lp.HasValue) so.LockPoll = TimeSpan.FromSeconds(Math.Max(0.1, lp.Value));
            if (json && !so.DryRun) a.Errors.Add("--json is only for --dry-run");
            if (so.AssumeProbePoints.HasValue && !so.DryRun) a.Errors.Add("--probe-points is only for --dry-run (a real run queries the scenario)");
            if (so.AssumeProbePoints.HasValue && so.AssumeProbePoints.Value < 0) a.Errors.Add("--probe-points must be >= 0");
            if (so.AssumeVramMB.HasValue && !so.DryRun) a.Errors.Add("--assume-vram-mb is only for --dry-run (a real run asks gpucheck for the adapter's memory)");
            if (so.AssumeVramMB.HasValue && so.AssumeVramMB.Value < 0) a.Errors.Add("--assume-vram-mb must be >= 0");
            if (so.AssumeOtherVramUseMB.HasValue && !so.DryRun) a.Errors.Add("--assume-other-vram-mb is only for --dry-run (a real run measures it with gpucheck)");
            if (so.AssumeOtherVramUseMB.HasValue && !so.AssumeVramMB.HasValue) a.Errors.Add("--assume-other-vram-mb needs --assume-vram-mb");
            if (so.AssumeOtherVramUseMB.HasValue && so.AssumeOtherVramUseMB.Value < 0) a.Errors.Add("--assume-other-vram-mb must be >= 0");
            if (so.AssumeNoFp64 && !so.DryRun) a.Errors.Add("--assume-no-fp64 is only for --dry-run (a real run asks gpucheck)");
            var retry = InstallRetryFrom(a, o);
            var host = AppHost.Create(HostConfigFrom(a));
            int ae = ArgErrors(a);
            if (ae >= 0) return ae;
            if (!so.DryRun) CliSweep(host, o.Root, json ? Console.Error : Console.Out);
            if (o.IsMapBake) return BakeMap(host, o, so, json);

            var s = new BakeSession(host, o, so);
            TextWriter info = json ? Console.Error : Console.Out;
            s.Info += m => info.WriteLine(m);
            s.Line += l => { if (l.Kind != LineKind.Progress) Console.Out.WriteLine(l.Kind == LineKind.Shell ? "=== " + l.Text : l.IsErr ? "ERR| " + l.Text : l.Text); };      // 0.6.12: progress lines are for the window only
            s.Ask = p => p.Kind == PromptKind.InstallRetry ? retry.Answer(p, () => { var r = s.Run; return r != null && r.CancelRequested; }) : CliAnswer(o, p);
            string lastStep = null;
            s.StatusChanged += st =>
            {
                if (st.Step != lastStep) { lastStep = st.Step; Console.Out.WriteLine("=== [step] " + st.Step + (st.Phase != null ? "  (phase " + st.Phase + ")" : "")); }
            };
            BakePlan planned = null;
            s.Planned += p => planned = p;
            ConsoleCancelEventHandler cc = (sender, e) => { e.Cancel = true; Console.Error.WriteLine("Ctrl+C: cancelling (a tag write in progress finishes first)"); s.RequestCancel(); };
            Console.CancelKeyPress += cc;
            int code;
            try { code = s.Execute(); }
            finally { Console.CancelKeyPress -= cc; }

            if (so.DryRun)
            {
                if (code == ExitOk && planned != null)
                {
                    if (json) Console.Out.WriteLine(Json.Write(planned.ToJson(true), true));
                    else Console.Out.Write(planned.ToText(true, true));
                }
                else if (json) Console.Out.WriteLine(Json.Write(new JObj().Add("schema", "h2lm-bake-plan/1").Add("dryRun", true).Add("refused", s.Reason).Add("exitCode", (long)code), true));
                return code;
            }
            Console.Out.WriteLine("RESULT " + ResultWord(code) + " (exit " + code + ")" + (s.Reason != null ? ": " + s.Reason : ""));
            if (s.PrecisionSummary != null) Console.Out.WriteLine(s.PrecisionSummary);
            if (s.Run != null) Console.Out.WriteLine("run folder: " + s.Run.RunDir);
            return code;
        }

        /// <summary>The .map path (milestone 2): same output conventions as the scenario bake; a dry run prints the .map plan and starts nothing.</summary>
        private static int BakeMap(AppHost host, BakeOptions o, SessionOptions so, bool json)
        {
            var s = new MapBakeSession(host, o, so);
            TextWriter info = json ? Console.Error : Console.Out;
            s.Info += m => info.WriteLine(m);
            s.Line += l => { if (l.Kind != LineKind.Progress) Console.Out.WriteLine(l.Kind == LineKind.Shell ? "=== " + l.Text : l.IsErr ? "ERR| " + l.Text : l.Text); };      // 0.6.12: progress lines are for the window only
            s.Ask = p => CliAnswer(o, p);
            string lastStep = null;
            s.StatusChanged += st =>
            {
                if (st.Step != lastStep) { lastStep = st.Step; Console.Out.WriteLine("=== [step] " + st.Step + (st.Phase != null ? "  (phase " + st.Phase + ")" : "")); }
            };
            ConsoleCancelEventHandler cc = (sender, e) => { e.Cancel = true; Console.Error.WriteLine("Ctrl+C: cancelling"); s.RequestCancel(); };
            Console.CancelKeyPress += cc;
            int code;
            try { code = s.Execute(); }
            finally { Console.CancelKeyPress -= cc; }
            if (so.DryRun)
            {
                if (code == ExitOk)
                {
                    if (json) Console.Out.WriteLine(Json.Write(s.DryJson, true));
                    else Console.Out.Write(s.DryText);
                }
                else if (json) Console.Out.WriteLine(Json.Write(new JObj().Add("schema", "h2lm-mapbake-plan/1").Add("dryRun", true).Add("refused", s.Reason).Add("exitCode", (long)code), true));
                return code;
            }
            Console.Out.WriteLine("RESULT " + ResultWord(code) + " (exit " + code + ")" + (s.Reason != null ? ": " + s.Reason : ""));
            if (s.PrecisionSummary != null) Console.Out.WriteLine(s.PrecisionSummary);
            if (s.Run != null) Console.Out.WriteLine("run folder: " + s.Run.RunDir);
            return code;
        }

        public static string ResultWord(int code)
        {
            return code == ExitOk ? "DONE" : code == ExitRefused ? "REFUSED" : code == ExitCancelled ? "CANCELLED" : "FAILED";
        }

        /// <summary>Non-interactive answers: only explicit flags say yes.</summary>
        private static bool CliAnswer(BakeOptions o, Prompt p)
        {
            Console.Out.WriteLine("=== question: " + p.Title + " -- " + p.Message.Replace("\n", " "));
            foreach (var d in p.Details.Take(30)) Console.Out.WriteLine("===     " + d);
            bool yes = p.Kind == PromptKind.ChangedTags ? o.AcceptChangedTags : p.Kind == PromptKind.AoAgain ? o.AoForce : BakeSession.FlagsAllowInstallWithoutLayer(o, p);
            Console.Out.WriteLine("=== answer: " + (yes ? "yes (flag)" : "no (the CLI never answers yes without a flag)"));
            return yes;
        }

        public const int MaxInstallRetries = 20, DefaultInstallRetryWaitS = 30, MaxInstallRetryWaitS = 3600;

        /// <summary>
        /// V6 (gate T6): the CLI's answer to "the lightmap files are in use -- Retry the install?" (lmw_install exit 2 in the shell's
        /// install, nothing changed). Only the explicit flag says yes: --install-retries N retries up to N times, each after
        /// --install-retry-wait-s S seconds (a cancel ends the wait at once; BakeSession then stops the run as CANCELLED).
        /// </summary>
        public sealed class InstallRetryPolicy
        {
            public int Retries, WaitSeconds = DefaultInstallRetryWaitS;
            public int Used { get; private set; }
            public Action<TimeSpan> Sleep = t => System.Threading.Thread.Sleep(t);

            public bool Answer(Prompt p, Func<bool> cancelled)
            {
                Console.Out.WriteLine("=== question: " + p.Title + " -- " + p.Message.Replace("\n", " "));
                if (Used >= Retries)
                {
                    Console.Out.WriteLine("=== answer: no (" + (Retries == 0 ? "the CLI retries only with --install-retries N" : "--install-retries " + Retries + " used up") + ")");
                    return false;
                }
                Used++;
                Console.Out.WriteLine("=== answer: yes (--install-retries " + Retries + ": retry " + Used + " of " + Retries + " in " + WaitSeconds + " s)");
                var until = DateTime.UtcNow.AddSeconds(WaitSeconds);
                while (DateTime.UtcNow < until)
                {
                    if (cancelled != null && cancelled()) { Console.Out.WriteLine("=== the retry wait ended: a cancel was requested"); return true; }
                    var left = until - DateTime.UtcNow;
                    Sleep(left < TimeSpan.FromMilliseconds(250) ? (left > TimeSpan.Zero ? left : TimeSpan.Zero) : TimeSpan.FromMilliseconds(250));
                }
                return true;
            }
        }

        public static InstallRetryPolicy InstallRetryFrom(CliArgs a, BakeOptions o)
        {
            var r = new InstallRetryPolicy();
            var n = a.GetInt("--install-retries");
            var w = a.GetInt("--install-retry-wait-s");
            if (n.HasValue && (n.Value < 0 || n.Value > MaxInstallRetries)) a.Errors.Add("--install-retries must be 0-" + MaxInstallRetries);
            if (w.HasValue && (w.Value < 1 || w.Value > MaxInstallRetryWaitS)) a.Errors.Add("--install-retry-wait-s must be 1-" + MaxInstallRetryWaitS);
            if (w.HasValue && !n.HasValue) a.Errors.Add("--install-retry-wait-s needs --install-retries N");
            if (n.HasValue && n.Value > 0 && o.StageOnly) a.Errors.Add("--install-retries is for an install (not with --no-install)");
            if (n.HasValue) r.Retries = Math.Max(0, Math.Min(MaxInstallRetries, n.Value));
            if (w.HasValue) r.WaitSeconds = Math.Max(1, Math.Min(MaxInstallRetryWaitS, w.Value));
            return r;
        }

        // ------------------------------------------------------------------ restore

        /// <summary>The H2EK folder from --h2ek, or null with an error printed (a drive root is refused: finding 23).</summary>
        private static string RootFrom(string arg)
        {
            string root = ShellPaths.NormalizeRoot(arg);      // X1: a drive root stays "D:\" (these commands never start gpu_bake)
            if (!Directory.Exists(Path.Combine(root, "tags"))) { Console.Error.WriteLine("not an H2EK folder (no tags\\): " + root); return null; }
            return root;
        }

        private static int Restore(string[] args, int start)
        {
            var a = ParseFor(args, start + 1, new[] { "--h2ek", "--scenario", "--bsp", "--from" }, new[] { "--list", "--undo-last-install", "--recover", "--dry-run" });
            string root = a.Get("--h2ek"), scen = a.Get("--scenario"), bsp = a.Get("--bsp"), from = a.Get("--from");
            bool list = a.Has("--list"), undo = a.Has("--undo-last-install"), recover = a.Has("--recover"), dry = a.Has("--dry-run");
            if (string.IsNullOrWhiteSpace(root)) a.Errors.Add("--h2ek DIR is required");
            if (!recover && (string.IsNullOrWhiteSpace(scen) || string.IsNullOrWhiteSpace(bsp))) a.Errors.Add("--scenario and --bsp are required (or --recover)");
            if ((list ? 1 : 0) + (undo ? 1 : 0) + (recover ? 1 : 0) + (from != null ? 1 : 0) > 1) a.Errors.Add("--list, --from, --undo-last-install and --recover exclude each other");
            var host = AppHost.Create(HostConfigFrom(a));
            int ae = ArgErrors(a);
            if (ae >= 0) return ae;
            root = RootFrom(root);
            if (root == null) return ExitRefused;
            string work = ShellPaths.WorkOf(root);

            // review fix (findings 1 + 2): nothing restores while a bake runs on this H2EK or a live holder has the GPU lock --
            // checked BEFORE --recover too (the old order acted on a running bake's marker); the action holds the lock throughout
            string what = recover ? "the recovery restore" : undo ? "undo last install" : "restore previous lightmap";
            if (!list && !dry)
            {
                string why = TagWriteGate.Blocked(work, what);
                if (why != null) { Console.Error.WriteLine("refused: " + why); return ExitRefused; }
            }
            if (recover) return Recover(host, root, work, dry);

            string rel = BakeOptions.NormalizeScenario(root, scen);
            if (rel == null) { Console.Error.WriteLine("the scenario is not a path inside " + root + "\\tags: " + scen); return ExitRefused; }
            rel = BakeOptions.CanonicalScenario(root, rel) ?? rel;
            var set = TagSet.For(root, rel, BakeOptions.CanonicalBsp(TagSet.For(root, rel, bsp).TagDir, bsp) ?? bsp);

            if (undo)
            {
                var last = LastInstall(work, rel, set.Bsp);
                if (last == null) { Console.Out.WriteLine("no install of " + rel + " / " + bsp + " by this app is recorded (runs\\*\\status.json installBackupDir, written after the install ran)"); return ExitRefused; }
                Console.Out.WriteLine("undo the install of run " + last.RunTag + ": lmw_install restore --backup-dir " + last.InstallBackupDir + " --target-dir " + set.TagDir);
                if (dry) return ExitOk;
                if (!host.HasPayload) { Console.Error.WriteLine(host.PayloadError); return ExitRefused; }
                host.Installer.StartupEnsure(root);
                var rt = host.Resolve(root);
                var env = BakeEnv.Build(rt);
                InstallResult rr;
                try
                {
                    using (TagWriteGate.Enter(work, what, rel))
                        rr = TagInstaller.Restore(new TagRestoreRequest
                        {
                            PyExe = rt.PyExe, LmwInstallPy = rt.LmwInstallPy, Root = root, Work = work, BackupDir = last.InstallBackupDir, TargetDir = set.TagDir,
                            Marker = last.Marker != null && File.Exists(last.Marker) ? last.Marker : null, Env = env,
                        });
                }
                catch (SafetyException e) { Console.Error.WriteLine("refused: " + e.Message); return ExitRefused; }
                foreach (var l in rr.Lines) Console.Out.WriteLine("  " + l);
                Console.Out.WriteLine("RESULT " + rr.Outcome + ": " + rr.Message);
                return rr.Outcome == InstallOutcome.Installed ? ExitOk : rr.Outcome == InstallOutcome.Refused ? ExitRefused : ExitFailed;
            }

            var cands = TagRestore.Candidates(work, set);
            if (list)
            {
                if (cands.Count == 0) Console.Out.WriteLine("no _TAGBAK_ui backup of " + set.Prefix + " yet");
                var live = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var pick = TagRestore.Newest(work, set);
                foreach (var c in cands)
                    Console.Out.WriteLine(c.Describe() + (TagRestore.IsNoOp(set, c, live) ? "   (= the live set: nothing to restore)" : "")
                                          + (pick != null && pick.Dir == c.Dir ? "   <- the default" : "") + "   [" + string.Join(", ", c.Files.Select(f => f.Key)) + "]");
                return ExitOk;
            }
            RestoreCandidate chosen;
            if (from != null)
            {
                chosen = TagRestore.ByName(work, set, from.Trim());
                if (chosen == null) { Console.Error.WriteLine("no backup named '" + from + "' for " + set.Prefix + " (--list shows them)"); return ExitRefused; }
            }
            else
            {
                chosen = TagRestore.Newest(work, set);
                if (chosen == null)
                {
                    Console.Out.WriteLine("RESULT NothingToRestore: " + (cands.Count == 0 ? "no _TAGBAK_ui backup of " + set.Prefix + " exists yet" : "every backup of " + set.Prefix + " equals the live set (--list shows them)"));
                    return ExitRefused;
                }
            }
            Console.Out.WriteLine("restore " + chosen.Dir + " -> " + set.TagDir + " (" + string.Join(", ", chosen.Files.Select(f => f.Key)) + ")");
            if (!chosen.Verified) Console.Out.WriteLine("WARNING: " + chosen.Name + " is a legacy backup without recorded md5s: it is restored as found (NOT VERIFIED)");
            if (dry) return ExitOk;
            RestoreResult res;
            try
            {
                using (var lease = TagWriteGate.Enter(work, what, rel))
                    res = TagRestore.Restore(work, set, chosen, DateTime.Now, lease.LockContent);
            }
            catch (SafetyException e) { Console.Error.WriteLine("refused: " + e.Message); return ExitRefused; }
            Console.Out.WriteLine("RESULT " + res.Outcome + ": " + res.Message);
            return res.Outcome == RestoreOutcome.Restored ? ExitOk : res.Outcome == RestoreOutcome.Failed ? ExitFailed : ExitRefused;
        }

        /// <summary>
        /// The newest run of this map whose status.json records an install backup that still exists AND that install really
        /// happened in that run (review fix, finding 4): status.json names the backup only once the install ran, and the backup's
        /// _install_manifest.json 'made' time (or, for the tool write-back's flat copy, its files' creation time) is at or after
        /// the run's start -- the shared OUT\tag_backup_before_writeback of an older install never matches a later run.
        /// </summary>
        public static RunStatus LastInstall(string work, string scenarioRel, string bsp)
        {
            string runs = RunFolder.RunsDir(work);
            if (!Directory.Exists(runs)) return null;
            return Directory.GetDirectories(runs).Select(d => { try { return RunStatus.Load(d); } catch (Exception) { return null; } })
                .Where(s => s != null && string.Equals(s.Scenario, scenarioRel, StringComparison.OrdinalIgnoreCase) && string.Equals(s.Bsp, bsp, StringComparison.OrdinalIgnoreCase)
                            && s.InstallBackupDir != null && Directory.Exists(s.InstallBackupDir) && InstalledSince(s.InstallBackupDir, s.StartedUtc))
                .OrderByDescending(s => s.StartedUtc).FirstOrDefault();
        }

        public static bool InstalledSince(string backupDir, DateTime startedUtc)
        {
            var startLocal = startedUtc.ToLocalTime();
            var floor = new DateTime(startLocal.Year, startLocal.Month, startLocal.Day, startLocal.Hour, startLocal.Minute, startLocal.Second, DateTimeKind.Local);
            try
            {
                var man = Json.ReadObjFile(Path.Combine(backupDir, "_install_manifest.json"));
                DateTime made;
                if (man != null && DateTime.TryParseExact(man.Str("made") ?? "", "yyyyMMdd_HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out made))
                    return made >= floor;
            }
            catch (Exception) { }
            // the tool write-back's backup: a flat copy made by that write-back (Copy-Item creates the files)
            var files = Directory.GetFiles(backupDir).Where(f => !Path.GetFileName(f).StartsWith("_", StringComparison.Ordinal) && Path.GetFileName(f).IndexOf(".older_", StringComparison.OrdinalIgnoreCase) < 0).ToList();
            return files.Count > 0 && files.All(f => File.GetCreationTimeUtc(f) >= floor.ToUniversalTime());
        }

        private static int Recover(AppHost host, string root, string work, bool dry)
        {
            var items = StartupRecovery.Scan(work);
            if (items.Count == 0) { Console.Out.WriteLine("nothing to recover on " + work); return ExitOk; }
            ResolvedRuntime rt = null;
            ChildEnvironment env = null;
            int bad = 0;
            foreach (var it in items)
            {
                Console.Out.WriteLine(it.ToString());
                if (dry) continue;
                if (it.InUse) { Console.Out.WriteLine("  left alone: it belongs to a bake that is still running (" + it.InUseWhy + ")"); bad++; continue; }
                switch (it.Kind)
                {
                    case RecoveryKind.InterruptedRun: StartupRecovery.MarkInterrupted(work, it); Console.Out.WriteLine("  marked INTERRUPTED"); break;
                    case RecoveryKind.StaleOwnLock: Console.Out.WriteLine(StartupRecovery.ReleaseStaleOwnLock(work) ? "  released" : "  left (it changed)"); break;
                    case RecoveryKind.InstallMarker:
                        {
                            if (!host.HasPayload) { Console.Error.WriteLine(host.PayloadError); return ExitRefused; }
                            if (it.Unparsed) { Console.Out.WriteLine("  the marker cannot be read: restore by hand"); bad++; break; }
                            if (rt == null) { host.Installer.StartupEnsure(root); rt = host.Resolve(root); env = BakeEnv.Build(rt); }
                            InstallResult rr;
                            try
                            {
                                using (TagWriteGate.Enter(work, "the recovery restore"))
                                {
                                    var req = StartupRecovery.RestoreRequestFor(it, root, work);
                                    req.PyExe = rt.PyExe; req.LmwInstallPy = rt.LmwInstallPy; req.Env = env;
                                    rr = TagInstaller.Restore(req);
                                }
                            }
                            catch (SafetyException e) { Console.Out.WriteLine("  refused: " + e.Message); bad++; break; }
                            foreach (var l in rr.Lines) Console.Out.WriteLine("  " + l);
                            Console.Out.WriteLine("  " + rr.Outcome + ": " + rr.Message);
                            if (rr.Outcome != InstallOutcome.Installed) bad++;
                            break;
                        }
                    default:
                        {
                            // R1 fix (V6 finding K2): FIRST check whether the tool write-back changed anything at all -- killed
                            // before the tool saved, the live set still equals the copy gpu_bake made before [4]; then the marker
                            // is set aside (.verified_<ts>) and nothing is restored (Newest would otherwise pick an OLDER backup)
                            StartupRecovery.UnchangedResult un;
                            try
                            {
                                using (TagWriteGate.Enter(work, "the recovery check"))
                                    un = StartupRecovery.ClearToolMarkerIfUnchanged(work, root, it, DateTime.Now);
                            }
                            catch (SafetyException e) { Console.Out.WriteLine("  refused: " + e.Message); bad++; break; }
                            if (un.Cleared) { Console.Out.WriteLine("  verified unchanged: " + un.Message); break; }
                            Console.Out.WriteLine("  not unchanged: " + un.Message);
                            // review fix (finding 6): the tool write-back's text marker names the set: restore that set's newest
                            // differing _TAGBAK_ui backup (TagRestore renames the marker .restored_<ts> once the whole set is back)
                            var set = StartupRecovery.SetFor(it, root);
                            var c = set == null ? null : TagRestore.Newest(work, set);
                            if (set == null || c == null)
                            {
                                Console.Out.WriteLine("  -> " + (set == null ? "the marker does not name a lightmap set this app can find" : "no differing _TAGBAK_ui backup of " + set.Prefix)
                                                      + ": restore by hand, or --cli restore --h2ek \"" + root + "\" --scenario S --bsp B --list / --from NAME");
                                bad++;
                                break;
                            }
                            Console.Out.WriteLine("  restoring " + set.Prefix + " from " + c.Dir + (c.Verified ? "" : " (a legacy backup: NOT VERIFIED)"));
                            RestoreResult res;
                            try
                            {
                                using (var lease = TagWriteGate.Enter(work, "the recovery restore", set.ScenarioRel))
                                    res = TagRestore.Restore(work, set, c, DateTime.Now, lease.LockContent);
                            }
                            catch (SafetyException e) { Console.Out.WriteLine("  refused: " + e.Message); bad++; break; }
                            Console.Out.WriteLine("  " + res.Outcome + ": " + res.Message);
                            if (res.Outcome != RestoreOutcome.Restored) bad++;
                            break;
                        }
                }
            }
            return bad == 0 ? ExitOk : ExitFailed;
        }

        // ------------------------------------------------------------------ cleanup-alias (review fix, finding 12)

        /// <summary>
        /// Removes the DLL-slot alias junction(s) H2GLM\&lt;k6&gt; (in %LOCALAPPDATA% or on the volume root) that point at this
        /// H2EK's work folder -- RemoveDirectory on the junction ONLY (SlotAlias.RemoveAlias), never anything behind it. The
        /// work folder holds junctions into the live tags, so a recursive delete through the alias would reach them; delete the
        /// alias only with this verb or Explorer. The next bake recreates it when it is needed.
        /// </summary>
        private static int CleanupAlias(string[] args, int start)
        {
            var a = ParseFor(args, start + 1, new[] { "--h2ek" }, new[] { "--dry-run" });
            string root = a.Get("--h2ek");
            bool dry = a.Has("--dry-run");
            if (string.IsNullOrWhiteSpace(root)) a.Errors.Add("--h2ek DIR is required");
            var host = AppHost.Create(HostConfigFrom(a));
            int ae = ArgErrors(a);
            if (ae >= 0) return ae;
            root = RootFrom(root);
            if (root == null) return ExitRefused;
            string work = ShellPaths.WorkOf(root);
            string lad = host.Paths.AliasLocalAppData ?? host.Paths.LocalAppData;
            // 0.6.8: the slot alias names the folder of the workers: WORK (0.6.7) or WORK\Temp (safe to delete) (0.6.8); both are looked for
            var dirs = new List<KeyValuePair<string, string>>();
            foreach (var tgt in new[] { work, ShellPaths.TempOf(work) })
            {
                string k6 = DllSlots.SlotAliasPlanner.Key6(tgt);
                if (!string.IsNullOrEmpty(lad)) dirs.Add(new KeyValuePair<string, string>(Path.Combine(lad, DllSlots.SlotAliasPlanner.AliasFolderName, k6), tgt));
                dirs.Add(new KeyValuePair<string, string>(Path.Combine(host.Paths.AliasVolumeRoot ?? Path.GetPathRoot(work), DllSlots.SlotAliasPlanner.AliasFolderName, k6), tgt));
            }
            int removed = 0, found = 0;
            foreach (var dt in dirs)
            {
                string d = dt.Key, want = dt.Value;
                string target;
                if (!DllSlots.Junction.PathExists(d)) continue;
                if (!DllSlots.Junction.TryGetTarget(d, out target)) { Console.Out.WriteLine(d + ": not a junction -- left untouched"); continue; }
                if (!DllSlots.Junction.SamePathText(target, want)) { Console.Out.WriteLine(d + ": a junction to " + target + ", not this work folder -- left untouched"); continue; }
                found++;
                if (dry) { Console.Out.WriteLine("would remove the alias " + d + " -> " + target); continue; }
                try
                {
                    using (TagWriteGate.Enter(work, "removing the alias"))
                        DllSlots.SlotAlias.RemoveAlias(d, want);
                    removed++;
                    Console.Out.WriteLine("removed the alias " + d + " (the link only; " + want + " is untouched)");
                }
                catch (SafetyException e) { Console.Error.WriteLine("refused: " + e.Message); return ExitRefused; }
            }
            if (found == 0) Console.Out.WriteLine("no alias of " + work + " or its temporary folder exists (" + string.Join("; ", dirs.Select(x => x.Key)) + ")");
            Console.Out.WriteLine("RESULT " + (dry ? "DRY RUN" : "OK") + ": " + (dry ? found : removed) + " alias(es)");
            return ExitOk;
        }

        // ------------------------------------------------------------------ cleanup (0.6.8 bounded temp)

        /// <summary>--cli cleanup --h2ek DIR [--dry-run] [--legacy] [--json]: Clean now (Temp), or the opt-in removal of the folders earlier versions
        /// left (listed first, exactly). Refused while a bake runs (TagWriteGate). Exit 0 done, 2 refused, 3 something could not be removed.</summary>
        private static int Cleanup(string[] args, int start)
        {
            var a = ParseFor(args, start + 1, new[] { "--h2ek" }, new[] { "--dry-run", "--legacy", "--json" });
            string root = a.Get("--h2ek");
            bool dry = a.Has("--dry-run"), legacy = a.Has("--legacy"), json = a.Has("--json");
            if (string.IsNullOrWhiteSpace(root)) a.Errors.Add("--h2ek DIR is required");
            var host = AppHost.Create(HostConfigFrom(a));
            int ae = ArgErrors(a);
            if (ae >= 0) return ae;
            root = RootFrom(root);
            if (root == null) return ExitRefused;
            string work = ShellPaths.WorkOf(root);
            var lines = new List<string>();
            var doc = new JObj().Add("schema", "h2lm-cleanup/1").Add("root", root).Add("work", work).Add("temp", ShellPaths.TempOf(work)).Add("dryRun", dry).Add("legacy", legacy);
            if (!dry)
            {
                string why = TagWriteGate.Blocked(work, legacy ? "removing the earlier versions' folders" : "cleaning the temporary folder");
                if (why != null) { Console.Error.WriteLine("REFUSED: " + why); return ExitRefused; }
            }
            JanitorReport rep;
            if (legacy)
            {
                var items = TempJanitor.ListLegacy(work, host.HasPayload ? host.Installer : null, root);
                lines.Add(items.Count == 0 ? "no folders of earlier versions were found in " + work : "folders of earlier versions (" + items.Count + ", " + JanitorReport.Gb(items.Sum(i => i.Bytes)) + "):");
                foreach (var it in items) lines.Add("  " + it);
                doc.Add("items", items.Select(i => (object)new JObj().Add("path", i.Path).Add("kind", i.Kind).Add("bytes", i.Bytes).Add("why", i.Why)).ToList());
                if (dry || items.Count == 0) { lines.Add("RESULT " + (dry ? "DRY RUN" : "OK") + ": nothing was deleted"); return Emit(json, doc.Add("ok", true), lines, ExitOk); }
                using (TagWriteGate.Enter(work, "removing the earlier versions' folders"))
                    rep = TempJanitor.RemoveLegacy(work, items, host.HasPayload ? host.Installer : null, root);
            }
            else
            {
                lines.Add("temporary folder " + ShellPaths.TempOf(work) + ": " + JanitorReport.Gb(TempJanitor.TempSize(work)));
                if (dry) rep = TempJanitor.CleanNow(work, true);
                else using (TagWriteGate.Enter(work, "cleaning the temporary folder")) rep = TempJanitor.CleanNow(work);
            }
            foreach (var l in rep.Lines) lines.Add("  " + l);
            lines.Add("RESULT " + (dry ? "DRY RUN" : rep.Problems.Count == 0 ? "OK" : "PROBLEMS") + ": " + rep);
            doc.Add("lines", rep.Lines.Cast<object>().ToList()).Add("problems", rep.Problems.Cast<object>().ToList()).Add("freedBytes", rep.FreedBytes).Add("ok", rep.Problems.Count == 0);
            return Emit(json, doc, lines, rep.Problems.Count == 0 ? ExitOk : ExitFailed);
        }

        /// <summary>0.6.8: the start-up sweep before a CLI bake (the window runs it when an H2EK is picked). Never fails the bake.</summary>
        private static void CliSweep(AppHost host, string rootArg, TextWriter info)
        {
            try
            {
                if (!host.HasPayload || string.IsNullOrWhiteSpace(rootArg)) return;
                string work = ShellPaths.WorkOf(ShellPaths.NormalizeRoot(rootArg));
                if (!Directory.Exists(work)) return;
                var rep = TempJanitor.Sweep(work, TempSettings.From(host.LoadSettings()), null, null, host.Manifest.FarmsInTemp);
                if (rep.Skipped) { info.WriteLine("temp: start-up sweep skipped: " + rep.SkipReason); return; }
                foreach (var l in rep.Lines) info.WriteLine("temp: " + l);
            }
            catch (Exception e) { info.WriteLine("temp: the start-up sweep failed: " + e.Message); }
        }

        // ------------------------------------------------------------------ scan-scenery-fix (SF1)

        /// <summary>--cli scan-scenery-fix --h2ek DIR [--scenario S]: the "Scan and Build Scenery Fix Dependencies" action. Without
        /// --scenario every render_model under DIR\tags is scanned; missing models are added to DIR\SceneryFixDependencies.db
        /// (timestamped backup of the old file, append-only). Exit 0 done, 2 refused, 3 the scan did not complete.</summary>
        private static int ScanSceneryFix(string[] args, int start)
        {
            var a = ParseFor(args, start + 1, new[] { "--h2ek", "--scenario" }, new string[0]);
            string root = a.Get("--h2ek"), scen = a.Get("--scenario");
            if (string.IsNullOrWhiteSpace(root)) a.Errors.Add("--h2ek DIR is required");
            var host = AppHost.Create(HostConfigFrom(a));
            int ae = ArgErrors(a);
            if (ae >= 0) return ae;
            if (!host.HasPayload) { Console.Error.WriteLine("REFUSED: " + (host.PayloadError ?? "no payload")); return ExitRefused; }
            root = RootFrom(root);
            if (root == null) return ExitRefused;
            string work = ShellPaths.WorkOf(root);
            string why = TagWriteGate.Blocked(work, "the scenery fix scan");
            if (why != null) { Console.Error.WriteLine("REFUSED: " + why); return ExitRefused; }
            ResolvedRuntime rt;
            try
            {
                var q = host.Installer.StartupEnsure(root);
                if (!q.Ok) { Console.Error.WriteLine("REFUSED: the runtime could not be prepared: " + q); return ExitRefused; }
                rt = host.Resolve(root);
            }
            catch (Exception e) when (e is IOException || e is InvalidDataException || e is UnauthorizedAccessException)
            { Console.Error.WriteLine("REFUSED: the runtime could not be prepared: " + e.Message); return ExitRefused; }
            if (rt.ScanSceneryPy == null) { Console.Error.WriteLine("REFUSED: this payload has no scan_scenery_bounds.py"); return ExitRefused; }
            var env = BakeEnv.Build(rt);
            SceneryScanResult r;
            using (TagWriteGate.Enter(work, "the scenery fix scan"))
            {
                r = SceneryFixDeps.Run(rt.PyExe, rt.ScanSceneryPy, root, scen, rt.Work, env,
                                       string.IsNullOrEmpty(scen) ? SceneryFixDeps.FullScanTimeoutMs : SceneryFixDeps.ScenarioScanTimeoutMs,
                                       Path.Combine(ShellPaths.StandaloneOf(rt.Work), "scenery_fix_last_scan.json"));
            }
            foreach (var l in SceneryFixDeps.Summarize(r)) Console.Out.WriteLine(l);
            Console.Out.WriteLine("RESULT " + (r.Ran ? "OK" : "FAILED") + ": " + r.Models + " model(s), " + r.Added.Count + " added, " + r.Updated.Count + " updated, " + r.Conflicts.Count + " conflict(s)" + (r.SkyExcluded.Count > 0 ? ", " + r.SkyExcluded.Count + " sky model(s) skipped" : ""));
            return r.Ran ? ExitOk : ExitFailed;
        }

        // ------------------------------------------------------------------ doctor

        private static int Doctor(string[] args, int start)
        {
            var a = ParseFor(args, start + 1, new[] { "--h2ek" }, new[] { "--json", "--repair", "--no-gpu", "--no-extract" });
            var host = AppHost.Create(HostConfigFrom(a));
            string root = a.Get("--h2ek");
            bool json = a.Has("--json"), repair = a.Has("--repair"), noGpu = a.Has("--no-gpu"), noExtract = a.Has("--no-extract");
            int ae = ArgErrors(a);
            if (ae >= 0) return ae;
            var doc = new JObj().Add("schema", "h2lm-doctor/1").Add("exe", AppHost.ExeVersion).Add("appVersion", host.AppVersion)
                                .Add("payload", host.HasPayload ? host.Source.Describe : null).Add("payloadError", host.PayloadError)
                                .Add("customEnabled", host.CustomAvailable).Add("customGuarded", host.HasGuardedCustomEngine).Add("customStatus", "experimental")
                                .Add("localAppData", host.Paths.AppDir);
            var lines = new List<string>
            {
                "H2 GPU Lightmapper " + host.AppVersion + " (exe " + AppHost.ExeVersion + ")",
                "  payload: " + (host.HasPayload ? host.Source.Describe : "NONE -- " + host.PayloadError),
                "  per-user folder: " + host.Paths.AppDir,
                "  Custom quality: " + (host.CustomAvailable ? "Experimental (" + (host.HasGuardedCustomEngine ? "guarded engine" : "UNGUARDED, dev") + ")" : "not available: this payload has no guarded Custom engine"),
            };
            bool ok = host.HasPayload;
            if (root == null)
            {
                var st = host.LoadSettings();
                var cands = H2ekDiscovery.Discover(new DiscoveryOptions { Remembered = st.Roots });
                lines.Add("  H2EK folders found: " + cands.Count);
                foreach (var c in cands) lines.Add("    " + c.Root + "   (" + c.Source + ": " + c.Label + (c.HasToolFast ? "" : "; no tool_fast.exe") + ")");
                doc.Add("roots", cands.Select(c => (object)new JObj().Add("root", c.Root).Add("source", c.Source.ToString()).Add("label", c.Label).Add("toolFast", c.HasToolFast)).ToList());
                return Emit(json, doc, lines, ok ? ExitOk : ExitRefused);
            }
            string fullRoot = Path.GetFullPath(root.Trim().Trim('"'));
            string drvWhy = null;
            bool drvRoot = ShellPaths.IsDriveRoot(fullRoot);
            bool drvOk = drvRoot && host.HasPayload && host.DriveRootEnabled(out drvWhy);       // X1: only a payload with the P1b gpu_bake
            if (drvRoot && !drvOk) { lines.Add("  " + ShellPaths.DriveRootMessage + " (" + fullRoot + ")" + (drvWhy != null ? ": " + drvWhy : "")); doc.Add("root", fullRoot).Add("ok", false); return Emit(json, doc, lines, ExitRefused); }
            root = ShellPaths.NormalizeRoot(fullRoot);
            string work = ShellPaths.WorkOf(root);
            doc.Add("root", root).Add("work", work);
            lines.Add("  root: " + root);
            ResolvedRuntime rt = null;
            ChildEnvironment env = null;
            if (host.HasPayload && !noExtract)
            {
                try
                {
                    var q = host.Installer.StartupEnsure(root);
                    lines.Add("  runtime quick check: " + (q.Ok ? "ok" : q.ToString()));
                    if (repair)
                    {
                        // review fix (finding 2): never rewrite the runtime under a running bake
                        string why = TagWriteGate.Blocked(work, "repairing the runtime");
                        if (why != null) { lines.Add("  repair: refused -- " + why); ok = false; }
                        else
                        {
                            CheckReport r;
                            using (TagWriteGate.Enter(work, "repairing the runtime")) r = host.Installer.RepairEverything(root);
                            lines.Add("  repair (full md5 of everything): " + (r.Ok ? "ok" : r.ToString()));
                            ok &= r.Ok;
                        }
                    }
                    ok &= q.Ok;
                    doc.Add("runtimeOk", q.Ok);
                    rt = host.Resolve(root);
                    env = BakeEnv.Build(rt);
                }
                catch (Exception e) { ok = false; lines.Add("  runtime: FAILED: " + e.Message); doc.Add("runtimeError", e.Message); }
            }
            var inst = host.HasPayload ? host.Manifest.InstComponent : null;
            var pf = PreflightChecks.Run(root, new PreflightOptions
            {
                ProbeWrite = true, RunToolSmoke = true, InstDirName = inst == null ? null : inst.DirName, InstMaxPathLen = inst == null ? 0 : inst.MaxPathLen,
                AliasLocalAppData = host.Paths.AliasLocalAppData, AliasVolumeRoot = host.Paths.AliasVolumeRoot, AllowDriveRoot = drvOk,
                FarmsInTemp = host.HasPayload && host.Manifest.FarmsInTemp,
                GpuCheckExe = !noGpu && rt != null ? rt.GpuCheckExe : null,
                GpuCheckPlainExe = !noGpu && rt != null && inst != null ? InstLayout.FindByName(inst, rt.InstDir, InstLayout.GpuCheckPlain) : null,
                CompatEngine = host.HasPayload && host.EngineHasCompat(BakeOptions.Defaults()),      // the default bake's engine (Super, no AO): does it have Compatibility mode (DF64)?
            });
            foreach (var it in pf.Items) lines.Add("  " + it);
            ok &= pf.Ok;
            doc.Add("preflight", Json.ParseObj(pf.ToJson()));
            if (Directory.Exists(work))
            {
                var rec = StartupRecovery.Scan(work);
                foreach (var it in rec) lines.Add("  RECOVERY " + it);
                doc.Add("recovery", rec.Select(it => (object)new JObj().Add("kind", it.Kind.ToString()).Add("message", it.Message).Add("path", it.Path).Add("inUse", it.InUse).Add("inUseWhy", it.InUseWhy)).ToList());
                var k = CurrentRun.Inspect(work, out CurrentRun cr);
                lines.Add("  current run: " + k + (cr != null ? " " + cr.RunTag : ""));
                doc.Add("currentRun", k.ToString());
                var li = GpuLock.Inspect(GpuLock.PathFor(work));
                lines.Add("  GPU lock: " + (li.Exists ? "held: " + li.Content : "free"));
                doc.Add("gpuLock", li.Exists ? li.Content : null);
                // 0.6.8 bounded temp: the two sides of the work folder
                long tempB = TempJanitor.TempSize(work);
                long keepB = 0;
                foreach (var kd in new[] { ShellPaths.StandaloneOf(work), TagBackup.UiRoot(work), Path.Combine(work, "_TAGBAK_auto"), ShellPaths.InstParentOf(work) }) keepB += SafeFs.DirSize(kd);
                var ts = TempSettings.From(host.LoadSettings());
                lines.Add("  temporary folder: " + ShellPaths.TempOf(work) + "  " + JanitorReport.Gb(tempB) + " (cap " + ts.CapGB + " GB, " + ts.KeepCaptures + " capture(s) kept for reuse; safe to delete)");
                lines.Add("  kept files (run logs, backups, runtime): " + JanitorReport.Gb(keepB));
                var leg = TempJanitor.ListLegacy(work, null, null, false);
                if (leg.Count > 0) lines.Add("  folders of earlier versions: " + leg.Count + " (--cli cleanup --h2ek \"" + root + "\" --legacy --dry-run lists them)");
                doc.Add("tempBytes", tempB).Add("keepBytes", keepB).Add("tempCapGB", (long)ts.CapGB).Add("keepCaptures", (long)ts.KeepCaptures).Add("legacyItems", (long)leg.Count);
            }
            doc.Add("ok", ok);
            lines.Add("RESULT " + (ok ? "OK" : "PROBLEMS FOUND"));
            return Emit(json, doc, lines, ok ? ExitOk : ExitRefused);
        }

        private static int Emit(bool json, JObj doc, List<string> lines, int code)
        {
            if (json) Console.Out.WriteLine(Json.Write(doc, true));
            else foreach (var l in lines) Console.Out.WriteLine(l);
            return code;
        }

        // ------------------------------------------------------------------ cancel / status

        private static string RootArg(CliArgs a)
        {
            string root = a.Get("--h2ek");
            if (string.IsNullOrWhiteSpace(root)) { a.Errors.Add("--h2ek DIR is required"); return null; }
            return ShellPaths.NormalizeRoot(root);
        }

        private static int Cancel(string[] args, int start)
        {
            var a = ParseFor(args, start + 1, new[] { "--h2ek" }, new string[0]);
            string root = RootArg(a);
            int ae = ArgErrors(a);
            if (ae >= 0) return ae;
            var cur = CurrentRun.Read(ShellPaths.WorkOf(root));
            if (cur == null || cur.RunDir == null || !Directory.Exists(cur.RunDir)) { Console.Out.WriteLine("no bake is running on " + root); return ExitRefused; }
            SafeFs.WriteAllTextAtomic(Path.Combine(cur.RunDir, BakeSession.CancelRequestFile),
                "cancel requested " + DateTime.Now.ToString("s", CultureInfo.InvariantCulture) + " by pid " + ProcessInfo.CurrentPid + "\r\n");
            Console.Out.WriteLine("cancel requested for run " + cur.RunTag + " (a tag write in progress finishes first)");
            return ExitOk;
        }

        private static int Status(string[] args, int start)
        {
            var a = ParseFor(args, start + 1, new[] { "--h2ek" }, new string[0]);
            string root = RootArg(a);
            int ae = ArgErrors(a);
            if (ae >= 0) return ae;
            string work = ShellPaths.WorkOf(root);
            var k = CurrentRun.Inspect(work, out CurrentRun cur);
            Console.Out.WriteLine("current run: " + k + (cur != null ? " " + cur.RunTag + " (" + cur.RunDir + ")" : ""));
            if (cur != null && cur.RunDir != null && File.Exists(Path.Combine(cur.RunDir, "status.json")))
                Console.Out.WriteLine(Json.ReadAllTextShared(Path.Combine(cur.RunDir, "status.json")));
            return ExitOk;
        }
    }
}

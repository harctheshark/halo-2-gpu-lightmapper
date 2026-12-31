// S2.5 the bake options (FINAL_DESIGN section 4). The SAME object backs the GUI and the CLI, and it is never saved: every
// launch starts from these defaults (Super, Lightmap Standard, AO off at 1.0 / 0.5, create a new capture, install).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace H2GpuLightmapper.App
{
    /// <summary>Draft (1.7.0, "Draft Super") = a fast, fully path-traced bake (modern_pt.exe, DirectX ray tracing): not faithful to the 2004 tool. Super stays the exact tier.</summary>
    public enum Quality { Low, Super, Custom, Draft }

    /// <summary>Standard = lightmaps + light probes when the BSP has probe points (the default); Probes = light probes only;
    /// Lightmap = Lightmap Only: what `tool lightmaps` writes, so on a probe BSP its light probes are baked too (1.8.0; before, they kept values without bounced light).
    /// AoOnly (0.6.8 xc8) = no lighting is baked: the lightmap that is ALREADY in the tags (ours, the stock tool's or Bungie's) gets ambient occlusion added
    /// (capture for the geometry + the AO trace + ao_existing.py), then it is installed like any other bake (backup first).
    /// SeamStitch (1.5, EXPERIMENTAL) = no lighting is baked: the seams of the lightmap that is ALREADY in the tags are stitched (seam_stitch.py: no capture,
    /// no GPU), then it is installed like any other bake (backup first).</summary>
    public enum BakeMode { Standard, Probes, Lightmap, AoOnly, SeamStitch }

    /// <summary>What to do when AO was asked for but the bake fell back to the tool writer (no stage to apply AO to).</summary>
    public enum AoFallback { Stop, InstallWithoutAo }

    public sealed class BakeOptions
    {
        public const long PhotonsMin = 1000000, PhotonsMax = 100000000, PhotonsDefault = 50000000;
        public const int RaysMin = 1, RaysMax = 64, RaysDefault = 16;
        public const double AoStrengthMin = 0.01, AoStrengthMax = 2.0, AoStrengthDefault = 1.0;
        public const double AoExponentMin = 0.1, AoExponentMax = 8.0, AoExponentDefault = 0.5;
        /// <summary>Super's photon budget and secondary MC (the tool's super row: {4, 8, 0, 20000000, 0, 4.0, 0}).</summary>
        public const long SuperPhotons = 20000000;
        public const int SuperMc = 8;

        public string Root, ScenarioRel, Bsp;
        public Quality Quality = Quality.Super;
        public long Photons = PhotonsDefault;
        /// <summary>The tool's secondary Monte-Carlo samples (gpu_bake -MCSamples): rays per gather call = 2 * MC^2.</summary>
        public int Rays = RaysDefault;
        public BakeMode Mode = BakeMode.Standard;
        public bool Ao;
        public double AoStrength = AoStrengthDefault, AoExponent = AoExponentDefault;
        /// <summary>AO only: apply AO although the install record says this lightmap already has it (it would darken the same places twice). CLI --force / the window asks.</summary>
        public bool AoForce;
        public bool ReuseCapture;
        /// <summary>Advanced "Stage only (don't write tags)" / CLI --no-install.</summary>
        public bool StageOnly;
        /// <summary>Dev: a fixed worker (200-299) instead of the registry's.</summary>
        public int? Worker, ProbeWorker;
        /// <summary>Plücker + Scenery fixes: always on and not shown (dev CLI flag --dev-no-fixes turns them off).</summary>
        public bool Fixes = true;
        /// <summary>Reuse even when the tags fingerprint changed (the GUI asks; the CLI needs --yes).</summary>
        public bool AcceptChangedTags;
        /// <summary>Dev: reuse a capture that has no standalone record (a production / research capture, gate T2-B). gpu_bake's
        /// own -SkipCapture checks still run.</summary>
        public bool ReuseUnrecorded;
        public AoFallback AoFallback = AoFallback.Stop;
        /// <summary>Review fix (finding 9): installing without the light probes on a probe BSP (the map fell back to the tool
        /// writer) leaves the BSP's probes unbaked (wrong values); the CLI needs its own --probes-fallback install for that.</summary>
        public AoFallback ProbesFallback = AoFallback.Stop;
        /// <summary>X2 Advanced settings "Keep PC responsive - Slower Bakes!" / CLI --responsive: every gpu_bake the plan builds gets
        /// -Responsive (the engine splits its GPU work into short pieces; the lightmap is identical, the bake takes longer). Default off:
        /// the argv is then byte-identical to before this option existed. Not remembered between launches (like every bake option).</summary>
        public bool Responsive;
        /// <summary>r31 (dev) Advanced settings "Use the old capture path (slower)" / CLI --capture-path: no tags-only chain; the bake makes its capture with
        /// the 2004 tool exactly as 1.5.1 does. Off (the default) = the tags-only chain makes the capture's run folder from the tags and the bake program runs
        /// with -SkipCapture; when the chain refuses or fails, the bake falls back to the capture path by itself (one line in the log says why).</summary>
        public bool CapturePath;
        public const string CapturePathLabel = "Use the old capture path (slower)";
        public const string CapturePathTip = "Makes the capture with the 2004 tool, as version 1.5.1 did, instead of building it from your tags. The lightmap is the same; the bake takes longer. "
            + "Use it only if a bake from the tags gives you trouble.";
        /// <summary>r31 (dev) CLI --no-overlap: the bake program starts only after the whole tags-only chain is done (no overlap with chain steps 21-23).</summary>
        public bool NoOverlap;
        /// <summary>The tool's own per-vertex visibility gate (7 probes) for vertex-lit records: every gpu_bake that writes the tags gets -ExactVertexLighting.
        /// 1.8.0: simply how the app bakes; there is no window option. Off only with the dev switch --no-exact-vertex-lighting (A/B tests). Draft Super runs
        /// no such gate, so it does not matter there.</summary>
        public bool ExactVertexLighting = true;
        public const string ExactVertexLightingOffNote = "exact vertex lighting OFF (dev)";
        /// <summary>1.5 Advanced settings "Stitch lightmap seams (Experimental)" / CLI --stitch-seams: every gpu_bake that writes the tags gets -StitchSeams and
        /// the AO layer's stage (gpu_ao stage) gets --stitch-seams: the tag writer changes the texels next to lightmap seams (where two lightmap patches meet
        /// on a flat or gently curved surface) so both sides agree -- the hard straight lines a coarse lightmap shows there go away; shadows elsewhere keep
        /// their sharpness. Differs from the original tool on purpose. Default off: the argv is then byte-identical to before.</summary>
        public bool StitchSeams;
        public const string StitchSeamsSwitch = "StitchSeams";
        public const string StitchSeamsLabel = "Stitch lightmap seams (Experimental)";
        public const string StitchSeamsTip = "Removes the hard straight lines where two lightmap patches meet on a flat surface by evening out the texels along the seam. Not the original tool's output.";
        public const string StitchSeamsNote = "seam stitch on (EXPERIMENTAL: the texels next to lightmap seams are changed so both sides agree; not the original tool's output)";
        /// <summary>1.8.0 Advanced settings "Fewer lightmap seams (Experimental)" / CLI --low-seam-charts: the tags-only chain cuts the lightmap patches with our own
        /// charter (proto\lowseam.py) instead of the original tool's: far fewer patches, so far fewer places where a seam can show. It exists only in the chain, so a
        /// bake with it never falls back to the capture path or to the tool write-back (both use the tool's own patches): it stops instead and says so.
        /// Differs from the original tool on purpose. Default off: nothing changes.</summary>
        public bool LowSeamCharts;
        public const string LowSeamLabel = "Fewer lightmap seams (Experimental)";
        public const string LowSeamTip = "Cuts the map into fewer, larger lightmap patches than the original tool, so there are fewer seams. Not the original tool's layout, and big maps can need more lightmap pages. "
                                         + "To add AO later with \"AO only\", tick \"Reuse existing capture\".";
        public const string LowSeamNote = "fewer lightmap seams on (EXPERIMENTAL: our own lightmap patches instead of the original tool's)";
        public const string LowSeamNotMap = LowSeamLabel + " is not available when baking from a .map file";
        /// <summary>True when this bake makes a lightmap whose patches the option decides.</summary>
        public bool LowSeamApplies { get { return LowSeamCharts && (Mode == BakeMode.Standard || Mode == BakeMode.Lightmap); } }
        /// <summary>1.7.2 Advanced settings "Also Write P8 Pallets?" / CLI --write-p8 (default OFF): every engine process of the bake (every Process step of the
        /// plan, and the tool write-back fallback) gets H2LM_WRITE_P8=1 in its environment; the tag writer (lm_tagwriter, run by gpu_bake / gpu_ao stage /
        /// the Draft writer, which inherit the variable) then writes the exact 8-bit palette (P8) copy of the lightmap. Off: nothing is added and the tag
        /// writer writes a one-colour placeholder P8 (Sapien and MCC draw the truecolor lightmap and never read P8). An environment variable, not a gpu_bake
        /// argument: the bake program is not rebuilt for it. Not remembered between launches (like every bake option).</summary>
        public bool WriteP8;
        public const string WriteP8Label = "Also Write P8 Pallets?";
        public const string WriteP8EnvVar = "H2LM_WRITE_P8";
        public const string WriteP8Note = "P8 palettes written (" + WriteP8Label + ": the exact 8-bit palette copy of the lightmap; adds up to about a minute on big maps)";
        public const string WriteP8Tip = "Also writes the exact 8-bit palette (P8) copy of the lightmap. Sapien and MCC draw the truecolor lightmap and never read it (an original-Xbox leftover). "
            + "Off: a one-colour placeholder is written instead, which saves up to a minute per bake.";
        /// <summary>Advanced settings "Scenery Multi Permutation Fix (Experimental Improvement)" / CLI --scenery-permutation-fix: every gpu_bake the plan builds
        /// gets -SceneryOwnPermutationOnly (scenery that draws more than one shape from one tag: only the shape the game draws casts shadows, ground hidden
        /// inside scenery is filled from its surroundings, a variant's own pieces get lit). Differs from the 2004 tool on purpose. Default off: the argv is then
        /// byte-identical to before. ENGINE-GATED: only an engine whose bake program takes the parameter may be given it (see AppHost.SceneryPermutationFixWhy):
        /// the window greys the checkbox, the command line and the session refuse -- an unknown parameter is never passed to the bake program.
        /// The capture is made WITH the option (the engine records the tool's permutation pick in phase 1), so it is part of the capture identity.</summary>
        public bool SceneryPermutationFix;
        /// <summary>0.6.8 Advanced settings "Re-bake speedup" / CLI --rebake-hint (default OFF): every lightmap gpu_bake of a bake that REUSES its capture
        /// gets GPULM_SKY_HINT=1, so fullgpu places the photon-cast chain's round-0 windows at the previous bake's exact per-light offsets (the farm's
        /// skychain_hint.txt, kept by the post-bake slim). Placement only: the relay still verifies every photon, and the engine refuses a hint whose
        /// S_cast differs from this capture (it then bakes the normal way). A fresh capture never gets it (there is no previous bake of it).</summary>
        public bool RebakeHint;
        /// <summary>1.4.0: a Standard bake of a BSP with probe points bakes its light probes ON THE LIGHTMAP BAKE'S OWN CAPTURE: the lightmap capture is made
        /// with the probes' sky cube (GPULM_SKY_HI=1; the lightmap is identical with it), the lightmap gpu_bake gets -KeepLattice and the probe driver runs on the
        /// same worker folder with --skip-capture --reuse-lattice, so the probe pass no longer repeats the capture, the photon cast and the radiance-estimate
        /// lattice. ENGINE-GATED (AppHost.SingleCaptureProbesWhy): the bake program must declare both switches and the probe driver must carry the marker.
        /// This is the dev opt-out (CLI --probe-own-capture): the probe worker makes its own capture, as before 1.4.0.</summary>
        public bool ProbeOwnCapture;
        /// <summary>1.4.0 Advanced settings "Fill wide dark holes" / CLI --fill-wide-holes (default OFF): every lightmap gpu_bake gets -FillWideHoles 16. Texels whose
        /// samples all look like they are inside geometry get no light of their own; the original tool fills them from their lit neighbours in two passes and
        /// leaves a cluster wider than that black. With the option the engine goes on after those two passes: the holes still open are filled inward with the
        /// average of their filled neighbours, up to 16 more passes. NOT the original tool's rule (it leaves them black), so it is an opt-in.
        /// ENGINE-GATED (AppHost.FillWideHolesWhy): only an engine whose bake program names the parameter is given it.</summary>
        public bool FillWideHoles;
        public const string FillWideHolesParam = "FillWideHoles";
        public const int FillWideHolesPasses = 16;
        public const string FillWideHolesLabel = "Fill wide dark holes (goes beyond the original tool)";
        public const string FillWideHolesNote = "wide hole fill on (not the original tool's rule: it leaves these texels black)";
        public const string FillWideHolesNeedsEngine = "Needs a newer engine than this build carries.";
        public const string FillWideHolesTip = "Where every sample of a lightmap texel looks like it is inside geometry (creases, where two surfaces meet), the texel gets no light of its own. "
            + "The original tool fills such texels from their lit neighbours in two passes and leaves a wider patch black. Tick this to keep filling inward (up to 16 more passes, each "
            + "texel gets the average of its filled neighbours), which removes most remaining dark patches. It is not what the original tool does, so it is off by default. "
            + "Surfaces with no lit texel at all stay black either way.";
        public static readonly string[] SingleCaptureSwitches = { "KeepLattice", "ReuseLattice" };
        public const string SingleCaptureMarker = "REUSE_LATTICE_SUPPORT";
        public const string SkyHiEnvVar = "GPULM_SKY_HI";
        public const string SingleCaptureNote = "light probes are baked on the lightmap bake's own capture (one capture; the probe pass reuses its photon cast and lattice)";
        public const string RebakeHintEnvVar = "GPULM_SKY_HINT";
        public const string RebakeHintLabel = "Re-bake speedup: reuse the previous bake's cast offsets (same capture only)";
        public const string RebakeHintNote = "re-bake speedup on (GPULM_SKY_HINT=1: the previous bake's cast offsets of this capture)";
        public const string RebakeHintTip = "Only for 'Reuse existing capture' bakes: the photon cast starts where the previous bake of the same capture found each light, "
            + "so re-baking a big map can finish its cast sooner. The lightmap is the same either way; a capture that changed is detected and baked the normal way.";
        /// <summary>0.6.12 Advanced settings "Extra direct light samples" (the opt-in) + the Custom box "Direct light samples ×" / CLI --direct-samples N:
        /// every lightmap gpu_bake of a CUSTOM-quality bake gets GPULM_DIRECT_SAMPLE_MUL=N, so the engine runs each sun / sky-light pass and the surface-light
        /// class N times with different random seeds and averages them (the sampling grain of direct light falls with the square root of N; those passes
        /// take N times as long). Not the 2004 tool's noise pattern, hence opt-in. Off, another quality, or N = 1: nothing is set (the argv and the
        /// environment are exactly as before). Gather rays and the photon map are not affected.</summary>
        public bool DirectSamplesOptIn;
        public int DirectSamples = DirectSamplesDefault;
        /// <summary>True when the command line gave --direct-samples (it is then refused without --quality custom; the window's tick is not).</summary>
        public bool DirectSamplesGiven;
        public const int DirectSamplesMin = 1, DirectSamplesMax = 64, DirectSamplesDefault = 4;
        public const string DirectSamplesEnvVar = "GPULM_DIRECT_SAMPLE_MUL";
        public const string DirectSamplesLabel = "Extra direct light samples (opt-in; set the amount under Custom quality)";
        public const string DirectSamplesTip = "Shows a 'Direct light samples ×' box under Custom quality. Each sun, sky-light and surface-light pass then runs that many times with different "
            + "random numbers and the results are averaged, which smooths grain in direct light (×4 halves it). Those passes take that many times as long. "
            + "The result is the same lighting with less grain, but not the 2004 tool's exact noise pattern, so it is off unless you tick this. Gather rays are a separate setting.";
        public const string DirectSamplesBoxTip = "1 - 64 (default 4): how many times each sun, sky-light and surface-light pass runs. Grain in direct light falls with the square root (×4 = half, ×16 = a quarter).";
        public const string DirectSamplesNeedsCustom = "--direct-samples is only valid with --quality custom";
        /// <summary>The multiplier this bake's lightmap gpu_bake steps get (1 = nothing is set).</summary>
        public int DirectSamplesEffective { get { return DirectSamplesOptIn && Quality == Quality.Custom ? DirectSamples : 1; } }
        public string DirectSamplesNote { get { return string.Format(CultureInfo.InvariantCulture, "direct light samples ×{0} (opt-in: {1}={0}; sun, sky-light and surface-light passes averaged over {0} runs)", DirectSamples, DirectSamplesEnvVar); } }
        public const string SceneryPermutationFixSwitch = "SceneryOwnPermutationOnly";
        public const string SceneryPermutationFixNote = "scenery multi permutation fix on (experimental; differs from the 2004 tool on purpose)";
        public const string SceneryPermutationFixLabel = "Scenery Multi Permutation Fix (Experimental Improvement)";
        public const string SceneryPermutationFixNeedsEngine = "Needs engine 0.6.4 or newer.";
        public const string SceneryPermutationFixTip = "Fallback for scenery that draws more than one shape from one tag, e.g. a rock whose shape changes when you move it, or a lifepod placed with a named variant like 'crashed'. "
            + "Only the shape the game actually draws casts shadows, ground hidden inside scenery is filled from its surroundings, and a variant's own pieces get lit instead of rendering black. "
            + "Differs from the 2004 tool on purpose. Most maps never need this: giving each shape its own scenery tag avoids the problem.";
        /// <summary>CLI-ONLY testing override <c>--force-compat</c> (not in the window, not in Advanced settings): gives every gpu_bake / AO trace / light probe step
        /// <c>GPULM_COMPAT=1</c> so a GPU WITH FP64 runs the FP32-only Compatibility-mode (DF64) kernels. ENGINE-GATED: only an engine that validates
        /// GPULM_COMPAT (engine 0.6.4 or newer) may be given it (see AppHost.CompatEngineWhy); otherwise the bake is refused up front, dry runs too, and the
        /// variable is never passed. Compatibility mode itself is automatic (the engine picks it for a GPU without FP64) and has no option.</summary>
        public bool ForceCompat;
        public const string ForceCompatNote = "Compatibility mode (DF64) FORCED for testing (--force-compat: GPULM_COMPAT=1 on every GPU step)";
        public const string ForceCompatNeedsEngine = "Compatibility mode needs engine 0.6.4 or newer.";
        /// <summary>0.6.4 cross-folder BSP: the tags-relative path (no extension, backslashes) of the BSP tag when it lives in ANOTHER folder than the scenario
        /// (01b_spacestation -> scenarios\solo\01a_tutorial\01_bsp_1). Null = the BSP is beside the scenario (every pre-0.6.4 bake). <see cref="Bsp"/> stays the plain
        /// leaf name: that is what gpu_bake -Bsp takes (engine 0.6.4 resolves the real file from the scenario's structure_bsps block; the lightmap tags are
        /// still named and written in the SCENARIO's folder). Set by the window's BSP picker; the session also resolves it from the scenario when a command-line
        /// bake names a BSP that is not beside the scenario. ENGINE-GATED (see AppHost.CrossFolderBspWhy).</summary>
        public string BspRel;
        /// <summary>Bake parameters that only an engine with the cross-folder BSP resolution (dev_S, merged into engine 0.6.4) declares: -WriterOnly and
        /// -ToolOverlay come from the same patch as lmw_skeleton.py resolve-bsp, so an engine that has them resolves the BSP from the scenario.</summary>
        public static readonly string[] CrossFolderBspSwitches = { "WriterOnly", "ToolOverlay" };
        public const string CrossFolderBspNeedsEngine = "Baking a BSP from another folder needs engine 0.6.4 or newer.";
        /// <summary>0.6.5: the marker line (<c>SPLIT_BSP_SUPPORT = 1</c>) a payload's gpu_ao.py / gpu_lightprobes.py carries when it reads the BSP from the file the scenario's
        /// structure_bsps names. Without it (a 0.6.4 payload) AO and light probes stay refused for a BSP from another folder.</summary>
        public const string SplitBspMarker = "SPLIT_BSP_SUPPORT";
        public const string CrossFolderBspNoAoProbes = "this BSP lives in another folder than the scenario; ambient occlusion and light probes are not supported for it yet "
            + "(only the lightmap is): untick Ambient occlusion; a BSP with light probe points needs a build whose tools support it";
        public const string ResponsiveLabel ="Keep PC responsive - Slower Bakes!";
        public const string ResponsiveTip = "Splits the GPU work into short pieces so your desktop, videos and games stay smooth while it bakes. The lightmap is identical; the bake takes longer.";

        // ------------------------------------------------------------------------------------------------------------------ direct .map baking (milestone 2)
        /// <summary>The compiled .map to bake from (MCC Halo 2 cache built with the Halo 2 Editing Kit). Null = an ordinary scenario bake: every pre-existing bake,
        /// whose argv and plan must not change by even a byte. Non-null = <see cref="Pipeline.MapBakeSession"/>: the dependency subset of the map is read into a temporary
        /// work folder, baked there in a real-copy overlay root, and ONLY the lightmap and its bitmap are injected into a COPY of the map.</summary>
        public string MapPath;
        /// <summary>The output map (null = <c>&lt;input folder&gt;\&lt;name&gt;_gpulm.map</c>). Never the input.</summary>
        public string MapOut;
        /// <summary>Per sky: sky tag name (or its last part) -> a cube-map bitmap tag path, or "none" (leave the Cube Map Reference empty), or "auto" (the automatic
        /// match). A sky the map has that is not listed gets the preselected default (the automatic match, else none). Only meaningful with <see cref="MapPath"/>.</summary>
        public List<KeyValuePair<string, string>> SkyCubemaps = new List<KeyValuePair<string, string>>();
        public bool IsMapBake { get { return MapPath != null; } }
        public const string MapOutSuffix = "_gpulm", MapOutMccSuffix = "_gpulm_mcc";
        /// <summary>Milestone 3: the input map is a Vista map (cache v8). Set from the map's header by the window, the command line and the session (the session's reading is the one that counts).
        /// A Vista map is converted to MCC form, baked like an MCC map and, by <see cref="VistaOut"/>, converted back.</summary>
        public bool MapIsVista;
        /// <summary>Vista input only: convert the baked MCC result back to a Vista map (default yes = the window's checkbox "Convert result back to Vista", on). No = the MCC map is the result.
        /// <see cref="VistaOutGiven"/> is true when the user (CLI --vista-out) chose; giving it for a non-Vista map is refused.</summary>
        public bool VistaOut = true;
        public bool VistaOutGiven;
        public const string VistaOutNotVista = "--vista-out is for a Vista map only (this map is an MCC map, which is baked and written as an MCC map)";

        /// <summary>"&lt;input folder&gt;\&lt;name&gt;_gpulm.map" next to the input; <paramref name="mccIntermediate"/> (a Vista map whose result stays an MCC map): "&lt;name&gt;_gpulm_mcc.map".</summary>
        public static string DefaultMapOut(string mapPath, bool mccIntermediate = false)
        {
            string full = Path.GetFullPath(mapPath.Trim().Trim('"'));
            return Path.Combine(Path.GetDirectoryName(full), Path.GetFileNameWithoutExtension(full) + (mccIntermediate ? MapOutMccSuffix : MapOutSuffix) + ".map");
        }

        /// <summary>True when the result is an MCC map made from a Vista map (the user chose not to convert back).</summary>
        public bool ResultIsMccFromVista { get { return MapIsVista && !VistaOut; } }

        /// <summary>The output path this bake writes (the user's, else the default next to the input).</summary>
        public string MapOutPath { get { return string.IsNullOrWhiteSpace(MapOut) ? DefaultMapOut(MapPath, ResultIsMccFromVista) : Path.GetFullPath(MapOut.Trim().Trim('"')); } }

        // ------------------------------------------------------------------------------------------------------------------ Draft Super (1.7.0)
        public bool IsDraft { get { return Quality == Quality.Draft; } }
        public const string DraftLabel = "Draft Super";
        public const string DraftTip = "Fast path-traced preview bake. Not faithful to the original tool. Needs a DirectX ray tracing GPU (RTX 20-series / RX 6000 or newer)";
        public const string DraftNote = "Draft Super: a fast path-traced bake (modern_pt); NOT the original tool's lightmap";
        public const string DraftNeedsPayload = "Draft Super needs the path tracer (modern_pt.exe) of this version's tools, which is not installed here.";

        /// <summary>The options Draft Super cannot honour, one plain line each (empty = none). They are refused before anything is written; Draft never falls back to another path by itself.</summary>
        public List<string> DraftRefusals()
        {
            var r = new List<string>();
            if (!IsDraft) return r;
            const string P = "Draft Super: ";
            if (IsMapBake) r.Add(P + "baking from a .map is not available (use Super or Low).");
            if (Ao || Mode == BakeMode.AoOnly) r.Add(P + "ambient occlusion is not available (use Super or Low).");
            if (Mode == BakeMode.Probes || Mode == BakeMode.AoOnly || Mode == BakeMode.SeamStitch)
                r.Add(P + "it bakes the lightmap with its light probes: use Lightmap Standard or Lightmap Only (--mode standard or lightmap); Lightprobes-only, AO-only and seam-stitch-only are not available.");
            if (CapturePath) r.Add(P + "the old capture path is not available (Draft always builds the capture from your tags).");
            if (ReuseCapture) r.Add(P + "an existing capture cannot be reused (Draft makes no capture of that kind).");
            if (NoOverlap) r.Add(P + "--no-overlap does not apply.");
            if (SceneryPermutationFix) r.Add(P + "the scenery multi permutation fix is not available (use Super).");
            if (FillWideHoles) r.Add(P + "filling wide dark holes is not available (use Super).");
            if (RebakeHint) r.Add(P + "the re-bake speedup does not apply.");
            if (ForceCompat) r.Add(P + "compatibility mode (DF64) does not apply: Draft needs a DirectX ray tracing GPU.");
            if (Responsive) r.Add(P + "'" + ResponsiveLabel + "' does not apply to Draft.");
            if (DirectSamplesOptIn || DirectSamplesGiven) r.Add(P + "direct light samples are a Custom-quality setting.");
            if (!Fixes) r.Add(P + "the dev option --dev-no-fixes does not apply.");
            if (Photons != PhotonsDefault || Rays != RaysDefault) r.Add(P + "photon and ray counts are Custom-quality settings.");
            return r;
        }

        public static BakeOptions Defaults() { return new BakeOptions(); }

        public BakeOptions Clone() { var c = (BakeOptions)MemberwiseClone(); c.SkyCubemaps = new List<KeyValuePair<string, string>>(SkyCubemaps); return c; }


        /// <summary>The folder part of a tags-relative tag path ("scenarios\solo\01a_tutorial" for "scenarios\solo\01a_tutorial\01_bsp_1").</summary>
        public static string BspFolder(string rel)
        {
            if (string.IsNullOrEmpty(rel)) return "";
            int i = rel.LastIndexOf('\\');
            return i < 0 ? "" : rel.Substring(0, i);
        }

        /// <summary>The BSP tag file this bake lights: the file named by <see cref="BspRel"/> (another folder), else "&lt;bsp&gt;.scenario_structure_bsp" in
        /// <paramref name="scenarioTagDir"/> (beside the scenario, every pre-0.6.4 bake).</summary>
        public string BspTagFile(string scenarioTagDir)
        {
            if (BspRel != null && Root != null) return Path.Combine(Root, "tags", BspRel + ".scenario_structure_bsp");
            return Path.Combine(scenarioTagDir, Bsp + ".scenario_structure_bsp");
        }

        /// <summary>A tags-relative path that cannot leave the tags folder (no rooted path, no ".." / "." / empty parts).</summary>
        /// <summary>0.6.8 RC (names with spaces): a scenario path or BSP name Halo 2's tool cannot be driven with, as a user-facing refusal, or null.
        /// A SPACE is fine (gpu_bake quotes the scenario and the BSP on the tool's command line, P17; tool_fast loads a quoted spaced path). Refused:
        /// a tab / line break, and a space-separated word that is only digits ("map 2"): the capture's farm-worker command line is parsed by the
        /// estimator DLL, which takes the first two number words after the verb as the worker index and count.</summary>
        public static string ToolNameProblem(string scenarioRel, string bsp)
        {
            foreach (var s in new[] { scenarioRel, bsp })
            {
                if (string.IsNullOrEmpty(s)) continue;
                if (s.IndexOfAny(new[] { '\t', '\r', '\n' }) >= 0)
                    return "Halo 2's tool cannot bake a scenario or BSP whose name contains a tab or a line break ('" + s.Replace("\t", " ").Replace("\r", " ").Replace("\n", " ") + "'): rename the folder and the tag, then bake again. Nothing was written.";
                foreach (var w in s.Split(' '))
                    if (w.Length > 0 && w.All(char.IsDigit) && s.Contains(' '))
                        return "Halo 2's tool cannot bake a scenario or BSP whose name has a separate number word ('" + w + "' in '" + s + "'): rename the folder and the tag (for example with underscores: '"
                               + s.Replace(' ', '_') + "'), then bake again. Nothing was written.";
            }
            return null;
        }

        public static bool IsPlainTagRel(string rel)
        {
            if (string.IsNullOrWhiteSpace(rel) || rel.IndexOfAny(new[] { ':', '*', '?', '"', '<', '>', '|', '/' }) >= 0 || rel.Trim() != rel) return false;
            return !rel.Split('\\').Any(p => p == ".." || p == "." || p.Length == 0);
        }

        public string QualityToken { get { return Quality.ToString().ToLowerInvariant(); } }
        public string ModeToken { get { return Mode == BakeMode.Probes ? "probes" : Mode == BakeMode.Lightmap ? "lightmap" : Mode == BakeMode.AoOnly ? "ao" : Mode == BakeMode.SeamStitch ? "stitch" : "standard"; } }
        public bool IsAoOnly { get { return Mode == BakeMode.AoOnly; } }
        public bool IsSeamStitchOnly { get { return Mode == BakeMode.SeamStitch; } }

        /// <summary>The trace quality P6's `gpu_ao trace --quality` takes: low -> low, super / custom -> super (ssN 4 = super's cells).</summary>
        public string AoTraceQuality { get { return Quality == Quality.Low ? "low" : "super"; } }

        /// <summary>Rays per gather call = 2 * MC^2 (Super's MC 8 gives 128).</summary>
        public static long RaysPerCall(int mc) { return 2L * mc * mc; }
        public long RaysPerCallNow { get { return Quality == Quality.Custom ? RaysPerCall(Rays) : Quality == Quality.Super ? RaysPerCall(SuperMc) : 0; } }

        /// <summary>fullgpu's third argument for custom (gpu_bake P2): clamp(floor(524288 / (2 MC^2)), 64, 4096).</summary>
        public static int CustomChunk(int mc) { return (int)Math.Min(4096, Math.Max(64, Math.Floor(524288.0 / (2.0 * mc * mc)))); }

        /// <summary>AO tag "s&lt;strength&gt;e&lt;exponent&gt;" with the decimal point dropped: 1.0 / 0.5 -> s10e05, 0.75 / 1.0 -> s075e10.</summary>
        public string AoTag { get { return "s" + AoNum(AoStrength) + "e" + AoNum(AoExponent); } }

        public static string AoNum(double v)
        {
            return v.ToString("0.0#####", CultureInfo.InvariantCulture).Replace(".", "");
        }

        /// <summary>"scenarios\multi\cyclotron\cyclotron" from any of: that, with ".scenario", forward slashes, or a full path
        /// inside ROOT\tags. Null when it cannot be made relative.</summary>
        public static string NormalizeScenario(string root, string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return null;
            s = s.Trim().Trim('"').Replace('/', '\\');
            if (s.EndsWith(".scenario", StringComparison.OrdinalIgnoreCase)) s = s.Substring(0, s.Length - 9);
            if (Path.IsPathRooted(s))
            {
                if (root == null) return null;
                string tags = Path.Combine(H2GpuLightmapper.Core.Payload.ShellPaths.NormalizeRoot(root), "tags") + "\\";   // X1: a drive root stays "D:\"
                string full = Path.GetFullPath(s);
                if (!full.StartsWith(tags, StringComparison.OrdinalIgnoreCase)) return null;
                s = full.Substring(tags.Length);
            }
            s = s.Trim('\\');
            if (s.Length == 0 || s.Split('\\').Any(p => p == ".." || p == "." || p.Length == 0)) return null;
            return s;
        }

        /// <summary>
        /// Review fix (finding 22): the scenario path in its ON-DISK case ("scenarios\multi\cyclotron\cyclotron" even when the
        /// user typed "Scenarios\Multi\Cyclotron\Cyclotron"): gpu_bake builds the lightmap name, the tag reference lm_tagwriter
        /// writes into the .scenario on a first bake and the installed file names from it, exactly like the production launcher
        /// (which passes the listing's case). Null when a segment does not exist.
        /// </summary>
        public static string CanonicalScenario(string root, string rel)
        {
            if (root == null || rel == null) return null;
            string cur = Path.Combine(root, "tags");
            var parts = rel.Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries);
            var outp = new List<string>();
            for (int i = 0; i < parts.Length; i++)
            {
                bool last = i == parts.Length - 1;
                string want = last ? parts[i] + ".scenario" : parts[i];
                if (!Directory.Exists(cur)) return null;
                var hit = new DirectoryInfo(cur).EnumerateFileSystemInfos(want).FirstOrDefault(e => string.Equals(e.Name, want, StringComparison.OrdinalIgnoreCase)
                                                                                                && (last ? (e.Attributes & FileAttributes.Directory) == 0 : (e.Attributes & FileAttributes.Directory) != 0));
                if (hit == null) return null;
                outp.Add(last ? hit.Name.Substring(0, hit.Name.Length - ".scenario".Length) : hit.Name);
                cur = hit.FullName;
            }
            return outp.Count == 0 ? null : string.Join("\\", outp);
        }

        /// <summary>The BSP name in its on-disk case (the "&lt;bsp&gt;.scenario_structure_bsp" file in <paramref name="tagDir"/>),
        /// or null when there is none.</summary>
        public static string CanonicalBsp(string tagDir, string bsp)
        {
            if (tagDir == null || bsp == null || !Directory.Exists(tagDir)) return null;
            string want = bsp + ".scenario_structure_bsp";
            var hit = new DirectoryInfo(tagDir).EnumerateFiles(want).FirstOrDefault(e => string.Equals(e.Name, want, StringComparison.OrdinalIgnoreCase));
            return hit == null ? null : hit.Name.Substring(0, hit.Name.Length - ".scenario_structure_bsp".Length);
        }

        /// <summary>Errors that refuse the bake before anything is written (CLI exit 2). <paramref name="customAvailable"/> is
        /// <see cref="AppHost.CustomAvailable"/>: the payload carries the guarded Custom engine (or the dev --dev-custom-unguarded
        /// flag was given). Since 0.6.1 there is no other switch: Custom is Experimental, not hidden.</summary>
        public List<string> Validate(bool customAvailable)
        {
            var e = new List<string>();
            if (IsDraft) { e.AddRange(DraftRefusals()); if (IsMapBake) return e; }
            if (IsMapBake) return ValidateMapBake(customAvailable);
            if (string.IsNullOrWhiteSpace(Root)) e.Add("no H2EK folder given");
            if (string.IsNullOrWhiteSpace(ScenarioRel)) e.Add("no scenario given");
            if (string.IsNullOrWhiteSpace(Bsp)) e.Add("no BSP given");
            else if (Bsp.IndexOfAny(new[] { '\\', '/', ':', '*', '?', '"', '<', '>', '|' }) >= 0 || Bsp.Trim() != Bsp) e.Add("the BSP name '" + Bsp + "' is not a plain tag name");
            string np = ToolNameProblem(ScenarioRel, Bsp);
            if (np != null) e.Add(np);
            if (BspRel != null)
            {
                if (!IsPlainTagRel(BspRel)) e.Add("the BSP tag path '" + BspRel + "' is not a plain tags-relative path");
                else if (!string.IsNullOrWhiteSpace(Bsp) && !string.Equals(BspRel.Substring(BspRel.LastIndexOf('\\') + 1), Bsp, StringComparison.OrdinalIgnoreCase))
                    e.Add("the BSP tag path '" + BspRel + "' does not end in the BSP name '" + Bsp + "'");
            }
            if (Quality == Quality.Custom)
            {
                if (!customAvailable) e.Add("Custom quality needs the N3 guarded fullgpu (engine_custom), which this payload does not carry -- without it a photon count past the uint32 limit wraps silently; dev: --dev-custom-unguarded");
                if (Photons < PhotonsMin || Photons > PhotonsMax) e.Add(string.Format(CultureInfo.InvariantCulture, "photons must be {0:N0} - {1:N0} (got {2:N0})", PhotonsMin, PhotonsMax, Photons));
                if (Rays < RaysMin || Rays > RaysMax) e.Add("gather rays (MC samples) must be " + RaysMin + " - " + RaysMax + " (got " + Rays + ")");
                if (DirectSamplesOptIn && (DirectSamples < DirectSamplesMin || DirectSamples > DirectSamplesMax)) e.Add("direct light samples must be " + DirectSamplesMin + " - " + DirectSamplesMax + " (got " + DirectSamples + ")");
            }
            else if (DirectSamplesGiven) e.Add(DirectSamplesNeedsCustom);
            if (LowSeamApplies && CapturePath) e.Add(LowSeamLabel + " needs the bake from the tags: it cannot be combined with the old capture path");
            if (LowSeamApplies && SceneryPermutationFix) e.Add(LowSeamLabel + " cannot be combined with " + SceneryPermutationFixLabel + " (that one needs the old capture path)");
            if (LowSeamApplies && !Fixes) e.Add(LowSeamLabel + " needs the bake from the tags, which --dev-no-fixes switches off");
            if (Mode == BakeMode.AoOnly && !Ao) e.Add("AO only adds ambient occlusion: AO must be on");
            if (AoForce && Mode != BakeMode.AoOnly) e.Add("--force is only for --mode ao (apply AO again to a lightmap that already has it)");
            if (Mode == BakeMode.SeamStitch && Ao) e.Add("Seam stitch only changes the seams of the lightmap that is already in the tags: ambient occlusion cannot be added in the same run (run AO only separately)");
            if (Mode == BakeMode.SeamStitch && ReuseCapture) e.Add("Seam stitch only makes no capture: --reuse-capture does not apply");
            if (Ao)
            {
                if (Mode == BakeMode.Probes) e.Add("ambient occlusion is a lightmap layer: it is not available in Lightprobes mode");
                if (!(AoStrength >= AoStrengthMin && AoStrength <= AoStrengthMax)) e.Add(string.Format(CultureInfo.InvariantCulture, "AO strength must be {0} - {1} (got {2})", AoStrengthMin, AoStrengthMax, AoStrength));
                if (!(AoExponent >= AoExponentMin && AoExponent <= AoExponentMax)) e.Add(string.Format(CultureInfo.InvariantCulture, "AO exponent must be {0} - {1} (got {2})", AoExponentMin, AoExponentMax, AoExponent));
            }
            foreach (var w in new[] { Worker, ProbeWorker })
                if (w.HasValue && !Core.Safety.Guards.WorkerAllowed(w.Value)) e.Add("worker " + w.Value + " is not allowed (the standalone uses 200-299; farm_w149 never)");
            if (Worker.HasValue && ProbeWorker.HasValue && Worker.Value == ProbeWorker.Value) e.Add("the probe worker must differ from the lightmap worker");
            return e;
        }

        /// <summary>Validation of a .map bake (<see cref="MapPath"/> set). The scenario / BSP are decided from the map; AO and light probes are refused.</summary>
        private List<string> ValidateMapBake(bool customAvailable)
        {
            var e = new List<string>();
            if (string.IsNullOrWhiteSpace(Root)) e.Add("no H2EK folder given");
            if (!string.IsNullOrWhiteSpace(ScenarioRel)) e.Add("give either a scenario or a .map, not both");
            if (string.IsNullOrWhiteSpace(MapPath) || !MapPath.Trim().Trim('"').EndsWith(".map", StringComparison.OrdinalIgnoreCase)) e.Add("the map file must be a .map");
            else
            {
                try
                {
                    string inp = Path.GetFullPath(MapPath.Trim().Trim('"')), outp = MapOutPath;
                    if (string.Equals(inp, outp, StringComparison.OrdinalIgnoreCase)) e.Add("the output map would overwrite the input map: choose another output file");
                    if (!outp.EndsWith(".map", StringComparison.OrdinalIgnoreCase)) e.Add("the output file must end in .map");
                }
                catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException) { e.Add("not a usable map or output path: " + ex.Message); }
            }
            if (!string.IsNullOrWhiteSpace(Bsp) && (Bsp.IndexOfAny(new[] { '\\', '/', ':', '*', '?', '"', '<', '>', '|' }) >= 0 || Bsp.Trim() != Bsp)) e.Add("the BSP name '" + Bsp + "' is not a plain tag name");
            if (Mode == BakeMode.AoOnly) e.Add("AO only changes the lightmap that is already in the tags: it is not available for a .map bake (bake the map with AO on instead)");
            if (Mode == BakeMode.SeamStitch) e.Add("Seam stitch only changes the lightmap that is already in the tags: it is not available for a .map bake (bake the map with \"" + StitchSeamsLabel + "\" on instead)");
            if (Ao && Mode == BakeMode.Probes) e.Add("ambient occlusion is a lightmap layer: it is not available in Lightprobes mode");
            if (Ao)
            {
                if (!(AoStrength >= AoStrengthMin && AoStrength <= AoStrengthMax)) e.Add(string.Format(CultureInfo.InvariantCulture, "AO strength must be {0} - {1} (got {2})", AoStrengthMin, AoStrengthMax, AoStrength));
                if (!(AoExponent >= AoExponentMin && AoExponent <= AoExponentMax)) e.Add(string.Format(CultureInfo.InvariantCulture, "AO exponent must be {0} - {1} (got {2})", AoExponentMin, AoExponentMax, AoExponent));
            }
            if (LowSeamCharts) e.Add(LowSeamNotMap);
            if (VistaOutGiven && !MapIsVista) e.Add(VistaOutNotVista);
            if (ReuseCapture) e.Add("a capture cannot be reused when baking from a .map (every .map bake makes a new capture in its own temporary copy)");
            if (Quality == Quality.Custom)
            {
                if (!customAvailable) e.Add("Custom quality needs the N3 guarded fullgpu (engine_custom), which this payload does not carry");
                if (Photons < PhotonsMin || Photons > PhotonsMax) e.Add(string.Format(CultureInfo.InvariantCulture, "photons must be {0:N0} - {1:N0} (got {2:N0})", PhotonsMin, PhotonsMax, Photons));
                if (Rays < RaysMin || Rays > RaysMax) e.Add("gather rays (MC samples) must be " + RaysMin + " - " + RaysMax + " (got " + Rays + ")");
                if (DirectSamplesOptIn && (DirectSamples < DirectSamplesMin || DirectSamples > DirectSamplesMax)) e.Add("direct light samples must be " + DirectSamplesMin + " - " + DirectSamplesMax + " (got " + DirectSamples + ")");
            }
            else if (DirectSamplesGiven) e.Add(DirectSamplesNeedsCustom);
            foreach (var kv in SkyCubemaps)
                if (string.IsNullOrWhiteSpace(kv.Key) || string.IsNullOrWhiteSpace(kv.Value)) e.Add("--sky-cubemap needs <sky>=<bitmap tag path | none>");
            foreach (var w in new[] { Worker, ProbeWorker })
                if (w.HasValue && !Core.Safety.Guards.WorkerAllowed(w.Value)) e.Add("worker " + w.Value + " is not allowed (the standalone uses 200-299; farm_w149 never)");
            return e;
        }

        public string Summary()
        {
            if (IsMapBake)
            {
                var m = "from map " + Path.GetFileName(MapPath) + "   quality " + QualityToken;
                if (Quality == Quality.Custom) m += string.Format(CultureInfo.InvariantCulture, " (Experimental: {0:N0} photons, MC {1})", Photons, Rays);
                m += "   mode " + ModeToken + "   AO " + (Ao ? string.Format(CultureInfo.InvariantCulture, "on (strength {0}, exponent {1})", AoStrength, AoExponent) : "off");
                if (MapIsVista) m += "   Vista map: " + (VistaOut ? "result converted back to Vista" : "result stays an MCC map");
                m += "   output " + Path.GetFileName(MapOutPath);
                if (Responsive) m += "   responsive on";
                if (!ExactVertexLighting) m += "   " + ExactVertexLightingOffNote;
                if (StitchSeams) m += "   seam stitch on (experimental)";
                if (WriteP8) m += "   P8 palettes written";
                if (SceneryPermutationFix) m += "   scenery multi permutation fix on";
                if (FillWideHoles) m += "   wide hole fill on";
                if (RebakeHint) m += "   re-bake speedup on";
                if (DirectSamplesEffective > 1) m += "   direct light samples ×" + DirectSamplesEffective.ToString(CultureInfo.InvariantCulture);
                if (ForceCompat) m += "   compatibility mode (DF64) FORCED";
                if (!Fixes) m += "   FIXES OFF (dev)";
                return m;
            }
            var s = "quality " + QualityToken;
            if (IsDraft) s = "quality draft (" + DraftLabel + ": fast path-traced, NOT the original tool's lightmap)";
            if (Quality == Quality.Custom) s += string.Format(CultureInfo.InvariantCulture, " (Experimental: {0:N0} photons, MC {1} = {2:N0} rays per gather call)", Photons, Rays, RaysPerCall(Rays));
            s += "   mode " + ModeToken + (IsAoOnly ? " (AO added to the installed lightmap; no lighting is baked)" : IsSeamStitchOnly ? " (the installed lightmap's seams stitched; no lighting is baked)" : "");
            s += "   AO " + (Ao ? string.Format(CultureInfo.InvariantCulture, "on (strength {0}, exponent {1})", AoStrength, AoExponent) : "off");
            if (AoForce) s += " (again: forced)";
            s += "   capture " + (ReuseCapture ? "reuse" : "new");
            if (CapturePath) s += " (old capture path)";
            if (NoOverlap) s += "   no overlap";
            s += "   " + (StageOnly ? "stage only (no tags written)" : "install");
            if (Responsive) s += "   responsive on";
            if (!ExactVertexLighting && !IsDraft) s += "   " + ExactVertexLightingOffNote;
            if (StitchSeams && !IsSeamStitchOnly) s += "   seam stitch on (experimental)";
            if (LowSeamApplies) s += "   fewer seams on (experimental)";
            if (WriteP8) s += "   P8 palettes written";
            if (SceneryPermutationFix) s += "   scenery multi permutation fix on";
            if (FillWideHoles) s += "   wide hole fill on";
            if (RebakeHint) s += "   re-bake speedup on";
            if (DirectSamplesEffective > 1) s += "   direct light samples ×" + DirectSamplesEffective.ToString(CultureInfo.InvariantCulture);
            if (BspRel != null) s += "   BSP from " + BspFolder(BspRel);
            if (ForceCompat) s += "   compatibility mode (DF64) FORCED";
            if (!Fixes) s += "   FIXES OFF (dev)";
            return s;
        }
    }
}

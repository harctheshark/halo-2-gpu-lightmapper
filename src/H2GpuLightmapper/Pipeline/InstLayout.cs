// The engine instance (INST = WORK\_runtime\<dirName>) layout the shell relies on: the payload mirrors the GPU Lightmap Work
// code layout (FINAL_DESIGN section 2; S1.9 builds it). Paths are manifest-relative ('/' separators).
using System.IO;
using H2GpuLightmapper.Core.Payload;

namespace H2GpuLightmapper.Pipeline
{
    public static class InstLayout
    {
        /// <summary>1.0: the engine's bake program (it replaced the old bake script, same arguments); bake_params.txt beside it lists its parameters.</summary>
        public const string GpuBake = "engine_v373/h2lm-bake.exe";
        /// <summary>Optional: a Custom engine copy carrying the N3 guarded fullgpu (S1.9 ships it only after gate T3a). When
        /// absent, Custom runs engine_v373 (the feature flag keeps Custom hidden until then).</summary>
        public const string GpuBakeCustom = "engine_custom/h2lm-bake.exe";
        public const string EngineDir = "engine_v373";
        public const string EngineCustomDir = "engine_custom";
        public const string LmwInstall = "engine_v373/v043-tagwriter/lmw_install.py";
        /// <summary>The format / invariant gate gpu_bake runs on its own stage (--check-set); the shell runs it on probe stages.</summary>
        public const string LmwValidate = "engine_v373/v043-tagwriter/lmw_validate.py";
        public const string EstimatorDll = "engine_v373/v014-inject-estimator/gpulm_estimator.dll";
        public const string FullGpu = "engine_v373/v041-fullgpu/fullgpu.exe";
        public const string AoDriver = "_research/ao/gpu_ao.py";
        public const string AoEngineDir = "_research/ao/dev_AO";
        /// <summary>0.6.8 xc8: AO only (adds ambient occlusion to the lightmap that is already installed; ships beside gpu_ao.py).</summary>
        public const string AoExisting = "_research/ao/ao_existing.py";
        /// <summary>1.5 Seam stitch only (EXPERIMENTAL): stitches the seams of the lightmap that is already installed (no capture, no GPU).</summary>
        public const string SeamStitch = "standalone/seam_stitch.py";
        public const string AoGpuBake = "_research/ao/dev_AO/h2lm-bake.exe";
        /// <summary>The parameter list (bake_params.txt) beside a bake program, e.g. engine_v373/h2lm-bake.exe -> engine_v373/bake_params.txt.</summary>
        public static string ParamsOf(string bakeRel) { return EngineSwitches.ParamsFileOf(bakeRel); }
        /// <summary>A file of the same engine folder as the bake program <paramref name="bakeRel"/> (e.g. "v041-fullgpu/fullgpu.exe").</summary>
        public static string Sibling(string bakeRel, string rel)
        {
            int i = bakeRel.LastIndexOf('/');
            return (i < 0 ? "" : bakeRel.Substring(0, i + 1)) + rel;
        }
        public const string ProbeDriver = "_research/lightprobes/gpu_lightprobes.py";
        public const string ShStage = "standalone/sh_stage.py";
        /// <summary>The Scenery Fix Dependencies scanner (builds / extends SceneryFixDependencies.db from the H2EK's tags).</summary>
        public const string ScanSceneryBounds = "standalone/scan_scenery_bounds.py";
        /// <summary>The GLW-root tag writer copy (lmw_tagio + lmw_defs.json) the lp_* scripts and the map query import.</summary>
        public const string TagIoDir = "v043-tagwriter";
        public const string TagIo = "v043-tagwriter/lmw_tagio.py";
        public const string GpuCheckPlain = "gpucheck_plain.exe";
        /// <summary>1.7.0 Draft Super: the D3D12 / DXR path tracer that fills the lightmap's result files (modern_pt.exe; --check-dxr = the capability test).</summary>
        public const string ModernPt = "modern/modern_pt.exe";
        /// <summary>1.7.0 Draft Super: the vertex-direction builder the engine's own flow runs after its GPU phases (INST root).</summary>
        public const string BuildVertdir = "build_vertdir.py";
        /// <summary>1.7.0 Draft Super: the direct tag writer (the engine's own lm_tagwriter.py).</summary>
        public const string LmTagwriter = "engine_v373/v043-tagwriter/lm_tagwriter.py";
        /// <summary>0.6.8: the engine-owned list of a farm's phase-3/4 products (pipeline_guard.py BAKE_PRODUCTS + what the bake program deletes
        /// before its phase 3), which the after-bake slim removes. Backslash form: joined with Path.Combine. Absent = farms are never kept.</summary>
        public const string FarmProductsRel = "standalone\\farm_products.json";

        public static string Full(string instDir, string rel) { return Path.Combine(instDir, rel.Replace('/', '\\')); }

        /// <summary>A manifest file found by its file name anywhere in INST (e.g. gpucheck_plain.exe), or null.</summary>
        public static string FindByName(PayloadComponent inst, string instDir, string fileName)
        {
            foreach (var f in inst.Files)
                if (string.Equals(f.FileName, fileName, System.StringComparison.OrdinalIgnoreCase)) return Full(instDir, f.Path);
            return null;
        }
    }
}

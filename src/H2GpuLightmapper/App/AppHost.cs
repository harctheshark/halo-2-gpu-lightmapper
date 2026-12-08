// S2.5 the shell's host context, shared by the GUI and the CLI: where the payload comes from (the exe's embedded resources;
// dev: a folder), the per-user folders (%LOCALAPPDATA%\H2GpuLightmapper; dev: a sandbox), dev runtime overrides, the
// settings file, and the feature flags. Nothing here starts a process or extracts anything on its own.
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using H2GpuLightmapper.Core.Discovery;
using H2GpuLightmapper.Core.Payload;
using H2GpuLightmapper.Core.Preflight;
using H2GpuLightmapper.Pipeline;

namespace H2GpuLightmapper.App
{
    /// <summary>Dev / test overrides (CLI flags; the GUI takes the same ones on its command line).</summary>
    public sealed class HostConfig
    {
        /// <summary>--payload-dir: a folder with MANIFEST.json + the zips instead of the embedded payload.</summary>
        public string PayloadDir;
        /// <summary>--localappdata: the per-user root (rt\, settings.json) -- a test sandbox.</summary>
        public string LocalAppData;
        /// <summary>--alias-localappdata / --alias-volume-root: the DLL-slot alias candidates (tests).</summary>
        public string AliasLocalAppData, AliasVolumeRoot;
        /// <summary>--rt-py: use this Python runtime folder instead of the extracted rt component (dev / tests).</summary>
        public string RtPyDir;
        /// <summary>--dev-custom-unguarded: also allow Custom when the payload has no engine_custom (the N3 palloc guard is then
        /// NOT there: T3 evidence from such a run is marked guarded=false). Since 0.6.1 Custom itself needs no flag (it is
        /// shown as "Experimental" whenever the payload carries the guarded engine); the old --dev-custom switch is still
        /// accepted by the command lines and ignored.</summary>
        public bool DevCustomUnguarded;
        /// <summary>--dev-probes: allow the light-probe pipeline (Standard on a probe BSP, Lightprobes) before gate T4.</summary>
        public bool DevProbes;
        /// <summary>--dev-h2conv-home: run the .map path's separate program h2conv from this folder (the one that holds the h2conv package) instead of the payload's copy.</summary>
        public string DevH2convHome;
        /// <summary>r31 (dev) --dev-tagchain: the tags-only chain folder (tagchain_app.py + proto\) the captureless route runs.</summary>
        public string TagChainDir;
        /// <summary>1.7.0 --dev-simulate-no-dxr (also env H2LM_SIMULATE_NO_DXR=1, settings.json "simulateNoDxr": true): Draft Super behaves as on a GPU without DirectX ray tracing 1.1.</summary>
        public bool SimulateNoDxr;
    }

    /// <summary>The answer of modern_pt.exe --check-dxr (or the simulated one).</summary>
    public sealed class DxrStatus
    {
        public bool Ok, Simulated;
        /// <summary>The device line modern_pt printed ("DXR-CHECK ok: NVIDIA ... (23.6 GB), DXR tier 1.1"), or the plain reason.</summary>
        public string Text;
    }

    public sealed class AppHost
    {
        public HostConfig Config { get; private set; }
        public ShellPaths Paths { get; private set; }
        public IPayloadSource Source { get; private set; }
        /// <summary>Null when the exe carries no payload and no --payload-dir was given (see <see cref="PayloadError"/>).</summary>
        public PayloadManifest Manifest { get; private set; }
        public string PayloadError { get; private set; }
        private PayloadInstaller _installer;

        public static string ExeVersion
        {
            get
            {
                var v = Assembly.GetExecutingAssembly().GetName().Version;
                return v == null ? "?" : v.ToString(3);
            }
        }

        public static AppHost Create(HostConfig c)
        {
            c = c ?? new HostConfig();
            var h = new AppHost { Config = c };
            h.Paths = c.LocalAppData != null
                ? ShellPaths.ForSandbox(Path.GetFullPath(c.LocalAppData), c.AliasLocalAppData != null ? Path.GetFullPath(c.AliasLocalAppData) : null,
                                        c.AliasVolumeRoot != null ? Path.GetFullPath(c.AliasVolumeRoot) : null)
                : ShellPaths.Default();
            if (c.LocalAppData == null && (c.AliasLocalAppData != null || c.AliasVolumeRoot != null))
            {
                if (c.AliasLocalAppData != null) h.Paths.AliasLocalAppData = Path.GetFullPath(c.AliasLocalAppData);
                if (c.AliasVolumeRoot != null) h.Paths.AliasVolumeRoot = Path.GetFullPath(c.AliasVolumeRoot);
            }
            try
            {
                if (c.PayloadDir != null)
                {
                    if (!File.Exists(Path.Combine(c.PayloadDir, "MANIFEST.json"))) throw new InvalidDataException("no MANIFEST.json in " + c.PayloadDir);
                    h.Source = new DirectoryPayloadSource(c.PayloadDir);
                }
                else
                {
                    var asm = Assembly.GetExecutingAssembly();
                    if (!asm.GetManifestResourceNames().Contains(PayloadManifest.ResourceName))
                        throw new InvalidDataException("this build of H2 GPU Lightmapper carries no payload (a development build): pass --payload-dir <folder>");
                    h.Source = new AssemblyPayloadSource(asm);
                }
                h.Manifest = PayloadManifest.Load(h.Source);
                var inst = h.Manifest.InstComponent;     // exactly one, or throws
                if (h.Manifest.PyComponent == null) throw new InvalidDataException("the payload has no Python runtime (py.exe)");
                if (!inst.Has(InstLayout.GpuBake)) throw new InvalidDataException("the payload's engine has no " + InstLayout.GpuBake);
                if (!inst.Has(InstLayout.ParamsOf(InstLayout.GpuBake))) throw new InvalidDataException("the payload's engine has no " + InstLayout.ParamsOf(InstLayout.GpuBake));
            }
            catch (Exception e)
            {
                h.Manifest = null;
                h.PayloadError = e.Message;
            }
            return h;
        }

        public bool HasPayload { get { return Manifest != null; } }

        public string AppVersion { get { return Manifest != null && !string.IsNullOrEmpty(Manifest.AppVersion) ? Manifest.AppVersion : ExeVersion; } }

        public PayloadInstaller Installer
        {
            get
            {
                if (Manifest == null) throw new InvalidOperationException(PayloadError ?? "no payload");
                return _installer ?? (_installer = new PayloadInstaller(Source, Paths, Manifest));
            }
        }

        /// <summary>Paths of everything a bake needs, from the MANIFEST only (no extraction, nothing written): usable by --dry-run.</summary>
        public ResolvedRuntime Resolve(string root)
        {
            var rt = Installer.Resolve(root);
            if (Config.RtPyDir != null) { rt.PyDir = Path.GetFullPath(Config.RtPyDir).TrimEnd('\\'); rt.PyExe = Path.Combine(rt.PyDir, "py.exe"); }
            return rt;
        }

        public AppSettings LoadSettings() { return AppSettings.Load(Paths.SettingsPath); }

        /// <summary>Review fix (finding 16): Custom on the UNGUARDED production fullgpu (the payload has no engine_custom):
        /// --dev-custom-unguarded or settings.json "devCustomUnguarded": true.</summary>
        public bool CustomUnguardedAllowed { get { return Config.DevCustomUnguarded || SettingFlag("devCustomUnguarded"); } }

        /// <summary>Does this payload carry the N3 guarded Custom engine (engine_custom)?</summary>
        public bool HasGuardedCustomEngine { get { return Manifest != null && Manifest.InstComponent.Has(InstLayout.GpuBakeCustom); } }

        /// <summary>E1 (0.6.1): Custom needs no flag. It is offered (window: "Custom (Experimental)"; command line: --quality custom)
        /// when the payload carries the N3 guarded engine, or when the explicit unguarded dev flag is given. A payload without
        /// engine_custom (the builder drops it after an engine promotion until gate T3a is re-run) offers no Custom at all.</summary>
        public bool CustomAvailable { get { return HasGuardedCustomEngine || CustomUnguardedAllowed; } }

        /// <summary>Review fix (finding 14): the light-probe pipeline (Standard on a probe BSP, Lightprobes only) is release-gated
        /// on T4. V5 (gate T4): on when the payload carries the T4 proof for its own engine files (MANIFEST features.probes,
        /// written by the S1.9 builder only when tests\t4\results\T4_PROOF.json names the md5s it ships); dev overrides
        /// --dev-probes / settings.json "devProbes": true. Off: Lightprobes is refused, Standard on a BSP with probe points is
        /// refused (Lightmap Only, which resets the probes like `tool lightmaps`, stays available).</summary>
        public bool ProbesEnabled { get { string w; return Config.DevProbes || SettingFlag("devProbes") || (Manifest != null && Manifest.ProbesEnabled(out w)); } }

        /// <summary>Why light probes are off in this build (null when they are on).</summary>
        public string ProbesWhy
        {
            get
            {
                if (ProbesEnabled) return null;
                if (Manifest == null) return PayloadError ?? "no payload";
                string w;
                Manifest.ProbesEnabled(out w);
                return w;
            }
        }

        /// <summary>X1: an H2EK at a drive root bakes only with a payload whose bake programs have the P1b handling (MANIFEST features.driveRoot);
        /// dev override settings.json "devDriveRoot": true is NOT offered -- the refusal is what protects an older engine.</summary>
        public bool DriveRootEnabled(out string why)
        {
            if (Manifest == null) { why = PayloadError ?? "no payload"; return false; }
            return Manifest.DriveRootEnabled(out why);
        }

        /// <summary>Review fix (finding 15): AO only when the payload proved the AO engine is in sync (MANIFEST features.ao).</summary>
        public bool AoEnabled(out string why)
        {
            if (Manifest == null) { why = PayloadError ?? "no payload"; return false; }
            return Manifest.AoEnabled(out why);
        }

        /// <summary>Does the bake program this bake would run (engine_v373, or engine_custom for Custom when the payload has it) declare
        /// the switch <c>-name</c>? Read from the engine folder's parameter list in the payload (bake_params.txt, the file whose md5 the shell verifies before every bake);
        /// nothing is extracted. False when there is no payload.</summary>
        public bool EngineDeclares(BakeOptions o, string name)
        {
            if (Manifest == null) return false;
            return EngineSwitches.ComponentDeclares(Source, Manifest.InstComponent, InstLayout.ParamsOf(BakePlanner.GpuBakeRel(o, Manifest)), name);
        }

        /// <summary>"Scenery Multi Permutation Fix (Experimental Improvement)" needs an engine whose bake program takes
        /// <c>-SceneryOwnPermutationOnly</c> (engine 0.6.4 or newer). Null = this payload's engine for these options takes it;
        /// else the plain reason. Quality matters (Custom runs engine_custom); the other options do not.</summary>
        public string SceneryPermutationFixWhy(BakeOptions o)
        {
            if (Manifest == null) return PayloadError ?? "no payload";
            if (EngineDeclares(o, BakeOptions.SceneryPermutationFixSwitch)) return null;
            return BakeOptions.SceneryPermutationFixLabel + " is not available: the engine this bake would run (" + BakePlanner.GpuBakeRel(o, Manifest)
                   + ") has no -" + BakeOptions.SceneryPermutationFixSwitch + " parameter. " + BakeOptions.SceneryPermutationFixNeedsEngine;
        }

        /// <summary>1.4.0 "Fill wide dark holes": needs an engine whose bake program names -FillWideHoles. Null = this payload's engine for these options has it;
        /// else the plain reason. Quality matters (Custom runs engine_custom).</summary>
        public string FillWideHolesWhy(BakeOptions o)
        {
            if (Manifest == null) return PayloadError ?? "no payload";
            if (EngineSwitches.ComponentDeclaresParam(Source, Manifest.InstComponent, InstLayout.ParamsOf(BakePlanner.GpuBakeRel(o, Manifest)), BakeOptions.FillWideHolesParam)) return null;
            return BakeOptions.FillWideHolesLabel + " is not available: the engine this bake would run (" + BakePlanner.GpuBakeRel(o, Manifest)
                   + ") has no -" + BakeOptions.FillWideHolesParam + " parameter. " + BakeOptions.FillWideHolesNeedsEngine;
        }

        /// <summary>1.4.0: can a Standard bake's light probes run on the lightmap bake's own capture (see <see cref="BakeOptions.ProbeOwnCapture"/>)? Null = yes: the bake
        /// program this bake would run declares -KeepLattice and -ReuseLattice and the payload's probe driver carries the marker. Else the reason (an older engine:
        /// the probe worker then makes its own capture, exactly as before).</summary>
        public string SingleCaptureProbesWhy(BakeOptions o)
        {
            if (Manifest == null) return PayloadError ?? "no payload";
            foreach (var sw in BakeOptions.SingleCaptureSwitches)
                if (!EngineDeclares(o, sw)) return "the bake program (" + BakePlanner.GpuBakeRel(o, Manifest) + ") has no -" + sw + " parameter";
            if (!EngineSwitches.ComponentHasPyMarker(Source, Manifest.InstComponent, InstLayout.ProbeDriver, BakeOptions.SingleCaptureMarker))
                return "the light probe driver has no " + BakeOptions.SingleCaptureMarker + " marker";
            return null;
        }

        /// <summary>The bake programs the bake <paramref name="o"/> would run: the lightmap engine (engine_v373, or engine_custom for Custom when the
        /// payload has it) and, with ambient occlusion, the AO engine copy (dev_AO). The light probe driver runs the lightmap engine's bake program.</summary>
        public System.Collections.Generic.List<string> EngineScripts(BakeOptions o)
        {
            var l = new System.Collections.Generic.List<string>();
            if (Manifest == null) return l;
            l.Add(BakePlanner.GpuBakeRel(o, Manifest));
            if (o.Ao && Manifest.InstComponent.Has(InstLayout.AoGpuBake)) l.Add(InstLayout.AoGpuBake);
            return l;
        }

        /// <summary>Compatibility mode (DF64) needs an engine that validates <c>GPULM_COMPAT</c> (engine 0.6.4 or newer; the marker is the
        /// variable named in the engine's parameter list, see EngineSwitches.ReadsEnvVar). Null = every engine this bake would run has it: a GPU without FP64 is
        /// accepted and runs the FP32-only kernels automatically, and <c>--force-compat</c> may be used. Else the plain reason: a GPU without FP64 is
        /// then refused (the 0.6.3 sentence) and GPULM_COMPAT is never passed to that engine.</summary>
        public string CompatEngineWhy(BakeOptions o)
        {
            if (Manifest == null) return PayloadError ?? "no payload";
            foreach (var rel in EngineScripts(o))
                if (!EngineSwitches.ComponentReadsEnv(Source, Manifest.InstComponent, InstLayout.ParamsOf(rel), GpuCheck.CompatEnvVar))
                    return "the engine this bake would run (" + rel + ") has no Compatibility mode (it does not validate " + GpuCheck.CompatEnvVar + "). " + BakeOptions.ForceCompatNeedsEngine;
            return null;
        }

        /// <summary>Cross-folder BSP (engine 0.6.4): a BSP whose tag lives in ANOTHER folder than the scenario (01b_spacestation -> 01a_tutorial\01_bsp_1) is
        /// baked only by an engine that resolves it from the scenario's structure_bsps block. Marker: the bake program the bake would run
        /// declares <c>-WriterOnly</c> and <c>-ToolOverlay</c> (<see cref="BakeOptions.CrossFolderBspSwitches"/>; same patch as lmw_skeleton.py resolve-bsp).
        /// Null = supported. Else the plain reason: such BSPs are then not offered in the picker, and a bake naming one is refused (an older engine would look
        /// for the file beside the scenario, fail its skeleton / tag writer, and fall back to the tool write-back on LIVE tags).</summary>
        public string CrossFolderBspWhy(BakeOptions o)
        {
            if (Manifest == null) return PayloadError ?? "no payload";
            string rel = BakePlanner.GpuBakeRel(o, Manifest);
            foreach (var sw in BakeOptions.CrossFolderBspSwitches)
                if (!EngineDeclaresIn(rel, sw))
                    return "the engine this bake would run (" + rel + ") cannot bake a BSP from another folder (it has no -" + sw + " parameter). " + BakeOptions.CrossFolderBspNeedsEngine;
            return null;
        }

        /// <summary>Ambient occlusion / light probes for a BSP in ANOTHER folder than the scenario (0.6.5). <paramref name="ao"/>: the AO trace + stage run (gpu_ao.py with the AO
        /// engine copy dev_AO); <paramref name="probes"/>: the light probe driver runs (gpu_lightprobes.py). Each is supported only when the payload's driver script carries the
        /// marker line (<see cref="BakeOptions.SplitBspMarker"/>) and, for AO, the AO engine copy's bake program resolves the BSP from the scenario (declares the same switches as
        /// <see cref="CrossFolderBspWhy"/>). Null = supported. Else the plain reason (the 0.6.4 sentence): the layer stays refused, the lightmap alone is still baked.</summary>
        public string CrossFolderAoProbesWhy(bool ao, bool probes)
        {
            if (Manifest == null) return PayloadError ?? "no payload";
            if (ao)
            {
                if (!EngineSwitches.ComponentHasPyMarker(Source, Manifest.InstComponent, InstLayout.AoDriver, BakeOptions.SplitBspMarker)) return BakeOptions.CrossFolderBspNoAoProbes;
                foreach (var sw in BakeOptions.CrossFolderBspSwitches)
                    if (!EngineDeclaresIn(InstLayout.AoGpuBake, sw)) return BakeOptions.CrossFolderBspNoAoProbes;
            }
            if (probes && !EngineSwitches.ComponentHasPyMarker(Source, Manifest.InstComponent, InstLayout.ProbeDriver, BakeOptions.SplitBspMarker)) return BakeOptions.CrossFolderBspNoAoProbes;
            return null;
        }

        private bool EngineDeclaresIn(string rel, string name)
        {
            return Manifest != null && EngineSwitches.ComponentDeclares(Source, Manifest.InstComponent, InstLayout.ParamsOf(rel), name);
        }

        /// <summary>Does every engine this bake would run have Compatibility mode (DF64)?</summary>
        public bool EngineHasCompat(BakeOptions o) { return CompatEngineWhy(o) == null; }

        // ------------------------------------------------------------------------------------------------------------------ 1.7.0 Draft Super
        public const string SimulateNoDxrEnv = "H2LM_SIMULATE_NO_DXR";
        public const string NoDxrText = "Draft Super needs a DirectX 12 GPU with ray tracing tier 1.1 (RTX 20-series / RX 6000 or newer); this PC has none that qualifies.";
        private DxrStatus _dxr;

        /// <summary>Is "no DXR" being simulated (CLI --dev-simulate-no-dxr, env H2LM_SIMULATE_NO_DXR=1, settings.json simulateNoDxr)?</summary>
        public bool DxrSimulatedOff
        {
            get
            {
                if (Config.SimulateNoDxr || SettingFlag("simulateNoDxr")) return true;
                string e = Environment.GetEnvironmentVariable(SimulateNoDxrEnv);
                return !string.IsNullOrEmpty(e) && e != "0";
            }
        }

        /// <summary>The payload carries the Draft Super path tracer (INST\modern\modern_pt.exe, listed in the MANIFEST). Null = yes; else the plain reason.</summary>
        public string DraftPayloadWhy
        {
            get
            {
                if (Manifest == null) return PayloadError ?? "no payload";
                return Manifest.InstComponent.Has(InstLayout.ModernPt) ? null : BakeOptions.DraftNeedsPayload;
            }
        }

        /// <summary>Draft Super's capability test, once per session: the simulation answers first (nothing is run); else <c>modern_pt.exe --check-dxr</c> of the
        /// extracted INST folder (exit 0 = a DirectX 12 adapter with ray tracing tier 1.1). The result is cached for the session; a failure to start the
        /// program counts as "not available" with the reason. <paramref name="modernPtExe"/> may be null when the runtime is not extracted yet: then only the
        /// simulation (and the payload check) can answer, and the answer is not cached.</summary>
        public DxrStatus CheckDxr(string modernPtExe)
        {
            if (DxrSimulatedOff) return new DxrStatus { Ok = false, Simulated = true, Text = NoDxrText + " (simulated: " + (Config.SimulateNoDxr ? "--dev-simulate-no-dxr" : SimulateNoDxrEnv + " / settings) ") };
            string why = DraftPayloadWhy;
            if (why != null) return new DxrStatus { Ok = false, Text = why };
            var c = _dxr;
            if (c != null) return c;
            if (string.IsNullOrEmpty(modernPtExe) || !File.Exists(modernPtExe)) return new DxrStatus { Ok = true, Text = "not checked yet (the runtime is not unpacked)" };
            var r = RunDxrCheck(modernPtExe);
            _dxr = r;
            return r;
        }

        private DxrProbe.Result _uiProbe;

        /// <summary>1.7.0 (user, 2026-12-07: "Hidden if the user doesn't have a RT capable card"): should the WINDOW show Draft Super at all?
        /// Answers without unpacking anything: the simulation and the payload check first, then modern_pt's answer if it already ran this
        /// session, else the in-process <see cref="DxrProbe"/> (the same rule as modern_pt --check-dxr). Only when that test itself fails
        /// (an exception, never on a plain "no") does it fall back to modern_pt.exe if unpacked, else it shows the choice and lets the bake's
        /// own modern_pt check decide. Ok = show it. Call it off the UI thread.</summary>
        public DxrStatus DraftShowCheck(string modernPtExe)
        {
            if (DxrSimulatedOff) return CheckDxr(null);
            string why = DraftPayloadWhy;
            if (why != null) return new DxrStatus { Ok = false, Text = why };
            var c = _dxr;
            if (c != null) return c;
            var p = _uiProbe ?? (_uiProbe = DxrProbe.Check());
            if (!p.Inconclusive) return new DxrStatus { Ok = p.Ok, Text = p.Ok ? p.Text : NoDxrText + " [" + p.Text + "]" };
            if (!string.IsNullOrEmpty(modernPtExe) && File.Exists(modernPtExe)) return CheckDxr(modernPtExe);
            return new DxrStatus { Ok = true, Text = "not checked (" + p.Text + "); the bake checks again" };
        }

        private static DxrStatus RunDxrCheck(string exe)
        {
            var lines = new System.Collections.Generic.List<string>();
            try
            {
                var jo = new H2Lm.Proc.JobProcessOptions
                {
                    FileName = exe, Arguments = new System.Collections.Generic.List<string> { "--check-dxr" }, WorkingDirectory = Path.GetDirectoryName(exe),
                    Environment = H2Lm.Proc.ChildEnvironment.FromCurrentProcess(),
                    OnStdoutLine = l => { if (l != null) lock (lines) lines.Add(l); },
                    OnStderrLine = l => { if (l != null) lock (lines) lines.Add(l); },
                };
                using (var jp = H2Lm.Proc.JobProcess.Start(jo))
                {
                    if (!jp.WaitForExit(60000)) { jp.Terminate(1); jp.WaitForExit(5000); return new DxrStatus { Ok = false, Text = "the ray tracing check did not finish within 60 s" }; }
                    int rc = unchecked((int)jp.ExitCode);
                    string text;
                    lock (lines) text = lines.Count > 0 ? lines[lines.Count - 1].Trim() : "";
                    if (rc == 0) return new DxrStatus { Ok = true, Text = text.Length > 0 ? text : "DXR tier 1.1" };
                    return new DxrStatus { Ok = false, Text = NoDxrText + (text.Length > 0 ? " [" + text + "]" : " [the check exited with " + rc + "]") };
                }
            }
            catch (Exception e) { return new DxrStatus { Ok = false, Text = "the ray tracing check could not run (" + e.Message + ")" }; }
        }

        private bool SettingFlag(string name)
        {
            try { return LoadSettings()[name] is bool b && b; } catch (Exception) { return false; }
        }
    }
}

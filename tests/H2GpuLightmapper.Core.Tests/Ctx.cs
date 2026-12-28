using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using H2GpuLightmapper.Core.Payload;
using H2GpuLightmapper.Core.Util;

namespace H2GpuLightmapper.Core.Tests
{
    /// <summary>Shared test context: paths, md5-checked fixture copies of production files, the test payload.</summary>
    internal sealed class Ctx : IDisposable
    {
        public const string ProdDllMd5 = "1425c9d112881ebbe9934ea6ff102c34";      // 1.7.8: placed-light fixes (was d6147fce). W3 2026-10-21: the 0.6.4-promoted engine_v373 DLL (W1: b2370477, was aaf10a0f)
        public const string SkelDllMd5 = "8acc4473dc45530ddad2deb0be33566f";      // 1.7.8: placed-light fixes (was 56b774df). 0.6.9: engine_v374 skeleton-mode DLL with the fast NeuQuant (was 5c6aeea9 in 0.6.4-0.6.8)
        public const string LmwInstallMd5 = "4608af880327453b6e07844d6e7e95b9";

        public string Project, SandboxParent, ShortParent, PyDir, MineRoot, FixturesDir;
        public bool Keep, NoProcesses;
        public Sandbox Sb, Short;
        public string FxProdDll, FxSkelDll, FxLmwInstall, FxBoundsDb, FxGpuCheck, FxGpuCheckJson;

        public string MineWork { get { return Path.Combine(MineRoot, "GPU Lightmap Work"); } }
        /// <summary>0.6.8 (2026-10-29): the folder that holds the production engine files the tests COPY (engine_v373\, v043-tagwriter\, _research\):
        /// H2LM_TEST_MINE_GLW when set (a read-only mirror of those files), else MineWork itself when it holds engine_v373 (the old dev layout),
        /// else the one subfolder of MineWork that does (the dev layout of 2026-10-29: GPU Lightmap Work\H2GPULM (Max Size - 100GBs)\engine_v373).
        /// Only read.</summary>
        public string MineGlw
        {
            get
            {
                string env = Environment.GetEnvironmentVariable("H2LM_TEST_MINE_GLW");
                if (!string.IsNullOrEmpty(env)) return env;
                if (Directory.Exists(Path.Combine(MineWork, "engine_v373"))) return MineWork;
                if (Directory.Exists(MineWork))
                    foreach (var d in Directory.GetDirectories(MineWork))
                        if (Directory.Exists(Path.Combine(d, "engine_v373"))) return d;
                return MineWork;
            }
        }
        /// <summary>1.0: the fake bake program (tests\FakeBakeEngine, built next to this runner as h2lm-bake.exe); the test payload ships it as
        /// engine_v373/h2lm-bake.exe beside fixtures\fake_gpu_bake.py.</summary>
        public string FakeBakeExe { get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "h2lm-bake.exe"); } }

        /// <summary>The parameter list the fake bake program reports (`--list-params` of the python fake, run with the bundle py): what the real
        /// stage step writes as bake_params.txt (a comment line, then one "Name&lt;TAB&gt;type" per line; "NAME&lt;TAB&gt;env" for an environment variable).</summary>
        public string ParamsText(string fixtureName = "fake_gpu_bake.py", params string[] dropNames)
        {
            var psi = new System.Diagnostics.ProcessStartInfo(PyExe, "-I -B \"" + Fixture(fixtureName) + "\" --list-params")
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            string o;
            using (var p = System.Diagnostics.Process.Start(psi))
            {
                o = p.StandardOutput.ReadToEnd(); p.StandardError.ReadToEnd(); p.WaitForExit();
                if (p.ExitCode != 0) throw new InvalidOperationException("the fake bake program's --list-params exited " + p.ExitCode);
            }
            var sb = new StringBuilder("# bake_params.txt: the parameters h2lm-bake.exe takes (--list-params), written by the payload builder\n");
            foreach (var l in o.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string n = l.Split('\t')[0];
                if (dropNames != null && dropNames.Contains(n, StringComparer.OrdinalIgnoreCase)) continue;
                sb.Append(l).Append('\n');
            }
            return sb.ToString();
        }
        public string PyExe { get { return Path.Combine(PyDir, "py.exe"); } }

        public void Init()
        {
            string d = AppDomain.CurrentDomain.BaseDirectory;
            while (d != null && !Directory.Exists(Path.Combine(d, "src", "H2GpuLightmapper.Core"))) d = Path.GetDirectoryName(d);
            if (d == null) throw new InvalidOperationException("cannot find the project folder (src\\H2GpuLightmapper.Core) above " + AppDomain.CurrentDomain.BaseDirectory);
            Project = d;
            FixturesDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "fixtures");
            SandboxParent = SandboxParent ?? Path.Combine(Project, "build", "s2", "t");
            ShortParent = ShortParent ?? Path.Combine(Path.GetTempPath(), "s2");
            PyDir = PyDir ?? Path.Combine(Project, "build", "s03", "out", "py310-np226");
            MineRoot = MineRoot ?? Environment.GetEnvironmentVariable("H2LM_TEST_MINE_ROOT");
            if (string.IsNullOrEmpty(MineRoot)) throw new InvalidOperationException("no production-like H2EK root: pass --mine DIR or set H2LM_TEST_MINE_ROOT (a tool_fast 3a889d37 H2EK whose GPU Lightmap Work holds engine_v373; it is only read)");
            if (!File.Exists(FakeBakeExe)) throw new InvalidOperationException("no fake bake program at " + FakeBakeExe + " (tests\\FakeBakeEngine is built with this runner)");
            if (!File.Exists(PyExe)) throw new InvalidOperationException("no Python bundle at " + PyDir + " (build it with build\\s03\\make_pybundle.py)");

            Sb = new Sandbox(SandboxParent, DateTime.Now.ToString("yyyyMMdd_HHmmss") + "_" + Guid.NewGuid().ToString("N").Substring(0, 4)) { Keep = Keep };
            Short = new Sandbox(ShortParent, Guid.NewGuid().ToString("N").Substring(0, 2)) { Keep = Keep };

            // fixtures: COPIES of production files, md5-checked (production is only read)
            string engine = Path.Combine(MineGlw, "engine_v373");
            FxProdDll = CopyChecked(Path.Combine(engine, @"v014-inject-estimator\gpulm_estimator.dll"), "fx_prod.dll", ProdDllMd5);
            FxSkelDll = CopyChecked(Path.Combine(engine, @"v043-tagwriter\dll\gpulm_estimator.dll"), "fx_skel.dll", SkelDllMd5);
            FxLmwInstall = CopyChecked(Path.Combine(engine, @"v043-tagwriter\lmw_install.py"), "lmw_install.py", LmwInstallMd5);
            FxBoundsDb = CopyChecked(Path.Combine(MineRoot, "h2v_scenery_bounds.db"), "h2v_scenery_bounds.db", null);
            const string dbMd5 = H2GpuLightmapper.Core.Preflight.PreflightChecks.BoundsDbMd5;      // 1.7.8: edcb2c26 (was 6814f29a)
            if (!SafeFs.Md5File(FxBoundsDb).StartsWith(dbMd5, StringComparison.Ordinal))
            {
                // SF1 2026-10-20: the live H2EK's database has been extended by the scenery scanner (it is no longer the shipped
                // 6814f29a); the tests need the SHIPPED bytes, which the payload staging keeps (read-only copy of that file)
                string shipped = Path.Combine(Project, "build", "s19", "stage", "inst", "standalone", "h2v_scenery_bounds.db");
                string bd = Environment.GetEnvironmentVariable("H2LM_BUILD_DIR");      // 1.7.0: the build under test carries the shipped file when build\s19 holds only the small records
                if (!File.Exists(shipped) && !string.IsNullOrEmpty(bd)) shipped = Path.Combine(bd, "stage", "inst", "standalone", "h2v_scenery_bounds.db");
                if ((!File.Exists(shipped) || !SafeFs.Md5File(shipped).StartsWith(dbMd5, StringComparison.Ordinal)))      // 1.7.8: the payload's source file itself
                    shipped = Path.Combine(Project, "tools", "payload", "data", "h2v_scenery_bounds.db");
                if (File.Exists(shipped) && SafeFs.Md5File(shipped).StartsWith(dbMd5, StringComparison.Ordinal))
                {
                    File.Delete(FxBoundsDb);
                    File.Copy(shipped, FxBoundsDb);
                }
            }
            if (!SafeFs.Md5File(FxBoundsDb).StartsWith(dbMd5, StringComparison.Ordinal)) throw new InvalidOperationException("the bounds DB fixture is not " + dbMd5);
            string gc = Path.Combine(Project, @"build\gpucheck\gpucheck.exe");
            if (File.Exists(gc)) FxGpuCheck = CopyChecked(gc, "gpucheck.exe", null);
            string gcDir = Path.Combine(Project, @"build\gpucheck");
            string gj = Directory.Exists(gcDir) ? Directory.GetFiles(gcDir, "gpucheck_*.json").Where(f => !Path.GetFileName(f).StartsWith("gpucheck_plain_", StringComparison.OrdinalIgnoreCase) && !Path.GetFileName(f).StartsWith("gpucheck_build", StringComparison.OrdinalIgnoreCase)).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).FirstOrDefault() : null;
            if (gj != null) FxGpuCheckJson = gj;
        }

        private string CopyChecked(string src, string leaf, string md5)
        {
            string dst = Path.Combine(Sb.Dir("fx"), leaf);
            File.Copy(src, dst);
            if (md5 != null && SafeFs.Md5File(dst) != md5) throw new InvalidOperationException("fixture " + src + " md5 is not " + md5);
            return dst;
        }

        public string Fixture(string name) { return Path.Combine(FixturesDir, name); }

        public void Dispose()
        {
            Short.Dispose();
            Sb.Dispose();
        }
    }

    internal sealed class FileSpec
    {
        public string Path; public byte[] Data; public string Role;
        /// <summary>1.0: not a zip entry of its own; stored inside the component's pack entry (one LZMA stream).</summary>
        public bool Packed;
        public FileSpec(string p, byte[] d, string role = null) { Path = p; Data = d; Role = role; }
        public FileSpec(string p, string text, string role = null) : this(p, new UTF8Encoding(false).GetBytes(text), role) { }
    }

    internal sealed class CompSpec
    {
        public string Name, DirName, Target;
        public bool NoPackIndex, BadPackIndex;   // 1.0 tests: leave the pack index out / write a wrong one
        public List<FileSpec> Files = new List<FileSpec>();
    }

    /// <summary>Builds a format-1 payload folder (deterministic zips + MANIFEST.json) exactly as S0.1 / S1.9 define it.</summary>
    internal static class TestPayload
    {
        public static string Build(string dir, IEnumerable<CompSpec> comps, string appVersion = "0.0.0-test", Action<JObj> tweak = null)
        {
            Directory.CreateDirectory(dir);
            var carr = new List<object>();
            foreach (var c in comps)
            {
                string zipName = c.Name + ".zip";
                string zipPath = Path.Combine(dir, zipName);
                using (var fs = new FileStream(zipPath, FileMode.CreateNew))
                using (var z = new ZipArchive(fs, ZipArchiveMode.Create))
                {
                    foreach (var f in c.Files.OrderBy(x => x.Path, StringComparer.Ordinal))
                    {
                        if (f.Packed) continue;
                        var e = z.CreateEntry(f.Path, CompressionLevel.Optimal);
                        e.LastWriteTime = new DateTimeOffset(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);
                        using (var s = e.Open()) s.Write(f.Data, 0, f.Data.Length);
                    }
                    if (c.Files.Any(x => x.Packed))
                    {
                        // 1.0: the packed files back to back, in manifest order, as one LZMA stream (stored, not deflated)
                        var all = new MemoryStream();
                        foreach (var f in c.Files.OrderBy(x => x.Path, StringComparer.Ordinal))
                            if (f.Packed) all.Write(f.Data, 0, f.Data.Length);
                        var pk = TestLzma.EncodeLiterals(all.ToArray());
                        var e = z.CreateEntry(TestLzma.PackName, CompressionLevel.NoCompression);
                        e.LastWriteTime = new DateTimeOffset(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);
                        using (var s = e.Open()) s.Write(pk, 0, pk.Length);
                        if (!c.NoPackIndex)
                        {
                            var sb = new StringBuilder();
                            foreach (var f in c.Files.OrderBy(x => x.Path, StringComparer.Ordinal))
                                if (f.Packed) sb.Append(c.BadPackIndex ? f.Data.Length + 1 : f.Data.Length).Append('\t').Append(f.Path).Append('\n');
                            var ib = new UTF8Encoding(false).GetBytes(sb.ToString());
                            var ie = z.CreateEntry(TestLzma.PackName + PayloadExtractor.PackIndexSuffix, CompressionLevel.Optimal);
                            ie.LastWriteTime = new DateTimeOffset(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);
                            using (var s = ie.Open()) s.Write(ib, 0, ib.Length);
                        }
                    }
                }
                var files = c.Files.OrderBy(x => x.Path, StringComparer.Ordinal).Select(f =>
                {
                    var o = new JObj().Add("path", f.Path).Add("size", (long)f.Data.Length).Add("md5", SafeFs.Md5Hex(f.Data)).Add("sourceMd5", SafeFs.Md5Hex(f.Data));
                    if (f.Role != null) o.Add("role", f.Role);
                    if (f.Packed) o.Add("packed", true);
                    return (object)o;
                }).ToList();
                var jc = new JObj().Add("name", c.Name).Add("resource", "payload/" + zipName).Add("dirName", c.DirName).Add("target", c.Target)
                    .Add("zipSize", new FileInfo(zipPath).Length).Add("zipMd5", SafeFs.Md5File(zipPath)).Add("fileCount", (long)c.Files.Count)
                    .Add("totalBytes", c.Files.Sum(f => (long)f.Data.Length)).Add("maxPathLen", (long)c.Files.Max(f => f.Path.Length)).Add("files", files);
                if (c.Files.Any(x => x.Packed)) jc.Add("packEntry", TestLzma.PackName);
                carr.Add(jc);
            }
            var m = new JObj().Add("format", 1L).Add("appVersion", appVersion).Add("components", carr);
            if (tweak != null) tweak(m);
            File.WriteAllText(Path.Combine(dir, "MANIFEST.json"), Json.Write(m, true), new UTF8Encoding(false));
            return dir;
        }

        /// <summary>The standard test payload: two small fake runtimes and an INST with the real (copied) estimator DLLs,
        /// lmw_install.py, the bounds DB, gpucheck and the fake bake program (h2lm-bake.exe + fake_gpu_bake.py + bake_params.txt).</summary>
        public static List<CompSpec> Standard(Ctx c, string tag = "a")
        {
            var rnd = new Random(1234);
            Func<int, byte[]> blob = n => { var b = new byte[n]; rnd.NextBytes(b); return b; };
            // a small extra runtime component (the app no longer needs a shell runtime; the pack and extraction tests still want a second rt component)
            var pw = new CompSpec { Name = "rt-tool-test", DirName = "tool-test-" + tag + "1111111", Target = "rt" };
            pw.Files.Add(new FileSpec("tool.exe", blob(5000)));
            pw.Files.Add(new FileSpec("tool_core.dll", blob(9000)));
            pw.Files.Add(new FileSpec("data/tool_data/tool_data.cfg", "fake = 1"));
            pw.Files.Add(new FileSpec("en-US/notes.txt", "not a key file"));
            var py = new CompSpec { Name = "rt-py-test", DirName = "py310-" + tag + "2222222", Target = "rt" };
            py.Files.Add(new FileSpec("py.exe", blob(4000)));
            py.Files.Add(new FileSpec("python310.dll", blob(7000)));
            py.Files.Add(new FileSpec("python310._pth", "python310.zip\n.\nsite-packages\nimport site\n"));
            py.Files.Add(new FileSpec("site-packages/numpy/_core/_multiarray_umath.cp310-win_amd64.pyd", blob(3000)));
            py.Files.Add(new FileSpec("site-packages/numpy/__init__.py", "# fake"));
            var inst = new CompSpec { Name = "engine-test", DirName = "0.0.0-" + tag + "3333333", Target = "inst" };
            inst.Files.Add(new FileSpec("engine_v373/h2lm-bake.exe", File.ReadAllBytes(c.FakeBakeExe)));
            inst.Files.Add(new FileSpec("engine_v373/fake_gpu_bake.py", File.ReadAllBytes(c.Fixture("fake_gpu_bake.py"))));
            inst.Files.Add(new FileSpec("engine_v373/bake_params.txt", c.ParamsText()));
            inst.Files.Add(new FileSpec("engine_v373/v014-inject-estimator/gpulm_estimator.dll", File.ReadAllBytes(c.FxProdDll), "dllslot"));
            inst.Files.Add(new FileSpec("engine_v373/v043-tagwriter/dll/gpulm_estimator.dll", File.ReadAllBytes(c.FxSkelDll), "dllslot"));
            inst.Files.Add(new FileSpec("engine_v373/v043-tagwriter/lmw_install.py", File.ReadAllBytes(c.FxLmwInstall)));
            inst.Files.Add(new FileSpec("_research/ao/dev_AO/v014-inject-estimator/gpulm_estimator.dll", File.ReadAllBytes(c.FxProdDll)));   // no role: found by name
            inst.Files.Add(new FileSpec("h2v_scenery_bounds.db", File.ReadAllBytes(c.FxBoundsDb), "boundsdb"));
            if (c.FxGpuCheck != null) inst.Files.Add(new FileSpec("gpucheck/gpucheck.exe", File.ReadAllBytes(c.FxGpuCheck), "gpucheck"));
            inst.Files.Add(new FileSpec("osoyoos/readme.txt", "fake engine file"));
            return new List<CompSpec> { pw, py, inst };
        }
    }
}

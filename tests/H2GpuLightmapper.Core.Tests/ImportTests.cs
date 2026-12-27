using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using H2GpuLightmapper.Core.Import;
using H2GpuLightmapper.Core.Payload;
using H2GpuLightmapper.Core.Run;
using H2GpuLightmapper.Core.Safety;
using H2GpuLightmapper.Core.Util;
using static H2GpuLightmapper.Core.Tests.Program;

namespace H2GpuLightmapper.Core.Tests
{
    /// <summary>Geometry import: the error / warning classifier, the pipe line splitter (fed recorded tool.exe output) and the
    /// level / tool resolution. No tool run.</summary>
    internal static class ImportTests
    {
        public static IEnumerable<KeyValuePair<string, Action>> All()
        {
            yield return T("import: classifier (tool's ### ERROR / ### WARNING / EXCEPTION / assert lines; 'distance error:' is not an error)", Classifier);
            yield return T("import: recorded tool output -> progress rewrites dropped, warnings kept, same result for any chunk size", Recorded);
            yield return T("import: recorded failed import (lines ending CR CR LF) -> 2 errors", Failed);
            yield return T("import: two streams, unterminated last line, capped history", StreamsAndCap);
            yield return T("import: backup of the BSP + scenario before tool runs (name, manifest, not a lightmap restore candidate, retention)", Backup);
            yield return T("import: a backup that fails blocks the import (tool is not started)", BackupBlocks);
            yield return T("import: resolve the level (.ASS / data folder / structure folder) and the tool; refusals", Resolve);
        }

        private static void Classifier()
        {
            var errors = new[]
            {
                "### ERROR structure import pipeline failed for scenarios\\multi\\x\\x",
                "building pvs... 22% /      ### ERROR structure visibility building failed for x",
                "### FATAL ERROR tool overflowed maximum (count==5 at a.cpp #3)",
                "### ASSERTION FAILED: c:\\mcc\\a.cpp,#12: x>0",
                "EXCEPTION halt in c:\\mcc\\main.c,#100",
                "ERROR: cannot read the file",
                "Error: instance x have a unknown type.",
                "couldn't build structure audibility",
                "unable to add string for string id 'x'",
                "'x' is HORKED (1 structure and 2 instance bad surfaces)",
            };
            var warnings = new[]
            {
                "### WARNING shader 'x' (scenarios\\shaders\\x) wasn't in a collection",
                "### WARNING triangle thrown outside bsp",
                "14.939 ### WARNING triangle thrown outside bsp",
                "###WARNING string identifier truncated",
                "WARNING: Marker x has no geometry. Radius will be set as 2",
                "Warning: Unknown physic shape for x. Assuming 'mesh'.",
                "### found a material name exactly the same as its shader name, this is an old JMS file",
            };
            var infos = new[]
            {
                "average cluster distance error: 0.02", "maximum cluster distance error: 0.05", "--- cyclotron.ass", "processing environment geometry...",
                "=== saving imported structure scenarios\\multi\\x\\x", "    78 portals, 31 clusters and 1403 subclusters.",
                "telnet: transport_endpoint_bind() failed on telnet console endpoint", "",
            };
            foreach (var s in errors) Assert.Eq(Severity.Error, ToolOutputClassifier.Classify(s), "error: " + s);
            foreach (var s in warnings) Assert.Eq(Severity.Warning, ToolOutputClassifier.Classify(s), "warning: " + s);
            foreach (var s in infos) Assert.Eq(Severity.Info, ToolOutputClassifier.Classify(s), "info: " + s);
        }

        private static byte[] Fixture(string name) { return File.ReadAllBytes(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "fixtures", name)); }

        private static ToolOutput Feed(byte[] data, int chunk)
        {
            var o = new ToolOutput();
            var buf = new byte[chunk];
            for (int i = 0; i < data.Length; i += chunk)
            {
                int n = Math.Min(chunk, data.Length - i);
                Array.Copy(data, i, buf, 0, n);
                o.Add(buf, n, false);
            }
            o.Complete();
            return o;
        }

        private static List<ToolLine> Lines(ToolOutput o) { long c = 0; return o.ReadNew(ref c, int.MaxValue); }

        private static void Recorded()
        {
            var data = Fixture("import_structure.bin");
            var whole = Feed(data, data.Length);
            var lines = Lines(whole);
            string all = whole.Text();
            int raw = data.Count(b => b == (byte)'\r');
            Assert.True(raw > 100 && lines.Count < 60, "progress rewrites are not lines: " + raw + " CRs, " + lines.Count + " lines");
            int want = Count(Encoding.ASCII.GetString(data), "### WARNING");
            Assert.True(want > 20, "the recording has warnings");
            Assert.Eq(want, lines.Count(l => l.Severity == Severity.Warning && l.Text.Contains("### WARNING")), "every warning is a line");
            Assert.Eq(0, whole.Errors, "no errors");
            Assert.NotContains(all, "%", "no progress text in the log");
            Assert.Contains(all, "maximum cluster distance error: 0.05", "info line");
            Assert.Contains(all, "=== saving imported structure", "text after an erased progress bar");
            Assert.True(whole.Progress.Length > 0, "the newest progress text is kept");
            foreach (int chunk in new[] { 1, 7, 4096 })
                Assert.Seq(lines.Select(l => l.Text).ToList(), Lines(Feed(data, chunk)).Select(l => l.Text).ToList(), "chunk " + chunk);
        }

        private static int Count(string hay, string needle)
        {
            int n = 0;
            for (int i = hay.IndexOf(needle, StringComparison.Ordinal); i >= 0; i = hay.IndexOf(needle, i + needle.Length, StringComparison.Ordinal)) n++;
            return n;
        }

        private static void Failed()
        {
            foreach (int chunk in new[] { 1, 3, 1000 })
            {
                var o = Feed(Fixture("import_failed.bin"), chunk);
                Assert.Eq(2, o.Errors, "errors, chunk " + chunk);
                Assert.Eq(4, Lines(o).Count, "lines, chunk " + chunk);
            }
        }

        private static void StreamsAndCap()
        {
            var o = new ToolOutput(100);
            byte[] a = Encoding.ASCII.GetBytes("half of "), b = Encoding.ASCII.GetBytes("### WARNING from stderr\r\r\n"), c = Encoding.ASCII.GetBytes("a line\r\nlast without end");
            o.Add(a, a.Length, false);
            o.Add(b, b.Length, true);
            o.Add(c, c.Length, false);
            o.Complete();
            Assert.Seq(new[] { "### WARNING from stderr", "half of a line", "last without end" }, Lines(o).Select(l => l.Text).ToList(), "the streams do not mix inside a line");
            long cursor = 0;
            Assert.Eq(2, o.ReadNew(ref cursor, 2).Count, "batch");
            Assert.Eq(1, o.ReadNew(ref cursor, 2).Count, "rest");
            var n = Encoding.ASCII.GetBytes(string.Join("", Enumerable.Range(0, 500).Select(i => "### ERROR " + i + "\n")));
            o.Add(n, n.Length, false);
            Assert.Eq(500, o.Errors, "the counter keeps counting past the cap");
            var rest = o.ReadNew(ref cursor, int.MaxValue);
            Assert.True(rest.Count <= 100 && rest[rest.Count - 1].Text == "### ERROR 499", "capped, newest kept: " + rest.Count);
            Assert.Contains(o.Text(), "older lines dropped", "the saved log says so");
        }

        private static ImportTarget Kit(string name)
        {
            // tool.exe is not a program: starting it throws Win32Exception, which shows whether the import got as far as tool
            C.Sb.File(name + @"\tool.exe", "not a program");
            C.Sb.Dir(name + @"\tags");
            return StructureImport.Resolve(null, C.Sb.File(name + @"\data\scenarios\multi\one\structure\one.ASS", "x"), null, null);
        }

        private static void Backup()
        {
            var t = Kit("impbak");
            string work = ShellPaths.WorkOf(t.Root), ui = TagBackup.UiRoot(work);
            var at = new DateTime(2026, 12, 27, 10, 20, 30);
            Assert.True(TagBackup.CreateForImport(work, t.TagDir, t.ScenarioRel, t.Bsp, at) == null, "a first import has nothing to copy");
            C.Sb.File(@"impbak\tags\scenarios\multi\one\one.scenario_structure_bsp", "old bsp");
            C.Sb.File(@"impbak\tags\scenarios\multi\one\one.scenario", "old scenario");

            var b = TagBackup.CreateForImport(work, t.TagDir, t.ScenarioRel, t.Bsp, at);
            Assert.Eq(Path.Combine(ui, "one_one_before_import_20261227_102030"), b.Dir, "name");
            Assert.Seq(new[] { "one.scenario_structure_bsp", "one.scenario" }, b.Files.Select(f => f.Key).ToList(), "files");
            Assert.Eq("old bsp", File.ReadAllText(Path.Combine(b.Dir, "one.scenario_structure_bsp")), "bsp copy");
            Assert.Eq("old scenario", File.ReadAllText(Path.Combine(b.Dir, "one.scenario")), "scenario copy");
            var j = Json.ReadObjFile(Path.Combine(b.Dir, "backup.json"));
            Assert.Eq("BeforeImport", j.Str("kind"), "kind");
            Assert.Eq("one_one_import", j.Str("prefix"), "prefix");
            Assert.Eq(0, TagRestore.Candidates(work, TagSet.For(t.Root, t.ScenarioRel, t.Bsp)).Count, "Restore previous lightmap does not offer it");

            // Run makes it before tool is started (here tool cannot start)
            var output = new ToolOutput();
            Assert.Throws<System.ComponentModel.Win32Exception>(() => StructureImport.Run(t, output, CancellationToken.None, true, at.AddSeconds(1)), "tool is reached");
            Assert.True(File.Exists(Path.Combine(ui, "one_one_before_import_20261227_102031", "one.scenario_structure_bsp")), "made by Run");
            Assert.Contains(output.Text(), "backup: copied one.scenario_structure_bsp, one.scenario to " + Path.Combine(ui, "one_one_before_import_20261227_102031"), "the log says what and where");
            int had = Directory.GetDirectories(ui).Length;
            Assert.Throws<System.ComponentModel.Win32Exception>(() => StructureImport.Run(t, new ToolOutput(), CancellationToken.None, false, at.AddSeconds(2)), "tool is reached");
            Assert.Eq(had, Directory.GetDirectories(ui).Length, "switched off: no backup");

            // the bake backups' retention: the oldest + the newest 5 of this BSP
            for (int i = 10; i < 18; i++) TagBackup.CreateForImport(work, t.TagDir, t.ScenarioRel, t.Bsp, at.AddMinutes(i));
            TempJanitor.PruneUiBackups(work, TagBackup.ImportPrefix("one", "one"));
            var left = Directory.GetDirectories(ui).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToList();
            Assert.Eq(6, left.Count, "kept: " + string.Join(", ", left));
            Assert.Eq("one_one_before_import_20261227_102030", left[0], "the original is kept");
        }

        private static void BackupBlocks()
        {
            var t = Kit("impblk");
            C.Sb.File(@"impblk\tags\scenarios\multi\one\one.scenario_structure_bsp", "old bsp");
            C.Sb.File(@"impblk\tags\scenarios\multi\one\one.scenario", "old scenario");
            string ui = TagBackup.UiRoot(ShellPaths.WorkOf(t.Root));
            var output = new ToolOutput();
            using (new FileStream(t.BspTag, FileMode.Open, FileAccess.Read, FileShare.None))      // the copy cannot read it
            {
                var e = Assert.Throws<ImportRefused>(() => StructureImport.Run(t, output, CancellationToken.None), "refused, tool not started");
                Assert.Contains(e.Message, "the import was not started", "says so");
            }
            Assert.Contains(output.Text(), "backup before the import failed", "in the log");
            Assert.True(!Directory.Exists(ui) || Directory.GetDirectories(ui).All(d => d.Contains(TagBackup.TmpMarker)), "no folder that looks like a complete backup");
            Assert.Eq("old bsp", File.ReadAllText(t.BspTag), "tag untouched");
        }

        private static void Resolve()
        {
            string root = C.Sb.Dir("imp");
            C.Sb.File(@"imp\tool.exe", "x");
            C.Sb.File(@"imp\tool_fast.exe", "x");
            C.Sb.Dir(@"imp\tags");
            string ass = C.Sb.File(@"imp\data\scenarios\multi\one\structure\one.ASS", "x");
            C.Sb.File(@"imp\data\scenarios\multi\one\structure\backup\old.ASS", "x");
            C.Sb.File(@"imp\data\scenarios\solo\two\structure\bsp_00.ASS", "x");
            C.Sb.File(@"imp\data\scenarios\solo\two\structure\bsp_01.ASS", "x");
            string one = Path.Combine(root, @"data\scenarios\multi\one"), two = Path.Combine(root, @"data\scenarios\solo\two");

            foreach (var path in new[] { ass, one, one + @"\structure", "\"" + one + "\\\"" })
            {
                var t = StructureImport.Resolve(root, path, null, null);
                Assert.Seq(new[] { "structure-new", @"scenarios\multi\one", "one" }, t.Arguments, "arguments for " + path);
                Assert.Eq(Path.Combine(root, "tool.exe"), t.Tool, "default tool");
                Assert.Eq(@"scenarios\multi\one\one", t.ScenarioRel, "scenario");
                Assert.Eq(Path.Combine(root, @"tags\scenarios\multi\one\one.scenario_structure_bsp"), t.BspTag, "bsp tag");
            }
            Assert.Eq(root, StructureImport.Resolve(null, ass, null, "tool_fast").Root, "the kit comes from the path");
            Assert.Eq(Path.Combine(root, "tool_fast.exe"), StructureImport.Resolve(null, ass, null, Path.Combine(root, "tool_fast.exe")).Tool, "full tool path");
            Assert.Eq("bsp_01", StructureImport.Resolve(root, two, "BSP_01", null).Bsp, "--bsp picks");
            Assert.Contains(Assert.Throws<ImportRefused>(() => StructureImport.Resolve(root, two, null, null), "two files").Message, "bsp_00, bsp_01", "lists them");
            Assert.Throws<ImportRefused>(() => StructureImport.Resolve(root, two, "nope", null), "no such bsp");
            Assert.Throws<ImportRefused>(() => StructureImport.Resolve(root, ass, "other", null), "bsp does not match the file");
            Assert.Throws<ImportRefused>(() => StructureImport.Resolve(root, ass, null, "guerilla.exe"), "not a tool");
            Assert.Throws<ImportRefused>(() => StructureImport.Resolve(root, ass, null, Path.Combine(C.Sb.Root, "tool.exe")), "tool outside the kit");
            Assert.Throws<ImportRefused>(() => StructureImport.Resolve(root, root + @"\data\scenarios\multi\one\structure\backup\old.ASS", null, null), "not directly in structure\\");
            Assert.Throws<ImportRefused>(() => StructureImport.Resolve(root, C.Sb.File(@"imp\elsewhere\structure\z.ASS", "x"), null, null), "outside data");
            Assert.Throws<ImportRefused>(() => StructureImport.Resolve(root, Path.Combine(root, "data"), null, null), "no .ASS there");
        }
    }
}

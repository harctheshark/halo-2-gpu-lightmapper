// Geometry (structure BSP) import: "tool structure-new <scenario directory> <bsp name>" for <root>\data\<dir>\structure\<bsp>.ASS,
// run with its output in pipes and no visible console. Writing tool's progress to a console window makes the same import several
// times slower; redirected output does not change the tags. The arguments are exactly what a user types, nothing is added.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using H2GpuLightmapper.Core.Payload;
using H2GpuLightmapper.Core.Run;
using H2GpuLightmapper.Core.Safety;
using H2Lm.Proc;

namespace H2GpuLightmapper.Core.Import
{
    public sealed class ImportRefused : Exception { public ImportRefused(string m) : base(m) { } }

    public sealed class ImportTarget
    {
        public string Root;          // the editing kit (tool.exe, data\, tags\)
        public string Tool;          // full path of tool.exe / tool_fast.exe in Root
        public string AssFile;       // <Root>\data\<ScenarioDir>\structure\<Bsp>.ASS
        public string ScenarioDir;   // relative, e.g. scenarios\multi\cyclotron
        public string Bsp;

        public string ScenarioRel { get { return Path.Combine(ScenarioDir, Path.GetFileName(ScenarioDir)); } }
        public string TagDir { get { return Path.Combine(Root, "tags", ScenarioDir); } }
        public string BspTag { get { return Path.Combine(TagDir, Bsp + ".scenario_structure_bsp"); } }
        public string ScenarioTag { get { return Path.Combine(Root, "tags", ScenarioRel + ".scenario"); } }
        public IList<string> Arguments { get { return new[] { "structure-new", ScenarioDir, Bsp }; } }
        public string CommandText { get { return JobProcess.BuildCommandLine(Path.GetFileName(Tool), Arguments); } }
    }

    public sealed class ImportResult
    {
        public int ExitCode = -1;
        public double Seconds;
        public bool Cancelled, PipelineFailed, BspWritten;
        public int Errors, Warnings;
        public string WarningsFile;      // tool's <name>_warnings.wrl written by this run, or null
        public BackupResult Backup;      // what was copied before tool ran; null when switched off or there was nothing to copy

        /// <summary>tool exits 0 even when the import failed, so success also needs the BSP tag to have been written and no
        /// "the pipeline failed" line.</summary>
        public bool Succeeded { get { return !Cancelled && ExitCode == 0 && !PipelineFailed && BspWritten; } }

        public string Describe()
        {
            string what = Cancelled ? "cancelled" : Succeeded ? "imported" : "FAILED"
                        + (ExitCode != 0 ? " (tool ended with " + ProcessRunner.FormatExit(ExitCode) + (ProcessRunner.Describe(ExitCode) != null ? ", " + ProcessRunner.Describe(ExitCode) : "") + ")"
                           : !BspWritten ? " (no BSP tag was written)" : "");
            return what + " -- exit code " + ProcessRunner.FormatExit(ExitCode) + ", " + Seconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " s, "
                   + Errors + " error(s), " + Warnings + " warning(s)";
        }
    }

    public static class StructureImport
    {
        public static readonly string[] ToolNames = { "tool.exe", "tool_fast.exe" };

        /// <summary>The folder that holds the .ASS files for a picked path: the structure folder itself or the level's data folder above it.</summary>
        private static string StructureDirOf(string dir)
        {
            string sub = Path.Combine(dir, "structure");
            return Directory.Exists(sub) ? sub : dir;
        }

        /// <summary>The .ASS files a picked level folder offers (top level of its structure folder only; backups in sub-folders are not listed).</summary>
        public static List<string> ListAss(string dir)
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return new List<string>();
            return Directory.GetFiles(StructureDirOf(dir)).Where(f => f.EndsWith(".ass", StringComparison.OrdinalIgnoreCase))
                            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>The kit a path under ...\data\ belongs to: the nearest folder above it that has data\ (on the way to the path) and tool.exe or tool_fast.exe.</summary>
        public static string RootOf(string path)
        {
            for (string d = Path.GetFullPath(path); d != null; d = Path.GetDirectoryName(d))
            {
                string parent = Path.GetDirectoryName(d);
                if (parent != null && string.Equals(Path.GetFileName(d), "data", StringComparison.OrdinalIgnoreCase)
                    && ToolNames.Any(n => File.Exists(Path.Combine(parent, n)))) return parent;
            }
            return null;
        }

        /// <param name="root">the editing kit, or null to take it from the path</param>
        /// <param name="path">a .ASS file, the level's data folder or its structure folder</param>
        /// <param name="bsp">picks one .ASS when the folder has several; may be null</param>
        /// <param name="tool">"tool", "tool_fast" (with or without .exe) or a full path inside the kit; null = tool.exe</param>
        public static ImportTarget Resolve(string root, string path, string bsp, string tool)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new ImportRefused("pick the level's .ASS file or its data folder");
            string full;
            try { full = Path.GetFullPath(path.Trim().Trim('"')).TrimEnd('\\'); }
            catch (Exception e) { throw new ImportRefused("not a path: " + path + " (" + e.Message + ")"); }
            string ass;
            if (File.Exists(full))
            {
                if (!full.EndsWith(".ass", StringComparison.OrdinalIgnoreCase)) throw new ImportRefused("not an .ASS file: " + full);
                ass = full;
                if (bsp != null && !string.Equals(bsp, Path.GetFileNameWithoutExtension(ass), StringComparison.OrdinalIgnoreCase))
                    throw new ImportRefused("the BSP name " + bsp + " does not match the file " + Path.GetFileName(ass));
            }
            else if (Directory.Exists(full))
            {
                var all = ListAss(full);
                if (all.Count == 0) throw new ImportRefused("no .ASS file in " + StructureDirOf(full));
                var hit = bsp == null ? (all.Count == 1 ? all[0] : null)
                                      : all.FirstOrDefault(f => string.Equals(Path.GetFileNameWithoutExtension(f), bsp, StringComparison.OrdinalIgnoreCase));
                if (hit == null) throw new ImportRefused((bsp == null ? "several .ASS files, pick one BSP: " : "no " + bsp + ".ASS; there are: ")
                                                         + string.Join(", ", all.Select(Path.GetFileNameWithoutExtension)));
                ass = hit;
            }
            else throw new ImportRefused("not found: " + full);

            if (root == null) root = RootOf(ass);
            if (root == null) throw new ImportRefused("the .ASS is not under the data folder of an editing kit: " + ass);
            root = Path.GetFullPath(root).TrimEnd('\\');
            string data = Path.Combine(root, "data") + "\\";
            if (!ass.StartsWith(data, StringComparison.OrdinalIgnoreCase)) throw new ImportRefused("the .ASS must be under " + data + " (tool reads it from there): " + ass);
            string structure = Path.GetDirectoryName(ass), level = Path.GetDirectoryName(structure);
            if (!string.Equals(Path.GetFileName(structure), "structure", StringComparison.OrdinalIgnoreCase) || level.Length < data.Length)
                throw new ImportRefused("tool expects the .ASS in the level's structure folder (data\\<level>\\structure\\<bsp>.ASS): " + ass);
            if (!Directory.Exists(Path.Combine(root, "tags"))) throw new ImportRefused("no tags folder in " + root);

            string name = string.IsNullOrWhiteSpace(tool) ? "tool.exe" : tool.Trim().Trim('"');
            if (!name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name += ".exe";
            string exe = Path.GetFullPath(Path.IsPathRooted(name) ? name : Path.Combine(root, name));
            if (!ToolNames.Contains(Path.GetFileName(exe), StringComparer.OrdinalIgnoreCase)) throw new ImportRefused("the tool must be tool.exe or tool_fast.exe: " + exe);
            if (!string.Equals(Path.GetDirectoryName(exe), root, StringComparison.OrdinalIgnoreCase)) throw new ImportRefused("the tool must be the one in the editing kit " + root + ": " + exe);
            if (!File.Exists(exe)) throw new ImportRefused("not found: " + exe);

            return new ImportTarget { Root = root, Tool = exe, AssFile = ass, ScenarioDir = level.Substring(data.Length), Bsp = Path.GetFileNameWithoutExtension(ass) };
        }

        /// <summary>
        /// Runs the import, feeding <paramref name="output"/>. Refuses (<see cref="SafetyException"/>) while a bake runs on this kit and
        /// holds the bake lock for the duration. With <paramref name="backup"/> the BSP tag and the scenario are first copied to
        /// WORK\_TAGBAK_ui (<see cref="TagBackup.CreateForImport"/>); when that fails the import does not start. A cancel kills the whole tool process tree at once, except once tool has started saving
        /// the tags: then it is left to finish, so no tag is left half written.
        /// </summary>
        public static ImportResult Run(ImportTarget t, ToolOutput output, CancellationToken cancel, bool backup = true, DateTime? now = null)
        {
            string work = ShellPaths.WorkOf(t.Root);
            using (TagWriteGate.Enter(work, "the geometry import", t.ScenarioRel))
            {
                BackupResult saved = backup ? Backup(t, work, output, now ?? DateTime.Now) : null;
                if (!backup) output.Note("backup: switched off, nothing was copied before the import", Severity.Warning);
                var r = RunUnlocked(t, output, cancel);
                r.Backup = saved;
                if (saved != null)
                {
                    try { TempJanitor.PruneUiBackups(work, TagBackup.ImportPrefix(Path.GetFileName(t.ScenarioDir), t.Bsp)); }
                    catch (Exception) { }      // retention is best effort: the import is done
                }
                return r;
            }
        }

        private static BackupResult Backup(ImportTarget t, string work, ToolOutput output, DateTime now)
        {
            BackupResult b;
            try { b = TagBackup.CreateForImport(work, t.TagDir, t.ScenarioRel, t.Bsp, now); }
            catch (Exception e)
            {
                string why = "the backup before the import failed, so the import was not started: " + e.Message;
                output.Note(why, Severity.Error);
                throw new ImportRefused(why);
            }
            if (b == null) output.Note("backup: nothing to copy (no " + t.Bsp + ".scenario_structure_bsp and no scenario tag yet)");
            else output.Note("backup: copied " + string.Join(", ", b.Files.Select(f => f.Key)) + " to " + b.Dir);
            return b;
        }

        private static ImportResult RunUnlocked(ImportTarget t, ToolOutput output, CancellationToken cancel)
        {
            var r = new ImportResult();
            bool saving = false, deferred = false;
            var chain = output.OnLine;
            output.OnLine = l =>
            {
                if (l.Text.IndexOf("### ERROR structure import pipeline failed", StringComparison.Ordinal) >= 0
                    || l.Text.IndexOf("### ERROR unable to save structure", StringComparison.Ordinal) >= 0
                    || l.Text.IndexOf("### ERROR unable to create new structure", StringComparison.Ordinal) >= 0) r.PipelineFailed = true;
                if (l.Text.IndexOf("=== saving imported structure", StringComparison.Ordinal) >= 0) Volatile.Write(ref saving, true);
                if (chain != null) chain(l);
            };
            var env = ChildEnvironment.ForTool();
            ProcessRunner.EnsureQuietErrorMode();
            var start = DateTime.UtcNow;
            var sw = Stopwatch.StartNew();
            try
            {
                var o = new JobProcessOptions
                {
                    FileName = t.Tool, Arguments = t.Arguments, WorkingDirectory = t.Root, Environment = env,
                    OnRawOutput = output.Add,
                };
                using (var jp = JobProcess.Start(o))
                {
                    while (!jp.WaitForExit(100))
                    {
                        if (!cancel.IsCancellationRequested || r.Cancelled) continue;
                        if (!Volatile.Read(ref saving)) { r.Cancelled = true; jp.Terminate(); }
                        else if (!deferred) { deferred = true; output.Note("cancel: tool is saving the tags; it is left to finish", Severity.Warning); }
                    }
                    r.ExitCode = unchecked((int)jp.ExitCode);
                }
                output.Complete();
            }
            finally { output.OnLine = chain; }
            r.Seconds = sw.Elapsed.TotalSeconds;
            r.BspWritten = WrittenSince(t.BspTag, start);
            r.Errors = output.Errors;
            r.Warnings = output.Warnings;
            r.WarningsFile = Directory.GetFiles(t.Root, "*_warnings.wrl").Where(f => WrittenSince(f, start))
                                      .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
            return r;
        }

        private static bool WrittenSince(string file, DateTime startUtc)
        {
            return File.Exists(file) && File.GetLastWriteTimeUtc(file) >= startUtc.AddSeconds(-2);
        }
    }
}

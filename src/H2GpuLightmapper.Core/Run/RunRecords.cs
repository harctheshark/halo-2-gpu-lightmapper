// S2.3 run records: RUN\status.json (state, phase, reason...) and WORK\standalone\current_run.json (which shell owns the
// running bake), so a second window can re-attach read-only (tail bake.log + poll status.json) and startup recovery can
// find a run whose shell died (power loss, the 8 h auto-shutdown, a crash). Both are written atomically (temp + replace).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using H2GpuLightmapper.Core.Payload;
using H2GpuLightmapper.Core.Util;

namespace H2GpuLightmapper.Core.Run
{
    public enum RunState { Preparing, Waiting, Running, Done, Failed, Cancelled, Interrupted }

    /// <summary>RUN\status.json. Keys: schema, runTag, state (PREPARING|WAITING|RUNNING|DONE|FAILED|CANCELLED|INTERRUPTED), step,
    /// phase, phaseTitle, inTagWrite, cancelRequested, cancelDeferred, startedUtc, updatedUtc, endedUtc, exitCode, reason,
    /// waitingFor, shellPid, shellStartUtc, scenario, bsp, worker, backupDir, installBackupDir, marker, notes[], guardFails[],
    /// extra{} (free-form, for S3.x).</summary>
    public sealed class RunStatus
    {
        public string RunDir, RunTag, Scenario, Bsp;
        public int Worker;
        public RunState State = RunState.Preparing;
        public string Step, Phase, PhaseTitle, Reason, WaitingFor, BackupDir, InstallBackupDir, Marker;
        /// <summary>1.7.2: set while a SECOND pass of the bake runs (the capture path after the bake from the tags, or the tool
        /// write-back's own re-bake), so the status line says so instead of looking stuck on the step before it. null otherwise.</summary>
        public string Pass;
        public bool InTagWrite, CancelRequested, CancelDeferred;
        public DateTime StartedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow;
        public DateTime? EndedUtc;
        public int? ExitCode;
        public int ShellPid = ProcessInfo.CurrentPid;
        public long ShellStartTicks = ProcessInfo.CurrentStartUtcTicks;
        public List<string> Notes = new List<string>();
        public List<string> GuardFails = new List<string>();
        public JObj Extra = new JObj();

        public string PathOf { get { return System.IO.Path.Combine(RunDir, "status.json"); } }
        public bool IsFinal { get { return State == RunState.Done || State == RunState.Failed || State == RunState.Cancelled || State == RunState.Interrupted; } }

        public JObj ToJObj()
        {
            return new JObj().Add("schema", 1).Add("runTag", RunTag).Add("state", State.ToString().ToUpperInvariant()).Add("step", Step)
                .Add("phase", Phase).Add("phaseTitle", PhaseTitle).Add("pass", Pass).Add("inTagWrite", InTagWrite).Add("cancelRequested", CancelRequested)
                .Add("cancelDeferred", CancelDeferred).Add("startedUtc", StartedUtc).Add("updatedUtc", UpdatedUtc).Add("endedUtc", EndedUtc)
                .Add("exitCode", ExitCode).Add("reason", Reason).Add("waitingFor", WaitingFor).Add("shellPid", ShellPid)
                .Add("shellStartUtc", ProcessInfo.FormatTicks(ShellStartTicks)).Add("scenario", Scenario).Add("bsp", Bsp).Add("worker", Worker)
                .Add("backupDir", BackupDir).Add("installBackupDir", InstallBackupDir).Add("marker", Marker)
                .Add("notes", Notes).Add("guardFails", GuardFails).Add("extra", Extra);
        }

        public void Save()
        {
            UpdatedUtc = DateTime.UtcNow;
            string text;
            lock (this) text = Json.Write(ToJObj(), true);
            SafeFs.WriteAllTextAtomic(PathOf, text);
        }

        public static RunStatus Load(string runDir)
        {
            var j = Json.ReadObjFile(System.IO.Path.Combine(runDir, "status.json"));
            if (j == null) return null;
            var s = new RunStatus { RunDir = runDir };
            s.RunTag = j.Str("runTag"); s.Scenario = j.Str("scenario"); s.Bsp = j.Str("bsp"); s.Worker = j.Int("worker") ?? 0;
            RunState st;
            if (Enum.TryParse(j.Str("state") ?? "", true, out st)) s.State = st;
            s.Step = j.Str("step"); s.Phase = j.Str("phase"); s.PhaseTitle = j.Str("phaseTitle"); s.Pass = j.Str("pass"); s.Reason = j.Str("reason");
            s.WaitingFor = j.Str("waitingFor"); s.BackupDir = WorkMigration.Rebase(j.Str("backupDir")); s.InstallBackupDir = WorkMigration.Rebase(j.Str("installBackupDir")); s.Marker = WorkMigration.Rebase(j.Str("marker"));   // 0.6.12: recorded under the old work folder name
            s.InTagWrite = j.Bool("inTagWrite") == true; s.CancelRequested = j.Bool("cancelRequested") == true; s.CancelDeferred = j.Bool("cancelDeferred") == true;
            s.ExitCode = j.Int("exitCode"); s.ShellPid = j.Int("shellPid") ?? 0;
            s.ShellStartTicks = ParseTicks(j.Str("shellStartUtc"));
            DateTime d;
            if (DateTime.TryParse(j.Str("startedUtc"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out d)) s.StartedUtc = d;
            if (DateTime.TryParse(j.Str("endedUtc"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out d)) s.EndedUtc = d;
            if (j.Arr("notes") != null) foreach (var n in j.Arr("notes")) s.Notes.Add(Convert.ToString(n));
            if (j.Arr("guardFails") != null) foreach (var n in j.Arr("guardFails")) s.GuardFails.Add(Convert.ToString(n));
            if (j.Obj("extra") != null) s.Extra = j.Obj("extra");
            return s;
        }

        internal static long ParseTicks(string s)
        {
            DateTime d;
            if (s != null && DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out d)) return d.ToUniversalTime().Ticks;
            return 0;
        }
    }

    public enum AttachKind { None, LiveOtherShell, LiveThisShell, Stale }

    /// <summary>WORK\standalone\current_run.json: {runDir, runTag, shellPid, shellStartUtc, startedUtc}.</summary>
    public sealed class CurrentRun
    {
        public string RunDir, RunTag;
        public int ShellPid;
        public long ShellStartTicks;
        public DateTime StartedUtc;

        public static string PathFor(string work) { return System.IO.Path.Combine(ShellPaths.StandaloneOf(work), "current_run.json"); }

        public static void Write(string work, string runDir, string runTag)
        {
            var j = new JObj().Add("schema", 1).Add("runDir", runDir).Add("runTag", runTag).Add("shellPid", ProcessInfo.CurrentPid)
                              .Add("shellStartUtc", ProcessInfo.FormatTicks(ProcessInfo.CurrentStartUtcTicks)).Add("startedUtc", DateTime.UtcNow);
            SafeFs.WriteAllTextAtomic(PathFor(work), Json.Write(j, true));
        }

        public static CurrentRun Read(string work)
        {
            JObj j;
            try { j = Json.ReadObjFile(PathFor(work)); } catch (Exception) { return null; }
            if (j == null) return null;
            var c = new CurrentRun { RunDir = j.Str("runDir"), RunTag = j.Str("runTag"), ShellPid = j.Int("shellPid") ?? 0, ShellStartTicks = RunStatus.ParseTicks(j.Str("shellStartUtc")) };
            DateTime d;
            if (DateTime.TryParse(j.Str("startedUtc"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out d)) c.StartedUtc = d;
            return c;
        }

        /// <summary>Removes current_run.json only when it still names <paramref name="runDir"/> (a single small file of ours).</summary>
        public static void Clear(string work, string runDir)
        {
            var c = Read(work);
            if (c != null && runDir != null && !string.Equals(SafeFs.Norm(c.RunDir), SafeFs.Norm(runDir), StringComparison.OrdinalIgnoreCase)) return;
            SafeFs.TryDeleteFile(PathFor(work));
        }

        /// <summary>Re-attach decision for a window that opens on this WORK.</summary>
        public static AttachKind Inspect(string work, out CurrentRun cur, IProcessProbe probe = null)
        {
            probe = probe ?? SystemProcessProbe.Instance;
            cur = Read(work);
            if (cur == null) return AttachKind.None;
            if (cur.ShellPid == ProcessInfo.CurrentPid && (cur.ShellStartTicks == 0 || cur.ShellStartTicks == ProcessInfo.CurrentStartUtcTicks)) return AttachKind.LiveThisShell;
            return probe.IsAlive(cur.ShellPid, cur.ShellStartTicks) ? AttachKind.LiveOtherShell : AttachKind.Stale;
        }
    }

    /// <summary>Reads a growing log from a remembered offset (the re-attach view), never locking the writer out.</summary>
    public sealed class LogTail
    {
        private readonly string _path;
        private long _pos;
        private readonly Decoder _dec = new UTF8Encoding(false).GetDecoder();
        private readonly StringBuilder _partial = new StringBuilder();
        public LogTail(string path, long startOffset = 0) { _path = path; _pos = startOffset; }
        public long Position { get { return _pos; } }

        /// <summary>Complete new lines since the last call.</summary>
        public List<string> ReadNewLines()
        {
            var lines = new List<string>();
            if (!File.Exists(_path)) return lines;
            using (var fs = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                if (fs.Length < _pos) _pos = 0;
                fs.Seek(_pos, SeekOrigin.Begin);
                var buf = new byte[65536];
                int n;
                while ((n = fs.Read(buf, 0, buf.Length)) > 0)
                {
                    _pos += n;
                    var chars = new char[_dec.GetCharCount(buf, 0, n)];
                    _dec.GetChars(buf, 0, n, chars, 0);
                    foreach (char c in chars)
                    {
                        if (c == '\n') { lines.Add(_partial.ToString().TrimEnd('\r')); _partial.Clear(); }
                        else _partial.Append(c);
                    }
                }
            }
            return lines;
        }
    }

    /// <summary>WORK\standalone\runs\&lt;yyyyMMdd_HHmmss&gt;_&lt;label&gt;\ (FINAL_DESIGN section 2). W2 (0.6.3): the label is the sanitized
    /// "&lt;leaf&gt;_&lt;bsp&gt;" cut to at most <see cref="LabelMax"/> characters (0.6.2 used the whole thing, which pushed the install backup of a
    /// long map name past the 240-character path limit), and the run's install backup subfolder is <see cref="BackupDirName"/> ("tagbak")
    /// instead of "tag_backup_before_writeback". Older runs keep their old names; nothing reads a run folder by its name except the
    /// "Logs" button, which matches both styles (<see cref="NameMatches"/>); Undo / history read status.json.</summary>
    public static class RunFolder
    {
        public const int LabelMax = 20;
        /// <summary>The run folder's install backup subfolder (0.6.3 and later). The worker's OUT\tag_backup_before_writeback (gpu_bake / lmw_install) is a different folder and keeps its name.</summary>
        public const string BackupDirName = "tagbak";
        /// <summary>The 0.6.0 - 0.6.2 name of that subfolder (old runs' status.json still point at it).</summary>
        public const string LegacyBackupDirName = "tag_backup_before_writeback";

        /// <summary>sanitized "&lt;leaf&gt;_&lt;bsp&gt;" truncated to <see cref="LabelMax"/> characters (no trailing dot / space, never empty).</summary>
        public static string Label(string leaf, string bsp)
        {
            string s = Sanitize(leaf ?? "") + "_" + Sanitize(bsp ?? "");
            if (s.Length > LabelMax) s = s.Substring(0, LabelMax);
            s = s.TrimEnd(' ', '.');
            return s.Length == 0 ? "run" : s;
        }

        public static string LabelFor(string scenarioRel, string bsp) { return Label(ScenarioLeaf(scenarioRel), bsp); }

        /// <summary>The folder name of a run started at <paramref name="now"/>: yyyyMMdd_HHmmss_&lt;label&gt;.</summary>
        public static string TagFor(DateTime now, string scenarioRel, string bsp)
        {
            return now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture) + "_" + LabelFor(scenarioRel, bsp);
        }

        /// <summary>Is this run folder one of this map's runs? New style: ends with _&lt;label&gt;; 0.6.2 and older: ends with _&lt;leaf&gt;_&lt;bsp&gt;.</summary>
        public static bool NameMatches(string dirName, string scenarioRel, string bsp)
        {
            string leaf = ScenarioLeaf(scenarioRel);
            return dirName.EndsWith("_" + LabelFor(scenarioRel, bsp), StringComparison.OrdinalIgnoreCase)
                   || dirName.EndsWith("_" + Sanitize(leaf) + "_" + Sanitize(bsp ?? ""), StringComparison.OrdinalIgnoreCase);
        }

        public static string RunsDir(string work) { return System.IO.Path.Combine(ShellPaths.StandaloneOf(work), "runs"); }

        public static string Create(string work, string scenarioRel, string bsp, DateTime now)
        {
            string tag = TagFor(now, scenarioRel, bsp);
            Directory.CreateDirectory(RunsDir(work));
            string dir = SafeFs.UniqueChild(RunsDir(work), tag);
            Directory.CreateDirectory(dir);
            return dir;
        }

        public static string ScenarioLeaf(string scenarioRel)
        {
            string s = (scenarioRel ?? "").Replace('/', '\\').TrimEnd('\\');
            if (s.EndsWith(".scenario", StringComparison.OrdinalIgnoreCase)) s = s.Substring(0, s.Length - 9);
            int i = s.LastIndexOf('\\');
            return i < 0 ? s : s.Substring(i + 1);
        }

        /// <summary>0.6.8 RC: whitespace becomes '_' too -- the run folder's name is the run tag, which the GPU lock (and its content line) takes as
        /// ONE word; a scenario named "bounce progression test" failed with "runTag must be one word". (Older run folders with a space cannot
        /// exist: such a bake always failed at that lock, so no older run of a spaced name is lost to NameMatches.)</summary>
        private static string Sanitize(string s)
        {
            var sb = new StringBuilder();
            foreach (char c in s) sb.Append((System.IO.Path.GetInvalidFileNameChars() is char[] bad && Array.IndexOf(bad, c) >= 0) || char.IsWhiteSpace(c) ? '_' : c);
            return sb.ToString();
        }
    }
}

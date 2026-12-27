// Geometry import: tool.exe / tool_fast.exe output, read from pipes as raw bytes and turned into lines. tool draws its progress
// bars by overwriting one console line with '\r' (tens of thousands of rewrites per import), so a line that ends in a bare
// '\r' is "progress" (only the newest one is kept, never stored) and a line that ends in '\n' is a real output line. Lines are
// classified once, here, into info / warning / error.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using H2Lm.Proc;

namespace H2GpuLightmapper.Core.Import
{
    public enum Severity { Info, Warning, Error }

    public static class ToolOutputClassifier
    {
        private const RegexOptions O = RegexOptions.Compiled | RegexOptions.CultureInvariant;

        // tool's own prefixes: "### ERROR ...", "### FATAL ERROR ...", "### ASSERTION FAILED: ..." (also after progress-bar text on the same line)
        private static readonly Regex HashError = new Regex(@"###\s*(ERROR|FATAL|ASSERTION|FAILED|BAD TAG)", O);
        private static readonly Regex Crash = new Regex(@"\bEXCEPTION\b|ASSERTION FAILED|is HORKED|^\[runner\] reader error", O);
        // lines that START with an error word. "average cluster distance error: 0.02" is not one.
        private static readonly Regex LeadError = new Regex(@"^\s*(ERROR\b|Error:|FATAL ERROR\b|UNABLE TO\b|(?i:couldn'?t|could not|unable to|failed to)\b)", O);
        private static readonly Regex Warn = new Regex(@"###|^\s*(WARNING|Warning)\b|\bWARNING:", O);

        public static Severity Classify(string line)
        {
            if (string.IsNullOrEmpty(line)) return Severity.Info;
            if (HashError.IsMatch(line) || Crash.IsMatch(line) || LeadError.IsMatch(line)) return Severity.Error;
            return Warn.IsMatch(line) ? Severity.Warning : Severity.Info;
        }
    }

    public sealed class ToolLine
    {
        public string Text;
        public Severity Severity;
        public bool IsErr;
    }

    /// <summary>
    /// Thread-safe collector of a tool run's output. <see cref="Add"/> runs on the pipe reader threads and only splits, decodes and
    /// classifies; a window (or the CLI) takes what is new with <see cref="ReadNew"/> at its own pace, so a slow consumer never
    /// slows the tool down. The history is capped (the oldest lines are dropped, the counters keep counting).
    /// </summary>
    public sealed class ToolOutput
    {
        private const int MaxSegment = 16384;
        private readonly object _lock = new object();
        private readonly List<ToolLine> _lines = new List<ToolLine>();
        private readonly PipeState[] _streams = { new PipeState(), new PipeState() };
        private readonly int _cap;
        private long _dropped;
        private string _progress = "";
        private int _errors, _warnings;

        private sealed class PipeState
        {
            public readonly MemoryStream Segment = new MemoryStream();
            public bool PendingCr;
        }

        /// <summary>Called for every stored line, on the reader thread, in order.</summary>
        public Action<ToolLine> OnLine;

        public ToolOutput(int cap = 200000) { _cap = Math.Max(100, cap); }

        public int Errors { get { lock (_lock) return _errors; } }
        public int Warnings { get { lock (_lock) return _warnings; } }
        /// <summary>The newest progress-bar text ("" = none yet).</summary>
        public string Progress { get { lock (_lock) return _progress; } }
        /// <summary>Lines stored so far, dropped ones included (the cursor of <see cref="ReadNew"/>).</summary>
        public long Count { get { lock (_lock) return _dropped + _lines.Count; } }

        public void Add(byte[] buf, int n, bool isErr)
        {
            lock (_lock)
            {
                var s = _streams[isErr ? 1 : 0];
                int from = 0;
                for (int i = 0; i < n; i++)
                {
                    byte b = buf[i];
                    if (s.PendingCr)
                    {
                        if (b == '\r') { from = i + 1; continue; }          // "\r\r\n" is one line end (tool's warnings and errors)
                        s.PendingCr = false;
                        if (b == '\n') { End(s, isErr, false); from = i + 1; continue; }
                        End(s, isErr, true);
                        from = i;
                    }
                    if (b != '\r' && b != '\n') continue;
                    Append(s, buf, from, i - from);
                    from = i + 1;
                    if (b == '\r') s.PendingCr = true; else End(s, isErr, false);
                }
                if (from < n) Append(s, buf, from, n - from);
            }
        }

        /// <summary>The process has ended: whatever is not terminated yet is a line.</summary>
        public void Complete()
        {
            lock (_lock)
            {
                for (int k = 0; k < 2; k++) { _streams[k].PendingCr = false; End(_streams[k], k == 1, false); }
            }
        }

        /// <summary>A line of the program's own (not the tool's), stored like any other.</summary>
        public void Note(string text, Severity severity = Severity.Info)
        {
            lock (_lock) Store(new ToolLine { Text = text, Severity = severity });
        }

        private static void Append(PipeState s, byte[] buf, int off, int len)
        {
            len = Math.Min(len, MaxSegment - (int)s.Segment.Length);
            if (len > 0) s.Segment.Write(buf, off, len);
        }

        private void End(PipeState s, bool isErr, bool progress)
        {
            if (s.Segment.Length == 0) return;
            string text = LineDecoder.Decode(s.Segment.GetBuffer(), 0, (int)s.Segment.Length).TrimEnd();
            s.Segment.SetLength(0);
            if (text.Length == 0) return;                                  // the spaces that erase a progress bar
            var sev = ToolOutputClassifier.Classify(text);
            if (progress && sev == Severity.Info) { _progress = text; return; }      // a warning / error is never treated as progress
            Store(new ToolLine { Text = text, Severity = sev, IsErr = isErr });
        }

        private void Store(ToolLine l)
        {
            if (l.Severity == Severity.Error) _errors++;
            else if (l.Severity == Severity.Warning) _warnings++;
            _lines.Add(l);
            if (_lines.Count > _cap)
            {
                int cut = _cap / 10;
                _lines.RemoveRange(0, cut);
                _dropped += cut;
            }
            var cb = OnLine;
            if (cb != null) cb(l);
        }

        /// <summary>Up to <paramref name="max"/> lines after <paramref name="cursor"/> (start with 0), moving the cursor.</summary>
        public List<ToolLine> ReadNew(ref long cursor, int max)
        {
            lock (_lock)
            {
                if (cursor < _dropped) cursor = _dropped;
                int at = (int)(cursor - _dropped), n = Math.Min(max, _lines.Count - at);
                if (n <= 0) return new List<ToolLine>();
                cursor += n;
                return _lines.GetRange(at, n);
            }
        }

        /// <summary>The whole (capped) log as text, for "Save log".</summary>
        public string Text()
        {
            lock (_lock)
            {
                var sb = new StringBuilder();
                if (_dropped > 0) sb.Append("(").Append(_dropped).Append(" older lines dropped)\r\n");
                foreach (var l in _lines) sb.Append(l.Text).Append("\r\n");
                return sb.ToString();
            }
        }
    }
}

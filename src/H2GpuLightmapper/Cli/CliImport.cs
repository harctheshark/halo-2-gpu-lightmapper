// "--cli import-structure": the geometry import of the window's "Import geometry" panel (Core\Import), optionally followed by a bake.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using H2GpuLightmapper.Core.Import;
using H2GpuLightmapper.Core.Safety;

namespace H2GpuLightmapper.Cli
{
    public static partial class CliMain
    {
        private const string ThenBake = "--then-bake";

        /// <summary>"--cli --import-structure PATH ..." = "--cli import-structure --path PATH ...".</summary>
        private static string[] ImportAlias(string[] args, int start)
        {
            var l = args.ToList();
            l[start] = "import-structure";
            l.Insert(start + 1, "--path");
            return l.ToArray();
        }

        private static int ImportStructure(string[] args, int start)
        {
            // everything after --then-bake belongs to the bake
            int split = Array.IndexOf(args, ThenBake, start);
            string[] own = split < 0 ? args : args.Take(split).ToArray();
            List<string> bakeArgs = split < 0 ? null : args.Skip(split + 1).ToList();

            var a = ParseFor(own, start + 1, new[] { "--h2ek", "--path", "--tool", "--bsp", "--log", "--cancel-file" }, new[] { "--no-backup" });
            string root = a.Get("--h2ek"), path = a.Get("--path"), tool = a.Get("--tool"), bsp = a.Get("--bsp"), log = a.Get("--log"), cancelFile = a.Get("--cancel-file");
            if (path == null) a.Errors.Add("--path is required (the level's .ASS file or its data folder)");
            if (bakeArgs != null)
            {
                // a typo in the bake options is found before the import runs, not after it
                foreach (var k in new[] { "--h2ek", "--scenario", "--bsp", "--map", "--dry-run" })
                    if (bakeArgs.Any(x => x == k || x.StartsWith(k + "=", StringComparison.Ordinal))) a.Errors.Add(k + " cannot be given after " + ThenBake);
                // (kit, scenario and BSP are stand-ins here: the real ones come from the import)
                var probe = ParseFor(new[] { "bake", "--h2ek", "kit", "--scenario", "scenario", "--bsp", "bsp" }.Concat(bakeArgs).ToArray(), 1, BakeValues, BakeSwitches, BakeMulti);
                BakeOptionsFrom(probe);
                a.Errors.AddRange(probe.Errors);
            }
            int ae = ArgErrors(a);
            if (ae >= 0) return ae;

            ImportTarget t;
            try { t = StructureImport.Resolve(root, path, bsp, tool); }
            catch (ImportRefused e) { Console.Error.WriteLine("REFUSED: " + e.Message); return ExitRefused; }

            Console.Out.WriteLine("=== geometry import: " + t.CommandText);
            Console.Out.WriteLine("=== in " + t.Root + "  (writes tags\\" + t.ScenarioDir + ")");
            var output = new ToolOutput();
            var cts = new CancellationTokenSource();
            ConsoleCancelEventHandler cc = (sender, e) => { e.Cancel = true; Console.Error.WriteLine("Ctrl+C: cancelling"); cts.Cancel(); };
            Console.CancelKeyPress += cc;
            ImportResult r;
            long cursor = 0;
            try
            {
                bool backup = !a.Has("--no-backup");
                var task = Task.Run(() => StructureImport.Run(t, output, cts.Token, backup));
                // printed from this thread, so a slow console never holds up the reader of tool's pipes
                while (!((IAsyncResult)task).AsyncWaitHandle.WaitOne(100))
                {
                    PrintNew(output, ref cursor);
                    if (cancelFile != null && File.Exists(cancelFile)) cts.Cancel();
                }
                PrintNew(output, ref cursor);
                r = task.GetAwaiter().GetResult();
            }
            catch (SafetyException e) { Console.Error.WriteLine("REFUSED: " + e.Message); return ExitRefused; }
            catch (ImportRefused e) { PrintNew(output, ref cursor); Console.Error.WriteLine("REFUSED: " + e.Message); return ExitRefused; }
            finally
            {
                Console.CancelKeyPress -= cc;
                if (log != null)
                {
                    try { File.WriteAllText(Path.GetFullPath(log), output.Text()); }
                    catch (Exception e) { Console.Error.WriteLine("the log was not saved: " + e.Message); }
                }
            }
            Console.Out.WriteLine("RESULT " + r.Describe());
            if (r.Backup != null) Console.Out.WriteLine("backup: " + r.Backup.Dir);
            if (r.WarningsFile != null) Console.Out.WriteLine("warnings file (VRML): " + r.WarningsFile);
            if (r.Cancelled) return ExitCancelled;
            if (!r.Succeeded) return ExitFailed;
            if (bakeArgs == null) return ExitOk;
            var bake = new List<string> { "bake", "--h2ek", t.Root, "--scenario", t.ScenarioRel, "--bsp", t.Bsp };
            bake.AddRange(bakeArgs);
            Console.Out.WriteLine("=== then bake: " + t.ScenarioRel + " / " + t.Bsp);
            return Bake(bake.ToArray(), 0);
        }

        private static void PrintNew(ToolOutput output, ref long cursor)
        {
            List<ToolLine> lines;
            while ((lines = output.ReadNew(ref cursor, 500)).Count > 0)
                foreach (var l in lines) Console.Out.WriteLine(l.Text);      // tool writes its warnings to stderr: not marked
        }
    }
}

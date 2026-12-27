using System;
using H2GpuLightmapper.App;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Media.Imaging;
using static H2GpuLightmapper.Tests.Program;

namespace H2GpuLightmapper.Tests
{
    /// <summary>The window: XAML loads and renders (off-screen, never activated; software rendering) with the defaults of
    /// section 4, and the code rules (no recursive delete) over this step's sources.</summary>
    internal static class UiAndRulesTests
    {
        public static IEnumerable<KeyValuePair<string, Action>> All()
        {
            yield return T("ui: the window loads, renders off-screen and exits (snapshot PNG, sandbox root)", Snapshot);
            yield return T("ui: the XAML carries the section-4 defaults (Super, Standard, AO off 1.0 / 0.5, reuse off, 50M / 16)", XamlDefaults);
            yield return T("ui: the window's Bake (defaults: Super / Standard / install) on triplicate runs the whole probe path (sandbox)", UiAutoBake);
            yield return T("ui: the geometry import panel loads (never shown), counts, colours, filters and steps through errors", ImportPanel);
            yield return T("rules: no recursive delete in the exe and its tests (code rule)", NoRecursiveDelete);
            yield return T("ui 0.6.4: the BSP picker lists structure_bsps entries (labels from BspChoice, engine-gated), selection feeds BakeOptions.BspRel; the scenario picker skips tags\\temp_scenario; the scan result shows names", PickerWiring);
            yield return T("ui 1.7.1: Bake all BSPs runs every listed BSP in turn (own BspRel, own reuse verdict), continues past a refusal, Cancel/close stop the run, scenario bakes only", AllBspsWiring);
        }

        private sealed class NoHost : H2GpuLightmapper.Ui.IImportHost
        {
            public string ImportRoot { get { return null; } }
            public string ImportBlocked() { return "no"; }
            public void ImportStarted() { }
            public void ImportEnded(H2GpuLightmapper.Core.Import.ImportTarget t, H2GpuLightmapper.Core.Import.ImportResult r, string m, bool bake) { }
        }

        private static void ImportPanel()
        {
            Exception failed = null;
            var th = new System.Threading.Thread(() =>
            {
                try
                {
                    var w = new H2GpuLightmapper.Ui.ImportWindow(new NoHost());
                    var output = new H2GpuLightmapper.Core.Import.ToolOutput();
                    w.Begin(output);
                    var bytes = System.Text.Encoding.ASCII.GetBytes("one\r\n### WARNING two\r\n### ERROR three\r\nfour\r\n### ERROR five\r\n");
                    output.Add(bytes, bytes.Length, false);
                    w.Flush();
                    var root = (System.Windows.FrameworkElement)w.Content;
                    root.Measure(new System.Windows.Size(880, 600));
                    root.Arrange(new System.Windows.Rect(0, 0, 880, 600));
                    var list = (System.Windows.Controls.ListBox)w.FindName("LogList");
                    Func<string, string> text = n => ((System.Windows.Controls.TextBlock)w.FindName(n)).Text;
                    Assert.Eq("2 errors", text("ErrorCount"), "error counter");
                    Assert.Eq("1 warning", text("WarningCount"), "warning counter");
                    Assert.Eq(5, list.Items.Count, "lines");
                    w.GoToError(+1);
                    Assert.Eq(2, list.SelectedIndex, "next error");
                    w.GoToError(+1);
                    Assert.Eq(4, list.SelectedIndex, "next again");
                    w.GoToError(+1);
                    Assert.Eq(2, list.SelectedIndex, "wraps");
                    w.GoToError(-1);
                    Assert.Eq(4, list.SelectedIndex, "previous wraps");
                    ((System.Windows.Controls.CheckBox)w.FindName("ErrorsOnlyCheck")).IsChecked = true;
                    Assert.Eq(2, list.Items.Count, "errors only");
                    Assert.True(((System.Windows.Controls.CheckBox)w.FindName("BackupCheck")).IsChecked == true, "backup is on by default");
                    Assert.True(!w.Running, "nothing runs");
                }
                catch (Exception e) { failed = e; }
                finally { System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown(); }
            });
            th.SetApartmentState(System.Threading.ApartmentState.STA);
            th.Start();
            th.Join();
            if (failed != null) throw new TestFailure(failed.ToString());
        }

        private static void AllBspsWiring()
        {
            string cs = File.ReadAllText(Path.Combine(C.Project, @"src\H2GpuLightmapper\MainWindow.xaml.cs"));
            string xaml = File.ReadAllText(Path.Combine(C.Project, @"src\H2GpuLightmapper\MainWindow.xaml"));
            string map = File.ReadAllText(Path.Combine(C.Project, @"src\H2GpuLightmapper\MainWindow.MapBake.cs"));
            Assert.Contains(xaml, "x:Name=\"AllBspsCheck\"", "the option is in the window");
            Assert.True(!Regex.IsMatch(xaml, "x:Name=\"AllBspsCheck\"[^>]*IsChecked=\"True\""), "it is off by default");
            Assert.Contains(cs, "if (AllBspsOn) { StartAllBsps(o); return; }", "the Bake button starts the run when ticked");
            Assert.Contains(cs, "o.ScenarioRel = a.Scenario; o.Bsp = b.Name; o.BspRel = b.Rel;", "each step bakes its own BSP (other-folder BSPs keep their tag path)");
            Assert.Contains(cs, "o.ReuseCapture = v != null && v.Allowed && !v.TagsChanged;", "reuse is decided per BSP from that BSP's own capture; changed tags -> a new capture");
            Assert.Contains(cs, "s.Ask = run != null ? (Func<Prompt, bool>)(p => AskInAllRun(run, p)) : AskOnUi;", "an all-BSPs bake answers its own questions");
            Assert.Contains(cs, "if (p.Kind == PromptKind.ChangedTags)", "changed tags are answered (no, then a new capture)");
            Assert.Contains(cs, "if (retry) { _all.Retry = _all.Current; _all.Index--; }", "a declined reuse bakes the same BSP again");
            Assert.Contains(cs, "if (p.Kind == PromptKind.AoAgain)", "AO again is answered (no: skipped)");
            Assert.Contains(cs, "return AskOnUi(p);", "install / restore questions still ask");
            Assert.Contains(cs, "if (code == CliMain.ExitCancelled || _closeAfterBake) _all.Stop = true;", "only a cancel (or closing) stops the run; a refused or failed BSP does not");
            Assert.Contains(cs, "_all.Stop = true;           // 1.7.1: Cancel stops the whole all-BSPs run", "Cancel stops the whole run");
            Assert.Contains(map, "AllBspsCheck.Visibility = map ? Visibility.Collapsed : Visibility.Visible;", "not offered for a .map bake");
        }

        private static void PickerWiring()
        {
            string cs = File.ReadAllText(Path.Combine(C.Project, @"src\H2GpuLightmapper\MainWindow.xaml.cs"));
            Assert.Contains(cs, "MapQuery.BspChoices(root, scen, mi.BspRefs, why, out notes)", "the picker is built from the scenario's structure_bsps entries");
            Assert.Contains(cs, "_host.CrossFolderBspWhy(BakeOptions.Defaults())", "other-folder BSPs are offered only when the engine can bake them");
            Assert.Contains(cs, "o.BspRel = CurBspRel;", "the selected other-folder BSP reaches the bake options");
            Assert.Contains(cs, "BspCombo.SelectedItem as BspChoice", "the combo holds BspChoice items (label = 'name  (from folder)')");
            Assert.Contains(cs, "SceneryFixDeps.AddedSample(r)", "the scan status line shows the first added names");
            // the scenario picker skips the tool's scratch folder
            var r = C.NewRoot();
            Directory.CreateDirectory(Path.Combine(r.Tags, "temp_scenario"));
            File.WriteAllText(Path.Combine(r.Tags, @"temp_scenario\sapien_temp_scenario_0.scenario"), "x");
            File.WriteAllText(Path.Combine(r.CycDir, "cyclotron (auto-backup 2026-10-21 05-00-00).scenario"), "x");
            var list = H2GpuLightmapper.Pipeline.MapQuery.Scenarios(r.Root);
            Assert.True(list.Contains(@"scenarios\multi\cyclotron\cyclotron"), "the real scenario is listed");
            Assert.True(!list.Any(s => s.IndexOf("temp_scenario", StringComparison.OrdinalIgnoreCase) >= 0), "Sapien's temp_scenario scratch scenario is not a map: " + string.Join(", ", list));
            Assert.True(!list.Any(s => s.IndexOf("auto-backup", StringComparison.OrdinalIgnoreCase) >= 0), "and neither is an auto-backup copy");
        }

        private static void Snapshot()
        {
            var r = C.NewRoot();
            // E1 (0.6.1): Custom is shown (as "Experimental") whenever the payload carries the guarded engine; no Custom switch
            string guarded = C.BuildPayload(C.Sb.Dir("payload_ui_guarded"), customEngine: true);
            foreach (var dev in new[] { false, true })
            {
                string png = Path.Combine(C.Sb.Dir("ui"), dev ? "window_custom.png" : "window.png");
                var a = new List<string> { "--payload-dir", dev ? guarded : C.PayloadDir, "--localappdata", C.Lad, "--alias-volume-root", C.Vol, "--rt-py", C.PyDir,
                                           "--h2ek", r.Root, "--scenario", @"scenarios\multi\triplicate\triplicate", "--bsp", "triplicate",
                                           "--dev-ui-snapshot", png, "--dev-ui-snapshot-delay-ms", "6000" };
                if (dev) a.AddRange(new[] { "--dev-probes", "--dev-ui-preset", "custom,ao,advanced,lightmap,responsive,directsamples,writep8" });   // 0.6.12: + the direct-samples opt-in (its Custom box is then shown); 1.7.2: + Also Write P8 Pallets?
                var res = C.Run(a, 120000);
                Assert.Eq(0, res.Exit, "the window exited cleanly: " + res);
                Assert.True(!File.Exists(png + ".error.txt"), "snapshot error: " + (File.Exists(png + ".error.txt") ? File.ReadAllText(png + ".error.txt") : ""));
                Assert.True(File.Exists(png) && new FileInfo(png).Length > 20000, "snapshot written: " + png);
                var dec = new PngBitmapDecoder(new Uri(png), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                var f = dec.Frames[0];
                Assert.True(f.PixelWidth >= 700 && f.PixelHeight >= 600, "size " + f.PixelWidth + "x" + f.PixelHeight);
                var px = new byte[4];
                f.CopyPixels(new System.Windows.Int32Rect(5, f.PixelHeight / 2, 1, 1), px, 4, 0);
                Assert.True(px[0] < 60 && px[1] < 60 && px[2] < 60, "dark background at the left edge: " + string.Join(",", px));
            }
            var shots = Path.Combine(C.Project, @"tests\H2GpuLightmapper.Tests\results");
            Directory.CreateDirectory(shots);
            File.Copy(Path.Combine(C.Sb.Dir("ui"), "window.png"), Path.Combine(shots, "window_default.png"), true);
            File.Copy(Path.Combine(C.Sb.Dir("ui"), "window_custom.png"), Path.Combine(shots, "window_custom_experimental.png"), true);
            Assert.True(Directory.Exists(Path.Combine(r.Work, @"_runtime\0.5.0-s25cccc")), "the window prepared the runtime for the root");
        }

        private static void UiAutoBake()
        {
            var r = C.NewRoot();
            string png = Path.Combine(C.Sb.Dir("ui"), "window_after_bake.png");
            var a = new List<string> { "--payload-dir", C.PayloadDir, "--localappdata", C.Lad, "--alias-volume-root", C.Vol, "--rt-py", C.PyDir,
                                       "--h2ek", r.Root, "--scenario", @"scenarios\multi\triplicate\triplicate", "--bsp", "triplicate",
                                       "--dev-ui-snapshot", png, "--dev-ui-snapshot-delay-ms", "6000", "--dev-ui-autobake", "--dev-skip-preflight", "--dev-skip-gpucheck", "--dev-probes" };
            var res = C.Run(a, 240000);
            Assert.Eq(0, res.Exit, "the window exited cleanly: " + res);
            Assert.True(!File.Exists(png + ".timeout.png"), "the bake finished before the guard");
            Assert.True(File.Exists(png), "snapshot after the bake");
            byte[] b = File.ReadAllBytes(r.TriLtmp);
            Assert.Eq("SHSHSHSH", System.Text.Encoding.ASCII.GetString(b, b.Length - 8, 8), "Standard on triplicate installed the merged SH lightmap");
            var h = Core.Util.Json.ReadObjFile(Path.Combine(r.Work, @"standalone\history.json")).Arr("runs").OfType<Core.Util.JObj>().Last();
            Assert.Eq("DONE", h.Str("state"), "history DONE");
            Assert.Eq("standard", h.Str("mode"), "default mode");
            Assert.Eq("super", h.Str("quality"), "default quality");
            var st = Core.Util.Json.ReadObjFile(Path.Combine(C.Lad, @"H2GpuLightmapper\settings.json"));
            Assert.Eq(r.Root, st.Str("lastRoot"), "the window remembers the root");
            Assert.Eq(@"scenarios\multi\triplicate\triplicate", st.Str("lastScenario"), "and the map");
            File.Copy(png, Path.Combine(C.Project, @"tests\H2GpuLightmapper.Tests\results\window_after_bake.png"), true);
        }

        private static void XamlDefaults()
        {
            string x = File.ReadAllText(Path.Combine(C.Project, @"src\H2GpuLightmapper\MainWindow.xaml"));
            Func<string, string> tag = name => { var m = Regex.Match(x, "<[A-Za-z]+ x:Name=\"" + name + "\"[^>]*>", RegexOptions.Singleline); if (!m.Success) throw new TestFailure("no " + name); return m.Value; };
            Assert.Contains(tag("QSuper"), "IsChecked=\"True\"", "Super is the default");
            Assert.NotContains(tag("QLow"), "IsChecked", "Low not default");
            // E1 (0.6.1): collapsed in the XAML, shown by code when the payload carries the guarded engine; labelled Experimental
            Assert.Contains(tag("QCustom"), "Visibility=\"Collapsed\"", "Custom starts collapsed (shown only with the guarded engine)");
            Assert.Contains(tag("QCustom"), "Content=\"Custom (Experimental)\"", "Custom is labelled Experimental");
            Assert.Contains(tag("CustomNote"), "Experimental", "the Custom note says Experimental");
            Assert.Contains(tag("CustomNote"), "very long bakes", "the Custom note warns about long bakes");
            Assert.Contains(tag("MStandard"), "IsChecked=\"True\"", "Standard is the default");
            Assert.Contains(tag("MStandard"), "lightmaps + light probes if this BSP has probes", "Standard label");
            Assert.Contains(tag("MProbes"), "probes only", "Lightprobes label");
            Assert.Contains(tag("MLightmap"), "Lightmap Only", "Lightmap Only label");
            Assert.NotContains(tag("AoCheck"), "IsChecked=\"True\"", "AO off by default");
            Assert.Contains(tag("AoStrengthBox"), "Text=\"1.0\"", "strength 1.0");
            Assert.Contains(tag("AoExponentBox"), "Text=\"0.5\"", "exponent 0.5");
            Assert.NotContains(tag("ReuseCheck"), "IsChecked=\"True\"", "reuse off by default");
            Assert.Contains(tag("PhotonsBox"), "Text=\"50,000,000\"", "photons 50M");
            Assert.Contains(tag("RaysBox"), "Text=\"16\"", "rays 16");
            Assert.Contains(tag("AdvancedExpander"), "IsExpanded=\"False\"", "Advanced collapsed");
            Assert.NotContains(tag("StageOnlyCheck"), "IsChecked=\"True\"", "stage only off");
            // X2: Advanced settings
            Assert.Contains(x, "Header=\"Advanced settings\"", "the Advanced settings group");
            Assert.True(x.IndexOf("x:Name=\"AdvancedExpander\"", StringComparison.Ordinal) < x.IndexOf("x:Name=\"ResponsiveCheck\"", StringComparison.Ordinal)
                        && x.IndexOf("x:Name=\"ResponsiveCheck\"", StringComparison.Ordinal) < x.IndexOf("x:Name=\"StageOnlyCheck\"", StringComparison.Ordinal), "inside the Advanced area, before the existing items");
            Assert.NotContains(tag("ResponsiveCheck"), "IsChecked", "Keep PC responsive: unchecked by default");
            Assert.NotContains(tag("ResponsiveCheck"), "IsEnabled=\"False\"", "Keep PC responsive: enabled");
            Assert.Contains(tag("ResponsiveCheck"), "Content=\"Keep PC responsive - Slower Bakes!\"", "label");
            Assert.Contains(tag("ResponsiveCheck"), "ToolTip=\"" + BakeOptions.ResponsiveTip + "\"", "tooltip");
            Assert.Contains(tag("ExactVertexCheck"), "IsChecked=\"True\"", "2004 Exact Vertex Lighting?: checked (1.7.4)");
            Assert.NotContains(tag("ExactVertexCheck"), "IsEnabled=\"False\"", "2004 Exact Vertex Lighting?: enabled (0.6.3)");
            Assert.Contains(tag("ExactVertexCheck"), "Content=\"2004 Exact Vertex Lighting?\"", "label");
            Assert.Contains(tag("ExactVertexCheck"), "ToolTip=\"On by default (1.7.4): vertex-lit objects get the 2004 tool's per-vertex visibility test, so they match the original tool more closely. Adds a few seconds to the tag writer. Not used by Draft Super.\"", "tooltip, exactly");
            Assert.NotContains(tag("ExactVertexCheck"), "later build", "no '(coming in a later build)' suffix any more");
            Assert.Contains(tag("ExactVertexCheck"), "Checked=\"Option_Changed\"", "wired to the option refresh");
            // Scenery Multi Permutation Fix (Experimental Improvement): below the other two, unchecked, engine-gated (greyed + tooltip suffix by code)
            Assert.True(x.IndexOf("x:Name=\"ExactVertexCheck\"", StringComparison.Ordinal) < x.IndexOf("x:Name=\"SceneryPermCheck\"", StringComparison.Ordinal)
                        && x.IndexOf("x:Name=\"SceneryPermCheck\"", StringComparison.Ordinal) < x.IndexOf("</GroupBox>", x.IndexOf("x:Name=\"SceneryPermCheck\"", StringComparison.Ordinal), StringComparison.Ordinal)
                        && x.IndexOf("x:Name=\"SceneryPermCheck\"", StringComparison.Ordinal) < x.IndexOf("x:Name=\"StageOnlyCheck\"", StringComparison.Ordinal), "in the Advanced settings group, below the other two");
            Assert.NotContains(tag("SceneryPermCheck"), "IsChecked", "Scenery Multi Permutation Fix: unchecked by default");
            Assert.Contains(tag("SceneryPermCheck"), "Content=\"Scenery Multi Permutation Fix (Experimental Improvement)\"", "label");
            Assert.Contains(tag("SceneryPermCheck"), "ToolTip=\"" + BakeOptions.SceneryPermutationFixTip + "\"", "tooltip, exactly (the XAML text = the constant the disabled tooltip is built from)");
            Assert.Contains(tag("SceneryPermCheck"), "ToolTipService.ShowOnDisabled=\"True\"", "the tooltip shows while greyed");
            Assert.Contains(tag("SceneryPermCheck"), "Checked=\"Option_Changed\"", "wired to the option refresh");
            // 1.7.2 "Also Write P8 Pallets?" (the user's wording, spelling included): right after the seam stitch box, inside the Advanced settings group, off by default
            Assert.Contains(tag("WriteP8Check"), "Content=\"Also Write P8 Pallets?\"", "Also Write P8 Pallets?: label, exactly");
            Assert.Eq("Also Write P8 Pallets?", BakeOptions.WriteP8Label, "the label constant is the same text");
            Assert.NotContains(tag("WriteP8Check"), "IsChecked", "Also Write P8 Pallets?: unchecked by default");
            Assert.NotContains(tag("WriteP8Check"), "IsEnabled=\"False\"", "Also Write P8 Pallets?: enabled");
            Assert.Contains(tag("WriteP8Check"), "Checked=\"Option_Changed\"", "wired to the option refresh");
            Assert.Contains(tag("WriteP8Check"), "Unchecked=\"Option_Changed\"", "wired to the option refresh (untick)");
            {
                int advSet = x.IndexOf("x:Name=\"AdvancedSettings\"", StringComparison.Ordinal), stitch = x.IndexOf("x:Name=\"StitchSeamsCheck\"", StringComparison.Ordinal);
                int p8 = x.IndexOf("x:Name=\"WriteP8Check\"", StringComparison.Ordinal);
                Assert.True(advSet > x.IndexOf("x:Name=\"AdvancedExpander\"", StringComparison.Ordinal) && advSet < stitch && stitch < p8
                            && p8 < x.IndexOf("</GroupBox>", advSet, StringComparison.Ordinal), "inside the Advanced settings group, after the seam stitch box");
                Assert.True(x.IndexOf("<CheckBox ", stitch + 1, StringComparison.Ordinal) == x.LastIndexOf("<CheckBox ", p8, StringComparison.Ordinal), "the very next checkbox after the seam stitch box");
            }
            string cs = File.ReadAllText(Path.Combine(C.Project, @"src\H2GpuLightmapper\MainWindow.xaml.cs"));
            Assert.Contains(cs, "WriteP8Check.ToolTip = new ToolTip { Content = new TextBlock { Text = BakeOptions.WriteP8Tip", "the tooltip is the constant");
            Assert.Contains(cs, "o.WriteP8 = WriteP8Check.IsChecked == true;", "the box reaches the bake options");
            Assert.Contains(cs, "SceneryPermCheck.IsEnabled = sceneryWhy == null;", "the box is greyed from the engine gate (AppHost.SceneryPermutationFixWhy)");
            Assert.Contains(cs, "BakeOptions.SceneryPermutationFixTip + \" \" + BakeOptions.SceneryPermutationFixNeedsEngine", "disabled tooltip = tooltip + ' Needs engine 0.6.4 or newer.'");
            Assert.Contains(cs, "SceneryPermCheck.IsChecked == true && SceneryPermCheck.IsEnabled", "a greyed box is never passed on");
            // Compatibility mode (DF64): the GPU and its precision are on the MAIN window (a "Graphics card" group), never under Advanced; it is automatic, so there is no option
            int adv = x.IndexOf("x:Name=\"AdvancedExpander\"", StringComparison.Ordinal);
            Assert.Contains(x, "Header=\"Graphics card\"", "the Graphics card group");
            Assert.True(x.IndexOf("x:Name=\"GpuLine\"", StringComparison.Ordinal) > 0 && x.IndexOf("x:Name=\"GpuLine\"", StringComparison.Ordinal) < adv, "the GPU line is above (outside) the Advanced expander");
            Assert.True(x.IndexOf("x:Name=\"PrecisionLine\"", StringComparison.Ordinal) > x.IndexOf("x:Name=\"GpuLine\"", StringComparison.Ordinal) && x.IndexOf("x:Name=\"PrecisionLine\"", StringComparison.Ordinal) < adv, "the precision line sits under it, outside Advanced");
            Assert.True(x.IndexOf("Header=\"Graphics card\"", StringComparison.Ordinal) > x.IndexOf("Header=\"Quality\"", StringComparison.Ordinal) && x.IndexOf("Header=\"Graphics card\"", StringComparison.Ordinal) < x.IndexOf("Header=\"Mode\"", StringComparison.Ordinal), "in the left column under Quality");
            Assert.Contains(tag("PrecisionLine"), "Text=\"Precision: checking the graphics card", "placeholder until gpucheck answers");
            Assert.True(!Regex.IsMatch(x, "x:Name=\"[^\"]*[Cc]ompat"), "no checkbox / option control for Compatibility mode (it is automatic; --force-compat is CLI only)");
            Assert.Contains(cs, "GpuCheck.ApplyEngine(_gpu, compat)", "the window applies the engine's capability (AppHost.EngineHasCompat) to the GPU check");
            Assert.Contains(cs, "text = GpuCheck.PrecisionFull; brush = Palette.Good", "full precision shows 'Precision: Full FP64' in the normal/green colour");
            Assert.Contains(cs, "text = GpuCheck.PrecisionCompat; brush = Palette.Warn", "Compatibility mode shows its sentence in the warning colour");
            Assert.Contains(cs, "UpdatePrecisionUi();       // the quality / AO choice can change which engine", "re-evaluated when the quality / AO choice changes the engine");
            Assert.NotContains(cs, "ForceCompat", "--force-compat is not in the window");
            foreach (var b in new[] { "BakeBtn", "CancelBtn", "RestoreBtn", "LogsBtn" }) tag(b);
            // 1.0.3: the H2EK folder the window bakes in is shown large in its group, right above the Bake button, in both confirm dialogs and in the title
            Assert.Contains(tag("RootBigName"), "FontSize=\"17\"", "the H2EK folder name, large");
            Assert.True(x.IndexOf("x:Name=\"RootBigName\"", StringComparison.Ordinal) < x.IndexOf("x:Name=\"RootCombo\"", StringComparison.Ordinal), "the large folder name is above the dropdown");
            tag("RootBigParent"); tag("TargetLead"); tag("TargetRoot"); tag("TargetTail");
            Assert.True(x.IndexOf("x:Name=\"TargetLine\"", StringComparison.Ordinal) > x.IndexOf("</ScrollViewer>", StringComparison.Ordinal)
                        && x.IndexOf("x:Name=\"TargetLine\"", StringComparison.Ordinal) < x.IndexOf("x:Name=\"BakeBtn\"", StringComparison.Ordinal), "the target line is below the options and right above the Bake button");
            Assert.Contains(cs, "\"?\\n\\nIn the H2EK folder:\\n\" + o.Root + \"\\n\\n\" + o.Summary()", "the scenario confirm dialog names the H2EK folder");
            Assert.Contains(File.ReadAllText(Path.Combine(C.Project, @"src\H2GpuLightmapper\MainWindow.MapBake.cs")), "\"\\n\\nKit (H2EK folder) used for the bake: \" + o.Root", "the .map confirm dialog names the kit folder");
            Assert.Contains(cs, "Title = \"H2 GPU Lightmapper \" + _host.AppVersion + (root == null ? \"\" : \"  —  \" + root);", "the window title names the H2EK folder");
            Assert.Contains(cs, "TargetLead.Text = lead; TargetRoot.Text = root; TargetTail.Text = tail;", "the target line shows the folder");
            Assert.Contains(x, "Reset to 50M / 16", "reset link");
            Assert.Contains(x, "Gather rays (Monte-Carlo samples)", "rays label");
            Assert.NotContains(x.ToLowerInvariant(), "plucker", "the fixes are not shown");
        }

        private static IEnumerable<string> Sources()
        {
            foreach (var d in new[] { @"src\H2GpuLightmapper", @"tests\H2GpuLightmapper.Tests" })
                foreach (var f in Directory.GetFiles(Path.Combine(C.Project, d), "*.*", SearchOption.AllDirectories))
                    if ((f.EndsWith(".cs") || f.EndsWith(".py") || f.EndsWith(".ps1") || f.EndsWith(".xaml")) && f.IndexOf(@"\obj\", StringComparison.OrdinalIgnoreCase) < 0
                        && f.IndexOf(@"\bin\", StringComparison.OrdinalIgnoreCase) < 0) yield return f;
        }

        private static void NoRecursiveDelete()
        {
            string dd = "Directory" + "." + "Delete";
            var pats = new[]
            {
                new Regex(Regex.Escape(dd) + @"\s*\([^;]*,\s*(true|recursive\s*:\s*true)\s*\)"),
                new Regex(@"\." + "Delete" + @"\s*\(\s*(true|recursive\s*:\s*true)\s*\)"),
                new Regex("rm" + "tree"),
                new Regex("Delete" + "Directory" + @"\s*\("),
                new Regex("SHFile" + "Operation"),
                new Regex(@"(?i)\b(rd|rmdir)\s+/" + "s\\b"),
                new Regex("(?i)-Re" + @"curse\b[^\r\n]*-Force|Remove" + @"-Item[^\r\n]*-Re" + "curse"),
            };
            var hits = new List<string>();
            int files = 0;
            foreach (var f in Sources())
            {
                files++;
                var lines = File.ReadAllLines(f);
                for (int i = 0; i < lines.Length; i++)
                    foreach (var p in pats)
                        if (p.IsMatch(lines[i])) hits.Add(f.Substring(C.Project.Length + 1) + ":" + (i + 1) + ": " + lines[i].Trim());
            }
            Assert.True(files > 15, "scanned " + files + " files");
            Assert.True(hits.Count == 0, "recursive delete found:\n    " + string.Join("\n    ", hits));
            string remover = "RemoveTree" + "NoReparse(";      // assembled so this file does not match itself
            var callers = Sources().Where(f => File.ReadAllText(f).Contains(remover)).Select(f => f.Substring(C.Project.Length + 1)).ToList();
            var allowed = new[] { @"tests\H2GpuLightmapper.Tests\Harness.cs", @"tests\H2GpuLightmapper.Tests\Program.cs" };
            Assert.True(callers.All(c => allowed.Contains(c, StringComparer.OrdinalIgnoreCase)), "the tree remover is only used by the test sandbox cleanup: " + string.Join(", ", callers));
        }
    }
}

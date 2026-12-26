// S2.5 the window (FINAL_DESIGN section 4). Everything slow (discovery, scenario listing, payload extraction, the map query,
// the reuse gate's tags fingerprint, gpucheck, the bake itself) runs off the UI thread; results come back through the
// dispatcher. The bake options start at the defaults every launch; root and map are remembered in settings.json.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using H2GpuLightmapper.App;
using H2GpuLightmapper.Cli;
using H2GpuLightmapper.Core.Discovery;
using H2GpuLightmapper.Core.Payload;
using H2GpuLightmapper.Core.Preflight;
using H2GpuLightmapper.Core.Run;
using H2GpuLightmapper.Core.Safety;
using H2GpuLightmapper.Pipeline;
using H2GpuLightmapper.Ui;
using H2Lm.Proc;

namespace H2GpuLightmapper
{
    public partial class MainWindow : Window
    {
        private readonly Program.GuiArgs _g;
        private readonly AppHost _host;
        private readonly AppSettings _settings;
        private readonly ObservableCollection<LogItem> _log = new ObservableCollection<LogItem>();
        private readonly ConcurrentQueue<LogItem> _logQ = new ConcurrentQueue<LogItem>();
        private readonly ObservableCollection<StepChip> _chips = new ObservableCollection<StepChip>();
        private readonly DispatcherTimer _flush;
        private readonly List<string> _scenarios = new List<string>();
        private ICollectionView _scenarioView;
        private string _scenarioFilter = "";
        private bool _suppress;

        private string _root, _work;
        private ResolvedRuntime _rt;
        private ChildEnvironment _env;
        private bool _runtimeReady;
        private MapInfo _mapInfo;
        private int _rootVersion, _mapVersion, _reuseVersion;

        private BakeSession _session;
        private DateTime _bakeStarted;
        private double? _eta;
        private List<StepId> _planSteps;

        private string _attachRunDir;
        private LogTail _attachTail;
        private DispatcherTimer _attachTimer;
        private bool _closeAfterBake;
        private bool _aoAvailable;
        private string _aoWhy;
        /// <summary>A tag-writing / runtime-rewriting action outside a bake is running (restore, undo, recovery restore, repair):
        /// its name. Review fix (finding 7): the window cannot close and no other such action (or a bake) starts meanwhile.</summary>
        private string _op;
        private bool _closeAfterOp;

        public MainWindow() : this(new Program.GuiArgs()) { }

        public MainWindow(Program.GuiArgs g)
        {
            _g = g ?? new Program.GuiArgs();
            InitializeComponent();
            DarkTitleBar.Attach(this);
            _host = AppHost.Create(_g.Host);
            _settings = _host.LoadSettings();
            Title = "H2 GPU Lightmapper " + _host.AppVersion;
            LogList.ItemsSource = _log;
            foreach (var kv in StepChip.Names) _chips.Add(new StepChip { Step = kv.Key, Name = kv.Value, Key = kv.Key.ToString() });
            StepList.ItemsSource = _chips;
            _scenarioView = CollectionViewSource.GetDefaultView(_scenarios);
            _scenarioView.Filter = o => _scenarioFilter.Length == 0 || ((string)o).IndexOf(_scenarioFilter, StringComparison.OrdinalIgnoreCase) >= 0;
            ScenarioCombo.ItemsSource = _scenarioView;
            ScenarioCombo.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler(ScenarioText_Changed));
            // review fixes: Custom only with the guarded engine (or the explicit unguarded dev flag); Lightprobes only with the
            // T4 probe flag; AO only when the payload proved its AO engine (findings 16, 14, 15)
            QCustom.Visibility = _host.CustomAvailable ? Visibility.Visible : Visibility.Collapsed;
            // 1.7.0 Draft Super: HIDDEN (XAML starts it Collapsed) until the start-up check in OnLoaded finds a DirectX ray tracing (DXR 1.1) GPU
            MProbes.Visibility = _host.ProbesEnabled ? Visibility.Visible : Visibility.Collapsed;
            _aoAvailable = _host.AoEnabled(out _aoWhy);
            if (!_aoAvailable && AoCheck != null) { AoCheck.IsChecked = false; }
            if (Application.Current != null) Application.Current.SessionEnding += OnSessionEnding;
            InitTempUi();          // 0.6.8 bounded temp: Advanced > Temp folder / Keep captures for reuse / Temp size cap
            _flush = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(120) };
            _flush.Tick += (s, e) => FlushLog();
            _flush.Start();
            if (_g.Snapshot != null)
            {
                // the UI smoke test: laid out and rendered off-screen, never activated (no focus steal)
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = -32000; Top = -32000; ShowActivated = false; ShowInTaskbar = false;
            }
            Loaded += OnLoaded;
            Closing += OnClosing;
            // the options scroll when the window is short, so the progress and at least ~90 px of log stay visible
            SizeChanged += (s, e) => OptionsScroll.MaxHeight = Math.Max(160, ActualHeight * 0.62);
            UpdateOptionUi();
        }

        // ================================================================== start-up

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            Log(Palette.Dim, "H2 GPU Lightmapper " + _host.AppVersion + " (exe " + AppHost.ExeVersion + ")   payload: " + (_host.HasPayload ? _host.Source.Describe : "NONE"));
            if (!_host.HasPayload)
            {
                SetStatus(Palette.Bad, "This build cannot bake: " + _host.PayloadError);
                BakeBtn.IsEnabled = false;
            }
            StartDraftShowCheck();
            if (_g.Preset != null)
            {
                foreach (var p in _g.Preset.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim().ToLowerInvariant()))
                {
                    switch (p)
                    {
                        case "custom": if (QCustom.Visibility == Visibility.Visible) QCustom.IsChecked = true; break;
                        case "low": QLow.IsChecked = true; break;
                        case "draft": if (QDraft.Visibility == Visibility.Visible) QDraft.IsChecked = true; else _pendingDraft = true; break;
                        case "ao": AoCheck.IsChecked = true; break;
                        case "advanced": AdvancedExpander.IsExpanded = true; break;
                        case "probes": if (MProbes.Visibility == Visibility.Visible) MProbes.IsChecked = true; break;
                        case "lightmap": MLightmap.IsChecked = true; break;
                        case "aoonly": MAoOnly.IsChecked = true; break;
                        case "seamstitch": MSeamStitch.IsChecked = true; break;
                        case "stageonly": StageOnlyCheck.IsChecked = true; break;
                        case "responsive": ResponsiveCheck.IsChecked = true; AdvancedExpander.IsExpanded = true; break;
                        case "exactvertex": ExactVertexCheck.IsChecked = true; AdvancedExpander.IsExpanded = true; break;
                        case "stitchseams": StitchSeamsCheck.IsChecked = true; AdvancedExpander.IsExpanded = true; break;
                        case "writep8": WriteP8Check.IsChecked = true; AdvancedExpander.IsExpanded = true; break;
                        case "sceneryperm": SceneryPermCheck.IsChecked = true; AdvancedExpander.IsExpanded = true; break;
                        case "widefill": FillWideHolesCheck.IsChecked = true; AdvancedExpander.IsExpanded = true; break;
                        case "rebakehint": RebakeHintCheck.IsChecked = true; AdvancedExpander.IsExpanded = true; break;
                        case "directsamples": DirectSamplesCheck.IsChecked = true; AdvancedExpander.IsExpanded = true; break;
                        case "capturepath": CapturePathCheck.IsChecked = true; AdvancedExpander.IsExpanded = true; break;
                    }
                }
                UpdateOptionUi();
            }
            if (_g.Snapshot != null)
            {
                var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(Math.Max(200, _g.SnapshotDelayMs)) };
                t.Tick += (s, a) =>
                {
                    t.Stop();
                    if (_g.AutoBake && !_busy)
                    {
                        // UI test: press Bake (stage-only presets skip the install confirmation); snapshot when the run ends
                        BakeBtn_Click(BakeBtn, null);
                        var guard = new DispatcherTimer { Interval = TimeSpan.FromMinutes(3) };
                        guard.Tick += (s2, a2) => { guard.Stop(); SaveSnapshot(_g.Snapshot + ".timeout.png"); CancelBake(); };
                        guard.Start();
                        if (!BakeRunning) { SaveSnapshot(_g.Snapshot); Close(); }
                        return;
                    }
                    SaveSnapshot(_g.Snapshot); Close();
                };
                t.Start();
            }
            if (!_g.NoStartupWork) StartDiscovery();
        }

        private void SaveSnapshot(string path)
        {
            try
            {
                var root = (FrameworkElement)Content;
                var dpi = VisualTreeHelper.GetDpi(this);
                var bmp = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth * dpi.DpiScaleX), (int)Math.Ceiling(root.ActualHeight * dpi.DpiScaleY),
                                                 96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32);
                var dv = new DrawingVisual();
                using (var dc = dv.RenderOpen())
                {
                    dc.DrawRectangle(Background, null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
                    dc.DrawRectangle(new VisualBrush(root), null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
                }
                bmp.Render(dv);
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(bmp));
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
                using (var fs = new FileStream(path, FileMode.Create, FileAccess.Write)) enc.Save(fs);
                // 0.6.12 (UI test only): the WHOLE options panel beside it (<snapshot>.options.png), because the options scroll and the window shot only shows their top
                var opts = OptionsScroll != null ? OptionsScroll.Content as FrameworkElement : null;
                if (opts != null && opts.ActualWidth > 0 && opts.ActualHeight > 0)
                {
                    var b2 = new RenderTargetBitmap((int)Math.Ceiling(opts.ActualWidth * dpi.DpiScaleX), (int)Math.Ceiling(opts.ActualHeight * dpi.DpiScaleY),
                                                    96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32);
                    var dv2 = new DrawingVisual();
                    using (var dc = dv2.RenderOpen())
                    {
                        dc.DrawRectangle(Background, null, new Rect(0, 0, opts.ActualWidth, opts.ActualHeight));
                        dc.DrawRectangle(new VisualBrush(opts), null, new Rect(0, 0, opts.ActualWidth, opts.ActualHeight));
                    }
                    b2.Render(dv2);
                    var e2 = new PngBitmapEncoder();
                    e2.Frames.Add(BitmapFrame.Create(b2));
                    using (var fs = new FileStream(path + ".options.png", FileMode.Create, FileAccess.Write)) e2.Save(fs);
                }
            }
            catch (Exception ex) { try { File.WriteAllText(path + ".error.txt", ex.ToString()); } catch { } }
        }

        private void StartDiscovery()
        {
            Task.Run(() => H2ekDiscovery.Discover(new DiscoveryOptions { Remembered = _settings.Roots })).ContinueWith(t =>
            {
                var list = t.Status == TaskStatus.RanToCompletion ? t.Result : new List<RootCandidate>();
                if (_g.Root != null)
                {
                    var b = H2ekDiscovery.FromBrowse(_g.Root);
                    if (b != null && !list.Any(c => SamePath(c.Root, b.Root))) list.Insert(0, b);
                }
                Dispatcher.BeginInvoke(new Action(() => FillRoots(list, _g.Root ?? _settings.LastRoot)));
            });
        }

        private static bool SamePath(string a, string b)
        {
            try { return string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase); } catch { return false; }
        }

        private void FillRoots(List<RootCandidate> list, string prefer)
        {
            _suppress = true;
            var items = list.Select(c => new RootItem { Root = c.Root, Display = c.Root + "   — " + c.Label + (c.HasToolFast ? "" : " (no tool_fast.exe)") }).ToList();
            RootCombo.ItemsSource = items;
            var pick = items.FirstOrDefault(i => prefer != null && SamePath(i.Root, prefer))
                    ?? items.FirstOrDefault(i => list.First(c => c.Root == i.Root).HasToolFast) ?? items.FirstOrDefault();
            _suppress = false;
            if (pick == null) { ToolStatus.Text = "No H2EK found: use Browse… to pick the folder with tool_fast.exe."; ToolStatus.Foreground = Palette.Warn; return; }
            RootCombo.SelectedItem = pick;
        }

        private void RootCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppress) return;
            var it = RootCombo.SelectedItem as RootItem;
            if (it != null) SetRoot(it.Root);
        }

        private void BrowseBtn_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Pick tool_fast.exe in the Halo 2 Editing Kit folder", Filter = "tool_fast.exe|tool_fast.exe|All files|*.*",
                CheckFileExists = true, InitialDirectory = _root != null && Directory.Exists(_root) ? _root : null,
            };
            if (dlg.ShowDialog(this) != true) return;
            var c = H2ekDiscovery.FromBrowse(dlg.FileName);
            if (c == null || !Directory.Exists(Path.Combine(c.Root, "tags"))) { MessageBox.Show(this, "That is not an H2EK folder (it needs tags\\ next to tool_fast.exe).", "H2 GPU Lightmapper", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
            var items = (RootCombo.ItemsSource as IEnumerable<RootItem> ?? new RootItem[0]).ToList();
            var ex = items.FirstOrDefault(i => SamePath(i.Root, c.Root));
            if (ex == null) { ex = new RootItem { Root = c.Root, Display = c.Root + "   — picked" }; items.Insert(0, ex); RootCombo.ItemsSource = items; }
            RootCombo.SelectedItem = ex;
        }

        private void SetRoot(string root)
        {
            int ver = ++_rootVersion;
            DetachView();
            _root = root;
            _work = ShellPaths.WorkOf(root);
            foreach (var m in Core.Payload.WorkMigration.TakeMessages()) Log(Palette.Dim, m);      // 0.6.12: GPU Lightmap Work -> GPU Work
            _rt = null; _env = null; _runtimeReady = false; _mapInfo = null; _mapQuery = null;
            WorkBox.Text = _work;
            UpdateTargetUi();
            TempBox.Text = ShellPaths.TempOf(_work); TempSizeText.Text = "";
            ToolStatus.Text = "Checking " + root + " …";
            ToolStatus.Foreground = Palette.Dim;
            _scenarios.Clear(); _scenarioView.Refresh();
            BspCombo.ItemsSource = null;
            MapInfo.Text = "";
            SetMapInfoWarn(false);
            var inst = _host.HasPayload ? _host.Manifest.InstComponent : null;
            Task.Run(() =>
            {
                var tool = ToolFast.Identify(root);
                string pathBad = BakeSession.PathTextProblem(root);
                string drvWhy = null;
                bool drvOk = _host.HasPayload && _host.DriveRootEnabled(out drvWhy);     // X1
                var pf = PreflightChecks.Run(root, new PreflightOptions
                {
                    ProbeWrite = false, RunToolSmoke = false, InstDirName = inst == null ? null : inst.DirName, InstMaxPathLen = inst == null ? 0 : inst.MaxPathLen,
                    AliasLocalAppData = _host.Paths.AliasLocalAppData, AliasVolumeRoot = _host.Paths.AliasVolumeRoot, AllowDriveRoot = drvOk,
                    FarmsInTemp = _host.HasPayload && _host.Manifest.FarmsInTemp,
                });
                var scen = MapQuery.Scenarios(root);
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (ver != _rootVersion) return;
                    var fails = pf.Failures.Select(f => f.Message).ToList();
                    if (pathBad != null && !fails.Contains(pathBad)) fails.Insert(0, pathBad);
                    ToolStatus.Text = tool.StatusLine + (fails.Count > 0 ? "\n" + string.Join("\n", fails.Where(f => f != tool.StatusLine)) : "");
                    ToolStatus.Foreground = tool.Verdict == ToolVerdict.Supported && fails.Count == 0 ? Palette.Good : Palette.Bad;
                    _scenarios.Clear(); _scenarios.AddRange(scen); _scenarioFilter = ""; _scenarioView.Refresh();
                    string want = _g.Scenario ?? (SamePath(_settings.LastRoot ?? "", root) ? _settings.LastScenario : null);
                    string norm = BakeOptions.NormalizeScenario(root, want);
                    var hit = norm == null ? null : _scenarios.FirstOrDefault(s => string.Equals(s, norm, StringComparison.OrdinalIgnoreCase));
                    if (hit != null) ScenarioCombo.SelectedItem = hit;
                    Log(Palette.Dim, "H2EK " + root + ": " + tool.StatusLine + "; " + scen.Count + " scenario(s)");
                }));
                if (!_host.HasPayload) return;
                Dispatcher.BeginInvoke(new Action(() => { if (ver == _rootVersion) SetStatus(Palette.Dim, "Preparing the runtime (the first start takes a few seconds)…"); }));
                try
                {
                    var q = _host.Installer.StartupEnsure(root);
                    var rt = _host.Resolve(root);
                    var env = BakeEnv.Build(rt);
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (ver != _rootVersion) return;
                        _rt = rt; _env = env; _runtimeReady = q.Ok;
                        SetStatus(q.Ok ? Palette.Dim : Palette.Bad, q.Ok ? "Ready." : "The runtime is damaged: " + q + " (Advanced > Repair runtime)");
                        RefreshMap();
                    }));
                    GpuProbe(ver, rt, inst);
                }
                catch (Exception ex)
                {
                    Dispatcher.BeginInvoke(new Action(() => { if (ver == _rootVersion) SetStatus(Palette.Bad, "The runtime could not be prepared on this H2EK: " + ex.Message); }));
                }
                Recovery(ver, root);
                TempSweep(ver, root);      // 0.6.8: the start-up sweep of this H2EK's temporary folder, then its size
            });
        }

        private void GpuProbe(int ver, ResolvedRuntime rt, PayloadComponent inst)
        {
            if (rt.GpuCheckExe == null) { Dispatcher.BeginInvoke(new Action(() => { GpuLine.Text = "GPU: the payload has no gpucheck.exe"; _gpuChecked = true; _gpu = null; UpdatePrecisionUi(); })); return; }
            var r = GpuCheck.Run(rt.GpuCheckExe);
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (ver != _rootVersion) return;
                string vram = "";
                if (r.DedicatedVideoMemoryBytes.HasValue)
                {
                    long? other = GpuLimits.ComputeOtherUse(r.DedicatedVideoMemoryBytes, r.LiveBudgetBytes, r.LiveProcessUsageBytes, r.SystemDedicatedUsageBytes);
                    vram = "   VRAM " + (r.DedicatedVideoMemoryBytes.Value / 1073741824.0).ToString("0.0", CultureInfo.InvariantCulture) + " GiB"
                           + (other.HasValue ? ", " + (other.Value / 1073741824.0).ToString("0.0", CultureInfo.InvariantCulture) + " GiB in use by programs now" : "");
                }
                _gpu = r; _gpuChecked = true;
                _gpuExtra = vram + (r.Advice != null && r.Advice.Count > 0 ? "\n" + string.Join("\n", r.Advice) : "");
                UpdatePrecisionUi();
            }));
        }

        // ---- Graphics card group (always visible): the GPU line + the precision the bake will run in. Compatibility mode (DF64) is automatic: a GPU without
        // FP64 is accepted when the engine this bake would run has the mode (EngineHasCompat), else the plain 0.6.3 refusal text shows here too.
        private GpuCheckResult _gpu;
        private bool _gpuChecked;
        private string _gpuExtra = "";

        private void UpdatePrecisionUi()
        {
            if (!IsInitialized || GpuLine == null || PrecisionLine == null) return;
            if (!_gpuChecked) return;       // the XAML text ("checking the graphics card") stays until the probe answers
            List<string> perr;
            var o = ReadOptions(out perr);
            bool compat = _host.EngineHasCompat(o);
            string text; Brush brush; string tip = null;
            if (_gpu == null || !_gpu.Ran || _gpu.Raw == null)
            {
                text = GpuCheck.PrecisionText(PrecisionMode.Unknown, compat); brush = Palette.Dim;
            }
            else
            {
                var mode = GpuCheck.ApplyEngine(_gpu, compat);
                GpuLine.Text = _gpu.Line + _gpuExtra;
                GpuLine.Foreground = _gpu.Ok ? Palette.Dim : Palette.Bad;
                if (mode == PrecisionMode.Full) { text = GpuCheck.PrecisionFull; brush = Palette.Good; }
                else if (mode == PrecisionMode.Compat)
                {
                    text = GpuCheck.PrecisionCompat; brush = Palette.Warn;
                    tip = "Your graphics card has no double-precision (FP64) support. The engine runs its FP32-only double-single (DF64) kernels instead, picked automatically; there is nothing to switch on. "
                          + "Experimental: the lightmap matched full precision in testing, and it may be slower. Not tested on Intel or Qualcomm GPUs or on Windows on ARM yet.";
                }
                else if (GpuCheck.NoFp64(_gpu)) { text = "Precision: not possible - " + GpuCheck.NoFp64Plain; brush = Palette.Bad; }
                else { text = "Precision: unknown (the GPU check failed)"; brush = Palette.Bad; }
            }
            if (_gpu == null || !_gpu.Ran || _gpu.Raw == null) { GpuLine.Foreground = Palette.Dim; }
            PrecisionLine.Text = text; PrecisionLine.Foreground = brush; PrecisionLine.ToolTip = tip;
        }

        /// <summary>Startup recovery (section 9): interrupted runs are marked, an own stale lock is released, a half-finished
        /// install is offered for restore; a run alive in another window is attached read-only.</summary>
        private void Recovery(int ver, string root)
        {
            string work = ShellPaths.WorkOf(root);
            if (!Directory.Exists(work)) return;
            List<RecoveryItem> items;
            try { items = StartupRecovery.Scan(work); } catch (Exception) { return; }
            CurrentRun cur;
            var ak = CurrentRun.Inspect(work, out cur);
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (ver != _rootVersion) return;
                if (_g.Snapshot != null) { foreach (var it in items) Log(Palette.Warn, "recovery (snapshot mode, not acted on): " + it); return; }
                // review fix (finding 1): a marker of a bake that is still running (another window, the launcher, a research bake)
                // is never offered for a restore -- restoring over a set that is being written would mix two lightmaps
                bool liveElsewhere = ak == AttachKind.LiveOtherShell;
                foreach (var it in items)
                {
                    if (it.InUse || (liveElsewhere && (it.Kind == RecoveryKind.InstallMarker || it.Kind == RecoveryKind.ToolWriteBackMarker)))
                    {
                        Log(Palette.Dim, "recovery: " + it.Message + " -- in use by a running bake (" + (it.InUseWhy ?? "another window") + "); left alone");
                        continue;
                    }
                    switch (it.Kind)
                    {
                        case RecoveryKind.InterruptedRun:
                            StartupRecovery.MarkInterrupted(work, it);
                            Log(Palette.Warn, "recovery: " + it.Message + " -- marked INTERRUPTED");
                            break;
                        case RecoveryKind.StaleOwnLock:
                            Log(Palette.Warn, "recovery: " + it.Message + (StartupRecovery.ReleaseStaleOwnLock(work) ? " -- released" : " -- left"));
                            break;
                        case RecoveryKind.InstallMarker:
                            if (_op == null && MessageBox.Show(this, it.Message + "\n\nRestore the previous lightmap from its backup now?", it.IsTagRestore ? "A restore did not finish" : "An install did not finish",
                                                MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
                                RestoreMarker(root, work, it);
                            else Log(Palette.Warn, "recovery: " + it.Message + " (not restored; Bake stays refused until it is)");
                            break;
                        default:
                            {
                                // R1 fix (V6 finding K2): a write-back killed before the tool saved left the set unchanged -- prove it
                                // (md5 against the copy gpu_bake made before [4]) and set the marker aside instead of restoring
                                // an OLDER backup or refusing every bake of this BSP forever
                                if (_op == null)
                                {
                                    StartupRecovery.UnchangedResult un = null;
                                    try { using (TagWriteGate.Enter(work, "the recovery check")) un = StartupRecovery.ClearToolMarkerIfUnchanged(work, root, it, DateTime.Now); }
                                    catch (SafetyException e) { Log(Palette.Warn, "recovery check refused: " + e.Message); }
                                    if (un != null && un.Cleared) { Log(Palette.Good, "recovery: " + it.Message + " -- " + un.Message); break; }
                                    if (un != null) Log(Palette.Dim, "recovery check: " + un.Message);
                                }
                                // review fix (finding 6): the tool write-back's marker names the set: offer its newest differing backup
                                var set = StartupRecovery.SetFor(it, root);
                                var c = set == null ? null : TagRestore.Newest(work, set);
                                if (c != null && _op == null && MessageBox.Show(this, it.Message + "\n\nRestore " + set.Prefix + " from the backup " + c.Name + " now?" + (c.Verified ? "" : "\n(a legacy backup without md5s: restored as found)"),
                                                                 "A write-back did not finish", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
                                    RunTagRestore(work, set, c, "recovery restore");
                                else
                                {
                                    if (c == null) MessageBox.Show(this, it.Message + "\n\n(No backup of this lightmap was found to restore it from automatically.)", "A write-back did not finish", MessageBoxButton.OK, MessageBoxImage.Warning);
                                    Log(Palette.Warn, "recovery: " + it.Message);
                                }
                                break;
                            }
                    }
                }
                if (ak == AttachKind.LiveOtherShell && cur != null) AttachView(cur);
            }));
        }

        private void RestoreMarker(string root, string work, RecoveryItem it)
        {
            if (_rt == null) { MessageBox.Show(this, "The runtime is not ready yet; try again in a moment (or use --cli restore --recover).", "H2 GPU Lightmapper"); return; }
            TagRestoreRequest req;
            try { req = StartupRecovery.RestoreRequestFor(it, root, work); }
            catch (SafetyException e) { MessageBox.Show(this, e.Message, "Restore", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
            req.PyExe = _rt.PyExe; req.LmwInstallPy = _rt.LmwInstallPy; req.Env = _env;
            RunOp("recovery restore", work, null, lease => TagInstaller.Restore(req), r => r.Outcome + ": " + r.Message, r => r.Outcome == InstallOutcome.Installed, "Restore");
        }

        // ================================================================== tag-writing actions outside a bake (review fixes 2 + 7)

        /// <summary>
        /// Runs a tag-writing (or runtime-rewriting) action off the UI thread, gated: refused while a bake runs on this H2EK or a
        /// live holder has the GPU lock (TagWriteGate); the GPU lock is held for its duration; the window cannot close, the
        /// restore / undo / repair buttons and Bake are disabled until it ends; Windows is asked to hold a shutdown meanwhile.
        /// </summary>
        private void RunOp<T>(string name, string work, string scenario, Func<TagWriteLease, T> body, Func<T, string> describe, Func<T, bool> ok, string title,
                              Action<T, bool> present = null)
        {
            if (_op != null) { MessageBox.Show(this, "\"" + _op + "\" is still running.", title, MessageBoxButton.OK, MessageBoxImage.Information); return; }
            if (BakeRunning) { MessageBox.Show(this, "A bake is running in this window.", title, MessageBoxButton.OK, MessageBoxImage.Information); return; }
            string why = TagWriteGate.Blocked(work, name);
            if (why != null) { MessageBox.Show(this, why, title, MessageBoxButton.OK, MessageBoxImage.Warning); return; }
            SetOp(name);
            Task.Run(() =>
            {
                using (var lease = TagWriteGate.Enter(work, name, scenario)) return body(lease);
            }).ContinueWith(t => Dispatcher.BeginInvoke(new Action(() =>
            {
                SetOp(null);
                bool good = t.Status == TaskStatus.RanToCompletion && ok(t.Result);
                string m = t.Status == TaskStatus.RanToCompletion ? describe(t.Result) : name + " refused / failed: " + t.Exception.GetBaseException().Message;
                Log(good ? Palette.Good : Palette.Bad, name + ": " + m);
                if (_closeAfterOp) { Close(); return; }
                if (present != null && t.Status == TaskStatus.RanToCompletion) present(t.Result, good);
                else MessageBox.Show(this, m, title, MessageBoxButton.OK, good ? MessageBoxImage.Information : MessageBoxImage.Warning);
                RefreshMap();
            })));
        }

        private void RunTagRestore(string work, TagSet set, RestoreCandidate c, string name)
        {
            RunOp(name, work, set.ScenarioRel, lease => TagRestore.Restore(work, set, c, DateTime.Now, lease.LockContent), r => r.Message, r => r.Outcome == RestoreOutcome.Restored, "Restore previous lightmap");
        }

        private void SetOp(string name)
        {
            _op = name;
            if (name != null) { ShutdownBlock.Create(this, "H2 GPU Lightmapper is writing lightmap tags (" + name + ")"); SetStatus(Palette.Fg, name + " …"); }
            else ShutdownBlock.Destroy(this);
            UpdateActionButtons();
        }

        /// <summary>Restore / Undo / Repair / Bake / the options are usable only when nothing else runs or is attached.</summary>
        private void UpdateActionButtons()
        {
            bool free = !_busy && _op == null && _attachRunDir == null;
            RestoreBtn.IsEnabled = free;
            OptionsPanel.IsEnabled = free;
            BakeBtn.IsEnabled = free && _host.HasPayload;
            CancelBtn.IsEnabled = _busy || _attachRunDir != null;
        }

        private void OnSessionEnding(object sender, SessionEndingCancelEventArgs e)
        {
            bool tagWrite = _op != null || (CurRun != null && CurRun.Status.InTagWrite);
            if (tagWrite) e.Cancel = true;      // Windows shows the ShutdownBlock reason; a forced shutdown still ends the process
        }

        // ================================================================== map

        private void ScenarioText_Changed(object sender, TextChangedEventArgs e)
        {
            if (_suppress) return;
            string t = ScenarioCombo.Text ?? "";
            if (ScenarioCombo.SelectedItem is string sel && string.Equals(sel, t, StringComparison.OrdinalIgnoreCase)) return;
            _scenarioFilter = t.Trim();
            _scenarioView.Refresh();
            if (ScenarioCombo.IsKeyboardFocusWithin && !ScenarioCombo.IsDropDownOpen && _scenarioFilter.Length > 0) ScenarioCombo.IsDropDownOpen = true;
        }

        /// <summary>The second way to pick a scenario: an Explorer-like window that opens at the H2EK.</summary>
        private void ScenarioBrowse_Click(object sender, RoutedEventArgs e)
        {
            string root = _root;
            if (root == null) { MessageBox.Show(this, "Pick the H2EK folder first.", "H2 GPU Lightmapper", MessageBoxButton.OK, MessageBoxImage.Information); return; }
            var w = new ScenarioBrowser(root, _scenarios, () => MapQuery.Scenarios(root)) { Owner = this };
            if (w.ShowDialog() != true || _root != root) return;
            PickScenario(w.Picked, w.Found);
        }

        private void PickScenario(string rel, List<string> found)
        {
            // the box filters its list by what is typed in it: show everything again first, and take over maps saved since the list was made
            _suppress = true;
            if (found != null && !_scenarios.Contains(rel)) { _scenarios.Clear(); _scenarios.AddRange(found); }
            _scenarioFilter = ""; _scenarioView.Refresh();
            _suppress = false;
            ScenarioCombo.IsDropDownOpen = false;
            ScenarioCombo.SelectedItem = rel;
            ScenarioCombo.Text = rel;
        }

        private void ShowBackupWarning()
        {
            if (ScenarioWarn == null) return;
            string note = IsMapSource ? null : ScenarioTree.BackupNote(CurScenario, _scenarios);
            ScenarioWarn.Text = note ?? "";
            ScenarioWarn.Visibility = note == null ? Visibility.Collapsed : Visibility.Visible;
        }

        private void ScenarioCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            var s = ScenarioCombo.SelectedItem as string;
            ShowBackupWarning();
            if (s == null || _root == null) return;
            _scenarioFilter = "";
            // first the BSPs beside the scenario (instant, from the folder); the map query then adds the ones the scenario references from other folders (0.6.4)
            var bsps = MapQuery.Bsps(_root, s).Select(BspChoice.Plain).ToList();
            _bspNotes = new List<string>();
            _suppress = true;
            BspCombo.ItemsSource = bsps;
            _suppress = false;
            string want = _g.Bsp ?? (string.Equals(s, _settings.LastScenario, StringComparison.OrdinalIgnoreCase) ? _settings.LastBsp : null);
            BspCombo.SelectedItem = bsps.FirstOrDefault(b => string.Equals(b.Name, want, StringComparison.OrdinalIgnoreCase)) ?? bsps.FirstOrDefault();
            if (bsps.Count == 0)
            {
                MapInfo.Text = "No .scenario_structure_bsp in this scenario's folder.";
                SetMapInfoWarn(false);
                ListBspsFromScenario(s, want);       // none beside the scenario: they may all be in other folders
            }
        }

        /// <summary>0.6.4: nothing in the scenario's own folder to run the per-BSP map query on, so ask the scenario alone for its structure_bsps list.</summary>
        private void ListBspsFromScenario(string scen, string want)
        {
            var rt = _rt; var env = _env; string root = _root;
            if (rt == null || !_runtimeReady || root == null || !_host.HasPayload) return;
            Task.Run(() =>
            {
                MapInfo mi;
                var set = TagSet.For(root, scen, "");
                var args = MapQuery.Args(Path.Combine(rt.InstDir, InstLayout.TagIoDir), set.ScenarioFile, "", Path.Combine(set.TagDir, set.LtmpName));
                try { mi = MapQuery.Run(rt.PyExe, args, rt.Work, env); } catch (Exception ex) { mi = new MapInfo { Error = ex.Message }; }
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (!string.Equals(CurScenario, scen, StringComparison.OrdinalIgnoreCase) || CurBsp != null || mi == null || !mi.Ok) return;
                    ApplyBspChoices(root, scen, mi, want);
                    if (CurBsp != null) RefreshMap();
                    else MapInfo.Text = "No BSP of this scenario can be baked." + (_bspNotes.Count > 0 ? "  " + string.Join("  ", _bspNotes) : "");
                }));
            });
        }

        /// <summary>The BSP picker's entries from a map query: every BSP the scenario's structure_bsps references, by its tag path wherever it lives; one in
        /// another folder is labelled "name  (from folder)" and only offered when the engine can bake it (AppHost.CrossFolderBspWhy). Keeps the current
        /// selection when it is still listed. Returns false when the list is unchanged.</summary>
        private bool ApplyBspChoices(string root, string scen, MapInfo mi, string preferName)
        {
            string why = _host.HasPayload ? _host.CrossFolderBspWhy(BakeOptions.Defaults()) : "no payload";
            List<string> notes;
            var ordered = MapQuery.BspChoices(root, scen, mi.BspRefs, why, out notes);
            _bspNotes = notes;
            if (ordered.Count == 0) return false;
            var cur = BspCombo.ItemsSource as List<BspChoice>;
            if (cur != null && ordered.Select(b => b.Label).SequenceEqual(cur.Select(b => b.Label), StringComparer.OrdinalIgnoreCase)) return false;
            var keep = BspCombo.SelectedItem as BspChoice;
            string keepLabel = keep == null ? null : keep.Label;
            _suppress = true;
            BspCombo.ItemsSource = ordered;
            BspCombo.SelectedItem = ordered.FirstOrDefault(b => keepLabel != null && string.Equals(b.Label, keepLabel, StringComparison.OrdinalIgnoreCase))
                                    ?? ordered.FirstOrDefault(b => preferName != null && string.Equals(b.Name, preferName, StringComparison.OrdinalIgnoreCase))
                                    ?? ordered.FirstOrDefault();
            _suppress = false;
            return true;
        }

        private List<string> _bspNotes = new List<string>();

        private void BspCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppress) return;
            UpdateTargetUi();
            RefreshMap();
        }

        private string CurScenario { get { return ScenarioCombo.SelectedItem as string; } }
        private string CurBsp { get { var b = BspCombo.SelectedItem as BspChoice; return b == null ? null : b.Name; } }
        /// <summary>The selected BSP's tags-relative tag path when it lives in another folder than the scenario (0.6.4), else null.</summary>
        private string CurBspRel { get { var b = BspCombo.SelectedItem as BspChoice; return b == null ? null : b.Rel; } }

        /// <summary>Info line: probe points, lightmap + environments, the last capture, the last bake. Then the reuse gate.</summary>
        private void RefreshMap()
        {
            if (IsMapSource) { if (_mapQuery == null) RefreshMapFile(); return; }        // milestone 2: the .map source is queried by MainWindow.MapBake.cs
            string root = _root, scen = CurScenario, bsp = CurBsp;
            if (root == null || scen == null || bsp == null) return;
            int ver = ++_mapVersion;
            _mapInfo = null;
            MapInfo.Text = "Reading the map…";
            SetMapInfoWarn(false);
            var rt = _rt; var env = _env;
            Task.Run(() =>
            {
                MapInfo mi = null;
                if (rt != null && _runtimeReady)
                {
                    var set = TagSet.For(root, scen, bsp);
                    var args = MapQuery.Args(Path.Combine(rt.InstDir, InstLayout.TagIoDir), set.ScenarioFile, bsp, Path.Combine(set.TagDir, set.LtmpName));
                    try { mi = MapQuery.Run(rt.PyExe, args, rt.Work, env); } catch (Exception ex) { mi = new MapInfo { Error = ex.Message }; }
                }
                var hist = History.Load(ShellPaths.WorkOf(root));
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (ver != _mapVersion) return;
                    _mapInfo = mi;
                    if (mi != null && mi.Ok && mi.BspRefs.Count + mi.Bsps.Count > 0)
                    {
                        // 0.6.4: every BSP the scenario references, other folders included (labelled); the BSP asked about stays selected
                        var qi = mi.BspRefs.Count > 0 ? mi : new MapInfo { BspRefs = mi.Bsps.ToList() };
                        string keepName = bsp;
                        if (ApplyBspChoices(root, scen, qi, keepName) && CurBsp != null && !string.Equals(CurBsp, bsp, StringComparison.OrdinalIgnoreCase)) { RefreshMap(); return; }
                    }
                    MapInfo.Text = MapInfoText(mi, hist, scen, bsp, CurBspRel) + (_bspNotes.Count > 0 ? "  ·  " + string.Join("  ", _bspNotes) : "");
                    SetMapInfoWarn(mi != null && mi.Ok && mi.EmptyInstanceShort() != null);
                    UpdateOptionUi();
                    RefreshReuse();
                }));
            });
        }

        /// <summary>1.0: the map info line in the warning colour while it carries the empty-instanced-geometry warning; otherwise the colour this
        /// method set is taken back (the line's own style), and any other colour is left as it was.</summary>
        private void SetMapInfoWarn(bool warn)
        {
            if (warn) MapInfo.Foreground = Palette.Warn;
            else if (MapInfo.Foreground == Palette.Warn) MapInfo.ClearValue(TextBlock.ForegroundProperty);
        }

        private static string MapInfoText(MapInfo mi, List<HistoryEntry> hist, string scen, string bsp, string bspRel = null)
        {
            var parts = new List<string>();
            if (bspRel != null) parts.Add("BSP tag in " + BakeOptions.BspFolder(bspRel) + " (the lightmap is written beside the scenario)");
            if (mi == null) parts.Add("probe points: (runtime not ready)");
            else if (!mi.Ok) parts.Add("map query failed: " + (mi.Error ?? mi.PointsError));
            else
            {
                parts.Add(mi.Points == 0 ? "no light probe points" : mi.Points + " light probe point(s)");
                parts.Add(mi.LtmpExists ? "lightmap present" + (mi.Envs.HasValue ? " (" + mi.Envs + " lighting environment(s))" : "") : "no lightmap yet");
                string ew = mi.EmptyInstanceShort();        // 1.0: instanced geometry with no visible geometry (a % object holding only +portal faces): a warning only
                if (ew != null) parts.Add(ew);
            }
            var last = History.Last(hist, scen, bsp);
            if (last != null) parts.Add("last bake " + last.StartedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + " " + last.Quality + " " + last.State.ToLowerInvariant() + " (" + History.Dur(last.Seconds) + ")");
            return string.Join("  ·  ", parts);
        }

        /// <summary>The capture-reuse verdict for one BSP (the lightmap worker, or the probe worker in Lightprobes mode); null when it has no capture yet.
        /// Shared by the reuse checkbox and "Bake all BSPs" (which decides reuse per BSP). Runs off the UI thread.</summary>
        private ReuseVerdict ReuseVerdictFor(string root, string scen, string bsp, BakeOptions o, Lazy<TagsFingerprint> tags = null)
        {
            string work = ShellPaths.WorkOf(root);
            if (tags == null) { var set = TagSet.For(root, scen, bsp); tags = new Lazy<TagsFingerprint>(() => TagsFingerprint.Compute(root, set)); }
            bool probes = o.Mode == BakeMode.Probes;
            int? w = WorkerPeek.Registered(work, scen, bsp, probes);
            if (!w.HasValue) return null;
            string engineRel = BakePlanner.GpuBakeRel(o, _host.Manifest);
            var t = tags;
            return CaptureRecord.Evaluate(BakePlanner.FarmDir(_host.Installer.FarmRootOf(work), w.Value), CaptureIdentity.For(o, _host.Manifest, root, engineRel, probes), scen, bsp, probes, () => t.Value);
        }

        /// <summary>The reuse checkbox: enabled only when the capture record matches (section 7), otherwise disabled with the reason.
        /// 1.7.1: with "Bake all BSPs" ticked it stays tickable (each BSP's own capture then decides, RunNextOfAll).</summary>
        private void RefreshReuse()
        {
            string root = _root, scen = CurScenario, bsp = CurBsp;
            if (root == null || scen == null || bsp == null || !_host.HasPayload) return;
            var o = ReadOptions(out _);
            int ver = ++_reuseVersion;
            ReuseReason.Text = "Checking the capture…";
            int points = _mapInfo != null && _mapInfo.Points.HasValue ? _mapInfo.Points.Value : 0;
            Task.Run(() =>
            {
                string work = ShellPaths.WorkOf(root);
                var set = TagSet.For(root, scen, bsp);
                var tags = new Lazy<TagsFingerprint>(() => TagsFingerprint.Compute(root, set));
                string engineRel = BakePlanner.GpuBakeRel(o, _host.Manifest);
                ReuseVerdict v = ReuseVerdictFor(root, scen, bsp, o, tags);
                string extra = null;
                if (v != null)
                {
                    if (o.Mode == BakeMode.Standard && points > 0)
                    {
                        int? m = WorkerPeek.Registered(work, scen, bsp, true);
                        var vm = m.HasValue ? CaptureRecord.Evaluate(BakePlanner.FarmDir(_host.Installer.FarmRootOf(work), m.Value), CaptureIdentity.For(o, _host.Manifest, root, engineRel, true), scen, bsp, true, () => tags.Value) : null;
                        extra = vm != null && vm.Allowed ? "the probe capture too" : "the probe pass makes a new probe capture";
                    }
                }
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (ver != _reuseVersion) return;
                    bool stitch = o.Mode == BakeMode.SeamStitch;          // 1.5 Seam stitch only makes no capture
                    bool ok = v != null && v.Allowed && !stitch;
                    bool all = AllBspsOn && !stitch;                     // 1.7.1: each BSP's own capture decides in an all-BSPs run
                    _suppress = true;
                    ReuseCheck.IsEnabled = (ok || all) && !_busy;
                    if (!ok && !all) ReuseCheck.IsChecked = false;
                    _suppress = false;
                    ReuseReason.Text = stitch ? "Not used by Seam stitch only (no capture is made)." : v == null ? "No capture of this map yet (a new one is made)." : ok ? v.Describe().Replace("reusable: ", "Reusable: ") + (extra != null ? "; " + extra : "") : "Not reusable: " + v.Reason;
                    if (all) ReuseReason.Text = "All BSPs: each BSP reuses its own capture when it is still valid, the others make a new one.  (" + CurBsp + ": " + ReuseReason.Text + ")";
                    ReuseReason.Foreground = ok && v.TagsChanged ? Palette.Warn : Palette.Dim;
                }));
            });
        }

        // ================================================================== options

        private bool _dxrAsked;
        private bool _pendingDraft;   // a "draft" preset that arrived before the start-up check finished

        /// <summary>1.7.0 (user, 2026-12-07): Draft Super is HIDDEN unless the PC has a DirectX ray tracing (DXR 1.1) GPU. One check at
        /// start-up, off the UI thread (<see cref="AppHost.DraftShowCheck"/>); the bake still refuses on its own modern_pt check.</summary>
        private void StartDraftShowCheck()
        {
            string exe = null;
            try { if (_host.HasPayload && !string.IsNullOrEmpty(_root)) exe = InstLayout.Full(_host.Resolve(_root).InstDir, InstLayout.ModernPt); } catch (Exception) { exe = null; }
            Task.Run(() => _host.DraftShowCheck(exe)).ContinueWith(t =>
            {
                var r = t.Status == TaskStatus.RanToCompletion ? t.Result : new DxrStatus { Ok = false, Text = "the ray tracing check could not run" };
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (r.Ok)
                    {
                        QDraft.Visibility = Visibility.Visible;
                        Log(Palette.Dim, "Draft Super available: " + r.Text);
                        if (_pendingDraft) QDraft.IsChecked = true;
                    }
                    else
                    {
                        Log(Palette.Dim, "Draft Super hidden: " + r.Text);
                        DraftUnavailable(r.Text);
                    }
                    _pendingDraft = false;
                    UpdateOptionUi();
                }));
            });
        }

        private void DraftUnavailable(string why)
        {
            QDraft.Visibility = Visibility.Collapsed;
            QDraft.ToolTip = new ToolTip { Content = new TextBlock { Text = BakeOptions.DraftTip + "\n\nNot available: " + why, TextWrapping = TextWrapping.Wrap, MaxWidth = 440 } };
            if (QDraft.IsChecked == true) QSuper.IsChecked = true;
        }

        /// <summary>Draft Super was chosen: ask the GPU once per session (modern_pt.exe --check-dxr on a worker thread) when the runtime is already unpacked; the bake asks again after unpacking.</summary>
        private void DraftChosen()
        {
            if (_dxrAsked || !_host.HasPayload || string.IsNullOrEmpty(_root)) return;
            string exe;
            try { exe = InstLayout.Full(_host.Resolve(_root).InstDir, InstLayout.ModernPt); } catch (Exception) { return; }
            if (!File.Exists(exe)) return;
            _dxrAsked = true;
            Task.Run(() => _host.CheckDxr(exe)).ContinueWith(t =>
            {
                var r = t.Status == TaskStatus.RanToCompletion ? t.Result : new DxrStatus { Ok = false, Text = "the ray tracing check could not run" };
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (r.Ok) { Log(Palette.Dim, "Draft Super: " + r.Text); return; }
                    Log(Palette.Bad, "Draft Super is not available: " + r.Text);
                    DraftUnavailable(r.Text);
                    UpdateOptionUi();
                }));
            });
        }

        private void Option_Changed(object sender, RoutedEventArgs e)
        {
            if (!IsInitialized) return;
            if (sender == QDraft && QDraft.IsChecked == true) DraftChosen();
            UpdateOptionUi();
            if (!_suppress && (sender == QLow || sender == QSuper || sender == QDraft || sender == QCustom || sender == MStandard || sender == MProbes || sender == MLightmap || sender == MAoOnly || sender == MSeamStitch)) RefreshReuse();
        }

        private void Number_Changed(object sender, TextChangedEventArgs e)
        {
            if (!IsInitialized) return;
            UpdateOptionUi();
        }

        private void PhotonsBox_LostFocus(object sender, RoutedEventArgs e)
        {
            long p;
            if (long.TryParse((PhotonsBox.Text ?? "").Replace(",", "").Replace("_", "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out p))
                PhotonsBox.Text = p.ToString("N0", CultureInfo.InvariantCulture);
        }

        private void ResetCustom_Click(object sender, RoutedEventArgs e)
        {
            PhotonsBox.Text = BakeOptions.PhotonsDefault.ToString("N0", CultureInfo.InvariantCulture);
            RaysBox.Text = BakeOptions.RaysDefault.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>The options as the UI shows them (parse errors listed; range errors come from BakeOptions.Validate).</summary>
        private BakeOptions ReadOptions(out List<string> errors)
        {
            errors = new List<string>();
            var o = BakeOptions.Defaults();
            o.Root = _root; o.ScenarioRel = CurScenario; o.Bsp = CurBsp; o.BspRel = CurBspRel;
            o.Quality = QLow.IsChecked == true ? Quality.Low : QDraft.IsChecked == true ? Quality.Draft : QCustom.IsChecked == true && QCustom.Visibility == Visibility.Visible ? Quality.Custom : Quality.Super;
            long p; int r; double d;
            if (long.TryParse((PhotonsBox.Text ?? "").Replace(",", "").Replace("_", "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out p)) o.Photons = p;
            else if (o.Quality == Quality.Custom) { errors.Add("photons: not a whole number"); o.Photons = -1; }
            if (int.TryParse((RaysBox.Text ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out r)) o.Rays = r;
            else if (o.Quality == Quality.Custom) { errors.Add("gather rays: not a whole number"); o.Rays = -1; }
            if (o.Quality == Quality.Draft) { o.Photons = BakeOptions.PhotonsDefault; o.Rays = BakeOptions.RaysDefault; }      // the Custom boxes are not Draft's
            o.Mode = MProbes.IsChecked == true ? BakeMode.Probes : MLightmap.IsChecked == true ? BakeMode.Lightmap : MAoOnly.IsChecked == true && !IsMapSource ? BakeMode.AoOnly
                   : MSeamStitch.IsChecked == true && !IsMapSource ? BakeMode.SeamStitch : BakeMode.Standard;
            o.Ao = (AoCheck.IsChecked == true || o.Mode == BakeMode.AoOnly) && o.Mode != BakeMode.Probes && o.Mode != BakeMode.SeamStitch;
            if (double.TryParse((AoStrengthBox.Text ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out d)) o.AoStrength = d;
            else if (o.Ao) { errors.Add("AO strength: not a number"); o.AoStrength = double.NaN; }
            if (double.TryParse((AoExponentBox.Text ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out d)) o.AoExponent = d;
            else if (o.Ao) { errors.Add("AO exponent: not a number"); o.AoExponent = double.NaN; }
            o.ReuseCapture = ReuseCheck.IsChecked == true && ReuseCheck.IsEnabled && o.Mode != BakeMode.SeamStitch;     // 1.5: Seam stitch only makes no capture
            o.StageOnly = StageOnlyCheck.IsChecked == true;
            o.Responsive = ResponsiveCheck.IsChecked == true;        // X2
            o.CapturePath = CapturePathCheck.IsChecked == true;      // r31: "Use the old capture path (slower)" -> no tags-only chain
            o.ExactVertexLighting = ExactVertexCheck.IsChecked == true && o.Quality != Quality.Draft;        // 1.7.4: on by default; Draft Super has no tag writer, so it is dropped there. W2 (0.6.3): "2004 Exact Vertex Lighting?" -> gpu_bake -ExactVertexLighting
            o.StitchSeams = StitchSeamsCheck.IsChecked == true;                // 1.5: "Stitch lightmap seams (Experimental)" -> gpu_bake -StitchSeams
            o.WriteP8 = WriteP8Check.IsChecked == true;                        // 1.7.2: "Also Write P8 Pallets?" -> H2LM_WRITE_P8=1 (BakePlanner.ApplyWriteP8)
            o.SceneryPermutationFix = SceneryPermCheck.IsChecked == true && SceneryPermCheck.IsEnabled;     // engine-gated: a greyed box is never passed on
            o.FillWideHoles = FillWideHolesCheck.IsChecked == true && FillWideHolesCheck.IsEnabled;         // 1.4.0, engine-gated the same way
            o.RebakeHint = RebakeHintCheck.IsChecked == true;        // 0.6.8: GPULM_SKY_HINT=1, reuse bakes only (BakePlanner.ApplyRebakeHint)
            // 0.6.12: the opt-in direct sample multiplier (Custom quality only; BakePlanner.ApplyDirectSamples). Unticked = the box is hidden and never read.
            o.DirectSamplesOptIn = DirectSamplesCheck.IsChecked == true;
            if (o.DirectSamplesOptIn)
            {
                int ds;
                if (int.TryParse((DirectSamplesBox.Text ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out ds)) o.DirectSamples = ds;
                else if (o.Quality == Quality.Custom) { errors.Add("direct light samples: not a whole number"); o.DirectSamples = -1; }
            }
            if (IsMapSource) ApplyMapOptions(o);        // milestone 2: the .map source replaces the scenario fields
            return o;
        }

        private bool _busy;
        private bool _wasAoOnly, _aoBeforeAoOnly;          // 0.6.8 xc8: the AO box before "AO only" fixed it ticked
        private string _sceneryTip;
        private string _wideTip;

        private void UpdateOptionUi()
        {
            if (!IsInitialized || CustomPanel == null) return;
            bool custom = QCustom.IsChecked == true && QCustom.Visibility == Visibility.Visible;
            CustomPanel.Visibility = custom ? Visibility.Visible : Visibility.Collapsed;
            bool probesMode = MProbes.IsChecked == true;
            bool aoOnlyMode = MAoOnly.IsChecked == true && !IsMapSource;
            bool stitchMode = MSeamStitch.IsChecked == true && !IsMapSource;      // 1.5 Seam stitch only: no AO, no capture
            if (StitchSeamsCheck.ToolTip == null)
                StitchSeamsCheck.ToolTip = new ToolTip { Content = new TextBlock { Text = BakeOptions.StitchSeamsTip, TextWrapping = TextWrapping.Wrap, MaxWidth = 440 } };
            if (WriteP8Check.ToolTip == null)
                WriteP8Check.ToolTip = new ToolTip { Content = new TextBlock { Text = BakeOptions.WriteP8Tip, TextWrapping = TextWrapping.Wrap, MaxWidth = 440 } };
            // AO only IS the AO layer: the box is ticked and fixed while the mode is on, and comes back as the user had it when the mode is left
            if (aoOnlyMode && !_wasAoOnly) { _aoBeforeAoOnly = AoCheck.IsChecked == true; _wasAoOnly = true; }
            if (!aoOnlyMode && _wasAoOnly) { _wasAoOnly = false; _suppress = true; AoCheck.IsChecked = _aoBeforeAoOnly; _suppress = false; }
            if (aoOnlyMode && AoCheck.IsChecked != true) { _suppress = true; AoCheck.IsChecked = true; _suppress = false; }
            AoCheck.IsEnabled = !probesMode && !aoOnlyMode && !stitchMode && !_busy && _aoAvailable;
            AoPanel.IsEnabled = (AoCheck.IsChecked == true || aoOnlyMode) && !probesMode && !stitchMode && !_busy && _aoAvailable;
            AoNote.Text = !_aoAvailable ? "Not available in this build (its AO engine is out of date for the lightmap engine)." : probesMode ? "Not available in Lightprobes mode."
                        : stitchMode ? "Not used by Seam stitch only (run AO only separately)."
                        : aoOnlyMode ? "AO only: added once to the lightmap that is installed now (backed up first). An artistic layer, not CPU-faithful." : "An artistic layer, not CPU-faithful.";
            AoNote.ToolTip = !_aoAvailable ? _aoWhy : null;
            // "Scenery Multi Permutation Fix": enabled only when the engine this quality would run declares -SceneryOwnPermutationOnly
            {
                var eq = BakeOptions.Defaults();
                eq.Quality = custom ? Quality.Custom : Quality.Super;
                string sceneryWhy = _host.SceneryPermutationFixWhy(eq);
                SceneryPermCheck.IsEnabled = sceneryWhy == null;
                // a long tooltip would be one unbroken line: wrap it (rebuilt only when the text changes)
                string sceneryTip = sceneryWhy == null ? BakeOptions.SceneryPermutationFixTip : BakeOptions.SceneryPermutationFixTip + " " + BakeOptions.SceneryPermutationFixNeedsEngine;
                if (_sceneryTip != sceneryTip)
                {
                    _sceneryTip = sceneryTip;
                    SceneryPermCheck.ToolTip = new ToolTip { Content = new TextBlock { Text = sceneryTip, TextWrapping = TextWrapping.Wrap, MaxWidth = 440 } };
                }
                if (sceneryWhy != null && SceneryPermCheck.IsChecked == true) SceneryPermCheck.IsChecked = false;      // a greyed box never stays ticked
                // 1.4.0 "Fill wide dark holes": the same gating (the bake program this quality would run must name -FillWideHoles)
                string wideWhy = _host.FillWideHolesWhy(eq);
                FillWideHolesCheck.IsEnabled = wideWhy == null;
                string wideTip = wideWhy == null ? BakeOptions.FillWideHolesTip : BakeOptions.FillWideHolesTip + " " + BakeOptions.FillWideHolesNeedsEngine;
                if (_wideTip != wideTip)
                {
                    _wideTip = wideTip;
                    FillWideHolesCheck.ToolTip = new ToolTip { Content = new TextBlock { Text = wideTip, TextWrapping = TextWrapping.Wrap, MaxWidth = 440 } };
                }
                if (wideWhy != null && FillWideHolesCheck.IsChecked == true) FillWideHolesCheck.IsChecked = false;
            }
            // the AO / custom field checks
            List<string> perr;
            var o = ReadOptions(out perr);
            MarkBox(PhotonsBox, custom && (o.Photons < BakeOptions.PhotonsMin || o.Photons > BakeOptions.PhotonsMax));
            MarkBox(RaysBox, custom && (o.Rays < BakeOptions.RaysMin || o.Rays > BakeOptions.RaysMax));
            // 0.6.12: the "Direct light samples ×" row exists only while the Advanced opt-in is ticked
            {
                bool dsOn = DirectSamplesCheck.IsChecked == true;
                var dsVis = dsOn ? Visibility.Visible : Visibility.Collapsed;
                DirectSamplesLabel.Visibility = dsVis; DirectSamplesBox.Visibility = dsVis; DirectSamplesRange.Visibility = dsVis; DirectSamplesLine.Visibility = dsVis;
                bool dsBad = o.DirectSamples < BakeOptions.DirectSamplesMin || o.DirectSamples > BakeOptions.DirectSamplesMax;
                MarkBox(DirectSamplesBox, custom && dsOn && dsBad);
                if (dsOn)
                    DirectSamplesLine.Text = dsBad ? "Direct light samples must be 1 – 64."
                        : o.DirectSamples == 1 ? "×1: direct light is sampled once, as in every other quality."
                        : string.Format(CultureInfo.InvariantCulture, "×{0}: sun, sky-light and surface-light passes run {0} times; their grain falls to about {1:0.##} of normal and they take {0}× as long.",
                                        o.DirectSamples, 1.0 / Math.Sqrt(o.DirectSamples));
            }
            MarkBox(AoStrengthBox, o.Ao && !(o.AoStrength >= BakeOptions.AoStrengthMin && o.AoStrength <= BakeOptions.AoStrengthMax));
            MarkBox(AoExponentBox, o.Ao && !(o.AoExponent >= BakeOptions.AoExponentMin && o.AoExponent <= BakeOptions.AoExponentMax));
            if (custom)
            {
                if (o.Rays >= BakeOptions.RaysMin && o.Rays <= BakeOptions.RaysMax)
                {
                    long rpc = BakeOptions.RaysPerCall(o.Rays);
                    double x = rpc / (double)BakeOptions.RaysPerCall(BakeOptions.SuperMc);
                    RaysLine.Text = string.Format(CultureInfo.InvariantCulture, "MC {0} → {1:N0} rays per gather call ({2}× Super's 128)", o.Rays, rpc, x >= 1 ? x.ToString("0.##", CultureInfo.InvariantCulture) : x.ToString("0.###", CultureInfo.InvariantCulture));
                }
                else RaysLine.Text = "Gather rays must be 1 – 64.";
                UpdateCost(o);
            }
            // Lightmap Only on a probe BSP
            int pts = _mapInfo != null && _mapInfo.Points.HasValue ? _mapInfo.Points.Value : 0;
            bool ptsKnown = _mapInfo != null && _mapInfo.Ok;
            if (IsMapSource)       // milestone 3: the .map source knows the probe points from the map query
            {
                var sp = _mapQuery != null && _mapQuery.Ok ? _mapQuery.SingleBspProbePoints : null;
                pts = sp ?? 0; ptsKnown = sp.HasValue;
            }
            if (stitchMode) { ModeNotice.Text = "Seam stitch only (experimental): no lighting is baked and no capture is made. The seams of the lightmap that is installed now (ours, the stock tool's or Bungie's) are stitched, then it is installed (backed up first). Not the original tool's output."; ModeNotice.Visibility = Visibility.Visible; }
            else if (aoOnlyMode) { ModeNotice.Text = "AO only: no lighting is baked. The lightmap that is installed now (ours, the stock tool's or Bungie's) gets ambient occlusion added; if AO is already in it the program asks first."; ModeNotice.Visibility = Visibility.Visible; }
            else if (MLightmap.IsChecked == true && pts > 0) { ModeNotice.Text = "Resets this BSP's " + pts + " light probes to zero, as `tool lightmaps` does."; ModeNotice.Visibility = Visibility.Visible; }
            else if (MProbes.IsChecked == true && ptsKnown && pts == 0) { ModeNotice.Text = "This BSP has no light probe points."; ModeNotice.Visibility = Visibility.Visible; }
            else if (MStandard.IsChecked == true && pts > 0 && !_host.ProbesEnabled)
            {
                // review fix (finding 14): never a silent downgrade -- Standard on a probe BSP is refused unless this build's payload
                // passed gate T4 (V5: MANIFEST features.probes)
                ModeNotice.Text = "Light probes are not released in this build (gate T4): on this BSP (" + pts + " probe points) Standard is refused. Use Lightmap Only, which resets its " + pts + " probes to zero, as `tool lightmaps` does.";
                ModeNotice.Visibility = Visibility.Visible;
            }
            else ModeNotice.Visibility = Visibility.Collapsed;
            if (!_busy) BakeBtn.IsEnabled = _host.HasPayload && _attachRunDir == null && _op == null;
            ApplyMapModeUi();
            UpdateTargetUi();
            UpdatePrecisionUi();       // the quality / AO choice can change which engine the bake runs: re-read whether it has Compatibility mode
        }

        /// <summary>1.0.3: the H2EK folder this window bakes in, shown large in its own group, above the Bake button and in the window title. It was
        /// only the dropdown's small text, and a bake in the wrong H2EK was easy to miss until it had finished.</summary>
        private void UpdateTargetUi()
        {
            if (!IsInitialized || TargetLine == null || _host == null) return;
            string root = _root;
            Title = "H2 GPU Lightmapper " + _host.AppVersion + (root == null ? "" : "  —  " + root);
            if (root == null)
            {
                RootBigName.Text = ""; RootBigParent.Text = "";
                TargetLead.Text = "No H2EK folder picked yet."; TargetRoot.Text = ""; TargetTail.Text = ""; TargetLine.ToolTip = null;
                return;
            }
            string trimmed = root.TrimEnd('\\', '/'), name = null, parent = null;
            try { name = Path.GetFileName(trimmed); parent = Path.GetDirectoryName(trimmed); } catch (Exception) { }
            if (string.IsNullOrEmpty(name)) { name = root; parent = null; }          // a drive root
            RootBigName.Text = name;
            RootBigParent.Text = string.IsNullOrEmpty(parent) ? "" : "in " + parent;
            string lead, tail;
            if (IsMapSource)
            {
                lead = "Kit used for this .map bake:  ";
                tail = _mapPicked == null ? "   ·  pick a .map file" : "   ·  " + Path.GetFileName(_mapPicked) + " is not modified; the result is a copy";
            }
            else
            {
                lead = StageOnlyCheck.IsChecked == true ? "Stage only, nothing is written to  " : "This bake writes to  ";
                tail = CurScenario == null ? "   ·  pick a scenario"
                     : _all != null ? "   ·  " + CurScenario + " / " + (CurBsp ?? "?") + "  (BSP " + _all.Index + " of " + _all.Total + ")"
                     : AllBspsOn ? "   ·  " + CurScenario + " / all " + ((BspCombo.ItemsSource as List<BspChoice>) ?? new List<BspChoice>()).Count + " BSPs"
                     : "   ·  " + CurScenario + (CurBsp != null ? " / " + CurBsp : "");
            }
            TargetLead.Text = lead; TargetRoot.Text = root; TargetTail.Text = tail;
            TargetLine.ToolTip = lead.Trim() + " " + root + tail.Replace("   ·  ", "\n");
        }

        private static void MarkBox(TextBox b, bool bad) { b.BorderBrush = bad ? Palette.Bad : Palette.Edge; }

        private void UpdateCost(BakeOptions o)
        {
            if (_root == null || CurScenario == null || CurBsp == null || o.Photons < BakeOptions.PhotonsMin || o.Photons > BakeOptions.PhotonsMax || o.Rays < 1 || o.Rays > 64)
            { CostLine.Text = ""; return; }
            var h = History.Load(ShellPaths.WorkOf(_root));
            string basis;
            var eta = History.CustomEta(h, CurScenario, CurBsp, o.Photons, o.Rays, out basis);
            if (eta == null) { CostLine.Text = "ETA: unknown until this map has a Super bake with a new capture."; CostLine.Foreground = Palette.Dim; return; }
            bool long1 = eta.Value > 3600, long8 = eta.Value >= 8 * 3600;
            string warn = long8 ? ".  That is 8 hours or more: a PC that shuts itself down after 8 hours would stop this bake, and it would have to start again."
                        : long1 ? ".  Over an hour: if your PC shuts itself down after a set time (some do after 8 hours), start long bakes early."
                        : "";
            CostLine.Text = "ETA about " + History.Dur(eta.Value) + " (" + basis + ")" + warn;
            CostLine.Foreground = long8 ? Palette.Bad : long1 ? Palette.Warn : Palette.Dim;
        }

        // ================================================================== bake

        private void BakeBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_op != null || BakeRunning) return;
            List<string> perr;
            var o = ReadOptions(out perr);
            var errs = perr.Concat(o.Validate(_host.CustomAvailable)).Distinct().ToList();
            if (errs.Count > 0)
            {
                if (_g.Snapshot != null) { Log(Palette.Bad, "cannot bake yet: " + string.Join("; ", errs)); return; }   // UI test: never a dialog
                MessageBox.Show(this, string.Join("\n", errs), "Cannot bake yet", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (o.IsMapBake)
            {
                try { _settings.Remember(o.Root); _settings.Save(); }
                catch (Exception ex) { Log(Palette.Warn, "settings.json not saved: " + ex.Message); }
                StartMapBake(o);
                return;
            }
            if (AllBspsOn) { StartAllBsps(o); return; }
            if (!o.StageOnly && _g.Snapshot == null && MessageBox.Show(this, BackupLine(o.ScenarioRel) + "Bake " + o.ScenarioRel + " / " + o.Bsp + "?\n\nIn the H2EK folder:\n" + o.Root + "\n\n" + o.Summary() + "\n\nThe current lightmap is backed up first; Restore previous lightmap puts it back.",
                                                 "H2 GPU Lightmapper", MessageBoxButton.OKCancel, BackupLine(o.ScenarioRel).Length > 0 ? MessageBoxImage.Warning : MessageBoxImage.Question) != MessageBoxResult.OK) return;
            SaveBakeSettings(o);
            StartScenarioBake(o);
        }

        /// <summary>The first lines of the question before a bake when the scenario is a backup copy, else "".</summary>
        private string BackupLine(string scenario)
        {
            string note = ScenarioTree.BackupNote(scenario, _scenarios);
            return note == null ? "" : note + "\n\n";
        }

        private void SaveBakeSettings(BakeOptions o)
        {
            try
            {
                _settings.Remember(o.Root);
                _settings.LastScenario = o.ScenarioRel; _settings.LastBsp = o.Bsp;
                _settings.Save();
            }
            catch (Exception ex) { Log(Palette.Warn, "settings.json not saved: " + ex.Message); }
        }

        /// <summary>One scenario bake of o's BSP (the Bake button, or one step of "Bake all BSPs"); OnBakeDone runs when it ends.</summary>
        private void StartScenarioBake(BakeOptions o)
        {
            var s = new BakeSession(_host, o, new SessionOptions { SkipPreflight = _g.SkipPreflight, SkipGpuCheck = _g.SkipGpuCheck });
            var prog = StartProgress(false, o);           // 0.6.12: the live progress model (before the events are hooked: they feed it)
            s.Info += m => { prog.OnLine(m, DateTime.UtcNow); Enqueue(new LogItem { Text = m, Brush = m.StartsWith("REFUSED", StringComparison.Ordinal) ? Palette.Bad : Palette.Dim }); };
            s.Line += l => { prog.OnLine(l.Text, l.Utc); if (l.Kind != LineKind.Progress) Enqueue(new LogItem { Text = l.IsErr ? "ERR| " + l.Text : l.Text, Brush = Palette.ForLine(l) }); };
            s.StatusChanged += st => Dispatcher.BeginInvoke(new Action(() => OnRunStatus(st)));
            s.Planned += p => Dispatcher.BeginInvoke(new Action(() => OnPlanned(p)));
            var run = _all;
            s.Ask = run != null ? (Func<Prompt, bool>)(p => AskInAllRun(run, p)) : AskOnUi;
            _session = s;
            _bakeStarted = DateTime.UtcNow;
            var hist = History.Load(_work);
            string basis;
            _eta = o.Quality == Quality.Custom ? History.CustomEta(hist, o.ScenarioRel, o.Bsp, o.Photons, o.Rays, out basis) : History.PlainEta(hist, o.ScenarioRel, o.Bsp, o.QualityToken);
            _planSteps = null;
            SetBusy(true);
            SetStatus(Palette.Fg, AllBspsPrefix() + "Preparing: preflight, runtime check, map query…");
            Task.Run(() => s.Execute()).ContinueWith(t => Dispatcher.BeginInvoke(new Action(() => OnBakeDone(s, t.Status == TaskStatus.RanToCompletion ? t.Result : 3, t.Exception))));
        }

        private bool AskOnUi(Prompt p)
        {
            if (_g.Snapshot != null) { Enqueue(new LogItem { Text = "question (UI test: answered no): " + p.Title, Brush = Palette.Warn }); return false; }
            return (bool)Dispatcher.Invoke(new Func<bool>(() =>
            {
                string det = p.Details.Count > 0 ? "\n\n" + string.Join("\n", p.Details.Take(25)) + (p.Details.Count > 25 ? "\n…" : "") : "";
                return MessageBox.Show(this, p.Message + det, p.Title, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
            }));
        }

        private void OnPlanned(BakePlan p)
        {
            _planSteps = p.UiSteps;
            if (_prog != null) { _prog.OnPlan(_planSteps); RefreshProgress(); return; }
            foreach (var c in _chips) if (c.Key == c.Step.ToString() && !_planSteps.Contains(c.Step)) c.State = ChipState.Skipped;
        }

        // ================================================================== 0.6.12 live progress (BakeProgress)

        private BakeProgress _prog;
        private string _progKey, _progRatesKey;
        private DispatcherTimer _progTimer;

        /// <summary>A bake starts: the progress model (this map's last stage times from stage_times.json), the step chips rebuilt from its
        /// stages (a .map bake adds Read map / Copy tags / Write map), and the 1-second timer that moves the bar and the times.</summary>
        private BakeProgress StartProgress(bool map, BakeOptions o)
        {
            string mode = o.Mode.ToString() + (o.Quality == Quality.Custom ? "_" + o.Photons.ToString(CultureInfo.InvariantCulture) + "_" + o.Rays.ToString(CultureInfo.InvariantCulture) : "");
            _progKey = StageTimes.Key(map, map ? Path.GetFileName(o.MapPath ?? "") : o.ScenarioRel, map ? "" : o.Bsp, o.QualityToken, mode, o.Ao);
            Dictionary<string, double> hist = null, rates = null;
            _progRatesKey = o.QualityToken + "|" + mode + "|" + (o.Ao ? "ao" : "noao");   // 0.6.12b: this PC's speed per lattice slot, any map
            try { if (_work != null) { hist = StageTimes.Load(_work, _progKey); rates = StageTimes.LoadRates(_work, _progRatesKey); } } catch (Exception) { }
            var p = new BakeProgress(map, hist, DateTime.UtcNow, rates);
            _prog = p;
            _chips.Clear();
            foreach (var st in p.Stages)
            {
                StepId id;
                _chips.Add(new StepChip { Key = st.Key, Name = st.Name, Step = Enum.TryParse(st.Key, out id) ? id : StepId.Preflight });
            }
            if (_progTimer == null)
            {
                _progTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
                _progTimer.Tick += (a, b) => RefreshProgress();
            }
            _progTimer.Start();
            StageLine.Visibility = Visibility.Visible;
            RefreshProgress();
            return p;
        }

        private void RefreshProgress()
        {
            var p = _prog;
            if (p == null) return;
            var v = p.Snapshot(DateTime.UtcNow);
            Bar.Value = Math.Round(1000 * v.Bar);
            EtaText.Text = v.Elapsed + (v.TotalLeft.HasValue ? "  ·  ~" + BakeProgress.Dur(v.TotalLeft.Value) + " left" : "");
            StageLine.Text = v.Line ?? "";
            foreach (var c in _chips)
            {
                StageState s;
                if (c.Key != null && v.States.TryGetValue(c.Key, out s))
                    c.State = s == StageState.Active ? ChipState.Active : s == StageState.Done ? ChipState.Done : s == StageState.Failed ? ChipState.Failed : s == StageState.Skipped ? ChipState.Skipped : ChipState.Pending;
                string d;
                c.Detail = c.Key != null && v.Detail.TryGetValue(c.Key, out d) ? d : "";
            }
        }

        /// <summary>The bake ended: final view, and this map's stage times saved for the next bake's estimates (the stages that ran to their end).</summary>
        private void EndProgress(bool ok)
        {
            var p = _prog;
            if (p == null) return;
            p.Finish(ok, DateTime.UtcNow);
            RefreshProgress();
            if (_progTimer != null) _progTimer.Stop();
            try
            {
                if (_work != null)
                {
                    var dur = p.Durations();
                    StageTimes.Save(_work, _progKey, dur, DateTime.UtcNow);
                    if (ok && _progRatesKey != null) StageTimes.SaveRates(_work, _progRatesKey, dur, p.MSlots, DateTime.UtcNow);
                }
            }
            catch (Exception) { }
            _prog = null;
            var v = p.Snapshot(DateTime.UtcNow);
            EtaText.Text = v.Elapsed;
            StageLine.Text = ok ? "Finished in " + v.Elapsed + "." : "Stopped after " + v.Elapsed + ".";
        }

        private void OnRunStatus(RunStatus st)
        {
            StepId cur;
            if (_prog != null)
            {
                // 0.6.12: the progress model owns the chips, the bar and the times (RefreshProgress, every second)
                if (st.Step != null && Enum.TryParse(st.Step, out cur)) _prog.OnStep(cur, DateTime.UtcNow);
                if (st.State == RunState.Waiting) SetStatus(Palette.Warn, "Waiting for " + (st.WaitingFor ?? "the GPU lock") + " …");
                else if (!st.IsFinal) SetStatus(Palette.Fg, AllBspsPrefix() + (st.CancelRequested ? (st.CancelDeferred ? "Cancelling after the tag write finishes… " : "Cancelling… ") : "")
                                                  + (st.Pass != null ? st.Pass + ": " : "") + (st.Step ?? "") + (st.Phase != null ? "  [" + st.Phase + "] " + st.PhaseTitle : ""));
                RefreshProgress();
                return;
            }
            if (st.Step != null && Enum.TryParse(st.Step, out cur))
            {
                // the step list follows the StepId order: plan steps before the current one are done (a fast phase may never
                // have been observed as current), later ones pending, steps outside the plan skipped
                foreach (var c in _chips)
                {
                    if (c.Key != null && c.Key != c.Step.ToString()) continue;      // a .map stage chip (Read map / Copy tags / Write map)
                    if (_planSteps != null && !_planSteps.Contains(c.Step) && c.Step != cur) c.State = ChipState.Skipped;
                    else if (c.Step < cur) c.State = ChipState.Done;
                    else if (c.Step == cur) c.State = st.IsFinal && st.State != RunState.Done ? ChipState.Failed : ChipState.Active;
                    else c.State = ChipState.Pending;
                }
                var order = (_planSteps ?? _chips.Select(c => c.Step).ToList());
                double total = order.Sum(StepChip.Weight), before = 0;
                foreach (var s in order) { if (s == cur) break; before += StepChip.Weight(s); }
                Bar.Value = total > 0 ? 1000 * before / total : 0;
            }
            if (st.State == RunState.Waiting) SetStatus(Palette.Warn, "Waiting for " + (st.WaitingFor ?? "the GPU lock") + " …");
            else if (!st.IsFinal) SetStatus(Palette.Fg, AllBspsPrefix() + (st.CancelRequested ? (st.CancelDeferred ? "Cancelling after the tag write finishes… " : "Cancelling… ") : "")
                                              + (st.Pass != null ? st.Pass + ": " : "") + (st.Step ?? "") + (st.Phase != null ? "  [" + st.Phase + "] " + st.PhaseTitle : ""));
            double el = (DateTime.UtcNow - _bakeStarted).TotalSeconds;
            EtaText.Text = History.Dur(el) + (_eta.HasValue ? " / ~" + History.Dur(_eta.Value) : "");
        }

        private void OnBakeDone(BakeSession s, int code, Exception ex)
        {
            SetBusy(false);
            _session = null;
            string word = CliMain.ResultWord(code);
            string msg = word + (s.Reason != null ? ": " + s.Reason : "") + (ex != null ? " (" + ex.GetBaseException().Message + ")" : "");
            SetStatus(code == 0 ? Palette.Good : code == 4 ? Palette.Warn : Palette.Bad, msg);
            if (_prog != null) EndProgress(code == 0);
            else
            {
                foreach (var c in _chips)
                {
                    if (c.State == ChipState.Active) c.State = code == 0 ? ChipState.Done : ChipState.Failed;
                    else if (code == 0 && c.State == ChipState.Pending) c.State = ChipState.Done;
                }
            }
            if (code == 0) Bar.Value = 1000;
            Log(code == 0 ? Palette.Good : Palette.Bad, "RESULT " + msg + (s.Run != null ? "   (run folder " + s.Run.RunDir + ")" : ""));
            if (s.PrecisionSummary != null) Log(Palette.Dim, s.PrecisionSummary);
            if (_g.AutoBake && _g.Snapshot != null)
            {
                FlushLog();
                Dispatcher.BeginInvoke(new Action(() => { SaveSnapshot(_g.Snapshot); Close(); }), DispatcherPriority.ApplicationIdle);
                return;
            }
            if (_all != null)
            {
                bool retry = _all.DeclinedReuse && code == CliMain.ExitRefused && _all.Current != null;
                _all.DeclinedReuse = false;
                if (retry) { _all.Retry = _all.Current; _all.Index--; }       // the same BSP again, with a new capture (AskInAllRun)
                else _all.Results.Add(new AllBspResult { Bsp = s.Options.Bsp, Code = code, Message = msg });
                if (code == CliMain.ExitCancelled || _closeAfterBake) _all.Stop = true;
                if (!_all.Stop && (_all.Pending.Count > 0 || _all.Retry != null))
                {
                    SetBusy(true);                     // the next BSP starts at once: the options stay locked between bakes
                    Dispatcher.BeginInvoke(new Action(RunNextOfAll));
                    return;
                }
                FinishAllBsps();
            }
            if (_closeAfterBake) { Close(); return; }
            RefreshMap();
        }

        // ================================================================== 1.7.1: bake all BSPs of the scenario, one after another

        private sealed class AllBspResult { public string Bsp, Message; public int Code; }
        private sealed class AllBspsRun
        {
            public string Scenario;
            public BakeOptions Template;
            public bool WantReuse;
            public int Total, Index;
            public Queue<BspChoice> Pending;
            public List<AllBspResult> Results = new List<AllBspResult>();
            public bool Stop;
            public BspChoice Current, Retry;
            public volatile bool DeclinedReuse;       // set by AskInAllRun (bake thread): this BSP's reuse was declined, bake it again with a new capture
        }
        private AllBspsRun _all;

        /// <summary>The questions an all-BSPs run answers itself, so a run left alone never stops on one (user, 2026-12-11):
        /// "tags changed since the capture" -> no, and the BSP is baked again at once with a NEW capture (the accurate choice);
        /// "add AO again?" -> no, the BSP is skipped (refused, nothing changed). Every install / restore question still asks.</summary>
        private bool AskInAllRun(AllBspsRun run, Prompt p)
        {
            if (p.Kind == PromptKind.ChangedTags)
            {
                run.DeclinedReuse = true;
                Enqueue(new LogItem { Text = "  all BSPs: tags changed since this BSP's capture -- not reusing it; this BSP is baked again with a new capture", Brush = Palette.Warn });
                return false;
            }
            if (p.Kind == PromptKind.AoAgain)
            {
                Enqueue(new LogItem { Text = "  all BSPs: AO was already added to this BSP's lightmap -- skipped (not added twice)", Brush = Palette.Warn });
                return false;
            }
            return AskOnUi(p);
        }

        private bool AllBspsOn { get { return AllBspsCheck != null && AllBspsCheck.IsChecked == true && AllBspsCheck.Visibility == Visibility.Visible && !IsMapSource; } }

        private string AllBspsPrefix()
        {
            var a = _all;
            return a == null ? "" : "BSP " + a.Index + " of " + a.Total + " (" + (CurBsp ?? "?") + "):  ";
        }

        private void AllBsps_Changed(object sender, RoutedEventArgs e)
        {
            if (_suppress || BakeBtn == null) return;
            BakeBtn.Content = AllBspsOn ? "Bake all BSPs" : "Bake";
            UpdateTargetUi();
            RefreshReuse();
        }

        private void StartAllBsps(BakeOptions o)
        {
            var list = (BspCombo.ItemsSource as List<BspChoice> ?? new List<BspChoice>()).ToList();
            if (list.Count == 0) { MessageBox.Show(this, "This scenario has no BSP that can be baked.", "Bake all BSPs", MessageBoxButton.OK, MessageBoxImage.Information); return; }
            string names = string.Join("\n", list.Select((b, i) => "  " + (i + 1) + ".  " + b.Label));
            string notes = _bspNotes.Count > 0 ? "\n\nNot in the list (cannot be baked):\n" + string.Join("\n", _bspNotes) : "";
            bool reuse = o.ReuseCapture || (ReuseCheck.IsChecked == true && o.Mode != BakeMode.SeamStitch);
            if (!o.StageOnly && _g.Snapshot == null && MessageBox.Show(this, BackupLine(o.ScenarioRel) + "Bake all " + list.Count + " BSPs of " + o.ScenarioRel + ", one after another?\n\n" + names + notes
                    + "\n\nIn the H2EK folder:\n" + o.Root + "\n\n" + o.Summary()
                    + (reuse ? "\n\nReuse existing capture: used for each BSP whose capture is still valid and whose tags have not changed since; the others make a new capture." : "")
                    + (o.Mode == BakeMode.AoOnly ? "\n\nAO only: a BSP whose lightmap already has AO is skipped (AO is never added twice)." : "")
                    + "\n\nEach BSP's current lightmap is backed up first; Restore previous lightmap puts it back (per BSP)."
                    + "\nA BSP that is refused or fails is skipped and the next one still bakes. Cancel stops the whole run.",
                    "H2 GPU Lightmapper", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
            SaveBakeSettings(o);
            _all = new AllBspsRun { Scenario = o.ScenarioRel, Template = o, WantReuse = reuse, Total = list.Count, Pending = new Queue<BspChoice>(list) };
            Log(Palette.Accent, "== Bake all BSPs of " + o.ScenarioRel + ": " + string.Join(", ", list.Select(b => b.Name)));
            SetBusy(true);
            RunNextOfAll();
        }

        /// <summary>The next BSP of the run: shown in the BSP box, its reuse decided on its own capture, then baked with the run's options.</summary>
        private void RunNextOfAll()
        {
            var a = _all;
            if (a == null) return;
            if (a.Stop || (a.Pending.Count == 0 && a.Retry == null)) { SetBusy(false); FinishAllBsps(); if (_closeAfterBake) Close(); else RefreshMap(); return; }
            bool retry = a.Retry != null;
            var b = retry ? a.Retry : a.Pending.Dequeue();
            a.Retry = null;
            a.Current = b;
            a.Index++;
            _suppress = true;
            var items = BspCombo.ItemsSource as List<BspChoice>;
            BspCombo.SelectedItem = items == null ? null : items.FirstOrDefault(x => string.Equals(x.Label, b.Label, StringComparison.OrdinalIgnoreCase));
            _suppress = false;
            UpdateTargetUi();
            List<string> perr;
            var o = ReadOptions(out perr);            // the options are locked for the whole run: the same values as the template
            o.ScenarioRel = a.Scenario; o.Bsp = b.Name; o.BspRel = b.Rel;
            o.ReuseCapture = false;
            Log(Palette.Accent, "== BSP " + a.Index + " of " + a.Total + ": " + b.Label + (retry ? "  (again, with a new capture)" : ""));
            if (!a.WantReuse || retry) { StartScenarioBake(o); return; }
            SetStatus(Palette.Fg, AllBspsPrefix() + "Checking this BSP's capture…");
            string root = o.Root;
            Task.Run(() => { try { return ReuseVerdictFor(root, o.ScenarioRel, o.Bsp, o); } catch (Exception) { return null; } })
                .ContinueWith(t => Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_all != a) return;
                    if (a.Stop) { RunNextOfAll(); return; }
                    var v = t.Result;
                    o.ReuseCapture = v != null && v.Allowed && !v.TagsChanged;      // changed tags: a new capture, never the old geometry (and never a question)
                    Log(Palette.Dim, o.ReuseCapture ? "  reuse: " + v.Describe()
                                     : "  reuse: " + (v == null ? "no capture of this BSP yet, a new one is made"
                                                      : v.Allowed ? v.ChangedTagsTotal + " tag(s) changed since the capture, a new capture is made"
                                                      : "not reusable (" + v.Reason + "), a new capture is made"));
                    StartScenarioBake(o);
                })));
        }

        private void FinishAllBsps()
        {
            var a = _all;
            if (a == null) return;
            _all = null;
            int ok = a.Results.Count(r => r.Code == CliMain.ExitOk), bad = a.Results.Count - ok, left = a.Total - a.Results.Count;
            Log(Palette.Accent, "== Bake all BSPs of " + a.Scenario + " finished: " + ok + " of " + a.Total + " done" + (bad > 0 ? ", " + bad + " not" : "") + (left > 0 ? ", " + left + " not started (cancelled)" : ""));
            foreach (var r in a.Results) Log(r.Code == CliMain.ExitOk ? Palette.Good : Palette.Bad, "   " + r.Bsp + ": " + r.Message);
            SetStatus(bad == 0 && left == 0 ? Palette.Good : ok > 0 ? Palette.Warn : Palette.Bad,
                      "All BSPs: " + ok + " of " + a.Total + " done" + (bad > 0 ? ", " + bad + " refused/failed/cancelled" : "") + (left > 0 ? ", " + left + " not started" : "") + "  (details in the log)");
        }

        private void SetBusy(bool busy)
        {
            _busy = busy;
            UpdateActionButtons();
            UpdateOptionUi();
            if (!busy && _work != null) RefreshTempUi();      // 0.6.8: the bake's janitor changed the temporary folder
        }

        private void CancelBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_all != null)
            {
                _all.Stop = true;           // 1.7.1: Cancel stops the whole all-BSPs run, not just the current BSP
                if (!BakeRunning) { SetStatus(Palette.Warn, "Stopping the all-BSPs run…"); return; }
            }
            if (BakeRunning) { CancelBake(); SetStatus(Palette.Warn, "Cancelling… (a tag write in progress finishes first)"); return; }
            if (_attachRunDir != null)
            {
                try
                {
                    Core.Util.SafeFs.WriteAllTextAtomic(Path.Combine(_attachRunDir, BakeSession.CancelRequestFile), "cancel requested from another window " + DateTime.Now.ToString("s", CultureInfo.InvariantCulture) + "\r\n");
                    SetStatus(Palette.Warn, "Cancel requested; the window that runs the bake stops it.");
                }
                catch (Exception ex) { SetStatus(Palette.Bad, "Could not request the cancel: " + ex.Message); }
            }
        }

        private void OnClosing(object sender, CancelEventArgs e)
        {
            if (_op != null)
            {
                // review fix (finding 7): a restore / undo / repair is writing; closing now would leave a half-written set
                _closeAfterOp = true;
                e.Cancel = true;
                SetStatus(Palette.Warn, "\"" + _op + "\" is writing the lightmap tags -- the window closes as soon as it has finished.");
                return;
            }
            if (!BakeRunning)
            {
                if (_all != null) { _all.Stop = true; _all = null; }        // between two BSPs of an all-BSPs run: nothing else starts
                DetachView(); return;
            }
            if (MessageBox.Show(this, "A bake is running" + (_all != null ? " (BSP " + _all.Index + " of " + _all.Total + " of an all-BSPs run)" : "") + ". Cancel it and close the window when it has stopped?\n(A tag write in progress always finishes first.)", "H2 GPU Lightmapper",
                                MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
            {
                _closeAfterBake = true;
                CancelBake();
            }
            e.Cancel = true;
        }

        // ================================================================== restore / undo / repair / folders

        private bool MapPicked(out string root, out string scen, out string bsp)
        {
            root = _root; scen = CurScenario; bsp = CurBsp;
            if (root != null && scen != null && bsp != null) return true;
            MessageBox.Show(this, "Pick the H2EK, the scenario and the BSP first.", "H2 GPU Lightmapper", MessageBoxButton.OK, MessageBoxImage.Information);
            return false;
        }

        private void RestoreBtn_Click(object sender, RoutedEventArgs e)
        {
            string root, scen, bsp;
            if (!MapPicked(out root, out scen, out bsp)) return;
            string work = ShellPaths.WorkOf(root);
            var set = TagSet.For(root, scen, bsp);
            // review fix (finding 2): refused while a bake runs (another window, the launcher, research) -- checked again under the lock
            string why = TagWriteGate.Blocked(work, "restore previous lightmap");
            if (why != null) { MessageBox.Show(this, why, "Restore previous lightmap", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
            var cands = TagRestore.Candidates(work, set);
            if (cands.Count == 0) { MessageBox.Show(this, "There is no backup of " + set.Prefix + " yet (backups are made before every bake that installs).", "Restore", MessageBoxButton.OK, MessageBoxImage.Information); return; }
            // review fix (finding 5): pick the backup; the default is the newest one that differs from the live set
            var live = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var picker = new RestorePicker(this, "Restore previous lightmap — " + scen + " / " + bsp, cands, c => TagRestore.IsNoOp(set, c, live), TagRestore.Newest(work, set));
            if (picker.ShowDialog() != true || picker.Chosen == null) return;
            RunTagRestore(work, set, picker.Chosen, "restore previous lightmap");
        }

        private void UndoInstallBtn_Click(object sender, RoutedEventArgs e)
        {
            string root, scen, bsp;
            if (!MapPicked(out root, out scen, out bsp)) return;
            if (_rt == null) { MessageBox.Show(this, "The runtime is not ready yet.", "Undo last install"); return; }
            string work = ShellPaths.WorkOf(root);
            var last = CliMain.LastInstall(work, scen, bsp);
            if (last == null) { MessageBox.Show(this, "This app has not installed a lightmap for " + scen + " / " + bsp + " (or its install backup is gone).", "Undo last install"); return; }
            var set = TagSet.For(root, scen, bsp);
            if (MessageBox.Show(this, "Put back the files the install of run " + last.RunTag + " replaced?\n\nfrom " + last.InstallBackupDir, "Undo last install", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
            var req = new TagRestoreRequest
            {
                PyExe = _rt.PyExe, LmwInstallPy = _rt.LmwInstallPy, Root = root, Work = work, BackupDir = last.InstallBackupDir, TargetDir = set.TagDir,
                Marker = last.Marker != null && File.Exists(last.Marker) ? last.Marker : null, Env = _env,
            };
            RunOp("undo last install", work, scen, lease => TagInstaller.Restore(req), r => r.Outcome + ": " + r.Message, r => r.Outcome == InstallOutcome.Installed, "Undo last install");
        }

        private void RepairBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_root == null || !_host.HasPayload) return;
            string root = _root;
            RunOp("repair runtime", ShellPaths.WorkOf(root), null, lease => _host.Installer.RepairEverything(root),
                  r => r.Ok ? "The runtime is intact (or was repaired)." : "Still damaged: " + r, r =>
                  {
                      if (r.Ok) _runtimeReady = true;
                      return r.Ok;
                  }, "Repair runtime");
        }

        /// <summary>
        /// SF1: "Scan and Build Scenery Fix Dependencies" -- a FULL scan of the selected H2EK's tags (every render_model), --apply:
        /// models the database does not know are added (timestamped backup of the old file, append-only). Off the UI thread, hidden
        /// child process, progress text in the status line; the result is shown (and logged): models scanned, added, conflicts, file.
        /// Runs under the same gate as the other maintenance actions, so it never overlaps a bake (the bake pins the database's md5).
        /// </summary>
        private void ScanSceneryBtn_Click(object sender, RoutedEventArgs e)
        {
            const string title = "Scan and Build Scenery Fix Dependencies";
            if (_root == null || !_host.HasPayload) return;
            if (_rt == null || _env == null || !_runtimeReady)
            {
                MessageBox.Show(this, "The runtime is not ready yet (see the status line). Try again in a moment, or use Advanced > Repair runtime.", title, MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            var rt = _rt; var env = _env; string root = _root;
            if (rt.ScanSceneryPy == null || !File.Exists(rt.ScanSceneryPy))
            {
                MessageBox.Show(this, "This build's runtime has no scenery scanner (scan_scenery_bounds.py). Use Advanced > Repair runtime, or a newer build.", title, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            string json = Path.Combine(ShellPaths.StandaloneOf(rt.Work), "scenery_fix_last_scan.json");
            Log(Palette.Dim, title + ": scanning every render_model under " + Path.Combine(root, "tags") + " ...");
            RunOp(title, ShellPaths.WorkOf(root), null, lease =>
            {
                var r = SceneryFixDeps.Run(rt.PyExe, rt.ScanSceneryPy, root, null, rt.Work, env, SceneryFixDeps.FullScanTimeoutMs, json,
                                           l => Dispatcher.BeginInvoke(new Action(() => SetStatus(Palette.Fg, title + ": " + l))));
                return r;
            }, r => r.Ran ? string.Format(CultureInfo.InvariantCulture, "{0} model(s) scanned, {1} added{2}, {3} updated, {4} conflict(s){5} -- {6}", r.Models, r.Added.Count, SceneryFixDeps.AddedSample(r), r.Updated.Count, r.Conflicts.Count,
                                                                  r.SkyExcluded.Count > 0 ? ", " + r.SkyExcluded.Count + " sky model(s) skipped" : "", r.Db)
                          : "did not complete: " + r.Error,
               r => r.Ran, title,
               (r, good) =>
               {
                   foreach (var m in r.Added.Take(200)) Log(Palette.Good, m + " added to the Scenery Fix Dependencies database");
                   if (r.Added.Count > 200) Log(Palette.Good, "... and " + (r.Added.Count - 200) + " more model(s) added (the result window lists them all)");
                   if (r.SkyExcluded.Count > 0) Log(Palette.Dim, r.SkyExcluded.Count + " sky model(s) skipped: a sky never needs the scenery fix");
                   foreach (var m in r.Updated.Take(200)) Log(Palette.Good, m + " updated in the Scenery Fix Dependencies database (its tag changed)");
                   foreach (var c in r.Conflicts.Take(200)) Log(Palette.Warn, SceneryFixDeps.ConflictLine(c));
                   new ScanResultWindow(this, title, SceneryFixDeps.Summarize(r), r.Db).ShowDialog();
               });
        }

        private void LogsBtn_Click(object sender, RoutedEventArgs e)
        {
            string dir = CurRun != null ? CurRun.RunDir : _attachRunDir;
            if (dir == null && _work != null && CurScenario != null && CurBsp != null)
            {
                string runs = RunFolder.RunsDir(_work);
                // 0.6.3 names runs <ts>_<label (<= 20 chars)>, 0.6.2 and older <ts>_<leaf>_<bsp>: both are this map's runs
                if (Directory.Exists(runs)) dir = Directory.GetDirectories(runs).Where(d => RunFolder.NameMatches(Path.GetFileName(d), CurScenario, CurBsp)).OrderByDescending(d => Path.GetFileName(d), StringComparer.Ordinal).FirstOrDefault();
            }
            if (dir == null && _work != null) dir = RunFolder.RunsDir(_work);
            OpenFolder(dir);
        }

        private void OpenWorkBtn_Click(object sender, RoutedEventArgs e) { OpenFolder(_work); }

        private void OpenFolder(string dir)
        {
            if (dir == null || !Directory.Exists(dir)) { MessageBox.Show(this, "The folder does not exist yet: " + (dir ?? "(none)"), "H2 GPU Lightmapper"); return; }
            try { Process.Start(new ProcessStartInfo("explorer.exe", "\"" + dir + "\"") { UseShellExecute = true }); }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "H2 GPU Lightmapper"); }
        }

        // ================================================================== re-attach (a bake running in another window)

        private void AttachView(CurrentRun cur)
        {
            _attachRunDir = cur.RunDir;
            _attachTail = new LogTail(Path.Combine(cur.RunDir, "bake.log"));
            Log(Palette.Warn, "another window is baking on this H2EK (run " + cur.RunTag + "): showing it read-only");
            // review fix (finding 2): no Bake, Restore, Undo or Repair while the other window's bake may be writing these tags
            UpdateActionButtons();
            _attachTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _attachTimer.Tick += (s, e) => PollAttach();
            _attachTimer.Start();
            PollAttach();
        }

        private void PollAttach()
        {
            if (_attachRunDir == null) return;
            try
            {
                foreach (var l in _attachTail.ReadNewLines()) Enqueue(new LogItem { Text = l, Brush = l.StartsWith("=== ", StringComparison.Ordinal) ? Palette.Dim : l.StartsWith("ERR| ", StringComparison.Ordinal) ? Palette.ErrLine : Palette.Plain });
                var st = RunStatus.Load(_attachRunDir);
                if (st != null)
                {
                    OnRunStatus(st);
                    if (st.IsFinal)
                    {
                        SetStatus(st.State == RunState.Done ? Palette.Good : Palette.Warn, "The other window's bake ended: " + st.State + (st.Reason != null ? ": " + st.Reason : ""));
                        DetachView();
                        UpdateOptionUi();
                        RefreshMap();
                    }
                }
            }
            catch (Exception) { }
        }

        private void DetachView()
        {
            if (_attachTimer != null) { _attachTimer.Stop(); _attachTimer = null; }
            _attachRunDir = null;
            _attachTail = null;
            UpdateActionButtons();
        }

        // ================================================================== log + status

        private void Enqueue(LogItem it) { _logQ.Enqueue(it); }
        private void Log(Brush b, string text) { _logQ.Enqueue(new LogItem { Text = text, Brush = b }); }

        private void FlushLog()
        {
            if (_logQ.IsEmpty) return;
            var sv = FindScroll(LogList);
            bool atEnd = sv == null || sv.VerticalOffset >= sv.ScrollableHeight - 1;
            int n = 0;
            LogItem it;
            while (n < 3000 && _logQ.TryDequeue(out it)) { _log.Add(it); n++; }
            while (_log.Count > 5000) _log.RemoveAt(0);
            if (atEnd && _log.Count > 0) LogList.ScrollIntoView(_log[_log.Count - 1]);
        }

        private static ScrollViewer FindScroll(DependencyObject d)
        {
            if (d is ScrollViewer sv) return sv;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            {
                var r = FindScroll(VisualTreeHelper.GetChild(d, i));
                if (r != null) return r;
            }
            return null;
        }

        private void SetStatus(Brush b, string text)
        {
            StatusLine.Text = text;
            StatusLine.Foreground = b;
        }
    }
}

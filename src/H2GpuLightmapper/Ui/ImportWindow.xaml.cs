// "Import geometry": tool / tool_fast structure-new with the output in this window (Core\Import runs it and reads the pipes on
// background threads; this window takes the new lines in batches on a timer, so a flood of output never blocks tool or the UI).
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using H2GpuLightmapper.Core.Import;

namespace H2GpuLightmapper.Ui
{
    /// <summary>What the import panel needs from the main window.</summary>
    public interface IImportHost
    {
        /// <summary>The H2EK picked in the main window, or null.</summary>
        string ImportRoot { get; }
        /// <summary>Why an import cannot start now, or null.</summary>
        string ImportBlocked();
        void ImportStarted();
        /// <param name="result">null when the import was refused or could not start</param>
        void ImportEnded(ImportTarget target, ImportResult result, string message, bool bakeAfter);
    }

    public sealed class ImportLine
    {
        public string Text { get; set; }
        public Brush Brush { get; set; }
        public Severity Severity { get; set; }
    }

    /// <summary>A capped list: lines are added one by one, the oldest are cut in one step.</summary>
    public sealed class ImportLines : ObservableCollection<ImportLine>
    {
        public const int Cap = 20000, Slack = 2000;

        public void Append(IEnumerable<ImportLine> lines)
        {
            foreach (var l in lines) Add(l);
            if (Count <= Cap + Slack) return;
            var keep = this.Skip(Count - Cap).ToList();
            Items.Clear();
            foreach (var l in keep) Items.Add(l);
            OnPropertyChanged(new PropertyChangedEventArgs("Count"));
            OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
            OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        }
    }

    public partial class ImportWindow : Window
    {
        private readonly IImportHost _host;
        private readonly ImportLines _lines = new ImportLines();
        private readonly DispatcherTimer _flush;
        private ToolOutput _output = new ToolOutput();
        private long _cursor;
        private CancellationTokenSource _cancel;
        private Stopwatch _clock;
        private string _warningsFile, _saveName = "import";
        private bool _filling;

        public ImportWindow(IImportHost host)
        {
            _host = host;
            InitializeComponent();
            DarkTitleBar.Attach(this);
            LogList.ItemsSource = _lines;
            LogList.CommandBindings.Add(new CommandBinding(ApplicationCommands.Copy, (s, e) => CopyLines()));
            _flush = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(75) };
            _flush.Tick += (s, e) => Flush();
            Closing += OnClosing;
            Closed += (s, e) => _flush.Stop();
            UpdateCommand();
        }

        public bool Running { get { return _cancel != null; } }

        private string ToolName { get { return ToolFastExe.IsChecked == true ? "tool_fast.exe" : "tool.exe"; } }
        private string PickedBsp { get { return BspCombo.Visibility == Visibility.Visible ? BspCombo.SelectedItem as string : null; } }

        // ================================================================== picking

        private string DataDir()
        {
            string root = _host.ImportRoot;
            if (root == null) return null;
            string d = Path.Combine(root, "data");
            return Directory.Exists(d) ? d : root;
        }

        private void PickAss_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Title = "Pick the level's .ASS file", Filter = "Level geometry (*.ass)|*.ass|All files (*.*)|*.*", CheckFileExists = true, InitialDirectory = DataDir() };
            if (dlg.ShowDialog(this) == true) PathBox.Text = dlg.FileName;
        }

        private void PickFolder_Click(object sender, RoutedEventArgs e)
        {
            // .NET Framework's WPF has no folder dialog: the file dialog with a placeholder name returns the folder it is in
            const string placeholder = "this folder";
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Open the level's data folder, then press Open", Filter = "Folders|*.this-matches-nothing", FileName = placeholder,
                CheckFileExists = false, CheckPathExists = true, ValidateNames = false, InitialDirectory = DataDir(),
            };
            if (dlg.ShowDialog(this) == true) PathBox.Text = Path.GetDirectoryName(dlg.FileName);
        }

        private void Path_Changed(object sender, TextChangedEventArgs e)
        {
            string p = PathBox.Text.Trim().Trim('"');
            List<string> names;
            try { names = StructureImport.ListAss(p).Select(Path.GetFileNameWithoutExtension).ToList(); }
            catch (Exception) { names = new List<string>(); }
            _filling = true;
            BspCombo.ItemsSource = names;
            BspCombo.SelectedIndex = names.Count > 0 ? 0 : -1;
            _filling = false;
            BspCombo.Visibility = BspLabel.Visibility = names.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            UpdateCommand();
        }

        private void Bsp_Changed(object sender, SelectionChangedEventArgs e) { if (!_filling) UpdateCommand(); }
        private void Tool_Changed(object sender, RoutedEventArgs e) { if (CommandText != null) UpdateCommand(); }

        /// <summary>The line under the pickers: what Import would run, or why it cannot.</summary>
        public void UpdateCommand()
        {
            string root = _host.ImportRoot;
            if (root == null) { CommandText.Text = "Pick the H2EK folder in the main window first."; return; }
            if (PathBox.Text.Trim().Length == 0) { CommandText.Text = "H2EK: " + root; return; }
            try
            {
                var t = StructureImport.Resolve(root, PathBox.Text, PickedBsp, ToolName);
                CommandText.Text = t.CommandText + "\nin " + t.Root + " — writes tags\\" + t.ScenarioDir + "\\" + t.Bsp + ".scenario_structure_bsp and the scenario";
            }
            catch (Exception ex) { CommandText.Text = ex.Message; }
        }

        // ================================================================== run

        private void Import_Click(object sender, RoutedEventArgs e)
        {
            if (Running) return;
            string blocked = _host.ImportBlocked();
            ImportTarget t = null;
            if (blocked == null)
            {
                try { t = StructureImport.Resolve(_host.ImportRoot, PathBox.Text, PickedBsp, ToolName); }
                catch (Exception ex) { blocked = ex.Message; }
            }
            if (blocked != null) { SetStatus(Palette.Bad, blocked); return; }
            if (File.Exists(t.BspTag) && MessageBox.Show(this, "Import " + Path.GetFileName(t.AssFile) + " again?\n\ntool overwrites\n" + t.BspTag
                    + "\nand updates the scenario. A lightmap already baked for this BSP will need a new bake."
                    + (BackupCheck.IsChecked == true ? "\n\nBoth are backed up first." : "\n\nNo backup will be made."), "Import geometry",
                    MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
            Start(t);
        }

        private void Start(ImportTarget t)
        {
            Begin(new ToolOutput());
            _saveName = t.Bsp + "_import";
            var output = _output;
            var cancel = _cancel = new CancellationTokenSource();
            bool bake = BakeAfterCheck.IsChecked == true, backup = BackupCheck.IsChecked == true;
            ImportBtn.IsEnabled = PickAssBtn.IsEnabled = PickFolderBtn.IsEnabled = PathBox.IsEnabled = BspCombo.IsEnabled = ToolExe.IsEnabled = ToolFastExe.IsEnabled = BackupCheck.IsEnabled = false;
            CancelBtn.IsEnabled = true;
            output.Note("> " + t.CommandText);
            _host.ImportStarted();
            _clock = Stopwatch.StartNew();
            SetStatus(Palette.Fg, "Importing…");
            _flush.Start();
            Task.Run(() => StructureImport.Run(t, output, cancel.Token, backup))
                .ContinueWith(task => Dispatcher.BeginInvoke(new Action(() => Ended(t, task, bake))));
        }

        private void Ended(ImportTarget t, Task<ImportResult> task, bool bake)
        {
            _flush.Stop();
            _clock.Stop();
            _cancel = null;
            ImportBtn.IsEnabled = PickAssBtn.IsEnabled = PickFolderBtn.IsEnabled = PathBox.IsEnabled = BspCombo.IsEnabled = ToolExe.IsEnabled = ToolFastExe.IsEnabled = BackupCheck.IsEnabled = true;
            CancelBtn.IsEnabled = false;
            ImportResult r = task.Status == TaskStatus.RanToCompletion ? task.Result : null;
            string message = r != null ? r.Describe() : "not imported: " + task.Exception.GetBaseException().Message;
            bool ok = r != null && r.Succeeded;
            var brush = ok ? (r.Errors > 0 ? Palette.Warn : Palette.Good) : r != null && r.Cancelled ? Palette.Warn : Palette.Bad;
            _output.Note(message, ok ? Severity.Info : Severity.Warning);
            SetStatus(brush, "Geometry " + message + (r != null && r.Backup != null ? "\nBacked up " + string.Join(", ", r.Backup.Files.Select(f => f.Key)) + " to " + r.Backup.Dir : ""));
            ProgressLine.Text = "";
            _warningsFile = r == null ? null : r.WarningsFile;
            WarningsBtn.IsEnabled = _warningsFile != null;
            Flush(int.MaxValue);
            UpdateCommand();
            _host.ImportEnded(t, r, message, bake && ok);
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            if (_cancel == null) return;
            SetStatus(Palette.Warn, "Cancelling…");
            _cancel.Cancel();
        }

        private void OnClosing(object sender, CancelEventArgs e)
        {
            if (!Running) return;
            e.Cancel = true;
            if (MessageBox.Show(this, "An import is running. Cancel it?", "Import geometry", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes) Cancel_Click(this, null);
        }

        private void SetStatus(Brush b, string text)
        {
            StatusLine.Text = text;
            StatusLine.Foreground = b;
        }

        // ================================================================== output

        /// <summary>Empties the list and shows <paramref name="output"/> from its start.</summary>
        public void Begin(ToolOutput output)
        {
            _output = output;
            _cursor = 0;
            _lines.Clear();
            _warningsFile = null;
            WarningsBtn.IsEnabled = false;
            ProgressLine.Text = "";
            Counters();
        }

        /// <summary>Takes up to <paramref name="max"/> new lines into the list; the view follows the end unless the user scrolled away.</summary>
        public void Flush(int max = 3000)
        {
            var sv = FindScroll(LogList);
            bool atEnd = LogList.SelectedIndex < 0 && (sv == null || sv.VerticalOffset >= sv.ScrollableHeight - 1);
            var fresh = _output.ReadNew(ref _cursor, max);
            if (fresh.Count > 0)
            {
                _lines.Append(fresh.Select(l => new ImportLine
                {
                    Text = l.Text, Severity = l.Severity,
                    Brush = l.Severity == Severity.Error ? Palette.Bad : l.Severity == Severity.Warning ? Palette.Warn : Palette.Plain,
                }));
                if (atEnd && LogList.Items.Count > 0) LogList.ScrollIntoView(LogList.Items[LogList.Items.Count - 1]);
            }
            Counters();
            if (Running)
            {
                ProgressLine.Text = _output.Progress;
                SetStatus(Palette.Fg, "Importing…  " + _clock.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + " s");
            }
        }

        private void Counters()
        {
            int e = _output.Errors, w = _output.Warnings;
            ErrorCount.Text = e + (e == 1 ? " error" : " errors");
            ErrorCount.Foreground = e > 0 ? Palette.Bad : Palette.Dim;
            WarningCount.Text = w + (w == 1 ? " warning" : " warnings");
            WarningCount.Foreground = w > 0 ? Palette.Warn : Palette.Dim;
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

        private void ErrorsOnly_Changed(object sender, RoutedEventArgs e)
        {
            LogList.Items.Filter = ErrorsOnlyCheck.IsChecked == true ? (Predicate<object>)(o => ((ImportLine)o).Severity == Severity.Error) : null;
        }

        /// <summary>Selects the next (+1) or previous (-1) error line shown, wrapping round.</summary>
        public void GoToError(int step)
        {
            int n = LogList.Items.Count;
            if (n == 0) return;
            int at = LogList.SelectedIndex;
            if (at < 0) at = step > 0 ? -1 : n;
            for (int k = 1; k <= n; k++)
            {
                int i = ((at + step * k) % n + n) % n;
                if (((ImportLine)LogList.Items[i]).Severity != Severity.Error) continue;
                LogList.SelectedItems.Clear();
                LogList.SelectedIndex = i;
                LogList.ScrollIntoView(LogList.Items[i]);
                return;
            }
        }

        private void NextError_Click(object sender, RoutedEventArgs e) { GoToError(+1); }
        private void PrevError_Click(object sender, RoutedEventArgs e) { GoToError(-1); }

        private void CopyLines()
        {
            var chosen = LogList.SelectedItems.Count > 0
                ? LogList.SelectedItems.Cast<ImportLine>().OrderBy(l => LogList.Items.IndexOf(l))
                : LogList.Items.Cast<ImportLine>();
            var sb = new StringBuilder();
            foreach (var l in chosen) sb.AppendLine(l.Text);
            if (sb.Length == 0) return;
            try { Clipboard.SetText(sb.ToString()); }
            catch (Exception ex) { SetStatus(Palette.Bad, "Not copied: " + ex.Message); }
        }

        private void Copy_Click(object sender, RoutedEventArgs e) { CopyLines(); }

        private void Save_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.SaveFileDialog { Title = "Save the import log", Filter = "Log (*.log)|*.log|All files (*.*)|*.*", FileName = _saveName + ".log" };
            if (dlg.ShowDialog(this) != true) return;
            try { File.WriteAllText(dlg.FileName, _output.Text()); }
            catch (Exception ex) { SetStatus(Palette.Bad, "Not saved: " + ex.Message); }
        }

        private void Warnings_Click(object sender, RoutedEventArgs e)
        {
            if (_warningsFile == null || !File.Exists(_warningsFile)) return;
            try { Process.Start(new ProcessStartInfo(_warningsFile) { UseShellExecute = true }); }
            catch (Exception)
            {
                // no program is associated with .wrl: show the file instead
                try { Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + _warningsFile + "\"") { UseShellExecute = true }); }
                catch (Exception ex) { SetStatus(Palette.Bad, ex.Message); }
            }
        }
    }
}

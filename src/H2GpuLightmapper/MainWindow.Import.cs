// "Import geometry…": opens the import panel (Ui\ImportWindow) on the H2EK picked here, keeps bakes and restores off while tool
// writes the tags, and (ticked in the panel) starts the normal bake of the imported BSP afterwards.
using System;
using System.IO;
using System.Linq;
using System.Windows;
using H2GpuLightmapper.Core.Import;
using H2GpuLightmapper.Core.Safety;
using H2GpuLightmapper.Pipeline;
using H2GpuLightmapper.Ui;

namespace H2GpuLightmapper
{
    public partial class MainWindow : IImportHost
    {
        private ImportWindow _import;

        private void ImportBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_import == null)
            {
                _import = new ImportWindow(this) { Owner = this };
                _import.Closed += (s, a) => _import = null;
                _import.Show();
            }
            else { _import.UpdateCommand(); _import.Activate(); }
        }

        string IImportHost.ImportRoot { get { return _root; } }

        string IImportHost.ImportBlocked()
        {
            if (_root == null) return "Pick the H2EK folder in the main window first.";
            if (_op != null) return "\"" + _op + "\" is still running.";
            if (BakeRunning || _busy || _attachRunDir != null) return "A bake is running: import after it has ended.";
            return TagWriteGate.Blocked(_work, "the geometry import");
        }

        void IImportHost.ImportStarted()
        {
            SetOp("Geometry import");
        }

        void IImportHost.ImportEnded(ImportTarget target, ImportResult result, string message, bool bakeAfter)
        {
            SetOp(null);
            bool ok = result != null && result.Succeeded;
            string text = "Geometry import of " + target.ScenarioRel + " / " + target.Bsp + ": " + message;
            Log(ok ? Palette.Good : Palette.Bad, text);
            if (result != null && result.Backup != null)
                Log(Palette.Plain, "Before the import, " + string.Join(", ", result.Backup.Files.Select(f => f.Key)) + " was backed up to " + result.Backup.Dir);
            SetStatus(ok ? Palette.Good : Palette.Bad, text);
            if (_closeAfterOp) { Close(); return; }
            if (!ok) return;
            if (bakeAfter) BakeImported(target);
            else RefreshMap();
        }

        /// <summary>Selects the imported scenario and BSP and presses Bake (which asks first, as always).</summary>
        private void BakeImported(ImportTarget target)
        {
            if (_root == null || !SamePath(_root, target.Root)) { Log(Palette.Warn, "not baked: another H2EK is picked now"); return; }
            SrcScenario.IsChecked = true;
            AllBspsCheck.IsChecked = false;
            var found = Pipeline.MapQuery.Scenarios(_root);
            string scen = found.FirstOrDefault(s => string.Equals(s, target.ScenarioRel, StringComparison.OrdinalIgnoreCase));
            if (scen == null) { Log(Palette.Warn, "not baked: the scenario " + target.ScenarioRel + " was not found"); return; }
            PickScenario(scen, found);
            var list = BspCombo.ItemsSource as System.Collections.Generic.List<Pipeline.BspChoice>;
            var hit = list == null ? null : list.FirstOrDefault(b => string.Equals(b.Name, target.Bsp, StringComparison.OrdinalIgnoreCase));
            if (hit == null)
            {
                // a BSP the list does not have yet (a first import)
                list = Pipeline.MapQuery.Bsps(_root, scen).Select(Pipeline.BspChoice.Plain).ToList();
                _suppress = true; BspCombo.ItemsSource = list; _suppress = false;
                hit = list.FirstOrDefault(b => string.Equals(b.Name, target.Bsp, StringComparison.OrdinalIgnoreCase));
                if (hit == null) { Log(Palette.Warn, "not baked: the BSP " + target.Bsp + " was not found beside the scenario"); return; }
            }
            BspCombo.SelectedItem = hit;
            ReuseCheck.IsChecked = false;          // new geometry: the old capture is of the old one
            RefreshMap();
            BakeBtn_Click(BakeBtn, new RoutedEventArgs());
        }
    }
}

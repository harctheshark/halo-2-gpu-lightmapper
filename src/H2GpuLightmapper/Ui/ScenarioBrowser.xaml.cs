// "Browse..." beside the scenario box: walk the H2EK like in Explorer, with only the folders that hold scenarios. A second way to
// pick; the box itself works as before. The full path of the pick is written out and backups are marked, because a scenario typed
// by its name alone can be the copy in a backup folder.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace H2GpuLightmapper.Ui
{
    /// <summary>The scenarios of an H2EK as folders. Paths are relative to the H2EK ("" = the H2EK itself, "tags\scenarios\solo").</summary>
    public sealed class ScenarioTree
    {
        public const string Tags = "tags";
        private readonly List<string> _all;       // relative to the H2EK, without extension

        /// <param name="scenarios">Tags-relative, without extension (MapQuery.Scenarios).</param>
        public ScenarioTree(IEnumerable<string> scenarios) { _all = scenarios.Select(s => Tags + "\\" + s).ToList(); }

        public int Count { get { return _all.Count; } }

        /// <summary>"backup" anywhere in the path, or Sapien's own dated copy (name ends in $).</summary>
        public static bool IsBackup(string path) { return path.IndexOf("backup", StringComparison.OrdinalIgnoreCase) >= 0 || path.EndsWith("$", StringComparison.Ordinal); }

        public static string Parent(string path) { int i = path.LastIndexOf('\\'); return i < 0 ? "" : path.Substring(0, i); }
        public static string Leaf(string path) { return path.Substring(path.LastIndexOf('\\') + 1); }
        private static bool Under(string path, string dir) { return dir.Length == 0 || (path.Length > dir.Length && path[dir.Length] == '\\' && path.StartsWith(dir, StringComparison.OrdinalIgnoreCase)); }

        /// <summary>The scenarios below a folder, at any depth.</summary>
        public List<string> Below(string dir) { return _all.Where(s => Under(s, dir)).ToList(); }

        /// <summary>The folders directly in a folder that have scenarios somewhere in them, with how many.</summary>
        public static List<KeyValuePair<string, int>> Folders(IEnumerable<string> below, string dir)
        {
            int at = dir.Length == 0 ? 0 : dir.Length + 1;
            return below.Where(s => s.IndexOf('\\', at) >= 0).GroupBy(s => s.Substring(0, s.IndexOf('\\', at)), StringComparer.OrdinalIgnoreCase)
                        .Select(g => new KeyValuePair<string, int>(g.Key, g.Count())).ToList();
        }

        /// <summary>The folder / scenario in its real spelling, or null when there is none.</summary>
        public string FindFolder(string dir)
        {
            if (dir.Length == 0) return "";
            var s = _all.FirstOrDefault(x => Under(x, dir));
            return s == null ? null : s.Substring(0, dir.Length);
        }
        public string FindScenario(string path) { return _all.FirstOrDefault(x => x.Equals(path, StringComparison.OrdinalIgnoreCase)); }

        /// <summary>What was typed or pasted, relative to the H2EK: a whole path, one that starts at the H2EK, or one that starts in tags. null = outside this H2EK.</summary>
        public string Resolve(string root, string text)
        {
            string s = (text ?? "").Trim().Trim('"').Trim().Replace('/', '\\');
            root = root.TrimEnd('\\');
            if (s.Length > 1 && (s[1] == ':' || s.StartsWith("\\\\", StringComparison.Ordinal)))
            {
                try { s = Path.GetFullPath(s); } catch (Exception e) when (e is ArgumentException || e is NotSupportedException || e is IOException) { return null; }
                s = s.TrimEnd('\\');
                if (s.Equals(root, StringComparison.OrdinalIgnoreCase)) return "";
                if (!s.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase)) return null;
                return Clean(s.Substring(root.Length + 1));
            }
            s = Clean(s);
            if (s.Length == 0 || FindFolder(s) != null || FindScenario(s) != null) return s;
            string t = Tags + "\\" + s;
            return FindFolder(t) != null || FindScenario(t) != null ? t : s;
        }

        private static string Clean(string s)
        {
            s = s.Trim('\\');
            return s.EndsWith(".scenario", StringComparison.OrdinalIgnoreCase) ? s.Substring(0, s.Length - 9) : s;
        }

        /// <summary>Every word somewhere in the path below the folder, in any order; names that start with the first word come first.</summary>
        public static List<string> Search(IEnumerable<string> below, string dir, string query)
        {
            var words = query.Trim().Trim('"').Replace('/', '\\').Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            int at = dir.Length;
            return below.Where(s => words.All(w => s.IndexOf(w, at, StringComparison.OrdinalIgnoreCase) >= 0))
                        .OrderBy(s => Leaf(s).StartsWith(words.FirstOrDefault() ?? "", StringComparison.OrdinalIgnoreCase) ? 0 : 1).ToList();
        }

        /// <summary>null, or why this scenario (tags-relative) may not be the one that is meant.</summary>
        public static string BackupNote(string scenario, IEnumerable<string> all)
        {
            if (scenario == null || !IsBackup(scenario)) return null;
            var main = all.Where(s => !IsBackup(s) && Leaf(s).Equals(Leaf(scenario), StringComparison.OrdinalIgnoreCase)).ToList();
            return "This looks like a backup copy." + (main.Count == 1 ? " The map itself: " + main[0] : "");
        }
    }

    public partial class ScenarioBrowser : Window
    {
        public sealed class Row
        {
            public string Path, Name0;
            public bool IsFolder;
            public DateTime Date;
            public string Name { get { return Name0; } }
            public string Where { get; set; }
            public string Badge { get; set; }
            public string Tip { get { return Path; } }
            public string DateText { get { return Date.Year < 1980 ? "" : Date.ToString("g", CultureInfo.CurrentCulture); } }
            public Visibility FolderIcon { get { return IsFolder ? Visibility.Visible : Visibility.Hidden; } }
            public Visibility MapIcon { get { return IsFolder ? Visibility.Hidden : Visibility.Visible; } }
        }

        private readonly string _root;
        private readonly Stack<string> _back = new Stack<string>(), _forward = new Stack<string>();
        private ScenarioTree _tree;
        private string _dir = "";
        private string _sort = "Name";
        private bool _desc, _quiet;

        /// <summary>The picked scenario, tags-relative without extension.</summary>
        public string Picked { get; private set; }
        /// <summary>The scenarios found when the window opened (null until then): newer than the caller's list.</summary>
        public List<string> Found { get; private set; }

        /// <param name="known">The list the main window has; shown at once.</param>
        /// <param name="scan">Lists the H2EK again, off the UI thread, so a map saved a minute ago is there too.</param>
        public ScenarioBrowser(string root, IEnumerable<string> known, Func<List<string>> scan)
        {
            _root = root;
            _tree = new ScenarioTree(known);
            _quiet = true;
            InitializeComponent();
            _quiet = false;
            DarkTitleBar.Attach(this);
            Loaded += (s, e) => { Rescan(scan); List.Focus(); };
            PreviewKeyDown += OnKey;
            PreviewMouseDown += (s, e) =>
            {
                if (e.ChangedButton == MouseButton.XButton1) { GoBack(); e.Handled = true; }
                else if (e.ChangedButton == MouseButton.XButton2) { GoForward(); e.Handled = true; }
            };
            Show("");
        }

        private void Rescan(Func<List<string>> scan)
        {
            Task.Run(scan).ContinueWith(t =>
            {
                if (t.Status != TaskStatus.RanToCompletion) return;
                Found = t.Result;
                _tree = new ScenarioTree(t.Result);
                if (_tree.FindFolder(_dir) == null) _dir = "";
                Fill();
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        // ================================================================== moving around

        private void Go(string dir)
        {
            if (!dir.Equals(_dir, StringComparison.OrdinalIgnoreCase)) { _back.Push(_dir); _forward.Clear(); }
            Show(dir);
        }

        private void Show(string dir)
        {
            string from = _dir;
            _dir = dir;
            _quiet = true; SearchBox.Text = ""; _quiet = false;
            Fill();
            // going up: the folder that was just left is selected, like in Explorer
            var left = List.Items.Cast<Row>().FirstOrDefault(r => r.IsFolder && (from + "\\").StartsWith(r.Path + "\\", StringComparison.OrdinalIgnoreCase));
            Select(left);
        }

        private void GoBack() { if (_back.Count > 0) { _forward.Push(_dir); Show(_back.Pop()); } }
        private void GoForward() { if (_forward.Count > 0) { _back.Push(_dir); Show(_forward.Pop()); } }
        private void GoUp() { if (_dir.Length > 0) Go(ScenarioTree.Parent(_dir)); }
        private void Back_Click(object sender, RoutedEventArgs e) { GoBack(); }
        private void Forward_Click(object sender, RoutedEventArgs e) { GoForward(); }
        private void Up_Click(object sender, RoutedEventArgs e) { GoUp(); }

        private void Select(Row r)
        {
            List.SelectedItem = r;
            if (r == null) return;
            List.ScrollIntoView(r);
            List.UpdateLayout();
            var c = List.ItemContainerGenerator.ContainerFromItem(r) as ListViewItem;
            if (c != null && !SearchBox.IsKeyboardFocused) c.Focus();
        }

        private void Fill()
        {
            var keep = List.SelectedItem as Row;
            string query = SearchBox.Text.Trim();
            bool search = query.Length > 0;
            var below = _tree.Below(_dir);
            bool hide = HideBackups.IsChecked == true;
            int hidden = 0;
            if (hide) { int n = below.Count; below = below.Where(s => !ScenarioTree.IsBackup(s)).ToList(); hidden = n - below.Count; }

            var rows = new List<Row>();
            if (!search)
                foreach (var f in ScenarioTree.Folders(below, _dir))
                    rows.Add(new Row { Path = f.Key, Name0 = ScenarioTree.Leaf(f.Key), IsFolder = true, Where = f.Value == 1 ? "Folder, 1 scenario" : "Folder, " + f.Value + " scenarios" });
            foreach (string s in search ? ScenarioTree.Search(below, _dir, query) : below.Where(s => ScenarioTree.Parent(s).Equals(_dir, StringComparison.OrdinalIgnoreCase)))
                rows.Add(new Row { Path = s, Name0 = ScenarioTree.Leaf(s) + ".scenario", Where = search ? ScenarioTree.Parent(s) : "Scenario" });
            foreach (var r in rows)
            {
                r.Badge = ScenarioTree.IsBackup(r.Path) ? "backup" : null;
                try { r.Date = File.GetLastWriteTime(System.IO.Path.Combine(_root, r.IsFolder ? r.Path : r.Path + ".scenario")); } catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is ArgumentException) { }
            }
            // a search keeps its best-match order until a column is clicked
            if (!search || _sort != "Name" || _desc)
            {
                var o = rows.OrderBy(r => r.IsFolder ? 0 : 1);
                rows = (_sort == "Date" ? (_desc ? o.ThenByDescending(r => r.Date) : o.ThenBy(r => r.Date))
                      : _sort == "Where" ? (_desc ? o.ThenByDescending(r => r.Where, StringComparer.CurrentCultureIgnoreCase) : o.ThenBy(r => r.Where, StringComparer.CurrentCultureIgnoreCase))
                      : _desc ? o.ThenByDescending(r => r.Name, StringComparer.CurrentCultureIgnoreCase) : o.ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)).ToList();
            }
            WhereCol.Header = Mark("Where", search ? "Folder" : "Type");
            NameCol.Header = Mark("Name", "Name");
            DateCol.Header = Mark("Date", "Date modified");
            WhereCol.Width = search ? 300 : 160;

            List.ItemsSource = rows;
            List.SelectedItem = (keep == null ? null : rows.FirstOrDefault(r => r.Path.Equals(keep.Path, StringComparison.OrdinalIgnoreCase))) ?? (search ? rows.FirstOrDefault() : null);
            string where = _dir.Length == 0 ? "this H2EK" : ScenarioTree.Leaf(_dir);
            CountText.Text = (search ? rows.Count + " found in " + where : below.Count + " scenario" + (below.Count == 1 ? "" : "s") + " in " + where) + (hidden > 0 ? ", " + hidden + " backup" + (hidden == 1 ? "" : "s") + " hidden" : "");
            SearchHint.Text = "Search " + where;
            SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            BackBtn.IsEnabled = _back.Count > 0; ForwardBtn.IsEnabled = _forward.Count > 0; UpBtn.IsEnabled = _dir.Length > 0;
            FillCrumbs();
            ShowPick();
        }

        private string Mark(string key, string text) { return _sort == key ? text + (_desc ? "  \u25BE" : "  \u25B4") : text; }

        private void FillCrumbs()
        {
            Crumbs.Children.Clear();
            string at = "";
            AddCrumb(ScenarioTree.Leaf(_root.TrimEnd('\\')), "");
            foreach (string p in _dir.Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries))
            {
                at = at.Length == 0 ? p : at + "\\" + p;
                Crumbs.Children.Add(new TextBlock { Text = "\uE76C", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 8, Foreground = Palette.Dim, VerticalAlignment = VerticalAlignment.Center });
                AddCrumb(p, at);
            }
        }

        private void AddCrumb(string text, string dir)
        {
            var b = new Button { Content = new TextBlock { Text = text }, Style = (Style)FindResource("Crumb") };       // a TextBlock: "_" in a name is no access key
            b.Click += (s, e) => { Go(dir); };
            Crumbs.Children.Add(b);
        }

        // ================================================================== the address

        private void EditAddress()
        {
            Crumbs.Visibility = Visibility.Collapsed;
            AddressBox.Visibility = Visibility.Visible;
            _quiet = true; AddressBox.Text = _dir.Length == 0 ? _root : System.IO.Path.Combine(_root, _dir); _quiet = false;
            AddressBox.Focus();
            AddressBox.SelectAll();
        }

        private void EndAddress()
        {
            Suggest.IsOpen = false;
            AddressBox.Visibility = Visibility.Collapsed;
            Crumbs.Visibility = Visibility.Visible;
        }

        private void Address_Click(object sender, MouseButtonEventArgs e) { if (AddressBox.Visibility != Visibility.Visible) { EditAddress(); e.Handled = true; } }
        private void Address_LostFocus(object sender, KeyboardFocusChangedEventArgs e) { if (AddressBox.Visibility == Visibility.Visible) EndAddress(); }

        /// <summary>The folders and scenarios that go on from what is typed, spelled the way it was typed (whole path or from tags).</summary>
        private void Address_Changed(object sender, TextChangedEventArgs e)
        {
            if (_quiet) return;
            string t = AddressBox.Text.Trim().Trim('"').Replace('/', '\\');
            int cut = t.LastIndexOf('\\') + 1;
            string head = t.Substring(0, cut), tail = t.Substring(cut);
            var l = new List<string>();
            string dir = cut == 0 ? ScenarioTree.Tags : _tree.Resolve(_root, head);
            if (dir != null && t.Length > 0)
            {
                var below = _tree.Below(dir);
                foreach (string p in ScenarioTree.Folders(below, dir).Select(f => f.Key).Concat(below.Where(s => ScenarioTree.Parent(s).Equals(dir, StringComparison.OrdinalIgnoreCase)).Select(s => s + ".scenario")))
                    if (ScenarioTree.Leaf(p).StartsWith(tail, StringComparison.OrdinalIgnoreCase)) l.Add(head + ScenarioTree.Leaf(p));
            }
            SuggestList.ItemsSource = l.Take(100).ToList();
            Suggest.IsOpen = l.Count > 0 && !(l.Count == 1 && l[0].Equals(t, StringComparison.OrdinalIgnoreCase));
        }

        private void Complete(string s) { AddressBox.Text = s; AddressBox.CaretIndex = s.Length; }

        private void Suggest_Click(object sender, MouseButtonEventArgs e)
        {
            var it = ItemsControl.ContainerFromElement(SuggestList, e.OriginalSource as DependencyObject) as ListBoxItem;
            if (it != null) TakeAddress((string)it.Content);
        }

        private void Address_KeyDown(object sender, KeyEventArgs e)
        {
            if ((e.Key == Key.Down || e.Key == Key.Up) && Suggest.IsOpen)
            {
                int n = SuggestList.Items.Count, i = SuggestList.SelectedIndex;
                SuggestList.SelectedIndex = e.Key == Key.Down ? Math.Min(n - 1, i + 1) : Math.Max(0, i - 1);
                SuggestList.ScrollIntoView(SuggestList.SelectedItem);
                e.Handled = true;
            }
            else if (e.Key == Key.Tab && Suggest.IsOpen)
            {
                string s = (string)(SuggestList.SelectedItem ?? SuggestList.Items[0]);
                Complete(s.EndsWith(".scenario", StringComparison.OrdinalIgnoreCase) ? s : s + "\\");
                e.Handled = true;
            }
            else if (e.Key == Key.Enter) { TakeAddress(Suggest.IsOpen && SuggestList.SelectedItem != null ? (string)SuggestList.SelectedItem : AddressBox.Text); e.Handled = true; }
            else if (e.Key == Key.Escape) { EndAddress(); List.Focus(); e.Handled = true; }
        }

        /// <summary>A folder is opened; a scenario is shown in its folder and selected, so its place can be seen before it is opened.</summary>
        private void TakeAddress(string text)
        {
            string p = _tree.Resolve(_root, text);
            string scen = p == null ? null : _tree.FindScenario(p), dir = p == null ? null : _tree.FindFolder(p);
            // typed on purpose: backups are shown when it is one
            if (((scen ?? dir) ?? "").Length > 0 && ScenarioTree.IsBackup(scen ?? dir)) HideBackups.IsChecked = false;
            bool file = text.Trim().Trim('"').EndsWith(".scenario", StringComparison.OrdinalIgnoreCase);
            if (scen != null && (file || dir == null))
            {
                EndAddress();
                Go(ScenarioTree.Parent(scen));
                Select(List.Items.Cast<Row>().FirstOrDefault(r => !r.IsFolder && r.Path == scen));
            }
            else if (dir != null) { EndAddress(); Go(dir); List.Focus(); }
            else NoteText.Text = p == null ? "That is outside this H2EK (" + _root + "). Another H2EK is chosen at the top of the main window." : "There is no folder with scenarios, and no scenario, called " + p + " in this H2EK.";
        }

        // ================================================================== the list

        private void Search_Changed(object sender, TextChangedEventArgs e) { if (!_quiet) Fill(); }
        private void Hide_Changed(object sender, RoutedEventArgs e) { if (!_quiet) Fill(); }
        private void List_SelectionChanged(object sender, SelectionChangedEventArgs e) { ShowPick(); }

        private void ShowPick()
        {
            var r = List.SelectedItem as Row;
            OpenBtn.IsEnabled = r != null;
            PickedText.Text = r == null || r.IsFolder ? "" : r.Path + ".scenario";
            PickedText.Foreground = r != null && !r.IsFolder && ScenarioTree.IsBackup(r.Path) ? Palette.Warn : Palette.Fg;
            NoteText.Text = r == null || r.IsFolder ? "" : ScenarioTree.BackupNote(TagsRel(r.Path), _tree.Below("").Select(TagsRel)) ?? "";
        }

        private static string TagsRel(string path) { return path.Substring(ScenarioTree.Tags.Length + 1); }

        private void Header_Click(object sender, RoutedEventArgs e)
        {
            var h = e.OriginalSource as GridViewColumnHeader;
            if (h == null || h.Column == null) return;
            string key = h.Column == NameCol ? "Name" : h.Column == DateCol ? "Date" : "Where";
            // dates start with the newest
            if (_sort == key) _desc = !_desc; else { _sort = key; _desc = key == "Date"; }
            Fill();
        }

        private void Accept()
        {
            var r = List.SelectedItem as Row;
            if (r == null) return;
            if (r.IsFolder) { Go(r.Path); List.Focus(); return; }
            Picked = TagsRel(r.Path);
            DialogResult = true;
        }

        private void Open_Click(object sender, RoutedEventArgs e) { Accept(); }
        private void List_DoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Left && ItemsControl.ContainerFromElement(List, e.OriginalSource as DependencyObject) is ListViewItem) Accept();
        }

        private void OnKey(object sender, KeyEventArgs e)
        {
            bool alt = (Keyboard.Modifiers & ModifierKeys.Alt) != 0, ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
            var k = e.Key == Key.System ? e.SystemKey : e.Key;
            bool typing = AddressBox.IsKeyboardFocused || SearchBox.IsKeyboardFocused;
            if (alt && k == Key.Left) GoBack();
            else if (alt && k == Key.Right) GoForward();
            else if (alt && k == Key.Up) GoUp();
            else if (k == Key.Back && !typing) GoUp();
            else if ((ctrl && k == Key.L) || (alt && k == Key.D) || k == Key.F4 && !alt) EditAddress();
            else if ((ctrl && (k == Key.F || k == Key.E)) || k == Key.F3) { SearchBox.Focus(); SearchBox.SelectAll(); }
            else if (k == Key.Escape && SearchBox.IsKeyboardFocused && SearchBox.Text.Length > 0) SearchBox.Text = "";
            else if (k == Key.Down && SearchBox.IsKeyboardFocused && List.Items.Count > 0) { var r = (Row)(List.SelectedItem ?? List.Items[0]); List.Focus(); Select(r); }
            else if (k == Key.Enter && !AddressBox.IsKeyboardFocused && !(Keyboard.FocusedElement is Button)) Accept();
            else return;
            e.Handled = true;
        }
    }
}

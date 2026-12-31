// The one window: the map on the left, the card and what stays on the right. (mac: MainWindow.swift)
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace G80Trim
{
    public static class Look
    {
        public static readonly Color Accent = Color.FromRgb(0, 95, 184);
        public static readonly Brush Ink = B(0x1b, 0x1b, 0x1b), Soft = B(0x5c, 0x5c, 0x5c), Ground = B(0xf6, 0xf6, 0xf6), Rule = B(0xd0, 0xd0, 0xd0), Bad = B(0xb3, 0x26, 0x1e), Blue = B(0, 95, 184);
        static Brush B(byte r, byte g, byte b) { SolidColorBrush x = new SolidColorBrush(Color.FromRgb(r, g, b)); x.Freeze(); return x; }
        public static TextBlock Text(string s, double size, Brush b, bool bold)
        {
            TextBlock t = new TextBlock(); t.Text = s; t.FontSize = size; t.Foreground = b; t.TextWrapping = TextWrapping.Wrap; if (bold) t.FontWeight = FontWeights.SemiBold;
            return t;
        }
        public static Button Button(string s, RoutedEventHandler f) { Button b = new Button(); b.Content = s; b.Padding = new Thickness(12, 4, 12, 4); b.MinHeight = 28; b.Click += f; return b; }
        public static T Gap<T>(T e, double top) where T : FrameworkElement { e.Margin = new Thickness(e.Margin.Left, top, e.Margin.Right, e.Margin.Bottom); return e; }
    }

    /// <summary>A question with big plain buttons that say what they do. Returns the number of the button, -1 when closed.</summary>
    public sealed class Ask : Window
    {
        int answer = -1;
        public static int Show(Window owner, string title, string text, string[] buttons, FrameworkElement extra)
        {
            Ask a = new Ask(); a.Owner = owner; a.Title = "G80 Map Trimmer"; a.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            a.SizeToContent = SizeToContent.WidthAndHeight; a.ResizeMode = ResizeMode.NoResize; a.ShowInTaskbar = false; a.Background = Brushes.White; a.FontFamily = new FontFamily("Segoe UI"); a.UseLayoutRounding = true;
            StackPanel s = new StackPanel(); s.Margin = new Thickness(22); s.Width = 460;
            s.Children.Add(Look.Text(title, 17, Look.Ink, true)); s.Children.Add(Look.Gap(Look.Text(text, 13, Look.Ink, false), 10));
            if (extra != null) s.Children.Add(Look.Gap(extra, 12));
            WrapPanel row = new WrapPanel(); row.HorizontalAlignment = HorizontalAlignment.Right;
            for (int i = 0; i < buttons.Length; i++)
            {
                int k = i; Button b = Look.Button(buttons[i], delegate { a.answer = k; a.Close(); });
                b.Margin = new Thickness(8, 0, 0, 0); if (i == 0) b.IsDefault = true; if (buttons[i] == "Cancel" || buttons.Length == 1) b.IsCancel = true;
                row.Children.Add(b);
            }
            s.Children.Add(Look.Gap(row, 20)); a.Content = s;
            a.ShowDialog();
            return a.answer;
        }
    }

    public sealed class MainWindow : Window
    {
        public readonly Model Model; public readonly MapView Map = new MapView();
        readonly ComboBox cardPop = new ComboBox(), fromPop = new ComboBox();
        readonly TextBlock cardInfo = Look.Text("", 12, Look.Soft, false), areaInfo = Look.Text("", 13, Look.Ink, false), marginInfo = Look.Text("", 12, Look.Soft, false);
        readonly TextBlock totalInfo = Look.Text("", 20, Look.Ink, true), status = Look.Text("", 12, Look.Soft, false), footer = Look.Text("", 11, Look.Soft, false);
        readonly Button backupBtn, restoreBtn, writeBtn, cancelBtn, clearBtn; readonly Slider margin = new Slider(); readonly ProgressBar bar = new ProgressBar();
        readonly Dictionary<string, CheckBox> boxes = new Dictionary<string, CheckBox>(); readonly Dictionary<string, TextBlock> sizes = new Dictionary<string, TextBlock>();
        FrameworkElement otherRow; bool showing; readonly DispatcherTimer timer = new DispatcherTimer();
        const string More = "\u0001";

        public MainWindow(Model m)
        {
            Model = m; Title = "G80 Map Trimmer"; Width = 1160; Height = Math.Min(820, SystemParameters.WorkArea.Height - 20); MinWidth = 900; MinHeight = 560;
            WindowStartupLocation = WindowStartupLocation.CenterScreen; FontFamily = new FontFamily("Segoe UI"); Background = Look.Ground; UseLayoutRounding = true;
            System.IO.Stream ico = System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("G80MapTrimmer.ico");
            if (ico != null) Icon = BitmapFrame.Create(ico, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            backupBtn = Look.Button("Back Up\u2026", delegate { BackUp(); }); restoreBtn = Look.Button("Restore\u2026", delegate { RestoreIt(); }); clearBtn = Look.Button("Clear", delegate { Model.ClearArea(); });
            writeBtn = Look.Button("Write Card\u2026", delegate { WriteIt(); }); cancelBtn = Look.Button("Cancel", delegate { Model.Cancel(); Show_(); });
            Build();
            m.Post = delegate (Action a) { Dispatcher.BeginInvoke(a); };
            m.Changed = Show_;
            Show_();
            timer.Interval = TimeSpan.FromSeconds(2); timer.Tick += delegate { Model.Refresh(); }; timer.Start();
            Loaded += delegate { Model.Refresh(); };
        }

        FrameworkElement Option(string id, string title, string note)
        {
            CheckBox c = new CheckBox(); c.Content = title; c.FontSize = 13; c.VerticalContentAlignment = VerticalAlignment.Center;
            c.Click += delegate { Toggled(id, c.IsChecked == true); };
            TextBlock z = Look.Text("", 12, Look.Soft, false); DockPanel top = new DockPanel(); DockPanel.SetDock(z, Dock.Right); top.Children.Add(z); top.Children.Add(c);
            TextBlock n = Look.Text(note, 11, Look.Soft, false); n.Margin = new Thickness(20, 0, 0, 0);
            StackPanel s = new StackPanel(); s.Children.Add(top); s.Children.Add(n); s.Margin = new Thickness(0, 9, 0, 0);
            boxes[id] = c; sizes[id] = z; System.Windows.Automation.AutomationProperties.SetHelpText(c, note);
            return s;
        }

        void Build()
        {
            Grid root = new Grid(); root.ColumnDefinitions.Add(new ColumnDefinition());
            ColumnDefinition right = new ColumnDefinition(); right.Width = new GridLength(360); root.ColumnDefinitions.Add(right);
            Map.Model = Model; root.Children.Add(Map);
            // the zoom buttons on a plate of their own, nothing of the map shows through
            StackPanel z = new StackPanel(); z.Orientation = Orientation.Horizontal;
            Button minus = Look.Button("\u2212", delegate { Map.Zoom(1 / 1.5); }), plus = Look.Button("+", delegate { Map.Zoom(1.5); }), fit = Look.Button("Fit", delegate { Map.FitChoice(); });
            minus.ToolTip = "Zoom out"; plus.ToolTip = "Zoom in"; fit.ToolTip = "Show the whole choice";
            foreach (Button b in new Button[] { minus, plus, fit }) { b.Margin = new Thickness(2, 0, 2, 0); b.MinWidth = 34; b.Focusable = false; z.Children.Add(b); }
            Border plate = new Border(); plate.Child = z; plate.Background = Look.Ground; plate.BorderBrush = Look.Rule; plate.BorderThickness = new Thickness(1); plate.CornerRadius = new CornerRadius(6); plate.Padding = new Thickness(4, 5, 4, 5);
            plate.HorizontalAlignment = HorizontalAlignment.Right; plate.VerticalAlignment = VerticalAlignment.Bottom; plate.Margin = new Thickness(12); root.Children.Add(plate);

            StackPanel side = new StackPanel(); side.Margin = new Thickness(18, 14, 18, 14);
            UIElementCollection s = side.Children; Catalog c = Catalog.Shared;
            s.Add(Look.Text("Card", 13, Look.Ink, true)); s.Add(Look.Gap(cardPop, 6)); s.Add(Look.Gap(cardInfo, 6));
            StackPanel two = new StackPanel(); two.Orientation = Orientation.Horizontal; restoreBtn.Margin = new Thickness(8, 0, 0, 0); two.Children.Add(backupBtn); two.Children.Add(restoreBtn); s.Add(Look.Gap(two, 8));
            s.Add(Look.Gap(Look.Text("Take the map from", 13, Look.Ink, true), 18)); s.Add(Look.Gap(fromPop, 6));
            s.Add(Look.Gap(Look.Text("Area that stays", 13, Look.Ink, true), 18));
            DockPanel ar = new DockPanel(); ar.MinHeight = 28; DockPanel.SetDock(clearBtn, Dock.Right); areaInfo.VerticalAlignment = VerticalAlignment.Center; ar.Children.Add(clearBtn); ar.Children.Add(areaInfo); s.Add(Look.Gap(ar, 4));
            s.Add(Look.Gap(Look.Text("Click a state, or drag a box on the map.", 11, Look.Soft, false), 4));
            margin.Maximum = 200; margin.SmallChange = 5; margin.LargeChange = 25; margin.TickFrequency = 5; margin.IsSnapToTickEnabled = true; margin.IsMoveToPointEnabled = true;
            margin.ValueChanged += delegate { if (!showing) Model.Change(delegate (Wish w) { w.Region.MarginKm = (int)Math.Round(margin.Value / 5) * 5; }); };
            s.Add(Look.Gap(margin, 8)); s.Add(Look.Gap(marginInfo, 4));
            s.Add(Look.Gap(Look.Text("What stays", 13, Look.Ink, true), 18));
            foreach (Part p in c.SearchOptions) s.Add(Option(p.Id, p.Title, p.Note));
            foreach (Part p in c.Options) s.Add(Option(p.Id, p.Title, p.Note));
            otherRow = Option("other", "Apps and other files", "Copied along if the card does not have them."); s.Add(otherRow);
            foreach (ComboBox p in new ComboBox[] { cardPop, fromPop }) { p.MinHeight = 28; p.VerticalContentAlignment = VerticalAlignment.Center; }
            cardPop.SelectionChanged += delegate { if (!showing) PickCard(); }; fromPop.SelectionChanged += delegate { if (!showing) PickFrom(); };

            ScrollViewer scroll = new ScrollViewer(); scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto; scroll.Content = side; scroll.Focusable = false;
            StackPanel low = new StackPanel(); low.Margin = new Thickness(18, 10, 18, 12);
            bar.Height = 6; bar.Maximum = 1; writeBtn.MinHeight = 36; writeBtn.FontSize = 14; writeBtn.FontWeight = FontWeights.SemiBold; writeBtn.Background = Look.Blue; writeBtn.Foreground = Brushes.White; writeBtn.IsDefault = true; cancelBtn.MinHeight = 36;
            foreach (FrameworkElement e in new FrameworkElement[] { totalInfo, status, bar, writeBtn, cancelBtn, footer }) low.Children.Add(Look.Gap(e, 6));
            Border lowEdge = new Border(); lowEdge.Child = low; lowEdge.BorderBrush = Look.Rule; lowEdge.BorderThickness = new Thickness(0, 1, 0, 0);
            DockPanel panel = new DockPanel(); DockPanel.SetDock(lowEdge, Dock.Bottom); panel.Children.Add(lowEdge); panel.Children.Add(scroll);
            Border rightEdge = new Border(); rightEdge.Child = panel; rightEdge.Background = Look.Ground; rightEdge.BorderBrush = Look.Rule; rightEdge.BorderThickness = new Thickness(1, 0, 0, 0);
            Grid.SetColumn(rightEdge, 1); root.Children.Add(rightEdge);
            Content = root;
        }

        public void SetFooter(string s) { footer.Text = s ?? ""; footer.Visibility = s == null ? Visibility.Collapsed : Visibility.Visible; }

        // ---- showing

        List<Place> Cards { get { List<Place> o = new List<Place>(Model.DrivesNow); if (Model.Target != null && Model.Target.Kind == PlaceKind.Folder) o.Add(Model.Target); return o; } }

        static void Fill(ComboBox p, List<Place> items, Place now, string none, string more)
        {
            if (p.IsDropDownOpen) return;
            p.Items.Clear();
            if (items.Count == 0) { ComboBoxItem e = new ComboBoxItem(); e.Content = none; e.IsEnabled = false; p.Items.Add(e); p.SelectedIndex = 0; }
            foreach (Place i in items) { ComboBoxItem e = new ComboBoxItem(); e.Content = i.Line; e.Tag = i; p.Items.Add(e); if (i.Is(now)) p.SelectedItem = e; }
            p.Items.Add(new Separator());
            ComboBoxItem m = new ComboBoxItem(); m.Content = more; m.Tag = More; p.Items.Add(m);
        }

        static string Km(int k) { return k + " km (" + (int)Math.Round(k / 1.609344, MidpointRounding.AwayFromZero) + " miles)"; }

        string AreaText()
        {
            Region r = Model.Wish.Region;
            if (r.IsEmpty) return "The whole map";
            List<string> n = new List<string>(); foreach (string c in r.States) if (n.Count < 3 && Geo.Shared.ByCode.ContainsKey(c)) n.Add(Geo.Shared.ByCode[c].Name);
            string s = string.Join(", ", n);
            if (r.States.Count > 3) s += " and " + (r.States.Count - 3) + " more";
            if (r.Boxes.Count > 0) s += (s.Length == 0 ? "" : " + ") + (r.Boxes.Count == 1 ? "1 box" : r.Boxes.Count + " boxes");
            return s;
        }

        static Visibility Vis(bool b) { return b ? Visibility.Visible : Visibility.Collapsed; }

        public void Show_()
        {
            showing = true;
            bool busy = Model.Busy; Place src = Model.Source, t = Model.Target; Card c = t == null ? null : t.Card;
            Fill(cardPop, Cards, t, "No card in this computer", "Write to a folder\u2026"); Fill(fromPop, Model.Sources, src, "No complete map found", "Other folder\u2026");
            if (c != null)
            {
                string s = Text.Bytes(c.Bytes) + (c.MapDate != null ? ", map of " + c.MapDate : "");
                if (c.Kind == Kind.Unfinished) s += ". Writing it was interrupted. Write or restore it again before it goes into the car.";
                if (c.Kind == Kind.Foreign) { List<string> m = new List<string>(); foreach (string x in c.Missing) if (m.Count < 2) m.Add(FS.BaseName(x)); s += ". Missing: " + string.Join(", ", m); }
                if (c.Kind == Kind.Other) s += ". It holds other files; they stay.";
                cardInfo.Text = c.Files.Count == 0 ? "Empty" : s;
            }
            else cardInfo.Text = t == null ? "Put the navigation card in this computer." : t.Kind == PlaceKind.Folder ? "A new folder" : "This card cannot be read.";
            areaInfo.Text = AreaText(); margin.Value = Model.Wish.Region.MarginKm;
            marginInfo.Text = Model.Wish.Region.MarginKm == 0 ? "and nothing around it: routes near the edge can fail" : "and " + Km(Model.Wish.Region.MarginKm) + " around it, so that routes near the edge work";
            foreach (KeyValuePair<string, CheckBox> b in boxes)
            {
                Wish w = Model.Wish; string id = b.Key; long? z = Model.SizeOf(id);
                b.Value.IsChecked = id == "places" ? w.Search.Places : id == "addresses" ? w.Search.Addresses : id == "other" ? w.Other : w.Keep.Contains(id);
                sizes[id].Text = z == null ? "" : Text.Bytes(z.Value); b.Value.IsEnabled = !busy && ((z ?? 1) > 0 || id == "places" || id == "addresses");
            }
            otherRow.Visibility = Vis(src != null && src.Card != null && src.Card.Size("other") > 0);
            totalInfo.Text = src == null ? "" : Model.Total != null ? Text.Bytes(Model.Total.Value) + " of " + Text.Bytes(src.Card.Bytes) : Model.Problem == null ? "\u2026" : "";
            writeBtn.Content = t != null && t.Kind == PlaceKind.Folder ? "Write Folder" : Model.Needs() == Need.BackupFirst ? "Back Up and Trim\u2026" : "Write Card\u2026";
            cardPop.IsEnabled = fromPop.IsEnabled = margin.IsEnabled = clearBtn.IsEnabled = !busy;
            clearBtn.Visibility = Model.Wish.Region.IsEmpty ? Visibility.Hidden : Visibility.Visible;
            backupBtn.IsEnabled = !busy && c != null && t.Kind == PlaceKind.Drive && c.Files.Count > 0 && c.Kind != Kind.Unfinished;
            restoreBtn.IsEnabled = !busy && t != null && t.Kind == PlaceKind.Drive;
            writeBtn.IsEnabled = !busy && src != null && t != null && Model.Total != null && Model.Problem == null;
            writeBtn.Visibility = Vis(!busy); cancelBtn.Visibility = Vis(busy); bar.Visibility = Vis(busy);
            Job j = Model.Job;
            if (j != null) { bar.Value = j.Fraction; status.Text = j.IsCancelled ? "Stopping\u2026" : j.Text + " (" + (int)(j.Fraction * 100) + " %)"; status.Foreground = Look.Soft; }
            else { status.Text = Model.Problem ?? Model.Message; status.Foreground = Model.Problem != null || Model.Failed ? Look.Bad : Look.Soft; }
            status.Visibility = Vis(status.Text.Length > 0);
            Map.ModelChanged();
            showing = false;
        }

        // ---- actions

        void Toggled(string id, bool on)
        {
            Model.Change(delegate (Wish w)
            {
                if (id == "places") w.Search.Places = on; else if (id == "addresses") w.Search.Addresses = on; else if (id == "other") w.Other = on; else if (on) w.Keep.Add(id); else w.Keep.Remove(id);
            });
        }

        int Tell(string title, string text, params string[] buttons) { return Ask.Show(this, title, text, buttons.Length == 0 ? new string[] { "OK" } : buttons, null); }

        void PickCard()
        {
            ComboBoxItem i = cardPop.SelectedItem as ComboBoxItem; Place p = i == null ? null : i.Tag as Place;
            if (p != null) { Model.ChooseTarget(p); return; }
            if (i != null && (string)i.Tag == More)
            {
                string f = FolderPicker.Pick(this, "Choose an empty folder for the new card's files", null);
                if (f != null)
                {
                    if (FS.ListDirOrEmpty(f).Count == 0 || FS.IsFile(FS.Join(f, Card.MarkerName))) { Model.ChooseTarget(new Place(PlaceKind.Folder, f, FS.BaseName(f), null)); return; }
                    Tell("This folder is not empty", "Choose an empty folder, or make a new one.");
                }
            }
            Show_();
        }

        void PickFrom()
        {
            ComboBoxItem i = fromPop.SelectedItem as ComboBoxItem; Place p = i == null ? null : i.Tag as Place;
            if (p != null) { Model.ChooseSource(p); return; }
            if (i != null && (string)i.Tag == More)
            {
                string f = FolderPicker.Pick(this, "Choose a backup, or a folder with the files of a complete card", Model.Settings.BackupFolder);
                if (f != null) { try { Model.AddFolder(f); return; } catch (Exception e) { Tell("No map here", e.Message); } }
            }
            Show_();
        }

        void BackUp()
        {
            Place t = Model.Target;
            if (t == null || t.Card == null) return;
            int k = Tell("Back up " + t.Label + "?", "All " + t.Card.Files.Count + " files (" + Text.Bytes(t.Card.Bytes) + ") are copied to\n" + Model.Settings.BackupFolder + "\nand checked. The card is not changed.", "Back Up", "Other Folder\u2026", "Cancel");
            if (k == 1)
            {
                string f = FolderPicker.Pick(this, "Where should backups go?", Model.Settings.BackupFolder);
                if (f == null) return;
                Model.Settings.BackupFolder = f; Model.Settings.Save();
            }
            if (k == 0 || k == 1) Model.Backup(t, null);
        }

        void RestoreIt()
        {
            Place t = Model.Target, chosen = null;
            if (t == null || t.Kind != PlaceKind.Drive) return;
            ComboBox pop = new ComboBox(); pop.MinHeight = 28;
            foreach (Place b in Model.Backups) pop.Items.Add(b.Label + "  (" + Text.Bytes(b.Card.Bytes) + ")");
            pop.SelectedIndex = 0;
            int k = Model.Backups.Count == 0 ? (Tell("No backups found", "There is none in " + Model.Settings.BackupFolder + ".", "Choose a Folder\u2026", "Cancel") == 0 ? 1 : 2)
                : Ask.Show(this, "Restore " + t.Label + " from a backup", "The card becomes exactly what it was when the backup was made.", new string[] { "Continue", "Other Folder\u2026", "Cancel" }, pop);
            if (k == 0) chosen = Model.Backups[pop.SelectedIndex];
            else if (k == 1)
            {
                string f = FolderPicker.Pick(this, "Choose the folder of a backup", Model.Settings.BackupFolder);
                if (f == null) return;
                if (BackupNote.Read(f) == null) { Tell("Not a backup", "This folder has no backup.json made by this app."); return; }
                try { chosen = new Place(PlaceKind.Backup, f, FS.BaseName(f), new Card(f)); } catch (Exception e) { Tell("Not a backup", e.Message); return; }
            }
            if (chosen == null) return;
            BackupNote note = chosen.Card.Backup; List<string> lost = t.Card == null ? new List<string>() : Work.LostByRestore(t.Card, note);
            string text = chosen.Label + ", " + Text.Bytes(note.Bytes) + ". Everything on " + t.Label + " is replaced.";
            if (lost.Count > 0) text += "\n\nThese are on the card but not in the backup, and will be deleted: " + string.Join(", ", lost.ToArray(), 0, Math.Min(8, lost.Count)) + (lost.Count > 8 ? " and " + (lost.Count - 8) + " more" : "") + ".";
            if (Tell("Replace what is on " + t.Label + "?", text, "Restore", "Cancel") == 0) Model.Restore(chosen, t);
        }

        void WriteIt()
        {
            Place t = Model.Target;
            if (t == null || Model.Total == null) return;
            if (t.Kind == PlaceKind.Folder) { Model.Write(); return; }
            string what = AreaText() + ", " + Text.Bytes(Model.Total.Value) + ".", rest = "Apps and other files on the card stay. The car's system update is not put on a trimmed card.";
            if (Model.Needs() == Need.BackupFirst)
            {
                bool itself = Model.Source.Is(t); Place from = Model.Source;
                string text = "This is the only copy of its map that the app knows. The backup needs " + Text.Bytes(t.Card.Bytes) + " in\n" + Model.Settings.BackupFolder + "\n\nThen the card is trimmed: " + what + " " + rest;
                int k = itself ? Tell("Back up " + t.Label + " first?", text, "Back Up and Trim", "Cancel") : Tell("Back up " + t.Label + " first?", text, "Back Up and Trim", "Trim Without a Backup", "Cancel");
                if (k == 0) Model.Backup(t, delegate { if (!itself) Model.ChooseSource(from); Model.Write(); });
                if (k == 1 && !itself) Model.Write();
                return;
            }
            if (Tell("Write " + t.Label + "?", what + " " + rest, "Write", "Cancel") == 0) Model.Write();
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            if (Model.Busy)
            {
                e.Cancel = true;
                if (Tell("Stop the work?", "An unfinished card does not work in the car until it is written again.", "Keep Going", "Stop") == 1) Model.Cancel();
            }
            base.OnClosing(e);
        }
    }
}

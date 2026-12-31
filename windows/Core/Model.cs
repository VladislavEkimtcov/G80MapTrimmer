// What the window shows and does, without a window: cards, backups, the choice, its size, and the one running job. (mac: Model.swift)
// Everything public is used on the window's thread; slow work runs on two queues and comes back through Post.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;

namespace G80Trim
{
    public enum PlaceKind { Drive, Backup, Folder }

    public sealed class Place
    {
        public PlaceKind Kind; public string Path, Label; public Card Card;
        public Place(PlaceKind k, string p, string l, Card c) { Kind = k; Path = p; Label = l; Card = c; }
        public bool Is(Place o) { return o != null && Kind == o.Kind && string.Equals(Path, o.Path, StringComparison.OrdinalIgnoreCase); }
        public bool Same(Place o) { return Is(o) && Label == o.Label && Card == o.Card; }
        public string Line { get { return Kind == PlaceKind.Backup ? "Backup: " + Label : Card != null ? Label + " (" + Card.Words(Card.Kind) + ")" : Label; } }
        public override string ToString() { return Line; }
    }

    public sealed class Settings
    {
        string path; public string BackupFolder;
        public static Settings Load(string folder)
        {
            Settings s = new Settings(); s.path = FS.Join(folder, "settings.json");
            try { s.BackupFolder = Json.Str(Json.ParseObject(FS.ReadBytes(s.path)), "backupFolder"); } catch (Exception) { }
            if (string.IsNullOrEmpty(s.BackupFolder)) s.BackupFolder = FS.Join(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "G80 Map Backups");
            return s;
        }
        public void Save()
        {
            try { FS.Mkdirs(FS.DirName(path)); Dictionary<string, object> j = new Dictionary<string, object>(); j["backupFolder"] = BackupFolder; Files.WriteText(path, Json.Dump(j)); } catch (Exception) { }
        }
    }

    /// <summary>One thread that does one thing after the other.</summary>
    public sealed class Queue
    {
        readonly BlockingCollection<Action> q = new BlockingCollection<Action>();
        public Queue(string name) { Thread t = new Thread(delegate () { foreach (Action a in q.GetConsumingEnumerable()) a(); }); t.IsBackground = true; t.Name = name; t.Start(); }
        public void Add(Action a) { q.Add(a); }
    }

    public enum Need { Nothing, BackupFirst, Sure }

    public sealed class Model
    {
        public Action Changed; public readonly Settings Settings; public readonly string Version;
        /// <summary>Runs something on the window's thread.</summary>
        public Action<Action> Post = delegate (Action a) { a(); };
        public List<Place> DrivesNow = new List<Place>(), Backups = new List<Place>(), Folders = new List<Place>();
        public Place Source, Target; public RoadMap Map; public Wish Wish = new Wish();
        public RoadMap.Plan Plan; public long? Total; public string Problem, Message = ""; public bool Failed; public Job Job;
        SearchData search; List<string> searchStates = new List<string>();
        readonly Func<List<Drive>> list; readonly Action<string> eject;
        readonly Queue slow = new Queue("slow"), calc = new Queue("calc");
        Dictionary<string, KeyValuePair<string, Card>> cache = new Dictionary<string, KeyValuePair<string, Card>>();
        volatile int token; bool listing, targetChosen, sourceChosen;

        public Model(Settings s, string version, Func<List<Drive>> list, Action<string> eject) { Settings = s; Version = version; this.list = list; this.eject = eject; }

        public bool Busy { get { return Job != null; } }
        void Tell() { if (Changed != null) Changed(); }
        static bool MapHere(Place p) { return p.Card != null && p.Card.IsMap; }
        public List<Place> Sources { get { List<Place> o = DrivesNow.FindAll(MapHere); o.AddRange(Folders.FindAll(MapHere)); o.AddRange(Backups.FindAll(MapHere)); return o; } }

        // ---- cards

        public void Refresh()
        {
            if (Busy || listing) return;
            listing = true;
            Dictionary<string, KeyValuePair<string, Card>> old = cache;
            slow.Add(delegate
            {
                List<Place> found = new List<Place>(), kept = new List<Place>(); Dictionary<string, KeyValuePair<string, Card>> fresh = new Dictionary<string, KeyValuePair<string, Card>>();
                try
                {
                    foreach (Drive d in list())
                    {
                        Card c = Known(old, fresh, d.Mount, d.SizeBytes + " " + d.FreeBytes + " " + d.Label);
                        found.Add(new Place(PlaceKind.Drive, d.Mount, d.Label.Length == 0 ? d.Mount.TrimEnd('\\') : d.Mount.Length <= 3 ? d.Label + " (" + d.Mount.TrimEnd('\\') + ")" : d.Label, c));
                    }
                    List<string> names = FS.ListDirOrEmpty(Settings.BackupFolder); names.Sort(StringComparer.Ordinal); names.Reverse();
                    foreach (string n in names)
                    {
                        string p = FS.Join(Settings.BackupFolder, n);
                        if (n.EndsWith(".partial", StringComparison.Ordinal) || !FS.IsFile(FS.Join(p, "backup.json"))) continue;
                        Card c = Known(old, fresh, p, FS.Size(FS.Join(p, "backup.json")).ToString());
                        if (c != null && c.Backup != null) kept.Add(new Place(PlaceKind.Backup, p, n, c));
                    }
                }
                catch (Exception) { }
                Post(delegate { cache = fresh; listing = false; Arrived(found, kept); });
            });
        }
        static Card Known(Dictionary<string, KeyValuePair<string, Card>> old, Dictionary<string, KeyValuePair<string, Card>> fresh, string path, string key)
        {
            KeyValuePair<string, Card> x; Card c = null;
            if (old.TryGetValue(path, out x) && x.Key == key) c = x.Value;
            if (c == null) { try { c = new Card(path); } catch (Exception) { return null; } }
            fresh[path] = new KeyValuePair<string, Card>(key, c);
            return c;
        }
        static bool SameList(List<Place> a, List<Place> b) { if (a.Count != b.Count) return false; for (int i = 0; i < a.Count; i++) if (!a[i].Same(b[i])) return false; return true; }

        void Arrived(List<Place> d, List<Place> b)
        {
            if (SameList(d, DrivesNow) && SameList(b, Backups) && (Source != null || Sources.Count == 0)) return;
            DrivesNow = d; Backups = b;
            List<Place> all = Sources; Place s = Source == null ? null : all.Find(Source.Is);
            if (s == null) sourceChosen = false;
            // a full map is the best source, and a backup of it is better than the card, which may be the one to be written
            Place best = all.Find(delegate (Place p) { return p.Kind == PlaceKind.Drive && p.Card.Kind == Kind.Factory && FullBackup(p.Card) == null; })
                ?? all.Find(delegate (Place p) { return p.Kind == PlaceKind.Backup && p.Card.Backup != null && p.Card.Backup.Full; }) ?? (all.Count > 0 ? all[0] : null);
            if (Target == null || Target.Kind != PlaceKind.Folder && DrivesNow.Find(Target.Is) == null) targetChosen = false;
            if (!targetChosen) { Target = First(Kind.Unfinished) ?? First(Kind.Trimmed) ?? First(Kind.Blank) ?? First(Kind.Factory) ?? First(Kind.Foreign) ?? (DrivesNow.Count > 0 ? DrivesNow[0] : null); }
            else if (Target.Kind == PlaceKind.Drive) Target = DrivesNow.Find(Target.Is);
            SetSource(sourceChosen ? s : best);
            Tell();
        }
        Place First(Kind k) { return DrivesNow.Find(delegate (Place p) { return p.Card != null && p.Card.Kind == k; }); }

        public void ChooseSource(Place p) { sourceChosen = true; SetSource(p); Tell(); }
        public void ChooseTarget(Place p) { targetChosen = true; Target = p; Tell(); }
        public void AddFolder(string path)
        {
            Card c = new Card(path);
            if (!c.IsMap) throw new Fail("There is no complete map in this folder.");
            Place p = new Place(c.Backup != null ? PlaceKind.Backup : PlaceKind.Folder, path, FS.BaseName(path), c);
            if (p.Kind == PlaceKind.Folder) { Folders.RemoveAll(p.Is); Folders.Add(p); } else Backups.Add(p);
            ChooseSource(p);
        }

        void SetSource(Place p)
        {
            if (p == null ? Source == null : p.Same(Source)) return;
            // the last choice of a trimmed card is the starting point
            Marker m = Target != null && Target.Card != null && Target.Card.Note != null ? Target.Card.Note : p != null && p.Card != null ? p.Card.Note : null;
            if (m != null && Wish.Same(new Wish())) Wish = m.Wish.Copy();
            Source = p; Map = null; search = null; Plan = null; Total = null; Problem = null;
            ChoiceChanged();
        }

        // ---- the choice

        /// <summary>Every change of the choice goes through here.</summary>
        public void Change(Action<Wish> f) { Wish w = Wish.Copy(); f(w); if (w.Same(Wish)) return; Wish = w; ChoiceChanged(); }
        public void ToggleState(string c) { Change(delegate (Wish w) { if (!w.Region.States.Remove(c)) w.Region.States.Add(c); }); }
        public void ClearArea() { Change(delegate (Wish w) { w.Region.Boxes.Clear(); w.Region.States.Clear(); }); }

        void ChoiceChanged()
        {
            int mine = ++token;
            Card src = Source != null ? Source.Card : null;
            if (src == null) { Tell(); return; }
            Wish w0 = Wish; RoadMap known = Map; SearchData knownSearch = search;
            Plan = null;
            Tell();
            calc.Add(delegate
            {
                if (mine != token) return;
                string err = null; RoadMap m = known; SearchData s = knownSearch; RoadMap.Plan plan = null; long n = 0; Wish w = w0;
                try
                {
                    if (m == null) m = new RoadMap(FS.Join(src.Root, Card.MapFolder));
                    if (s == null) s = new SearchData(FS.Join(src.Root, Card.SearchFolder));
                    w = Resolved(w0, s);
                    n = Work.Estimate(src, w, m, s, out plan);
                }
                catch (Exception e) { err = e.Message; }
                Post(delegate
                {
                    if (Source != null && Source.Card == src) { Map = m; search = s; } else if (m != null && m != known) m.Dispose();
                    if (mine != token) return;
                    Plan = plan; Total = err == null ? (long?)n : null; Problem = err; searchStates = w.Search.States;
                    Tell();
                });
            });
        }

        /// <summary>The search follows the area: the states it touches, as far as the card knows them. No area: all.</summary>
        static Wish Resolved(Wish w, SearchData s)
        {
            Wish r = w.Copy(); HashSet<string> codes = new HashSet<string>(); foreach (SearchState x in s.States) codes.Add(x.Code);
            r.Search.States = w.Region.IsEmpty ? new List<string>() : w.Region.TouchedStates().FindAll(codes.Contains);
            return r;
        }

        /// <summary>Size of one line of the list, as it would be with today's area.</summary>
        public long? SizeOf(string id)
        {
            if (Source == null || Source.Card == null) return null;
            if (id != "places" && id != "addresses") return Source.Card.Size(id);
            if (search == null) return null;
            SearchPlan a = Wish.Search.Copy(); a.States = Wish.Region.IsEmpty ? new List<string>() : new List<string>(searchStates); SearchPlan b = a.Copy();
            if (id == "places") { a.Places = true; b.Places = false; } else { a.Addresses = true; b.Addresses = false; }
            return Math.Max(0, search.Estimate(a) - search.Estimate(b));
        }

        // ---- jobs

        /// <summary>A full backup of the same map that this app knows.</summary>
        public Place FullBackup(Card c) { return Backups.Find(delegate (Place p) { return p.Card != null && p.Card.Backup != null && p.Card.Backup.Full && p.Card.Backup.MapDate == (c.MapDate ?? ""); }); }

        /// <summary>What to ask before the card is written.</summary>
        public Need Needs()
        {
            if (Source == null || Target == null) return Need.Nothing;
            if (Target.Kind == PlaceKind.Drive && Source.Is(Target)) return Need.BackupFirst;
            Card c = Target.Card;
            if (c != null && (c.Kind == Kind.Factory || c.Kind == Kind.Foreign) && FullBackup(c) == null && !(Source.Card.Backup != null && Source.Card.Backup.MapDate == c.MapDate)) return Need.BackupFirst;
            return Need.Sure;
        }

        /// <summary>Lets go of the files of the source: Windows cannot eject a card with open files.</summary>
        void CloseMap() { if (Map != null) Map.Dispose(); Map = null; search = null; }

        void Start(Func<Job, string> body, Action then)
        {
            if (Busy) return;
            Job j = new Job(); Job = j; Message = ""; Failed = false; token++;
            DateTime last = DateTime.MinValue;
            j.OnChange = delegate { DateTime now = DateTime.UtcNow; if ((now - last).TotalMilliseconds > 100) { last = now; Post(Tell); } };
            Tell();
            slow.Add(delegate
            {
                string text; bool bad = false, stopped = false;
                try { text = body(j); } catch (Cancelled c) { text = c.Message; stopped = true; } catch (Exception e) { text = e.Message; bad = true; }
                Post(delegate
                {
                    Job = null; Message = text; Failed = bad; cache = new Dictionary<string, KeyValuePair<string, Card>>();
                    if (Map == null) ChoiceChanged();
                    Tell();
                    if (!bad && !stopped && then != null) then(); else Refresh();
                });
            });
        }
        public void Cancel() { if (Job != null) Job.Cancel(); }

        public void Backup(Place p, Action<Place> then)
        {
            if (p.Card == null) return;
            string into = Settings.BackupFolder, made = null;
            Start(delegate (Job j) { made = Work.Backup(p.Card, into, DateTime.Now, j); return "Backup is ready: " + made; }, delegate
            {
                Card c = null; try { c = new Card(made); } catch (Exception) { }
                if (c != null) { Place b = new Place(PlaceKind.Backup, made, FS.BaseName(made), c); Backups.Insert(0, b); if (c.IsMap) ChooseSource(b); Tell(); if (then != null) then(b); }
                if (then == null) Refresh();
            });
        }

        string Finish(Place t, string good, string left, string folder)
        {
            if (t.Kind != PlaceKind.Drive) return folder;
            try { eject(t.Path); return good; } catch (Exception) { return left; }
        }

        public void Restore(Place b, Place t)
        {
            if (Source != null && Source.Is(t)) CloseMap();
            Start(delegate (Job j) { Work.Restore(b.Path, t.Path, j); return Finish(t, "The card is restored and ejected. You can take it out.", "The card is restored. Eject it before you pull it out.", "Restored to " + t.Path); }, Refresh);
        }

        public void Write()
        {
            if (Source == null || Target == null) return;
            Card s = Source.Card; Place t = Target; Wish w0 = Wish;
            Start(delegate (Job j)
            {
                Wish w = Resolved(w0, new SearchData(FS.Join(s.Root, Card.SearchFolder)));
                if (!w.Region.IsEmpty && w.Search.States.Count == 0) throw new Fail("The chosen area touches no state that is on this card.");
                Work.Trim(s, w, t.Path, System.IO.Path.GetTempPath(), Version, j);
                return Finish(t, "The card is ready and ejected. Put it in the car.", "The card is ready. Eject it before you pull it out.", "Written to " + t.Path);
            }, Refresh);
        }
    }
}

// What is on a card, or in a backup folder. (mac: Card.swift)
using System;
using System.Collections.Generic;
using System.Text;

namespace G80Trim
{
    public enum Kind { Factory, Trimmed, Unfinished, Foreign, Other, Blank }

    public sealed class Card
    {
        public const string MapFolder = "Data/Nation/NA/Map", SearchFolder = "Data/Nation/NA/Search", MarkerName = "G80MapTrimmer.json";
        public readonly string Root, MapDate, Software;
        public readonly List<Entry> Files; public readonly Kind Kind; public readonly Marker Note;
        public readonly List<string> Missing = new List<string>();
        /// <summary>A backup made by this app: the folder that holds card\ and backup.json.</summary>
        public readonly BackupNote Backup;
        readonly Dictionary<string, long> sizes = new Dictionary<string, long>();

        public static string Words(Kind k)
        {
            switch (k)
            {
                case Kind.Factory: return "factory map card";
                case Kind.Trimmed: return "trimmed card";
                case Kind.Unfinished: return "unfinished card";
                case Kind.Foreign: return "map card the app does not know";
                case Kind.Blank: return "empty";
                default: return "no map card";
            }
        }

        public Card(string path)
        {
            string r = path;
            Backup = BackupNote.Read(r);
            if (Backup != null) r = FS.Join(r, "card");
            if (!FS.IsDir(r)) throw new Fail(path + " is not there");
            Root = r;
            Files = FS.Files(r).FindAll(delegate (Entry e) { return Catalog.Shared.PartOf(e.Path).Role != "junk"; });
            HashSet<string> have = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Entry e in Files) { string id = Catalog.Shared.PartOf(e.Path).Id; sizes[id] = Size(id) + e.Size; have.Add(e.Path); }
            foreach (string n in Catalog.Shared.Needed) if (!have.Contains(n)) Missing.Add(n);
            Note = Marker.Read(r);
            try
            {
                using (Reader f = new Reader(FS.Join(r, MapFolder, "VIT_NA.hafp")))
                {
                    string t = Encoding.ASCII.GetString(f.Read(0x40, 48)).Split('\0')[0];
                    if (t.StartsWith("DATA_VERSION_", StringComparison.Ordinal)) { string[] v = t.Substring(13).Split('.'); MapDate = string.Join("-", v, 0, Math.Min(3, v.Length)); }
                }
            }
            catch (Exception) { }
            try
            {
                string x = FS.Join(r, ".lge.upgrade.xml");
                if (FS.IsFile(x))
                {
                    string t = Encoding.UTF8.GetString(FS.ReadBytes(x)); int a = t.IndexOf("<version>", StringComparison.Ordinal), b = a < 0 ? -1 : t.IndexOf("</version>", a, StringComparison.Ordinal);
                    if (b > 0) Software = t.Substring(a + 9, b - a - 9);
                }
            }
            catch (Exception) { }
            if (Note != null && Note.State == "writing") Kind = Kind.Unfinished;
            else if (Missing.Count == 0) Kind = Note != null ? Kind.Trimmed : Kind.Factory;
            else if (have.Contains("Bin/AppNavi") || Size("map") > 0 || Size("core") > 0) Kind = Kind.Foreign;
            else Kind = Files.Count == 0 ? Kind.Blank : Kind.Other;
        }

        public long Size(string part) { long n; return sizes.TryGetValue(part, out n) ? n : 0; }
        public long Bytes { get { long n = 0; foreach (Entry e in Files) n += e.Size; return n; } }
        public bool IsMap { get { return Kind == Kind.Factory || Kind == Kind.Trimmed; } }
        public List<Entry> Entries(string part) { return Files.FindAll(delegate (Entry e) { return Catalog.Shared.PartOf(e.Path).Id == part; }); }
    }

    /// <summary>What the new card should hold.</summary>
    public sealed class Wish
    {
        public Region Region = new Region(); public SearchPlan Search = new SearchPlan();
        public SortedSet<string> Keep = new SortedSet<string>(StringComparer.Ordinal);
        public bool Other;      // apps and other files of the source go along
        public Wish() { foreach (Part p in Catalog.Shared.Options) if (p.Keep) Keep.Add(p.Id); }
        public Wish Copy() { Wish w = new Wish(); w.Region = Region.Copy(); w.Search = Search.Copy(); w.Keep = new SortedSet<string>(Keep, StringComparer.Ordinal); w.Other = Other; return w; }
        public bool Same(Wish o) { return Region.Same(o.Region) && Search.Same(o.Search) && Keep.SetEquals(o.Keep) && Other == o.Other; }
    }

    /// <summary>G80MapTrimmer.json on a card: what was kept, so that the next change can start from it.</summary>
    public sealed class Marker
    {
        public string State = "done", MapDate = "", App = ""; public Wish Wish = new Wish();

        static bool Flag(Dictionary<string, object> j, string k) { object v = Json.Get(j, k); return !(v is bool) || (bool)v; }

        public static Marker Read(string root)
        {
            string p = FS.Join(root, Card.MarkerName);
            if (!FS.IsFile(p)) return null;
            try
            {
                Dictionary<string, object> j = Json.ParseObject(FS.ReadBytes(p));
                if (j == null) return null;
                Marker m = new Marker();
                m.State = Json.Str(j, "state") ?? "done"; m.MapDate = Json.Str(j, "map") ?? ""; m.App = Json.Str(j, "app") ?? "";
                foreach (object x in Json.List(j, "boxes") ?? new List<object>())
                {
                    List<object> v = x as List<object>;
                    if (v != null && v.Count == 4) m.Wish.Region.Boxes.Add(new Box((int)Json.NumberValue(v[0]), (int)Json.NumberValue(v[1]), (int)Json.NumberValue(v[2]), (int)Json.NumberValue(v[3])));
                }
                foreach (string c in Json.StringList(Json.Get(j, "states")) ?? new List<string>()) if (Geo.Shared.ByCode.ContainsKey(c)) m.Wish.Region.States.Add(c);
                long? km = Json.IntValue(Json.Get(j, "marginKm")); m.Wish.Region.MarginKm = (int)Math.Min(200, Math.Max(0, km ?? 50));
                m.Wish.Keep = new SortedSet<string>(Json.StringList(Json.Get(j, "keep")) ?? new List<string>(), StringComparer.Ordinal);
                m.Wish.Search.States = Json.StringList(Json.Get(j, "search")) ?? new List<string>(); m.Wish.Search.Places = Flag(j, "places"); m.Wish.Search.Addresses = Flag(j, "addresses");
                return m;
            }
            catch (Exception) { return null; }
        }

        public void Write(string root)
        {
            Dictionary<string, object> j = new Dictionary<string, object>(); Region r = Wish.Region;
            List<object> boxes = new List<object>(); foreach (Box b in r.Boxes) boxes.Add(new int[] { b.X0, b.Y0, b.X1, b.Y1 });
            j["about"] = "Written by G80MapTrimmer. This card holds a part of the car's own map."; j["state"] = State; j["app"] = App; j["map"] = MapDate;
            j["boxes"] = boxes; j["states"] = r.States; j["marginKm"] = r.MarginKm; j["keep"] = Wish.Keep;
            j["search"] = Wish.Search.States; j["places"] = Wish.Search.Places; j["addresses"] = Wish.Search.Addresses;
            Files.WriteText(FS.Join(root, Card.MarkerName), Json.Dump(j) + "\n");
        }
    }

    /// <summary>backup.json beside card\: every file with its SHA-256.</summary>
    public sealed class BackupNote
    {
        public sealed class Item { public string Path, Sha; public long Size, Time; }
        public string Name = "", Date = "", MapDate = ""; public bool Full; public List<Item> Files = new List<Item>();
        public long Bytes { get { long n = 0; foreach (Item i in Files) n += i.Size; return n; } }

        public static BackupNote Read(string folder)
        {
            string p = FS.Join(folder, "backup.json");
            if (!FS.IsFile(p)) return null;
            try
            {
                Dictionary<string, object> j = Json.ParseObject(FS.ReadBytes(p));
                if (Json.IntValue(Json.Get(j, "format")) != 1) return null;
                BackupNote b = new BackupNote(); object full = Json.Get(j, "full");
                b.Name = Json.Str(j, "name") ?? ""; b.Date = Json.Str(j, "date") ?? ""; b.MapDate = Json.Str(j, "map") ?? ""; b.Full = full is bool && (bool)full;
                foreach (object x in Json.List(j, "files"))
                {
                    List<object> f = (List<object>)x; Item i = new Item();
                    i.Path = (string)f[0]; i.Size = Json.IntValue(f[1]).Value; i.Time = Json.IntValue(f[2]).Value; i.Sha = (string)f[3];
                    if (i.Path.StartsWith("/") || i.Path.IndexOfAny(new char[] { '\\', ':' }) >= 0 || Array.IndexOf(i.Path.Split('/'), "..") >= 0) return null;
                    b.Files.Add(i);
                }
                return b;
            }
            catch (Exception) { return null; }
        }

        public void Write(string folder)
        {
            StringBuilder s = new StringBuilder("{\"format\":1,\"name\":" + Json.Quote(Name) + ",\"date\":" + Json.Quote(Date) + ",\"map\":" + Json.Quote(MapDate) + ",\"full\":" + (Full ? "true" : "false") + ",\"files\":[");
            for (int i = 0; i < Files.Count; i++) s.Append(i > 0 ? "," : "").Append("[" + Json.Quote(Files[i].Path) + "," + Files[i].Size + "," + Files[i].Time + "," + Json.Quote(Files[i].Sha) + "]");
            G80Trim.Files.WriteText(FS.Join(folder, "backup.json"), s.Append("]}").ToString());
        }
    }
}

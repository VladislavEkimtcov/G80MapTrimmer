// The command line, the same words in both apps (mac/Core/Cli.swift). For tests and agents.
using System;
using System.Collections.Generic;
using System.Globalization;

namespace G80Trim
{
    public static class Cli
    {
        static int Units(string s) { return (int)Math.Floor(double.Parse(s, CultureInfo.InvariantCulture) * Geo.Unit + 0.5); }

        public static Region AreaOf(List<string> a, int from)
        {
            Region r = new Region();
            for (int i = from; i < a.Count; i++)
            {
                string x = a[i];
                if (x.StartsWith("box:")) { string[] v = x.Substring(4).Split(','); if (v.Length != 4) throw new Fail("box needs four numbers"); r.Boxes.Add(new Box(Units(v[1]), Units(v[0]), Units(v[3]), Units(v[2]))); }
                else if (x.StartsWith("state:")) { string c = x.Substring(6); if (!Geo.Shared.ByCode.ContainsKey(c)) throw new Fail("no state " + c); r.States.Add(c); }
                else if (x.StartsWith("margin:")) r.MarginKm = int.Parse(x.Substring(7), CultureInfo.InvariantCulture);
                else if (x != "all") throw new Fail("what is " + x + "?");
            }
            return r;
        }

        static List<string> Codes(string s) { return s == "all" ? new List<string>() : new List<string>(s.Split(',')); }

        public static int Run(string[] args)
        {
            List<string> pos = new List<string>(); Dictionary<string, string> opt = new Dictionary<string, string>();
            for (int i = 0; i < args.Length; i++) if (args[i].StartsWith("--") && i + 1 < args.Length) { opt[args[i].Substring(2)] = args[i + 1]; i++; } else pos.Add(args[i]);
            if (opt.ContainsKey("catalog")) Catalog.Folder = opt["catalog"];
            if (pos.Count < 2) { Console.WriteLine("inspect|plan|trim|search|backup|restore: see mac/Core/Cli.swift"); return 2; }
            Job job = new Job(); string last = "";
            job.OnChange = delegate { string t = job.Text; if (t != last) { last = t; Console.WriteLine(".. " + t); } };
            try
            {
                SearchPlan sp = new SearchPlan(); string v;
                sp.Places = !(opt.TryGetValue("places", out v) && v == "0"); sp.Addresses = !(opt.TryGetValue("addresses", out v) && v == "0");
                switch (pos[0])
                {
                    case "inspect":
                        Card c = new Card(pos[1]);
                        Console.WriteLine("kind " + c.Kind.ToString().ToLowerInvariant() + "\nmap " + (c.MapDate ?? "-") + "\nsoftware " + (c.Software ?? "-") + "\nfiles " + c.Files.Count + "\nbytes " + c.Bytes);
                        foreach (Part p in Catalog.Shared.Parts) if (c.Size(p.Id) > 0) Console.WriteLine("part " + p.Id + " " + c.Size(p.Id));
                        foreach (string m in c.Missing) Console.WriteLine("missing " + m);
                        return 0;
                    case "plan":
                        using (RoadMap map = new RoadMap(FS.Join(pos[1], Card.MapFolder)))
                        {
                            Region r = AreaOf(pos, 2); RoadMap.Plan q = map.Measure(r);
                            Console.WriteLine("bytes " + q.Bytes + "\ntiles " + q.Tiles + "\nstates " + string.Join(",", r.TouchedStates()));
                        }
                        return 0;
                    case "trim":
                        if (pos.Count < 4) return 2;
                        Wish w = new Wish(); w.Region = AreaOf(pos, 3); w.Search = sp; sp.States = w.Region.TouchedStates();
                        if (opt.TryGetValue("states", out v)) sp.States = Codes(v);
                        if (opt.TryGetValue("keep", out v)) { w.Keep.Clear(); foreach (string k in v.Split(',')) if (k.Length > 0) w.Keep.Add(k); }
                        w.Other = opt.TryGetValue("other", out v) && v == "1";
                        Work.Trim(new Card(pos[1]), w, pos[2], opt.TryGetValue("temp", out v) ? v : System.IO.Path.GetTempPath(), "", job);
                        Console.WriteLine("done");
                        return 0;
                    case "search":
                        SearchData s = new SearchData(FS.Join(pos[1], Card.SearchFolder));
                        if (opt.TryGetValue("states", out v)) sp.States = Codes(v);
                        Console.WriteLine("estimate " + s.Estimate(sp));
                        s.Build(sp, pos[2], job);
                        long n = 0; foreach (Entry e in FS.Files(pos[2])) n += e.Size;
                        Console.WriteLine("built " + n);
                        return 0;
                    case "digest":      // same content, same line in both apps: search files are hashed unpacked, because two compressors never agree
                        foreach (Entry e in FS.Files(pos[1]))
                        {
                            string p = FS.Join(pos[1], e.Path);
                            if (e.Path == Card.MarkerName) continue;
                            if (!e.Path.EndsWith(".ihafsz")) { Console.WriteLine(Files.Hash(p, false, null) + " " + e.Path); continue; }
                            using (SearchFile f = new SearchFile(p)) Console.WriteLine(f.ContentHash() + " " + e.Path);
                        }
                        return 0;
                    case "backup": Console.WriteLine("backup " + Work.Backup(new Card(pos[1]), pos[2], DateTime.Now, job)); return 0;
                    case "restore": Work.Restore(pos[1], pos[2], job); Console.WriteLine("done"); return 0;
                }
                return 2;
            }
            catch (Exception e) { Console.WriteLine("error: " + (e is Fail ? e.Message : e.ToString())); return 1; }
        }
    }
}

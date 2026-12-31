// Tests of the Windows app's core on the made-up card:  tests.exe <repo> [<app.exe> <the same app saying 9.9.9>]
// The same checks are in mac/Tests/main.swift; tests/expected/*.txt is what both apps must write.
using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace G80Trim
{
    public sealed class T
    {
        public int Good, Bad;
        public void Section(string s) { Console.WriteLine("== " + s); }
        public void Ok(bool c, string what) { if (c) Good++; else { Bad++; Console.WriteLine("  FAILED: " + what); } }
        public void Eq(object a, object b, string what) { Ok(Equals(a, b), what + ": " + a + " is not " + b); }
        public void Fails(string part, string what, Action f) { try { f(); Ok(false, what + ": no error"); } catch (Exception e) { Ok(e.Message.Contains(part), what + ": " + e.Message); } }
        public void Must(string what, Action f) { try { f(); Good++; } catch (Exception e) { Bad++; Console.WriteLine("  FAILED: " + what + ": " + e); } }
    }

    public static class Tests
    {
        static readonly T t = new T(); static string repo, work, full, tmp;
        static readonly string[] Updates = { "HU/rootfs/part1.bin", "essentials/tool", "IBOX.tar", "AppUpgrade", "DH.ver", ".lge.upgrade.xml", ".lge.upgrade_enc.xml" };

        static void CopyTree(string a, string b) { foreach (Entry e in FS.Files(a)) { string to = FS.Join(b, e.Path); FS.Mkdirs(FS.DirName(to)); File.Copy(FS.Join(a, e.Path), to, true); } }
        static string Clone(string name) { string p = FS.Join(work, name); FS.TryRemove(p); CopyTree(full, p); return p; }
        static string Empty(string name) { string p = FS.Join(work, name); FS.TryRemove(p); FS.Mkdirs(p); return p; }
        /// what is there, except the app's own note
        static string Tree(string p) { StringBuilder o = new StringBuilder(); foreach (Entry e in FS.Files(p)) if (e.Path != Card.MarkerName) o.Append(e.Path + " " + e.Size + " " + Files.Hash(FS.Join(p, e.Path), false, null) + "\n"); return o.ToString(); }
        static string Digest(string p)
        {
            StringBuilder o = new StringBuilder();
            foreach (Entry e in FS.Files(p))
            {
                if (e.Path == Card.MarkerName) continue;
                string q = FS.Join(p, e.Path), h;
                if (e.Path.EndsWith(".ihafsz")) { using (SearchFile f = new SearchFile(q)) h = f.ContentHash(); } else h = Files.Hash(q, false, null);
                o.Append(h + " " + e.Path + "\n");
            }
            return o.ToString();
        }
        static Wish W(string area, string states, bool places, bool addresses, string keep, bool other)
        {
            Wish w = new Wish(); w.Region = Cli.AreaOf(new List<string>(area.Split(' ')), 0); w.Search.States = new List<string>(states.Split(new char[] { ',' }, StringSplitOptions.RemoveEmptyEntries)); w.Search.Places = places; w.Search.Addresses = addresses;
            if (keep != null) { w.Keep.Clear(); foreach (string k in keep.Split(new char[] { ',' }, StringSplitOptions.RemoveEmptyEntries)) w.Keep.Add(k); }
            w.Other = other; return w;
        }
        static string Expected(string n) { return File.ReadAllText(FS.Join(repo, "tests/expected/" + n + ".txt")).Replace("\r\n", "\n"); }

        public static int Main(string[] a)
        {
            repo = Path.GetFullPath(a[0]); work = FS.Join(repo, "build/test-windows"); full = FS.Join(work, "card"); tmp = FS.Join(work, "tmp");
            FS.TryRemove(work); FS.Mkdirs(tmp);
            ProcessStartInfo i = new ProcessStartInfo("python", "\"" + FS.Join(repo, "tests/make_card.py") + "\" \"" + full + "\""); i.UseShellExecute = false;
            try { Process p = Process.Start(i); p.WaitForExit(); if (p.ExitCode != 0) return 1; } catch (Exception e) { Console.WriteLine("The tests need Python 3 (python) to make their card: " + e.Message); return 1; }
            try { All(a); } catch (Exception e) { t.Ok(false, "stopped: " + e); }
            FS.TryRemove(work);
            Console.WriteLine(t.Good + " checks passed, " + t.Bad + " failed");
            return t.Bad == 0 ? 0 : 1;
        }

        static void All(string[] a)
        {
            t.Section("reading a card");
            Card src = new Card(full);
            t.Eq(src.Kind, Kind.Factory, "a complete card"); t.Eq(src.MapDate, "2020-02-03", "its map date"); t.Eq(src.Software, "TEST.USA.SOP.00.001", "its software");
            t.Eq(src.Size("buildings"), 250000L, "3D buildings"); t.Eq(src.Size("other"), 12010L, "apps and other files"); t.Ok(src.Size("update") > 800000, "the update");
            t.Eq(new Card(Empty("nothing")).Kind, Kind.Blank, "an empty card");
            string x = Clone("broken"); FS.Remove(FS.Join(x, "Lib/libiEngine2.so")); t.Eq(new Card(x).Kind, Kind.Foreign, "a card without its engine"); t.Eq(string.Join(",", new Card(x).Missing), "Lib/libiEngine2.so", "says what is missing"); FS.TryRemove(x);

            t.Section("trimming: the same bytes in both apps");
            List<string> ids = new List<string>(); foreach (Part p in Catalog.Shared.Options) ids.Add(p.Id);
            Wish il = W("state:IL margin:50", "IL", true, true, null, false);
            Dictionary<string, Wish> jobs = new Dictionary<string, Wish>(); jobs["A"] = il; jobs["B"] = W("box:37.5,-90.5,41.0,-86.0 margin:20", "IL,IN", false, true, string.Join(",", ids), true);
            jobs["C"] = W("state:IN state:WI margin:0", "IN,WI", true, false, "", false); jobs["D"] = W("all", "", false, false, null, false);
            foreach (KeyValuePair<string, Wish> j in jobs)
            {
                string n = j.Key, o = FS.Join(work, "out" + n); Wish w = j.Value;
                t.Must("trim " + n, delegate { Work.Trim(src, w, o, tmp, "test", new Job()); });
                t.Ok(Digest(o) == Expected(n), n + ": what is written is not tests/expected/" + n + ".txt");
                Card c = new Card(o); t.Eq(c.Kind, Kind.Trimmed, n + " reads as a trimmed card"); t.Eq(c.Size("update"), 0L, n + " holds no update"); t.Ok(c.Note != null && c.Note.Wish.Region.Same(w.Region), n + " remembers its area");
                using (RoadMap m = new RoadMap(FS.Join(src.Root, Card.MapFolder))) { RoadMap.Plan q; long g = Work.Estimate(src, w, m, new SearchData(FS.Join(src.Root, Card.SearchFolder)), out q), real = c.Bytes; t.Ok(g > real / 2 && g < real * 5 + 5000000 && g <= src.Bytes, n + ": the estimate " + g + " is near " + real); }
            }
            t.Must("a trimmed card can be trimmed again", delegate
            {
                Wish w = W("state:WI margin:0", "WI", true, false, "", false); string o = FS.Join(work, "again"), d = FS.Join(work, "direct");
                Work.Trim(new Card(FS.Join(work, "outC")), w, o, tmp, "", new Job()); Work.Trim(src, w, d, tmp, "", new Job());
                foreach (string f in new string[] { "", "01", "02", "03" }) t.Ok(Files.Same(FS.Join(o, Card.MapFolder, "VIT_NA.hafp" + f), FS.Join(d, Card.MapFolder, "VIT_NA.hafp" + f), null), "its roads are the same as cut from the full card: " + f);
            });

            t.Section("backup and restore");
            string safe = FS.Join(work, "backups"), note = null;
            t.Must("backup", delegate { note = Work.Backup(src, safe, new DateTime(2020, 9, 13, 12, 26, 0), new Job()); });
            t.Ok(Tree(FS.Join(note, "card")) == Tree(full), "the backup is the card"); t.Eq(FS.BaseName(note), "Full map 2020-09-13 12.26", "its name"); t.Eq(new Card(note).Kind, Kind.Factory, "a backup can be the source");
            {
                string card = FS.Join(work, "outA"); Files.WriteText(FS.Join(card, "holiday.txt"), "x");
                t.Eq(string.Join(",", Work.LostByRestore(new Card(card), BackupNote.Read(note))), "holiday.txt", "what a restore deletes is named");
                t.Must("restore over a trimmed card", delegate { Work.Restore(note, card, new Job()); });
                t.Ok(Tree(card) == Tree(full), "the card is what it was"); t.Eq(new Card(card).Kind, Kind.Factory, "a full card again");
                string bad = FS.Join(safe, "bad"), c = FS.Join(work, "outC"); CopyTree(note, bad); string f = FS.Join(bad, "card/Bin/AppNavi"); byte[] d = File.ReadAllBytes(f); d[1000] ^= 1; File.WriteAllBytes(f, d);
                string before = Tree(c); t.Fails("damaged", "a damaged backup", delegate { Work.Restore(bad, c, new Job()); }); t.Ok(Tree(c) == before, "the card was not touched"); FS.TryRemove(bad);
                t.Fails("into itself", "restore into the backup", delegate { Work.Restore(note, FS.Join(note, "card"), new Job()); });
            }

            t.Section("writing over a full card");
            {
                string card = Clone("target");
                t.Must("trim onto it", delegate { Work.Trim(new Card(note), il, card, tmp, "", new Job()); });
                foreach (string u in Updates) t.Ok(!FS.Exists(FS.Join(card, u)), u + " is gone");
                t.Ok(FS.IsFile(FS.Join(card, "g80apps/hello/app.bin")) && FS.IsFile(FS.Join(card, "Documents/note.txt")), "apps and other files stay"); t.Ok(!FS.Exists(FS.Join(card, "HU")), "no empty folders");
                StringBuilder o = new StringBuilder(); foreach (string l in Digest(card).Split('\n')) if (l.Length > 0 && !l.Contains("g80apps") && !l.Contains("Documents")) o.Append(l + "\n"); t.Ok(o.ToString() == Expected("A"), "and it is card A");
                t.Fails("own source", "a card trimmed from itself", delegate { Work.Trim(new Card(card), il, card, tmp, "", new Job()); });
                t.Fails("own source", "a card below its source", delegate { Work.Trim(src, il, FS.Join(full, "new"), tmp, "", new Job()); }); FS.TryRemove(FS.Join(full, "new"));
            }

            t.Section("stopped halfway");
            foreach (string what in new string[] { "trim", "restore" })
            {
                bool trim = what == "trim"; string card = trim ? Clone("stop") : FS.Join(work, "outB");
                foreach (string step in new string[] { "Writing the card", "Checking the card" })
                {
                    Job j = new Job(); j.OnChange = delegate { if (j.Text == step && j.Fraction > 0.3) j.Cancel(); };
                    t.Fails("Cancelled", what + " stopped at " + step, delegate { if (trim) Work.Trim(new Card(note), il, card, tmp, "", j); else Work.Restore(note, card, j); });
                    t.Eq(new Card(card).Kind, Kind.Unfinished, what + " at " + step + ": the card says so");
                    foreach (string u in Catalog.Shared.Trigger) t.Ok(!FS.Exists(FS.Join(card, u)), what + " at " + step + ": " + u + " is not there, so no update can start");
                }
                t.Must(what + " done again", delegate { if (trim) Work.Trim(new Card(note), il, card, tmp, "", new Job()); else Work.Restore(note, card, new Job()); });
                t.Eq(new Card(card).Kind, trim ? Kind.Trimmed : Kind.Factory, what + " done again: complete");
            }
            t.Eq(FS.ListDir(tmp).Count, 0, "no work files are left");

            t.Section("the window's model");
            {
                string fake = Empty("fake"), cfg = Empty("cfg"), navi = FS.Join(fake, "NAVI"); CopyTree(full, navi); int ejected = 0;
                Settings s = Settings.Load(cfg); s.BackupFolder = FS.Join(cfg, "backups");
                Model m = new Model(s, "test", delegate { return Drives.ListFake(fake); }, delegate { ejected++; });
                BlockingCollection<Action> ui = new BlockingCollection<Action>(); m.Post = delegate (Action f) { ui.Add(f); };
                Action<string, Func<bool>> wait = delegate (string what, Func<bool> c) { DateTime end = DateTime.UtcNow.AddSeconds(120); Action f; while (!c() && DateTime.UtcNow < end) if (ui.TryTake(out f, 20)) f(); t.Ok(c(), what); };
                m.Refresh(); wait("the card is found", delegate { return m.Total != null; });
                t.Eq(m.Target.Label, "NAVI", "the card is the target"); t.Eq(m.Source.Label, "NAVI", "and the source"); t.Eq(m.Needs(), Need.BackupFirst, "so a backup comes first");
                m.ToggleState("IL"); wait("Illinois has a size", delegate { return m.Plan != null && m.Plan.Tiles == 55; });
                long before = m.Total.Value; m.Change(delegate (Wish w) { w.Search.Places = false; }); wait("without places it is smaller", delegate { return m.Total < before; }); m.Change(delegate (Wish w) { w.Search.Places = true; });
                bool then = false; m.Backup(m.Target, delegate { then = true; m.Write(); }); wait("backup, then trimmed", delegate { return then && !m.Busy; });
                t.Ok(!m.Failed, "no error: " + m.Message); t.Eq(m.Source.Kind, PlaceKind.Backup, "the backup is the source now"); t.Eq(ejected, 1, "the card is ejected at the end");
                wait("the list shows it", delegate { return m.Target.Card != null && m.Target.Card.Kind == Kind.Trimmed; }); t.Eq(m.Needs(), Need.Sure, "next time no backup is needed");
                m.Restore(m.Backups[0], m.Target); wait("restored", delegate { return !m.Busy; }); t.Ok(Tree(navi) == Tree(full), "the card is back"); t.Ok(!m.Failed, "no error: " + m.Message);
            }
            if (a.Length > 2) UpdaterTests.Run(t, a[1], a[2], work);
        }
    }
}

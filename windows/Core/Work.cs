// The three jobs: back up, restore, trim. (mac: Work.swift) The order of the steps is what keeps a car safe:
//   * the files that start a system update leave a card first and come back last, after everything else was read back;
//   * a trimmed card never holds an update: with half of the map gone it could stop in the middle;
//   * a card is only ever written from a complete copy somewhere else, so a pulled card or a full disk costs time, not the map.
using System;
using System.Collections.Generic;
using System.Globalization;

namespace G80Trim
{
    public static class Work
    {
        public const long Spare = 20000000;

        // ---- backup

        /// <summary>Copies the whole card into a new folder below into, reads the copy back, and returns the folder.</summary>
        public static string Backup(Card card, string into, DateTime now, Job job)
        {
            if (card.Backup != null) throw new Fail("This is a backup already.");
            if (card.Files.Count == 0) throw new Fail("There is nothing on this card.");
            string stamp = now.ToString("yyyy-MM-dd HH.mm", CultureInfo.InvariantCulture), what = card.Kind == Kind.Factory ? "Full map" : card.Kind == Kind.Trimmed ? "Trimmed map" : "Card";
            string folder = FS.Join(into, what + " " + stamp);
            for (int n = 2; FS.Exists(folder) || FS.Exists(folder + ".partial"); n++) folder = FS.Join(into, what + " " + stamp + " (" + n + ")");
            string part = folder + ".partial"; long bytes = card.Bytes;
            FS.Mkdirs(into);
            long free = FS.DiskUsage(into)[1];
            if (free < bytes + Spare) throw new Fail("The backup needs " + Text.Bytes(bytes) + " on this computer. Only " + Text.Bytes(free) + " are free.");
            try
            {
                BackupNote b = new BackupNote(); b.Name = FS.BaseName(folder); b.Date = stamp; b.MapDate = card.MapDate ?? ""; b.Full = card.Kind == Kind.Factory;
                job.Step("Copying the card", bytes);
                foreach (Entry e in card.Files)
                {
                    BackupNote.Item i = new BackupNote.Item(); i.Path = e.Path; i.Size = e.Size; i.Time = e.Time;
                    i.Sha = Files.Copy(FS.Join(card.Root, e.Path), FS.Join(part, "card", e.Path), e.Time, job); b.Files.Add(i);
                }
                job.Step("Checking the copy", bytes);
                foreach (BackupNote.Item i in b.Files) if (Files.Hash(FS.Join(part, "card", i.Path), true, job) != i.Sha) throw new Fail("The copy of " + i.Path + " is not the same as on the card.");
                b.Write(part);
                FS.Rename(part, folder);
                return folder;
            }
            catch (Exception) { FS.TryRemove(part); throw; }
        }

        // ---- writing a card

        sealed class Item { public string From, To, Sha; public long Size, Time; }

        static void CheckTarget(string root)
        {
            string k = FS.Kind(root), full = System.IO.Path.GetFullPath(root);
            if (full == System.IO.Path.GetPathRoot(full) && !k.StartsWith("fat")) throw new Fail("This card is formatted as " + (k == "exfat" ? "exFAT" : k.ToUpperInvariant()) + ". The car reads only FAT32: format it as FAT32 with one MBR partition first.");
            string probe = FS.Join(root, ".g80trim-test");
            try { Files.WriteText(probe, "x"); FS.Remove(probe); } catch (Exception) { throw new Fail("This card cannot be written. Is its lock switch on?"); }
        }

        /// <summary>Makes the card hold exactly the items where a map card's files belong. wipe: every other file goes, too.</summary>
        static void Put(List<Item> items, string root, bool wipe, Marker note, Job job)
        {
            Catalog c = Catalog.Shared;
            HashSet<string> trigger = new HashSet<string>(c.Trigger, StringComparer.OrdinalIgnoreCase), want = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Item i in items) want.Add(i.To);
            // 1. nothing may start an update from a half-written card
            foreach (string t in c.Trigger) FS.Remove(FS.Join(root, t));
            Drives.Sync(root);
            Marker open = note ?? new Marker(); open.State = "writing"; open.Write(root);      // a restore that stops halfway must not look finished either
            // 2. what does not belong there goes
            foreach (Entry e in FS.Files(root))
            {
                string role = c.PartOf(e.Path).Role;
                if (!want.Contains(e.Path) && role != "marker" && role != "junk" && (wipe || role != "other")) FS.Remove(FS.Join(root, e.Path));
            }
            RemoveEmptyFolders(root, "");
            // 3. copy what is new; a file that is already there, byte for byte, stays
            List<Item> first = items.FindAll(delegate (Item i) { return !trigger.Contains(i.To); }), last = items.FindAll(delegate (Item i) { return trigger.Contains(i.To); });
            long missing = 0, total = 0, free = FS.DiskUsage(root)[1];
            foreach (Item i in items) { missing += Math.Max(0, i.Size - FS.Size(FS.Join(root, i.To))); total += i.Size; }
            if (free < missing + Spare) throw new Fail("The card is too small: " + Text.Bytes(missing + Spare - free) + " more are needed.");
            Dictionary<string, string> sha = new Dictionary<string, string>();
            job.Step("Writing the card", total);
            foreach (Item i in first) CopyOne(i, root, sha, job);
            Drives.Sync(root);
            // 4. read everything back from the card itself
            job.Step("Checking the card", total);
            foreach (Item i in first) if (Files.Hash(FS.Join(root, i.To), true, job) != sha[i.To]) throw new Fail(i.To + " reads back wrong. The card may be worn out: try another one.");
            // 5. only now the files that let the car offer the update
            foreach (Item i in last)
            {
                CopyOne(i, root, sha, job);
                if (Files.Hash(FS.Join(root, i.To), true, job) != sha[i.To]) { FS.TryRemove(FS.Join(root, i.To)); throw new Fail(i.To + " reads back wrong. The card may be worn out: try another one."); }
            }
            if (note != null) { note.State = "done"; note.Write(root); } else FS.Remove(FS.Join(root, Card.MarkerName));
            Drives.Sync(root);
        }

        static void CopyOne(Item i, string root, Dictionary<string, string> sha, Job job)
        {
            string to = FS.Join(root, i.To);
            if (FS.IsFile(to) && FS.Size(to) == i.Size && Files.Same(i.From, to, job)) { sha[i.To] = Files.Hash(i.From, false, null); job.Add(i.Size); return; }
            FS.Remove(to);
            sha[i.To] = Files.Copy(i.From, to, i.Time, job);
            if (i.Sha != null && i.Sha != sha[i.To]) throw new Fail(i.To + " in the backup is damaged.");
        }

        static bool RemoveEmptyFolders(string root, string rel)      // true: empty
        {
            bool empty = true;
            foreach (string n in FS.ListDir(FS.Join(root, rel)))
            {
                string r = rel.Length == 0 ? n : rel + "/" + n, q = FS.Join(root, r);
                if (FS.IsDir(q) && Catalog.Shared.PartOf(r).Role != "junk" && RemoveEmptyFolders(root, r)) FS.Remove(q); else empty = false;
            }
            return empty;
        }

        // ---- restore

        /// <summary>The card becomes what the backup holds. Files that are not in the backup are deleted.</summary>
        public static void Restore(string folder, string root, Job job)
        {
            BackupNote b = BackupNote.Read(folder);
            if (b == null) throw new Fail("This folder is not a backup of this app.");
            CheckTarget(root);
            string own = FS.Join(folder, "card");
            if (FS.IsInside(root, folder)) throw new Fail("The backup cannot be restored into itself.");
            // the whole backup is read before the first byte of the card changes
            job.Step("Checking the backup", b.Bytes);
            foreach (BackupNote.Item f in b.Files)
                if (!FS.IsFile(FS.Join(own, f.Path)) || FS.Size(FS.Join(own, f.Path)) != f.Size || Files.Hash(FS.Join(own, f.Path), false, job) != f.Sha) throw new Fail(f.Path + " in the backup is missing or damaged. The card was not touched.");
            long there = 0; foreach (Entry e in FS.Files(root)) there += e.Size;
            if (FS.DiskUsage(root)[1] + there < b.Bytes + Spare) throw new Fail("The card is too small for this backup: it needs " + Text.Bytes(b.Bytes) + ".");
            List<Item> items = new List<Item>();
            foreach (BackupNote.Item f in b.Files) { Item i = new Item(); i.From = FS.Join(own, f.Path); i.To = f.Path; i.Size = f.Size; i.Time = f.Time; i.Sha = f.Sha; items.Add(i); }
            Marker m = Marker.Read(own);
            Put(items, root, true, null, job);
            if (m != null) m.Write(root);
        }

        /// <summary>Files on the card that a restore would delete although they are not part of a map card.</summary>
        public static List<string> LostByRestore(Card card, BackupNote b)
        {
            HashSet<string> have = new HashSet<string>(StringComparer.OrdinalIgnoreCase); SortedSet<string> o = new SortedSet<string>(StringComparer.Ordinal);
            foreach (BackupNote.Item i in b.Files) have.Add(i.Path);
            foreach (Entry e in card.Files) if (!have.Contains(e.Path) && Catalog.Shared.PartOf(e.Path).Role == "other") o.Add(e.Path.Split('/')[0]);
            return new List<string>(o);
        }

        // ---- trim

        /// <summary>Size of the new card, for the number under the options.</summary>
        public static long Estimate(Card src, Wish w, RoadMap map, SearchData search, out RoadMap.Plan plan)
        {
            plan = map.Measure(w.Region);
            long n = (w.Region.IsEmpty ? src.Size("map") : plan.Bytes) + src.Size("core") + search.Estimate(w.Search);
            foreach (string id in w.Keep) n += src.Size(id);
            return w.Other ? n + src.Size("other") : n;
        }

        static void Take(List<Item> items, Card src, Entry e) { Item i = new Item(); i.From = FS.Join(src.Root, e.Path); i.To = e.Path; i.Size = e.Size; i.Time = e.Time; items.Add(i); }
        static void Made(List<Item> items, string dir, string to)
        {
            List<string> names = FS.ListDir(dir); names.Sort(StringComparer.Ordinal);
            foreach (string n in names) { Item i = new Item(); i.From = FS.Join(dir, n); i.To = to + "/" + n; i.Size = FS.Size(i.From); i.Time = FS.UnixTime(DateTime.UtcNow); items.Add(i); }
        }

        public static void Trim(Card src, Wish w, string root, string temp, string app, Job job)
        {
            if (!src.IsMap) throw new Fail("The source is not a complete map card. Missing: " + string.Join(", ", src.Missing.ToArray(), 0, Math.Min(3, src.Missing.Count)));
            FS.Mkdirs(root);
            if (FS.IsInside(root, src.Root) || FS.IsInside(src.Root, root)) throw new Fail("The new card would overwrite its own source. Make a backup and trim from that.");
            CheckTarget(root);
            Catalog c = Catalog.Shared; string stage = FS.Join(temp, "G80MapTrimmer-" + System.Diagnostics.Process.GetCurrentProcess().Id);
            FS.TryRemove(stage);
            try
            {
                FS.Mkdirs(stage);
                List<Item> items = new List<Item>();
                using (RoadMap map = new RoadMap(FS.Join(src.Root, Card.MapFolder)))
                {
                    long need = 1000000000; RoadMap.Plan plan = null;
                    if (!w.Region.IsEmpty) { plan = map.Measure(w.Region); need += plan.Bytes; }
                    if (FS.DiskUsage(stage)[1] < need) throw new Fail("The work needs " + Text.Bytes(need) + " free on this computer.");
                    if (w.Region.IsEmpty) foreach (Entry e in src.Entries("map")) Take(items, src, e);
                    else
                    {
                        string d = FS.Join(stage, "map");
                        job.Step("Cutting the map", plan.Bytes); map.Trim(w.Region, d, job);
                        job.Step("Checking the cut map", plan.Bytes); RoadMap.Verify(d, map, w.Region, job);
                        Made(items, d, Card.MapFolder);
                    }
                }
                if (w.Search.IsAll) foreach (Entry e in src.Entries("search")) Take(items, src, e);
                else
                {
                    SearchData s = new SearchData(FS.Join(src.Root, Card.SearchFolder)); string d = FS.Join(stage, "search");
                    s.Build(w.Search, d, job);
                    Made(items, d, Card.SearchFolder);
                    HashSet<string> codes = new HashSet<string>(w.Search.States);
                    if (codes.Count == 0) foreach (SearchState x in s.States) codes.Add(x.Code);
                    foreach (Entry e in src.Entries("search")) if (s.Plain(FS.BaseName(e.Path), codes)) Take(items, src, e);
                }
                foreach (Entry e in src.Entries("core")) Take(items, src, e);
                foreach (Part o in c.Options) if (w.Keep.Contains(o.Id)) foreach (Entry e in src.Entries(o.Id)) Take(items, src, e);
                if (w.Other) foreach (Entry e in src.Entries("other")) if (!FS.Exists(FS.Join(root, e.Path))) Take(items, src, e);
                HashSet<string> there = new HashSet<string>(StringComparer.OrdinalIgnoreCase); long total = 0, old = 0;
                foreach (Item i in items)
                {
                    if (c.PartOf(i.To).Role == "update") throw new Fail("An update file got into the list. Nothing was written.");
                    there.Add(i.To); total += i.Size;
                }
                foreach (string n in c.Needed) if (!there.Contains(n)) throw new Fail(n + " would be missing. Nothing was written.");
                foreach (Entry e in FS.Files(root)) if (c.PartOf(e.Path).Role != "other") old += e.Size;
                if (FS.DiskUsage(root)[1] + old < total + Spare) throw new Fail("The card is too small: this needs " + Text.Bytes(total) + ".");
                Marker m = new Marker(); m.Wish = w; m.MapDate = src.MapDate ?? ""; m.App = app;
                Put(items, root, false, m, job);
            }
            finally { FS.TryRemove(stage); }
        }
    }
}

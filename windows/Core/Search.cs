// The search files: places, streets, crossings, towns, phone numbers, zip codes. Kept for the chosen states only. (mac: Search.swift)
//
// A state has its own small index (NA_IL_LE.ihafsz). Its matches point into files for the whole continent: a record there, and names in one list
// of names. This follows every pointer of the chosen states and keeps the 4 KB blocks they land in; all other blocks become one shared block of
// zeros, so a file keeps its full size for the car and takes little room on the card. Packed files ("HAFZ", name ends in z): 32 bytes head,
// per block u32 offset / 4 and u16 length, u16 length of the last block, then one zlib stream per block.
// A kind of search that is switched off gets the form the card itself uses for "none here" (all counts 0).
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace G80Trim
{
    /// <summary>A search file, packed or not, seen unpacked.</summary>
    public sealed class SearchFile : IDisposable
    {
        const int B = 4096;
        public sealed class Item { public string Name; public long At; public long[] V; }      // V: the numbers behind the name; sizes and places in bytes
        public sealed class Table { public string Kind; public List<Item> Items = new List<Item>(); }

        public readonly Reader R; public readonly string Name; public readonly bool IsPacked; public readonly long Size; public readonly int Count;
        readonly byte[] head; readonly long[] at; readonly int[] len;
        public BitArray Keep;
        readonly Dictionary<int, byte[]> changed = new Dictionary<int, byte[]>();
        Dictionary<int, byte[]> memo = new Dictionary<int, byte[]>();
        public long NameBase, NameEnd;
        List<Table> tables;

        public SearchFile(string path)
        {
            R = new Reader(path); Name = FS.BaseName(path);
            head = R.Read(0, Math.Min(32, R.Size));
            IsPacked = Bin.Starts(head, 0, "HAFZ");
            Size = IsPacked ? Bin.U32(head, 8) | Bin.U32(head, 12) << 32 : R.Size;
            Count = (int)((Size + B - 1) / B);
            Keep = new BitArray(Count);
            if (!IsPacked) return;
            if ((Bin.U16(head, 16) | Bin.U16(head, 22) << 16) != Count || Bin.U16(head, 18) * 2 != B || Count <= 0) throw new Fail(Name + ": packed in a way the app does not know");
            byte[] t = R.Read(32, 6L * Count);
            at = new long[Count]; len = new int[Count];
            for (int i = 0; i < Count; i++) { at[i] = Bin.U32(t, 6L * i) * 4; len[i] = Bin.U16(t, 6L * i + 4); }
        }
        public void Dispose() { R.Dispose(); }

        public int Length(int i) { return (int)Math.Min(B, Size - (long)i * B); }
        Fail Outside() { return new Fail(Name + ": a place outside the file"); }

        public byte[] Block(int i)
        {
            byte[] b;
            if (changed.TryGetValue(i, out b) || memo.TryGetValue(i, out b)) return b;
            if (i < 0 || i >= Count) throw Outside();
            b = IsPacked ? Zlib.Unpack(R.Read(at[i], len[i]), 0, B) : R.Read((long)i * B, Length(i));
            if (memo.Count > 40000) memo = new Dictionary<int, byte[]>();
            memo[i] = b;
            return b;
        }

        public byte[] Read(long a, long n)
        {
            byte[] o = new byte[n]; long p = a; int got = 0;
            while (got < n)
            {
                byte[] b = Block((int)(p / B)); int f = (int)(p % B), k = (int)Math.Min(n - got, b.Length - f);
                if (k <= 0) throw Outside();
                Buffer.BlockCopy(b, f, o, got, k); got += k; p += k;
            }
            return o;
        }

        public void Mark(long a, long n) { if (n > 0) for (long i = a / B; i <= Math.Min(Count - 1, (a + n - 1) / B); i++) Keep[(int)i] = true; }

        void Change(long a, long v)
        {
            byte[] x = new byte[4]; Bin.Put32(x, 0, v);
            for (int i = 0; i < 4; i++)
            {
                int k = (int)((a + i) / B); byte[] b;
                if (!changed.TryGetValue(k, out b)) { b = (byte[])Block(k).Clone(); changed[k] = b; }
                b[(a + i) % B] = x[i]; Keep[k] = true;
            }
        }

        public List<Table> Tables { get { if (tables == null) tables = ReadTables(); return tables; } }
        List<Table> ReadTables()
        {
            List<Table> o = new List<Table>();
            for (int j = 0; j < 6; j++)
            {
                byte[] h = Read(0xc8 + 12 * j, 12); long c = Bin.U32(h, 0), z = Bin.U32(h, 4), off = Bin.U32(h, 8);
                if (c >= 64) continue;
                for (long i = 0; i < c; i++)
                {
                    byte[] b = Read(off * 2 + i * z * 2, z * 2);
                    if (b.Length < 52 || !Bin.Starts(b, 8, "OFST")) continue;
                    long q = Bin.U32(b, 48) * 2; byte[] t = Read(q, 16); long n = Bin.U32(t, 4), ez = Bin.U32(t, 8), eo = Bin.U32(t, 12);
                    if (n >= 64 || ez < 4 || ez >= 512) throw new Fail(Name + ": a table the app does not know");
                    Table T = new Table(); T.Kind = Encoding.ASCII.GetString(b, 0, 4);
                    for (long k = 0; k < n; k++)
                    {
                        Item it = new Item(); it.At = q + eo * 2 + k * ez * 2;
                        byte[] e = Read(it.At, ez * 2);
                        it.Name = Encoding.ASCII.GetString(e, 0, 4); it.V = new long[(e.Length - 4) / 4];
                        for (int m = 0; m < it.V.Length; m++) it.V[m] = Bin.U32(e, 4 + 4 * m) * 2;
                        T.Items.Add(it);
                    }
                    o.Add(T);
                }
            }
            return o;
        }
        public Table Find(string kind) { foreach (Table t in Tables) if (t.Kind == kind) return t; return null; }

        /// <summary>Where the list of names lies; everything before it is kept.</summary>
        public void FindNames()
        {
            long off = Bin.U32(Read(0xc4, 4), 0) * 2; byte[] f = Read(off, 40);
            if (!Bin.Starts(f, 28, "STRG")) throw new Fail(Name + ": no list of names where it should be");
            NameBase = off + Bin.U32(f, 36) * 2 + 4; NameEnd = NameBase + Bin.U32(f, 32) * 2;
            if (NameEnd > Size) throw new Fail(Name + ": damaged list of names");
            Mark(0, NameBase);
        }
        public void KeepName(long v)
        {
            long a = NameBase + 2 * v;
            if (v == 0xffffffff || a >= NameEnd) return;
            Mark(a, 2 + Block((int)(a / B))[a % B]);
        }

        /// <summary>The beginning, the end, and 4 MB around every table: what the map program reads when it starts (seen in its read log), and plenty more.</summary>
        public void KeepFrame()
        {
            const long m = 4 << 20;
            Mark(0, Math.Min(Size, m)); Mark(Math.Max(0, Size - m), Math.Min(Size, m));
            foreach (Table t in Tables)
                foreach (Item e in t.Items)
                {
                    long[] v = e.V;
                    if (v.Length < 4) throw new Fail(Name + ": a table the app does not know");
                    foreach (long a in new long[] { e.At, v[3], v.Length > 14 && v[14] < Size ? v[14] : v[3], v.Length > 5 && v[5] < Size ? v[5] : v[3] })
                        if (a < Size) { long s = Math.Max(0, a - m); Mark(s, Math.Min(Size, a + m) - s); }
                }
        }

        /// <summary>"None here", the way the card's own files say it: counts and sizes of the tree and of the matches are 0. Their blocks are dropped.</summary>
        public void Empty(ICollection<string> kinds)
        {
            List<long[]> drop = new List<long[]>();
            foreach (Table t in Tables)
            {
                if (!kinds.Contains(t.Kind)) continue;
                foreach (Item e in t.Items)
                {
                    if (e.V.Length < 19) continue;
                    foreach (long[] x in new long[][] { new long[] { e.V[5], e.V[4] }, new long[] { e.V[16], e.V[15] } })
                        if (x[1] > 2 * B && x[0] + x[1] <= Size) drop.Add(new long[] { x[0] / B + 1, (x[0] + x[1]) / B });
                    foreach (int k in new int[] { 4, 9, 10, 15, 18 }) Change(e.At + 4 + 4 * k, 0);
                }
            }
            foreach (long[] d in drop) for (long i = d[0]; i < d[1]; i++) if (!changed.ContainsKey((int)i)) Keep[(int)i] = false;
        }

        /// <summary>Writes the packed form with the blocks in Keep; the others all are the one block of zeros.</summary>
        public void Write(string to, Job job)
        {
            byte[] zero = Zlib.Pack(new byte[B]);
            using (Writer w = new Writer(to))
            {
                long start = (32 + 6L * Count + 2 + 3) / 4 * 4;
                byte[] h = new byte[start];
                if (IsPacked) Buffer.BlockCopy(head, 0, h, 0, 32);
                else
                {
                    Encoding.ASCII.GetBytes("HAFZ", 0, 4, h, 0); Bin.Put32(h, 4, 10100); Bin.Put32(h, 8, Size & 0xffffffff); Bin.Put32(h, 12, Size >> 32);
                    Bin.Put16(h, 16, Count & 0xffff); Bin.Put16(h, 18, B / 2); Bin.Put16(h, 20, 1); Bin.Put16(h, 22, Count >> 16);
                }
                w.Write(h);
                byte[] tab = new byte[6L * Count + 2]; long z = w.Pos / 4;
                w.Write(zero); w.Align4();
                for (int i = 0; i < Count; i++)
                {
                    if (!Keep[i]) { Bin.Put32(tab, 6L * i, z); Bin.Put16(tab, 6L * i + 4, zero.Length); continue; }
                    byte[] p, c;
                    if (changed.TryGetValue(i, out c)) p = Zlib.Pack(c); else p = IsPacked ? R.Read(at[i], len[i]) : Zlib.Pack(R.Read((long)i * B, Length(i)));
                    Bin.Put32(tab, 6L * i, w.Pos / 4); Bin.Put16(tab, 6L * i + 4, p.Length);
                    w.Write(p); w.Align4(); if (job != null) job.Add(p.Length);
                }
                Bin.Put16(tab, 6L * Count, Length(Count - 1));
                w.Patch(32, tab);
                w.Finish();
            }
        }

        static bool Equal(byte[] a, byte[] b) { if (a.Length != b.Length) return false; for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false; return true; }

        /// <summary>Reads a written file back against this one.</summary>
        public void Verify(string to)
        {
            using (SearchFile t = new SearchFile(to))
            {
                if (!t.IsPacked || t.Size != Size || t.Count != Count || Bin.U16(t.R.Read(32 + 6L * Count, 2), 0) != Length(Count - 1)) throw new Fail(Name + ": read back different");
                byte[] zero = new byte[B];
                for (int i = 0; i < Count; i++)
                {
                    if (!Keep[i] && i % 997 != 0) continue;
                    if (!Equal(t.Block(i), Keep[i] ? Block(i) : zero)) throw new Fail(Name + ": read back different");
                    t.memo.Clear();
                }
            }
        }
        /// <summary>SHA-256 of the unpacked content.</summary>
        public string ContentHash()
        {
            using (System.Security.Cryptography.SHA256 h = System.Security.Cryptography.SHA256.Create())
            {
                for (int i = 0; i < Count; i++) { byte[] b = Block(i); h.TransformBlock(b, 0, b.Length, null, 0); memo.Clear(); }
                h.TransformFinalBlock(new byte[0], 0, 0);
                return BitConverter.ToString(h.Hash).Replace("-", "").ToLowerInvariant();
            }
        }
        public int Kept { get { int n = 0; foreach (bool b in Keep) if (b) n++; return n; } }
    }

    public sealed class SearchState { public int Num; public string Code, Name; }

    /// <summary>No states = all of them, nothing is cut.</summary>
    public sealed class SearchPlan
    {
        public List<string> States = new List<string>(); public bool Places = true, Addresses = true;
        public bool IsAll { get { return States.Count == 0 && Places && Addresses; } }
        public SearchPlan Copy() { SearchPlan p = new SearchPlan(); p.States.AddRange(States); p.Places = Places; p.Addresses = Addresses; return p; }
        public bool Same(SearchPlan o) { return Places == o.Places && Addresses == o.Addresses && string.Join(",", States) == string.Join(",", o.States); }
    }

    public sealed class SearchData
    {
        static readonly string[] Details = { "CommonPOI", "AddressPOI", "InterPOI", "CityPOI", "PostalCodePOI" };
        const string Root = "Data/Nation/NA/Search/", Bom = "\ufeff";
        readonly string folder; readonly List<string> info;
        public readonly List<SearchState> States = new List<SearchState>();

        public SearchData(string folder)
        {
            this.folder = folder;
            info = Lines(FS.Join(folder, "ihafs.info"));
            foreach (string l in info)
            {
                string[] f = l.Split('|'); int n;
                if (f.Length < 6 || !int.TryParse(f[0], out n) || f[1] == "~") continue;
                SearchState s = new SearchState(); s.Num = n; s.Code = f[1]; s.Name = f[5]; States.Add(s);
            }
        }

        static List<string> Lines(string p)
        {
            byte[] d = FS.ReadBytes(p); int o = d.Length >= 3 && d[0] == 0xef && d[1] == 0xbb && d[2] == 0xbf ? 3 : 0;
            return new List<string>(Encoding.UTF8.GetString(d, o, d.Length - o).Split(new string[] { "\r\n" }, StringSplitOptions.None));
        }
        /// <summary>Lines without a state stay, and those of the chosen states.</summary>
        static List<string> Filter(List<string> l, ICollection<string> codes) { return l.FindAll(delegate (string x) { string[] f = x.Split('|'); return f.Length < 6 || codes.Contains(f[1]); }); }

        string PathOf(string stem)
        {
            foreach (string e in new string[] { ".ihafsz", ".ihafs" }) { string p = FS.Join(folder, stem + e); if (FS.IsFile(p)) return p; }
            throw new Fail("search file " + stem + " is missing");
        }
        long IndexSize(string c) { try { return FS.Size(PathOf("NA_" + c + "_LE")); } catch (Fail) { return 0; } }

        /// <summary>Which files of the folder go along unchanged.</summary>
        public bool Plain(string file, ICollection<string> codes)
        {
            if (file.EndsWith(".info", StringComparison.Ordinal)) return false;
            string stem = file.Split('.')[0];
            if (Array.IndexOf(Details, stem) >= 0 || stem == "NA_ALL_LE") return false;
            string code = null;
            foreach (SearchState s in States) if (stem.StartsWith("NA_" + s.Code + "_", StringComparison.Ordinal) && (code == null || s.Code.Length > code.Length)) code = s.Code;
            if (code == null) return true;
            return codes.Contains(code) && (stem != "NA_" + code + "_LE" || file.IndexOf(".ihafs", StringComparison.Ordinal) < 0);
        }

        List<string> Codes(SearchPlan p) { if (p.States.Count > 0) return p.States; List<string> o = new List<string>(); foreach (SearchState s in States) o.Add(s.Code); return o; }

        /// <summary>Approximate bytes of the result, for the size shown while choosing. Measured on the 2023 map; the real files are built when the card is.</summary>
        public long Estimate(SearchPlan p)
        {
            HashSet<string> codes = new HashSet<string>(Codes(p)); long n = 0, i = 0, all = 0;
            foreach (string f in FS.ListDirOrEmpty(folder))
                if (Catalog.Shared.PartOf(Root + f).Id == "search") { long z = FS.Size(FS.Join(folder, f)); all += z; if (Plain(f, codes)) n += z; }
            if (p.IsAll) return all;
            foreach (string c in codes) i += IndexSize(c);
            // measured on 1, 7 and all 97 states: states share more and more of the names
            double k = Scale();
            n += (long)(52e6 * k) + (p.Places ? Math.Min((long)(113e6 * k) + i * 2, (long)(230e6 * k) + i) : 0) + (p.Addresses ? Math.Min((long)(30e6 * k) + i * 28 / 10, (long)(230e6 * k) + i * 21 / 10) : 0);
            return Math.Min(n, all);
        }

        /// <summary>This map against the measured one: the unpacked size of the places, which trimming does not change.</summary>
        double Scale()
        {
            try
            {
                using (Reader r = new Reader(PathOf("CommonPOI")))
                {
                    byte[] h = r.Read(0, 16); long size = h[0] == 'H' && h[1] == 'A' && h[2] == 'F' && h[3] == 'Z' ? BitConverter.ToInt64(h, 8) : r.Size;
                    return Math.Min(4, size / 936301854.0);
                }
            }
            catch (Exception) { return 1; }
        }

        public void Build(SearchPlan plan, string to, Job job)
        {
            List<string> codes = Codes(plan); Dictionary<string, int> num = new Dictionary<string, int>();
            foreach (SearchState s in States) num[s.Code] = s.Num;
            foreach (string c in codes) if (!num.ContainsKey(c)) throw new Fail("a chosen state is not on this card");
            if (codes.Count == 0) throw new Fail("a chosen state is not on this card");
            FS.Mkdirs(to);
            Dictionary<string, SearchFile> F = new Dictionary<string, SearchFile>();
            try
            {
                foreach (string d in Details) { SearchFile f = new SearchFile(PathOf(d)); F[d] = f; f.FindNames(); }
                Dictionary<string, SearchFile.Table> W = new Dictionary<string, SearchFile.Table>();
                foreach (string[] k in new string[][] { new string[] { "CommonPOI", "PINR" }, new string[] { "AddressPOI", "PIST" }, new string[] { "InterPOI", "PIIT" }, new string[] { "CityPOI", "PICT" } })
                {
                    SearchFile.Table t = F[k[0]].Find(k[1]);
                    if (t == null || t.Items.Count < (k[1] == "PIST" || k[1] == "PIIT" ? 2 : 1) || t.Items[0].V.Length < 6) throw new Fail(F[k[0]].Name + ": a layout the app does not know");
                    W[k[0]] = t;
                }
                long total = 0; foreach (string c in codes) total += IndexSize(c);
                if (job != null) job.Step("Collecting places and addresses", total);
                HashSet<string> off = new HashSet<string>();
                if (!plan.Places) { off.Add("DSRC"); off.Add("DSTL"); }
                if (!plan.Addresses) { off.Add("DSRT"); off.Add("DSIT"); }
                foreach (string c in codes)
                {
                    using (SearchFile ix = new SearchFile(PathOf("NA_" + c + "_LE")))
                    {
                        Collect(ix, F, W, num[c], off, job);
                        string o = FS.Join(to, "NA_" + c + "_LE.ihafsz");
                        if (off.Count == 0 && ix.IsPacked) Files.Copy(ix.R.Path, o, 0, null);
                        else { ix.Keep.SetAll(true); ix.Empty(off); ix.Write(o, null); ix.Verify(o); }
                        if (job != null) job.Add(ix.R.Size);
                    }
                }
                // "around me" and the exits of motorways lie between the names and the records of the places, the zip search behind the names: kept whole
                SearchFile C = F["CommonPOI"], P = F["PostalCodePOI"];
                C.KeepFrame();
                if (plan.Places) C.Mark(C.NameEnd, W["CommonPOI"].Items[0].V[5] - C.NameEnd); else C.Empty(new string[] { "DSAR", "DSHW" });
                P.Mark(P.NameEnd, P.Size - P.NameEnd);
                if (P.Tables.Count == 0 || P.Tables[0].Items.Count == 0 || P.Tables[0].Items[0].V.Length < 17) throw new Fail("PostalCodePOI: no table");
                long[] zt = P.Tables[0].Items[0].V; byte[] zips = P.Read(zt[16], zt[15]);
                for (int i = 12; i < zips.Length - 3; i += 16) P.KeepName(Bin.U32(zips, i));
                foreach (string d in Details) if (d != "CommonPOI") F[d].KeepFrame();
                // the search over all states at once stays blank: its finds would point into what is blank here
                SearchFile all = new SearchFile(PathOf("NA_ALL_LE")); F["NA_ALL_LE"] = all;
                all.Mark(0, Math.Min(all.Size, 1 << 20)); all.Mark(all.Size - 1, 1);

                total = 0; foreach (SearchFile f in F.Values) total += f.Kept * 2600L;
                if (job != null) job.Step("Writing the search files", total);
                foreach (KeyValuePair<string, SearchFile> f in F) { string o = FS.Join(to, f.Key + ".ihafsz"); f.Value.Write(o, job); f.Value.Verify(o); }

                string L = string.Join("\r\n", Filter(info, codes));
                List<string> names = new List<string>(Details); names.Add("NA_ALL_LE"); foreach (string c in codes) names.Add("NA_" + c + "_LE");
                foreach (string n in names) L = L.Replace("|" + n + ".ihafs|", "|" + n + ".ihafsz|");
                Files.WriteText(FS.Join(to, "ihafs.info"), Bom + L);
                foreach (string n in FS.ListDir(folder))
                    if (n.EndsWith(".info", StringComparison.Ordinal) && n != "ihafs.info" && !n.StartsWith("."))
                        Files.WriteText(FS.Join(to, n), Bom + string.Join("\r\n", Filter(Lines(FS.Join(folder, n)), codes)));
            }
            finally { foreach (SearchFile f in F.Values) f.Dispose(); }
        }

        // the fields of a place, in the order of the bits that say which are there: size, and whether it is a name (-1: a length and that many bytes)
        static readonly int[] FieldSize = { -1, 4, 4, 4, 2, 4, 4, 1, 1, 4 };
        static readonly bool[] FieldName = { false, true, true, true, false, false, false, false, false, true };

        static void Collect(SearchFile ix, Dictionary<string, SearchFile> F, Dictionary<string, SearchFile.Table> W, int num, HashSet<string> off, Job job)
        {
            SearchFile C = F["CommonPOI"], A = F["AddressPOI"], I = F["InterPOI"], T = F["CityPOI"];
            long c0 = W["CommonPOI"].Items[0].V[5], a0 = W["AddressPOI"].Items[0].V[5], a1 = W["AddressPOI"].Items[1].V[5], i0 = W["InterPOI"].Items[0].V[5], i1 = W["InterPOI"].Items[1].V[5], t0 = W["CityPOI"].Items[0].V[5];
            foreach (SearchFile.Table t in ix.Tables)
            {
                string K = t.Kind; bool place = K == "DSRC" || K == "DSTL";
                if (!(place || K == "DSRT" || K == "DSIT" || K == "DSCT") || off.Contains(K)) continue;
                if (t.Items.Count == 0 || t.Items[0].V.Length < 18) throw new Fail(ix.Name + ": a table the app does not know");
                long size = t.Items[0].V[15], step = t.Items[0].V[17];
                if (size == 0) continue;
                if (step != (place ? 22 : 8)) throw new Fail(ix.Name + ": matches of an unknown size");
                byte[] buf = ix.Read(t.Items[0].V[16], size); HashSet<long> seen = new HashSet<long>();
                for (long q = 0; q + step <= size; q += step)
                {
                    long r = Bin.U32(buf, q), nm = Bin.U32(buf, q + 4);
                    if (q % (step << 14) == 0 && job != null) job.Add(0);
                    if (place)
                    {
                        C.KeepName(nm);
                        if (!seen.Add(r)) continue;
                        long a = c0 + 2 * r; int n = (int)Math.Min(320, C.Size - a); byte[] b = C.Read(a, n); C.Mark(a, n);
                        for (int i = 0; i < 8; i++) if (b[i] != buf[q + 8 + i]) throw new Fail(ix.Name + ": a place is not where the index says");
                        int fl = Bin.U16(b, 12), p = 14;
                        for (int i = 0; i < FieldSize.Length; i++)
                        {
                            if ((fl >> i & 1) == 0) continue;
                            if (FieldSize[i] < 0) { p += 1 + b[p]; continue; }
                            if (FieldName[i]) C.KeepName(Bin.U32(b, p));
                            p += FieldSize[i];
                        }
                    }
                    else if (K == "DSRT")
                    {
                        A.KeepName(nm);
                        if (!seen.Add(r)) continue;
                        long a = a0 + 2 * r; int g = Bin.U16(A.Read(a, 18), 16); byte[] b = A.Read(a, 18 + 12 * g); A.Mark(a, b.Length);
                        if (Bin.U32(b, 8) / 1000000 != num) throw new Fail(ix.Name + ": a street of another state");
                        A.KeepName(Bin.U32(b, 12));
                        for (int j = 0; j < g; j++)
                        {
                            int o = 18 + 12 * j; long fs = Bin.U32(b, o + 4);
                            A.KeepName(Bin.U32(b, o));
                            if (fs != 0xffffffff) A.Mark(a1 + 2 * fs, Math.Max(1, Bin.U16(b, o + 8) * 2));
                        }
                    }
                    else if (K == "DSIT")
                    {
                        I.KeepName(nm);
                        if (!seen.Add(r)) continue;
                        long a = i0 + 2 * r; byte[] b = I.Read(a, 12); I.Mark(a, 12); I.KeepName(Bin.U32(b, 0));
                        long o = i1 + 2 * Bin.U32(b, 4); int sz = Bin.U16(b, 8) * 2, ct = Bin.U16(b, 10); I.Mark(o, Math.Max(1, sz));
                        byte[] d = I.Read(o, Math.Min(Math.Max(12, sz), I.Size - o));
                        for (int j = 0; j < Math.Min(ct, d.Length / 12); j++) I.KeepName(Bin.U32(d, 12 * j + 8));
                    }
                    else
                    {
                        T.KeepName(nm);
                        long a = t0 + 2 * r; byte[] b = T.Read(a, 16); T.Mark(a, 16); T.KeepName(Bin.U32(b, 12));
                    }
                }
            }
        }
    }
}

// The road map VIT_NA.hafp, 01 .. 08: reading its index and roads, and cutting it down to an area. (mac: RoadMap.swift)
// Eight zoom levels; level -> blocks -> tiles; a tile is a run of [u32 length][zlib]. The levels 0 to 4 (the far zooms) always stay whole.
// A block without a tile in the area gets the "no data" mark the original uses; a tile outside it points to one shared blank tile.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace G80Trim
{
    public static class Bin
    {
        public static int U16(byte[] b, long o) { return b[o] | b[o + 1] << 8; }
        public static long U32(byte[] b, long o) { return (uint)(b[o] | b[o + 1] << 8 | b[o + 2] << 16 | b[o + 3] << 24); }
        public static int I32(byte[] b, long o) { return b[o] | b[o + 1] << 8 | b[o + 2] << 16 | b[o + 3] << 24; }
        public static void Put16(byte[] b, long o, int v) { b[o] = (byte)v; b[o + 1] = (byte)(v >> 8); }
        public static void Put32(byte[] b, long o, long v) { for (int i = 0; i < 4; i++) b[o + i] = (byte)(v >> 8 * i); }
        public static bool Starts(byte[] b, int o, string s) { if (o + s.Length > b.Length) return false; for (int i = 0; i < s.Length; i++) if (b[o + i] != s[i]) return false; return true; }
    }

    public static class Zlib
    {
        /// <summary>One zlib stream from place o on; at most max bytes come out.</summary>
        public static byte[] Unpack(byte[] b, int o, int max)
        {
            if (b.Length - o < 6) throw new Fail("packed data too short");
            byte[] r = new byte[max]; int n = 0;
            try
            {
                using (DeflateStream s = new DeflateStream(new MemoryStream(b, o + 2, b.Length - o - 2), CompressionMode.Decompress))
                { int k; while (n < max && (k = s.Read(r, n, max - n)) > 0) n += k; }
            }
            catch (InvalidDataException) { throw new Fail("damaged packed data"); }
            if (n == 0) throw new Fail("damaged packed data");
            if (n < max) Array.Resize(ref r, n);
            return r;
        }
        public static byte[] Pack(byte[] b)
        {
            using (MemoryStream m = new MemoryStream())
            {
                m.WriteByte(0x78); m.WriteByte(0xDA);
                using (DeflateStream s = new DeflateStream(m, CompressionLevel.Optimal, true)) s.Write(b, 0, b.Length);
                int s1 = 1, s2 = 0;
                foreach (byte x in b) { s1 = (s1 + x) % 65521; s2 = (s2 + s1) % 65521; }
                m.WriteByte((byte)(s2 >> 8)); m.WriteByte((byte)s2); m.WriteByte((byte)(s1 >> 8)); m.WriteByte((byte)s1);
                return m.ToArray();
            }
        }
    }

    public struct Tile { public int X, Y, File; public Box Area; public long Off, Word; public int Size { get { return (int)(Word & 0xffffff); } } }
    public sealed class Road { public int Cls; public double[] X, Y; }

    public sealed class RoadMap : IDisposable
    {
        public sealed class Level { public int[] N; public int NormX, NormY; public int Off; }
        public sealed class Block { public int X, Y, File, Size, Entry; public Box Area; public long Off; }
        public static bool IsCut(int l) { return l >= 5; }

        public readonly string Folder, DataVersion, Date;
        public readonly byte[] Head;
        readonly byte[] table; readonly long tableAt;
        readonly Box area; readonly Level[] levels = new Level[8]; readonly Dictionary<int, int> roadFlags = new Dictionary<int, int>();
        readonly List<Reader> files = new List<Reader>();
        readonly int orgdir, ext, bsw, bw;
        public readonly List<Block>[] Blocks = new List<Block>[8];
        const string Unknown = "this road map has a layout the app does not know";

        static string Txt(byte[] h, int o) { int n = 0; while (n < 48 && h[o + n] != 0) n++; return Encoding.ASCII.GetString(h, o, n); }
        public static string FileName(int i) { return i == 0 ? "VIT_NA.hafp" : "VIT_NA.hafp" + i.ToString("00", CultureInfo.InvariantCulture); }

        public RoadMap(string folder)
        {
            Folder = folder;
            try
            {
                Reader f = new Reader(FS.Join(folder, FileName(0)));
                files.Add(f);
                byte[] h = f.Read(0, 0x240);
                if (!Txt(h, 0).StartsWith("FORMAT_VERSION_", StringComparison.Ordinal) || Bin.U32(h, 0x70) != 0) throw new Fail(Unknown);
                if (Txt(h, 0).Substring(15).Split('.').Length != 3) throw new Fail("this road map has no version the app can read");
                DataVersion = Txt(h, 0x40).Replace("DATA_VERSION_", "");
                string[] dv = DataVersion.Split('.');
                Date = string.Join("-", dv, 0, Math.Min(3, dv.Length));
                area = new Box(Bin.I32(h, 0x80), Bin.I32(h, 0x84), Bin.I32(h, 0x88), Bin.I32(h, 0x8c));
                int flags = Bin.U16(h, 0x94);
                orgdir = flags >> 12 & 1; ext = flags >> 13 & 1;
                int count = Bin.U16(h, 0xa2) + 1;
                if (count > 100) throw new Fail(Unknown);
                for (int i = 1; i < Math.Max(1, count); i++) files.Add(new Reader(FS.Join(folder, FileName(i))));
                tableAt = Bin.U32(h, 0x200) * 4;
                byte[] t = f.Read(tableAt, Bin.U16(h, 0x204) * 2);
                table = t; Head = f.Read(0, tableAt + t.Length);
                bsw = Bin.U16(t, 4) * 2; bw = Bin.U16(t, 6) * 2;
                int found = 0;
                for (int i = 0; i < Bin.U16(t, 8); i++)
                {
                    int o = 12 + i * 20;
                    if (o + 20 > t.Length) throw new Fail("damaged list of zoom levels");
                    int l = Bin.U16(t, o) >> 11;
                    if (l > 7) throw new Fail("this road map has zoom levels the app does not know");
                    Level v = new Level(); v.N = new int[6];
                    for (int k = 0; k < 6; k++) v.N[k] = t[o + 2 + k] + 1;
                    v.NormX = Bin.U16(t, o + 10); v.NormY = Bin.U16(t, o + 12); v.Off = Bin.U16(t, o + 18) * 2;
                    if (levels[l] == null) found++;
                    levels[l] = v;
                }
                if (found != 8 || bsw < 10 || bw < 6) throw new Fail("this road map has zoom levels the app does not know");
                int p = 0x102;
                for (int i = 0; i < (Bin.U16(h, 0x100) & 0xff) && p + 2 <= 0x200; i++)
                {
                    int w = Bin.U16(h, p); p += 2;
                    for (int k = 0; k < (w & 0xff) && p + 2 <= 0x200; k++) { int x = Bin.U16(h, p); p += 2; if (w >> 8 == 1) roadFlags[x >> 8] = x & 0xff; }
                }
                for (int l = 0; l < 8; l++) Blocks[l] = ReadBlocks(l);
            }
            catch (Exception) { Dispose(); throw; }
        }

        public void Dispose() { foreach (Reader r in files) r.Dispose(); }

        List<Block> ReadBlocks(int l)
        {
            Level L = levels[l]; int[] n = L.N; byte[] t = table;
            int w = (area.X1 - area.X0) / (n[0] * n[2]), h = (area.Y1 - area.Y0) / (n[1] * n[3]);
            List<Block> o = new List<Block>();
            for (int bs = 0; bs < n[0] * n[1]; bs++)
            {
                int r = L.Off + bs * bsw;
                if (r + 10 > t.Length) throw new Fail("damaged list of map blocks");
                int file = Bin.U16(t, r + 2), size = Bin.U16(t, r + 8); long off = Bin.U32(t, r + 4);
                if (size < 3 || off == 0xffffffff) continue;
                for (int b = 0; b < n[2] * n[3]; b++)
                {
                    long q = off * 2 + b * bw;
                    if (q + 6 > t.Length || file >= files.Count) throw new Fail("damaged list of map blocks");
                    long at = Bin.U32(t, q); int s = Bin.U16(t, q + 4);
                    if (s < 3 || at == 0xffffffff) continue;
                    if (s * 2 < 4 + n[4] * n[5] * 8) throw new Fail("damaged map block");
                    Block k = new Block();
                    k.X = bs % n[0] * n[2] + b % n[2]; k.Y = bs / n[0] * n[3] + b / n[2];
                    k.Area = new Box(area.X0 + k.X * w, area.Y0 + k.Y * h, area.X0 + (k.X + 1) * w, area.Y0 + (k.Y + 1) * h);
                    k.File = file; k.Off = at * 2; k.Size = s * 2; k.Entry = (int)q;
                    o.Add(k);
                }
            }
            return o;
        }

        byte[] BlockTable(Block b) { return files[0].Read(b.Off, b.Size); }

        static Box Part(Block b, int[] n, int x, int y)
        {
            int w = (b.Area.X1 - b.Area.X0) / n[4], h = (b.Area.Y1 - b.Area.Y0) / n[5];
            return new Box(b.Area.X0 + x * w, b.Area.Y0 + y * h, b.Area.X0 + (x + 1) * w, b.Area.Y0 + (y + 1) * h);
        }

        List<Tile> Tiles(int l, Block b, byte[] t)
        {
            int[] n = levels[l].N; List<Tile> o = new List<Tile>(n[4] * n[5]);
            for (int i = 0; i < n[4] * n[5]; i++)
            {
                long off = Bin.U32(t, 4 + i * 8), word = Bin.U32(t, 8 + i * 8);
                if (off == 0xffffffff || word == 0) continue;
                int x = i % n[4], y = i / n[4];
                Tile k = new Tile(); k.X = b.X * n[4] + x; k.Y = b.Y * n[5] + y; k.Area = Part(b, n, x, y); k.File = b.File; k.Off = off * 2; k.Word = word;
                o.Add(k);
            }
            return o;
        }

        byte[] Packed(Tile t) { return files[t.File].Read(t.Off, t.Size); }

        byte[] Unpacked(Tile t)
        {
            byte[] d = Packed(t);
            int how = (int)(t.Word >> 24 & 3);
            if (how == 0) return d;
            if (how != 1) throw new Fail("a map tile is packed in a way the app does not know");
            if (d.Length < 10) return new byte[0];
            long n = Bin.U32(d, 0);
            return n == 0 || n > 1 << 24 ? new byte[0] : Zlib.Unpack(d, 4, (int)n);
        }

        // ---- size and shape of an area

        public sealed class Plan { public long Bytes; public int Tiles; public List<Box> Kept = new List<Box>(); }
        sealed class Row { public int[] Sizes; public long Sum; public int Count; }
        List<Row>[] index; long farBytes;

        /// <summary>Sizes per tile, read once from the card (44 MB of tables), so that every later question is quick.</summary>
        void LoadIndex()
        {
            if (index != null) return;
            List<Row>[] ix = new List<Row>[8]; long far = Head.Length + files.Count * 48L;
            for (int l = 0; l < 8; l++)
            {
                ix[l] = new List<Row>(); int[] n = levels[l].N;
                foreach (Block b in Blocks[l])
                {
                    byte[] t = BlockTable(b); Row r = new Row(); r.Sizes = new int[n[4] * n[5]];
                    for (int i = 0; i < r.Sizes.Length; i++)
                    {
                        long off = Bin.U32(t, 4 + i * 8); int k = (int)(Bin.U32(t, 8 + i * 8) & 0xffffff);
                        if (off == 0xffffffff || k < 64) continue;      // blank tiles share a few bytes
                        int a = (k + 3) & ~3; r.Sizes[i] = a; r.Sum += a; r.Count++;
                    }
                    if (!IsCut(l)) far += r.Sum + b.Size;
                    ix[l].Add(r);
                }
            }
            farBytes = far; index = ix;
        }

        /// <summary>Bytes and outline of what stays. Exact but for a few bytes of filling.</summary>
        public Plan Measure(Region region)
        {
            LoadIndex();
            bool all = region.IsEmpty; AreaHit hit = new AreaHit(region.Shapes());
            Plan p = new Plan(); p.Bytes = farBytes;
            for (int l = 5; l < 8; l++)
            {
                int[] n = levels[l].N;
                for (int i = 0; i < Blocks[l].Count; i++)
                {
                    Block b = Blocks[l][i]; Row ix = index[l][i]; AreaHit h = null;
                    Area kind = all ? Area.All : hit.Narrowed(b.Area, out h);
                    if (kind == Area.None) continue;
                    if (kind == Area.All) { p.Bytes += ix.Sum + b.Size; if (l == 7) { p.Tiles += ix.Count; if (ix.Count > 0) p.Kept.Add(b.Area); } continue; }
                    p.Bytes += b.Size;
                    for (int y = 0; y < n[5]; y++)
                    {
                        int from = -1;
                        for (int x = 0; x <= n[4]; x++)
                        {
                            if (x < n[4] && h.Hit(Part(b, n, x, y)))
                            {
                                int z = ix.Sizes[y * n[4] + x]; p.Bytes += z;
                                if (l == 7) { if (z > 0) p.Tiles++; if (from < 0) from = x; }
                            }
                            else if (from >= 0) { Box q = Part(b, n, from, y), e = Part(b, n, x - 1, y); p.Kept.Add(new Box(q.X0, q.Y0, e.X1, q.Y1)); from = -1; }
                        }
                    }
                }
            }
            return p;
        }

        // ---- cutting

        public void Trim(Region region, string outFolder, Job job)
        {
            byte[] blank = files[files.Count > 1 ? 1 : 0].Read(0, 48); const long blankWord = 21 | 1 << 24;
            if (files.Count < 2 || Bin.U32(blank, 0) >= 4096) throw new Fail("no blank tile where it should be");
            AreaHit hit = new AreaHit(region.Shapes());
            byte[] h = (byte[])Head.Clone(); List<long> pos = new List<long>(); Dictionary<long, long> small = new Dictionary<long, long>();
            FS.Mkdirs(outFolder);
            List<Writer> fo = new List<Writer>();
            try
            {
                for (int i = 0; i < files.Count; i++) fo.Add(new Writer(FS.Join(outFolder, FileName(i))));
                fo[0].Write(Head);
                foreach (Writer f in fo) { f.Align4(); pos.Add(f.Pos); f.Write(blank); }
                for (int l = 0; l < 8; l++)
                {
                    int[] n = levels[l].N;
                    foreach (Block b in Blocks[l])
                    {
                        AreaHit s = null;
                        Area kind = IsCut(l) ? hit.Narrowed(b.Area, out s) : Area.All;
                        if (kind == Area.None) { Bin.Put32(h, tableAt + b.Entry, 0xffffffff); Bin.Put16(h, tableAt + b.Entry + 4, 2); continue; }
                        byte[] t = BlockTable(b);
                        foreach (Tile tile in Tiles(l, b, t))
                        {
                            int k = 4 + (tile.Y % n[5] * n[4] + tile.X % n[4]) * 8;
                            if (kind == Area.Some && !s.Hit(tile.Area)) { Bin.Put32(t, k, pos[tile.File] / 2); Bin.Put32(t, k + 4, blankWord); continue; }
                            long key = (long)tile.File << 40 | tile.Off, at;
                            if (tile.Size < 64 && small.TryGetValue(key, out at)) { Bin.Put32(t, k, at); continue; }
                            Writer f = fo[tile.File];
                            f.Align4(); at = f.Pos / 2;
                            if (tile.Size < 64) small[key] = at;
                            f.Write(Packed(tile)); if (job != null) job.Add(tile.Size);
                            Bin.Put32(t, k, at);
                        }
                        fo[0].Align4();
                        Bin.Put32(h, tableAt + b.Entry, fo[0].Pos / 2);
                        fo[0].Write(t);
                    }
                }
                foreach (Writer f in fo) f.Align4();
                fo[0].Patch(0, h);
                foreach (Writer f in fo) f.Finish();
            }
            finally { foreach (Writer f in fo) f.Dispose(); }
        }

        static bool Equal(byte[] a, byte[] b, int n) { if (a.Length < n || b.Length < n) return false; for (int i = 0; i < n; i++) if (a[i] != b[i]) return false; return true; }

        /// <summary>Reads a cut map back: every kept tile is byte for byte the original, every other one is blank. Returns the number of kept tiles.</summary>
        public static int Verify(string outFolder, RoadMap src, Region region, Job job)
        {
            using (RoadMap b = new RoadMap(outFolder))
            {
                AreaHit hit = new AreaHit(region.Shapes());
                if (!Equal(b.Head, src.Head, 256)) throw new Fail("the cut map has another head");
                int count = 0;
                for (int l = 0; l < 8; l++)
                {
                    Dictionary<int, Block> now = new Dictionary<int, Block>();
                    foreach (Block x in b.Blocks[l]) now[x.Entry] = x;
                    foreach (Block x in src.Blocks[l])
                    {
                        AreaHit h = null; Block y;
                        Area kind = IsCut(l) ? hit.Narrowed(x.Area, out h) : Area.All;
                        bool there = now.TryGetValue(x.Entry, out y);
                        if (kind == Area.None) { if (there) throw new Fail("a block outside the area is still there"); continue; }
                        if (!there) throw new Fail("a map block is missing");
                        List<Tile> s = src.Tiles(l, x, src.BlockTable(x)), t = b.Tiles(l, y, b.BlockTable(y));
                        if (s.Count != t.Count) throw new Fail("a map block has another number of tiles");
                        for (int i = 0; i < s.Count; i++)
                        {
                            Tile p = s[i], q = t[i];
                            if (kind == Area.Some && !h.Hit(p.Area)) { if (q.Size != 21) throw new Fail("a tile outside the area is not blank"); continue; }
                            if (p.Word != q.Word || p.X != q.X || p.Y != q.Y || !Equal(src.Packed(p), b.Packed(q), p.Size)) throw new Fail("a map tile differs from the original");
                            count++; if (job != null) job.Add(p.Size);
                        }
                    }
                }
                return count;
            }
        }

        // ---- roads, for the picker

        static int Bits(int v) { int n = 0; while (v != 0) { n += v & 1; v >>= 1; } return n; }

        /// <summary>Main roads of one tile. Only shape and class are read; a tile that looks wrong gives no roads.</summary>
        public List<Road> Roads(Tile tile, int level)
        {
            List<Road> o = new List<Road>();
            if (tile.Size < 64) return o;
            byte[] d;
            try { d = Unpacked(tile); } catch (Fail) { return o; }
            if (d.Length <= 16 || d[7] == 0xff) return o;
            long w = Bin.U32(d, 0); int r = d[7] * 2, end = d.Length;
            if ((w >> 13 & 3) == 1 || (w >> 13 & 3) == 2 || r + 20 > end) return o;
            int fl; roadFlags.TryGetValue(level, out fl);
            int h = Bin.U16(d, r), org = fl >> 4 & 1; bool c3 = (fl >> 6 & 1) == 1;
            double sx = (double)(tile.Area.X1 - tile.Area.X0) / levels[level].NormX, sy = (double)(tile.Area.Y1 - tile.Area.Y0) / levels[level].NormY;
            int q = r + 2;
            if ((h & 0x8000) == 0) q += 4;
            if ((h & 0x4000) == 0) q += 6;
            if ((h & 0x100) != 0) q += 6;
            if ((h & 0x200) != 0) q += 6;
            for (int c = 0; c < (h >> 10 & 15); c++)
            {
                if (q + c * 6 + 6 > end) return o;
                long at = Bin.U32(d, q + c * 6); int cnt = Bin.U16(d, q + c * 6 + 4) & 0x1fff;
                if (at == 0xffffffff || cnt == 0) continue;
                long m = r + at * 2 + 2;
                if (m > end) return o;
                int cw = Bin.U16(d, m - 2);
                for (int i = 0; i < cnt; i++)
                {
                    if (m + 16 > end) return o;
                    long w0 = Bin.U32(d, m); int a1 = Bin.U16(d, m + 4), a = Bin.U16(d, m + 8);
                    long p = m + 10; int a2 = 0, a3 = 0, ri = 0;
                    if ((a & 1) != 0) { a2 = Bin.U16(d, p); p += 2; }
                    if ((a2 & 1) != 0) { a3 = Bin.U16(d, p); p += 2; }
                    if ((a2 & 2) != 0) ri = Bin.U16(d, p);
                    int darc = (a & 0x10) == 0 ? 0 : a2 != 0 ? (a2 >> 7 & 7) + 1 : 1;
                    int st = (a & 8) == 0 ? 0 : a2 == 0 ? 1 : ri != 0 ? (ri >> 2 & 15) + 1 : (a2 >> 10 & 3) + 1;
                    int sts = (a & 8) == 0 ? 0 : (a2 & 8) != 0 ? 2 : 1;
                    int sz = 6 + darc * 8 + ((cw & 4) != 0 ? 0 : 4);
                    sz += (cw & 2) != 0 ? 0 : (cw & 0x10) != 0 ? 8 : 4;
                    sz += ((cw & 1) != 0 ? 0 : 2) + ((a1 & 0x8000) != 0 ? 0 : 2) + st * 2 * (sts + 1);
                    sz += 4 * org + (a >> 6 & 1) * 4 + (a >> 2 & 1) * 2 + (cw >> 8 & 1) * 2 + (cw >> 9 & 1) * 2 + Bits(a3 & 7) * 2;
                    sz += 2 * (org & orgdir) + 2 * (a3 >> 3 & 1) + 2 * (a3 >> 4 & 1) + 4 * (org & ext);
                    long s = m + (w0 & 0x3f) * 2;
                    for (int k = 0; k < (w0 >> 6 & 0xff); k++)
                    {
                        if (s + 6 > end) return o;
                        int np = (int)(Bin.U32(d, s) & 0x3ff); long v = s + Bin.U16(d, s + 4);
                        if (v + np * (c3 ? 3 : 4) > end) return o;
                        Road e = new Road(); e.Cls = a >> 12; e.X = new double[np]; e.Y = new double[np];
                        for (int j = 0; j < np; j++)
                        {
                            int x, y;
                            if (c3) { int z = d[v] | d[v + 1] << 8 | d[v + 2] << 16; x = z & 0xfff; y = z >> 12; v += 3; } else { x = Bin.U16(d, v); y = Bin.U16(d, v + 2); v += 4; }
                            e.X[j] = tile.Area.X0 + x * sx; e.Y[j] = tile.Area.Y0 + y * sy;
                        }
                        if (np > 1) o.Add(e);
                        s += sz;
                    }
                    if (w0 >> 14 == 0) return o;
                    m += (w0 >> 14) * 2;
                }
            }
            return o;
        }

        /// <summary>Tiles of one level that touch a box.</summary>
        public List<Tile> TilesIn(int l, Box view)
        {
            List<Tile> o = new List<Tile>();
            foreach (Block b in Blocks[l])
            {
                if (!b.Area.Touches(view)) continue;
                foreach (Tile t in Tiles(l, b, BlockTable(b))) if (t.Area.Touches(view)) o.Add(t);
            }
            return o;
        }
    }
}

// Files, hashes, bytes and the shared catalog. Nothing here knows what a map is. (mac: Base.swift)
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace G80Trim
{
    public class Fail : Exception { public Fail(string m) : base(m) { } }

    /// <summary>The person pressed Cancel.</summary>
    public sealed class Cancelled : Fail { public Cancelled() : base("Cancelled") { } }

    public static class Text
    {
        public static string Bytes(long n)
        {
            double d = n;
            if (d >= 999.5e6) return (d / 1e9).ToString("0.0", CultureInfo.InvariantCulture) + " GB";
            if (d >= 999.5e3) return (d / 1e6).ToString("0", CultureInfo.InvariantCulture) + " MB";
            return n == 0 ? "0" : Math.Max(1, d / 1e3).ToString("0", CultureInfo.InvariantCulture) + " kB";
        }
    }

    public sealed class Entry { public string Path; public long Size, Time; }

    public static class FS
    {
        public static bool IsDir(string p) { return !string.IsNullOrEmpty(p) && Directory.Exists(p); }
        public static bool IsFile(string p) { return !string.IsNullOrEmpty(p) && File.Exists(p); }
        public static bool Exists(string p) { return IsFile(p) || IsDir(p); }
        public static long Size(string p) { try { return IsFile(p) ? new FileInfo(p).Length : 0; } catch (IOException) { return 0; } }
        public static List<string> ListDir(string p)
        {
            List<string> o = new List<string>();
            foreach (string s in Directory.GetFileSystemEntries(p)) o.Add(BaseName(s));
            return o;
        }
        public static List<string> ListDirOrEmpty(string p) { try { return IsDir(p) ? ListDir(p) : new List<string>(); } catch (Exception) { return new List<string>(); } }
        /// <summary>Parts may hold "/", as the paths in lists and backups do.</summary>
        public static string Join(params string[] parts)
        {
            string s = parts[0];
            for (int i = 1; i < parts.Length; i++) s = (s.EndsWith("\\") || s.EndsWith("/") ? s : s + "\\") + parts[i].Replace('/', '\\');
            return s;
        }
        public static string DirName(string p) { return Path.GetDirectoryName(p); }
        public static string BaseName(string p) { string s = p.TrimEnd('\\', '/'); return s.Substring(s.LastIndexOfAny(new char[] { '\\', '/' }) + 1); }
        public static void Mkdirs(string p) { if (!string.IsNullOrEmpty(p)) Directory.CreateDirectory(p); }
        public static void Remove(string p)
        {
            if (IsFile(p))
            {
                FileAttributes a = File.GetAttributes(p);
                if ((a & FileAttributes.ReadOnly) != 0) File.SetAttributes(p, a & ~FileAttributes.ReadOnly);
                File.Delete(p);
            }
            else if (IsDir(p))
            {
                foreach (string f in Directory.GetFiles(p)) Remove(f);
                foreach (string d in Directory.GetDirectories(p)) Remove(d);
                // a virus scanner or Explorer may hold the empty folder for a moment
                for (int i = 0; ; i++) { try { Directory.Delete(p); return; } catch (IOException) { if (i > 20) throw; Thread.Sleep(100); } }
            }
        }
        public static void TryRemove(string p) { try { Remove(p); } catch (Exception) { } }
        public static void Rename(string a, string b)
        {
            for (int i = 0; ; i++) { try { if (IsDir(a)) Directory.Move(a, b); else File.Move(a, b); return; } catch (IOException) { if (i > 30) throw; Thread.Sleep(200); } catch (UnauthorizedAccessException) { if (i > 30) throw; Thread.Sleep(200); } }
        }
        public static byte[] ReadBytes(string p) { return File.ReadAllBytes(p); }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool GetDiskFreeSpaceExW(string dir, out ulong avail, out ulong total, out ulong free);
        /// <summary>{ total, free for this person }</summary>
        public static long[] DiskUsage(string p)
        {
            string d = p;
            while (!string.IsNullOrEmpty(d) && !IsDir(d)) d = DirName(d);
            ulong a, t, f;
            if (string.IsNullOrEmpty(d) || !GetDiskFreeSpaceExW(d.EndsWith("\\") ? d : d + "\\", out a, out t, out f)) return new long[] { 0, 0 };
            return new long[] { (long)t, (long)a };
        }
        /// <summary>"fat32", "exfat", "ntfs" ...</summary>
        public static string Kind(string p) { try { return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(p))).DriveFormat.ToLowerInvariant(); } catch (Exception) { return ""; } }

        public static bool SamePath(string a, string b) { return string.Equals(Full(a), Full(b), StringComparison.OrdinalIgnoreCase); }
        public static bool IsInside(string child, string folder) { return (Full(child) + "\\").StartsWith(Full(folder) + "\\", StringComparison.OrdinalIgnoreCase); }
        static string Full(string p) { return Path.GetFullPath(p).TrimEnd('\\'); }

        /// <summary>Every file under root with its size and time, "/" between the parts. Links are not followed.</summary>
        public static List<Entry> Files(string root)
        {
            List<Entry> o = new List<Entry>();
            Walk(new DirectoryInfo(root), "", o);
            o.Sort(delegate (Entry a, Entry b) { return string.CompareOrdinal(a.Path, b.Path); });
            return o;
        }
        static void Walk(DirectoryInfo d, string rel, List<Entry> o)
        {
            foreach (FileSystemInfo i in d.GetFileSystemInfos())
            {
                string r = rel.Length == 0 ? i.Name : rel + "/" + i.Name;
                if ((i.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                DirectoryInfo sub = i as DirectoryInfo;
                if (sub != null) { if (Catalog.Shared.PartOf(r).Role != "junk") Walk(sub, r, o); }
                else { Entry e = new Entry(); e.Path = r; e.Size = ((FileInfo)i).Length; e.Time = UnixTime(i.LastWriteTimeUtc); o.Add(e); }
            }
        }
        static readonly DateTime Epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        public static long UnixTime(DateTime t) { return (long)Math.Floor((t - Epoch).TotalSeconds); }
        public static DateTime FromUnix(long s) { return Epoch.AddSeconds(s); }
    }

    /// <summary>Read-only file with reads at any place, from any thread.</summary>
    public sealed class Reader : IDisposable
    {
        public readonly string Path; public readonly long Size;
        readonly FileStream f;
        public Reader(string p)
        {
            Path = p;
            try { f = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1); }
            catch (IOException e) { throw new Fail("cannot open " + p + ": " + e.Message); }
            Size = f.Length;
        }
        public byte[] Read(long off, long n)
        {
            if (off < 0 || n < 0 || off + n > Size) throw new Fail(FS.BaseName(Path) + ": reading past the end (" + off + " + " + n + " of " + Size + ")");
            byte[] b = new byte[n];
            lock (f)
            {
                f.Position = off;
                int got = 0;
                while (got < n) { int k = f.Read(b, got, (int)n - got); if (k <= 0) throw new Fail("cannot read " + Path); got += k; }
            }
            return b;
        }
        public void Dispose() { f.Dispose(); }
    }

    /// <summary>Buffered writing, and going back to change a few bytes.</summary>
    public sealed class Writer : IDisposable
    {
        readonly FileStream f;
        public long Pos;
        public Writer(string p) { f = new FileStream(p, FileMode.Create, FileAccess.Write, FileShare.Read, 1 << 20); }
        public void Write(byte[] b) { f.Write(b, 0, b.Length); Pos += b.Length; }
        public void Align4() { int k = (int)((4 - Pos % 4) % 4); if (k > 0) Write(new byte[k]); }
        public void Patch(long off, byte[] b) { f.Flush(); f.Position = off; f.Write(b, 0, b.Length); f.Flush(); f.Position = Pos; }
        public void Finish() { f.Flush(true); f.Dispose(); }
        public void Dispose() { f.Dispose(); }
    }

    /// <summary>Progress and Cancel of one long job. The total is in bytes.</summary>
    public sealed class Job
    {
        readonly object gate = new object();
        bool cancel; long done, total = 1; string text = "";
        public Action OnChange;
        public bool IsCancelled { get { lock (gate) return cancel; } }
        public double Fraction { get { lock (gate) return Math.Min(1, (double)done / Math.Max(1, total)); } }
        public string Text { get { lock (gate) return text; } }
        public void Cancel() { lock (gate) cancel = true; }
        public void Step(string t, long n) { lock (gate) { text = t; total = n; done = 0; } if (OnChange != null) OnChange(); }
        public void Add(long n) { bool c; lock (gate) { done += n; c = cancel; } if (OnChange != null) OnChange(); if (c) throw new Cancelled(); }
    }

    public static class Files
    {
        public const int Chunk = 4 << 20;
        static string Hex(byte[] b) { StringBuilder s = new StringBuilder(); foreach (byte x in b) s.Append(x.ToString("x2")); return s.ToString(); }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr sa, uint disposition, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool ReadFile(SafeFileHandle h, IntPtr buf, int n, out int got, IntPtr overlapped);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr VirtualAlloc(IntPtr at, UIntPtr size, uint type, uint protect);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool VirtualFree(IntPtr at, UIntPtr size, uint type);

        /// <summary>SHA-256 of a file. fresh: past Windows' own cache (FILE_FLAG_NO_BUFFERING), so that the card itself answers.</summary>
        public static string Hash(string p, bool fresh, Job job)
        {
            using (SHA256 h = SHA256.Create())
            {
                byte[] b = new byte[Chunk];
                if (!fresh)
                {
                    using (FileStream f = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1))
                    {
                        int k;
                        while ((k = f.Read(b, 0, Chunk)) > 0) { h.TransformBlock(b, 0, k, null, 0); if (job != null) job.Add(k); }
                    }
                }
                else
                {
                    IntPtr m = VirtualAlloc(IntPtr.Zero, (UIntPtr)(uint)Chunk, 0x3000, 4);      // whole pages, as unbuffered reads want
                    if (m == IntPtr.Zero) throw new Fail("out of memory");
                    try
                    {
                        using (SafeFileHandle f = CreateFileW(p, 0x80000000, 7, IntPtr.Zero, 3, 0x20000000 | 0x08000000, IntPtr.Zero))
                        {
                            if (f.IsInvalid) throw new Fail("cannot open " + p + ": " + new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()).Message);
                            while (true)
                            {
                                int k;
                                if (!ReadFile(f, m, Chunk, out k, IntPtr.Zero))
                                {
                                    int e = Marshal.GetLastWin32Error();
                                    if (e == 38) break;      // end of file
                                    throw new Fail("cannot read " + p + ": " + new System.ComponentModel.Win32Exception(e).Message);
                                }
                                if (k == 0) break;
                                Marshal.Copy(m, b, 0, k); h.TransformBlock(b, 0, k, null, 0); if (job != null) job.Add(k);
                                if (k % 4096 != 0) break;
                            }
                        }
                    }
                    finally { VirtualFree(m, UIntPtr.Zero, 0x8000); }
                }
                h.TransformFinalBlock(b, 0, 0);
                return Hex(h.Hash);
            }
        }

        /// <summary>Copy a file, keep its time, flush it. Returns the SHA-256 of what was read.</summary>
        public static string Copy(string from, string to, long time, Job job)
        {
            FS.Mkdirs(FS.DirName(to));
            string sum;
            using (SHA256 h = SHA256.Create())
            using (FileStream r = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1))
            using (FileStream w = new FileStream(to, FileMode.Create, FileAccess.Write, FileShare.Read, 1))
            {
                byte[] b = new byte[Chunk];
                int k;
                while ((k = r.Read(b, 0, Chunk)) > 0) { h.TransformBlock(b, 0, k, null, 0); w.Write(b, 0, k); if (job != null) job.Add(k); }
                w.Flush(true);
                h.TransformFinalBlock(b, 0, 0);
                sum = Hex(h.Hash);
            }
            if (time > 0) { try { File.SetLastWriteTimeUtc(to, FS.FromUnix(time)); } catch (Exception) { } }
            return sum;
        }

        [DllImport("msvcrt.dll", CallingConvention = CallingConvention.Cdecl)] static extern int memcmp(byte[] a, byte[] b, UIntPtr n);
        static int Fill(FileStream f, byte[] b) { int o = 0, k; while (o < b.Length && (k = f.Read(b, o, b.Length - o)) > 0) o += k; return o; }
        public static bool Same(string a, string b, Job job)
        {
            using (FileStream x = new FileStream(a, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1))
            using (FileStream y = new FileStream(b, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1))
            {
                if (x.Length != y.Length) return false;
                byte[] p = new byte[Chunk], q = new byte[Chunk];
                while (true)
                {
                    int k = Fill(x, p), l = Fill(y, q);
                    if (k != l) return false;
                    if (k == 0) return true;
                    if (memcmp(p, q, (UIntPtr)(uint)k) != 0) return false;
                    if (job != null) job.Add(0);
                }
            }
        }

        public static readonly Encoding Utf8 = new UTF8Encoding(false);
        public static void WriteText(string p, string s) { using (Writer w = new Writer(p)) { w.Write(Utf8.GetBytes(s)); w.Finish(); } }
    }

    // ---- catalog

    public sealed class Part { public string Id, Role, Title, Note; public bool Keep; public List<Regex> Match = new List<Regex>(); }

    public sealed class Catalog
    {
        /// <summary>Tests and the command line set it to shared\; the app carries both files inside.</summary>
        public static string Folder;
        static Catalog shared;
        public static Catalog Shared { get { if (shared == null) shared = new Catalog(); return shared; } }
        public readonly List<Part> Parts = new List<Part>(), SearchOptions = new List<Part>();
        public readonly List<string> Needed, Trigger;

        public static byte[] File(string name)
        {
            if (Folder != null) return FS.ReadBytes(FS.Join(Folder, name));
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
            using (MemoryStream m = new MemoryStream()) { s.CopyTo(m); return m.ToArray(); }
        }

        static Part Read(Dictionary<string, object> o)
        {
            Part p = new Part();
            p.Id = Json.Str(o, "id"); p.Role = Json.Str(o, "role") ?? ""; p.Title = Json.Str(o, "title") ?? ""; p.Note = Json.Str(o, "note") ?? "";
            object k = Json.Get(o, "keep"); p.Keep = !(k is bool) || (bool)k;
            return p;
        }

        Catalog()
        {
            Dictionary<string, object> j = Json.ParseObject(File("catalog.json"));
            foreach (object x in Json.List(j, "parts"))
            {
                Dictionary<string, object> o = (Dictionary<string, object>)x;
                Part p = Read(o);
                foreach (string m in Json.StringList(Json.Get(o, "match"))) p.Match.Add(new Regex(m, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));
                Parts.Add(p);
            }
            foreach (object x in Json.List(j, "searchOptions")) SearchOptions.Add(Read((Dictionary<string, object>)x));
            Needed = Json.StringList(Json.Get(j, "needed")); Trigger = Json.StringList(Json.Get(j, "trigger"));
        }

        public Part PartOf(string path)
        {
            foreach (Part p in Parts) foreach (Regex r in p.Match) if (r.IsMatch(path)) return p;
            throw new Fail("no part for " + path);
        }
        /// <summary>The parts a person can switch on and off.</summary>
        public List<Part> Options { get { return Parts.FindAll(delegate (Part p) { return p.Role == "option"; }); } }
    }
}

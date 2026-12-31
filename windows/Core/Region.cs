// The area to keep: boxes and whole states, and a margin around them. Coordinates are the card's own: 1/360000 degree, x = longitude.
// The arithmetic is the same, step for step, in mac/Core/Region.swift: both apps must cut the same tiles.
using System;
using System.Collections.Generic;

namespace G80Trim
{
    public struct Box
    {
        public int X0, Y0, X1, Y1;
        public Box(int x0, int y0, int x1, int y1) { X0 = x0; Y0 = y0; X1 = x1; Y1 = y1; }
        public Box Grown(int mx, int my) { return new Box(X0 - mx, Y0 - my, X1 + mx, Y1 + my); }
        public bool Touches(Box b) { return X0 < b.X1 && X1 > b.X0 && Y0 < b.Y1 && Y1 > b.Y0; }
        public bool Same(Box b) { return X0 == b.X0 && Y0 == b.Y0 && X1 == b.X1 && Y1 == b.Y1; }
    }

    public struct Pt { public int X, Y; public Pt(int x, int y) { X = x; Y = y; } }
    public struct Edge { public int Ax, Ay, Bx, By; }
    public sealed class GeoState { public int Num; public string Code, Name, Country; public List<Pt[]> Rings = new List<Pt[]>(); public Box Bounds; }
    public sealed class City { public string Name; public double Lat, Lon; public int Size; }

    public sealed class Geo
    {
        public const double Unit = 360000.0;
        static Geo shared;
        static readonly object gate = new object();
        public static Geo Shared { get { lock (gate) { if (shared == null) shared = new Geo(); return shared; } } }
        public readonly List<GeoState> States = new List<GeoState>();
        public readonly List<City> Cities = new List<City>();
        public readonly Dictionary<string, GeoState> ByCode = new Dictionary<string, GeoState>();

        Geo()
        {
            Dictionary<string, object> j = Json.ParseObject(Catalog.File("geo.json"));
            foreach (object x in Json.List(j, "states"))
            {
                Dictionary<string, object> o = (Dictionary<string, object>)x;
                GeoState s = new GeoState();
                s.Num = (int)Json.NumberValue(Json.Get(o, "num")); s.Code = Json.Str(o, "code"); s.Name = Json.Str(o, "name"); s.Country = Json.Str(o, "country");
                Box b = new Box(int.MaxValue, int.MaxValue, int.MinValue, int.MinValue);
                foreach (object r in Json.List(o, "rings"))
                {
                    List<object> v = (List<object>)r;
                    Pt[] p = new Pt[v.Count / 2];
                    for (int i = 0; i < p.Length; i++)
                    {
                        p[i] = new Pt((int)Json.NumberValue(v[2 * i]) * 360, (int)Json.NumberValue(v[2 * i + 1]) * 360);
                        b = new Box(Math.Min(b.X0, p[i].X), Math.Min(b.Y0, p[i].Y), Math.Max(b.X1, p[i].X), Math.Max(b.Y1, p[i].Y));
                    }
                    s.Rings.Add(p);
                }
                s.Bounds = b;
                States.Add(s); ByCode[s.Code] = s;
            }
            foreach (object x in Json.List(j, "cities"))
            {
                List<object> v = (List<object>)x;
                City c = new City(); c.Name = (string)v[0]; c.Lat = Json.NumberValue(v[1]); c.Lon = Json.NumberValue(v[2]); c.Size = (int)Json.NumberValue(v[3]);
                Cities.Add(c);
            }
        }
    }

    public sealed class Region
    {
        public List<Box> Boxes = new List<Box>();
        public List<string> States = new List<string>();      // codes as on the card
        public int MarginKm = 50;
        public bool IsEmpty { get { return Boxes.Count == 0 && States.Count == 0; } }      // empty = everything stays

        public Region Copy() { Region r = new Region(); r.Boxes.AddRange(Boxes); r.States.AddRange(States); r.MarginKm = MarginKm; return r; }
        public bool Same(Region o)
        {
            if (MarginKm != o.MarginKm || Boxes.Count != o.Boxes.Count || States.Count != o.States.Count) return false;
            for (int i = 0; i < Boxes.Count; i++) if (!Boxes[i].Same(o.Boxes[i])) return false;
            for (int i = 0; i < States.Count; i++) if (States[i] != o.States[i]) return false;
            return true;
        }

        /// <summary>Margin in units (longitude, latitude) for a shape that reaches this far from the equator.</summary>
        public static Pt Margin(int km, Box b)
        {
            double my = Math.Floor(km / 111.32 * Geo.Unit + 0.5);
            double lat = Math.Min(80.0, Math.Max(Math.Abs(b.Y0), Math.Abs(b.Y1)) / Geo.Unit + my / Geo.Unit);
            return new Pt((int)Math.Floor(my / Math.Cos(lat * Math.PI / 180) + 0.5), (int)my);
        }

        /// <summary>States that the boxes and the chosen states touch, without the margin: what the search should know.</summary>
        public List<string> TouchedStates()
        {
            List<string> o = new List<string>();
            foreach (GeoState s in Geo.Shared.States)
            {
                bool on = States.Contains(s.Code);
                ShapeHit h = null;
                foreach (Box b in Boxes)
                {
                    if (on) break;
                    if (!b.Touches(s.Bounds)) continue;
                    if (h == null) h = new ShapeHit(s.Rings, 0, 0, s.Bounds);
                    on = h.Hit(b);
                }
                if (on) o.Add(s.Code);
            }
            return o;
        }

        public Box? Bounds()
        {
            List<Box> all = new List<Box>(Boxes);
            foreach (string c in States) if (Geo.Shared.ByCode.ContainsKey(c)) all.Add(Geo.Shared.ByCode[c].Bounds);
            if (all.Count == 0) return null;
            Box b = all[0];
            foreach (Box o in all) b = new Box(Math.Min(b.X0, o.X0), Math.Min(b.Y0, o.Y0), Math.Max(b.X1, o.X1), Math.Max(b.Y1, o.Y1));
            return b;
        }

        public List<ShapeHit> Shapes()
        {
            List<ShapeHit> o = new List<ShapeHit>();
            foreach (Box b in Boxes) { Pt m = Margin(MarginKm, b); o.Add(new ShapeHit(null, m.X, m.Y, b)); }
            foreach (string c in States)
            {
                GeoState s;
                if (!Geo.Shared.ByCode.TryGetValue(c, out s)) continue;
                Pt m = Margin(MarginKm, s.Bounds); o.Add(new ShapeHit(s.Rings, m.X, m.Y, s.Bounds));
            }
            return o;
        }
    }

    public enum Area { None, All, Some }

    /// <summary>One box or one state with its margin.</summary>
    public sealed class ShapeHit
    {
        readonly int mx, my; readonly Box bounds; readonly List<Edge> edges;

        public ShapeHit(List<Pt[]> rings, int mx, int my, Box bounds)
        {
            this.mx = mx; this.my = my; this.bounds = bounds;
            if (rings == null) return;
            edges = new List<Edge>();
            foreach (Pt[] r in rings)
                for (int i = 0; i + 1 < r.Length; i++) { Edge e; e.Ax = r[i].X; e.Ay = r[i].Y; e.Bx = r[i + 1].X; e.By = r[i + 1].Y; edges.Add(e); }
        }
        ShapeHit(ShapeHit s, List<Edge> e) { mx = s.mx; my = s.my; bounds = s.bounds; edges = e; }

        static bool Clip(int d, int n, ref double t0, ref double t1)
        {
            if (d == 0) return n >= 0;
            if (d < 0) t0 = Math.Max(t0, (double)n / d); else t1 = Math.Min(t1, (double)n / d);
            return true;
        }
        /// <summary>Does any part of the edge lie in the box (Liang-Barsky)?</summary>
        static bool Crosses(Box a, Edge e)
        {
            double t0 = 0, t1 = 1;
            int dx = e.Bx - e.Ax, dy = e.By - e.Ay;
            return Clip(-dx, e.Ax - a.X0, ref t0, ref t1) && Clip(dx, a.X1 - e.Ax, ref t0, ref t1) && Clip(-dy, e.Ay - a.Y0, ref t0, ref t1) && Clip(dy, a.Y1 - e.Ay, ref t0, ref t1) && t0 <= t1;
        }
        /// <summary>Even-odd test of the middle of a box against edges.</summary>
        static bool Inside(Box a, List<Edge> edges)
        {
            double x = ((double)a.X0 + a.X1) / 2, y = ((double)a.Y0 + a.Y1) / 2;
            bool c = false;
            foreach (Edge e in edges)
                if (((double)e.Ay > y) != ((double)e.By > y) && x < (double)(e.Bx - e.Ax) * (y - (double)e.Ay) / (double)(e.By - e.Ay) + (double)e.Ax) c = !c;
            return c;
        }

        public bool Hit(Box a)
        {
            Box g = a.Grown(mx, my);
            if (!g.Touches(bounds)) return false;
            if (edges == null) return true;
            foreach (Edge e in edges) if (Crosses(g, e)) return true;
            return Inside(a, edges);
        }

        /// <summary>The same question for many small boxes inside a big one: nothing, everything, or a smaller shape to ask.</summary>
        public Area Narrowed(Box a, out ShapeHit part)
        {
            part = this;
            Box g = a.Grown(mx, my);
            if (!g.Touches(bounds)) return Area.None;
            if (edges == null)
                return a.X0 >= bounds.X0 - mx && a.X1 <= bounds.X1 + mx && a.Y0 >= bounds.Y0 - my && a.Y1 <= bounds.Y1 + my ? Area.All : Area.Some;
            List<Edge> near = new List<Edge>();      // the inside test needs every edge at this height
            bool cross = false;
            foreach (Edge e in edges)
            {
                if (Math.Min(e.Ay, e.By) > g.Y1 || Math.Max(e.Ay, e.By) < g.Y0) continue;
                near.Add(e);
                if (!cross && Math.Max(e.Ax, e.Bx) >= g.X0 && Math.Min(e.Ax, e.Bx) <= g.X1 && Crosses(g, e)) cross = true;
            }
            if (cross) { part = new ShapeHit(this, near); return Area.Some; }
            return Inside(a, near) ? Area.All : Area.None;
        }
    }

    /// <summary>Several shapes at once.</summary>
    public sealed class AreaHit
    {
        readonly List<ShapeHit> shapes;
        public AreaHit(List<ShapeHit> s) { shapes = s; }
        public bool Hit(Box a) { foreach (ShapeHit s in shapes) if (s.Hit(a)) return true; return false; }
        public Area Narrowed(Box a, out AreaHit part)
        {
            List<ShapeHit> left = new List<ShapeHit>();
            part = null;
            foreach (ShapeHit s in shapes)
            {
                ShapeHit x;
                Area k = s.Narrowed(a, out x);
                if (k == Area.All) return Area.All;
                if (k == Area.Some) left.Add(x);
            }
            if (left.Count == 0) return Area.None;
            part = new AreaHit(left);
            return Area.Some;
        }
    }
}

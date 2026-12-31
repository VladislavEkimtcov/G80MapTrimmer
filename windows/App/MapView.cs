// The picker: states, the card's own roads, and the area that stays. Click a state, or drag a box. (mac: MapView.swift)
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace G80Trim
{
    public sealed class MapView : FrameworkElement
    {
        public Model Model;
        double scale = 1, cx, cy;          // points per unit of longitude; centre in units (y in Mercator units)
        bool fitted; Point? from, to, pan; string hover;
        sealed class Piece { public Geometry Main, Minor; }
        readonly Dictionary<string, Geometry> paths = new Dictionary<string, Geometry>();
        Dictionary<long, Piece> pieces = new Dictionary<long, Piece>(); HashSet<long> asked = new HashSet<long>(); RoadMap roadsOf;
        readonly Queue loader = new Queue("roads"); volatile int wanted;
        RoadMap.Plan shadeOf; Geometry shade;

        public MapView() { ClipToBounds = true; Focusable = true; }

        // Mercator, in card units
        const double Unit = Geo.Unit;
        static double My(double y) { double r = Math.Min(84, Math.Max(-84, y / Unit)) * Math.PI / 180; return Math.Log(Math.Tan(Math.PI / 4 + r / 2)) * 180 / Math.PI * Unit; }
        static double Lat(double m) { return (2 * Math.Atan(Math.Exp(m / Unit * Math.PI / 180)) - Math.PI / 2) * 180 / Math.PI * Unit; }
        Point ToView(double x, double y) { return new Point(ActualWidth / 2 + (x - cx) * scale, ActualHeight / 2 - (My(y) - cy) * scale); }
        Point ToMap(Point p) { return new Point(cx + (p.X - ActualWidth / 2) / scale, Lat(cy - (p.Y - ActualHeight / 2) / scale)); }

        public void Fit(Box b)
        {
            if (ActualWidth < 10) return;
            double y0 = My(b.Y0), y1 = My(b.Y1);
            cx = ((double)b.X0 + b.X1) / 2; cy = (y0 + y1) / 2;
            scale = Math.Min(ActualWidth / ((double)b.X1 - b.X0), ActualHeight / (y1 - y0)) * 0.92;
            Moved();
        }
        public void FitChoice()
        {
            Box? b = Model.Wish.Region.Bounds();
            if (b == null) { Fit(new Box(-125 * 360000, 24 * 360000, -66 * 360000, 50 * 360000)); return; }
            Pt m = Region.Margin(Math.Max(30, Model.Wish.Region.MarginKm), b.Value); Fit(b.Value.Grown(m.X, m.Y));
        }
        public void Zoom(double f) { Zoom(f, new Point(ActualWidth / 2, ActualHeight / 2)); }
        void Zoom(double f, Point q)
        {
            Point a = ToMap(q);
            scale = Math.Min(Math.Max(scale * f, ActualWidth / (130 * Unit)), 0.02);
            cx = a.X - (q.X - ActualWidth / 2) / scale; cy = My(a.Y) + (q.Y - ActualHeight / 2) / scale;
            Moved();
        }
        void Moved()
        {
            cx = Math.Min(Math.Max(cx, -172 * Unit), -44 * Unit); cy = Math.Min(Math.Max(cy, My(8 * Unit)), My(80 * Unit));
            InvalidateVisual(); AskRoads();
        }
        protected override void OnRenderSizeChanged(SizeChangedInfo i) { base.OnRenderSizeChanged(i); if (!fitted && ActualWidth > 10) { fitted = true; FitChoice(); } else Moved(); }
        public void ModelChanged() { InvalidateVisual(); if (roadsOf != Model.Map) AskRoads(); }

        // ---- roads from the card

        int LevelNow { get { double deg = ActualWidth / scale / Unit; return deg > 45 ? 2 : deg > 16 ? 3 : deg > 7 ? 4 : deg > 2 ? 5 : deg > 0.9 ? 6 : 7; } }
        Box ViewBox { get { Point a = ToMap(new Point(0, ActualHeight)), b = ToMap(new Point(ActualWidth, 0)); return new Box((int)a.X, (int)a.Y, (int)b.X, (int)b.Y); } }

        void AskRoads()
        {
            RoadMap m = Model == null ? null : Model.Map;
            if (roadsOf != m) { roadsOf = m; pieces = new Dictionary<long, Piece>(); lock (this) asked = new HashSet<long>(); }
            int mine = ++wanted;
            if (m == null || ActualWidth < 10) return;
            int l = LevelNow; Box v = ViewBox; HashSet<long> done = asked;
            loader.Add(delegate
            {
                Thread.Sleep(80);
                if (mine != wanted) return;
                try
                {
                    List<Tile> tiles = m.TilesIn(l, v);
                    if (tiles.Count > 1500) return;
                    List<KeyValuePair<long, Piece>> batch = new List<KeyValuePair<long, Piece>>();
                    foreach (Tile t in tiles)
                    {
                        if (mine != wanted) break;
                        long k = ((long)l << 40) + ((long)t.Y << 20) + t.X;
                        if (!done.Add(k)) continue;      // only this thread touches it
                        batch.Add(new KeyValuePair<long, Piece>(k, Make(m.Roads(t, l))));
                        if (batch.Count >= 40) { Deliver(m, batch); batch = new List<KeyValuePair<long, Piece>>(); }
                    }
                    Deliver(m, batch);
                }
                catch (Exception) { }      // the card was pulled out, or the map closed for a job
            });
        }
        void Deliver(RoadMap m, List<KeyValuePair<long, Piece>> b)
        {
            if (b.Count > 0) Dispatcher.BeginInvoke(new Action(delegate { if (roadsOf != m) return; foreach (KeyValuePair<long, Piece> p in b) pieces[p.Key] = p.Value; InvalidateVisual(); }));
        }
        static Piece Make(List<Road> roads)
        {
            StreamGeometry a = new StreamGeometry(), b = new StreamGeometry();
            using (StreamGeometryContext x = a.Open())
            using (StreamGeometryContext y = b.Open())
                foreach (Road r in roads)
                {
                    if (r.Cls == 13) continue;
                    StreamGeometryContext g = r.Cls <= 2 ? x : y;
                    g.BeginFigure(new Point(r.X[0], My(r.Y[0])), false, false);
                    for (int i = 1; i < r.X.Length; i++) g.LineTo(new Point(r.X[i], My(r.Y[i])), true, true);
                }
            a.Freeze(); b.Freeze();
            Piece p = new Piece(); p.Main = a; p.Minor = b;
            return p;
        }

        // ---- drawing

        Geometry PathOf(GeoState s)
        {
            Geometry o;
            if (paths.TryGetValue(s.Code, out o)) return o;
            StreamGeometry g = new StreamGeometry(); g.FillRule = FillRule.EvenOdd;
            using (StreamGeometryContext c = g.Open())
                foreach (Pt[] r in s.Rings) { c.BeginFigure(new Point(r[0].X, My(r[0].Y)), true, true); for (int i = 1; i < r.Length; i++) c.LineTo(new Point(r[i].X, My(r[i].Y)), true, true); }
            g.Freeze(); paths[s.Code] = g;
            return g;
        }

        static Brush Grey(double v) { byte b = (byte)(v * 255); SolidColorBrush x = new SolidColorBrush(Color.FromRgb(b, b, b)); x.Freeze(); return x; }
        static Pen Line(Brush b, double w) { Pen p = new Pen(b, w); p.LineJoin = PenLineJoin.Round; p.Freeze(); return p; }
        static Brush Tint(double a) { Color c = Look.Accent; c.A = (byte)(a * 255); SolidColorBrush b = new SolidColorBrush(c); b.Freeze(); return b; }
        FormattedText Words(string s, double size, Brush b, FontWeight w)
        {
            return new FormattedText(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, w, FontStretches.Normal), size, b, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        }

        protected override void OnRender(DrawingContext g)
        {
            Rect all = new Rect(0, 0, ActualWidth, ActualHeight);
            g.DrawRectangle(Grey(0.90), null, all);
            if (Model == null || ActualWidth < 10) return;
            Box v = ViewBox; double line = 1 / scale; Geo geo = Geo.Shared;
            g.PushTransform(new MatrixTransform(scale, 0, 0, -scale, ActualWidth / 2 - cx * scale, ActualHeight / 2 + cy * scale));
            foreach (GeoState s in geo.States) if (s.Bounds.Touches(v)) g.DrawGeometry(Brushes.White, null, PathOf(s));
            // what stays on the card, tile by tile
            if (Model.Plan != null && !Model.Wish.Region.IsEmpty)
            {
                if (shadeOf != Model.Plan)
                {
                    StreamGeometry sg = new StreamGeometry(); shadeOf = Model.Plan;
                    using (StreamGeometryContext c = sg.Open())
                        foreach (Box b in shadeOf.Kept) { double y0 = My(b.Y0), y1 = My(b.Y1); c.BeginFigure(new Point(b.X0, y0), true, true); c.LineTo(new Point(b.X1, y0), false, false); c.LineTo(new Point(b.X1, y1), false, false); c.LineTo(new Point(b.X0, y1), false, false); }
                    sg.Freeze(); shade = sg;
                }
                g.DrawGeometry(Tint(0.20), null, shade);
            }
            foreach (string c in Model.Wish.Region.States) if (geo.ByCode.ContainsKey(c)) g.DrawGeometry(Tint(0.28), null, PathOf(geo.ByCode[c]));
            int l = LevelNow;
            Pen minor = Line(Grey(0.72), 0.7 * line), main = Line(Grey(0.45), 1.2 * line), edge = Line(Grey(0.6), 0.9 * line);
            foreach (KeyValuePair<long, Piece> p in pieces) if (p.Key >> 40 == l) g.DrawGeometry(null, minor, p.Value.Minor);
            foreach (KeyValuePair<long, Piece> p in pieces) if (p.Key >> 40 == l) g.DrawGeometry(null, main, p.Value.Main);
            foreach (GeoState s in geo.States) if (s.Bounds.Touches(v)) g.DrawGeometry(null, edge, PathOf(s));
            Brush accent = Tint(1);
            if (hover != null && from == null) g.DrawGeometry(null, Line(accent, 1.8 * line), PathOf(geo.ByCode[hover]));
            g.Pop();

            foreach (Box b in Model.Wish.Region.Boxes)
            {
                g.DrawRectangle(null, new Pen(accent, 1.5), RectOf(b));
                Rect c = Closer(b); g.DrawEllipse(accent, null, new Point(c.X + 9, c.Y + 9), 9, 9);
                Pen x = new Pen(Brushes.White, 1.6); g.DrawLine(x, new Point(c.X + 5.5, c.Y + 5.5), new Point(c.X + 12.5, c.Y + 12.5)); g.DrawLine(x, new Point(c.X + 12.5, c.Y + 5.5), new Point(c.X + 5.5, c.Y + 12.5));
            }
            if (from != null && to != null) { Pen p = new Pen(accent, 1.5); p.DashStyle = new DashStyle(new double[] { 4, 3 }, 0); g.DrawRectangle(Tint(0.15), p, new Rect(from.Value, to.Value)); }
            DrawCities(g);
            if (hover != null)      // the state under the pointer, on a solid plate
            {
                FormattedText t = Words(geo.ByCode[hover].Name, 13, Look.Ink, FontWeights.SemiBold);
                Rect r = new Rect(12, ActualHeight - t.Height - 22, t.Width + 20, t.Height + 10);
                g.DrawRoundedRectangle(Look.Ground, new Pen(Look.Rule, 1), r, 6, 6); g.DrawText(t, new Point(r.X + 10, r.Y + 5));
            }
        }

        void DrawCities(DrawingContext g)
        {
            double deg = ActualWidth / scale / Unit; int least = deg > 45 ? 2500 : deg > 25 ? 900 : deg > 12 ? 250 : 50;
            List<Rect> used = new List<Rect>(); Brush ink = Grey(0.12); Pen halo = new Pen(Brushes.White, 3.5); halo.LineJoin = PenLineJoin.Round; halo.Freeze();      // names stay readable on roads
            foreach (City c in Geo.Shared.Cities)
            {
                if (c.Size < least) continue;
                Point p = ToView(c.Lon * Unit, c.Lat * Unit);
                if (p.X < -20 || p.Y < -10 || p.X > ActualWidth + 20 || p.Y > ActualHeight + 10) continue;
                FormattedText t = Words(c.Name, 12, ink, FontWeights.Normal); Rect r = new Rect(p.X + 5, p.Y - t.Height / 2, t.Width, t.Height), wide = r; wide.Inflate(3, 1);
                if (used.Exists(delegate (Rect u) { return u.IntersectsWith(wide); })) continue;
                used.Add(r); g.DrawEllipse(ink, null, p, 2, 2); g.DrawGeometry(null, halo, t.BuildGeometry(r.TopLeft)); g.DrawText(t, r.TopLeft);
            }
        }

        Rect RectOf(Box b) { return new Rect(ToView(b.X0, b.Y1), ToView(b.X1, b.Y0)); }
        Rect Closer(Box b) { Rect r = RectOf(b); return new Rect(r.Right - 9, r.Top - 9, 18, 18); }

        // ---- mouse

        string StateAt(Point p)
        {
            Point m = ToMap(p); Box b = new Box((int)m.X, (int)m.Y, (int)m.X + 1, (int)m.Y + 1); Point q = new Point(m.X, My(m.Y));
            foreach (GeoState s in Geo.Shared.States) if (b.Touches(s.Bounds) && PathOf(s).FillContains(q)) return s.Code;
            return null;
        }
        protected override void OnMouseLeave(MouseEventArgs e) { hover = null; InvalidateVisual(); }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            Point p = e.GetPosition(this);
            if (pan != null) { cx -= (p.X - pan.Value.X) / scale; cy += (p.Y - pan.Value.Y) / scale; pan = p; Moved(); return; }
            if (from != null) { to = p; InvalidateVisual(); return; }
            string h = StateAt(p); if (h != hover) { hover = h; InvalidateVisual(); }
        }
        protected override void OnMouseDown(MouseButtonEventArgs e)
        {
            Focus(); CaptureMouse(); Point p = e.GetPosition(this);
            if (e.ChangedButton != MouseButton.Left) pan = p; else if (!Model.Busy) { from = p; to = p; }
        }
        protected override void OnMouseUp(MouseButtonEventArgs e)
        {
            ReleaseMouseCapture(); Point? a = from, b = to; from = to = pan = null; InvalidateVisual();
            if (a != null && b != null && !Model.Busy) Pick(a.Value, b.Value);
        }
        public void Pick(Point a, Point b)
        {
            if (Math.Abs(a.X - b.X) < 5 && Math.Abs(a.Y - b.Y) < 5)
            {
                List<Box> bs = Model.Wish.Region.Boxes; int i = bs.FindIndex(delegate (Box x) { Rect r = Closer(x); r.Inflate(3, 3); return r.Contains(a); });
                string s = StateAt(a);
                if (i >= 0) Model.Change(delegate (Wish w) { w.Region.Boxes.RemoveAt(i); }); else if (s != null) Model.ToggleState(s);
                return;
            }
            Point p = ToMap(new Point(Math.Min(a.X, b.X), Math.Max(a.Y, b.Y))), q = ToMap(new Point(Math.Max(a.X, b.X), Math.Min(a.Y, b.Y)));
            Model.Change(delegate (Wish w) { w.Region.Boxes.Add(new Box((int)p.X, (int)p.Y, (int)q.X, (int)q.Y)); });
        }
        protected override void OnMouseWheel(MouseWheelEventArgs e) { Zoom(Math.Pow(1.25, e.Delta / 120.0), e.GetPosition(this)); e.Handled = true; }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            double d = 60 / scale; e.Handled = true;
            switch (e.Key)
            {
                case Key.Left: cx -= d; Moved(); break;
                case Key.Right: cx += d; Moved(); break;
                case Key.Up: cy += d; Moved(); break;
                case Key.Down: cy -= d; Moved(); break;
                case Key.Add: case Key.OemPlus: Zoom(1.4); break;
                case Key.Subtract: case Key.OemMinus: Zoom(1 / 1.4); break;
                default: e.Handled = false; break;
            }
        }
    }
}

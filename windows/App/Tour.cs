// --screenshot-tour: the window with a made-up card, as pictures. (mac: Tour.swift)
using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace G80Trim
{
    public sealed class Tour
    {
        readonly MainWindow w; readonly string to; readonly Queue<KeyValuePair<string, Action>> steps = new Queue<KeyValuePair<string, Action>>();
        public Tour(MainWindow w, string to) { this.w = w; this.to = to; }
        void Step(string n, Action a) { steps.Enqueue(new KeyValuePair<string, Action>(n, a)); }
        static void After(double s, Action a) { DispatcherTimer t = new DispatcherTimer(); t.Interval = TimeSpan.FromSeconds(s); t.Tick += delegate { t.Stop(); a(); }; t.Start(); }

        public void Run()
        {
            Step("1_card", delegate { });
            Step("2_area", delegate { w.Model.ToggleState("IL"); w.Map.FitChoice(); });
            Step("3_box", delegate { w.Model.ClearArea(); w.Model.Change(delegate (Wish x) { x.Region.Boxes.Add(new Box((int)(-89.5 * Geo.Unit), (int)(39.2 * Geo.Unit), (int)(-87.2 * Geo.Unit), (int)(42.3 * Geo.Unit))); }); w.Map.FitChoice(); });
            w.Loaded += delegate { After(3, Next); };
        }
        void Next()
        {
            if (steps.Count == 0) { w.Close(); return; }
            KeyValuePair<string, Action> s = steps.Dequeue(); s.Value();
            After(4, delegate { Snap(s.Key); Next(); });
        }
        void Snap(string n)
        {
            FrameworkElement c = (FrameworkElement)w.Content; DpiScale d = VisualTreeHelper.GetDpi(w);
            RenderTargetBitmap b = new RenderTargetBitmap((int)(c.ActualWidth * d.DpiScaleX), (int)(c.ActualHeight * d.DpiScaleY), d.PixelsPerInchX, d.PixelsPerInchY, PixelFormats.Pbgra32); b.Render(c);
            PngBitmapEncoder e = new PngBitmapEncoder(); e.Frames.Add(BitmapFrame.Create(b)); using (FileStream f = File.Create(Path.Combine(to, n + ".png"))) e.Save(f);
        }
    }
}

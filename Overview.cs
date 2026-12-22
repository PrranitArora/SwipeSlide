// Mission Control (swipe up: every window) and App Expose (swipe down: this app's windows).
// Shares the overlay window, spring and thumbnails approach with the slide in SwipeSlide.cs.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace SwipeSlide
{
    sealed partial class Slider
    {
        // One live window picture that travels between its real place and its place in the overview.
        sealed class Tile
        {
            public IntPtr Id, Handle;
            public Zoomer.Picture Picture;   // the zoomed picture; null when using an ordinary thumbnail
            public RectangleF At;            // where the zoomed picture is now, not rounded to whole pixels
            public IntPtr Group;             // the main window this belongs to; zero for the desktop
            public RectangleF From, To;      // relative to the overlay
            public RectangleF Peek;          // enlarged with Space
            public int Layer;                // its place from back to front among the real windows
            public RectangleF Home;          // its real place, for a minimized window that gets picked
            public double Start = 1;         // opacity when closed: 0 for minimized windows
            public double Fade = 1;          // opacity when fully open
            public Native.RECT Now;
            public int Opacity = -1;
        }

        readonly List<Tile> tiles = new List<Tile>(); // back to front
        readonly System.Windows.Forms.Timer watch = new System.Windows.Forms.Timer();
        Zoomer zoomer;
        HoverFrame hover;
        bool overview, appOnly, resting, interactive;
        IntPtr frontAtRest, hovered, pressed;

        // Which way counts as "opening" for the gesture reader: up for everything, down for one app.
        public bool OverviewIsAppView { get { return appOnly; } }

        public bool BeginOverview(bool up)
        {
            IntPtr hint = IntPtr.Zero;
            if (running && overview)
            {
                bool same = appOnly == !up, closing = settling && target == 0;
                if (!closing && same) return false;           // already open that way
                if (!closing && peekTarget == 1) { PutBack(); return false; }
                if (!closing || same) { Grab(); return true; } // take hold of it where it is
                Stop();                                        // closing, and the other view was asked for
            }
            else if (running)
            {
                if (!settling) return false;
                hint = neighbor[target + 1];                   // a slide is landing on this window
                Stop();
            }

            if (InFullScreenGame()) return false;
            IntPtr front = Native.GetForegroundWindow();
            monitor = Native.MonitorFromWindow(front, 2);
            current = hint != IntPtr.Zero ? hint : Native.GetAncestor(front, 3);
            pos = 0;
            appOnly = !up;
            SetAttribute(13, 1);
            if (!BuildOverview(hint)) return false;
            overview = true;
            Present();
            Grab();
            return true;
        }

        bool BuildOverview(IntPtr hint)
        {
            List<Win> windows = Gather(hint);
            List<Win> pages = windows.FindAll(delegate(Win w) { return w.Page; });
            if (pages.Count == 0) return false;
            UpdateOrder(pages);
            Win top = pages.Find(delegate(Win w) { return !w.Iconic; });
            if (top == null) current = DesktopPage;
            else if (!pages.Exists(delegate(Win w) { return w.Handle == current; })) current = top.Handle;
            if (hint != IntPtr.Zero)
                windows = windows.OrderBy(w => w.Handle == hint || w.Root == hint ? 0 : 1).ToList();

            Native.MONITORINFO mi = new Native.MONITORINFO();
            mi.cbSize = 40;
            Native.GetMonitorInfo(monitor, ref mi);
            area = top != null && !top.Max && top.Frame.Contains(mi.rcMonitor) ? mi.rcMonitor : mi.rcWork;

            string app = appOnly && top != null ? Windows.AppOf(current) : null; // no app on the desktop: show all
            List<Win> shown = pages.Where(w => app == null || Windows.AppOf(w.Handle) == app)
                                   .OrderBy(w => order.IndexOf(w.Handle)).ToList();
            Dictionary<IntPtr, RectangleF> places = Arrange(shown);

            if (zoomer != null && zoomer.Broken) { zoomer.Dispose(); zoomer = null; }
            if (zoomer == null) zoomer = Zoomer.Create(Handle);
            AddTiles(windows, pages, places);
            if (zoomer != null && zoomer.Broken)
            {
                // Zooming didn't work, so resize ordinary thumbnails instead this time.
                ClearTiles();
                zoomer.Dispose();
                zoomer = null;
                AddTiles(windows, pages, places);
            }
            return true;
        }

        void AddTiles(List<Win> windows, List<Win> pages, Dictionary<IntPtr, RectangleF> places)
        {
            IntPtr desktop = Native.FindWindow("Progman", null);
            if (desktop != IntPtr.Zero)
            {
                Native.RECT r;
                Native.GetWindowRect(desktop, out r);
                AddTile(desktop, IntPtr.Zero, r, Local(r), Feel.OverviewBackdrop);
            }
            for (int i = windows.Count - 1; i >= 0; i--)
            {
                Win w = windows[i];
                IntPtr group = w.Page ? w.Handle : w.Root;
                Win main = pages.Find(delegate(Win x) { return x.Handle == group; });
                RectangleF from = Local(w.Frame), to, mainFrom = Local(main.Frame);
                double fade = 1;
                if (places.TryGetValue(group, out to))
                {
                    // Dialogs keep their place relative to the window they belong to.
                    float s = to.Width / mainFrom.Width;
                    to = new RectangleF(to.X + (from.X - mainFrom.X) * s, to.Y + (from.Y - mainFrom.Y) * s, from.Width * s, from.Height * s);
                }
                else
                {
                    to = RectangleF.Inflate(from, -from.Width * 0.04f, -from.Height * 0.04f); // other apps sink back and fade
                    fade = 0;
                }
                AddTile(w.Handle, group, w.Frame, to, fade);
                if (w.Iconic && tiles[tiles.Count - 1].Handle == w.Handle)
                {
                    // Not on screen to begin with, so it fades in close to its spot instead of flying there.
                    Tile t = tiles[tiles.Count - 1];
                    t.From = RectangleF.Inflate(to, -to.Width * 0.08f, -to.Height * 0.08f);
                    t.Start = 0;
                }
            }
        }

        RectangleF Local(Native.RECT r) { return new RectangleF(r.Left - area.Left, r.Top - area.Top, r.Width, r.Height); }

        void AddTile(IntPtr h, IntPtr group, Native.RECT frame, RectangleF to, double fade)
        {
            Tile t = new Tile();
            if (zoomer != null)
            {
                if (zoomer.Broken || frame.Width <= 0 || frame.Height <= 0 || !Native.IsWindow(h)) return;
                t.Picture = zoomer.Add(h, new Size(frame.Width, frame.Height), Size.Round(to.Size));
                if (t.Picture == null) return;
            }
            else if (Native.DwmRegisterThumbnail(Handle, h, out t.Id) != 0) return;
            t.Handle = h;
            t.Group = group;
            t.From = t.Home = Local(frame);
            t.To = to;
            t.Fade = fade;
            t.Layer = tiles.Count;
            tiles.Add(t);
        }

        // Rows of windows at one shared scale, as large as fits, roughly where they already are.
        Dictionary<IntPtr, RectangleF> Arrange(List<Win> shown)
        {
            float margin = area.Width * (float)Feel.OverviewMargin, gap = area.Width * (float)Feel.OverviewGap;
            float availableW = area.Width - 2 * margin, availableH = area.Height - 2 * margin;
            List<Win> byHeight = shown.OrderBy(w => Math.Round((w.Frame.Top + w.Frame.Bottom) / 2.0 / (area.Height / 4.0))).ToList();

            List<List<Win>> best = null;
            float bestScale = 0;
            for (int rows = 1; rows <= shown.Count; rows++)
            {
                List<List<Win>> split = new List<List<Win>>();
                for (int r = 0, at = 0; r < rows; r++)
                {
                    int n = shown.Count / rows + (r < shown.Count % rows ? 1 : 0);
                    split.Add(byHeight.GetRange(at, n)
                        .OrderBy(w => Math.Round((w.Frame.Left + w.Frame.Right) / 2.0 / (area.Width / 8.0))).ToList());
                    at += n;
                }
                float scale = (availableH - gap * (rows - 1)) / split.Sum(row => row.Max(w => w.Frame.Height));
                foreach (List<Win> row in split)
                    scale = Math.Min(scale, (availableW - gap * (row.Count - 1)) / row.Sum(w => w.Frame.Width));
                scale = Math.Min(scale, (float)Feel.OverviewLargest);
                if (scale > bestScale * 1.001f) { best = split; bestScale = scale; }
            }

            Dictionary<IntPtr, RectangleF> places = new Dictionary<IntPtr, RectangleF>();
            if (best == null) return places;
            float total = best.Sum(row => row.Max(w => w.Frame.Height)) * bestScale + gap * (best.Count - 1);
            float y = (area.Height - total) / 2;
            foreach (List<Win> row in best)
            {
                float height = row.Max(w => w.Frame.Height) * bestScale;
                float x = (area.Width - row.Sum(w => w.Frame.Width) * bestScale - gap * (row.Count - 1)) / 2;
                foreach (Win w in row)
                {
                    float tw = w.Frame.Width * bestScale, th = w.Frame.Height * bestScale;
                    places[w.Handle] = Rectangle.Round(new RectangleF(x, y + (height - th) / 2, tw, th)); // whole pixels stay sharp
                    x += tw + gap;
                }
                y += height + gap;
            }
            return places;
        }

        void PlaceTiles()
        {
            double fadeAt = Math.Max(0, Math.Min(1, pos));
            bool moved = false;
            foreach (Tile t in tiles)
            {
                RectangleF open = t.To;
                double fade = t.Fade;
                if (peekGroup != IntPtr.Zero)
                {
                    if (t.Group == peekGroup) open = Between(t.To, t.Peek, peek);
                    else
                    {
                        // The wallpaper goes darker still, or it would shine through the dimmed windows.
                        double dim = t.Group == IntPtr.Zero ? Feel.PeekDim * 0.25 : Feel.PeekDim;
                        fade *= 1 - (1 - dim) * peek;
                    }
                }
                RectangleF at = Between(t.From, open, pos);
                Native.RECT r;
                r.Left = (int)Math.Round(at.Left);
                r.Top = (int)Math.Round(at.Top);
                r.Right = (int)Math.Round(at.Right);
                r.Bottom = (int)Math.Round(at.Bottom);
                int opacity = Math.Max(0, Math.Min(255, (int)Math.Round(255 * (t.Start + (fade - t.Start) * fadeAt))));
                if (t.Picture != null)
                {
                    if (opacity != t.Opacity) zoomer.Fade(t.Picture, opacity / 255f);
                    else if (at == t.At && !t.Picture.Switching) continue;
                    zoomer.Move(t.Picture, at, t.Group == peekGroup && peekTarget == 1 ? 1.01f : 1.25f);
                    t.At = at;
                    t.Now = r;
                    t.Opacity = opacity;
                    moved = true;
                    continue;
                }
                if (opacity == t.Opacity && r.Left == t.Now.Left && r.Top == t.Now.Top && r.Right == t.Now.Right && r.Bottom == t.Now.Bottom) continue;
                t.Now = r;
                t.Opacity = opacity;
                Native.DWM_THUMBNAIL_PROPERTIES p = new Native.DWM_THUMBNAIL_PROPERTIES();
                p.dwFlags = 0x1 | 0x4 | 0x8 | 0x10;
                p.rcDestination = r;
                p.opacity = (byte)opacity;
                p.fVisible = opacity > 0 ? 1 : 0;
                Native.DwmUpdateThumbnailProperties(t.Id, ref p);
            }
            if (moved) zoomer.Commit();
        }

        static RectangleF Between(RectangleF a, RectangleF b, double k)
        {
            if (k == 0) return a;
            if (k == 1) return b;
            return RectangleF.FromLTRB((float)(a.Left + (b.Left - a.Left) * k), (float)(a.Top + (b.Top - a.Top) * k),
                (float)(a.Right + (b.Right - a.Right) * k), (float)(a.Bottom + (b.Bottom - a.Bottom) * k));
        }

        void DragOverview(double amount)
        {
            double p = dragStart + amount;
            pos = p > 1 ? 1 + Stretch(p - 1) * 0.3 : Math.Max(0, p);
        }

        void ReleaseOverview(double v)
        {
            Settle(v > Feel.OverviewFlick || (pos > 0.5 && v > -Feel.OverviewFlick) ? 1 : 0, v);
            SetInteractive(target == 1);
        }

        // Hold the picture still so a finger, a click or Esc can take over from here.
        void Grab()
        {
            resting = false;
            settling = false;
            watch.Stop();
            SetInteractive(false);
            dragStart = pos;
            velocity = 0;
            lastStep = clock.Elapsed.TotalSeconds;
        }

        // Fully open and nothing moving: stop drawing and wait. The pictures stay live by themselves.
        void Rest()
        {
            resting = true;
            settling = false;
            frontAtRest = Native.GetForegroundWindow();
            watch.Start();
            Hover(PointToClient(Cursor.Position));
        }

        void OnWatch(object sender, EventArgs e)
        {
            if (!resting) return;
            // Something else came to the front (Alt+Tab, Start, a new window), so get out of the way.
            IntPtr front = Native.GetForegroundWindow();
            if (front == frontAtRest || front == IntPtr.Zero) return;
            IntPtr root = Native.GetAncestor(front, 3);
            if (tiles.Exists(delegate(Tile t) { return t.Group == root; })) Pick(root, false);
            else CloseOverview();
        }

        void CloseOverview()
        {
            DropPeek();
            Close(0);
        }

        void Close(double v)
        {
            if (!running || !overview || (settling && target == 0)) return;
            Grab();
            Settle(0, v);
        }

        void Pick(IntPtr group, bool activate)
        {
            if (!Native.IsWindow(group)) { CloseOverview(); return; }
            if (group != peekGroup) DropPeek();
            foreach (Tile t in tiles)
            {
                if (t.Group != group || t.Start != 0 || pos <= 0.05) continue;
                // A minimized window lands in its real place, starting from where it is drawn now.
                float k = 1 / (float)pos;
                RectangleF h = t.Home;
                t.To = t.Peek = RectangleF.FromLTRB(h.Left + (t.Now.Left - h.Left) * k, h.Top + (t.Now.Top - h.Top) * k,
                    h.Right + (t.Now.Right - h.Right) * k, h.Bottom + (t.Now.Bottom - h.Bottom) * k);
                t.From = h;
                t.Start = 1;
                t.Fade = 1 + (t.Opacity / 255.0 - 1) * k;
            }
            Raise(group); // it is about to be the front window
            for (int i = 0; i < tiles.Count; i++) tiles[i].Layer = i;
            Close(0);
            if (activate) ThreadPool.QueueUserWorkItem(delegate { Windows.Activate(group); });
        }

        void EndOverview()
        {
            ClearTiles();
            EndPeek();
            watch.Stop();
            SetInteractive(false);
            overview = resting = false;
        }

        void ClearTiles()
        {
            if (zoomer != null) zoomer.Clear();
            foreach (Tile t in tiles) if (t.Picture == null) Native.DwmUnregisterThumbnail(t.Id);
            tiles.Clear();
        }

        // While open, the overlay takes clicks, Space and Esc. The rest of the time it lets everything through.
        void SetInteractive(bool on)
        {
            if (on == interactive) return;
            interactive = on;
            long ex = Native.GetWindowLongPtr(Handle, -20).ToInt64();
            Native.SetWindowLongPtr(Handle, -20, new IntPtr(on ? ex & ~0x20L : ex | 0x20L));
            if (on)
            {
                EscapeReady = Native.RegisterHotKey(Handle, 1, 0x4000, 0x1B);
                TakeSpace();
                pointer = PointToClient(Cursor.Position);
            }
            else
            {
                Native.UnregisterHotKey(Handle, 1);
                ReleaseSpace();
                hovered = pressed = IntPtr.Zero;
                if (hover != null) hover.Hide();
            }
        }

        public bool EscapeReady; // tests: Esc was free to use

        IntPtr GroupAt(Point p)
        {
            for (int i = tiles.Count - 1; i >= 0; i--)
            {
                Tile t = tiles[i];
                if (t.Group != IntPtr.Zero && t.Fade > 0 && p.X >= t.Now.Left && p.X < t.Now.Right && p.Y >= t.Now.Top && p.Y < t.Now.Bottom)
                    return t.Group;
            }
            return IntPtr.Zero;
        }

        void Hover(Point p)
        {
            pointer = p;
            if (!interactive || !resting || peekGroup != IntPtr.Zero) return;
            IntPtr group = GroupAt(p);
            if (group == hovered) return;
            hovered = group;
            if (group == IntPtr.Zero) { if (hover != null) hover.Hide(); return; }
            if (hover == null) hover = new HoverFrame(Handle);
            Native.RECT r = tiles.Find(delegate(Tile t) { return t.Handle == group; }).Now.Offset(area.Left, area.Top);
            hover.Show(Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom), Windows.TitleOf(group), Native.GetDpiForWindow(Handle) / 96f);
        }

        protected override void OnMouseMove(MouseEventArgs e) { Hover(e.Location); base.OnMouseMove(e); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            pressed = GroupAt(e.Location);
            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (!interactive || e.Button != MouseButtons.Left) return;
            IntPtr group = GroupAt(e.Location);
            if (group != pressed) return;
            if (peekTarget == 1 && group != peekGroup) PutBack();
            else if (group == IntPtr.Zero) CloseOverview();
            else Pick(group, true);
        }

        // Tests: what is on show, and where a given window's picture is.
        public string View
        {
            get
            {
                if (!running) return "closed";
                if (!overview) return "slide";
                return (appOnly ? "app view" : "all windows") + (resting && !PeekMoving ? " open, showing " : " moving, showing ") +
                    string.Join(",", tiles.Where(t => t.Group == t.Handle && t.Fade > 0).Select(t => Windows.TitleOf(t.Handle).Replace("SwipeTest ", "")).OrderBy(s => s).ToArray()) +
                    (peekGroup == IntPtr.Zero ? "" : ", zoomed " + Windows.TitleOf(peekGroup).Replace("SwipeTest ", ""));
            }
        }

        public Point CenterOf(string title)
        {
            Tile t = tiles.Find(delegate(Tile x) { return x.Group != IntPtr.Zero && Windows.TitleOf(x.Handle) == title; });
            return new Point((t.Now.Left + t.Now.Right) / 2, (t.Now.Top + t.Now.Bottom) / 2);
        }

        public IntPtr WindowNamed(string title) { return order.Find(delegate(IntPtr h) { return Windows.TitleOf(h) == title; }); }

        public string CheckLayout(int expected)
        {
            List<Tile> main = tiles.FindAll(delegate(Tile t) { return t.Group != IntPtr.Zero && t.Group == t.Handle && t.Fade > 0; });
            RectangleF screen = new RectangleF(0, 0, area.Width, area.Height);
            bool inside = main.TrueForAll(delegate(Tile t) { return screen.Contains(t.To); }), overlap = TilesOverlap();
            return string.Format("{0}: {1} of {2} windows shown, all on screen: {3}, overlapping: {4}, size {5:0}%",
                main.Count == expected && inside && !overlap ? "ok" : "bad layout", main.Count, expected, inside, overlap, main.Count == 0 ? 0 : 100 * main[0].To.Width / main[0].Home.Width);
        }

        public bool TilesOverlap()
        {
            List<Tile> main = tiles.FindAll(delegate(Tile t) { return t.Group != IntPtr.Zero && t.Group == t.Handle && t.Fade > 0; });
            for (int i = 0; i < main.Count; i++)
                for (int j = i + 1; j < main.Count; j++)
                    if (main[i].To.IntersectsWith(main[j].To)) return true;
            return false;
        }
    }

    // The outline and name shown around the window under the pointer.
    sealed class HoverFrame : NativeWindow
    {
        public HoverFrame(IntPtr owner)
        {
            CreateParams p = new CreateParams();
            p.Caption = "SwipeSlide";
            p.Parent = owner;
            p.Style = unchecked((int)0x80000000);
            p.ExStyle = 0x8 | 0x20 | 0x80 | 0x80000 | 0x08000000;
            CreateHandle(p);
        }

        public void Hide() { Native.ShowWindow(Handle, 0); }

        public void Show(Rectangle window, string title, float dpi)
        {
            int pad = (int)Math.Ceiling(6 * dpi);
            Rectangle all = Rectangle.Inflate(window, pad, pad);
            using (Bitmap b = new Bitmap(all.Width, all.Height, PixelFormat.Format32bppPArgb))
            {
                using (Graphics g = Graphics.FromImage(b))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    float line = 3 * dpi, inset = pad - line / 2 - dpi;
                    using (GraphicsPath edge = Rounded(new RectangleF(inset, inset, all.Width - 2 * inset, all.Height - 2 * inset), 9 * dpi))
                    using (Pen pen = new Pen(Accent(), line)) g.DrawPath(pen, edge);

                    using (Font font = new Font("Segoe UI Semibold", 13 * dpi, GraphicsUnit.Pixel))
                    using (StringFormat f = new StringFormat(StringFormatFlags.NoWrap))
                    {
                        f.Trimming = StringTrimming.EllipsisCharacter;
                        f.Alignment = f.LineAlignment = StringAlignment.Center;
                        float h = 30 * dpi, room = window.Width - 24 * dpi;
                        float w = Math.Min(room, g.MeasureString(title, font).Width + 28 * dpi);
                        if (w > 60 * dpi && window.Height > 3 * h)
                        {
                            RectangleF pill = new RectangleF((all.Width - w) / 2, pad + window.Height - h - 14 * dpi, w, h);
                            using (GraphicsPath path = Rounded(pill, h / 2))
                            using (Brush back = new SolidBrush(Color.FromArgb(225, 28, 28, 30))) g.FillPath(back, path);
                            g.DrawString(title, font, Brushes.White, RectangleF.Inflate(pill, -10 * dpi, 0), f);
                        }
                    }
                }
                Paint(b, all.Location);
            }
            Native.SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, 0x1 | 0x2 | 0x10 | 0x40);
        }

        void Paint(Bitmap b, Point at)
        {
            IntPtr screen = Native.GetDC(IntPtr.Zero), dc = Native.CreateCompatibleDC(screen);
            IntPtr picture = b.GetHbitmap(Color.FromArgb(0)), old = Native.SelectObject(dc, picture);
            Point zero = Point.Empty;
            Native.SIZE size;
            size.cx = b.Width;
            size.cy = b.Height;
            int blend = 0x01FF0000; // use the picture's own transparency
            Native.UpdateLayeredWindow(Handle, screen, ref at, ref size, dc, ref zero, 0, ref blend, 2);
            Native.SelectObject(dc, old);
            Native.DeleteObject(picture);
            Native.DeleteDC(dc);
            Native.ReleaseDC(IntPtr.Zero, screen);
        }

        static GraphicsPath Rounded(RectangleF r, float radius)
        {
            float d = radius * 2;
            GraphicsPath p = new GraphicsPath();
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        // The light shade of the accent colour chosen in Windows' personalization settings.
        static Color Accent()
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Accent"))
            {
                // Eight shades from lightest to darkest, four bytes each.
                byte[] shades = k == null ? null : k.GetValue("AccentPalette") as byte[];
                if (shades == null || shades.Length < 8) return Color.FromArgb(76, 160, 255);
                return Color.FromArgb(shades[4], shades[5], shades[6]);
            }
        }
    }
}

// Holding Space in Mission Control and App Expose: a closer look at the window under the pointer.
// Letting go puts it back (so do Esc, a click outside it and a swipe); a click on it opens it.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace SwipeSlide
{
    sealed partial class Slider
    {
        IntPtr peekGroup;       // the enlarged window; zero when there is none
        double peek, peekSpeed; // 0 = in its place in the overview, 1 = enlarged
        int peekTarget;
        bool peekAgain;         // Space was pressed on another window while the last one was going back
        Point pointer;          // where the mouse was last seen, relative to the overlay

        // Windows says when Space goes down but not when it comes up, so check for that while it is held.
        readonly System.Windows.Forms.Timer hold = new System.Windows.Forms.Timer();
        bool spaceHeld;

        public bool SpaceReady; // Space is ours at the moment, and does not reach other windows
        public Func<bool> IsSpaceDown = delegate { return Native.GetAsyncKeyState(0x20) < 0; }; // tests replace this

        void SpacePressed()
        {
            if (!interactive) return;
            spaceHeld = true;
            hold.Start();
            Enlarge();
        }

        void OnHold(object sender, EventArgs e)
        {
            if (IsSpaceDown()) return;
            hold.Stop();
            spaceHeld = false;
            if (interactive) { if (peekTarget == 1) PutBack(); else peekAgain = false; }
            else ReleaseSpace();
        }

        void TakeSpace()
        {
            if (!SpaceReady) SpaceReady = Native.RegisterHotKey(Handle, 2, 0x4000, 0x20);
            if (peekTarget == 1 && !spaceHeld) PutBack(); // reopened on its way to a chosen window
        }

        // Not while the key is still down: it would start typing spaces into the window that was just opened.
        void ReleaseSpace()
        {
            if (spaceHeld || !SpaceReady) return;
            Native.UnregisterHotKey(Handle, 2);
            SpaceReady = false;
        }

        bool PeekMoving { get { return peekGroup != IntPtr.Zero && peek != peekTarget; } }

        void Enlarge()
        {
            if (!running || !overview || !interactive || peekTarget == 1) return;
            // While one is still going back, aim at the places where the windows belong.
            Tile spot = peekGroup == IntPtr.Zero ? null : tiles.FindLast(delegate(Tile t) { return t.Group != IntPtr.Zero && t.Fade > 0 && t.To.Contains(pointer); });
            IntPtr group = spot != null ? spot.Group : GroupAt(pointer);
            Tile main = tiles.Find(delegate(Tile t) { return t.Handle == group; });
            if (group == IntPtr.Zero || main == null) return;
            if (peekGroup != IntPtr.Zero && peekGroup != group) { peekAgain = true; return; }
            if (peekGroup == IntPtr.Zero)
            {
                RectangleF big = Enlarged(main);
                float s = big.Width / main.To.Width;
                foreach (Tile t in tiles)
                    if (t.Group == group)
                        t.Peek = new RectangleF(big.X + (t.To.X - main.To.X) * s, big.Y + (t.To.Y - main.To.Y) * s, t.To.Width * s, t.To.Height * s);
            }
            peekGroup = group;
            peekTarget = 1;
            Raise(group);
            StartPeek();
        }

        // Real size if it fits, otherwise as large as fits. It grows around its own spot, pushed in
        // from the screen edges, so it always ends up under the pointer.
        RectangleF Enlarged(Tile t)
        {
            float s = Math.Min(1, (float)Feel.PeekLargest * Math.Min(area.Width / t.Home.Width, area.Height / t.Home.Height));
            s = Math.Max(s, t.To.Width / t.Home.Width);
            float w = t.Home.Width * s, h = t.Home.Height * s, margin = area.Width * (float)Feel.OverviewMargin;
            float mx = Math.Min(margin, (area.Width - w) / 2), my = Math.Min(margin, (area.Height - h) / 2);
            float x = Math.Max(mx, Math.Min(area.Width - mx - w, t.To.X + (t.To.Width - w) / 2));
            float y = Math.Max(my, Math.Min(area.Height - my - h, t.To.Y + (t.To.Height - h) / 2));
            return Rectangle.Round(new RectangleF(x, y, w, h));
        }

        void PutBack()
        {
            peekTarget = 0;
            peekAgain = false;
            StartPeek();
        }

        void StartPeek()
        {
            if (resting) lastStep = clock.Elapsed.TotalSeconds;
            hovered = IntPtr.Zero;
            if (hover != null) hover.Hide();
        }

        // Same spring as everything else. True when it has just arrived.
        bool AdvancePeek(double dt)
        {
            if (!PeekMoving) return false;
            double w = Feel.SpringSpeed, x = peek - peekTarget, c = peekSpeed + w * x, e = Math.Exp(-w * dt);
            peek = peekTarget + (x + c * dt) * e;
            peekSpeed = (peekSpeed - w * c * dt) * e;
            if (Math.Abs(peek - peekTarget) * area.Width >= 0.6) return false;
            peek = peekTarget;
            peekSpeed = 0;
            return true;
        }

        void PeekArrived()
        {
            if (!running || peekGroup == IntPtr.Zero || peek != 0) return;
            bool again = peekAgain;
            Restack();
            EndPeek();
            if (again) Enlarge();
            else if (resting) Hover(pointer);
        }

        // The overview is closing without choosing the enlarged window.
        void DropPeek()
        {
            if (peekGroup == IntPtr.Zero) return;
            Restack();
            peekTarget = 0;
            peekAgain = false;
        }

        void EndPeek()
        {
            peekGroup = IntPtr.Zero;
            peek = peekSpeed = 0;
            peekTarget = 0;
            peekAgain = false;
        }

        // ---- Which picture is in front of which

        void Raise(IntPtr group)
        {
            foreach (Tile t in tiles.FindAll(delegate(Tile x) { return x.Group == group; })) ToFront(t);
            PlaceTiles();
        }

        void ToFront(Tile t)
        {
            tiles.Remove(t);
            tiles.Add(t);
            t.Opacity = -1; // draw it again even if it hasn't moved
            if (t.Picture != null) { zoomer.BringToFront(t.Picture); return; }
            // For ordinary thumbnails, the newest one is always drawn last.
            IntPtr old = t.Id;
            if (Native.DwmRegisterThumbnail(Handle, t.Handle, out t.Id) != 0) { t.Id = old; return; }
            PlaceTiles();
            Native.DwmUnregisterThumbnail(old);
        }

        // Back to the order the real windows are in, so nothing jumps when the overview closes.
        void Restack()
        {
            List<Tile> wanted = tiles.OrderBy(t => t.Layer).ToList();
            int same = 0;
            while (same < tiles.Count && tiles[same] == wanted[same]) same++;
            if (same == tiles.Count) return;
            for (int i = same; i < wanted.Count; i++) ToFront(wanted[i]);
            PlaceTiles();
        }

        // ---- Tests

        // The middle of a window's spot in the overview, wherever its picture is right now.
        public Point SpotOf(string title)
        {
            Tile t = tiles.Find(delegate(Tile x) { return x.Group != IntPtr.Zero && Windows.TitleOf(x.Handle) == title; });
            return new Point((int)(t.To.X + t.To.Width / 2), (int)(t.To.Y + t.To.Height / 2));
        }

        public string CheckZoom(string title)
        {
            Tile t = tiles.Find(delegate(Tile x) { return x.Group != IntPtr.Zero && Windows.TitleOf(x.Handle) == title; });
            RectangleF now = RectangleF.FromLTRB(t.Now.Left, t.Now.Top, t.Now.Right, t.Now.Bottom);
            bool inside = new RectangleF(0, 0, area.Width, area.Height).Contains(now), covers = now.Contains(t.To), front = tiles[tiles.Count - 1].Group == t.Group;
            bool dim = tiles.TrueForAll(delegate(Tile x) { return x.Group == t.Group || x.Opacity < 128; });
            return string.Format("{0}: from {1:0}% to {2:0}% of real size, on screen: {3}, still under the pointer: {4}, in front: {5}, others dimmed: {6}",
                inside && covers && front && dim && t.Opacity == 255 && now.Width > t.To.Width ? "ok" : "bad zoom",
                100 * t.To.Width / t.Home.Width, 100 * now.Width / t.Home.Width, inside, covers, front, dim);
        }

        // Enlarge a window, put it back, and return to the closed position.
        public void ZoomInAndOut(string title)
        {
            JumpTo(1);
            SetInteractive(true);
            Rest();
            for (int i = 0; i < 2; i++)
            {
                pointer = CenterOf(title);
                if (i == 0) Enlarge(); else PutBack();
                while (PeekMoving) Step();
            }
            Grab();
            for (int i = 0; i < 6; i++) { JumpTo(0); Native.DwmFlush(); }
        }
    }
}

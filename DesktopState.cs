// Remembers which windows were open before the desktop was shown (Win+D minimizes everything),
// so swipes still reach them. Windows the user minimized one by one stay out of the way.

using System;
using System.Collections.Generic;
using System.Linq;

namespace SwipeSlide
{
    sealed partial class Slider
    {
        // Stands for the bare desktop as the page a slide starts from.
        static readonly IntPtr DesktopPage = new IntPtr(-1);

        readonly Dictionary<IntPtr, Win> lastSeen = new Dictionary<IntPtr, Win>(); // where each window was when last visible
        readonly HashSet<IntPtr> open = new HashSet<IntPtr>();    // visible at the last look
        readonly HashSet<IntPtr> swept = new HashSet<IntPtr>();   // minimized all at once by showing the desktop
        readonly List<IntPtr> recent = new List<IntPtr>();        // most recently used first
        readonly System.Windows.Forms.Timer look = new System.Windows.Forms.Timer();
        Native.WinEventProc onWinEvent; // kept here so it is never garbage collected

        void WatchWindows()
        {
            look.Interval = 250; // Win+D takes a moment, so look once things have settled
            look.Tick += delegate { if (running && !resting) return; Look(); };
            onWinEvent = delegate { look.Stop(); look.Start(); };
            Native.SetWinEventHook(0x0003, 0x0003, IntPtr.Zero, onWinEvent, 0, 0, 2); // front window changed
            Native.SetWinEventHook(0x000B, 0x000B, IntPtr.Zero, onWinEvent, 0, 0, 2); // moved or resized
            Look();
        }

        void Look()
        {
            look.Stop();
            List<Win> visible = Windows.OnMonitor(IntPtr.Zero, Handle).FindAll(delegate(Win w) { return w.Page && !w.Iconic; });
            swept.RemoveWhere(delegate(IntPtr h) { return !Native.IsWindow(h) || !Native.IsIconic(h); });
            if (visible.Count == 0)
            {
                foreach (IntPtr h in open) if (Native.IsWindow(h) && Native.IsIconic(h)) swept.Add(h);
                return;
            }
            open.Clear();
            foreach (Win w in visible) { open.Add(w.Handle); lastSeen[w.Handle] = w; }
            foreach (IntPtr h in lastSeen.Keys.Where(k => !Native.IsWindow(k)).ToList()) { lastSeen.Remove(h); recent.Remove(h); }

            IntPtr front = Native.GetAncestor(Native.GetForegroundWindow(), 3);
            if (open.Contains(front)) { recent.Remove(front); recent.Insert(0, front); }
        }

        // The windows swipes can reach on this monitor, front to back. "landing" is a window we have
        // just asked to come forward, which may not have finished un-minimizing yet.
        List<Win> Gather(IntPtr landing)
        {
            if (look.Enabled) Look();
            List<Win> all = Windows.OnMonitor(monitor, Handle);
            foreach (Win w in all)
            {
                Win was;
                if (w.Iconic && !w.Max && lastSeen.TryGetValue(w.Handle, out was) && !was.Max) { w.Rect = was.Rect; w.Frame = was.Frame; }
                if (w.Handle == landing) w.Iconic = false;
            }
            List<Win> away = all.FindAll(delegate(Win w) { return w.Page && w.Iconic; });
            List<Win> keep = away.FindAll(delegate(Win w) { return swept.Contains(w.Handle); });
            if (keep.Count == 0 && !all.Exists(delegate(Win w) { return w.Page && !w.Iconic; }))
            {
                // On the desktop without a sweep: fall back to windows that have been used, then to any.
                keep = away.FindAll(delegate(Win w) { return lastSeen.ContainsKey(w.Handle); });
                if (keep.Count == 0) keep = away;
            }
            all.RemoveAll(delegate(Win w) { return w.Iconic && !keep.Contains(w); });
            return all;
        }

        // Tests: where a window is, or will be once it is back.
        public string PlaceOf(string title)
        {
            monitor = Native.MonitorFromWindow(Handle, 1);
            Win w = Gather(IntPtr.Zero).Find(delegate(Win x) { return Windows.TitleOf(x.Handle) == title; });
            return w == null ? "missing" : w.Frame + (w.Max ? " max" : "");
        }

        IntPtr MostRecent(List<IntPtr> among)
        {
            foreach (IntPtr h in recent) if (among.Contains(h)) return h;
            return among[0];
        }
    }
}

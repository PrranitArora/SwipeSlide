// SwipeSlide: three-finger swipes, like on a Mac. Left/right slides between open windows; up shows
// every window (Mission Control) and down shows the current app's windows (App Expose), in Overview.cs.
// Reads the precision touchpad through Raw Input and draws the slide with live DWM thumbnails.
// Build with build.ps1 (uses the C# compiler that ships with Windows, so C# 5 syntax only).

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace SwipeSlide
{
    // ---- Feel. Change these and rebuild to taste. ----
    static class Feel
    {
        public const double PagesPerPadWidth = 1.7;  // higher = shorter swipe needed for a full slide
        public const double SpringSpeed = 12.0;      // higher = snappier finish after you let go
        public const double FlickVelocity = 0.7;     // screens per second that counts as a flick
        public const double EdgeStretch = 0.16;      // how far the last window can be pulled past the edge
        public const double GapFraction = 0.02;      // dark gap between windows, as a share of screen width
        public const double StartDistance = 0.025;   // share of pad width before the slide begins

        public const double OverviewPerPadWidth = 4.0; // higher = shorter swipe up/down to open fully
        public const double OverviewFlick = 1.5;       // opens per second that counts as a flick
        public const double OverviewBackdrop = 0.65;   // wallpaper brightness behind the spread-out windows
        public const double OverviewMargin = 0.05;     // empty border around them, as a share of screen width
        public const double OverviewGap = 0.022;       // space between them
        public const double OverviewLargest = 0.85;    // never show a window bigger than this

        public const double PeekLargest = 0.9;         // holding Space: most of the screen an enlarged window may fill
        public const double PeekDim = 0.35;            // brightness of everything else meanwhile
    }

    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            Native.SetProcessDpiAwarenessContext(new IntPtr(-4));
            Application.EnableVisualStyles();

            if (args.Length >= 2 && args[0] == "--testwindow") { TestTools.RunTestWindow(args); return 0; }
            if (args.Length >= 2 && args[0] == "--diag") { TestTools.RunDiag(args[1], args.Length > 2 ? int.Parse(args[2]) : 5); return 0; }
            if (args.Length >= 3 && args[0] == "--match") { TestTools.RunMatch(args[1], args[2], args.Length > 3 ? args[3] : "slide"); return 0; }
            if (args.Length >= 3 && args[0] == "--overview") { TestTools.RunOverview(args[1], args[2], args.Length > 3, "overview"); return 0; }
            if (args.Length >= 3 && args[0] == "--zoom") { Zoomer.Off = Array.IndexOf(args, "plain") > 0; TestTools.RunOverview(args[1], args[2], Array.IndexOf(args, "capture") > 0, "zoom"); return 0; }
            if (args.Length >= 4 && args[0] == "--many") { Zoomer.Off = args.Length > 4 && args[4] == "plain"; TestTools.RunMany(args[1], args[2], int.Parse(args[3])); return 0; }
            if (args.Length >= 3 && args[0] == "--desktop") { TestTools.RunOverview(args[1], args[2], args.Length > 3, "desktop"); return 0; }
            if (args.Length >= 3 && args[0] == "--simulate") { TestTools.RunSimulation(args[1], args[2], args.Length > 3 && args[3] == "capture"); return 0; }

            bool created;
            using (Mutex m = new Mutex(true, "SwipeSlide.SingleInstance", out created))
            {
                if (!created) return 0;
                Slider slider = new Slider(null);
                TouchpadReader pad = new TouchpadReader(slider.Handle);
                if (!pad.Found)
                {
                    MessageBox.Show("No precision touchpad was found, so SwipeSlide can't read your swipes.", "SwipeSlide");
                    return 1;
                }
                slider.RawInput = pad.Handle;
                pad.Frame = slider.Gesture.OnFrame;
                using (Tray tray = new Tray(slider)) { Application.Run(); }
            }
            return 0;
        }
    }

    // ---------------------------------------------------------------- Tray icon

    sealed class Tray : IDisposable
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        readonly NotifyIcon icon;

        public Tray(Slider slider)
        {
            ContextMenuStrip menu = new ContextMenuStrip();
            ToolStripMenuItem pause = new ToolStripMenuItem("Pause");
            pause.CheckOnClick = true;
            pause.CheckedChanged += delegate { slider.Gesture.Paused = pause.Checked; };
            ToolStripMenuItem startup = new ToolStripMenuItem("Start with Windows");
            startup.CheckOnClick = true;
            startup.Checked = StartsWithWindows();
            startup.CheckedChanged += delegate { SetStartsWithWindows(startup.Checked); };
            menu.Items.Add(pause);
            menu.Items.Add(startup);
            menu.Items.Add("Touchpad settings", null, delegate { Process.Start("ms-settings:devices-touchpad"); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Quit", null, delegate { Application.Exit(); });

            icon = new NotifyIcon();
            icon.Icon = MakeIcon();
            icon.Text = "SwipeSlide";
            icon.ContextMenuStrip = menu;
            icon.Visible = true;
        }

        static bool StartsWithWindows()
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey))
                return k != null && k.GetValue("SwipeSlide") != null;
        }

        static void SetStartsWithWindows(bool on)
        {
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (on) k.SetValue("SwipeSlide", "\"" + Application.ExecutablePath + "\"");
                else k.DeleteValue("SwipeSlide", false);
            }
        }

        static Icon MakeIcon()
        {
            using (Bitmap b = new Bitmap(32, 32))
            {
                using (Graphics g = Graphics.FromImage(b))
                using (Brush back = new SolidBrush(Color.FromArgb(130, 170, 255)))
                using (Pen edge = new Pen(Color.White, 2))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.FillRectangle(back, 2, 8, 12, 16);
                    g.FillRectangle(Brushes.White, 18, 8, 12, 16);
                    g.DrawRectangle(edge, 2, 8, 12, 16);
                }
                return Icon.FromHandle(b.GetHicon());
            }
        }

        public void Dispose() { icon.Visible = false; icon.Dispose(); }
    }

    // ---------------------------------------------------------------- Touchpad

    struct Contact
    {
        public int Id;
        public double X;   // 0..1 of pad width
        public double Y;   // in the same physical scale as X
        public bool Down;
    }

    sealed class TouchpadReader
    {
        sealed class Slot { public ushort Collection; public int XMin, XMax, YMin, YMax; public double YScale; }

        sealed class Device
        {
            public IntPtr Preparsed;
            public List<Slot> Slots = new List<Slot>();
        }

        readonly Dictionary<IntPtr, Device> devices = new Dictionary<IntPtr, Device>();
        readonly List<Contact> pending = new List<Contact>();
        int expected;
        IntPtr firstDevice;

        public Action<List<Contact>, double> Frame;
        public int ReportsSeen;
        public string Description = "";
        public bool Found { get { return devices.Count > 0; } }

        public TouchpadReader(IntPtr window)
        {
            uint count = 0;
            uint size = (uint)Marshal.SizeOf(typeof(Native.RAWINPUTDEVICELIST));
            Native.GetRawInputDeviceList(null, ref count, size);
            Native.RAWINPUTDEVICELIST[] list = new Native.RAWINPUTDEVICELIST[count];
            Native.GetRawInputDeviceList(list, ref count, size);
            foreach (Native.RAWINPUTDEVICELIST d in list)
                if (d.dwType == 2) TryAdd(d.hDevice);

            Native.RAWINPUTDEVICE[] reg = new Native.RAWINPUTDEVICE[1];
            reg[0].usUsagePage = 0x0D;
            reg[0].usUsage = 0x05;
            reg[0].dwFlags = 0x100; // RIDEV_INPUTSINK: receive input while other apps are in front
            reg[0].hwndTarget = window;
            if (!Native.RegisterRawInputDevices(reg, 1, (uint)Marshal.SizeOf(typeof(Native.RAWINPUTDEVICE))))
                throw new System.ComponentModel.Win32Exception();
        }

        Device TryAdd(IntPtr h)
        {
            uint size = 0;
            Native.GetRawInputDeviceInfo(h, 0x20000005, IntPtr.Zero, ref size);
            if (size == 0) return null;
            IntPtr pre = Marshal.AllocHGlobal((int)size);
            Native.GetRawInputDeviceInfo(h, 0x20000005, pre, ref size);

            byte[] caps = new byte[64];
            if (Native.HidP_GetCaps(pre, caps) != Native.HIDP_OK ||
                BitConverter.ToUInt16(caps, 0) != 0x05 || BitConverter.ToUInt16(caps, 2) != 0x0D)
            {
                Marshal.FreeHGlobal(pre);
                return null;
            }

            ushort n = BitConverter.ToUInt16(caps, 48);
            byte[] vals = new byte[72 * n];
            Native.HidP_GetValueCaps(0, vals, ref n, pre);

            Device dev = new Device();
            dev.Preparsed = pre;
            SortedDictionary<ushort, Slot> slots = new SortedDictionary<ushort, Slot>();
            Dictionary<ushort, int[]> phys = new Dictionary<ushort, int[]>();
            for (int i = 0; i < n; i++)
            {
                int o = i * 72;
                ushort page = BitConverter.ToUInt16(vals, o);
                ushort coll = BitConverter.ToUInt16(vals, o + 6);
                ushort usage = BitConverter.ToUInt16(vals, o + 56);
                if (page != 0x01 || (usage != 0x30 && usage != 0x31)) continue;
                Slot s;
                if (!slots.TryGetValue(coll, out s))
                {
                    s = new Slot();
                    s.Collection = coll;
                    slots[coll] = s;
                    phys[coll] = new int[2];
                }
                int lmin = BitConverter.ToInt32(vals, o + 40), lmax = BitConverter.ToInt32(vals, o + 44);
                int p = BitConverter.ToInt32(vals, o + 52) - BitConverter.ToInt32(vals, o + 48);
                if (usage == 0x30) { s.XMin = lmin; s.XMax = lmax; phys[coll][0] = p; }
                else { s.YMin = lmin; s.YMax = lmax; phys[coll][1] = p; }
            }
            foreach (Slot s in slots.Values)
            {
                if (s.XMax <= s.XMin || s.YMax <= s.YMin) continue;
                int[] p = phys[s.Collection];
                s.YScale = p[0] > 0 && p[1] > 0 ? (double)p[1] / p[0] : 0.65;
                dev.Slots.Add(s);
            }
            if (dev.Slots.Count == 0) { Marshal.FreeHGlobal(pre); return null; }

            devices[h] = dev;
            if (firstDevice == IntPtr.Zero) firstDevice = h;
            Slot f = dev.Slots[0];
            Description += string.Format("touchpad: {0} finger slot(s) per report, X {1}..{2}, Y {3}..{4}, height/width {5:0.00}\r\n",
                dev.Slots.Count, f.XMin, f.XMax, f.YMin, f.YMax, f.YScale);
            return dev;
        }

        public void Handle(IntPtr lParam)
        {
            uint size = 0;
            Native.GetRawInputData(lParam, 0x10000003, IntPtr.Zero, ref size, 24);
            if (size < 32) return;
            IntPtr buf = Marshal.AllocHGlobal((int)size);
            try
            {
                if (Native.GetRawInputData(lParam, 0x10000003, buf, ref size, 24) != size) return;
                if (Marshal.ReadInt32(buf) != 2) return;
                IntPtr h = Marshal.ReadIntPtr(buf, 8);
                if (h == IntPtr.Zero) h = firstDevice; // some built-in touchpads report no handle
                Device dev;
                if (!devices.TryGetValue(h, out dev))
                {
                    dev = TryAdd(h);
                    if (dev == null) return;
                }
                int len = Marshal.ReadInt32(buf, 24), reports = Marshal.ReadInt32(buf, 28);
                for (int i = 0; i < reports; i++)
                    Parse(dev, new IntPtr(buf.ToInt64() + 32 + (long)i * len), (uint)len);
            }
            finally { Marshal.FreeHGlobal(buf); }
        }

        void Parse(Device dev, IntPtr report, uint len)
        {
            uint v;
            if (Native.HidP_GetUsageValue(0, 0x0D, 0, 0x54, out v, dev.Preparsed, report, len) != Native.HIDP_OK) return;
            ReportsSeen++;

            // One frame can span several reports; only the first carries the finger count.
            if (v > 0) { pending.Clear(); expected = (int)v; }
            uint scan;
            double time = Native.HidP_GetUsageValue(0, 0x0D, 0, 0x56, out scan, dev.Preparsed, report, len) == Native.HIDP_OK
                ? scan * 0.0001 : -1;

            foreach (Slot s in dev.Slots)
            {
                if (pending.Count >= expected) break;
                uint id, x, y;
                if (Native.HidP_GetUsageValue(0, 0x0D, s.Collection, 0x51, out id, dev.Preparsed, report, len) != Native.HIDP_OK) continue;
                if (Native.HidP_GetUsageValue(0, 0x01, s.Collection, 0x30, out x, dev.Preparsed, report, len) != Native.HIDP_OK) continue;
                if (Native.HidP_GetUsageValue(0, 0x01, s.Collection, 0x31, out y, dev.Preparsed, report, len) != Native.HIDP_OK) continue;
                ushort[] on = new ushort[8];
                uint onCount = 8;
                bool down = false;
                if (Native.HidP_GetUsages(0, 0x0D, s.Collection, on, ref onCount, dev.Preparsed, report, len) == Native.HIDP_OK)
                    for (int i = 0; i < onCount; i++) if (on[i] == 0x42) down = true;

                Contact c = new Contact();
                c.Id = (int)id;
                c.X = ((double)x - s.XMin) / (s.XMax - s.XMin);
                c.Y = ((double)y - s.YMin) / (s.YMax - s.YMin) * s.YScale;
                c.Down = down;
                pending.Add(c);
            }

            if (expected > 0 && pending.Count >= expected)
            {
                expected = 0;
                List<Contact> frame = new List<Contact>(pending);
                pending.Clear();
                if (Frame != null) Frame(frame, time);
            }
        }
    }

    // ---------------------------------------------------------------- Gesture

    sealed class GestureTracker
    {
        enum State { Idle, Watching, Dragging, Ignoring }

        readonly Slider slider;
        readonly Stopwatch clock = Stopwatch.StartNew();
        readonly Dictionary<int, Contact> last = new Dictionary<int, Contact>();
        readonly List<double[]> samples = new List<double[]>(); // time, amount
        State state = State.Idle;
        double travelX, travelY, time, lastScan = -1;
        bool vertical;
        int shortFrames;
        long lastFrameMs;

        public bool Paused;

        public GestureTracker(Slider s) { slider = s; }

        public void OnFrame(List<Contact> contacts, double scan)
        {
            long now = clock.ElapsedMilliseconds;
            // The touchpad's own clock is steadier than message arrival; it wraps every 6.55 s.
            double step = (now - lastFrameMs) / 1000.0;
            if (scan >= 0 && lastScan >= 0 && step < 1)
            {
                double d = scan - lastScan;
                if (d < 0) d += 6.5536;
                if (d < 1) step = d;
            }
            lastScan = scan;
            lastFrameMs = now;
            time += step;

            int down = 0;
            double dx = 0, dy = 0;
            int matched = 0;
            Dictionary<int, Contact> next = new Dictionary<int, Contact>();
            foreach (Contact c in contacts)
            {
                if (!c.Down) continue;
                down++;
                next[c.Id] = c;
                Contact p;
                if (last.TryGetValue(c.Id, out p)) { dx += c.X - p.X; dy += c.Y - p.Y; matched++; }
            }
            last.Clear();
            foreach (KeyValuePair<int, Contact> k in next) last[k.Key] = k.Value;
            if (matched > 0) { dx /= matched; dy /= matched; }

            switch (state)
            {
                case State.Idle:
                    if (down == 3 && !Paused) { state = State.Watching; travelX = travelY = 0; }
                    else if (down > 3) state = State.Ignoring;
                    break;

                case State.Watching:
                    if (down > 3) { state = State.Ignoring; break; }
                    if (down < 3) { state = down == 0 ? State.Idle : State.Ignoring; break; }
                    travelX += dx;
                    travelY += dy;
                    bool sideways = Math.Abs(travelX) > Feel.StartDistance && Math.Abs(travelX) > 1.3 * Math.Abs(travelY);
                    vertical = Math.Abs(travelY) > Feel.StartDistance && Math.Abs(travelY) > 1.3 * Math.Abs(travelX);
                    if (sideways || vertical)
                    {
                        if (!(vertical ? slider.BeginOverview(travelY < 0) : slider.BeginDrag())) { state = State.Ignoring; break; }
                        state = State.Dragging;
                        travelX = travelY = 0; // start from rest so the picture doesn't jump
                        shortFrames = 0;
                        samples.Clear();
                        samples.Add(new double[] { time, 0 });
                    }
                    break;

                case State.Dragging:
                    if (down >= 3)
                    {
                        shortFrames = 0;
                        travelX += dx;
                        travelY += dy;
                        double amount = !vertical ? -travelX * Feel.PagesPerPadWidth
                            : (slider.OverviewIsAppView ? travelY : -travelY) * Feel.OverviewPerPadWidth;
                        samples.Add(new double[] { time, amount });
                        while (samples.Count > 2 && time - samples[0][0] > 0.08) samples.RemoveAt(0);
                        slider.Drag(amount);
                    }
                    else if (++shortFrames >= 2 || down == 0)
                    {
                        Finish();
                        state = down == 0 ? State.Idle : State.Ignoring;
                    }
                    break;

                case State.Ignoring:
                    if (down == 0) state = State.Idle;
                    break;
            }
        }

        // A lost "finger lifted" report must never leave the slide stuck on screen.
        public void CheckTimeout()
        {
            if (state == State.Dragging && clock.ElapsedMilliseconds - lastFrameMs > 250) { Finish(); state = State.Ignoring; last.Clear(); }
            else if (state == State.Ignoring && clock.ElapsedMilliseconds - lastFrameMs > 400) state = State.Idle;
        }

        void Finish()
        {
            double v = 0;
            if (samples.Count >= 2)
            {
                double[] a = samples[0], b = samples[samples.Count - 1];
                if (b[0] - a[0] > 0.004) v = (b[1] - a[1]) / (b[0] - a[0]);
            }
            slider.Release(v);
        }
    }

    // ---------------------------------------------------------------- Windows

    sealed class Win
    {
        public IntPtr Handle;
        public Native.RECT Rect;     // full window rectangle
        public Native.RECT Frame;    // visible part, without the invisible resize border
        public bool Page;            // shows up as something you can swipe to
        public IntPtr Root;
        public bool Iconic;          // minimized; Rect and Frame are where it will return to
        public bool Max;             // maximized, or will be once restored
    }

    static class Windows
    {
        public static string TitleFilter; // used by the tests only

        static readonly HashSet<string> Shell = new HashSet<string> {
            "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "XamlExplorerHostIslandWindow",
            "TopLevelWindowForOverflowXamlIsland", "Windows.UI.Core.CoreWindow" };

        // Open and minimized windows on this monitor (zero: on all of them), front to back.
        public static List<Win> OnMonitor(IntPtr monitor, IntPtr exclude)
        {
            List<Win> all = new List<Win>();
            Native.EnumWindows(delegate(IntPtr h, IntPtr l)
            {
                if (h == exclude || !Native.IsWindowVisible(h)) return true;
                int cloaked;
                if (Native.DwmGetWindowAttribute(h, 14, out cloaked, 4) == 0 && cloaked != 0) return true;
                IntPtr on = Native.MonitorFromWindow(h, 2);
                if (monitor != IntPtr.Zero && on != monitor) return true;
                if (Shell.Contains(ClassOf(h))) return true;
                Win w = new Win();
                w.Handle = h;
                w.Iconic = Native.IsIconic(h);
                if (w.Iconic) FindReturnPlace(w, on);
                else
                {
                    w.Max = Native.IsZoomed(h);
                    Native.GetWindowRect(h, out w.Rect);
                    if (Native.DwmGetWindowAttribute(h, 9, out w.Frame, 16) != 0) w.Frame = w.Rect;
                }
                if (w.Rect.Width < 2 || w.Rect.Height < 2) return true;
                w.Root = Native.GetAncestor(h, 3);
                long ex = Native.GetWindowLongPtr(h, -20).ToInt64();
                bool tool = (ex & 0x80) != 0, app = (ex & 0x40000) != 0, noActivate = (ex & 0x08000000) != 0;
                bool owned = Native.GetWindow(h, 4) != IntPtr.Zero;
                string title = TitleOf(h);
                w.Page = !tool && (!owned || app) && (!noActivate || app) && title.Length > 0;
                if (TitleFilter != null && !title.StartsWith(TitleFilter)) return true;
                all.Add(w);
                return true;
            }, IntPtr.Zero);

            // Keep swipeable windows and the dialogs that belong to them; drop stray overlays.
            HashSet<IntPtr> pages = new HashSet<IntPtr>();
            foreach (Win w in all) if (w.Page) pages.Add(w.Handle);
            all.RemoveAll(delegate(Win w) { return !w.Page && !pages.Contains(w.Root); });
            return all;
        }

        static void FindReturnPlace(Win w, IntPtr monitor)
        {
            Native.WINDOWPLACEMENT p = new Native.WINDOWPLACEMENT();
            p.length = 44;
            Native.GetWindowPlacement(w.Handle, ref p);
            Native.MONITORINFO mi = new Native.MONITORINFO();
            mi.cbSize = 40;
            Native.GetMonitorInfo(monitor, ref mi);
            w.Max = (p.flags & 2) != 0;
            w.Frame = w.Max ? mi.rcWork : p.rcNormal.Offset(mi.rcWork.Left - mi.rcMonitor.Left, mi.rcWork.Top - mi.rcMonitor.Top);
            w.Rect = w.Frame;
        }

        public static string TitleOf(IntPtr h)
        {
            StringBuilder s = new StringBuilder(256);
            Native.GetWindowText(h, s, 256);
            return s.ToString();
        }

        static string ClassOf(IntPtr h)
        {
            StringBuilder s = new StringBuilder(256);
            Native.GetClassName(h, s, 256);
            return s.ToString();
        }

        // The program a window belongs to. Store apps share one host, so look at the content inside.
        public static string AppOf(IntPtr h)
        {
            uint pid;
            IntPtr core = ClassOf(h) == "ApplicationFrameWindow" ? Native.FindWindowEx(h, IntPtr.Zero, "Windows.UI.Core.CoreWindow", null) : IntPtr.Zero;
            Native.GetWindowThreadProcessId(core != IntPtr.Zero ? core : h, out pid);
            IntPtr process = Native.OpenProcess(0x1000, false, pid);
            if (process == IntPtr.Zero) return "process " + pid;
            StringBuilder s = new StringBuilder(1024);
            uint n = 1024;
            bool ok = Native.QueryFullProcessImageName(process, 0, s, ref n);
            Native.CloseHandle(process);
            return ok ? s.ToString().ToLowerInvariant() : "process " + pid;
        }

        public static bool Activate(IntPtr h)
        {
            if (Native.IsIconic(h)) Native.ShowWindow(h, 9);
            IntPtr popup = Native.GetLastActivePopup(h);
            if (popup != IntPtr.Zero && Native.IsWindowVisible(popup)) h = popup;
            if (Native.SetForegroundWindow(h) && Native.GetForegroundWindow() == h) return true;

            // Windows only lets the app that got the latest input change the front window,
            // so send an empty mouse event from here first.
            Native.INPUT[] input = new Native.INPUT[1];
            Native.SendInput(1, input, Marshal.SizeOf(typeof(Native.INPUT)));
            Native.SetForegroundWindow(h);
            return Native.GetForegroundWindow() == h;
        }
    }

    // ---------------------------------------------------------------- Slide animation

    sealed partial class Slider : Form
    {
        sealed class Thumb
        {
            public IntPtr Id;
            public int Page;                       // -1, 0 or +1
            public Native.RECT Source, Dest;       // Dest is relative to the page
            public bool Cropped;
            public int LastX = int.MinValue;
        }

        public readonly GestureTracker Gesture;
        public Action<IntPtr> RawInput;
        public StringBuilder Trace;                // tests: thumbnail geometry
        public Action<double, bool> OnStep;        // tests: position, still running

        readonly List<IntPtr> order = new List<IntPtr>(); // fixed left-to-right order, like Spaces
        readonly Stopwatch clock = Stopwatch.StartNew();
        List<Thumb> thumbs = new List<Thumb>();
        IntPtr monitor, current;
        IntPtr[] neighbor = new IntPtr[3];         // previous, current, next
        Native.RECT area;
        bool running, settling;
        double pos, dragStart, velocity;
        int target;
        double lastStep;

        public Slider(Action<IntPtr> raw)
        {
            RawInput = raw;
            Gesture = new GestureTracker(this);
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Color.Black;
            Text = "SwipeSlide";
            CreateHandle();
            Native.SetLayeredWindowAttributes(Handle, 0, 255, 2);
            SetAttribute(3, 1);  // no open/close animation of its own
            SetAttribute(33, 1); // square corners
            Application.Idle += OnIdle;
            watch.Interval = 120;
            watch.Tick += OnWatch;
            hold.Interval = 15;
            hold.Tick += OnHold;
            WatchWindows();
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams p = base.CreateParams;
                // topmost, tool window, never takes focus, clicks pass through
                p.ExStyle |= 0x8 | 0x80 | 0x08000000 | 0x80000 | 0x20;
                return p;
            }
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0xFF && RawInput != null) RawInput(m.LParam);
            if (m.Msg == 0x312) // Space, or Esc, which goes back one step at a time
            {
                if (m.WParam.ToInt64() == 2) SpacePressed();
                else if (peekTarget == 1) PutBack();
                else CloseOverview();
                return;
            }
            if (m.Msg == 0x21) { m.Result = new IntPtr(3); return; }  // clicks never take focus
            base.WndProc(ref m);
        }

        void SetAttribute(int attribute, int value) { Native.DwmSetWindowAttribute(Handle, attribute, ref value, 4); }

        static bool InFullScreenGame()
        {
            int state;
            return Native.SHQueryUserNotificationState(out state) == 0 && state == 3;
        }

        // Put the overlay on screen with its first picture already drawn, so nothing flashes.
        void Present()
        {
            Native.ShowWindow(Handle, 4);
            Native.SetWindowPos(Handle, new IntPtr(-1), area.Left, area.Top, area.Width, area.Height, 0x10);
            Place();
            Update();
            Native.DwmFlush();
            SetAttribute(13, 0);
            running = true;
        }

        public bool BeginDrag()
        {
            if (running && overview)
            {
                if (!settling || target != 0) return false; // open: left and right do nothing
                Stop();
            }
            if (running)
            {
                // Swiping again mid-slide: carry on from exactly where the picture is.
                if (settling)
                {
                    current = neighbor[target + 1];
                    pos -= target;
                    if (!Build(target != 0 ? current : IntPtr.Zero)) { Stop(); return false; }
                }
            }
            else
            {
                if (InFullScreenGame()) return false;
                IntPtr front = Native.GetForegroundWindow();
                monitor = Native.MonitorFromWindow(front, 2);
                current = Native.GetAncestor(front, 3);
                pos = 0;
                SetAttribute(13, 1); // stay invisible until the first frame is ready
                if (!Build(IntPtr.Zero)) return false;
                Present();
            }
            settling = false;
            dragStart = pos;
            velocity = 0;
            lastStep = clock.Elapsed.TotalSeconds;
            return true;
        }

        public void Drag(double pages)
        {
            if (!running || settling) return;
            if (overview) { DragOverview(pages); return; }
            double p = dragStart + pages;
            if (p > 0 && neighbor[2] == IntPtr.Zero) p = Stretch(p);
            else if (p < 0 && neighbor[0] == IntPtr.Zero) p = -Stretch(-p);
            pos = Math.Max(-1, Math.Min(1, p));
        }

        static double Stretch(double p) { return Feel.EdgeStretch * (1 - Math.Exp(-p * 0.5 / Feel.EdgeStretch)); }

        public void Release(double v)
        {
            if (!running || settling) return;
            if (overview) { ReleaseOverview(v); return; }
            target = 0;
            if (pos > 0 && (v > Feel.FlickVelocity || (pos > 0.5 && v > -Feel.FlickVelocity))) target = 1;
            if (pos < 0 && (v < -Feel.FlickVelocity || (pos < -0.5 && v < Feel.FlickVelocity))) target = -1;
            if (neighbor[target + 1] == IntPtr.Zero) target = 0;

            Settle(target, v);
            // Bring the window forward now, behind the picture, so typing works straight away.
            // On another thread, because a slow app could otherwise stall the animation.
            IntPtr next = neighbor[target + 1];
            if (target != 0) ThreadPool.QueueUserWorkItem(delegate { Windows.Activate(next); });
        }

        void Settle(int to, double v)
        {
            // Keep the finger's speed going into the finish, but never so fast that it overshoots.
            target = to;
            double limit = Feel.SpringSpeed * Math.Abs(pos - target);
            velocity = Math.Max(-limit, Math.Min(limit, v));
            settling = true;
        }

        void OnIdle(object sender, EventArgs e)
        {
            Native.MSG msg;
            while (running && (!resting || PeekMoving) && !Native.PeekMessage(out msg, IntPtr.Zero, 0, 0, 0)) Step();
        }

        void Step()
        {
            double now = clock.Elapsed.TotalSeconds, dt = Math.Min(0.05, now - lastStep);
            lastStep = now;
            Gesture.CheckTimeout();
            if (settling)
            {
                // Critically damped spring: quick start, long soft landing, no bounce.
                double w = Feel.SpringSpeed, x = pos - target, c = velocity + w * x, e = Math.Exp(-w * dt);
                pos = target + (x + c * dt) * e;
                velocity = (velocity - w * c * dt) * e;
                if (Math.Abs(pos - target) * area.Width < 0.6) pos = target;
            }
            bool peekDone = AdvancePeek(dt);
            Place();
            Native.DwmFlush(); // wait for the screen's next refresh
            bool done = settling && pos == target;
            if (done) { if (overview && target == 1) Rest(); else Stop(); }
            if (peekDone) PeekArrived();
            if (OnStep != null) OnStep(pos, !done);
        }

        void Stop()
        {
            Native.ShowWindow(Handle, 0);
            foreach (Thumb t in thumbs) Native.DwmUnregisterThumbnail(t.Id);
            thumbs.Clear();
            EndOverview();
            running = settling = false;
        }

        // Works out the previous, current and next pictures and hooks up live thumbnails for them.
        bool Build(IntPtr landing)
        {
            List<Win> windows = Gather(landing);
            List<Win> pages = windows.FindAll(delegate(Win w) { return w.Page; });
            if (pages.Count == 0) return false;

            UpdateOrder(pages);
            List<IntPtr> here = order.FindAll(delegate(IntPtr h) { return pages.Exists(delegate(Win w) { return w.Handle == h; }); });

            Win front = pages.Find(delegate(Win w) { return !w.Iconic; });
            if (front == null)
            {
                // Bare desktop: the window used last is one swipe to the left, and there is
                // always something to the right as well.
                IntPtr latest = MostRecent(here);
                int m = here.IndexOf(latest);
                neighbor[0] = here[m > 0 ? m - 1 : here.Count - 1];
                neighbor[1] = current = DesktopPage;
                neighbor[2] = latest;
            }
            else
            {
                int i = here.IndexOf(current);
                if (i < 0) { current = front.Handle; i = here.IndexOf(current); }
                neighbor[0] = i > 0 ? here[i - 1] : IntPtr.Zero;
                neighbor[1] = current;
                neighbor[2] = i < here.Count - 1 ? here[i + 1] : IntPtr.Zero;
            }

            Native.MONITORINFO mi = new Native.MONITORINFO();
            mi.cbSize = 40;
            Native.GetMonitorInfo(monitor, ref mi);
            bool[] full = new bool[3];
            bool anyFull = false;
            for (int p = 0; p < 3; p++)
            {
                Win w = pages.Find(delegate(Win x) { return x.Handle == neighbor[p]; });
                full[p] = w != null && !w.Max && w.Frame.Contains(mi.rcMonitor);
                anyFull |= full[p];
            }
            area = anyFull ? mi.rcMonitor : mi.rcWork;

            List<Thumb> old = thumbs;
            thumbs = new List<Thumb>();
            IntPtr desktop = Native.FindWindow("Progman", null), taskbar = Native.FindWindow("Shell_TrayWnd", null);
            for (int p = 0; p < 3; p++)
            {
                if (neighbor[p] == IntPtr.Zero) continue;
                IntPtr top = neighbor[p];
                // What the screen will look like with this window in front: the window and its
                // dialogs, then everything behind it down to the first one that fills the screen.
                List<Win> stack = new List<Win>();
                stack.AddRange(windows.FindAll(delegate(Win w) { return w.Handle == top || w.Root == top; }));
                stack.AddRange(windows.FindAll(delegate(Win w) { return w.Handle != top && w.Root != top && !w.Iconic; }));
                int bottom = stack.FindIndex(delegate(Win w) { return w.Page && w.Frame.Contains(full[p] ? mi.rcMonitor : mi.rcWork); });
                if (bottom < 0) AddThumb(desktop, p - 1, null);
                for (int k = bottom < 0 ? stack.Count - 1 : bottom; k >= 0; k--) AddThumb(stack[k].Handle, p - 1, stack[k]);
                if (anyFull && !full[p]) AddThumb(taskbar, p - 1, null);
            }
            foreach (Thumb t in old) Native.DwmUnregisterThumbnail(t.Id);
            return true;
        }

        // Closed windows leave the order; new ones join at the right-hand end.
        void UpdateOrder(List<Win> pages)
        {
            order.RemoveAll(delegate(IntPtr h) { return !Native.IsWindow(h); });
            foreach (Win w in pages) if (!order.Contains(w.Handle)) order.Add(w.Handle);
        }

        void AddThumb(IntPtr h, int page, Win w)
        {
            if (h == IntPtr.Zero) return;
            Native.RECT r;
            if (w != null) r = w.Rect; else Native.GetWindowRect(h, out r);
            Thumb t = new Thumb();
            if (Native.DwmRegisterThumbnail(Handle, h, out t.Id) != 0) return;
            Native.SIZE size;
            Native.DwmQueryThumbnailSourceSize(t.Id, out size);
            // Some windows hand over only their visible frame, without the invisible border.
            if (w != null && size.cx == w.Frame.Width && size.cy == w.Frame.Height) r = w.Frame;

            if (Trace != null) Trace.AppendFormat("  page {0} {1} rect {2} frame {3} source {4}x{5}\r\n", page, w == null ? "shell" : "window", r, w == null ? r : w.Frame, size.cx, size.cy);
            Native.RECT seen = r.Intersect(area);
            if (seen.Width <= 0 || seen.Height <= 0) { Native.DwmUnregisterThumbnail(t.Id); return; }
            t.Page = page;
            // Crops are measured from the full window, invisible border included.
            t.Cropped = !seen.Contains(r);
            t.Source = w != null ? seen.Offset(-w.Rect.Left, -w.Rect.Top) : seen.Offset(-r.Left, -r.Top);
            t.Dest = seen.Offset(-area.Left, -area.Top);
            thumbs.Add(t);
        }

        void Place()
        {
            if (overview) { PlaceTiles(); return; }
            double stride = area.Width * (1 + Feel.GapFraction);
            foreach (Thumb t in thumbs)
            {
                int x = (int)Math.Round((t.Page - pos) * stride);
                if (x == t.LastX) continue;
                t.LastX = x;
                Native.DWM_THUMBNAIL_PROPERTIES p = new Native.DWM_THUMBNAIL_PROPERTIES();
                p.dwFlags = 0x1u | 0x4 | 0x8 | 0x10 | (t.Cropped ? 0x2u : 0);
                p.rcDestination = t.Dest.Offset(x, 0);
                p.rcSource = t.Source;
                p.opacity = 255;
                p.fVisible = Math.Abs(x) < area.Width ? 1 : 0;
                p.fSourceClientAreaOnly = 0;
                Native.DwmUpdateThumbnailProperties(t.Id, ref p);
            }
        }

        // Tests: show a given point of the movement.
        public void JumpTo(double p) { pos = p; Place(); }

        // Tests: the front window's place on screen.
        public Rectangle FrontWindow(int page)
        {
            if (overview) { Native.RECT r = tiles[tiles.Count - 1].Now; return Rectangle.FromLTRB(r.Left + area.Left, r.Top + area.Top, r.Right + area.Left, r.Bottom + area.Top); }
            Thumb t = thumbs.FindLast(delegate(Thumb x) { return x.Page == page; });
            return Rectangle.FromLTRB(t.Dest.Left + area.Left, t.Dest.Top + area.Top, t.Dest.Right + area.Left, t.Dest.Bottom + area.Top);
        }

        public string Describe()
        {
            return string.Format("area {0}x{1}, {2} thumbnails, order: {3}", area.Width, area.Height, thumbs.Count,
                string.Join(" | ", order.ConvertAll<string>(Windows.TitleOf).ToArray()));
        }
    }

    // ---------------------------------------------------------------- Tests

    static class TestTools
    {
        public static void RunTestWindow(string[] args)
        {
            int n = int.Parse(args[1]);
            Color[] colors = { Color.SteelBlue, Color.SeaGreen, Color.IndianRed, Color.DarkOrange };
            Form f = new Form();
            f.Text = "SwipeTest " + n;
            f.BackColor = colors[(n - 1) % colors.Length];
            Label l = new Label();
            l.Text = n.ToString();
            l.Dock = DockStyle.Fill;
            l.TextAlign = ContentAlignment.MiddleCenter;
            l.Font = new Font("Segoe UI", 160);
            l.ForeColor = Color.White;
            if (args.Length > 3 && args[3] == "text")
            {
                // Small print, to judge how sharp the shrunken pictures are.
                StringBuilder s = new StringBuilder();
                for (int i = 1; i <= 60; i++) s.AppendFormat("{0}. The quick brown fox jumps over the lazy dog while 1234567890 windows slide by, again and again.   window {1}, line {0}\r\n", i, n);
                l.Text = s.ToString();
                l.TextAlign = ContentAlignment.TopLeft;
                l.Font = new Font("Segoe UI", 11);
                l.ForeColor = Color.Black;
                l.BackColor = Color.White;
            }
            f.Controls.Add(l);
            f.Size = new Size(1200, 800);
            f.StartPosition = FormStartPosition.CenterScreen;
            if (args.Length > 2 && args[2] == "max") f.WindowState = FormWindowState.Maximized;
            if (args.Length > 2 && args[2] == "min") f.WindowState = FormWindowState.Minimized;
            if (args.Length > 2 && args[2] == "edge") { f.StartPosition = FormStartPosition.Manual; f.Location = new Point(-300, 700); }
            // Shows in the title how many spaces were typed; Backspace clears it.
            int typed = 0;
            f.KeyPreview = true;
            f.KeyPress += delegate(object sender, KeyPressEventArgs e)
            {
                typed = e.KeyChar == (char)32 ? typed + 1 : 0;
                f.Text = "SwipeTest " + n + (typed > 0 ? " typed " + typed : "");
            };
            System.Windows.Forms.Timer t = new System.Windows.Forms.Timer();
            t.Interval = 60000; // never outlive a failed test
            t.Tick += delegate { f.Close(); };
            t.Start();
            Application.Run(f);
        }

        public static void RunDiag(string log, int seconds)
        {
            StringBuilder s = new StringBuilder();
            Slider slider = new Slider(null);
            TouchpadReader pad = new TouchpadReader(slider.Handle);
            slider.RawInput = pad.Handle;
            int frames = 0, most = 0;
            pad.Frame = delegate(List<Contact> c, double t)
            {
                frames++;
                most = Math.Max(most, c.Count);
                if (frames <= 5)
                    foreach (Contact k in c) s.AppendFormat("  frame {0} t={1:0.000} id={2} x={3:0.000} y={4:0.000} down={5}\r\n", frames, t, k.Id, k.X, k.Y, k.Down);
            };
            System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
            timer.Interval = seconds * 1000;
            timer.Tick += delegate { Application.ExitThread(); };
            timer.Start();
            Application.Run();
            File.WriteAllText(log, pad.Description + string.Format("reports {0}, frames {1}, most fingers {2}\r\n", pad.ReportsSeen, frames, most) + s);
        }

        // Compares the screen at rest with the first picture of a slide. They should be identical.
        public static void RunMatch(string filter, string log, string mode)
        {
            Windows.TitleFilter = filter;
            Slider slider = new Slider(null);
            slider.Trace = new StringBuilder();
            Rectangle b = Screen.PrimaryScreen.Bounds;
            int[] before = Grab(b);
            if (mode == "away")
            {
                // Minimize the matching windows, then swipe one in: it should look as it did before.
                foreach (Win w in Windows.OnMonitor(IntPtr.Zero, IntPtr.Zero)) Native.ShowWindow(w.Handle, 6);
                Thread.Sleep(900);
            }
            if (!(mode == "overview" || mode == "zoom" ? slider.BeginOverview(true) : slider.BeginDrag())) { File.WriteAllText(log, "no windows\r\n"); return; }
            if (mode == "away") slider.JumpTo(1);
            if (mode == "zoom") slider.ZoomInAndOut(filter + " 3");
            for (int i = 0; i < 3; i++) Native.DwmFlush();
            int[] after = Grab(b);
            Rectangle inner = slider.FrontWindow(mode == "away" ? 1 : 0);
            inner.Inflate(-14, -14); // leave out rounded corners
            int inside = 0;
            int changed = 0, x0 = int.MaxValue, y0 = int.MaxValue, x1 = -1, y1 = -1, black = 0;
            for (int i = 0; i < after.Length; i++)
            {
                int p = before[i], q = after[i];
                if ((q & 0xFFFFFF) == 0) black++;
                int d = Math.Abs((p >> 16 & 255) - (q >> 16 & 255)) + Math.Abs((p >> 8 & 255) - (q >> 8 & 255)) + Math.Abs((p & 255) - (q & 255));
                if (d <= 24) continue;
                changed++;
                if (inner.Contains(i % b.Width, i / b.Width)) inside++;
                x0 = Math.Min(x0, i % b.Width); x1 = Math.Max(x1, i % b.Width);
                y0 = Math.Min(y0, i / b.Width); y1 = Math.Max(y1, i / b.Width);
            }
            File.WriteAllText(log, string.Format("changed {0:0.00}% within x {1}..{2}, y {3}..{4}; pure black {5:0.0}%; changed pixels inside the front window: {6} of {7}\r\n",
                100.0 * changed / after.Length, x0, x1, y0, y1, 100.0 * black / after.Length, inside, inner.Width * inner.Height) + slider.Trace);
        }

        static int[] Grab(Rectangle b)
        {
            using (Bitmap bmp = new Bitmap(b.Width, b.Height, PixelFormat.Format32bppRgb))
            {
                using (Graphics g = Graphics.FromImage(bmp)) g.CopyFromScreen(b.Location, Point.Empty, b.Size);
                BitmapData d = bmp.LockBits(new Rectangle(Point.Empty, b.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
                int[] px = new int[b.Width * b.Height];
                Marshal.Copy(d.Scan0, px, 0, px.Length);
                bmp.UnlockBits(d);
                return px;
            }
        }

        static void Shoot(string folder, string name)
        {
            Rectangle b = Screen.PrimaryScreen.Bounds;
            using (Bitmap full = new Bitmap(b.Width, b.Height, PixelFormat.Format32bppRgb))
            {
                using (Graphics g = Graphics.FromImage(full)) g.CopyFromScreen(b.Location, Point.Empty, b.Size);
                using (Bitmap small = new Bitmap(full, b.Width / 3, b.Height / 3)) small.Save(Path.Combine(folder, name + ".png"), ImageFormat.Png);
            }
        }

        // Part of the screen at its real size, to check sharpness.
        static void ShootDetail(string folder, string name, Point center)
        {
            using (Bitmap part = new Bitmap(620, 380, PixelFormat.Format32bppRgb))
            {
                using (Graphics g = Graphics.FromImage(part)) g.CopyFromScreen(new Point(Math.Max(0, center.X - 310), Math.Max(0, center.Y - 190)), Point.Empty, part.Size);
                part.Save(Path.Combine(folder, name + ".png"), ImageFormat.Png);
            }
        }

        // One made-up swipe, sent at a real touchpad's pace. Distances are shares of the pad's width.
        static void Swipe(Slider slider, Stopwatch pen, double x, double ms, int fingers, double y)
        {
            int steps = Math.Max(4, (int)(ms / 8));
            Stopwatch sw = Stopwatch.StartNew();
            for (int i = 0; i <= steps + 1; i++)
            {
                List<Contact> c = new List<Contact>();
                double f = Math.Min(1, (double)i / steps);
                for (int k = 0; k < fingers; k++)
                {
                    Contact t = new Contact();
                    t.Id = k;
                    t.X = 0.4 + k * 0.1 + x * f;
                    t.Y = 0.3 + y * f;
                    t.Down = i <= steps;
                    c.Add(t);
                }
                double scan = pen.Elapsed.TotalSeconds % 6.5536; // the pad's own clock
                slider.BeginInvoke((Action)delegate { slider.Gesture.OnFrame(c, scan); });
                while (sw.Elapsed.TotalMilliseconds < (i + 1) * ms / steps) Thread.Sleep(1);
            }
        }

        // Mission Control with a given number of windows open, titled "<filter> 1", "<filter> 2" and so on.
        public static void RunMany(string filter, string folder, int count)
        {
            Windows.TitleFilter = filter;
            Slider slider = new Slider(null);
            StringBuilder log = new StringBuilder();
            Stopwatch clock = Stopwatch.StartNew();
            List<double> gaps = new List<double>();
            double lastTime = 0;
            bool wasRunning = false;
            slider.OnStep = delegate(double pos, bool running)
            {
                double now = clock.Elapsed.TotalMilliseconds;
                if (wasRunning) gaps.Add(now - lastTime);
                wasRunning = running && slider.View.IndexOf(" open") < 0;
                lastTime = now;
            };
            Action wait = delegate
            {
                Thread.Sleep(150);
                string v = "moving";
                for (int i = 0; i < 80 && v.IndexOf("moving") >= 0; i++) { Thread.Sleep(20); slider.Invoke((Action)delegate { v = slider.View; }); }
            };
            Thread driver = new Thread(delegate()
            {
                Stopwatch pen = Stopwatch.StartNew();
                Thread.Sleep(300);
                Swipe(slider, pen, 0, 250, 3, -0.25); wait();
                string pick = filter + " " + count;
                slider.Invoke((Action)delegate
                {
                    string layout = slider.CheckLayout(count);
                    log.AppendFormat("{0}  {1}\r\n", layout.StartsWith("ok") ? "pass" : "FAIL", layout);
                    Shoot(folder, "many" + count);
                    Point p = slider.CenterOf(pick);
                    ShootDetail(folder, "many" + count + (Zoomer.Off ? "-plain" : "") + "-detail", p);
                    IntPtr l = new IntPtr(p.Y << 16 | p.X);
                    Native.PostMessage(slider.Handle, 0x200, IntPtr.Zero, l);
                    Native.PostMessage(slider.Handle, 0x201, new IntPtr(1), l);
                    Native.PostMessage(slider.Handle, 0x202, IntPtr.Zero, l);
                });
                wait();
                slider.Invoke((Action)delegate
                {
                    string front = Windows.TitleOf(Native.GetForegroundWindow());
                    log.AppendFormat("{0}  clicked {1}, front: {2}, {3}\r\n", front == pick && slider.View == "closed" ? "pass" : "FAIL", pick, front, slider.View);
                });
                for (int i = 0; i < 2; i++) { Swipe(slider, pen, 0, 250, 3, -0.25); wait(); Swipe(slider, pen, 0, 250, 3, 0.25); wait(); }
                slider.Invoke((Action)delegate { Application.ExitThread(); });
            });
            driver.IsBackground = true;
            driver.Start();
            Application.Run();
            gaps.Sort();
            log.AppendFormat("      {0} frames, median {1:0.0} ms, 95th percentile {2:0.0} ms, worst {3:0.0} ms, over 25 ms: {4}\r\n",
                gaps.Count, gaps[gaps.Count / 2], gaps[(int)(gaps.Count * 0.95)], gaps[gaps.Count - 1], gaps.FindAll(delegate(double g) { return g > 25; }).Count);
            File.WriteAllText(Path.Combine(folder, "many" + count + ".log"), log.ToString());
        }

        // Same as Win+D. It is a toggle, so go again if it brought windows back instead.
        static void ShowDesktop()
        {
            Type t = Type.GetTypeFromProgID("Shell.Application");
            Stopwatch took = Stopwatch.StartNew();
            for (int i = 1; i <= 3; i++)
            {
                t.InvokeMember("ToggleDesktop", System.Reflection.BindingFlags.InvokeMethod, null, Activator.CreateInstance(t), null);
                // Give slow windows time to go: toggling again too early would bring them all back.
                for (int k = 0; k < 40; k++)
                {
                    Thread.Sleep(50);
                    if (Windows.OnMonitor(IntPtr.Zero, IntPtr.Zero).Exists(delegate(Win w) { return w.Page && !w.Iconic; })) continue;
                    desktopShown += string.Format("      desktop shown after {0} toggle(s), {1} ms\r\n", i, took.ElapsedMilliseconds);
                    Thread.Sleep(500);
                    return;
                }
            }
            desktopShown += "FAIL  could not show the desktop\r\n";
        }

        static string desktopShown = "";

        // Holding Space in Mission Control and App Expose.
        static void ZoomScript(Slider slider, Stopwatch pen, StringBuilder log, string filter, string folder, Action<string, string, string> check, Action<string> click, Action settle)
        {
            string all = "all windows open, showing 1,2,3,4";
            bool held = false;
            Func<bool> real = slider.IsSpaceDown;
            Action esc = delegate { slider.Invoke((Action)delegate { Native.PostMessage(slider.Handle, 0x312, new IntPtr(1), IntPtr.Zero); }); };
            Action<string> down = delegate(string title)
            {
                slider.Invoke((Action)delegate
                {
                    held = true;
                    Point p = title == null ? new Point(6, 6) : slider.SpotOf(filter + " " + title);
                    Native.PostMessage(slider.Handle, 0x200, IntPtr.Zero, new IntPtr(p.Y << 16 | p.X));
                    Native.PostMessage(slider.Handle, 0x312, new IntPtr(2), IntPtr.Zero);
                });
            };
            Action up = delegate { slider.Invoke((Action)delegate { held = false; }); };
            Action<bool, byte> press = delegate(bool on, byte key) { Native.keybd_event(key, 0, on ? 0u : 2u, IntPtr.Zero); };
            Action<string> aim = delegate(string title) { slider.Invoke((Action)delegate { Cursor.Position = slider.PointToScreen(slider.SpotOf(filter + " " + title)); }); Thread.Sleep(80); };
            Action<string> zoomed = delegate(string title)
            {
                slider.Invoke((Action)delegate
                {
                    string z = slider.CheckZoom(filter + " " + title);
                    log.AppendFormat("{0}  {1}\r\n", z.StartsWith("ok") ? "pass" : "FAIL", z);
                    if (folder != null) ShootDetail(folder, "zoom" + title + (Zoomer.Off ? "-plain" : ""), slider.CenterOf(filter + " " + title));
                });
            };
            Action<string, bool> space = delegate(string what, bool ours) { slider.Invoke((Action)delegate { log.AppendFormat("{0}  {1}\r\n", slider.SpaceReady == ours ? "pass" : "FAIL", what); }); };
            Action open = delegate { Swipe(slider, pen, 0, 250, 3, -0.25); settle(); };

            // With the real pointer and the real key.
            Point mouse = Cursor.Position;
            open(); aim("1"); press(true, 0x20); settle(); check("real Space held on 1", all + ", zoomed 1", "1"); zoomed("1");
            for (int i = 0; i < 12; i++) { Thread.Sleep(40); press(true, 0x20); } // the key repeats while held
            check("stays while held", all + ", zoomed 1", "1");
            press(false, 0x20); settle(); check("let go: back", all, "1");
            aim("3"); press(true, 0x20); settle(); click(filter + " 3");
            for (int i = 0; i < 12; i++) { Thread.Sleep(40); press(true, 0x20); }
            settle(); check("click opens it; the held key types nothing", "closed", "3");
            press(false, 0x20); Thread.Sleep(80); space("Space is given back after letting go", false);
            press(true, 0x20); press(false, 0x20); Thread.Sleep(120); check("Space types again afterwards", "closed", "3 typed 1");
            press(true, 0x08); press(false, 0x08); Thread.Sleep(80);
            Cursor.Position = mouse;

            slider.Invoke((Action)delegate { slider.IsSpaceDown = delegate { return held; }; });
            open(); down("2"); settle(); check("held on 2", all + ", zoomed 2", "3"); zoomed("2");
            up(); settle(); check("let go: back", all, "3");
            down("4"); Thread.Sleep(50); up(); settle(); check("quick tap", all, "3");
            down("2"); settle(); up(); Thread.Sleep(30); down("4"); settle(); check("straight on to another", all + ", zoomed 4", "3"); zoomed("4");
            up(); Thread.Sleep(30); down("2"); Thread.Sleep(20); up(); settle(); check("let go before its turn", all, "3");
            down("1"); settle(); esc(); settle(); check("Esc while held puts it back", all, "3");
            up(); Thread.Sleep(50); down("1"); settle(); click(null); settle(); check("click outside puts it back", all, "3");
            up(); Thread.Sleep(50); down("2"); settle(); Swipe(slider, pen, 0, 250, 3, 0.25); settle(); check("swipe down puts it back", all, "3");
            up(); Thread.Sleep(50); down(null); settle(); check("Space on empty space does nothing", all, "3");
            up(); Thread.Sleep(50); down("1"); settle();
            slider.Invoke((Action)delegate { Windows.Activate(slider.WindowNamed(filter + " 2")); });
            settle(); check("another window comes forward", "closed", "2"); space("Space is kept while still held", true);
            up(); Thread.Sleep(80); space("and given back after letting go", false);
            Swipe(slider, pen, 0, 250, 3, 0.25); settle(); down("3"); settle(); check("app view", "app view open, showing 1,2,3, zoomed 3", "2"); zoomed("3");
            up(); settle(); check("let go: back", "app view open, showing 1,2,3", "2");
            esc(); settle(); check("Esc closes", "closed", "2");
            slider.Invoke((Action)delegate { slider.IsSpaceDown = real; });
        }

        // What swipes do after Win+D. Expects windows 1 (max), 2 and 3, plus 4, which starts out minimized.
        static void DesktopScript(Slider slider, Stopwatch pen, StringBuilder log, string filter, Action<string, string, string> check, Action<string> click, Action settle)
        {
            Action toggle = delegate
            {
                slider.Invoke((Action)ShowDesktop);
            };
            Func<string, string> place = delegate(string n) { string r = ""; slider.Invoke((Action)delegate { r = slider.PlaceOf(filter + " " + n); }); return r; };
            Action<string, string> same = delegate(string what, string pair)
            {
                string[] p = pair.Split(new char[] { '|' });
                log.AppendFormat("{0}  {1}: {2} / {3}\r\n", p[0] == p[1] ? "pass" : "FAIL", what, p[0], p[1]);
            };
            const string all = "all windows open, showing 1,2,3", home = "Program Manager";
            string one = place("1"), two = place("2");
            toggle(); check("Win+D", "closed", home);
            same("remembers where 1 goes back to", one + "|" + place("1"));
            same("remembers where 2 goes back to", two + "|" + place("2"));
            Swipe(slider, pen, -0.45, 260, 3, 0); settle(); check("desktop, swipe left: last used window", "closed", "1");
            same("1 came back where it was", one + "|" + place("1"));
            Swipe(slider, pen, -0.45, 260, 3, 0); settle(); check("swipe left again: next window", "closed", "2|3");
            Swipe(slider, pen, 0.45, 260, 3, 0); settle(); check("swipe right: back", "closed", "1");
            toggle(); Swipe(slider, pen, 0, 250, 3, -0.25); settle(); check("desktop, swipe up", all, home);
            slider.Invoke((Action)delegate
            {
                slider.IsSpaceDown = delegate { return slider.View != "closed"; }; // let go once it has opened
                Point p = slider.CenterOf(filter + " 2");
                Native.PostMessage(slider.Handle, 0x200, IntPtr.Zero, new IntPtr(p.Y << 16 | p.X));
                Native.PostMessage(slider.Handle, 0x312, new IntPtr(2), IntPtr.Zero);
            });
            settle(); check("Space on 2, still minimized", "all windows open, showing 1,2,3, zoomed 2", home);
            slider.Invoke((Action)delegate { string z = slider.CheckZoom(filter + " 2"); log.AppendFormat("{0}  {1}\r\n", z.StartsWith("ok") ? "pass" : "FAIL", z); });
            click(filter + " 2"); settle(); check("click window 2", "closed", "2");
            same("2 came back where it was", two + "|" + place("2"));
            toggle(); Swipe(slider, pen, 0, 250, 3, 0.25); settle(); check("desktop, swipe down", "app view open, showing 1,2,3", home);
            slider.Invoke((Action)delegate { Native.PostMessage(slider.Handle, 0x312, new IntPtr(1), IntPtr.Zero); });
            settle(); check("Esc: still on the desktop", "closed", home);
            Swipe(slider, pen, 0.45, 260, 3, 0); settle(); check("desktop, swipe right", "closed", "1|2|3");
            Swipe(slider, pen, 0, 250, 3, -0.25); settle(); check("one window reopened, swipe up: all still there", all, null);
            Swipe(slider, pen, 0, 250, 3, 0.25); settle();
            slider.Invoke((Action)delegate { foreach (string n in new string[] { "2", "3", "1" }) Windows.Activate(slider.WindowNamed(filter + " " + n)); });
            Thread.Sleep(600);
            slider.Invoke((Action)delegate { Native.ShowWindow(slider.WindowNamed(filter + " 3"), 6); Windows.Activate(slider.WindowNamed(filter + " 1")); });
            Thread.Sleep(600); Swipe(slider, pen, 0, 250, 3, -0.25); settle(); check("3 minimized by hand stays away", "all windows open, showing 1,2", "1");
            Swipe(slider, pen, 0, 250, 3, 0.25); settle();
        }

        // Mission Control and App Expose. Expects windows 1 (max), 2, 3 and 4, where 4 is another app.
        public static void RunOverview(string filter, string folder, bool capture, string script)
        {
            Windows.TitleFilter = filter;
            Slider slider = new Slider(null);
            StringBuilder log = new StringBuilder();
            Stopwatch clock = Stopwatch.StartNew();
            List<double> gaps = new List<double>();
            double lastTime = 0;
            bool wasRunning = false;
            int shot = 0;
            StringBuilder slow = new StringBuilder();
            slider.OnStep = delegate(double pos, bool running)
            {
                double now = clock.Elapsed.TotalMilliseconds;
                if (wasRunning) { gaps.Add(now - lastTime); if (now - lastTime > 30) slow.AppendFormat("  slow frame {0:0} ms at {1:0.00} ({2})\r\n", now - lastTime, pos, slider.View); }
                wasRunning = running && slider.View.IndexOf(" open") < 0;
                if (capture && script == "desktop" && running && shot < 12 && Math.Abs(Math.Abs(pos) - 0.6) < 0.1) { Shoot(folder, string.Format("move{0:00}", ++shot)); now = clock.Elapsed.TotalMilliseconds; }
                lastTime = now;
            };
            Thread driver = new Thread(delegate()
            {
                Stopwatch pen = Stopwatch.StartNew();
                Action<string, string, string> check = delegate(string what, string view, string front)
                {
                    slider.Invoke((Action)delegate
                    {
                        string v = slider.View, f = Windows.TitleOf(Native.GetForegroundWindow());
                        bool ok = v == view && (front == null || f == front || Array.IndexOf(front.Split(new char[] { '|' }), f.Replace(filter + " ", "")) >= 0);
                        log.AppendFormat("{0}  {1}: {2}; front: {3}\r\n", ok ? "pass" : "FAIL", what, v, f);
                        if (capture && v != "closed") Shoot(folder, string.Format("view{0:00}", ++shot));
                    });
                };
                Action settle = delegate
                {
                    Thread.Sleep(150); // let the last messages arrive
                    string v = "moving";
                    for (int i = 0; i < 80 && (v == "slide" || v.IndexOf("moving") >= 0); i++)
                    {
                        Thread.Sleep(20);
                        slider.Invoke((Action)delegate { v = slider.View; });
                    }
                };
                Action<string> click = delegate(string title)
                {
                    slider.Invoke((Action)delegate
                    {
                        Point p = title == null ? new Point(6, 6) : slider.CenterOf(title);
                        IntPtr l = new IntPtr(p.Y << 16 | p.X), hit = Native.WindowFromPoint(slider.PointToScreen(p));
                        log.AppendFormat("      click lands on the overlay: {0}; Esc available: {1}; overlap: {2}\r\n", hit == slider.Handle, slider.EscapeReady, slider.TilesOverlap());
                        Native.PostMessage(slider.Handle, 0x200, IntPtr.Zero, l);
                        if (capture) { Application.DoEvents(); Native.DwmFlush(); Native.DwmFlush(); Shoot(folder, string.Format("hover{0:00}", ++shot)); }
                        Native.PostMessage(slider.Handle, 0x201, new IntPtr(1), l);
                        Native.PostMessage(slider.Handle, 0x202, IntPtr.Zero, l);
                    });
                };
                Thread.Sleep(300);
                if (script != "overview")
                {
                    if (script == "desktop") DesktopScript(slider, pen, log, filter, check, click, settle);
                    else ZoomScript(slider, pen, log, filter, capture ? folder : null, check, click, settle);
                    slider.Invoke((Action)delegate { Application.ExitThread(); });
                    return;
                }
                string all = "all windows open, showing 1,2,3,4", app = "app view open, showing 1,2,3";
                Swipe(slider, pen, 0, 250, 3, -0.25); settle(); check("swipe up", all, "1");
                Swipe(slider, pen, 0, 100, 3, -0.10); Thread.Sleep(150); check("swipe up again does nothing", all, "1");
                Swipe(slider, pen, 0.3, 150, 3, 0); Thread.Sleep(150); check("sideways while open does nothing", all, "1");
                Swipe(slider, pen, 0, 250, 3, 0.25); settle(); check("swipe down closes", "closed", "1");
                Swipe(slider, pen, 0, 60, 3, -0.10); settle(); check("quick flick up", all, "1");
                click(filter + " 2"); settle(); check("click window 2", "closed", "2");
                Swipe(slider, pen, 0, 250, 3, 0.25); settle(); check("swipe down: app view", app, "2");
                click(null); settle(); check("click empty space", "closed", "2");
                Swipe(slider, pen, 0, 500, 3, -0.08); settle(); check("short slow swipe falls back", "closed", "2");
                Swipe(slider, pen, 0, 200, 3, -0.25); settle();
                slider.Invoke((Action)delegate { Native.PostMessage(slider.Handle, 0x312, new IntPtr(1), IntPtr.Zero); });
                settle(); check("Esc", "closed", "2");
                Swipe(slider, pen, -0.3, 120, 3, 0); Thread.Sleep(60);
                Swipe(slider, pen, 0, 200, 3, -0.25); settle(); check("slide, then up before it lands", all, null);
                Swipe(slider, pen, 0, 200, 3, 0.25); Thread.Sleep(60);
                Swipe(slider, pen, 0, 200, 3, 0.25); settle(); check("down twice: app view", slider.View.StartsWith("app view open") ? slider.View : app, null);
                slider.Invoke((Action)delegate { Windows.Activate(slider.WindowNamed(filter + " 4")); });
                settle(); check("another app comes forward: closes", "closed", "4");
                Swipe(slider, pen, 0, 200, 3, 0.25); settle(); check("app view of the other app", "app view open, showing 4", "4");
                Swipe(slider, pen, 0, 200, 3, -0.25); settle(); check("swipe up closes it", "closed", "4");
                slider.Invoke((Action)delegate { Application.ExitThread(); });
            });
            driver.IsBackground = true;
            driver.Start();
            Application.Run();
            gaps.Sort();
            log.AppendFormat("frames {0}, median {1:0.0} ms, 95th percentile {2:0.0} ms, worst {3:0.0} ms\r\n",
                gaps.Count, gaps[gaps.Count / 2], gaps[(int)(gaps.Count * 0.95)], gaps[gaps.Count - 1]);
            File.WriteAllText(Path.Combine(folder, script + ".log"), log.ToString() + desktopShown + slow);
        }

        // Feeds made-up swipes through the real gesture and drawing code.
        public static void RunSimulation(string filter, string folder, bool capture)
        {
            Windows.TitleFilter = filter;
            Slider slider = new Slider(null);
            StringBuilder log = new StringBuilder();
            Stopwatch clock = Stopwatch.StartNew();
            List<double> gaps = new List<double>();
            double lastTime = 0, lastShot = 99;
            int shot = 0;
            bool wasRunning = false;
            slider.OnStep = delegate(double pos, bool running)
            {
                double now = clock.Elapsed.TotalMilliseconds;
                if (wasRunning) gaps.Add(now - lastTime);
                wasRunning = running;
                if (capture && running && Math.Abs(pos - lastShot) > 0.24)
                {
                    lastShot = pos;
                    Shoot(folder, string.Format("shot{0:00}_{1:0.00}", ++shot, pos));
                    log.AppendFormat("  shot {0} at {1:0.000}\r\n", shot, pos);
                    now = clock.Elapsed.TotalMilliseconds;
                }
                lastTime = now;
            };

            Thread driver = new Thread(delegate()
            {
                // travel (share of pad width), duration in ms, fingers, vertical travel, pause after in ms
                double[][] swipes = {
                    new double[] { -0.45, 260, 3, 0, 900 },   // next
                    new double[] { -0.12, 70, 3, 0, 900 },    // short flick, next
                    new double[] { -0.45, 260, 3, 0, 900 },   // at the end: stretch and return
                    new double[] { 0.10, 600, 3, 0, 900 },    // slow and short: returns
                    new double[] { 0.45, 260, 4, 0, 300 },     // four fingers: ignored
                    new double[] { 0.30, 120, 3, 0, 150 },     // back
                    new double[] { 0.30, 120, 3, 0, 900 } };  // back again before the first finishes
                Stopwatch pen = Stopwatch.StartNew();
                Thread.Sleep(500);
                foreach (double[] s in swipes)
                {
                    Swipe(slider, pen, s[0], s[1], (int)s[2], s[3]);
                    Thread.Sleep((int)s[4]);
                    double[] copy = s;
                    slider.Invoke((Action)delegate
                    {
                        log.AppendFormat("travel {0,5:0.00} in {1,3} ms, {2} fingers, vertical {3:0.0} -> front: {4}\r\n",
                            copy[0], copy[1], copy[2], copy[3], Windows.TitleOf(Native.GetForegroundWindow()));
                    });
                }
                slider.Invoke((Action)delegate { log.AppendLine(slider.Describe()); Application.ExitThread(); });
            });
            driver.IsBackground = true;
            driver.Start();
            Application.Run();

            gaps.Sort();
            if (gaps.Count > 0)
                log.AppendFormat("frames {0}, median {1:0.0} ms, 95th percentile {2:0.0} ms, worst {3:0.0} ms\r\n",
                    gaps.Count, gaps[gaps.Count / 2], gaps[(int)(gaps.Count * 0.95)], gaps[gaps.Count - 1]);
            File.WriteAllText(Path.Combine(folder, capture ? "capture.log" : "simulate.log"), log.ToString());
        }
    }

    // ---------------------------------------------------------------- Win32

    static class Native
    {
        public const int HIDP_OK = 0x00110000;

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT
        {
            public int Left, Top, Right, Bottom;
            public override string ToString() { return string.Format("({0},{1})-({2},{3})", Left, Top, Right, Bottom); }
            public int Width { get { return Right - Left; } }
            public int Height { get { return Bottom - Top; } }
            public RECT Offset(int x, int y)
            {
                RECT r; r.Left = Left + x; r.Top = Top + y; r.Right = Right + x; r.Bottom = Bottom + y; return r;
            }
            public RECT Intersect(RECT o)
            {
                RECT r;
                r.Left = Math.Max(Left, o.Left); r.Top = Math.Max(Top, o.Top);
                r.Right = Math.Min(Right, o.Right); r.Bottom = Math.Min(Bottom, o.Bottom);
                return r;
            }
            public bool Contains(RECT o) { return Left <= o.Left && Top <= o.Top && Right >= o.Right && Bottom >= o.Bottom; }
        }

        [StructLayout(LayoutKind.Sequential)] public struct SIZE { public int cx, cy; }
        [StructLayout(LayoutKind.Sequential)] public struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int x, y; public uint extra; }
        [StructLayout(LayoutKind.Sequential)] public struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }
        [StructLayout(LayoutKind.Sequential)] public struct RAWINPUTDEVICELIST { public IntPtr hDevice; public uint dwType; }
        [StructLayout(LayoutKind.Sequential)] public struct RAWINPUTDEVICE { public ushort usUsagePage, usUsage; public uint dwFlags; public IntPtr hwndTarget; }
        [StructLayout(LayoutKind.Explicit, Size = 40)] public struct INPUT { [FieldOffset(0)] public uint type; } // all zeros = empty mouse event

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        public struct DWM_THUMBNAIL_PROPERTIES
        {
            public uint dwFlags;
            public RECT rcDestination, rcSource;
            public byte opacity;
            public int fVisible, fSourceClientAreaOnly;
        }

        [StructLayout(LayoutKind.Sequential)] public struct WINDOWPLACEMENT { public int length, flags, showCmd, minX, minY, maxX, maxY; public RECT rcNormal; }

        public delegate bool EnumProc(IntPtr h, IntPtr l);
        public delegate void WinEventProc(IntPtr hook, uint e, IntPtr h, int obj, int child, uint thread, uint time);

        [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr v);
        [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, IntPtr l);
        [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] public static extern bool IsZoomed(IntPtr h);
        [DllImport("user32.dll")] public static extern bool GetWindowPlacement(IntPtr h, ref WINDOWPLACEMENT p);
        [DllImport("user32.dll")] public static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventProc cb, uint pid, uint tid, uint f);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr h, uint f);
        [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr h, uint c);
        [DllImport("user32.dll")] public static extern IntPtr GetLastActivePopup(IntPtr h);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] public static extern IntPtr GetWindowLongPtr(IntPtr h, int i);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr h, StringBuilder s, int n);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string c, string t);
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int c);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hgt, uint f);
        [DllImport("user32.dll")] public static extern bool SetLayeredWindowAttributes(IntPtr h, uint key, byte alpha, uint f);
        [DllImport("user32.dll")] public static extern IntPtr MonitorFromWindow(IntPtr h, uint f);
        [DllImport("user32.dll")] public static extern bool GetMonitorInfo(IntPtr m, ref MONITORINFO i);
        [DllImport("user32.dll")] public static extern bool PeekMessage(out MSG m, IntPtr h, uint a, uint b, uint r);
        [DllImport("user32.dll")] public static extern uint SendInput(uint n, INPUT[] i, int size);
        [DllImport("user32.dll")] public static extern uint GetRawInputDeviceList([Out] RAWINPUTDEVICELIST[] l, ref uint n, uint size);
        [DllImport("user32.dll", EntryPoint = "GetRawInputDeviceInfoW")] public static extern uint GetRawInputDeviceInfo(IntPtr h, uint cmd, IntPtr data, ref uint size);
        [DllImport("user32.dll", SetLastError = true)] public static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] d, uint n, uint size);
        [DllImport("user32.dll")] public static extern uint GetRawInputData(IntPtr h, uint cmd, IntPtr data, ref uint size, uint header);
        [DllImport("shell32.dll")] public static extern int SHQueryUserNotificationState(out int state);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] public static extern IntPtr SetWindowLongPtr(IntPtr h, int i, IntPtr v);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string c, string t);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint key);
        [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr h, int id);
        [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(Point p);
        [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] public static extern IntPtr GetDC(IntPtr h);
        [DllImport("user32.dll")] public static extern int ReleaseDC(IntPtr h, IntPtr dc);
        [DllImport("user32.dll")] public static extern bool UpdateLayeredWindow(IntPtr h, IntPtr dst, ref Point at, ref SIZE size, IntPtr src, ref Point from, uint key, ref int blend, uint f);
        [DllImport("gdi32.dll")] public static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] public static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] public static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
        [DllImport("gdi32.dll")] public static extern bool DeleteObject(IntPtr o);
        [DllImport("kernel32.dll")] public static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern bool QueryFullProcessImageName(IntPtr p, uint f, StringBuilder s, ref uint n);

        [DllImport("hid.dll")] public static extern int HidP_GetCaps(IntPtr pre, [Out] byte[] caps);
        [DllImport("hid.dll")] public static extern int HidP_GetValueCaps(int type, [Out] byte[] caps, ref ushort n, IntPtr pre);
        [DllImport("hid.dll")] public static extern int HidP_GetUsageValue(int type, ushort page, ushort coll, ushort usage, out uint value, IntPtr pre, IntPtr report, uint len);
        [DllImport("hid.dll")] public static extern int HidP_GetUsages(int type, ushort page, ushort coll, [Out] ushort[] list, ref uint n, IntPtr pre, IntPtr report, uint len);

        [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll")] public static extern void keybd_event(byte key, byte scan, uint flags, IntPtr extra);
        [DllImport("dwmapi.dll")] public static extern int DwmFlush();
        [DllImport("dwmapi.dll")] public static extern int DwmRegisterThumbnail(IntPtr dest, IntPtr src, out IntPtr id);
        [DllImport("dwmapi.dll")] public static extern int DwmUnregisterThumbnail(IntPtr id);
        [DllImport("dwmapi.dll")] public static extern int DwmQueryThumbnailSourceSize(IntPtr id, out SIZE s);
        [DllImport("dwmapi.dll")] public static extern int DwmUpdateThumbnailProperties(IntPtr id, ref DWM_THUMBNAIL_PROPERTIES p);
        [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr h, int a, ref int v, int size);
        [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr h, int a, out int v, int size);
        [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr h, int a, out RECT v, int size);
    }
}

// Keeps many shrinking window pictures smooth in Mission Control and App Expose.
//
// Windows rebuilds an ordinary live thumbnail every time its size changes, which drops frames once
// there are more than a few. Here each picture stays at its real size and DirectComposition zooms it.
// The call that puts a live thumbnail into DirectComposition is not documented by Microsoft, so if it
// ever stops working, Overview.cs goes back to resizing ordinary thumbnails.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Security;

namespace SwipeSlide
{
    sealed class Zoomer
    {
        public static bool Off; // tests: use ordinary thumbnails

        readonly IntPtr window;
        IDesktopDevice device;
        ITarget target;
        IVisual root, top;
        readonly List<Picture> pictures = new List<Picture>();

        public bool Broken { get; private set; }

        Zoomer(IntPtr window) { this.window = window; }

        // Null if this version of Windows can't do it.
        public static Zoomer Create(IntPtr window)
        {
            if (Off) return null;
            Zoomer z = new Zoomer(window);
            try
            {
                Guid iid = typeof(IDesktopDevice).GUID;
                if (DCompositionCreateDevice2(IntPtr.Zero, ref iid, out z.device) == 0 &&
                    z.device.CreateTargetForHwnd(window, true, out z.target) == 0 &&
                    z.device.CreateVisual(out z.root) == 0 &&
                    z.target.SetRoot(z.root) == 0) return z;
            }
            catch (Exception) { }
            z.Dispose();
            return null;
        }

        // One window. Zooming far out makes small print jagged, so a second picture made at the
        // final size takes over for the last stretch and while the overview is open.
        public sealed class Picture
        {
            internal IVisual Box, FullBox, SmallBox;
            internal readonly List<IVisual> Thumbs = new List<IVisual>();
            internal readonly List<IntPtr> Ids = new List<IntPtr>();
            internal SizeF Full, Small;
            internal bool UseSmall;
            internal int Overlap;
            public bool Switching { get { return Overlap > 0; } }
        }

        // Adds a live picture of a window, in front of the ones added before it.
        public Picture Add(IntPtr source, Size full, Size small)
        {
            Picture p = new Picture();
            pictures.Add(p);
            p.Full = full;
            p.Small = small;
            try
            {
                if (device.CreateVisual(out p.Box) == 0)
                {
                    p.FullBox = AddThumb(p, source, full, null);
                    if (p.FullBox != null && small.Width > 0 && small.Width < full.Width * 0.75)
                    {
                        p.SmallBox = AddThumb(p, source, small, p.FullBox);
                        if (p.SmallBox != null) p.SmallBox.SetVisible(false);
                    }
                    if (!Broken && root.AddVisual(p.Box, true, top) == 0) { top = p.Box; return p; }
                }
            }
            catch (Exception) { }
            Broken = true;
            return null;
        }

        [HandleProcessCorruptedStateExceptions, SecurityCritical]
        IVisual AddThumb(Picture p, IntPtr source, Size size, IVisual under)
        {
            try
            {
                Native.DWM_THUMBNAIL_PROPERTIES q = new Native.DWM_THUMBNAIL_PROPERTIES();
                q.dwFlags = 0x1 | 0x4 | 0x8 | 0x10 | 0x4000000; // the last one: may be transformed
                q.rcDestination.Right = size.Width;
                q.rcDestination.Bottom = size.Height;
                q.opacity = 255;
                q.fVisible = 1;
                IntPtr raw, id;
                IVisual box;
                if (DwmpCreateSharedThumbnailVisual(window, source, 2, ref q, device, out raw, out id) == 0 && raw != IntPtr.Zero)
                {
                    p.Ids.Add(id);
                    IVisual thumb = (IVisual)Marshal.GetObjectForIUnknown(raw);
                    Marshal.Release(raw);
                    p.Thumbs.Add(thumb);
                    thumb.SetBitmapInterpolationMode(1); // smooth
                    thumb.SetBorderMode(0);              // soft edges, so slow movement doesn't step
                    if (device.CreateVisual(out box) == 0 && box.AddVisual(thumb, true, null) == 0 && p.Box.AddVisual(box, true, under) == 0) return box;
                }
            }
            catch (Exception) { }
            Broken = true;
            return null;
        }

        // The small picture is used up to the given stretch.
        public void Move(Picture p, RectangleF at, float stretch)
        {
            bool small = p.SmallBox != null && at.Width <= p.Small.Width * stretch;
            if (small != p.UseSmall)
            {
                // Show both for a few frames, so there is never a gap while the new one is first drawn.
                p.UseSmall = small;
                p.Overlap = 4;
                p.FullBox.SetVisible(true);
                p.SmallBox.SetVisible(true);
            }
            else if (p.Overlap > 0 && --p.Overlap == 0) (small ? p.FullBox : p.SmallBox).SetVisible(false);
            if (!small || p.Overlap > 0) Fit(p.FullBox, at, p.Full);
            if (p.SmallBox != null && (small || p.Overlap > 0)) Fit(p.SmallBox, at, p.Small);
        }

        static void Fit(IVisual v, RectangleF at, SizeF real)
        {
            Matrix m = new Matrix();
            m.M11 = at.Width / real.Width;
            m.M22 = at.Height / real.Height;
            m.DX = at.X;
            m.DY = at.Y;
            v.SetTransform(ref m);
        }

        public void Fade(Picture p, float opacity) { p.Box.SetOpacity(opacity); }

        public void BringToFront(Picture p)
        {
            if (p.Box == top) return;
            root.RemoveVisual(p.Box);
            root.AddVisual(p.Box, true, top);
            top = p.Box;
        }

        // Everything changed since the last call appears together, in one frame.
        public void Commit() { if (device.Commit() != 0) Broken = true; }

        public void Clear()
        {
            top = null;
            root.RemoveAllVisuals();
            Commit();
            foreach (Picture p in pictures)
            {
                foreach (IntPtr id in p.Ids) Native.DwmUnregisterThumbnail(id);
                foreach (IVisual v in p.Thumbs) Marshal.ReleaseComObject(v);
                foreach (IVisual v in new IVisual[] { p.SmallBox, p.FullBox, p.Box }) if (v != null) Marshal.ReleaseComObject(v);
            }
            pictures.Clear();
        }
        public void Dispose()
        {
            if (root != null) Marshal.ReleaseComObject(root);
            if (target != null) Marshal.ReleaseComObject(target);
            if (device != null) Marshal.ReleaseComObject(device);
            root = null;
            target = null;
            device = null;
        }

        [DllImport("dcomp.dll")]
        static extern int DCompositionCreateDevice2(IntPtr rendering, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IDesktopDevice device);

        [DllImport("dwmapi.dll", EntryPoint = "#147")]
        static extern int DwmpCreateSharedThumbnailVisual(IntPtr dest, IntPtr source, uint flags, ref Native.DWM_THUMBNAIL_PROPERTIES p,
            [MarshalAs(UnmanagedType.Interface)] IDesktopDevice device, out IntPtr visual, out IntPtr id);

        [StructLayout(LayoutKind.Sequential)] public struct Matrix { public float M11, M12, M21, M22, DX, DY; }
    }

    // The parts of DirectComposition used above. The unnamed entries only keep the others in the right place.
    [ComImport, Guid("5F4633FE-1E08-4CB8-8C75-CE24333F5602"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDesktopDevice
    {
        [PreserveSig] int Commit();
        void _4(); void _5();
        [PreserveSig] int CreateVisual([MarshalAs(UnmanagedType.Interface)] out IVisual v);
        void _7(); void _8(); void _9(); void _10(); void _11(); void _12(); void _13(); void _14(); void _15();
        void _16(); void _17(); void _18(); void _19(); void _20(); void _21(); void _22(); void _23();
        [PreserveSig] int CreateTargetForHwnd(IntPtr window, [MarshalAs(UnmanagedType.Bool)] bool topmost, [MarshalAs(UnmanagedType.Interface)] out ITarget t);
    }

    [ComImport, Guid("EACDD04C-117E-4E17-88F4-D1B12B0E3D89"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ITarget { [PreserveSig] int SetRoot([MarshalAs(UnmanagedType.Interface)] IVisual v); }

    [ComImport, Guid("2775F462-B6C1-4015-B0BE-B3E7D6A4976D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IVisual
    {
        void _3(); void _4(); void _5(); void _6(); void _7();
        [PreserveSig] int SetTransform(ref Zoomer.Matrix m);
        void _9(); void _10();
        [PreserveSig] int SetBitmapInterpolationMode(int mode);
        [PreserveSig] int SetBorderMode(int mode);
        void _13(); void _14(); void _15();
        [PreserveSig] int AddVisual([MarshalAs(UnmanagedType.Interface)] IVisual v, [MarshalAs(UnmanagedType.Bool)] bool above, [MarshalAs(UnmanagedType.Interface)] IVisual reference);
        [PreserveSig] int RemoveVisual([MarshalAs(UnmanagedType.Interface)] IVisual v);
        [PreserveSig] int RemoveAllVisuals();
        void _19(); void _20(); void _21(); void _22(); void _23(); void _24(); void _25(); void _26(); void _27(); void _28(); void _29();
        [PreserveSig] int SetOpacity(float opacity);
        void _31(); void _32();
        [PreserveSig] int SetVisible([MarshalAs(UnmanagedType.Bool)] bool visible);
    }
}

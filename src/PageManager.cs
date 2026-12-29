using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace SteamDirect
{
    internal interface IManagedPage
    {
        void EnterPage();
        void LeavePage();
    }

    internal sealed class PageHost : Panel
    {
        internal Control ActivePage;
        internal int RailOffset;
        internal Rectangle PageBounds { get { return BoundsForRail(RailOffset); } }
        private Rectangle BoundsForRail(int offset)
        {
            var area = DisplayRectangle;
            int free = Math.Max(0, area.Width - offset);
            // Constrain readable content width to 860px + 36px*2 page horizontal padding.
            int width = Math.Min(free, UiStyle.Scale(this, 932));
            return new Rectangle(area.X + offset + (free - width) / 2, area.Y, width, area.Height);
        }

        private RailFrame frame;
        internal Rectangle PreviewBounds { get { return frame == null ? Rectangle.Empty : frame.Target; } }

        private Bitmap prepared;
        private Control preparedPage;
        private int preparedAt;
        internal void ClearPrepared()
        {
            if (prepared != null) prepared.Dispose();
            prepared = null;
            preparedPage = null;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) ClearPrepared();
            base.Dispose(disposing);
        }

        internal void BeginPreview(bool prepareOnly = false)
        {
            var page = ActivePage;
            if (frame != null || page == null || !page.Visible || !page.IsHandleCreated ||
                page.Width <= 0 || page.Height <= 0 || (long)page.Width * page.Height > 8500000) return;
            Bitmap image = null;
            try
            {
                if (preparedPage == page && prepared.Size == page.Size &&
                    unchecked((uint)(Environment.TickCount - preparedAt)) < 350)
                {
                    image = prepared;
                    prepared = null;
                }
                ClearPrepared();
                if (image == null)
                {
                    image = new Bitmap(page.Width, page.Height, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
                    RenderPage(page, image);
                }
                if (prepareOnly)
                {
                    prepared = image;
                    preparedPage = page;
                    preparedAt = Environment.TickCount;
                    image = null;
                    return;
                }
                frame = new RailFrame(image) { BackColor = BackColor, Bounds = ClientRectangle, Target = page.Bounds };
                image = null;
                Controls.Add(frame);
                frame.BringToFront();
            }
            catch (ArgumentException) { EndPreview(); }
            catch (ExternalException) { EndPreview(); }
            catch (OutOfMemoryException) { EndPreview(); }
            finally { if (image != null) image.Dispose(); }
        }

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hwnd, int message, IntPtr dc, IntPtr flags);

        // Render straight into the reusable frame without DrawToBitmap's second full-size bitmap.
        private static void RenderPage(Control page, Bitmap image)
        {
            const int Print = 0x0317, Client = 4, Background = 8, Children = 16;
            using (var graphics = Graphics.FromImage(image))
            {
                IntPtr dc = graphics.GetHdc();
                try { SendMessage(page.Handle, Print, dc, new IntPtr(Client | Background | Children)); }
                finally { graphics.ReleaseHdc(dc); }
            }
        }
        internal void PreviewRail(int offset)
        {
            if (frame == null) return;
            var target = BoundsForRail(offset);
            if (target == frame.Target) return;
            var dirty = Rectangle.Union(frame.Target, target);
            frame.Target = target;
            frame.Invalidate(dirty);
        }

        internal void EndPreview()
        {
            ClearPrepared();
            var old = frame;
            frame = null;
            if (old != null) old.Dispose();
        }

        private sealed class RailFrame : Panel
        {
            private readonly Bitmap image;
            internal Rectangle Target;
            internal RailFrame(Bitmap image)
            {
                this.image = image;
                DoubleBuffered = true;
                SetStyle(ControlStyles.Opaque, true);
            }
            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceCopy;
                using (var brush = new SolidBrush(BackColor))
                {
                    g.FillRectangle(brush, 0, 0, Target.Left, Height);
                    g.FillRectangle(brush, Target.Right, 0, Width - Target.Right, Height);
                }
                if (Target.Size == image.Size) g.DrawImageUnscaled(image, Target.Location);
                else
                {
                    g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
                    g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
                    g.DrawImage(image, Target, 0, 0, image.Width, image.Height, GraphicsUnit.Pixel);
                }
            }
            protected override void Dispose(bool disposing)
            {
                if (disposing) image.Dispose();
                base.Dispose(disposing);
            }
        }
        private const uint KeepWindowOrderAndFocus = 0x0004 | 0x0010 | 0x0200; // SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOOWNERZORDER

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int width, int height, uint flags);

        internal PageHost() { Dock = DockStyle.Fill; DoubleBuffered = true; }

        internal void FitPage(Control page)
        {
            if (page == null || page.IsDisposed) return;
            var bounds = PageBounds;
            if (page.Bounds == bounds) return;

            var form = page as Form;
            if (form != null && !form.TopLevel && form.Parent == this && form.IsHandleCreated)
            {
                // Form.SetBoundsCore applies desktop tracking limits even to embedded pages.
                // Position the child HWND directly when the host needs more space.
                var limit = SystemInformation.MaxWindowTrackSize;
                if ((bounds.Width > limit.Width || bounds.Height > limit.Height) &&
                    SetWindowPos(form.Handle, IntPtr.Zero, bounds.X, bounds.Y, bounds.Width, bounds.Height, KeepWindowOrderAndFocus))
                    return;
            }
            page.Bounds = bounds;
        }

        protected override void OnLayout(LayoutEventArgs args)
        {
            base.OnLayout(args);
            FitPage(ActivePage);
        }
    }

    internal sealed class RedrawBatch : IDisposable
    {
        private readonly Control control;
        private IntPtr handle;
        [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr h, int m, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] private static extern bool RedrawWindow(IntPtr h, IntPtr r, IntPtr region, uint flags);
        internal static void FlushPendingPaint(Control control)
        {
            const uint UpdateNow = 0x0100, AllChildren = 0x0080;
            RedrawWindow(control.Handle, IntPtr.Zero, IntPtr.Zero, UpdateNow | AllChildren);
        }

        internal RedrawBatch(Control control)
        {
            this.control = control;
            // Never re-enable redraw on an originally hidden HWND: WM_SETREDRAW would show it.
            if (control.Visible && control.IsHandleCreated) { handle = control.Handle; SendMessage(handle, 0x000B, IntPtr.Zero, IntPtr.Zero); }
        }
        public void Dispose()
        {
            if (handle == IntPtr.Zero) return;
            IntPtr saved = handle; handle = IntPtr.Zero;
            if (control.IsDisposed || !control.IsHandleCreated || control.Handle != saved) return;
            SendMessage(saved, 0x000B, new IntPtr(1), IntPtr.Zero);
            // Queue one repaint; do not synchronously paint every child during navigation/resize.
            RedrawWindow(saved, IntPtr.Zero, IntPtr.Zero, 0x0001 | 0x0004 | 0x0080 | 0x0400);
        }
    }

    // UI-thread owned. The old page stays alive and covers preparation of the next page.
    internal sealed class PageManager : IDisposable
    {
        private readonly Control host, overview;
        private readonly Dictionary<string, Form> pages = new Dictionary<string, Form>();
        private Control current;
        private string currentName = "概览";
        private bool switching, disposed;
        internal bool DiagnosticsEnabled;
        internal string LastMeasurement { get; private set; }
        internal Form ActivePage { get { return current as Form; } }
        internal int CachedCount { get { return pages.Count; } }

        internal PageManager(Control host, Control overview)
        {
            this.host = host; this.overview = overview; current = overview;
            var surface = host as PageHost;
            if (surface != null) { overview.Dock = DockStyle.None; surface.ActivePage = overview; overview.Bounds = surface.PageBounds; }
        }
        private System.Drawing.Rectangle PageArea { get { var surface=host as PageHost;return surface==null?host.DisplayRectangle:surface.PageBounds; } }
        private static void PrepareEmbeddedScale(Form page, int hostDpi)
        {
            if (page.AutoScaleMode != AutoScaleMode.Dpi) return;

            // A page built before parenting initially uses the process DPI. After attachment,
            // inherit the host's per-monitor scaling so WinForms scales the subtree only once.
            float builtDpi = page.AutoScaleDimensions.Width;
            page.AutoScaleMode = AutoScaleMode.Inherit;
            if (builtDpi <= 0 || Math.Abs(hostDpi - builtDpi) < .5F) return;

            float ratio = hostDpi / builtDpi;
            page.SuspendLayout();
            var fonts = new Dictionary<Font, Font>();
            page.Disposed += (sender, args) =>
            {
                foreach (Font font in fonts.Values) font.Dispose();
            };
            try
            {
                page.Scale(new SizeF(ratio, ratio));
                ScaleExplicitFonts(page, ratio, fonts, new Dictionary<Type, PropertyDescriptor>());
            }
            finally { page.ResumeLayout(false); }
        }

        private static void ScaleExplicitFonts(Control control, float ratio, Dictionary<Font, Font> fonts,
            Dictionary<Type, PropertyDescriptor> descriptors)
        {
            PropertyDescriptor property;
            Type type = control.GetType();
            if (!descriptors.TryGetValue(type, out property))
                descriptors[type] = property = TypeDescriptor.GetProperties(type)["Font"];
            if (property.ShouldSerializeValue(control))
            {
                Font original = control.Font;
                Font scaled;
                if (!fonts.TryGetValue(original, out scaled))
                {
                    scaled = new Font(original.FontFamily, original.Size * ratio, original.Style, original.Unit,
                        original.GdiCharSet, original.GdiVerticalFont);
                    fonts.Add(original, scaled);
                }
                control.Font = scaled;
            }
            foreach (Control child in control.Controls) ScaleExplicitFonts(child, ratio, fonts, descriptors);
        }

        internal bool Navigate(string name, Func<Form> create)
        {
            if (disposed || switching || name == currentName) return false;
            switching = true;
            bool diagnostic = DiagnosticsEnabled || WindowEnvironment.OffscreenTests;
            var total = diagnostic ? Stopwatch.StartNew() : null;
            var stage = diagnostic ? Stopwatch.StartNew() : null;
            double construct = 0, handles = 0, layout = 0, paint = 0;
            double showMs = 0, hideMs = 0;
            int createdHandles = 0; bool fresh = false, committed = false;
            Control next = overview;
            using (var trace = new NavigationTrace(diagnostic))
            try
            {
                if (name != "概览")
                {
                    Form page;
                    if (!pages.TryGetValue(name, out page))
                    {
                        page = create(); next = page; fresh = true;
                        if (diagnostic) { construct = stage.Elapsed.TotalMilliseconds; stage.Restart(); }
                        page.TopLevel = false; page.FormBorderStyle = FormBorderStyle.None;
                        PrepareEmbeddedScale(page, UiStyle.Dpi(host));
                        page.MinimumSize = System.Drawing.Size.Empty; page.Dock = DockStyle.None; page.Tag = name;
                        page.SuspendLayout(); host.SuspendLayout();
                        try
                        {
                            host.Controls.Add(page); host.Controls.SetChildIndex(page, host.Controls.Count - 1);
                            page.Bounds = PageArea;
                            // Native handles are initialized once, without showing an empty page.
                            if (!page.IsHandleCreated) { var handle = page.Handle; createdHandles++; }
                        }
                        finally { page.ResumeLayout(false); host.ResumeLayout(false); }
                        pages.Add(name, page);
                        if (diagnostic) { handles = stage.Elapsed.TotalMilliseconds; stage.Restart(); }
                    }
                    next = page;
                }
                var pageHost = host as PageHost;
                if (pageHost != null) pageHost.FitPage(next);
                else
                {
                    if (next.Bounds != PageArea) next.Bounds = PageArea;
                    next.Dock = DockStyle.Fill;
                }
                trace.Observe(next);
                // Hidden cached pages still synchronize configuration/data before presentation.
                var incoming = next as IManagedPage;
                if (fresh) next.PerformLayout();
                if (incoming != null) incoming.EnterPage();
                if (diagnostic) { layout = stage.Elapsed.TotalMilliseconds; stage.Restart(); }
                // Batch visibility and Z-order changes. No message pumping, sleeps or global compositing.
                using (new RedrawBatch(host))
                {
                host.SuspendLayout();
                try
                {
                    // Only the active page remains visible, so cached pages do not need a z-order change.
                    long stamp = Stopwatch.GetTimestamp();
                    next.Show();
                    if (diagnostic) showMs = (Stopwatch.GetTimestamp() - stamp) * 1000.0 / Stopwatch.Frequency;
                    var surface = host as PageHost;
                    if (surface != null) { surface.EndPreview(); surface.ActivePage = next; }
                    var outgoing = current as IManagedPage;
                    if (outgoing != null) outgoing.LeavePage();
                    stamp = Stopwatch.GetTimestamp();
                    if (current != next) { current.Hide(); current.Dock = DockStyle.None; }
                    if (diagnostic) hideMs = (Stopwatch.GetTimestamp() - stamp) * 1000.0 / Stopwatch.Frequency;
                    current = next; currentName = name; committed = true;
                }
                finally { host.ResumeLayout(false); }
                }
                if (diagnostic)
                {
                    paint = stage.Elapsed.TotalMilliseconds;
                    LastMeasurement = "page=" + name + " fresh=" + fresh + " total_ms=" + total.Elapsed.TotalMilliseconds.ToString("F3") +
                        " construct_ms=" + construct.ToString("F3") + " native_init_ms=" + handles.ToString("F3") +
                        " prepare_layout_ms=" + layout.ToString("F3") + " commit_paint_dispatch_ms=" + paint.ToString("F3") +
                        " show_ms=" + showMs.ToString("F3") + " hide_ms=" + hideMs.ToString("F3") +
                        " handles_created=" + createdHandles + " " + trace.Summary;
                    if (DiagnosticsEnabled) WindowDiagnostics.Record(LastMeasurement);
                }
                return true;
            }
            finally
            {
                if (!committed && fresh && next != overview) { pages.Remove(name); next.Dispose(); }
                switching = false;
            }
        }
        public void Dispose()
        {
            if (disposed) return; disposed = true;
            foreach (var page in pages.Values) page.Dispose();
            pages.Clear(); current = null;
        }
    }

    // Bounded, opt-in observation. Paint dispatch is not a DWM/full-frame timestamp.
    internal sealed class NavigationTrace : IDisposable
    {
        private readonly bool enabled;
        private readonly List<Probe> probes = new List<Probe>();
        private readonly List<Control> controls = new List<Control>();
        [ThreadStatic] internal static NavigationTrace Current;
        private readonly NavigationTrace previous;
        private int layouts, paints, timedLayouts, layoutDepth; private long ticks, layoutTicks, layoutStart;
        internal NavigationTrace(bool enabled) { this.enabled = enabled; previous = Current; if (enabled) Current = this; }
        internal void BeginLayout() { timedLayouts++; if (layoutDepth++ == 0) layoutStart = Stopwatch.GetTimestamp(); }
        internal void EndLayout() { if (--layoutDepth == 0) layoutTicks += Stopwatch.GetTimestamp() - layoutStart; }
        internal void Observe(Control root)
        {
            if (!enabled) return;
            controls.Add(root); root.Layout += OnLayout;
            if (root.IsHandleCreated) probes.Add(new Probe(root.Handle, this));
            foreach (Control child in root.Controls) Observe(child);
        }
        private void OnLayout(object sender, LayoutEventArgs e) { layouts++; }
        internal string Summary { get { return "observed_layouts=" + layouts + " timed_form_grid_layouts=" + timedLayouts + " form_grid_layout_ms=" + (layoutTicks * 1000.0 / Stopwatch.Frequency).ToString("F3") + " native_paints=" + paints + " paint_handler_ms=" + (ticks * 1000.0 / Stopwatch.Frequency).ToString("F3") + " full_visible_frame=BLOCKED"; } }
        private sealed class Probe : NativeWindow
        {
            private readonly NavigationTrace trace;
            internal Probe(IntPtr handle, NavigationTrace trace) { this.trace = trace; AssignHandle(handle); }
            protected override void WndProc(ref Message message)
            {
                if (message.Msg != 0x000F) { base.WndProc(ref message); return; }
                long start = Stopwatch.GetTimestamp();
                try { base.WndProc(ref message); } finally { trace.paints++; trace.ticks += Stopwatch.GetTimestamp() - start; }
            }
        }
        public void Dispose() { foreach (var control in controls) control.Layout -= OnLayout; foreach (var probe in probes) probe.ReleaseHandle(); Current = previous; }
    }
}

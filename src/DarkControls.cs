using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace SteamDirect
{
    internal sealed class DpiLogBox : TextBox
    {
        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hwnd, int message, IntPtr font, IntPtr redraw);
        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr handle);
        private IntPtr nativeFont;
        private int fontDpi;

        internal void SyncFont()
        {
            if (!IsHandleCreated || Parent == null) return;
            int dpi = UiStyle.Dpi(this);
            if (nativeFont != IntPtr.Zero && fontDpi == dpi &&
                SendMessage(Handle, 0x31, IntPtr.Zero, IntPtr.Zero) == nativeFont) return;
            using (var pixels = new Font(Font.FontFamily, UiStyle.Body.SizeInPoints * dpi / 72F,
                Font.Style, GraphicsUnit.Pixel))
            {
                IntPtr next = pixels.ToHfont();
                SendMessage(Handle, 0x30, next, new IntPtr(1));
                if (nativeFont != IntPtr.Zero) DeleteObject(nativeFont);
                nativeFont = next;
                fontDpi = dpi;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            SyncFont();
        }

        protected override void OnDpiChangedAfterParent(EventArgs e)
        {
            base.OnDpiChangedAfterParent(e);
            SyncFont();
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (nativeFont != IntPtr.Zero) DeleteObject(nativeFont);
            nativeFont = IntPtr.Zero;
        }
    }

    // Retain the native combo's keyboard, IME, selection and accessibility implementation.
    internal sealed class DarkComboBox : ComboBox
    {
        private bool popupOpen;
        private IntPtr themedList;
        private bool themedDark;

        internal DarkComboBox()
        {
            DrawMode = DrawMode.OwnerDrawFixed;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            UpdateItemHeight();
        }

        protected override void OnFontChanged(EventArgs e)
        {
            base.OnFontChanged(e);
            if (IsHandleCreated) UpdateItemHeight();
        }

        protected override void OnDpiChangedAfterParent(EventArgs e)
        {
            base.OnDpiChangedAfterParent(e);
            if (IsHandleCreated) UpdateItemHeight();
        }

        private void UpdateItemHeight()
        {
            int height = TextRenderer.MeasureText("国", Font).Height + UiStyle.Scale(this, 4);
            if (ItemHeight != height) ItemHeight = height;
        }

        protected override void OnDropDownClosed(EventArgs e)
        {
            popupOpen = false;
            Invalidate();
            base.OnDropDownClosed(e);
        }

        internal Rectangle CaptionBounds
        {
            get
            {
                int pad = UiStyle.Scale(this, 8);
                return new Rectangle(pad, 0, Math.Max(0, Width - UiStyle.Scale(this, 24) - pad), Height);
            }
        }
        [StructLayout(LayoutKind.Sequential)] private struct ComboInfo { internal int size; internal Rectangle item, button; internal uint state; internal IntPtr combo, edit, list; }
        [DllImport("user32.dll")] private static extern bool GetComboBoxInfo(IntPtr window, ref ComboInfo info);
        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] private static extern int SetWindowTheme(IntPtr window, string app, string id);
        [StructLayout(LayoutKind.Sequential)]
        private struct PaintInfo
        {
            internal IntPtr dc;
            internal int erase, left, top, right, bottom, restore, update;
            private int reserved0, reserved1, reserved2, reserved3, reserved4, reserved5, reserved6, reserved7;
        }

        [DllImport("user32.dll")] private static extern IntPtr BeginPaint(IntPtr window, out PaintInfo paint);
        [DllImport("user32.dll")] private static extern bool EndPaint(IntPtr window, ref PaintInfo paint);

        internal void ApplyListTheme()
        {
            var info = new ComboInfo { size = Marshal.SizeOf(typeof(ComboInfo)) };
            bool dark = AppTheme.IsDark;
            if (!GetComboBoxInfo(Handle, ref info) || info.list == IntPtr.Zero ||
                themedList == info.list && themedDark == dark) return;
            SetWindowTheme(info.list, dark ? "DarkMode_Explorer" : "Explorer", null);
            themedList = info.list;
            themedDark = dark;
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            themedList = IntPtr.Zero;
            popupOpen = false;
            base.OnHandleDestroyed(e);
        }

        protected override void OnDropDown(EventArgs e)
        {
            popupOpen = true;
            Invalidate();
            base.OnDropDown(e);
        }

        protected override void OnDrawItem(DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= Items.Count) return;
            bool selected = (e.State & DrawItemState.Selected) != 0;
            using (var fill = new SolidBrush(AppTheme.Background(selected ? AppTheme.Pill : AppTheme.InputSurface)))
                e.Graphics.FillRectangle(fill, e.Bounds);
            var textBounds = Rectangle.Inflate(e.Bounds, -UiStyle.Scale(this, 8), 0);
            TextRenderer.DrawText(e.Graphics, GetItemText(Items[e.Index]), Font, textBounds, AppTheme.Text(AppTheme.Ink),
                TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        protected override void WndProc(ref Message message)
        {
            if (DropDownStyle == ComboBoxStyle.DropDownList)
            {
                if (message.Msg == 0x14) { message.Result = new IntPtr(1); return; } // WM_ERASEBKGND
                if (message.Msg == 0x0F) // WM_PAINT
                {
                    PaintInfo paint;
                    IntPtr dc = BeginPaint(message.HWnd, out paint);
                    try
                    {
                        if (dc != IntPtr.Zero && Width > 1 && Height > 1)
                            using (var frame = BufferedGraphicsManager.Current.Allocate(dc, ClientRectangle))
                            {
                                DrawFace(frame.Graphics);
                                frame.Render(dc);
                            }
                    }
                    finally { EndPaint(message.HWnd, ref paint); }
                    return;
                }
                if ((message.Msg == 0x318 || message.Msg == 0x317) && message.WParam != IntPtr.Zero)
                {
                    using (var graphics = Graphics.FromHdc(message.WParam)) DrawFace(graphics);
                    return;
                }
            }
            base.WndProc(ref message);
        }

        private void DrawFace(Graphics graphics)
        {
            var rect = ClientRectangle;
            if (Width < 2 || Height < 2) return;
            using (var background = new SolidBrush(BackColor))
                graphics.FillRectangle(background, rect);
            graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            int arrow = UiStyle.Scale(this, 24);
            TextRenderer.DrawText(graphics, Text, Font, CaptionBounds,
                AppTheme.Text(Enabled ? AppTheme.Ink : AppTheme.Muted), TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            int x = rect.Right - arrow / 2, y = rect.Height / 2, d = UiStyle.Scale(this, 4);
            int rise = Math.Max(1, d / 2) * (popupOpen ? -1 : 1);
            using (var pen = new Pen(AppTheme.Text(AppTheme.Muted), Math.Max(1, UiStyle.Dpi(this) / 96F)))
                graphics.DrawLines(pen, new[] { new Point(x - d, y - rise), new Point(x, y + rise), new Point(x + d, y - rise) });
        }
    }

    internal sealed class DarkScrollBar : Control
    {
        private int maximum, page = 1, value, dragY, dragValue;
        private bool dragging;
        private readonly Motion.Value hover;
        private Motion.Value visibility;
        internal event Action<int> ScrollTo;
        internal int Value { get { return value; } }
        internal void SetRange(int max, int visible, int position)
        {
            max = Math.Max(0, max); visible = Math.Max(1, visible); position = Math.Max(0, Math.Min(max, position));
            if (maximum == max && page == visible && value == position) return;
            var previous = maximum == 0 ? Rectangle.Empty : Thumb;
            maximum = max; page = visible; value = position;
            var next = maximum == 0 ? Rectangle.Empty : Thumb;
            if (!previous.IsEmpty && !next.IsEmpty) Invalidate(Rectangle.Inflate(Rectangle.Union(previous, next), 1, 1));
            else if (!previous.IsEmpty || !next.IsEmpty) Invalidate(Rectangle.Inflate(previous.IsEmpty ? next : previous, 1, 1));
        }
        internal DarkScrollBar() { hover = new Motion.Value(this, 0F, InvalidateThumb); DoubleBuffered = true; TabStop = false; AccessibleRole = AccessibleRole.ScrollBar; AccessibleName = "垂直滚动"; }
        internal void EnableContentHover()
        {
            if (visibility == null) visibility = new Motion.Value(this, 0F, InvalidateThumb);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (hover != null) hover.Dispose();
                if (visibility != null) visibility.Dispose();
            }
            base.Dispose(disposing);
        }

        private void InvalidateThumb()
        {
            if (maximum > 0) Invalidate(Rectangle.Inflate(Thumb, 1, 1));
        }

        internal void SetContentHover(bool visible)
        {
            if (visibility != null) visibility.SpringTo(visible ? 1F : 0F, UiStyle.ButtonMotion);
        }

        private Rectangle Thumb
        {
            get
            {
                int inset = UiStyle.Scale(this, 2), track = Math.Max(1, Height - inset * 2);
                int length = Math.Min(track, Math.Max(UiStyle.Scale(this, 28), (int)((long)track * page / Math.Max(1L, (long)maximum + page))));
                int y = inset + (int)((long)(track - length) * value / Math.Max(1, maximum));
                int barWidth = Math.Max(UiStyle.Scale(this, 4), Math.Min(Width - UiStyle.Scale(this, 2), UiStyle.Scale(this, 6)));
                int x = Math.Max(0, (Width - barWidth) / 2);
                return new Rectangle(x, y, barWidth, length);
            }
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            Color bg = UiStyle.ParentSurface(this);
            e.Graphics.Clear(bg);
            if (maximum == 0 || (visibility != null && visibility.Current <= 0F && !dragging)) return;
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            var thumb = Thumb;
            using (var path = UiStyle.RoundRect(thumb, thumb.Width / 2F))
            {
                Color baseTone = AppTheme.BlendColor(bg, AppTheme.IsDark ? Color.White : Color.Black, AppTheme.IsDark ? .28 : .22);
                Color hoverTone = AppTheme.BlendColor(bg, AppTheme.IsDark ? Color.White : Color.Black, AppTheme.IsDark ? .44 : .36);
                Color color = dragging ? AppTheme.Text(AppTheme.Muted) :
                    Motion.Blend(baseTone, hoverTone, hover.Current);
                if (visibility != null && !dragging)
                    color = Motion.Blend(bg, color, visibility.Current);
                using (var brush = new SolidBrush(color)) e.Graphics.FillPath(brush, path);
            }
        }
        private void MoveTo(int position) { if (ScrollTo != null) ScrollTo(Math.Max(0, Math.Min(maximum, position))); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e); if (e.Button != MouseButtons.Left) return;
            if (Thumb.Contains(e.Location)) { dragging = true; dragY = e.Y; dragValue = value; Capture = true; InvalidateThumb(); }
            else MoveTo(value + (e.Y < Thumb.Top ? -page : page));
        }
        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); if (dragging) MoveTo(dragValue + (int)((long)(e.Y - dragY) * maximum / Math.Max(1, Height - UiStyle.Scale(this, 6) - Thumb.Height))); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); if (e.Button == MouseButtons.Left && dragging) Capture = false; }
        protected override void OnMouseCaptureChanged(EventArgs e) { base.OnMouseCaptureChanged(e); if (!Capture && dragging) { dragging = false; InvalidateThumb(); } }
        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover.SpringTo(1F, UiStyle.ButtonMotion); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover.SpringTo(0F, UiStyle.ButtonMotion); }
        protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(e); MoveTo(value - Math.Sign(e.Delta) * Math.Max(1, SystemInformation.MouseWheelScrollLines)); }
    }

    // Text uses themed scroll chrome; ListView exclusively owns its native scrolling.
    internal sealed class NativeScrollFrame : UserControl
    {
        private readonly Panel viewport;
        private readonly DarkScrollBar bar = new DarkScrollBar();
        private readonly Control content;
        private readonly Observer observer;
        private bool synchronizing;
        private readonly bool compact;
        private int cachedLineHeight;
        private EventHandler hoverEnterHandler, hoverLeaveHandler;
        [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);
        internal NativeScrollFrame(Control content, bool compact = false)
        {
            this.compact = compact;
            DoubleBuffered = true;
            var text = content as TextBox; if (text != null) text.ScrollBars = ScrollBars.None;
            var rich = content as RichTextBox; if (rich != null) rich.ScrollBars = RichTextBoxScrollBars.None;
            this.content = content; Dock = DockStyle.Fill; Margin = Padding.Empty;
            viewport = new Panel { Margin = Padding.Empty };
            if (content is ListView) bar.Visible = false;
            Controls.Add(viewport); Controls.Add(bar); viewport.Controls.Add(content); content.Dock = DockStyle.None;
            bar.Width = UiStyle.Scale(this, 14); bar.ScrollTo += ScrollContent;
            if (compact)
            {
                bar.EnableContentHover();
                hoverEnterHandler = (sender, args) => bar.SetContentHover(true);
                hoverLeaveHandler = (sender, args) =>
                {
                    if (!IsDisposed && !ClientRectangle.Contains(PointToClient(Cursor.Position))) bar.SetContentHover(false);
                };
                foreach (Control control in new[] { this, viewport, content, (Control)bar })
                {
                    control.MouseEnter += hoverEnterHandler;
                    control.MouseLeave += hoverLeaveHandler;
                }
            }
            content.FontChanged += InvalidateLineHeight;
            content.DpiChangedAfterParent += InvalidateLineHeight;
            observer = new Observer(this); content.HandleCreated += HandleCreatedContent; content.HandleDestroyed += HandleDestroyedContent;
            if (content.IsHandleCreated) HandleCreatedContent(content, EventArgs.Empty);
        }
        private void InvalidateLineHeight(object sender, EventArgs e) { cachedLineHeight = 0; }
        private void HandleCreatedContent(object sender, EventArgs e)
        {
            cachedLineHeight = 0;
            if (content is ListView) { SendMessage(content.Handle, 0x1036, new IntPtr(0x410000), new IntPtr(0x10000)); return; }
            observer.AssignHandle(content.Handle); Synchronize();
        }
        private void HandleDestroyedContent(object sender, EventArgs e) { observer.ReleaseHandle(); }
        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e); if (content == null) return;
            int width = UiStyle.Scale(this, compact ? 10 : 10);
            bar.Bounds = new Rectangle(Math.Max(0, Width - width), 0, width, Height);
            viewport.Bounds = new Rectangle(0, 0, Math.Max(1, content is ListView ? Width : bar.Left), Height);
            // ListView uses the full viewport; text reserves space for its custom scrollbar.
            content.Bounds = new Rectangle(0, 0, Math.Max(1, viewport.ClientSize.Width), Math.Max(1, viewport.ClientSize.Height));
            Synchronize();
        }
        private void Synchronize()
        {
            if (synchronizing || content == null || content is ListView || content.IsDisposed || content.Disposing || !content.IsHandleCreated || IsDisposed || Disposing) return;
            synchronizing = true;
            try {
                if (cachedLineHeight <= 0) cachedLineHeight = Math.Max(1, UiStyle.TextHeight(content));
                int lines = SendMessage(content.Handle, 0x00BA, IntPtr.Zero, IntPtr.Zero).ToInt32();
                int first = SendMessage(content.Handle, 0x00CE, IntPtr.Zero, IntPtr.Zero).ToInt32();
                int visible = Math.Max(1, content.ClientSize.Height / cachedLineHeight);
                bar.SetRange(Math.Max(first, lines - visible), visible, first);
            } finally { synchronizing = false; }
        }
        private void ScrollContent(int position)
        {
            if (!content.IsHandleCreated) return;
            int difference = position - bar.Value;
            SendMessage(content.Handle, 0x00B6, IntPtr.Zero, new IntPtr(difference)); // EM_LINESCROLL
            Synchronize();
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                observer.ReleaseHandle();
                content.HandleCreated -= HandleCreatedContent;
                content.HandleDestroyed -= HandleDestroyedContent;
                content.FontChanged -= InvalidateLineHeight;
                content.DpiChangedAfterParent -= InvalidateLineHeight;
                if (hoverEnterHandler != null && hoverLeaveHandler != null)
                {
                    foreach (Control control in new[] { this, viewport, content, (Control)bar })
                    {
                        control.MouseEnter -= hoverEnterHandler;
                        control.MouseLeave -= hoverLeaveHandler;
                    }
                }
            }
            base.Dispose(disposing);
        }
        private sealed class Observer : NativeWindow
        {
            private readonly NativeScrollFrame owner;
            internal Observer(NativeScrollFrame owner) { this.owner = owner; }
            // Skip WM_PAINT (0xF) to avoid redundant synchronous EM_GETLINECOUNT/EM_GETFIRSTVISIBLELINE calls on every paint.
            protected override void WndProc(ref Message message)
            {
                base.WndProc(ref message);
                int msg = message.Msg;
                if (msg == 0x115 || msg == 0x20A || msg == 0x5 || msg == 0x100 || msg == 0xC || msg == 0xC2 || msg == 0xB6)
                    owner.Synchronize();
            }
        }
    }

    internal sealed class DarkNumericUpDown : NumericUpDown
    {
        private SpinnerPainter spinner;
        private Control upDownChild;

        internal DarkNumericUpDown()
        {
            BorderStyle = BorderStyle.None;
            TextAlign = HorizontalAlignment.Left;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            AttachSpinner();
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            DetachSpinner();
            base.OnHandleDestroyed(e);
        }

        protected override void OnEnabledChanged(EventArgs e)
        {
            base.OnEnabledChanged(e);
            Invalidate(true);
        }

        protected override void OnBackColorChanged(EventArgs e)
        {
            base.OnBackColorChanged(e);
            Invalidate(true);
        }

        protected override void OnForeColorChanged(EventArgs e)
        {
            base.OnForeColorChanged(e);
            Invalidate(true);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) DetachSpinner();
            base.Dispose(disposing);
        }

        private void AttachSpinner()
        {
            if (Controls.Count == 0) return;
            var child = Controls[0];
            if (upDownChild == child && spinner != null && child.IsHandleCreated) return;
            DetachSpinner();
            upDownChild = child;
            spinner = new SpinnerPainter(this);
            child.HandleCreated += OnSpinnerHandleCreated;
            child.HandleDestroyed += OnSpinnerHandleDestroyed;
            if (child.IsHandleCreated) spinner.AssignHandle(child.Handle);
        }

        private void OnSpinnerHandleCreated(object sender, EventArgs e)
        {
            var child = sender as Control;
            if (spinner != null && child != null && child.IsHandleCreated)
                spinner.AssignHandle(child.Handle);
        }

        private void OnSpinnerHandleDestroyed(object sender, EventArgs e)
        {
            if (spinner != null) spinner.ReleaseHandle();
        }

        private void DetachSpinner()
        {
            if (upDownChild != null)
            {
                upDownChild.HandleCreated -= OnSpinnerHandleCreated;
                upDownChild.HandleDestroyed -= OnSpinnerHandleDestroyed;
                upDownChild = null;
            }
            if (spinner != null)
            {
                spinner.ReleaseHandle();
                spinner = null;
            }
        }

        private sealed class SpinnerPainter : NativeWindow
        {
            [StructLayout(LayoutKind.Sequential)]
            private struct PaintInfo
            {
                internal IntPtr dc;
                internal int erase, left, top, right, bottom, restore, update;
                private int reserved0, reserved1, reserved2, reserved3, reserved4, reserved5, reserved6, reserved7;
            }
            [StructLayout(LayoutKind.Sequential)]
            private struct RectNative { internal int left, top, right, bottom; }
            [StructLayout(LayoutKind.Sequential)]
            private struct TrackMouseEventInfo
            {
                internal int size;
                internal uint flags;
                internal IntPtr hwnd;
                internal uint hoverTime;
            }
            [DllImport("user32.dll")] private static extern IntPtr BeginPaint(IntPtr window, out PaintInfo paint);
            [DllImport("user32.dll")] private static extern bool EndPaint(IntPtr window, ref PaintInfo paint);
            [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr window, out RectNative rect);
            [DllImport("user32.dll")] private static extern bool InvalidateRect(IntPtr window, IntPtr rect, bool erase);
            [DllImport("user32.dll")] private static extern bool TrackMouseEvent(ref TrackMouseEventInfo info);

            private readonly DarkNumericUpDown owner;
            private int hoverZone; // 0=none, 1=up, 2=down
            private int pressZone; // 0=none, 1=up, 2=down
            private bool tracking;

            internal SpinnerPainter(DarkNumericUpDown owner) { this.owner = owner; }

            private int HitZone(int y, int height)
            {
                if (height <= 0 || y < 0 || y >= height) return 0;
                return y < height / 2 ? 1 : 2;
            }

            protected override void WndProc(ref Message message)
            {
                int msg = message.Msg;
                if (msg == 0x14) { message.Result = new IntPtr(1); return; } // WM_ERASEBKGND
                if (msg == 0x0200) // WM_MOUSEMOVE
                {
                    RectNative rect;
                    GetClientRect(message.HWnd, out rect);
                    int y = (short)((message.LParam.ToInt64() >> 16) & 0xFFFF);
                    int zone = HitZone(y, rect.bottom - rect.top);
                    if (zone != hoverZone) { hoverZone = zone; InvalidateRect(message.HWnd, IntPtr.Zero, false); }
                    if (!tracking)
                    {
                        var info = new TrackMouseEventInfo { size = Marshal.SizeOf(typeof(TrackMouseEventInfo)), flags = 2, hwnd = message.HWnd };
                        tracking = TrackMouseEvent(ref info);
                    }
                }
                else if (msg == 0x02A3) // WM_MOUSELEAVE
                {
                    tracking = false;
                    if (hoverZone != 0 || pressZone != 0) { hoverZone = 0; pressZone = 0; InvalidateRect(message.HWnd, IntPtr.Zero, false); }
                }
                else if (msg == 0x0201) // WM_LBUTTONDOWN
                {
                    RectNative rect;
                    GetClientRect(message.HWnd, out rect);
                    int y = (short)((message.LParam.ToInt64() >> 16) & 0xFFFF);
                    int zone = HitZone(y, rect.bottom - rect.top);
                    if (zone != pressZone) { pressZone = zone; InvalidateRect(message.HWnd, IntPtr.Zero, false); }
                }
                else if (msg == 0x0202) // WM_LBUTTONUP
                {
                    if (pressZone != 0) { pressZone = 0; InvalidateRect(message.HWnd, IntPtr.Zero, false); }
                }
                else if (msg == 0x0F) // WM_PAINT
                {
                    PaintInfo paint;
                    IntPtr dc = BeginPaint(message.HWnd, out paint);
                    try
                    {
                        RectNative nativeRect;
                        if (dc != IntPtr.Zero && GetClientRect(message.HWnd, out nativeRect))
                        {
                            var bounds = new Rectangle(0, 0, Math.Max(0, nativeRect.right - nativeRect.left), Math.Max(0, nativeRect.bottom - nativeRect.top));
                            if (bounds.Width > 0 && bounds.Height > 0)
                                using (var frame = BufferedGraphicsManager.Current.Allocate(dc, bounds))
                                {
                                    DrawSpinner(frame.Graphics, bounds);
                                    frame.Render(dc);
                                }
                        }
                    }
                    finally { EndPaint(message.HWnd, ref paint); }
                    return;
                }
                else if ((msg == 0x317 || msg == 0x318) && message.WParam != IntPtr.Zero) // WM_PRINT / WM_PRINTCLIENT
                {
                    RectNative nativeRect;
                    if (GetClientRect(message.HWnd, out nativeRect))
                    {
                        var bounds = new Rectangle(0, 0, Math.Max(0, nativeRect.right - nativeRect.left), Math.Max(0, nativeRect.bottom - nativeRect.top));
                        if (bounds.Width > 0 && bounds.Height > 0)
                            using (var graphics = Graphics.FromHdc(message.WParam))
                                DrawSpinner(graphics, bounds);
                    }
                    return;
                }
                base.WndProc(ref message);
            }

            private void DrawSpinner(Graphics graphics, Rectangle bounds)
            {
                Color bg = AppTheme.Background(AppTheme.InputSurface);
                using (var bgBrush = new SolidBrush(bg)) graphics.FillRectangle(bgBrush, bounds);
                int midY = bounds.Height / 2;
                if (owner.Enabled)
                {
                    if (pressZone == 1 || hoverZone == 1)
                        using (var fill = new SolidBrush(pressZone == 1 ? AppTheme.Hover : AppTheme.SurfaceHover))
                            graphics.FillRectangle(fill, 0, 0, bounds.Width, midY);
                    if (pressZone == 2 || hoverZone == 2)
                        using (var fill = new SolidBrush(pressZone == 2 ? AppTheme.Hover : AppTheme.SurfaceHover))
                            graphics.FillRectangle(fill, 0, midY, bounds.Width, bounds.Height - midY);
                }
                using (var line = new Pen(AppTheme.Divider))
                {
                    graphics.DrawLine(line, 0, 0, 0, bounds.Height);
                    graphics.DrawLine(line, 0, midY, bounds.Width, midY);
                }
                graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                float scale = UiStyle.Dpi(owner) / 96F;
                float stroke = Math.Max(1.2F, 1.35F * scale);
                float cx = bounds.Width / 2F;
                float halfW = Math.Max(2.5F, 3.0F * scale);
                float halfH = Math.Max(1.5F, 1.7F * scale);
                Color upColor = AppTheme.Text(owner.Enabled ? (hoverZone == 1 || pressZone == 1 ? AppTheme.Ink : AppTheme.Muted) : AppTheme.Disabled);
                Color downColor = AppTheme.Text(owner.Enabled ? (hoverZone == 2 || pressZone == 2 ? AppTheme.Ink : AppTheme.Muted) : AppTheme.Disabled);
                float upY = midY / 2F;
                float downY = midY + (bounds.Height - midY) / 2F;
                using (var pen = new Pen(upColor, stroke))
                {
                    pen.StartCap = System.Drawing.Drawing2D.LineCap.Round;
                    pen.EndCap = System.Drawing.Drawing2D.LineCap.Round;
                    pen.LineJoin = System.Drawing.Drawing2D.LineJoin.Round;
                    graphics.DrawLines(pen, new[] { new PointF(cx - halfW, upY + halfH), new PointF(cx, upY - halfH), new PointF(cx + halfW, upY + halfH) });
                }
                using (var pen = new Pen(downColor, stroke))
                {
                    pen.StartCap = System.Drawing.Drawing2D.LineCap.Round;
                    pen.EndCap = System.Drawing.Drawing2D.LineCap.Round;
                    pen.LineJoin = System.Drawing.Drawing2D.LineJoin.Round;
                    graphics.DrawLines(pen, new[] { new PointF(cx - halfW, downY - halfH), new PointF(cx, downY + halfH), new PointF(cx + halfW, downY - halfH) });
                }
            }
        }
    }
}

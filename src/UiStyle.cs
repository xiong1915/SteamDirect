using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace SteamDirect
{
    internal enum UiIcon
    {
        None,
        Home,
        Network,
        Settings,
        External,
        Sidebar,
        Connect,
        ProxyRoute,
        Gamepad,
        WifiSignal,
        Steps,
        LogTerminal,
        Sliders,
        Copy,
        Chevron,
        Close
    }

    internal sealed class FluentTooltip : ToolTip
    {
        internal FluentTooltip()
        {
            InitialDelay = 350;
            ReshowDelay = 120;
            OwnerDraw = true;
            Popup += (sender, args) =>
            {
                string text = GetToolTip(args.AssociatedControl);
                if (string.IsNullOrWhiteSpace(text)) return;
                Size size = TextRenderer.MeasureText(text, UiStyle.Caption);
                args.ToolTipSize = size + new Size(UiStyle.Scale(args.AssociatedControl, UiStyle.Space16),
                    UiStyle.Scale(args.AssociatedControl, UiStyle.Space12));
            };
            Draw += (sender, args) =>
            {
                args.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                var rect = new RectangleF(args.Bounds.X + .5F, args.Bounds.Y + .5F,
                    Math.Max(1, args.Bounds.Width - 1), Math.Max(1, args.Bounds.Height - 1));
                float radius = UiStyle.SmallRadius * UiStyle.Dpi(args.AssociatedControl) / 96F;
                using (var path = UiStyle.RoundRect(rect, radius))
                {
                    using (var background = new SolidBrush(AppTheme.Background(AppTheme.ElevatedSurface)))
                        args.Graphics.FillPath(background, path);
                    using (var border = new Pen(AppTheme.Edge))
                        args.Graphics.DrawPath(border, path);
                }
                TextRenderer.DrawText(args.Graphics, args.ToolTipText, UiStyle.Caption, args.Bounds, AppTheme.Text(AppTheme.Ink),
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            };
        }
    }

    // Explicit content bounds avoid AutoScroll/Dock feedback and host a single 6px overlay-style scrollbar.
    internal sealed class ContentViewport : Panel
    {
        private readonly Control content;
        private int minimumHeight;
        private readonly DarkScrollBar scroll = new DarkScrollBar();
        private readonly Motion.Value scrollMotion;
        private int targetScroll;
        private bool contentHovered;
        private bool arranging;
        private EventHandler enterHandler, leaveHandler;

        internal ContentViewport(Control content, int minimumHeight)
        {
            this.content = content;
            this.minimumHeight = minimumHeight;
            Dock = DockStyle.Fill;
            Margin = Padding.Empty;
            BackColor = content.BackColor;
            DoubleBuffered = true;
            content.Dock = DockStyle.None;
            scroll.EnableContentHover();
            scrollMotion = new Motion.Value(this, 0F, () =>
            {
                int pos = (int)Math.Round(scrollMotion.Current);
                int max = Math.Max(0, content.Height - Height);
                pos = Math.Max(0, Math.Min(max, pos));
                scroll.SetRange(max, Math.Max(1, Height), pos);
                if (content.Top != -scroll.Value) content.Top = -scroll.Value;
            });
            Controls.Add(content);
            Controls.Add(scroll);
            scroll.BringToFront();
            scroll.ScrollTo += ScrollTo;
            enterHandler = (sender, args) =>
            {
                if (!contentHovered) { contentHovered = true; scroll.SetContentHover(true); }
            };
            leaveHandler = (sender, args) =>
            {
                if (contentHovered && !IsDisposed && !ClientRectangle.Contains(PointToClient(Cursor.Position)))
                {
                    contentHovered = false;
                    scroll.SetContentHover(false);
                }
            };
            MouseEnter += enterHandler;
            MouseLeave += leaveHandler;
            AttachHover(content);
        }

        private void AttachHover(Control root)
        {
            root.MouseEnter += enterHandler;
            root.MouseLeave += leaveHandler;
            root.ControlAdded += OnChildAdded;
            foreach (Control child in root.Controls) AttachHover(child);
        }

        private void DetachHover(Control root)
        {
            root.MouseEnter -= enterHandler;
            root.MouseLeave -= leaveHandler;
            root.ControlAdded -= OnChildAdded;
            foreach (Control child in root.Controls) DetachHover(child);
        }

        private void OnChildAdded(object sender, ControlEventArgs e)
        {
            AttachHover(e.Control);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                scrollMotion.Dispose();
                MouseEnter -= enterHandler;
                MouseLeave -= leaveHandler;
                if (content != null) DetachHover(content);
            }
            base.Dispose(disposing);
        }

        internal void ScrollTo(int value)
        {
            int max = Math.Max(0, content.Height - Height);
            targetScroll = Math.Max(0, Math.Min(max, value));
            scrollMotion.Set(targetScroll);
            scroll.SetRange(max, Math.Max(1, Height), targetScroll);
            if (content.Top != -scroll.Value) content.Top = -scroll.Value;
        }
        internal void SetMinimumHeight(int height)
        {
            if (minimumHeight == height) return;
            int oldActual = Math.Max(Height, UiStyle.Scale(this, minimumHeight));
            minimumHeight = height;
            int newActual = Math.Max(Height, UiStyle.Scale(this, minimumHeight));
            if (oldActual != newActual) PerformLayout();
        }
        internal void RevealTop(Control target, int height)
        {
            int visibleHeight = Math.Min(ClientSize.Height, Math.Min(target.Height, height));
            if (visibleHeight <= 0) return;
            int top = PointToClient(target.PointToScreen(Point.Empty)).Y;
            int shift = top < 0 ? top : Math.Max(0, top + visibleHeight - ClientSize.Height);
            if (shift != 0) ScrollTo(scroll.Value + shift);
        }
        protected override void OnLayout(LayoutEventArgs args)
        {
            if (arranging || content == null) return;
            arranging = true;
            try
            {
                base.OnLayout(args);
                int height = Math.Max(Height, UiStyle.Scale(this, minimumHeight));
                int barWidth = height > Height ? UiStyle.Scale(this, 10) : 0;
                int max = Math.Max(0, height - Height);
                targetScroll = Math.Max(0, Math.Min(max, targetScroll));
                scrollMotion.Set(Math.Min(max, scroll.Value));
                scroll.SetRange(max, Math.Max(1, Height), scroll.Value);
                scroll.Bounds = new Rectangle(Math.Max(0, Width - barWidth), 0, barWidth, Height);
                int availableWidth = Math.Max(1, Width - barWidth);
                content.Bounds = new Rectangle(0, -scroll.Value, availableWidth, height);
            }
            finally { arranging = false; }
        }
        protected override void OnMouseWheel(MouseEventArgs args)
        {
            base.OnMouseWheel(args);
            int max = Math.Max(0, content.Height - Height);
            int delta = (int)Math.Round(args.Delta / 120.0 * UiStyle.Scale(this, 76));
            int next = Math.Max(0, Math.Min(max, targetScroll - delta));
            if (next != targetScroll)
            {
                targetScroll = next;
                if (Motion.Allowed && !WindowEnvironment.OffscreenTests)
                    scrollMotion.SpringTo(targetScroll, 170);
                else
                    ScrollTo(targetScroll);
            }
            if (!contentHovered) { contentHovered = true; scroll.SetContentHover(true); }
        }
    }

    internal class SectionRule : Panel
    {
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (var pen = new Pen(AppTheme.Divider))
                e.Graphics.DrawLine(pen, 0, 0, Width, 0);
        }
    }

    internal sealed class InsetRule : Control
    {
        internal int InsetLeft = UiStyle.Space16;
        internal int InsetRight;
        internal InsetRule()
        {
            DoubleBuffered = true;
            TabStop = false;
            Height = 1;
            Margin = Padding.Empty;
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            Color bg = UiStyle.ParentSurface(this);
            e.Graphics.Clear(bg);
            int left = UiStyle.Scale(this, InsetLeft);
            int right = Math.Max(left + 1, Width - UiStyle.Scale(this, InsetRight));
            using (var pen = new Pen(AppTheme.Divider))
                e.Graphics.DrawLine(pen, left, Height / 2, right, Height / 2);
        }
    }

    internal sealed class StatusBadge : Control
    {
        private string badgeText = "";
        private Color tone = AppTheme.Subtle;
        private bool showDot = true;

        internal string BadgeText
        {
            get { return badgeText; }
            set
            {
                if (string.Equals(badgeText, value, StringComparison.Ordinal)) return;
                badgeText = value ?? "";
                Invalidate();
            }
        }
        internal Color Tone
        {
            get { return tone; }
            set
            {
                if (tone.ToArgb() == value.ToArgb()) return;
                tone = value;
                Invalidate();
            }
        }
        internal bool ShowDot
        {
            get { return showDot; }
            set
            {
                if (showDot == value) return;
                showDot = value;
                Invalidate();
            }
        }

        internal StatusBadge()
        {
            DoubleBuffered = true;
            TabStop = false;
            Font = UiStyle.CaptionStrong;
            Margin = Padding.Empty;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        public override Size GetPreferredSize(Size proposedSize)
        {
            Size text = TextRenderer.MeasureText(string.IsNullOrEmpty(badgeText) ? "状态" : badgeText, Font,
                Size.Empty, TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            int padX = UiStyle.Scale(this, 8);
            int dotSpace = showDot ? UiStyle.Scale(this, 10) : 0;
            return new Size(text.Width + padX * 2 + dotSpace, Math.Max(UiStyle.Scale(this, 22), text.Height + UiStyle.Scale(this, 4)));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(UiStyle.ParentSurface(this));
            if (string.IsNullOrEmpty(badgeText) || Width < 4 || Height < 4) return;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            float scale = UiStyle.Dpi(this) / 96F;
            Color fg = AppTheme.Text(tone);
            Color bg = AppTheme.SemanticTint(tone);
            var rect = new RectangleF(.5F, .5F, Width - 1, Height - 1);
            using (var path = UiStyle.RoundRect(rect, rect.Height / 2F))
            using (var brush = new SolidBrush(bg))
                e.Graphics.FillPath(brush, path);

            int textLeft = UiStyle.Scale(this, 8);
            if (showDot)
            {
                float dot = 6F * scale;
                using (var dotBrush = new SolidBrush(fg))
                    e.Graphics.FillEllipse(dotBrush, textLeft, (Height - dot) / 2F, dot, dot);
                textLeft += UiStyle.Scale(this, 10);
            }
            var textRect = new Rectangle(textLeft, 0, Math.Max(0, Width - textLeft - UiStyle.Scale(this, 6)), Height);
            TextRenderer.DrawText(e.Graphics, badgeText, Font, textRect, fg,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }
    }

    internal sealed class StatusBanner : RoundedPanel
    {
        private readonly Panel dot = new Panel();
        private readonly Label message = new Label();
        private readonly RoundedButton closeButton = new RoundedButton();
        private readonly System.Windows.Forms.Timer autoHide = new System.Windows.Forms.Timer();
        private Color tone = AppTheme.Muted;

        internal StatusBanner()
        {
            CornerRadius = UiStyle.ControlRadius;
            Padding = new Padding(UiStyle.Space12, UiStyle.Space4, UiStyle.Space8, UiStyle.Space4);
            Margin = new Padding(0, 0, 0, UiStyle.Space12);
            BackColor = AppTheme.ElevatedSurface;
            Visible = false;

            var grid = UiStyle.Grid(3, 1);
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, UiStyle.Space16));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, UiStyle.Space24));
            grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            dot.Dock = DockStyle.Fill;
            dot.Margin = Padding.Empty;
            dot.Paint += (sender, args) =>
            {
                args.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                int s = UiStyle.Scale(dot, 8);
                using (var brush = new SolidBrush(AppTheme.Text(tone)))
                    args.Graphics.FillEllipse(brush, (dot.Width - s) / 2F, (dot.Height - s) / 2F, s, s);
            };
            message.Dock = DockStyle.Fill;
            message.Margin = Padding.Empty;
            message.Font = UiStyle.Caption;
            message.ForeColor = AppTheme.Ink;
            message.TextAlign = ContentAlignment.MiddleLeft;
            message.AutoEllipsis = true;
            message.AccessibleName = "操作通知";

            closeButton.Icon = UiIcon.Close;
            closeButton.IconOnly = true;
            closeButton.TextOnly = true;
            closeButton.Dock = DockStyle.Fill;
            closeButton.Margin = Padding.Empty;
            closeButton.AccessibleName = "关闭通知";
            closeButton.Click += (sender, args) => Dismiss();

            grid.Controls.Add(dot, 0, 0);
            grid.Controls.Add(message, 1, 0);
            grid.Controls.Add(closeButton, 2, 0);
            Controls.Add(grid);

            autoHide.Interval = 5000;
            autoHide.Tick += (sender, args) => Dismiss();
        }

        internal event Action VisibilityChangedByBanner;

        internal void ShowMessage(string text, Color semantic, bool autoDismiss)
        {
            autoHide.Stop();
            tone = semantic;
            message.Text = text ?? "";
            AppTheme.SetForeground(message, AppTheme.Ink);
            dot.Invalidate();
            bool wasVisible = Visible;
            Visible = true;
            if (!wasVisible && VisibilityChangedByBanner != null) VisibilityChangedByBanner();
            if (autoDismiss) autoHide.Start();
        }

        internal void Dismiss()
        {
            autoHide.Stop();
            if (!Visible) return;
            Visible = false;
            if (VisibilityChangedByBanner != null) VisibilityChangedByBanner();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) autoHide.Dispose();
            base.Dispose(disposing);
        }
    }

    internal static class UiStyle
    {
        internal const int Space4 = 4, Space8 = 8, Space12 = 12, Space16 = 16, Space20 = 20,
            Space24 = 24, Space32 = 32, Space40 = 40, Space48 = 48;
        internal const int HeaderHeight = 44, ButtonHeight = 36, CompactHeight = 32, Gap = Space12, SmallGap = Space8;
        internal const int LargeButtonHeight = 36, AppHeaderHeight = Space48, StatusBarHeight = Space32,
            SidebarWidth = 216, CollapsedSidebarWidth = 64, MinimumWindowWidth = 960, MinimumWindowHeight = 640,
            CompactWindowWidth = 860, CompactWindowHeight = 540, ExpandedSidebarBreakpoint = 1120;
        internal const int ButtonMotion = 140, StatusMotion = 200, PageMotion = 220;
        internal const float SmallRadius = 6, ControlRadius = 8, CardRadius = 12, DialogRadius = 14, NavigationRadius = ControlRadius;
        internal const int SpinnerPeriodMs = 1500;

        private static readonly string Family = PickFont("SF Pro Text", "Segoe UI Variable Text", "Segoe UI");
        private static readonly string Semibold = PickFont("SF Pro Display", "Segoe UI Variable Text Semibold", "Segoe UI Semibold");
        private static readonly string MonoFamily = PickFont("Cascadia Mono", "Consolas", "Segoe UI");

        internal static readonly Font Body = FontAt(13);
        internal static readonly Font BodyStrong = FontAt(13, true);
        internal static readonly Font Caption = FontAt(12);
        internal static readonly Font CaptionStrong = FontAt(12, true);
        internal static readonly Font MonoCaption = new Font(MonoFamily, 12 * .75F);
        internal static readonly Font Button = BodyStrong;
        internal static readonly Font PageTitle = FontAt(22, true);
        internal static readonly Font LeadTitle = FontAt(24, true);
        internal static readonly Font SectionTitle = FontAt(15, true);
        internal static readonly Font HeroTitle = SectionTitle;
        internal static readonly Font Subtitle = FontAt(14, true);
        internal static readonly Font DiagramCaption = new Font(Family, 12F, FontStyle.Regular, GraphicsUnit.Pixel);
        internal static readonly Font DiagramTitle = new Font(Family, 14F, FontStyle.Bold, GraphicsUnit.Pixel);
        internal static Padding PagePadding { get { return new Padding(32, 22, 32, 24); } }
        internal static Padding CardPadding { get { return new Padding(Space20); } }
        internal static Padding DensePadding { get { return new Padding(Space16); } }

        private static Font FontAt(int logicalPixels, bool semibold = false)
        {
            return new Font(semibold ? Semibold : Family, logicalPixels * .75F);
        }

        private static string PickFont(params string[] names)
        {
            foreach (string name in names)
                using (var font = new Font(name, 10F))
                    if (string.Equals(font.Name, name, StringComparison.OrdinalIgnoreCase)) return name;
            return "Microsoft YaHei UI";
        }

        private static int NativeDpi(Control control)
        {
            Control root = control.TopLevelControl ?? control;
            return root.DeviceDpi;
        }
        internal static int Dpi(Control control) { return WindowEnvironment.OffscreenTests && WindowEnvironment.LayoutDpi > 0 ? WindowEnvironment.LayoutDpi : NativeDpi(control); }
        internal static Color ParentSurface(Control control)
        {
            for (Control parent = control.Parent; parent != null; parent = parent.Parent)
                if (parent.BackColor.A == 255) return parent.BackColor;
            return AppTheme.Background(AppTheme.Page);
        }

        internal static int Scale(Control control, int value) { return (int)Math.Round(value * Dpi(control) / 96F); }
        internal static int TextHeight(Control control) { return (int)Math.Ceiling(control.Font.GetHeight(NativeDpi(control))); }
        internal static TableLayoutPanel Grid(int columns, int rows)
        {
            return new BufferedGrid { Dock = DockStyle.Fill, ColumnCount = columns, RowCount = rows, Margin = Padding.Empty };
        }

        private sealed class BufferedGrid : TableLayoutPanel
        {
            internal BufferedGrid() { DoubleBuffered = true; }
            protected override void OnLayout(LayoutEventArgs args)
            {
                var trace = NavigationTrace.Current;
                if (trace != null) trace.BeginLayout();
                try { base.OnLayout(args); } finally { if (trace != null) trace.EndLayout(); }
            }
        }

        internal sealed class PageTitleLabel : Label
        {
            private readonly Motion.Value reveal;

            internal PageTitleLabel()
            {
                DoubleBuffered = true;
                reveal = new Motion.Value(this, 1F);
            }

            protected override void OnVisibleChanged(EventArgs e)
            {
                base.OnVisibleChanged(e);
                if (reveal == null || !Visible || !IsHandleCreated || !Motion.Allowed) return;
                var main = TopLevelControl as MainWindow;
                if (main != null && main.IsPreparingPresentation) return;
                reveal.Set(0F);
                reveal.To(1F, PageMotion);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                if (reveal == null || reveal.Current >= 1F) { base.OnPaint(e); return; }
                var bounds = ClientRectangle;
                int offset = (int)Math.Round(UiStyle.Scale(this, Space8) * (1F - reveal.Current));
                bounds.X += offset;
                bounds.Width = Math.Max(0, bounds.Width - offset);
                TextRenderer.DrawText(e.Graphics, Text, Font, bounds,
                    Motion.Blend(ParentSurface(this), ForeColor, .45F + .55F * reveal.Current),
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis |
                    TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing && reveal != null) reveal.Dispose();
                base.Dispose(disposing);
            }
        }

        internal static Control CreateDisclosure(string title, out Button toggle)
        {
            return CreateDisclosure(title, UiIcon.Sliders, out toggle);
        }

        internal static Control CreateDisclosure(string title, UiIcon icon, out Button toggle)
        {
            var button = new RoundedButton
            {
                Text = title,
                Dock = DockStyle.Fill,
                Margin = Padding.Empty,
                Icon = icon,
                ShowChevron = true,
                TextOnly = true,
                CornerRadius = ControlRadius,
                CaptionInset = Space12,
                AccessibleName = title,
                AccessibleDescription = "已收起"
            };
            AppTheme.ActionButton(button, false);
            button.ForeColor = AppTheme.Ink;
            button.Font = UiStyle.BodyStrong;
            toggle = button;
            return button;
        }

        internal static Label GroupCaption(string title)
        {
            return new Label
            {
                Text = title,
                Dock = DockStyle.Fill,
                Margin = Padding.Empty,
                Padding = new Padding(Space12, 0, 0, Space4),
                Font = CaptionStrong,
                ForeColor = AppTheme.Muted,
                TextAlign = ContentAlignment.BottomLeft
            };
        }

        internal static Control Header(string title)
        {
            return new PageTitleLabel
            {
                Text = title,
                Dock = DockStyle.Fill,
                Margin = new Padding(0, 0, 0, Space12),
                Font = PageTitle,
                ForeColor = AppTheme.Ink,
                AutoEllipsis = true,
                TextAlign = ContentAlignment.MiddleLeft
            };
        }

        internal static RoundedPanel Card(bool compact = false)
        {
            return new RoundedPanel
            {
                Dock = DockStyle.Fill,
                BackColor = AppTheme.Surface,
                Padding = compact ? DensePadding : CardPadding,
                Margin = Padding.Empty
            };
        }

        internal static Control Metric(string title, UiIcon icon, out Label value, out Label note, bool includeNote = true)
        {
            int column = icon == UiIcon.None ? 0 : 1;
            var grid = Grid(column + 1, includeNote ? 3 : 2);
            if (column != 0)
            {
                grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Space24));
                var symbol = new PictureBox { Dock = DockStyle.Fill, Margin = Padding.Empty, TabStop = false };
                symbol.Paint += (sender, args) =>
                {
                    int size = Scale(symbol, 16);
                    DrawIcon(args.Graphics, icon, new RectangleF(0, (symbol.Height - size) / 2F, size, size), AppTheme.Text(AppTheme.Muted));
                };
                grid.Controls.Add(symbol, 0, 0);
                grid.SetRowSpan(symbol, 1);
            }
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, Space20));
            grid.RowStyles.Add(new RowStyle(includeNote ? SizeType.Absolute : SizeType.Percent, includeNote ? Space24 : 100));
            if (includeNote) grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            grid.Controls.Add(MetricLabel(title, Caption, AppTheme.Muted), column, 0);
            value = MetricLabel("", Subtitle, AppTheme.Ink);
            value.AccessibleName = title + "状态";
            grid.Controls.Add(value, column, 1);
            if (column != 0) grid.SetColumnSpan(value, 1);
            note = includeNote ? MetricLabel("", Caption, AppTheme.Muted) : null;
            if (note != null) grid.Controls.Add(note, column, 2);
            return grid;
        }

        private static Label MetricLabel(string text, Font font, Color color)
        {
            return new Label
            {
                Text = text,
                Font = font,
                ForeColor = color,
                Dock = DockStyle.Fill,
                Margin = Padding.Empty,
                TextAlign = ContentAlignment.MiddleLeft,
                AutoEllipsis = true
            };
        }

        internal static Control Entry(Control input, string accessibleName)
        {
            return new EntryFrame(input, accessibleName);
        }

        internal static void ReadOnlyText(TextBox text, string accessibleName)
        {
            text.AccessibleName = accessibleName;
            text.Dock = DockStyle.Fill;
            text.Font = Body;
            text.ReadOnly = text.Multiline = true;
            text.ScrollBars = ScrollBars.Vertical;
            text.BorderStyle = BorderStyle.None;
            text.BackColor = AppTheme.Surface;
            text.ForeColor = AppTheme.Ink;
        }

        internal static void SetState(Label title, Label detail, string heading, string message, bool error = false)
        {
            title.Text = heading;
            detail.Text = message;
            AppTheme.SetForeground(title, error ? AppTheme.Error : AppTheme.Ink);
            AppTheme.SetForeground(detail, AppTheme.Muted);
        }

        internal static void ConfigureChoice(ComboBox choice)
        {
            choice.FlatStyle = FlatStyle.Flat;
            choice.DrawMode = DrawMode.OwnerDrawFixed;
            choice.Font = Body;
            choice.DrawItem += (sender, args) =>
            {
                bool selected = (args.State & DrawItemState.Selected) != 0;
                using (var brush = new SolidBrush(AppTheme.Background(selected ? AppTheme.Pill : AppTheme.Surface)))
                    args.Graphics.FillRectangle(brush, args.Bounds);
                string text = args.Index < 0 ? choice.Text : choice.GetItemText(choice.Items[args.Index]);
                TextRenderer.DrawText(args.Graphics, text, choice.Font, Rectangle.Inflate(args.Bounds, -Space4, 0),
                    AppTheme.Text(AppTheme.Ink), TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                if ((args.State & DrawItemState.Focus) != 0) args.DrawFocusRectangle();
            };
            choice.FontChanged += (sender, args) => choice.ItemHeight = TextHeight(choice) + Scale(choice, Space8);
            choice.ItemHeight = TextHeight(choice) + Scale(choice, Space8);
        }

        internal static GraphicsPath RoundRect(RectangleF bounds, float radius)
        {
            var path = new GraphicsPath();
            float diameter = Math.Min(radius * 2, Math.Min(bounds.Width, bounds.Height));
            if (diameter <= 0) return path;
            path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
            path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
            path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
            path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90);
            path.CloseFigure();
            return path;
        }

        internal static void DrawIcon(Graphics graphics, UiIcon icon, RectangleF bounds, Color color, float progress = 0F)
        {
            if (icon == UiIcon.None) return;
            var state = graphics.Save();
            graphics.TranslateTransform(bounds.X, bounds.Y);
            graphics.ScaleTransform(bounds.Width / 24F, bounds.Height / 24F);
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var pen = new Pen(color, 1.8F) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                switch (icon)
                {
                    case UiIcon.Connect:
                        graphics.DrawEllipse(pen, 2.5F, 13.5F, 6, 6);
                        graphics.DrawEllipse(pen, 15.5F, 4.5F, 6, 6);
                        graphics.DrawLine(pen, 8F, 15F, 16F, 9F);
                        break;
                    case UiIcon.Home:
                        graphics.DrawLines(pen, new[] { new PointF(3, 11), new PointF(12, 3.5F), new PointF(21, 11) });
                        graphics.DrawLines(pen, new[] { new PointF(5.5F, 10), new PointF(5.5F, 20.5F), new PointF(18.5F, 20.5F), new PointF(18.5F, 10) });
                        break;
                    case UiIcon.Network:
                        graphics.DrawEllipse(pen, 3.5F, 3.5F, 17, 17);
                        graphics.DrawEllipse(pen, 8.2F, 3.5F, 7.6F, 17);
                        graphics.DrawLine(pen, 3.5F, 12, 20.5F, 12);
                        break;
                    case UiIcon.Settings:
                        for (int i = 0; i < 3; i++)
                        {
                            float y = 6 + i * 6, x = i == 1 ? 15 : 9;
                            graphics.DrawLine(pen, 3.5F, y, x - 2.8F, y);
                            graphics.DrawLine(pen, x + 2.8F, y, 20.5F, y);
                            graphics.DrawEllipse(pen, x - 2.8F, y - 2.8F, 5.6F, 5.6F);
                        }
                        break;
                    case UiIcon.Sidebar:
                        graphics.DrawRectangle(pen, 3, 4.5F, 18, 15);
                        float divider = 8.5F + 2.5F * Math.Max(0F, Math.Min(1F, progress));
                        graphics.DrawLine(pen, divider, 4.5F, divider, 19.5F);
                        break;
                    case UiIcon.External:
                        graphics.DrawLines(pen, new[] { new PointF(10, 4.5F), new PointF(4.5F, 4.5F), new PointF(4.5F, 19.5F), new PointF(19.5F, 19.5F), new PointF(19.5F, 14) });
                        graphics.DrawLines(pen, new[] { new PointF(14, 4), new PointF(20, 4), new PointF(20, 10) });
                        graphics.DrawLine(pen, 11.5F, 12.5F, 19.5F, 4.5F);
                        break;
                    case UiIcon.ProxyRoute:
                        graphics.DrawEllipse(pen, 3.5F, 4, 4.5F, 4.5F);
                        graphics.DrawEllipse(pen, 3.5F, 15.5F, 4.5F, 4.5F);
                        graphics.DrawEllipse(pen, 16, 9.75F, 4.5F, 4.5F);
                        graphics.DrawBezier(pen, 8, 6.25F, 12.5F, 6.25F, 11.5F, 12, 16, 12);
                        graphics.DrawBezier(pen, 8, 17.75F, 12.5F, 17.75F, 11.5F, 12, 16, 12);
                        break;
                    case UiIcon.Gamepad:
                        graphics.DrawArc(pen, 3, 6.5F, 18, 11, 0, 360);
                        graphics.DrawLine(pen, 8, 10, 8, 14);
                        graphics.DrawLine(pen, 6, 12, 10, 12);
                        graphics.DrawEllipse(pen, 14.2F, 10, 1.4F, 1.4F);
                        graphics.DrawEllipse(pen, 16.6F, 12.4F, 1.4F, 1.4F);
                        break;
                    case UiIcon.WifiSignal:
                        graphics.DrawArc(pen, 3, 5.5F, 18, 18, 225, 90);
                        graphics.DrawArc(pen, 6.5F, 9.5F, 11, 11, 225, 90);
                        graphics.DrawEllipse(pen, 11, 16.5F, 2, 2);
                        break;
                    case UiIcon.Steps:
                        graphics.DrawLine(pen, 9, 6.5F, 20, 6.5F);
                        graphics.DrawLine(pen, 9, 12, 20, 12);
                        graphics.DrawLine(pen, 9, 17.5F, 20, 17.5F);
                        graphics.DrawEllipse(pen, 3.8F, 5.2F, 2.6F, 2.6F);
                        graphics.DrawEllipse(pen, 3.8F, 10.7F, 2.6F, 2.6F);
                        graphics.DrawEllipse(pen, 3.8F, 16.2F, 2.6F, 2.6F);
                        break;
                    case UiIcon.LogTerminal:
                        graphics.DrawRectangle(pen, 3.5F, 4.5F, 17, 15);
                        graphics.DrawLines(pen, new[] { new PointF(7.5F, 9.5F), new PointF(10.5F, 12), new PointF(7.5F, 14.5F) });
                        graphics.DrawLine(pen, 12.5F, 14.5F, 16.5F, 14.5F);
                        break;
                    case UiIcon.Sliders:
                        graphics.DrawLine(pen, 4, 8, 20, 8);
                        graphics.DrawLine(pen, 4, 16, 20, 16);
                        graphics.DrawEllipse(pen, 8, 5.5F, 5, 5);
                        graphics.DrawEllipse(pen, 12.5F, 13.5F, 5, 5);
                        break;
                    case UiIcon.Copy:
                        graphics.DrawRectangle(pen, 8.5F, 8.5F, 11, 11);
                        graphics.DrawLines(pen, new[] { new PointF(15.5F, 8.5F), new PointF(15.5F, 4.5F), new PointF(4.5F, 4.5F), new PointF(4.5F, 15.5F), new PointF(8.5F, 15.5F) });
                        break;
                    case UiIcon.Chevron:
                        graphics.TranslateTransform(12, 12);
                        graphics.RotateTransform(90F * Math.Max(0F, Math.Min(1F, progress)));
                        graphics.TranslateTransform(-12, -12);
                        graphics.DrawLines(pen, new[] { new PointF(9.5F, 6.5F), new PointF(15, 12), new PointF(9.5F, 17.5F) });
                        break;
                    case UiIcon.Close:
                        graphics.DrawLine(pen, 7, 7, 17, 17);
                        graphics.DrawLine(pen, 17, 7, 7, 17);
                        break;
                }
            }
            graphics.Restore(state);
        }
    }

    internal sealed class EntryFrame : RoundedPanel
    {
        private readonly Control input;
        private readonly Motion.Value focus;
        internal EntryFrame(Control input, string accessibleName)
        {
            if (input == null) throw new ArgumentNullException("input");
            this.input = input;
            focus = new Motion.Value(this, 0F);
            Dock = DockStyle.Fill;
            Padding = new Padding(UiStyle.Space12, UiStyle.Space4, UiStyle.Space12, UiStyle.Space4);
            Margin = Padding.Empty;
            BackColor = AppTheme.InputSurface;
            CornerRadius = UiStyle.ControlRadius;
            input.AccessibleName = accessibleName;
            input.Font = UiStyle.Body;
            input.BackColor = AppTheme.InputSurface;
            input.ForeColor = AppTheme.Ink;
            input.Dock = DockStyle.None;
            input.Margin = Padding.Empty;
            input.FontChanged += (sender, args) => PerformLayout();
            var text = input as TextBox;
            if (text != null) text.BorderStyle = BorderStyle.None;
            var number = input as NumericUpDown;
            if (number != null) number.BorderStyle = BorderStyle.None;
            input.Enter += (sender, args) => focus.SpringTo(1F, UiStyle.StatusMotion);
            input.Leave += (sender, args) => focus.SpringTo(0F, UiStyle.StatusMotion);
            Controls.Add(input);
        }
        protected override void Dispose(bool disposing) { if (disposing && focus != null) focus.Dispose(); base.Dispose(disposing); }
        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (input == null) return;
            int height = input.PreferredSize.Height;
            input.Bounds = new Rectangle(Padding.Left, Math.Max(0, (Height - height) / 2),
                Math.Max(1, Width - Padding.Horizontal), height);
            input.Top = Math.Max(0, (Height - input.Height) / 2);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (Width < 2 || Height < 2) return;
            float scale = UiStyle.Dpi(this) / 96F;
            float stroke = 1F + 1F * focus.Current;
            float inset = stroke / 2F;
            using (var path = UiStyle.RoundRect(new RectangleF(inset, inset, Width - stroke, Height - stroke), CornerRadius * scale))
            using (var pen = new Pen(Motion.Blend(AppTheme.Edge, AppTheme.Focus, focus.Current), stroke))
                e.Graphics.DrawPath(pen, path);
        }
    }

    internal sealed class ThemedProgressBar : ProgressBar
    {
        private readonly Motion.Value amount;
        private float target;
        internal ThemedProgressBar()
        {
            amount = new Motion.Value(this, 0F);
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }
        protected override void Dispose(bool disposing) { if (disposing && amount != null) amount.Dispose(); base.Dispose(disposing); }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(UiStyle.ParentSurface(this));
            if (Width < 2 || Height < 2) return;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            var area = new RectangleF(0, 0, Width, Height);
            using (var track = UiStyle.RoundRect(area, Height / 2F))
            using (var brush = new SolidBrush(AppTheme.Background(AppTheme.Pill)))
                e.Graphics.FillPath(brush, track);
            float portion = (Value - Minimum) / (float)Math.Max(1, Maximum - Minimum);
            if (portion != target) { target = portion; amount.To(portion, 220); }
            float width = Width * amount.Current;
            if (width < 1) return;
            using (var fill = UiStyle.RoundRect(new RectangleF(0, 0, width, Height), Height / 2F))
            using (var brush = new SolidBrush(AppTheme.Background(AppTheme.Accent)))
                e.Graphics.FillPath(brush, fill);
        }
    }
}

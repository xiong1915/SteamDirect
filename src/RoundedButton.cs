using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace SteamDirect
{
    internal class RoundedButton : Button
    {
        private bool hovering, pointerDown, spaceDown;
        private readonly Motion.Value interaction;
        private readonly Motion.Value selection;
        private readonly Motion.Value chevron;
        private bool selected, chevronExpanded;

        internal bool SelectedNavigation
        {
            get { return selected; }
            set
            {
                if (selected == value) return;
                selected = value;
                if (selection != null) selection.SpringTo(selected ? 1F : 0F, UiStyle.StatusMotion);
                else Invalidate();
            }
        }

        internal bool ShowChevron;
        internal bool ChevronExpanded
        {
            get { return chevronExpanded; }
            set
            {
                if (chevronExpanded == value) return;
                chevronExpanded = value;
                if (chevron != null) chevron.SpringTo(chevronExpanded ? 1F : 0F, UiStyle.StatusMotion);
                else Invalidate();
            }
        }

        internal void SetChevronExpandedImmediate(bool expanded)
        {
            chevronExpanded = expanded;
            if (chevron != null) chevron.Set(expanded ? 1F : 0F);
            Invalidate();
        }

        internal UiIcon Icon = UiIcon.None;
        internal float CornerRadius = UiStyle.ControlRadius;
        internal int CaptionInset = UiStyle.Space12;
        internal bool TextOnly;
        internal bool IconOnly;
        internal float SidebarProgress;
        internal const TextFormatFlags CaptionFlags = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;

        private bool IsNavigation { get { return Icon == UiIcon.Home || Icon == UiIcon.Network || Icon == UiIcon.Settings; } }

        internal Rectangle CaptionBounds
        {
            get
            {
                int rightPad = ShowChevron ? UiStyle.Scale(this, UiStyle.Space32) : UiStyle.Scale(this, CaptionInset);
                int left = UiStyle.Scale(this, Icon == UiIcon.None ? CaptionInset : (IsNavigation ? 40 : 38));
                return new Rectangle(left, 2, Math.Max(0, Width - left - rightPad), Math.Max(0, Height - 4));
            }
        }

        internal RoundedButton()
        {
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            UseVisualStyleBackColor = false;
            Cursor = Cursors.Hand;
            interaction = new Motion.Value(this, 0F);
            selection = new Motion.Value(this, 0F);
            chevron = new Motion.Value(this, 0F);
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        private void UpdateMotion()
        {
            if (interaction == null) return;
            if (Enabled && (spaceDown || pointerDown && hovering))
                interaction.To(1F, UiStyle.ButtonMotion / 2);
            else
                interaction.SpringTo(Enabled && hovering ? .55F : 0F, UiStyle.ButtonMotion + 40);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                interaction.Dispose();
                selection.Dispose();
                chevron.Dispose();
            }
            base.Dispose(disposing);
        }
        protected override void OnEnabledChanged(EventArgs e)
        {
            base.OnEnabledChanged(e);
            if (!Enabled) hovering = pointerDown = spaceDown = false;
            UpdateMotion();
        }
        protected override void OnMouseEnter(EventArgs e) { hovering = true; UpdateMotion(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hovering = false; UpdateMotion(); base.OnMouseLeave(e); }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            bool inside = ClientRectangle.Contains(e.Location);
            if (inside != hovering) { hovering = inside; UpdateMotion(); }
            base.OnMouseMove(e);
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                hovering = ClientRectangle.Contains(e.Location);
                pointerDown = true;
                UpdateMotion();
            }
            base.OnMouseDown(e);
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                hovering = ClientRectangle.Contains(e.Location);
                pointerDown = false;
                UpdateMotion();
            }
            base.OnMouseUp(e);
        }
        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!Capture && pointerDown) { pointerDown = false; UpdateMotion(); }
        }
        protected override void OnKeyDown(KeyEventArgs e) { if (e.KeyCode == Keys.Space && !spaceDown) { spaceDown = true; UpdateMotion(); } base.OnKeyDown(e); }
        protected override void OnKeyUp(KeyEventArgs e) { if (e.KeyCode == Keys.Space) { spaceDown = false; UpdateMotion(); } base.OnKeyUp(e); }
        protected override void OnLostFocus(EventArgs e) { pointerDown = spaceDown = false; UpdateMotion(); base.OnLostFocus(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Color background = UiStyle.ParentSurface(this);
            e.Graphics.Clear(background);
            if (Width < 2 || Height < 2) return;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            float scale = UiStyle.Dpi(this) / 96F;
            float radius = Math.Min(CornerRadius * scale, (Math.Min(Width, Height) - 1) / 2F);
            var box = new RectangleF(.5F, .5F, Width - 1, Height - 1);
            if (IsNavigation && Parent != null && Parent.Parent != null)
            {
                var rail = Parent.Parent;
                box.Width = Math.Max(1, Math.Min(Width, rail.Width - rail.Padding.Horizontal) - 1);
            }
            Color hover = FlatAppearance.MouseOverBackColor.A == 0 ? BackColor : FlatAppearance.MouseOverBackColor;
            Color down = FlatAppearance.MouseDownBackColor.A == 0 ? hover : FlatAppearance.MouseDownBackColor;
            float amount = interaction.Current;
            bool navigation = IsNavigation;
            bool isPrimary = BackColor.ToArgb() == AppTheme.Background(AppTheme.Accent).ToArgb();

            Color fill = !Enabled ? AppTheme.DisabledSurface :
                amount <= .55F ? Motion.Blend(BackColor, hover, amount / .55F) : Motion.Blend(hover, down, (amount - .55F) / .45F);
            if (navigation && Enabled)
            {
                Color selectedBg = AppTheme.SidebarSelectionFill;
                Color baseFill = Motion.Blend(background, selectedBg, selection.Current);
                Color targetHover = Motion.Blend(baseFill, AppTheme.IsDark ? Color.White : Color.Black, .06F);
                fill = Motion.Blend(baseFill, targetHover, Math.Min(1F, amount / .55F));
            }
            if (TextOnly && Enabled && amount > 0)
                fill = Motion.Blend(background, AppTheme.SurfaceHover, Math.Min(1F, amount / .55F));

            if (!TextOnly || (Enabled && amount > 0))
            {
                using (var path = UiStyle.RoundRect(box, radius))
                {
                    using (var brush = new SolidBrush(fill)) e.Graphics.FillPath(brush, path);
                    if (!navigation && !TextOnly && !isPrimary && !IconOnly)
                    {
                        using (var border = new Pen(Enabled ? AppTheme.Edge : AppTheme.Divider, Math.Max(1F, scale * .85F)))
                            e.Graphics.DrawPath(border, path);
                    }
                    else if (isPrimary && Enabled)
                    {
                        using (var top = new Pen(Color.FromArgb(40, 255, 255, 255), 1F))
                            e.Graphics.DrawLine(top, box.Left + radius, box.Top + 1F, box.Right - radius, box.Top + 1F);
                    }
                }
            }

            // macOS Sequoia navigation: no left vertical indicator bar — pure full-row capsule fill.
            var bounds = CaptionBounds;
            Color textColor = !Enabled ? AppTheme.Text(AppTheme.Disabled) :
                navigation
                    ? Motion.Blend(AppTheme.Text(AppTheme.Muted), AppTheme.Text(AppTheme.Ink), selection.Current)
                    : ForeColor;
            Color iconColor = !Enabled ? AppTheme.Text(AppTheme.Disabled) :
                navigation
                    ? Motion.Blend(AppTheme.Text(AppTheme.Muted), AppTheme.Text(AppTheme.Accent), selection.Current)
                    : (ShowChevron ? AppTheme.Text(AppTheme.Muted) : textColor);
            var alignment = (TextOnly || ShowChevron) ? TextFormatFlags.Left : TextFormatFlags.HorizontalCenter;
            float captionAlpha = navigation ? Math.Max(0F, Math.Min(1F, 1F - SidebarProgress * 2.4F)) : 1F;
            bool showCaption = navigation
                ? ((!IconOnly || SidebarProgress < 0.42F) && captionAlpha > 0.02F && box.Width > bounds.Left + 18 * scale)
                : !IconOnly;
            if (Icon != UiIcon.None)
            {
                float size = (navigation ? 17F : 16F) * scale;
                float left;
                if (navigation)
                {
                    float expandedLeft = (40F * scale - size) / 2F;
                    float collapsedLeft = Math.Max(0F, (box.Width - size) / 2F);
                    float t = Math.Max(0F, Math.Min(1F, SidebarProgress));
                    left = expandedLeft + (collapsedLeft - expandedLeft) * t;
                }
                else
                {
                    left = IconOnly ? (Width - size) / 2F : 12F * scale;
                }
                UiStyle.DrawIcon(e.Graphics, Icon, new RectangleF(left, (Height - size) / 2F, size, size), iconColor, SidebarProgress);
                alignment = TextFormatFlags.Left;
            }
            if (showCaption)
            {
                Color drawTextColor = navigation ? Motion.Blend(fill, textColor, captionAlpha) : textColor;
                TextRenderer.DrawText(e.Graphics, Text, Font, bounds, drawTextColor,
                    alignment | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | CaptionFlags);
            }
            if (ShowChevron)
            {
                float chevSize = 14F * scale;
                float chevLeft = Width - UiStyle.Scale(this, UiStyle.Space12) - chevSize;
                UiStyle.DrawIcon(e.Graphics, UiIcon.Chevron, new RectangleF(chevLeft, (Height - chevSize) / 2F, chevSize, chevSize),
                    AppTheme.Text(AppTheme.Subtle), chevron.Current);
            }
            if (Focused && ShowFocusCues)
            {
                float focusStroke = Math.Max(1.5F, 1.8F * scale);
                using (var outline = UiStyle.RoundRect(RectangleF.Inflate(box, -focusStroke / 2F, -focusStroke / 2F), Math.Max(1F, radius - 1F)))
                using (var focus = new Pen(AppTheme.Focus, focusStroke))
                    e.Graphics.DrawPath(focus, outline);
            }
        }
    }
}

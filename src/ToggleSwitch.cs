using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace SteamDirect
{
    internal sealed class ToggleSwitch : CheckBox
    {
        private readonly Motion.Value position;
        private readonly Motion.Value hover;
        private bool suppressMotion;
        internal ToggleSwitch()
        {
            position = new Motion.Value(this, Checked ? 1F : 0F, InvalidateTrack);
            hover = new Motion.Value(this, 0F, InvalidateTrack);
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        internal void SetCheckedImmediate(bool value)
        {
            suppressMotion = true;
            try
            {
                Checked = value;
                if (position != null) position.Set(value ? 1F : 0F);
            }
            finally { suppressMotion = false; }
        }

        protected override void OnCheckedChanged(EventArgs e)
        {
            base.OnCheckedChanged(e);
            if (position == null) return;
            if (suppressMotion) position.Set(Checked ? 1F : 0F);
            else position.SpringTo(Checked ? 1F : 0F, 220);
        }
        protected override void OnMouseEnter(EventArgs e) { hover.SpringTo(1F, UiStyle.ButtonMotion); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover.SpringTo(0F, UiStyle.ButtonMotion); base.OnMouseLeave(e); }
        protected override void OnEnabledChanged(EventArgs e)
        {
            base.OnEnabledChanged(e);
            if (!Enabled && hover != null) hover.Set(0F);
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (position != null) position.Dispose();
                if (hover != null) hover.Dispose();
            }
            base.Dispose(disposing);
        }
        private RectangleF TrackBounds()
        {
            float scale = UiStyle.Dpi(this) / 96F;
            float width = 38 * scale, height = 22 * scale;
            return new RectangleF(Math.Max(0, Width - width - 2 * scale), (Height - height) / 2F, width, height);
        }

        private void InvalidateTrack()
        {
            Invalidate(Rectangle.Inflate(Rectangle.Ceiling(TrackBounds()), 4, 4));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Color surface = UiStyle.ParentSurface(this);
            using (var background = new SolidBrush(surface)) e.Graphics.FillRectangle(background, e.ClipRectangle);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            float scale = UiStyle.Dpi(this) / 96F;
            var bounds = TrackBounds();
            float width = bounds.Width, height = bounds.Height, top = bounds.Y, left = bounds.X;
            float travel = Math.Max(0F, Math.Min(1F, position.Current));

            // macOS Sequoia Switch: rgba(120,120,128,0.36) off track blended cleanly onto surface.
            Color offTrack = AppTheme.BlendColor(surface, Color.FromArgb(120, 120, 128), .36);
            Color onTrack = AppTheme.Background(AppTheme.Accent);
            Color track = !Enabled ? AppTheme.DisabledSurface : Motion.Blend(offTrack, onTrack, travel);
            if (Enabled && hover.Current > 0F)
                track = Motion.Blend(track, AppTheme.IsDark ? Color.White : Color.Black, .08F * hover.Current);
            using (var path = UiStyle.RoundRect(bounds, height / 2F))
            using (var brush = new SolidBrush(track))
                e.Graphics.FillPath(brush, path);

            // 18x18 crisp white thumb with soft downward drop shadow (0 1px 3px rgba(0,0,0,0.35)).
            float inset = 2 * scale;
            float thumb = height - inset * 2;
            float thumbX = left + inset + (width - thumb - inset * 2) * travel;
            var thumbRect = new RectangleF(thumbX, top + inset, thumb, thumb);
            if (Enabled)
            {
                var shadowOuter = new RectangleF(thumbRect.X - .4F * scale, thumbRect.Y + 1.2F * scale, thumbRect.Width + .8F * scale, thumbRect.Height + .8F * scale);
                using (var shadow = new SolidBrush(Color.FromArgb(AppTheme.IsDark ? 65 : 32, 0, 0, 0)))
                    e.Graphics.FillEllipse(shadow, shadowOuter);
                var shadowInner = new RectangleF(thumbRect.X, thumbRect.Y + 1F * scale, thumbRect.Width, thumbRect.Height);
                using (var shadow = new SolidBrush(Color.FromArgb(AppTheme.IsDark ? 90 : 48, 0, 0, 0)))
                    e.Graphics.FillEllipse(shadow, shadowInner);
            }
            Color thumbColor = Enabled ? Color.White : AppTheme.BlendColor(surface, Color.White, .55);
            using (var brush = new SolidBrush(thumbColor)) e.Graphics.FillEllipse(brush, thumbRect);
            using (var rim = new Pen(Color.FromArgb(AppTheme.IsDark ? 36 : 24, 0, 0, 0), Math.Max(.75F, scale * .6F)))
                e.Graphics.DrawEllipse(rim, thumbRect);

            if (!string.IsNullOrEmpty(Text))
            {
                var textBounds = Rectangle.FromLTRB(0, 0, Math.Max(0, (int)(left - 12 * scale)), Height);
                if (e.ClipRectangle.IntersectsWith(textBounds))
                    TextRenderer.DrawText(e.Graphics, Text, Font, textBounds,
                        Enabled ? ForeColor : AppTheme.Text(AppTheme.Muted),
                        TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
            }
            if (Focused && ShowFocusCues)
            {
                var ring = RectangleF.Inflate(bounds, 2 * scale, 2 * scale);
                using (var path = UiStyle.RoundRect(ring, ring.Height / 2F))
                using (var pen = new Pen(AppTheme.Focus, Math.Max(1.5F, 1.6F * scale)))
                    e.Graphics.DrawPath(pen, path);
            }
        }
    }
}

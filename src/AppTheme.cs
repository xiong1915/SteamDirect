using System;
using System.Drawing;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace SteamDirect
{
    internal static class AppTheme
    {
        internal const string DefaultAccent = "#007AFF";
        internal static readonly string[] AccentPresets = {
            "#007AFF", "#30D158", "#5E5CE6", "#BF5AF2", "#FF9F0A", "#FF375F"
        };
        private static readonly Color DefaultAccentColor = Color.FromArgb(0x00, 0x7A, 0xFF);
        private static readonly Color DarkDefaultAccent = Color.FromArgb(0x0A, 0x84, 0xFF);
        private static readonly Color ApplePrimaryBlue = Color.FromArgb(0x00, 0x71, 0xE3);
        internal static bool IsDark = true;

        // Distinct semantic color keys mapped to macOS Sequoia light/dark tokens.
        internal static readonly Color Page = Color.FromArgb(0xF5, 0xF5, 0xF7);
        internal static readonly Color Ink = Color.FromArgb(0x1D, 0x1D, 0x1F);
        internal static readonly Color Muted = Color.FromArgb(0x6E, 0x6E, 0x73);
        internal static readonly Color Accent = DefaultAccentColor;
        internal static readonly Color Pill = Color.FromArgb(0xE5, 0xE5, 0xEA);
        internal static readonly Color Surface = Color.White;
        internal static readonly Color InputSurface = Color.FromArgb(0xF2, 0xF2, 0xF7);
        internal static readonly Color ElevatedSurface = Color.FromArgb(0xEC, 0xEC, 0xF1);
        internal static readonly Color Rail = Color.FromArgb(0xEF, 0xEF, 0xF4);
        internal static readonly Color Success = Color.FromArgb(0x28, 0xCD, 0x41);
        internal static readonly Color Warning = Color.FromArgb(0xFF, 0x95, 0x00);
        internal static readonly Color Error = Color.FromArgb(0xFF, 0x3B, 0x30);
        internal static readonly Color Info = Muted;
        internal static readonly Color Disabled = Color.FromArgb(145, 145, 145);
        internal static readonly Color Subtle = Color.FromArgb(0x8E, 0x8E, 0x93);

        internal static Color ThemeColor = DefaultAccentColor;
        private static Color primary, primaryFill, primaryHover, primaryPressed, accentText, tone, primaryText;
        private static Color canvas, surface, surfaceHover, surfacePressed, elevated, inputBg, railBg, disabledBg, sidebarSelection;
        private static Color mutedText, subtleText, inkText, successText, warningText, errorText, focus;

        // macOS Sequoia Dark Mode tokens
        private static readonly Color DarkCanvas = Color.FromArgb(0x14, 0x14, 0x16);
        private static readonly Color DarkRail = Color.FromArgb(0x1E, 0x1E, 0x20);
        private static readonly Color DarkSurface = Color.FromArgb(0x22, 0x22, 0x25);
        private static readonly Color DarkSurfaceHover = Color.FromArgb(0x29, 0x29, 0x2D);
        private static readonly Color DarkSurfacePressed = Color.FromArgb(0x2F, 0x2F, 0x34);
        private static readonly Color DarkElevated = Color.FromArgb(0x28, 0x28, 0x2C);
        private static readonly Color DarkInput = Color.FromArgb(0x1A, 0x1A, 0x1D);
        private static readonly Color DarkEdge = Color.FromArgb(0x32, 0x32, 0x35);
        private static readonly Color DarkDivider = Color.FromArgb(0x2D, 0x2D, 0x31);
        private static readonly Color DarkInk = Color.FromArgb(0xF5, 0xF5, 0xF7);
        private static readonly Color DarkMuted = Color.FromArgb(0x98, 0x98, 0x9D);
        private static readonly Color DarkSubtle = Color.FromArgb(0x63, 0x63, 0x66);
        private static readonly Color DarkDisabledBg = Color.FromArgb(0x2A, 0x2A, 0x2E);

        // macOS Sequoia Light Mode tokens
        private static readonly Color LightSurfaceHover = Color.FromArgb(0xF7, 0xF7, 0xFA);
        private static readonly Color LightSurfacePressed = Color.FromArgb(0xEF, 0xEF, 0xF4);
        private static readonly Color LightEdge = Color.FromArgb(0xE5, 0xE5, 0xEA);
        private static readonly Color LightDivider = Color.FromArgb(0xE5, 0xE5, 0xEA);
        private static readonly Color LightDisabledBg = Color.FromArgb(0xEC, 0xEC, 0xF0);

        internal static Color AccentForeground { get { return primaryText; } }
        internal static Color PrimaryFill { get { return primaryFill; } }
        internal static Color PrimaryHover { get { return primaryHover; } }
        internal static Color PrimaryPressed { get { return primaryPressed; } }
        internal static Color DisabledSurface { get { return disabledBg; } }
        internal static Color SurfaceHover { get { return surfaceHover; } }
        internal static Color SurfacePressed { get { return surfacePressed; } }
        internal static Color SidebarSelectionFill { get { return sidebarSelection; } }
        internal static Color Edge { get { return IsDark ? DarkEdge : LightEdge; } }
        internal static Color Divider { get { return IsDark ? DarkDivider : LightDivider; } }
        internal static Color TopHighlight { get { return IsDark ? Color.FromArgb(14, 255, 255, 255) : Color.Transparent; } }
        internal static Color CardShadowLine { get { return IsDark ? Color.Transparent : Color.FromArgb(16, 0, 0, 0); } }
        internal static Color Focus { get { return focus; } }
        internal static Color Hover { get { return IsDark ? DarkSurfaceHover : Blend(surface, inkText, .055); } }

        internal static Color SemanticTint(Color semantic)
        {
            Color resolved = Text(semantic);
            return Blend(surface, resolved, IsDark ? .18 : .11);
        }

        internal static Color BlendColor(Color a, Color b, double amount)
        {
            return Blend(a, b, amount);
        }

        internal static bool TryColor(string value, out Color color)
        {
            color = DefaultAccentColor;
            int rgb;
            if (value == null || value.Length != 7 || value[0] != '#') return false;
            for (int i = 1; i < value.Length; i++) if (!Uri.IsHexDigit(value[i])) return false;
            if (!int.TryParse(value.Substring(1), System.Globalization.NumberStyles.HexNumber,
                    System.Globalization.CultureInfo.InvariantCulture, out rgb)) return false;
            color = Color.FromArgb((rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255);
            return true;
        }

        internal static string ColorCode(Color color) { return "#" + color.R.ToString("X2") + color.G.ToString("X2") + color.B.ToString("X2"); }

        private static Color Blend(Color a, Color b, double amount)
        {
            amount = Math.Max(0, Math.Min(1, amount));
            return Color.FromArgb((int)Math.Round(a.R + (b.R - a.R) * amount),
                (int)Math.Round(a.G + (b.G - a.G) * amount), (int)Math.Round(a.B + (b.B - a.B) * amount));
        }

        private static double Luminance(Color color)
        {
            return .2126 * Linear(color.R) + .7152 * Linear(color.G) + .0722 * Linear(color.B);
        }

        private static double Linear(byte channel)
        {
            double value = channel / 255.0;
            return value <= .04045 ? value / 12.92 : Math.Pow((value + .055) / 1.055, 2.4);
        }

        internal static double Contrast(Color a, Color b)
        {
            double x = Luminance(a), y = Luminance(b);
            return (Math.Max(x, y) + .05) / (Math.Min(x, y) + .05);
        }

        private static void UpdatePalette()
        {
            bool usingDefault = ThemeColor.ToArgb() == DefaultAccentColor.ToArgb();
            primary = IsDark && usingDefault ? DarkDefaultAccent : ThemeColor;
            // Default primary button fill uses Apple Blue #0071E3 so white text achieves WCAG >= 4.5:1 in both modes.
            primaryFill = usingDefault ? ApplePrimaryBlue : ThemeColor;

            canvas = IsDark ? DarkCanvas : Page;
            railBg = IsDark ? DarkRail : Rail;
            surface = IsDark ? DarkSurface : Color.White;
            surfaceHover = IsDark ? DarkSurfaceHover : LightSurfaceHover;
            surfacePressed = IsDark ? DarkSurfacePressed : LightSurfacePressed;
            elevated = IsDark ? DarkElevated : Color.White;
            inputBg = IsDark ? DarkInput : InputSurface;
            disabledBg = IsDark ? DarkDisabledBg : LightDisabledBg;
            inkText = IsDark ? DarkInk : Ink;
            mutedText = IsDark ? DarkMuted : Muted;
            subtleText = IsDark ? DarkSubtle : Subtle;
            sidebarSelection = IsDark ? Blend(DarkRail, primary, .22) : Blend(Rail, primary, .14);

            primaryHover = IsDark ? Blend(primaryFill, Color.White, .10) : Blend(primaryFill, Color.Black, .10);
            primaryPressed = IsDark ? Blend(primaryFill, Color.Black, .18) : Blend(primaryFill, Color.Black, .20);
            if (Contrast(primaryHover, primaryFill) < 1.06)
                primaryHover = IsDark ? Blend(primaryFill, Color.Black, .12) : Blend(primaryFill, Color.White, .14);
            if (Contrast(primaryPressed, primaryFill) < 1.12)
                primaryPressed = IsDark ? Blend(primaryFill, Color.White, .20) : Blend(primaryFill, Color.White, .24);

            double whiteContrast = Contrast(Color.White, primaryFill);
            Color darkLabel = Color.FromArgb(0x11, 0x11, 0x13);
            double darkContrast = Contrast(darkLabel, primaryFill);
            primaryText = whiteContrast >= 4.5 ? Color.White :
                darkContrast >= 4.5 ? darkLabel :
                (whiteContrast >= darkContrast ? Color.White : Color.Black);

            Color textSurface = IsDark ? surface : canvas;
            Color limit = IsDark ? Color.White : Color.Black;
            accentText = primary;
            for (int i = 0; i < 24 && Contrast(accentText, textSurface) < 4.5; i++)
                accentText = Blend(accentText, limit, .12);
            tone = IsDark ? Color.FromArgb(0x30, 0x30, 0x35) : Blend(Color.White, inkText, .07);
            for (int i = 0; i < 24 && Contrast(accentText, tone) < 4.5; i++)
                accentText = Blend(accentText, limit, .12);

            focus = Readable(IsDark ? Blend(primary, Color.White, .08) : primary, textSurface);
            successText = Readable(IsDark ? Color.FromArgb(0x30, 0xD1, 0x58) : Success, textSurface);
            warningText = Readable(IsDark ? Color.FromArgb(0xFF, 0x9F, 0x0A) : Warning, textSurface);
            errorText = Readable(IsDark ? Color.FromArgb(0xFF, 0x45, 0x3A) : Error, textSurface);
        }

        private static Color Readable(Color color, Color background)
        {
            Color target = IsDark ? Color.White : Color.Black;
            for (int i = 0; i < 24 && Contrast(color, background) < 4.5; i++) color = Blend(color, target, .12);
            return color;
        }

        static AppTheme() { UpdatePalette(); }
        private sealed class Original
        {
            internal Color Back, Fore;
            internal FlatStyle ButtonStyle;
            internal bool VisualStyle;
            internal Original(Control control)
            {
                Back = control.BackColor; Fore = control.ForeColor;
                var button = control as ButtonBase;
                if (button != null) { ButtonStyle = button.FlatStyle; VisualStyle = button.UseVisualStyleBackColor; }
            }
        }
        private static readonly ConditionalWeakTable<Control, Original> originals = new ConditionalWeakTable<Control, Original>();
        [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
        internal static Color Text(Color light)
        {
            if (light.ToArgb() == Accent.ToArgb()) return accentText;
            if (light.ToArgb() == Color.White.ToArgb()) return light;
            if (light.ToArgb() == Success.ToArgb()) return successText;
            if (light.ToArgb() == Warning.ToArgb()) return warningText;
            if (light.ToArgb() == Error.ToArgb()) return errorText;
            if (light.ToArgb() == Disabled.ToArgb() || light.ToArgb() == SystemColors.GrayText.ToArgb())
                return IsDark ? Color.FromArgb(0x63, 0x63, 0x66) : Color.FromArgb(0x98, 0x98, 0x9D);
            if (light.ToArgb() == Subtle.ToArgb()) return subtleText;
            if (light.ToArgb() == Muted.ToArgb()) return mutedText;
            return inkText;
        }
        internal static Color Background(Color light)
        {
            if (light.A == 0) return light;
            if (light.ToArgb() == Rail.ToArgb()) return railBg;
            if (light.ToArgb() == InputSurface.ToArgb()) return inputBg;
            if (light.ToArgb() == ElevatedSurface.ToArgb()) return elevated;
            if (light.ToArgb() == Pill.ToArgb()) return tone;
            if (light.ToArgb() == Accent.ToArgb()) return primaryFill;
            if (light.ToArgb() == Page.ToArgb()) return canvas;
            if (light.ToArgb() == Color.White.ToArgb() || light.IsSystemColor) return surface;
            return light;
        }
        internal static void SetForeground(Control control, Color light)
        {
            var original = originals.GetValue(control, c => new Original(c));
            original.Fore = light;
            control.ForeColor = Text(light);
        }
        internal static void SetBackground(Control control, Color light)
        {
            var original = originals.GetValue(control, c => new Original(c));
            original.Back = light;
            control.BackColor = Background(light);
        }

        internal static void ActionButton(Button button, bool primary)
        {
            button.FlatStyle = FlatStyle.Flat;
            button.UseVisualStyleBackColor = false;
            button.BackColor = primary ? Accent : Pill;
            button.ForeColor = primary ? Color.White : Ink;
            button.FlatAppearance.BorderSize = 0;
            button.Cursor = Cursors.Hand;
            button.Font = UiStyle.Button;
        }

        private sealed class MenuPalette { internal bool Applied, Dark; }
        private static readonly ConditionalWeakTable<ContextMenuStrip, MenuPalette> menuPalettes =
            new ConditionalWeakTable<ContextMenuStrip, MenuPalette>();

        internal static void ApplyTray(ContextMenuStrip menu)
        {
            var palette = menuPalettes.GetValue(menu, key => new MenuPalette());
            if (palette.Applied && palette.Dark == IsDark) return;
            palette.Applied = true;
            palette.Dark = IsDark;
            menu.ShowImageMargin = false;
            menu.ShowCheckMargin = false;
            menu.Font = UiStyle.Body;
            menu.Padding = new Padding(6);
            menu.Renderer = new RoundedMenuRenderer();
            menu.BackColor = Background(ElevatedSurface);
            foreach (ToolStripItem item in menu.Items)
            {
                item.ForeColor = Text(Ink);
                item.Padding = new Padding(12, 7, 12, 7);
            }
            menu.SizeChanged -= RoundMenu;
            menu.SizeChanged += RoundMenu;
            RoundMenu(menu, EventArgs.Empty);
        }

        private static void RoundMenu(object sender, EventArgs args)
        {
            var menu = (ContextMenuStrip)sender;
            if (menu.Width < 2 || menu.Height < 2) return;
            var old = menu.Region;
            using (var path = UiStyle.RoundRect(new RectangleF(0, 0, menu.Width, menu.Height), UiStyle.ControlRadius * UiStyle.Dpi(menu) / 96F))
                menu.Region = new Region(path);
            if (old != null) old.Dispose();
        }

        private sealed class RoundedMenuRenderer : ToolStripProfessionalRenderer
        {
            internal RoundedMenuRenderer() : base(new MenuColors()) { RoundedEdges = false; }
            protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
            {
                e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using (var path = UiStyle.RoundRect(new RectangleF(.5F, .5F, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1), UiStyle.ControlRadius * UiStyle.Dpi(e.ToolStrip) / 96F))
                using (var pen = new Pen(Edge)) e.Graphics.DrawPath(pen, path);
            }
            protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
            {
                if (!e.Item.Selected) return;
                e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using (var path = UiStyle.RoundRect(new RectangleF(2, 1, e.Item.Width - 4, e.Item.Height - 2), UiStyle.SmallRadius * UiStyle.Dpi(e.ToolStrip) / 96F))
                using (var brush = new SolidBrush(Hover)) e.Graphics.FillPath(brush, path);
            }
        }

        private sealed class MenuColors : ProfessionalColorTable
        {
            public override Color ToolStripDropDownBackground { get { return Background(ElevatedSurface); } }
            public override Color MenuItemSelected { get { return Hover; } }
            public override Color MenuItemBorder { get { return Edge; } }
            public override Color MenuBorder { get { return Edge; } }
            public override Color SeparatorDark { get { return Divider; } }
            public override Color SeparatorLight { get { return ToolStripDropDownBackground; } }
        }
        private static void Capture(Control control)
        {
            originals.GetValue(control, c => new Original(c));
            foreach (Control child in control.Controls) Capture(child);
        }
        private sealed class NativeThemeState { internal bool Applied, Dark; }
        private static readonly ConditionalWeakTable<Control, NativeThemeState> nativeThemes =
            new ConditionalWeakTable<Control, NativeThemeState>();
        private static readonly ConditionalWeakTable<Form, NativeThemeState> titleThemes =
            new ConditionalWeakTable<Form, NativeThemeState>();

        private static bool ResolveSolidLabelSurface(Control label, out Color color)
        {
            color = Color.Transparent;
            for (Control parent = label.Parent; parent != null; parent = parent.Parent)
            {
                var rp = parent as RoundedPanel;
                if (rp != null)
                {
                    if (rp.EnableHoverLift) return false;
                    var pOrig = originals.GetValue(parent, c => new Original(c));
                    if (pOrig.Back.A == 255) { color = Background(pOrig.Back); return true; }
                    return false;
                }
                if (parent is SidebarPanel) { color = Background(Rail); return true; }
                var tlp = parent as TableLayoutPanel;
                if (tlp != null)
                {
                    var pOrig = originals.GetValue(parent, c => new Original(c));
                    if (pOrig.Back.A == 255 && (pOrig.Back.ToArgb() == Page.ToArgb() || pOrig.Back.ToArgb() == Rail.ToArgb()))
                    {
                        color = Background(pOrig.Back);
                        return true;
                    }
                    continue;
                }
                if (parent is FlowLayoutPanel) continue;
                var orig = originals.GetValue(parent, c => new Original(c));
                if (orig.Back.A == 255 && !parent.IsDisposed)
                {
                    color = Background(orig.Back);
                    return true;
                }
            }
            return false;
        }

        private static void Paint(Control control, bool skipInvalidate)
        {
            var original = originals.GetValue(control, c => new Original(c));
            if (control is Label)
            {
                Color solidSurface;
                control.BackColor = ResolveSolidLabelSurface(control, out solidSurface) ? solidSurface : Color.Transparent;
            }
            else
            {
                bool transparent = control is PictureBox || control is FlowLayoutPanel ||
                    (control is TableLayoutPanel && original.Back.ToArgb() != Page.ToArgb() && original.Back.ToArgb() != Rail.ToArgb());
                control.BackColor = transparent ? Color.Transparent : Background(original.Back);
            }
            control.ForeColor = Text(original.Fore);
            var scroller = control as ScrollableControl;
            if (control is ListView || control is TextBoxBase || control is ComboBox ||
                control is DataGridView || (scroller != null && scroller.AutoScroll) || control is ScrollBar)
            {
                control.HandleCreated -= NativeThemeCreated;
                control.HandleCreated += NativeThemeCreated;
                if (control.IsHandleCreated) ApplyNativeTheme(control);
            }
            var grid = control as DataGridView;
            if (grid != null)
            {
                grid.BackgroundColor = Background(Color.White);
                grid.GridColor = Divider;
                grid.EnableHeadersVisualStyles = false;
                grid.ColumnHeadersDefaultCellStyle.BackColor = Background(Page);
                grid.ColumnHeadersDefaultCellStyle.ForeColor = Text(Muted);
                grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = Background(Page);
                grid.ColumnHeadersDefaultCellStyle.SelectionForeColor = Text(Muted);
                grid.DefaultCellStyle.BackColor = Background(Color.White);
                grid.DefaultCellStyle.ForeColor = Text(Ink);
                grid.DefaultCellStyle.SelectionBackColor = Background(Pill);
                grid.DefaultCellStyle.SelectionForeColor = Text(Ink);
            }
            var button = control as ButtonBase;
            if (button != null)
            {
                button.FlatStyle = IsDark ? FlatStyle.Flat : original.ButtonStyle;
                button.UseVisualStyleBackColor = IsDark ? false : original.VisualStyle;
            }
            var push = control as Button;
            if (push != null)
            {
                bool isPrimary = original.Back.ToArgb() == Accent.ToArgb();
                if (isPrimary)
                {
                    push.BackColor = primaryFill;
                    push.ForeColor = primaryText;
                    push.FlatAppearance.MouseOverBackColor = primaryHover;
                    push.FlatAppearance.MouseDownBackColor = primaryPressed;
                }
                else
                {
                    push.FlatAppearance.MouseOverBackColor = Hover;
                    push.FlatAppearance.MouseDownBackColor = surfacePressed;
                }
                push.FlatAppearance.BorderColor = Edge;
                push.Paint -= PaintDisabledButton;
                if (!(push is RoundedButton)) push.Paint += PaintDisabledButton;
            }
            if (control is DarkNumericUpDown)
                control.Invalidate(true);
            foreach (Control child in control.Controls) Paint(child, skipInvalidate);
            if (!skipInvalidate) control.Invalidate();
        }
        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] private static extern int SetWindowTheme(IntPtr window, string app, string id);
        private static void NativeThemeCreated(object sender, EventArgs args) { ApplyNativeTheme((Control)sender); }
        private static void ApplyNativeTheme(Control control)
        {
            var state = nativeThemes.GetValue(control, c => new NativeThemeState());
            if (state.Applied && state.Dark == IsDark) return;
            state.Applied = true;
            state.Dark = IsDark;
            try
            {
                SetWindowTheme(control.Handle, IsDark ? "DarkMode_Explorer" : "Explorer", null);
                var combo = control as DarkComboBox;
                if (combo != null) combo.ApplyListTheme();
            }
            catch (DllNotFoundException) { } catch (EntryPointNotFoundException) { }
        }
        private static void PaintDisabledButton(object sender, PaintEventArgs args)
        {
            var button = (Button)sender;
            if (button.Enabled) return;
            using (var brush = new SolidBrush(disabledBg)) args.Graphics.FillRectangle(brush, button.ClientRectangle);
            if (button.FlatAppearance.BorderSize > 0)
                using (var pen = new Pen(Edge)) args.Graphics.DrawRectangle(pen, 0, 0, button.Width - 1, button.Height - 1);
            TextRenderer.DrawText(args.Graphics, button.Text, button.Font, button.ClientRectangle, Text(Disabled), TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
        }
        internal static void Apply(Control control)
        {
            UpdatePalette();
            bool batch = control is Form && control.IsHandleCreated && control.Visible;
            if (batch)
            {
                using (new RedrawBatch(control))
                {
                    control.SuspendLayout();
                    try { Capture(control); Paint(control, true); }
                    finally { control.ResumeLayout(false); }
                }
            }
            else
            {
                Capture(control);
                Paint(control, false);
            }
            var window = control as Form;
            if (window != null)
            {
                window.HandleCreated -= OnHandleCreated;
                window.HandleCreated += OnHandleCreated;
                if (window.IsHandleCreated) SetTitle(window);
            }
        }
        private static void OnHandleCreated(object sender, EventArgs args) { SetTitle((Form)sender); }
        private static void SetTitle(Form window)
        {
            var state = titleThemes.GetValue(window, w => new NativeThemeState());
            if (state.Applied && state.Dark == IsDark) return;
            state.Applied = true;
            state.Dark = IsDark;
            int value = IsDark ? 1 : 0;
            try
            {
                DwmSetWindowAttribute(window.Handle, 20, ref value, 4);
                int corner = 2;
                DwmSetWindowAttribute(window.Handle, 33, ref corner, 4);
            }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
        }
        internal static void SetTheme(bool dark, string colorCode)
        {
            Color color;
            if (!TryColor(colorCode, out color)) throw new ArgumentException("主题色格式应为 #RRGGBB。", "colorCode");
            if (IsDark == dark && ThemeColor.ToArgb() == color.ToArgb()) return;
            ThemeColor = color;
            IsDark = dark;
            UpdatePalette();
            foreach (Form window in Application.OpenForms) if (window.TopLevel) Apply(window);
        }
    }
}

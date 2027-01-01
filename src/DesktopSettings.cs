using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

namespace SteamDirect
{
    internal static class WindowMessages
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int RegisterWindowMessage(string name);
        [DllImport("user32.dll", SetLastError = true)]
        internal static extern bool PostMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);
        internal static readonly int ShowMain = RegisterWindowMessage("SteamDirect.ShowMain.v1");
    }

    internal sealed class UserPreferences
    {
        internal static readonly string DefaultPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SteamDirect", "settings.ini");
        internal string LogDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SteamDirect", "Logs");
        internal bool ReduceMotion;
        internal bool WindowDiagnostics;
        internal bool TrayEnabled = true;
        internal int RetentionDays = 7;
        internal bool NightMode = true;
        internal string ThemeColor = AppTheme.DefaultAccent;
        internal static UserPreferences Load(string path)
        {
            var result = new UserPreferences();
            if (!File.Exists(path)) return result;
            string[] lines; try { if (new FileInfo(path).Length > 65536) return result; lines = File.ReadAllLines(path); } catch (IOException) { return result; } catch (UnauthorizedAccessException) { return result; }
            foreach (string line in lines)
            {
                if (line.StartsWith("LogDirectory=", StringComparison.Ordinal)) { try { var value = line.Substring(13); if (Path.IsPathRooted(value)) result.LogDirectory = Path.GetFullPath(value); } catch (ArgumentException) { } catch (NotSupportedException) { } catch (PathTooLongException) { } }
                bool diagnostic; if (line.StartsWith("WindowDiagnostics=", StringComparison.Ordinal) && bool.TryParse(line.Substring(18), out diagnostic)) result.WindowDiagnostics = diagnostic;
                bool reduce; if (line.StartsWith("ReduceMotion=", StringComparison.Ordinal) && bool.TryParse(line.Substring(13), out reduce)) result.ReduceMotion = reduce;
                bool tray;
                int days;
                bool night;
                if (line.StartsWith("TrayEnabled=", StringComparison.Ordinal) && bool.TryParse(line.Substring(12), out tray)) result.TrayEnabled = tray;
                if (line.StartsWith("NightMode=", StringComparison.Ordinal) && bool.TryParse(line.Substring(10), out night)) result.NightMode = night;
                if (line.StartsWith("RetentionDays=", StringComparison.Ordinal) && int.TryParse(line.Substring(14), out days) && days >= 1 && days <= 365) result.RetentionDays = days;
                Color color;
                if (line.StartsWith("ThemeColor=", StringComparison.Ordinal) && AppTheme.TryColor(line.Substring(11), out color))
                    result.ThemeColor = AppTheme.ColorCode(color);
            }
            return result;
        }
        internal static void Save(string path, bool trayEnabled, int retentionDays, bool nightMode = false, string themeColor = AppTheme.DefaultAccent, string logDirectory = null, bool reduceMotion = false, bool windowDiagnostics = false)
        {
            if (retentionDays < 1 || retentionDays > 365) throw new ArgumentOutOfRangeException("retentionDays");
            Color color;
            if (!AppTheme.TryColor(themeColor, out color)) throw new ArgumentException("主题色格式应为 #RRGGBB。", "themeColor");
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            logDirectory = logDirectory ?? new UserPreferences().LogDirectory;
            if (!Path.IsPathRooted(logDirectory)) throw new ArgumentException("日志目录必须是绝对路径。", "logDirectory");
            logDirectory = Path.GetFullPath(logDirectory);
            string stage = path + ".new-" + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllLines(stage, new[] { "TrayEnabled=" + trayEnabled, "RetentionDays=" + retentionDays, "NightMode=" + nightMode,
                    "ThemeColor=" + AppTheme.ColorCode(color), "LogDirectory=" + (logDirectory ?? new UserPreferences().LogDirectory), "ReduceMotion=" + reduceMotion, "WindowDiagnostics=" + windowDiagnostics }, Encoding.UTF8);
                if (File.Exists(path)) File.Replace(stage, path, null); else File.Move(stage, path);
            }
            finally { if (File.Exists(stage)) File.Delete(stage); }
        }
    }

    internal static class StartupSettings
    {
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string ValueName = "SteamDirect";
        internal static bool IsEnabled()
        {
            using (var key = Registry.CurrentUser.OpenSubKey(RunKey))
                return key != null && string.Equals(key.GetValue(ValueName) as string, Command, StringComparison.OrdinalIgnoreCase);
        }
        private static string Command { get { return "\"" + Application.ExecutablePath + "\" --background"; } }
        internal static void SetEnabled(bool enabled)
        {
            using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (enabled) key.SetValue(ValueName, Command, RegistryValueKind.String);
                else key.DeleteValue(ValueName, false);
            }
        }
    }

    internal static class LogStore
    {
        private static string directoryPath;
        internal static void Initialize(string directory) { System.Threading.Interlocked.CompareExchange(ref directoryPath, directory, null); }
        internal static string DirectoryPath
        {
            get
            {
                string current = System.Threading.Volatile.Read(ref directoryPath);
                if (current != null) return current;
                Initialize(UserPreferences.Load(UserPreferences.DefaultPath).LogDirectory);
                return System.Threading.Volatile.Read(ref directoryPath);
            }
            set { System.Threading.Volatile.Write(ref directoryPath, value); }
        }
        internal static string PathForDay(string directory, DateTime day)
        {
            return Path.Combine(directory, "SteamDirect-" + day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) + ".log");
        }
        internal static int Cleanup(string directory, int retentionDays, DateTime today)
        {
            if (retentionDays < 1 || retentionDays > 365) throw new ArgumentOutOfRangeException("retentionDays");
            if (!Directory.Exists(directory)) return 0;
            if (!FilePathSafety.NoReparseAncestors(Path.GetFullPath(directory))) throw new IOException("日志目录包含重解析路径，拒绝清理。");
            int removed = 0;
            foreach (string path in Directory.EnumerateFiles(directory, "SteamDirect-*.log", SearchOption.TopDirectoryOnly))
            {
                if (!Path.GetExtension(path).Equals(".log", StringComparison.OrdinalIgnoreCase)) continue;
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) continue;
                string name = Path.GetFileNameWithoutExtension(path);
                if (!name.StartsWith("SteamDirect-", StringComparison.Ordinal)) continue;
                name = name.Substring(12);
                if (name.EndsWith("-crash", StringComparison.Ordinal)) name = name.Substring(0, name.Length - 6);
                DateTime date;
                if (!DateTime.TryParseExact(name, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out date)) continue;
                if (date.Date < today.Date.AddDays(1 - retentionDays)) { File.Delete(path); removed++; }
            }
            return removed;
        }
    }

    internal sealed class SettingsWindow : DesktopForm, IManagedPage
    {
        internal event Action SaveRequested;
#pragma warning disable 67
        internal event Action CancelRequested;
#pragma warning restore 67
        internal Action Synchronize;
        private Action syncRowsOnEnter;

        private bool reloading;
        private readonly Label feedback = new Label();
        private readonly StatusBadge savedBadge = new StatusBadge();
        private readonly System.Windows.Forms.Timer savedTimer = new System.Windows.Forms.Timer { Interval = 2200 };
        private readonly ToggleSwitch tray = new ToggleSwitch();
        private readonly ToggleSwitch startup = new ToggleSwitch();
        private readonly ToggleSwitch night = new ToggleSwitch();
        private readonly NumericUpDown days = new DarkNumericUpDown();
        private readonly TextBox colorCode = new TextBox();
        private readonly TextBox logDirectoryBox = new TextBox();
        private readonly ToggleSwitch reduce = new ToggleSwitch();
        private readonly ToggleSwitch diagnostic = new ToggleSwitch();
        private readonly SwatchDot[] swatchDots = new SwatchDot[AppTheme.AccentPresets.Length];
        private Color selectedColor;
        private string committedLogDirectory;

        private sealed class SwatchDot : Control
        {
            internal readonly string Hex;
            internal readonly Color Fill;
            private bool selected;
            private bool hovered;
            internal bool Selected
            {
                get { return selected; }
                set { if (selected == value) return; selected = value; Invalidate(); }
            }
            internal event Action<string> Picked;
            internal SwatchDot(string hex)
            {
                Hex = hex;
                AppTheme.TryColor(hex, out Fill);
                DoubleBuffered = true;
                Cursor = Cursors.Hand;
                TabStop = true;
                AccessibleRole = AccessibleRole.RadioButton;
                AccessibleName = "强调色 " + hex;
                Size = new Size(28, 28);
                Margin = new Padding(2, 0, 2, 0);
            }
            protected override void OnMouseEnter(EventArgs e) { hovered = true; Invalidate(); base.OnMouseEnter(e); }
            protected override void OnMouseLeave(EventArgs e) { hovered = false; Invalidate(); base.OnMouseLeave(e); }
            protected override void OnClick(EventArgs e) { base.OnClick(e); if (Picked != null) Picked(Hex); }
            protected override void OnKeyDown(KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) { if (Picked != null) Picked(Hex); }
                base.OnKeyDown(e);
            }
            protected override void OnPaint(PaintEventArgs e)
            {
                Color bg = UiStyle.ParentSurface(this);
                e.Graphics.Clear(bg);
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                float scale = UiStyle.Dpi(this) / 96F;
                float outer = Math.Min(Width, Height) - 4 * scale;
                float ox = (Width - outer) / 2F;
                float oy = (Height - outer) / 2F;
                if (selected || (Focused && ShowFocusCues))
                {
                    using (var ring = new Pen(selected ? Fill : AppTheme.Focus, Math.Max(1.8F, 2F * scale)))
                        e.Graphics.DrawEllipse(ring, ox, oy, outer, outer);
                }
                else if (hovered)
                {
                    using (var ring = new Pen(AppTheme.Edge, Math.Max(1F, 1.5F * scale)))
                        e.Graphics.DrawEllipse(ring, ox, oy, outer, outer);
                }
                float inset = (selected ? 3.5F : 2.5F) * scale;
                var core = new RectangleF(ox + inset, oy + inset, outer - inset * 2, outer - inset * 2);
                using (var brush = new SolidBrush(Fill)) e.Graphics.FillEllipse(brush, core);
                using (var rim = new Pen(Color.FromArgb(40, 0, 0, 0), Math.Max(.75F, scale * .6F)))
                    e.Graphics.DrawEllipse(rim, core);
            }
        }

        public void EnterPage()
        {
            if (Synchronize != null) Synchronize();
            if (syncRowsOnEnter != null) syncRowsOnEnter();
        }
        public void LeavePage() { }

        internal void Reload(UserPreferences preferences, bool autoStart)
        {
            reloading = true;
            SuspendLayout();
            try
            {
                tray.SetCheckedImmediate(preferences.TrayEnabled);
                startup.SetCheckedImmediate(autoStart);
                night.SetCheckedImmediate(preferences.NightMode);
                reduce.SetCheckedImmediate(preferences.ReduceMotion);
                diagnostic.SetCheckedImmediate(preferences.WindowDiagnostics);
                days.Value = Math.Max(days.Minimum, Math.Min(days.Maximum, preferences.RetentionDays));
                if (colorCode.Text != preferences.ThemeColor) colorCode.Text = preferences.ThemeColor;
                Color parsed;
                if (AppTheme.TryColor(preferences.ThemeColor, out parsed)) selectedColor = parsed;
                SyncSwatches();
                committedLogDirectory = preferences.LogDirectory;
                if (logDirectoryBox.Text != preferences.LogDirectory) logDirectoryBox.Text = preferences.LogDirectory;
                ClearFeedback();
            }
            finally { ResumeLayout(false); reloading = false; }
        }

        private void SyncSwatches()
        {
            string active = AppTheme.ColorCode(selectedColor);
            for (int i = 0; i < swatchDots.Length; i++)
            {
                if (swatchDots[i] != null)
                    swatchDots[i].Selected = string.Equals(swatchDots[i].Hex, active, StringComparison.OrdinalIgnoreCase);
            }
        }

        private void ClearFeedback()
        {
            savedTimer.Stop();
            savedBadge.Visible = false;
            if (feedback.Text.Length == 0) return;
            feedback.Text = "";
            AppTheme.SetForeground(feedback, AppTheme.Muted);
        }

        private void TriggerAutoSave()
        {
            if (reloading) return;
            ClearFeedback();
            if (!ValidateThemeColor()) return;
            if (!TopLevel && SaveRequested != null) SaveRequested();
        }

        internal void SetSaving(bool value)
        {
            Enabled = !value;
            if (value)
            {
                feedback.Text = "正在保存…";
                AppTheme.SetForeground(feedback, AppTheme.Muted);
            }
        }

        internal bool DiagnosticsEnabled { get { return diagnostic.Checked; } }
        internal string LogDirectory { get { return Path.GetFullPath(logDirectoryBox.Text.Trim()); } }
        internal bool ReduceMotion { get { return reduce.Checked; } }
        internal bool TrayEnabled { get { return tray.Checked; } }
        internal bool AutoStart { get { return startup.Checked; } }
        internal bool NightMode { get { return night.Checked; } }
        internal int RetentionDays { get { return (int)days.Value; } }
        internal string ThemeColor { get { return colorCode.Text.Trim().ToUpperInvariant(); } }

        internal SettingsWindow(bool trayEnabled, bool autoStart, int retentionDays, bool nightMode = false, string themeColor = AppTheme.DefaultAccent, string logDirectory = null, bool reduceMotion = false, bool windowDiagnostics = false)
        {
            reloading = true;
            SuspendLayout();
            Text = "设置";
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = UiStyle.Body;
            BackColor = AppTheme.Page;
            ForeColor = AppTheme.Ink;
            ClientSize = new Size(720, 740);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;

            AppTheme.TryColor(themeColor, out selectedColor);
            colorCode.Text = AppTheme.ColorCode(selectedColor);
            colorCode.Visible = false;
            committedLogDirectory = logDirectory ?? LogStore.DirectoryPath;

            var layout = UiStyle.Grid(1, 2);
            layout.Padding = UiStyle.PagePadding;
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, UiStyle.HeaderHeight));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            var headerBar = UiStyle.Grid(3, 1);
            headerBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            headerBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            headerBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            headerBar.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            headerBar.Controls.Add(UiStyle.Header("设置"), 0, 0);

            savedBadge.BadgeText = "已保存";
            savedBadge.Tone = AppTheme.Success;
            savedBadge.AutoSize = true;
            savedBadge.Visible = false;
            savedBadge.Anchor = AnchorStyles.Right;
            savedBadge.Margin = new Padding(UiStyle.Space8, 0, 0, UiStyle.Space12);
            feedback.Dock = DockStyle.Fill;
            feedback.Font = UiStyle.Caption;
            feedback.ForeColor = AppTheme.Muted;
            feedback.TextAlign = ContentAlignment.MiddleRight;
            feedback.Margin = new Padding(UiStyle.Space8, 0, 0, UiStyle.Space12);
            headerBar.Controls.Add(feedback, 1, 0);
            headerBar.Controls.Add(savedBadge, 2, 0);
            layout.Controls.Add(headerBar, 0, 0);

            var viewport = new SmoothScrollPanel { Dock = DockStyle.Fill, AutoScroll = true, Margin = Padding.Empty };
            var stack = UiStyle.Grid(1, 9);
            stack.Dock = DockStyle.Top;
            stack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

            const int captionH = 26;
            const int switchRowH = 58;
            const int compactRowH = 50;
            const int appearanceH = switchRowH * 2 + compactRowH + 2;
            const int startupH = switchRowH * 2 + 1;
            const int logsHeaderH = 48;
            const int logsExpandedExtraH = 1 + compactRowH + 1 + compactRowH + 1 + compactRowH + 1 + switchRowH;
            const int aboutH = 68;
            const int spacerH = 16;

            stack.RowStyles.Add(new RowStyle(SizeType.Absolute, captionH));      // 0: 外观 title
            stack.RowStyles.Add(new RowStyle(SizeType.Absolute, appearanceH));   // 1: 外观 card
            stack.RowStyles.Add(new RowStyle(SizeType.Absolute, spacerH));       // 2: spacer
            stack.RowStyles.Add(new RowStyle(SizeType.Absolute, captionH));      // 3: 启动与托盘 title
            stack.RowStyles.Add(new RowStyle(SizeType.Absolute, startupH));      // 4: 启动与托盘 card
            stack.RowStyles.Add(new RowStyle(SizeType.Absolute, spacerH));       // 5: spacer
            stack.RowStyles.Add(new RowStyle(SizeType.Absolute, captionH));      // 6: 日志与诊断 title
            stack.RowStyles.Add(new RowStyle(SizeType.Absolute, logsHeaderH));   // 7: 日志与诊断 card
            stack.RowStyles.Add(new RowStyle(SizeType.Absolute, captionH + spacerH + aboutH)); // 8: 关于 section

            // ── Group 1: 外观 ──
            stack.Controls.Add(UiStyle.GroupCaption("外观"), 0, 0);
            var appearanceCard = CreateGroupCard();
            var appearanceGrid = UiStyle.Grid(1, 5);
            appearanceGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            appearanceGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, switchRowH));
            appearanceGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, 1));
            appearanceGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, switchRowH));
            appearanceGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, 1));
            appearanceGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, compactRowH));

            night.SetCheckedImmediate(nightMode);
            reduce.SetCheckedImmediate(reduceMotion);
            appearanceGrid.Controls.Add(CreateSwitchRow("深色模式", "使用深邃灰黑表面与高对比文字", night), 0, 0);
            appearanceGrid.Controls.Add(new InsetRule { Dock = DockStyle.Fill }, 0, 1);
            appearanceGrid.Controls.Add(CreateSwitchRow("减少动画", "开启后动效立即落位，无过渡延迟", reduce), 0, 2);
            appearanceGrid.Controls.Add(new InsetRule { Dock = DockStyle.Fill }, 0, 3);
            appearanceGrid.Controls.Add(CreateAccentColorRow(), 0, 4);
            appearanceCard.Controls.Add(appearanceGrid);
            stack.Controls.Add(appearanceCard, 0, 1);

            // ── Group 2: 启动与托盘 ──
            stack.Controls.Add(UiStyle.GroupCaption("启动与托盘"), 0, 3);
            var startupCard = CreateGroupCard();
            var startupGrid = UiStyle.Grid(1, 3);
            startupGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            startupGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, switchRowH));
            startupGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, 1));
            startupGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, switchRowH));

            startup.SetCheckedImmediate(autoStart);
            tray.SetCheckedImmediate(trayEnabled);
            startupGrid.Controls.Add(CreateSwitchRow("开机自启", "登录 Windows 后静默驻留托盘", startup), 0, 0);
            startupGrid.Controls.Add(new InsetRule { Dock = DockStyle.Fill }, 0, 1);
            startupGrid.Controls.Add(CreateSwitchRow("关闭时最小化到托盘", "点击关闭按钮时隐藏到通知区域", tray), 0, 2);
            startupCard.Controls.Add(startupGrid);
            stack.Controls.Add(startupCard, 0, 4);

            // ── Group 3: 日志与诊断 (Collapsible Inset Card) ──
            stack.Controls.Add(UiStyle.GroupCaption("日志与诊断"), 0, 6);
            var logsCard = CreateGroupCard();
            logsCard.Padding = new Padding(UiStyle.Space4, 0, UiStyle.Space4, 0);
            var logsCardGrid = UiStyle.Grid(1, 2);
            logsCardGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            logsCardGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, logsHeaderH));
            logsCardGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, 0));

            Button advanced;
            var logsHeader = UiStyle.CreateDisclosure("日志与诊断", UiIcon.Sliders, out advanced);
            logsCardGrid.Controls.Add(logsHeader, 0, 0);

            var detailsGrid = UiStyle.Grid(1, 8);
            detailsGrid.Visible = false;
            detailsGrid.Padding = new Padding(UiStyle.Space12, 0, UiStyle.Space12, 0);
            detailsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            detailsGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, 1));
            detailsGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, compactRowH));
            detailsGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, 1));
            detailsGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, compactRowH));
            detailsGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, 1));
            detailsGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, compactRowH));
            detailsGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, 1));
            detailsGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, switchRowH));

            logDirectoryBox.Text = committedLogDirectory;
            logDirectoryBox.Leave += (s, e) => { if (!reloading && !string.Equals(logDirectoryBox.Text.Trim(), committedLogDirectory, StringComparison.OrdinalIgnoreCase)) TriggerAutoSave(); };
            logDirectoryBox.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; TriggerAutoSave(); } };

            var dirRow = UiStyle.Grid(2, 1);
            dirRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            dirRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            dirRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            dirRow.Controls.Add(new Label { Text = "日志目录", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 0, UiStyle.Space16, 0), Font = UiStyle.Body, ForeColor = AppTheme.Ink, TextAlign = ContentAlignment.MiddleLeft }, 0, 0);
            var dirEntry = UiStyle.Entry(logDirectoryBox, "日志保存目录（绝对路径）");
            dirEntry.Margin = new Padding(0, 7, 0, 7);
            dirRow.Controls.Add(dirEntry, 1, 0);

            days.Minimum = 1;
            days.Maximum = 365;
            days.Value = Math.Max(days.Minimum, Math.Min(days.Maximum, retentionDays));
            var retentionRow = UiStyle.Grid(2, 1);
            retentionRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            retentionRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            retentionRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            retentionRow.Controls.Add(new Label { Text = "日志保留天数（1–365）", Dock = DockStyle.Fill, Margin = Padding.Empty, Font = UiStyle.Body, ForeColor = AppTheme.Ink, TextAlign = ContentAlignment.MiddleLeft }, 0, 0);
            var daysEntry = UiStyle.Entry(days, "日志保留天数");
            daysEntry.Dock = DockStyle.None;
            daysEntry.Anchor = AnchorStyles.Right;
            daysEntry.Size = new Size(104, 32);
            daysEntry.Margin = Padding.Empty;
            retentionRow.Controls.Add(daysEntry, 1, 0);

            var cleanRow = UiStyle.Grid(2, 1);
            cleanRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            cleanRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            cleanRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            cleanRow.Controls.Add(new Label { Text = "清理已过期日志文件", Dock = DockStyle.Fill, Margin = Padding.Empty, Font = UiStyle.Body, ForeColor = AppTheme.Ink, TextAlign = ContentAlignment.MiddleLeft }, 0, 0);
            var cleanup = new RoundedButton { Text = "清理过期日志", Dock = DockStyle.None, Anchor = AnchorStyles.Right, Size = new Size(140, 32), Margin = Padding.Empty, Font = UiStyle.CaptionStrong };
            AppTheme.ActionButton(cleanup, false);
            cleanup.Click += async (sender, args) =>
            {
                if (!cleanup.Enabled) return;
                cleanup.Enabled = false;
                string directory = LogStore.DirectoryPath;
                int keepDays = RetentionDays;
                DateTime today = DateTime.Today;
                try
                {
                    int count = await System.Threading.Tasks.Task.Run(() => LogStore.Cleanup(directory, keepDays, today));
                    if (Visible && !Disposing) NoticeDialog.Show(this, "已清理 " + count + " 个过期日志文件，保留最近 " + keepDays + " 天。\r\n\r\n清理目录（当前生效）：" + directory, "日志清理");
                }
                catch (Exception ex) { if (Visible && !Disposing) NoticeDialog.Show(this, "清理未完成：" + ex.Message, "日志清理", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
                finally { if (!cleanup.IsDisposed) cleanup.Enabled = true; }
            };
            cleanRow.Controls.Add(cleanup, 1, 0);

            diagnostic.SetCheckedImmediate(windowDiagnostics);

            detailsGrid.Controls.Add(new InsetRule { Dock = DockStyle.Fill, InsetLeft = 0 }, 0, 0);
            detailsGrid.Controls.Add(dirRow, 0, 1);
            detailsGrid.Controls.Add(new InsetRule { Dock = DockStyle.Fill, InsetLeft = 0 }, 0, 2);
            detailsGrid.Controls.Add(retentionRow, 0, 3);
            detailsGrid.Controls.Add(new InsetRule { Dock = DockStyle.Fill, InsetLeft = 0 }, 0, 4);
            detailsGrid.Controls.Add(cleanRow, 0, 5);
            detailsGrid.Controls.Add(new InsetRule { Dock = DockStyle.Fill, InsetLeft = 0 }, 0, 6);
            detailsGrid.Controls.Add(CreateSwitchRow("窗口性能诊断", "记录导航与布局耗时到诊断日志", diagnostic, 0), 0, 7);

            logsCardGrid.Controls.Add(detailsGrid, 0, 1);
            logsCard.Controls.Add(logsCardGrid);
            stack.Controls.Add(logsCard, 0, 7);

            bool syncingRows = false;
            int lastScaledDpi = -1;
            bool lastExpanded = false;
            Action<bool> syncScaledRows = force =>
            {
                if (syncingRows || IsDisposed || Disposing) return;
                int dpi = UiStyle.Dpi(stack);
                bool expanded = detailsGrid.Visible;
                if (!force && lastScaledDpi == dpi && lastExpanded == expanded) return;
                syncingRows = true;
                lastScaledDpi = dpi;
                lastExpanded = expanded;
                try
                {
                    int sCaption = UiStyle.Scale(stack, captionH);
                    int sSwitch = UiStyle.Scale(stack, switchRowH);
                    int sCompact = UiStyle.Scale(stack, compactRowH);
                    int sSpacer = UiStyle.Scale(stack, spacerH);
                    int sLogsHeader = UiStyle.Scale(stack, logsHeaderH);
                    int sLogsExtra = expanded ? UiStyle.Scale(stack, logsExpandedExtraH) : 0;
                    int sAbout = UiStyle.Scale(stack, aboutH);

                    appearanceGrid.RowStyles[0].Height = sSwitch;
                    appearanceGrid.RowStyles[1].Height = 1;
                    appearanceGrid.RowStyles[2].Height = sSwitch;
                    appearanceGrid.RowStyles[3].Height = 1;
                    appearanceGrid.RowStyles[4].Height = sCompact;

                    startupGrid.RowStyles[0].Height = sSwitch;
                    startupGrid.RowStyles[1].Height = 1;
                    startupGrid.RowStyles[2].Height = sSwitch;

                    detailsGrid.RowStyles[0].Height = 1;
                    detailsGrid.RowStyles[1].Height = sCompact;
                    detailsGrid.RowStyles[2].Height = 1;
                    detailsGrid.RowStyles[3].Height = sCompact;
                    detailsGrid.RowStyles[4].Height = 1;
                    detailsGrid.RowStyles[5].Height = sCompact;
                    detailsGrid.RowStyles[6].Height = 1;
                    detailsGrid.RowStyles[7].Height = sSwitch;

                    logsCardGrid.RowStyles[0].Height = sLogsHeader;
                    logsCardGrid.RowStyles[1].Height = sLogsExtra;

                    stack.RowStyles[0].Height = sCaption;
                    stack.RowStyles[1].Height = sSwitch * 2 + sCompact + 2;
                    stack.RowStyles[2].Height = sSpacer;
                    stack.RowStyles[3].Height = sCaption;
                    stack.RowStyles[4].Height = sSwitch * 2 + 1;
                    stack.RowStyles[5].Height = sSpacer;
                    stack.RowStyles[6].Height = sCaption;
                    stack.RowStyles[7].Height = sLogsHeader + sLogsExtra;
                    stack.RowStyles[8].Height = sCaption + sSpacer + sAbout;

                    int total = 0;
                    foreach (RowStyle style in stack.RowStyles) total += (int)Math.Round(style.Height);
                    stack.Height = total;
                }
                finally { syncingRows = false; }
            };
            syncRowsOnEnter = () => syncScaledRows(false);
            Load += (sender, args) => syncScaledRows(true);
            DpiChangedAfterParent += (sender, args) => syncScaledRows(false);
            advanced.Click += (sender, args) =>
            {
                bool expand = !detailsGrid.Visible;
                using (new RedrawBatch(viewport))
                {
                    stack.SuspendLayout();
                    logsCardGrid.SuspendLayout();
                    try
                    {
                        detailsGrid.Visible = expand;
                        syncScaledRows(true);
                        var rounded = advanced as RoundedButton;
                        if (rounded != null) rounded.ChevronExpanded = expand;
                        advanced.AccessibleDescription = expand ? "已展开" : "已收起";
                    }
                    finally
                    {
                        logsCardGrid.ResumeLayout(true);
                        stack.ResumeLayout(true);
                    }
                    if (expand) viewport.ScrollControlIntoView(logsCard);
                }
            };

            // ── Group 4: 关于 (Single canonical version display) ──
            var aboutWrap = UiStyle.Grid(1, 2);
            aboutWrap.Margin = new Padding(0, 16, 0, 0);
            aboutWrap.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            aboutWrap.RowStyles.Add(new RowStyle(SizeType.Absolute, captionH));
            aboutWrap.RowStyles.Add(new RowStyle(SizeType.Absolute, aboutH));
            aboutWrap.Controls.Add(UiStyle.GroupCaption("关于"), 0, 0);

            var aboutCard = CreateGroupCard();
            aboutCard.Padding = new Padding(UiStyle.Space16, UiStyle.Space12, UiStyle.Space16, UiStyle.Space12);
            var aboutRow = UiStyle.Grid(2, 1);
            aboutRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            aboutRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 168));
            aboutRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            var aboutText = UiStyle.Grid(1, 2);
            aboutText.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            aboutText.RowStyles.Add(new RowStyle(SizeType.Percent, 52));
            aboutText.RowStyles.Add(new RowStyle(SizeType.Percent, 48));
            aboutText.Controls.Add(new Label
            {
                Text = "SteamDirect",
                Dock = DockStyle.Fill,
                Margin = Padding.Empty,
                Font = UiStyle.Subtitle,
                ForeColor = AppTheme.Ink,
                TextAlign = ContentAlignment.BottomLeft
            }, 0, 0);
            aboutText.Controls.Add(new Label
            {
                Text = "版本 " + AppVersion.Label + "  ·  开发者 xiong1915",
                Dock = DockStyle.Fill,
                Margin = Padding.Empty,
                Font = UiStyle.Caption,
                ForeColor = AppTheme.Muted,
                TextAlign = ContentAlignment.TopLeft,
                AutoEllipsis = true
            }, 0, 1);

            const string repositoryUrl = "https://github.com/xiong1915/SteamDirect";
            var github = new RoundedButton
            {
                Text = "GitHub 项目",
                Width = 168,
                Height = UiStyle.ButtonHeight,
                Anchor = AnchorStyles.Right,
                Margin = Padding.Empty,
                Icon = UiIcon.External,
                Tag = repositoryUrl,
                AccessibleDescription = repositoryUrl
            };
            AppTheme.ActionButton(github, false);
            github.Click += (sender, args) =>
            {
                try { Process.Start(new ProcessStartInfo(repositoryUrl) { UseShellExecute = true }); }
                catch (Exception ex) { NoticeDialog.Show(this, "无法打开浏览器，请访问 " + repositoryUrl + Environment.NewLine + ex.Message, "GitHub 项目"); }
            };
            aboutRow.Controls.Add(aboutText, 0, 0);
            aboutRow.Controls.Add(github, 1, 0);
            aboutCard.Controls.Add(aboutRow);
            aboutWrap.Controls.Add(aboutCard, 0, 1);
            stack.Controls.Add(aboutWrap, 0, 8);

            int lastAboutDpi = -1;
            syncRowsOnEnter = () =>
            {
                int dpi = UiStyle.Dpi(stack);
                if (lastAboutDpi != dpi)
                {
                    lastAboutDpi = dpi;
                    aboutWrap.Margin = new Padding(0, UiStyle.Scale(stack, spacerH), 0, 0);
                    aboutWrap.RowStyles[0].Height = UiStyle.Scale(stack, captionH);
                    aboutWrap.RowStyles[1].Height = UiStyle.Scale(stack, aboutH);
                }
                syncScaledRows(false);
            };
            syncScaledRows(true);
            viewport.Controls.Add(stack);
            layout.Controls.Add(viewport, 0, 1);

            // Auto-save on interactive edits.
            night.CheckedChanged += (s, e) => TriggerAutoSave();
            reduce.CheckedChanged += (s, e) => TriggerAutoSave();
            startup.CheckedChanged += (s, e) => TriggerAutoSave();
            tray.CheckedChanged += (s, e) => TriggerAutoSave();
            diagnostic.CheckedChanged += (s, e) => TriggerAutoSave();
            days.ValueChanged += (s, e) => TriggerAutoSave();
            colorCode.TextChanged += (s, e) =>
            {
                Color parsed;
                if (AppTheme.TryColor(ThemeColor, out parsed)) selectedColor = parsed;
                SyncSwatches();
                if (!reloading) ClearFeedback();
            };

            savedTimer.Tick += (s, e) =>
            {
                savedTimer.Stop();
                if (!IsDisposed) savedBadge.Visible = false;
            };

            Controls.Add(layout);
            AppTheme.Apply(this);
            ResumeLayout(true);
            reloading = false;
        }

        private static RoundedPanel CreateGroupCard()
        {
            var card = UiStyle.Card(true);
            card.Padding = Padding.Empty;
            card.CornerRadius = UiStyle.CardRadius;
            card.Margin = Padding.Empty;
            return card;
        }

        private sealed class SmoothScrollPanel : Panel
        {
            private readonly Motion.Value scrollMotion;
            private int targetY;

            internal SmoothScrollPanel()
            {
                DoubleBuffered = true;
                scrollMotion = new Motion.Value(this, 0F, () =>
                {
                    int max = Math.Max(0, VerticalScroll.Maximum - ClientSize.Height + 1);
                    int next = Math.Max(0, Math.Min(max, (int)Math.Round(scrollMotion.Current)));
                    AutoScrollPosition = new Point(-AutoScrollPosition.X, next);
                });
            }

            protected override void OnMouseWheel(MouseEventArgs e)
            {
                if (!Motion.Allowed || WindowEnvironment.OffscreenTests || !VerticalScroll.Visible)
                {
                    base.OnMouseWheel(e);
                    return;
                }
                int max = Math.Max(0, DisplayRectangle.Height - ClientSize.Height);
                int currentY = -AutoScrollPosition.Y;
                if (Motion.ActiveCount == 0 || Math.Abs(scrollMotion.Current - currentY) > 2F)
                    targetY = currentY;
                int delta = (int)Math.Round(e.Delta / 120.0 * UiStyle.Scale(this, 76));
                targetY = Math.Max(0, Math.Min(max, targetY - delta));
                scrollMotion.To(targetY, 160);
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing && scrollMotion != null) scrollMotion.Dispose();
                base.Dispose(disposing);
            }
        }

        private sealed class SwitchRowPanel : Panel
        {
            private readonly Label titleLabel;
            private readonly Label subtitleLabel;
            private readonly CheckBox toggle;
            private readonly int padX;

            internal SwitchRowPanel(string title, string subtitle, CheckBox toggle, int padX)
            {
                this.toggle = toggle;
                this.padX = padX;
                Dock = DockStyle.Fill;
                Margin = Padding.Empty;
                BackColor = AppTheme.Surface;

                titleLabel = new Label
                {
                    Text = title,
                    Margin = Padding.Empty,
                    Font = UiStyle.Body,
                    ForeColor = AppTheme.Ink,
                    TextAlign = ContentAlignment.BottomLeft,
                    AutoEllipsis = true
                };
                subtitleLabel = new Label
                {
                    Text = subtitle,
                    Margin = Padding.Empty,
                    Font = UiStyle.Caption,
                    ForeColor = AppTheme.Muted,
                    TextAlign = ContentAlignment.TopLeft,
                    AutoEllipsis = true
                };

                toggle.Text = "";
                toggle.AccessibleName = title;
                toggle.Dock = DockStyle.None;
                toggle.Size = new Size(44, 26);
                toggle.Margin = Padding.Empty;

                Controls.Add(titleLabel);
                Controls.Add(subtitleLabel);
                Controls.Add(toggle);
            }

            protected override void OnLayout(LayoutEventArgs levent)
            {
                base.OnLayout(levent);
                if (titleLabel == null || subtitleLabel == null || toggle == null) return;
                int px = UiStyle.Scale(this, padX);
                int py = UiStyle.Scale(this, 6);
                int gap = UiStyle.Scale(this, 12);
                int toggleW = toggle.Width;
                int toggleH = toggle.Height;
                int toggleX = Math.Max(px, Width - px - toggleW);
                int toggleY = Math.Max(0, (Height - toggleH) / 2);
                toggle.SetBounds(toggleX, toggleY, toggleW, toggleH);

                int textW = Math.Max(1, toggleX - px - gap);
                int innerH = Math.Max(2, Height - py * 2);
                int topH = (int)Math.Round(innerH * 0.52);
                int bottomH = Math.Max(1, innerH - topH);
                titleLabel.SetBounds(px, py, textW, topH);
                subtitleLabel.SetBounds(px, py + topH, textW, bottomH);
            }
        }

        private static Control CreateSwitchRow(string title, string subtitle, CheckBox toggle, int padX = UiStyle.Space16)
        {
            return new SwitchRowPanel(title, subtitle, toggle, padX);
        }

        private Control CreateAccentColorRow()
        {
            var row = UiStyle.Grid(2, 1);
            row.Padding = new Padding(UiStyle.Space16, 0, UiStyle.Space16, 0);
            row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            row.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            row.Controls.Add(new Label
            {
                Text = "主题强调色",
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(0, 0, UiStyle.Space12, 0),
                Font = UiStyle.Body,
                ForeColor = AppTheme.Ink,
                TextAlign = ContentAlignment.MiddleLeft
            }, 0, 0);

            var right = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.RightToLeft,
                WrapContents = false,
                Margin = Padding.Empty,
                Padding = new Padding(0, 10, 0, 10)
            };

            var reset = new RoundedButton
            {
                Text = "重置",
                Width = 80,
                Height = 28,
                TextOnly = true,
                Font = UiStyle.CaptionStrong,
                Margin = new Padding(UiStyle.Space4, 0, 0, 0),
                AccessibleName = "重置默认强调色"
            };
            AppTheme.ActionButton(reset, false);
            reset.Click += (s, e) => ApplyPickedColor(AppTheme.DefaultAccent);

            var custom = new RoundedButton
            {
                Text = "自定义",
                Width = 96,
                Height = 28,
                Font = UiStyle.CaptionStrong,
                Margin = new Padding(UiStyle.Space8, 0, 0, 0),
                AccessibleName = "自定义主题强调色"
            };
            AppTheme.ActionButton(custom, false);
            custom.Click += (s, e) => ShowCustomColorDialog();

            right.Controls.Add(reset);
            right.Controls.Add(custom);
            for (int i = AppTheme.AccentPresets.Length - 1; i >= 0; i--)
            {
                string hex = AppTheme.AccentPresets[i];
                var dot = new SwatchDot(hex);
                dot.Picked += ApplyPickedColor;
                swatchDots[i] = dot;
                right.Controls.Add(dot);
            }
            SyncSwatches();
            row.Controls.Add(right, 1, 0);
            return row;
        }

        private void ApplyPickedColor(string hex)
        {
            Color parsed;
            if (!AppTheme.TryColor(hex, out parsed)) return;
            colorCode.Text = AppTheme.ColorCode(parsed);
            selectedColor = parsed;
            SyncSwatches();
            TriggerAutoSave();
        }

        private void ShowCustomColorDialog()
        {
            using (var dialog = new Form())
            {
                dialog.Text = "自定义强调色";
                dialog.AutoScaleDimensions = new SizeF(96, 96);
                dialog.AutoScaleMode = AutoScaleMode.Dpi;
                dialog.Font = UiStyle.Body;
                dialog.BackColor = AppTheme.Surface;
                dialog.ForeColor = AppTheme.Ink;
                dialog.FormBorderStyle = FormBorderStyle.FixedDialog;
                dialog.MaximizeBox = dialog.MinimizeBox = false;
                dialog.ShowInTaskbar = false;
                dialog.StartPosition = FormStartPosition.CenterParent;
                dialog.ClientSize = new Size(360, 200);

                Color draft = selectedColor;
                var input = new TextBox { Text = AppTheme.ColorCode(draft), Font = UiStyle.MonoCaption };
                var preview = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0, UiStyle.Space4, UiStyle.Space12, UiStyle.Space4) };
                preview.Paint += (s, e) =>
                {
                    e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                    using (var path = UiStyle.RoundRect(new RectangleF(.5F, .5F, Math.Max(1, preview.Width - 1), Math.Max(1, preview.Height - 1)), UiStyle.ControlRadius * UiStyle.Dpi(preview) / 96F))
                    {
                        using (var brush = new SolidBrush(draft)) e.Graphics.FillPath(brush, path);
                        using (var pen = new Pen(AppTheme.Edge)) e.Graphics.DrawPath(pen, path);
                    }
                };
                var errorLabel = new Label { Text = "", Dock = DockStyle.Fill, Font = UiStyle.Caption, ForeColor = AppTheme.Error, TextAlign = ContentAlignment.MiddleLeft };

                var layout = UiStyle.Grid(1, 4);
                layout.Padding = new Padding(UiStyle.Space24);
                layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
                layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

                layout.Controls.Add(new Label { Text = "输入 #RRGGBB 颜色代码或打开系统取色器", Dock = DockStyle.Fill, Font = UiStyle.Caption, ForeColor = AppTheme.Muted, TextAlign = ContentAlignment.MiddleLeft }, 0, 0);

                var row = UiStyle.Grid(3, 1);
                row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 44));
                row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 88));
                row.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
                var pickSystem = new RoundedButton { Text = "色盘…", Dock = DockStyle.Fill, Margin = new Padding(UiStyle.Space8, 3, 0, 3), Font = UiStyle.CaptionStrong };
                AppTheme.ActionButton(pickSystem, false);
                pickSystem.Click += (s, e) =>
                {
                    using (var picker = new ColorDialog { Color = draft, FullOpen = true })
                    {
                        if (picker.ShowDialog(dialog) == DialogResult.OK)
                            input.Text = AppTheme.ColorCode(picker.Color);
                    }
                };
                input.TextChanged += (s, e) =>
                {
                    Color parsed;
                    if (AppTheme.TryColor(input.Text.Trim(), out parsed))
                    {
                        draft = parsed;
                        errorLabel.Text = "";
                        preview.Invalidate();
                    }
                };
                row.Controls.Add(preview, 0, 0);
                row.Controls.Add(UiStyle.Entry(input, "颜色代码"), 1, 0);
                row.Controls.Add(pickSystem, 2, 0);
                layout.Controls.Add(row, 0, 1);
                layout.Controls.Add(errorLabel, 0, 2);

                var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false, Margin = new Padding(0, UiStyle.Space8, 0, 0) };
                var apply = new RoundedButton { Text = "应用", Width = 88, Height = UiStyle.CompactHeight, Margin = new Padding(UiStyle.Space8, 0, 0, 0) };
                var cancel = new RoundedButton { Text = "取消", Width = 80, Height = UiStyle.CompactHeight, DialogResult = DialogResult.Cancel };
                AppTheme.ActionButton(apply, true);
                AppTheme.ActionButton(cancel, false);
                apply.Click += (s, e) =>
                {
                    Color parsed;
                    if (!AppTheme.TryColor(input.Text.Trim(), out parsed))
                    {
                        errorLabel.Text = "请输入有效的 #RRGGBB 格式";
                        return;
                    }
                    dialog.DialogResult = DialogResult.OK;
                    dialog.Close();
                };
                actions.Controls.Add(apply);
                actions.Controls.Add(cancel);
                layout.Controls.Add(actions, 0, 3);
                dialog.AcceptButton = apply;
                dialog.CancelButton = cancel;
                dialog.Controls.Add(layout);
                AppTheme.Apply(dialog);
                if (dialog.ShowDialog(TopLevelControl) == DialogResult.OK)
                    ApplyPickedColor(input.Text.Trim().ToUpperInvariant());
            }
        }

        internal void ShowSaved()
        {
            feedback.Text = "设置已保存";
            AppTheme.SetForeground(feedback, AppTheme.Success);
            savedBadge.Visible = true;
            savedTimer.Stop();
            savedTimer.Start();
        }

        internal bool ValidateThemeColor()
        {
            Color parsed;
            if (AppTheme.TryColor(ThemeColor, out parsed)) return true;
            feedback.Text = "颜色格式应为 #RRGGBB，例如 " + AppTheme.DefaultAccent;
            AppTheme.SetForeground(feedback, AppTheme.Error);
            return false;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) savedTimer.Dispose();
            base.Dispose(disposing);
        }
    }
}

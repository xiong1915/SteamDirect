using System;
using System.Diagnostics;
using System.Drawing;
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
            try { File.WriteAllLines(stage, new[] { "TrayEnabled=" + trayEnabled, "RetentionDays=" + retentionDays, "NightMode=" + nightMode,
                "ThemeColor=" + AppTheme.ColorCode(color), "LogDirectory=" + (logDirectory ?? new UserPreferences().LogDirectory), "ReduceMotion=" + reduceMotion, "WindowDiagnostics=" + windowDiagnostics }, Encoding.UTF8);
            if (File.Exists(path)) File.Replace(stage, path, null); else File.Move(stage, path); } finally { if (File.Exists(stage)) File.Delete(stage); }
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
                // Framework wildcard matching can also return longer extensions or 8.3 aliases.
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
        internal event Action CancelRequested;
        internal Action Synchronize;
        public void EnterPage() { if (Synchronize != null) Synchronize(); }
        public void LeavePage() { }
        internal void Reload(UserPreferences preferences, bool autoStart)
        {
            SuspendLayout();
            try {
                tray.Checked = preferences.TrayEnabled; startup.Checked = autoStart;
                night.Checked = preferences.NightMode; reduce.Checked = preferences.ReduceMotion;
                diagnostic.Checked = preferences.WindowDiagnostics;
                days.Value = Math.Max(days.Minimum, Math.Min(days.Maximum, preferences.RetentionDays));
                if (colorCode.Text != preferences.ThemeColor) colorCode.Text = preferences.ThemeColor;
                if (logDirectoryBox.Text != preferences.LogDirectory) logDirectoryBox.Text = preferences.LogDirectory;
                feedback.Text = "";
            } finally { ResumeLayout(false); }
        }
        private readonly Label feedback = new Label();
        private readonly CheckBox tray = new ToggleSwitch();
        private readonly CheckBox startup = new ToggleSwitch();
        private readonly CheckBox night = new ToggleSwitch();
        private readonly NumericUpDown days = new NumericUpDown();
        private readonly TextBox colorCode = new TextBox();
        private readonly TextBox logDirectoryBox = new TextBox();
        private readonly CheckBox reduce = new ToggleSwitch();
        private readonly CheckBox diagnostic = new ToggleSwitch();
        private readonly Button save = new RoundedButton();
        internal void SetSaving(bool value) { Enabled = !value; save.Enabled = !value; feedback.Text = value ? "正在应用设置…" : feedback.Text; }
        internal bool DiagnosticsEnabled { get { return diagnostic.Checked; } }
        internal string LogDirectory { get { return Path.GetFullPath(logDirectoryBox.Text.Trim()); } }
        internal bool ReduceMotion { get { return reduce.Checked; } }
        private Color selectedColor;
        internal bool TrayEnabled { get { return tray.Checked; } }
        internal bool AutoStart { get { return startup.Checked; } }
        internal bool NightMode { get { return night.Checked; } }
        internal int RetentionDays { get { return (int)days.Value; } }
        internal string ThemeColor { get { return colorCode.Text.Trim().ToUpperInvariant(); } }
        internal SettingsWindow(bool trayEnabled, bool autoStart, int retentionDays, bool nightMode = false, string themeColor = AppTheme.DefaultAccent, string logDirectory = null, bool reduceMotion = false, bool windowDiagnostics = false)
        {
            SuspendLayout();
            Text = "设置";
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = UiStyle.Body;
            BackColor = AppTheme.Page;
            ForeColor = AppTheme.Ink;
            ClientSize = new Size(640, 780);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;

            var layout = UiStyle.Grid(1, 3);
            layout.Padding = UiStyle.PagePadding;
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, UiStyle.HeaderHeight));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 64));
            layout.Controls.Add(UiStyle.Header("设置"), 0, 0);

            var viewport = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Margin = Padding.Empty };
            var cards = UiStyle.Grid(1, 5);
            cards.Dock = DockStyle.Top;
            const int advancedHeight = 216;
            cards.Height = 0;
            cards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            foreach (int height in new[] { 160, 120, UiStyle.ButtonHeight, 0, 64 })
            {
                cards.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
                cards.Height += height;
            }
            viewport.Controls.Add(cards);
            layout.Controls.Add(viewport, 0, 1);

            var appearance = Section(cards, 0, "外观", UiStyle.ButtonHeight, UiStyle.ButtonHeight);
            night.Text = "深色模式";
            night.Checked = nightMode;
            night.Dock = DockStyle.Fill;
            appearance.Controls.Add(night, 0, 0);
            appearance.Controls.Add(BuildColorPicker(themeColor), 0, 2);
            reduce.Text = "减少动画";
            reduce.Checked = reduceMotion;
            reduce.Dock = DockStyle.Fill;
            appearance.Controls.Add(reduce, 0, 1);

            var behavior = Section(cards, 1, "启动与托盘", UiStyle.ButtonHeight);
            tray.Text = "关闭时最小化到托盘";
            tray.Checked = trayEnabled;
            tray.Dock = DockStyle.Fill;
            startup.Text = "开机自启";
            startup.Checked = autoStart;
            startup.Dock = DockStyle.Fill;
            behavior.Controls.Add(startup, 0, 0);
            behavior.Controls.Add(tray, 0, 1);
            Button advanced;
            const string advancedTitle = "日志与诊断";
            cards.Controls.Add(UiStyle.CreateDisclosure(advancedTitle, out advanced), 0, 2);
            var logs = Section(cards, 3, "日志目录", UiStyle.ButtonHeight, UiStyle.Space48, UiStyle.Space48);
            var details = cards.GetControlFromPosition(0, 3);
            details.Visible = false;
            advanced.Click += (sender, args) =>
            {
                bool expand = !details.Visible;
                using (new RedrawBatch(viewport))
                {
                    cards.SuspendLayout();
                    try
                    {
                        details.Visible = expand;
                        cards.RowStyles[3].Height = expand ? UiStyle.Scale(cards, advancedHeight) : 0;
                        int total = 0;
                        foreach (RowStyle style in cards.RowStyles) total += (int)Math.Round(style.Height);
                        cards.Height = total;
                        advanced.Text = (expand ? "−  " : "+  ") + advancedTitle;
                        advanced.AccessibleDescription = expand ? "已展开" : "已收起";
                    }
                    finally { cards.ResumeLayout(true); }
                    if (expand) viewport.ScrollControlIntoView(details);
                }
            };
            diagnostic.Text = "窗口性能诊断"; diagnostic.Checked = windowDiagnostics;
            diagnostic.Dock = DockStyle.Fill; logs.Controls.Add(diagnostic, 0, 3);
            logDirectoryBox.Text = logDirectory ?? LogStore.DirectoryPath;
            logs.Controls.Add(UiStyle.Entry(logDirectoryBox, "日志保存目录（绝对路径）"), 0, 0);
            var retention = UiStyle.Grid(2, 1);
            retention.Margin = new Padding(0, UiStyle.Space8, 0, 0);
            retention.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            retention.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 124));
            retention.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            retention.Controls.Add(new Label { Text = "日志保留天数（1–365）", Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft }, 0, 0);
            days.Minimum = 1;
            days.Maximum = 365;
            days.Value = retentionDays;
            retention.Controls.Add(UiStyle.Entry(days, "日志保留天数"), 1, 0);
            logs.Controls.Add(retention, 0, 1);
            var cleanup = new RoundedButton { Text = "清理过期日志", AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, MinimumSize = new Size(220, UiStyle.ButtonHeight), Height = UiStyle.ButtonHeight,
                Margin = new Padding(0, UiStyle.SmallGap, 0, 0), Anchor = AnchorStyles.Left | AnchorStyles.Top };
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
                    if (Visible && !Disposing) NoticeDialog.Show(this, "已清理 " + count + " 个过期日志文件，保留最近 " + keepDays + " 天。", "日志清理");
                }
                catch (Exception ex) { if (Visible && !Disposing) NoticeDialog.Show(this, "清理未完成：" + ex.Message, "日志清理", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
                finally { if (!cleanup.IsDisposed) cleanup.Enabled = true; }
            };
            logs.Controls.Add(cleanup, 0, 2);

            var footer = UiStyle.Grid(2, 1);
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 256)); footer.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); footer.Padding = new Padding(0, UiStyle.Space12, 0, 0);
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft,
                Margin = Padding.Empty, WrapContents = false };
            save.Text = "保存设置"; save.Width = 120; save.Height = UiStyle.ButtonHeight; save.Margin = new Padding(UiStyle.SmallGap, 0, 0, 0);
            var cancel = new RoundedButton { Text = "返回概览", DialogResult = DialogResult.Cancel,
                Width = 120, Height = UiStyle.ButtonHeight, Margin = Padding.Empty };
            save.Click += (sender, args) =>
            {
                if (!ValidateThemeColor()) return;
                if (TopLevel) DialogResult = DialogResult.OK;
                else if (SaveRequested != null) SaveRequested();
            };
            cancel.Click += (sender, args) => { if (!TopLevel && CancelRequested != null) CancelRequested(); };
            AppTheme.ActionButton(save, true);
            AppTheme.ActionButton(cancel, false);
            buttons.Controls.Add(save);
            buttons.Controls.Add(cancel);
            footer.Controls.Add(buttons, 1, 0);
            feedback.Dock = DockStyle.Fill;
            feedback.Font = UiStyle.Caption;
            feedback.ForeColor = AppTheme.Muted;
            feedback.TextAlign = ContentAlignment.MiddleLeft;
            footer.Controls.Add(feedback, 0, 0);

            var about = UiStyle.Grid(2, 1);
            about.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            about.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 168));
            about.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            about.Controls.Add(new Label { Text = "开发者 xiong1915 · " + AppVersion.Label, Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft, ForeColor = AppTheme.Muted, AutoEllipsis = true, Font = UiStyle.Caption }, 0, 0);
            const string repositoryUrl = "https://github.com/xiong1915/SteamDirect";
            var github = new RoundedButton { Text = "GitHub 项目", Dock = DockStyle.Fill,
                Margin = Padding.Empty, Icon = UiIcon.External,
                Tag = repositoryUrl, AccessibleDescription = repositoryUrl };
            AppTheme.ActionButton(github, false);
            github.Click += (sender, args) =>
            {
                try { Process.Start(new ProcessStartInfo(repositoryUrl) { UseShellExecute = true }); }
                catch (Exception ex) { NoticeDialog.Show(this, "无法打开浏览器，请访问 " + repositoryUrl + Environment.NewLine + ex.Message, "GitHub 项目"); }
            };
            about.Controls.Add(github, 1, 0);
            about.Margin = new Padding(0, UiStyle.Space12, 0, UiStyle.Space12);
            cards.Controls.Add(about, 0, 4);
            layout.Controls.Add(footer, 0, 2);
            AcceptButton = save;
            CancelButton = cancel;
            Controls.Add(layout);
            AppTheme.Apply(this);
            ResumeLayout(true);
        }

        internal void ShowSaved() { feedback.Text = "设置已保存"; }

        internal bool ValidateThemeColor()
        {
            Color parsed;
            if (AppTheme.TryColor(ThemeColor, out parsed)) return true;
            feedback.Text = "颜色格式应为 #RRGGBB，例如 " + AppTheme.DefaultAccent;
            colorCode.Focus();
            return false;
        }

        private Control BuildColorPicker(string initial)
        {
            AppTheme.TryColor(initial, out selectedColor);
            var row = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1, Margin = Padding.Empty };
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 36));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 112));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 112));
            row.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var swatch = new Panel { Dock = DockStyle.Fill, Margin = new Padding(2, 8, 8, 8),
                AccessibleName = "主题色预览" };
            swatch.Paint += (sender, args) =>
            {
                args.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using (var path = UiStyle.RoundRect(new RectangleF(.5F,.5F,Math.Max(1,swatch.Width-1),Math.Max(1,swatch.Height-1)),UiStyle.ControlRadius * UiStyle.Dpi(swatch) / 96F)) {
                    using (var brush = new SolidBrush(selectedColor)) args.Graphics.FillPath(brush,path);
                    using (var pen = new Pen(AppTheme.Edge)) args.Graphics.DrawPath(pen,path);
                }
            };
            colorCode.Text = AppTheme.ColorCode(selectedColor);
            colorCode.AccessibleName = "主题色代码";
            colorCode.TextChanged += (sender, args) =>
            {
                Color parsed;
                if (AppTheme.TryColor(ThemeColor, out parsed)) selectedColor = parsed;
                swatch.Invalidate();
                feedback.Text = "";
            };
            var choose = new RoundedButton { Text = "选择颜色", Dock = DockStyle.Fill, CaptionInset = UiStyle.Space8 };
            var reset = new RoundedButton { Text = "默认颜色", Dock = DockStyle.Fill, CaptionInset = UiStyle.Space8 };
            AppTheme.ActionButton(choose, false);
            AppTheme.ActionButton(reset, false);
            choose.Click += (sender, args) =>
            {
                using (var picker = new ColorDialog { Color = selectedColor, FullOpen = true })
                    if (picker.ShowDialog(TopLevelControl) == DialogResult.OK)
                        colorCode.Text = AppTheme.ColorCode(picker.Color);
            };
            reset.Click += (sender, args) => colorCode.Text = AppTheme.DefaultAccent;
            row.Controls.Add(swatch, 0, 0);
            row.Controls.Add(UiStyle.Entry(colorCode, "主题色代码"), 1, 0);
            row.Controls.Add(choose, 2, 0);
            row.Controls.Add(reset, 3, 0);
            return row;
        }

        private TableLayoutPanel Section(TableLayoutPanel parent, int row, string title, params int[] heights)
        {
            var section = UiStyle.Card(true);
            section.Padding = new Padding(UiStyle.Space16, UiStyle.Space12, UiStyle.Space16, UiStyle.Space12);
            section.Margin = new Padding(0, 0, 0, UiStyle.Space12);
            var columns = UiStyle.Grid(2, 1);
            columns.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 132));
            columns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            columns.Controls.Add(new Label { Text = title, Dock = DockStyle.Fill, Margin = Padding.Empty,
                Padding = new Padding(0, UiStyle.Space8, 0, 0), Font = UiStyle.Subtitle, ForeColor = AppTheme.Ink }, 0, 0);
            var grid = UiStyle.Grid(1, heights.Length + 1);
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            foreach (int height in heights) grid.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
            grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            columns.Controls.Add(grid, 1, 0);
            section.Controls.Add(columns);
            parent.Controls.Add(section, 0, row);
            return grid;
        }
    }
}








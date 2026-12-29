using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace SteamDirect
{
    internal static class Program
    {
        private static string CrashLog { get { return Path.Combine(LogStore.DirectoryPath, "SteamDirect-" + DateTime.Today.ToString("yyyy-MM-dd") + "-crash.log"); } }

        private static void SaveCrash(Exception ex)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(CrashLog));
                File.AppendAllText(CrashLog, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") +
                    Environment.NewLine + (ex == null ? "Unknown error" : ex.ToString()) +
                    Environment.NewLine + Environment.NewLine, Encoding.UTF8);
            }
            catch { }
        }

        private static void ShowFatal(Exception ex)
        {
            SaveCrash(ex);
            try
            {
                MessageBox.Show("程序启动或运行时发生异常：\n" +
                    (ex == null ? "未知错误" : ex.Message) +
                    "\n\n详细记录：" + CrashLog,
                    "SteamDirect 启动失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            catch { }
        }

        [STAThread]
        private static void Main(string[] arguments)
        {
            if (HighDpi.EnsureConfiguration(arguments)) return;
            RunApplication(arguments);
        }
        internal static void RunApplication(string[] arguments)
        {
            HighDpi.InitializeUi();
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            MainWindow main = null;
            Application.ThreadException += (sender, args) =>
            {
                if (main != null && main.DirectConnectRunning)
                {
                    SaveCrash(args.Exception);
                    return;
                }
                ShowFatal(args.Exception);
                Application.Exit();
            };
            AppDomain.CurrentDomain.UnhandledException += (sender, args) =>
                SaveCrash(args.ExceptionObject as Exception);
            try
            {
                using (var singleInstance = new Mutex(false, @"Global\SteamDirect.Desktop." + System.Security.Principal.WindowsIdentity.GetCurrent().User.Value))
                {
                    bool owned;
                    try { owned = singleInstance.WaitOne(0); }
                    catch (AbandonedMutexException) { owned = true; }
                    if (!owned)
                    {
                        WindowMessages.PostMessage(new IntPtr(0xffff), WindowMessages.ShowMain, IntPtr.Zero, IntPtr.Zero);
                        return;
                    }
                    try
                    {
                        using (var legacy = new Mutex(false, @"Local\SteamDirect.Desktop"))
                        {
                            bool legacyOwned;
                            try { legacyOwned = legacy.WaitOne(0); } catch (AbandonedMutexException) { legacyOwned = true; }
                            if (!legacyOwned) { WindowMessages.PostMessage(new IntPtr(0xffff), WindowMessages.ShowMain, IntPtr.Zero, IntPtr.Zero); return; }
                            try
                            {
                                main = new MainWindow(Array.IndexOf(arguments, "--background") >= 0);
                                Application.Run(main);
                            }
                            finally
                            {
                                // The message loop has ended. Bound shutdown even when the configured log share is offline.
                                try { if (main != null) main.CompleteLogging().Wait(TimeSpan.FromSeconds(3)); }
                                finally { legacy.ReleaseMutex(); }
                            }
                        }
                    }
                    finally { singleInstance.ReleaseMutex(); }
                }
            }
            catch (Exception ex)
            {
                if (main != null && main.DirectConnectRunning) SaveCrash(ex);
                else ShowFatal(ex);
            }
        }
    }

    internal sealed class MainWindow : DesktopForm
    {
        private readonly Button runButton = new RoundedButton();
        private readonly Button logButton = new RoundedButton();
        private readonly RoundedButton copyLogButton = new RoundedButton();
        private readonly Button flowToggle, logToggle;
        private readonly CleanupPanel cleanupPanel;
        private readonly DpiLogBox logBox = new DpiLogBox();
        private readonly OperationLog journal;
        private bool running;
        internal bool DirectConnectRunning { get { return running; } }
        private readonly StepTimeline timeline = new StepTimeline();
        private readonly Label elapsedLabel = new Label();
        private readonly StatusBadge heroStatus = new StatusBadge();
        private readonly StatusBanner statusBanner = new StatusBanner();
        private readonly Motion.Value operationAnimation;
        private readonly System.Windows.Forms.Timer elapsedTimer = new System.Windows.Forms.Timer { Interval = 1000 };
        private long displayedSecond = -1;
        private int displayedStep = -1;
        private readonly Stopwatch operationWatch = new Stopwatch();

        private readonly Icon ownedMainIcon;
        private readonly NotifyIcon trayIcon = new NotifyIcon();
        private readonly ContextMenuStrip trayMenu = new ContextMenuStrip();
        private readonly UserPreferences preferences;
        private bool exitRequested;
        private bool restoring;
        private FormWindowState lastVisibleState = FormWindowState.Normal;
        private readonly WindowDiagnostics windowDiagnostics;
        private bool savingSettings;
        private readonly PageHost pageHost = new PageHost();
        private readonly Dictionary<string, Button> navigation = new Dictionary<string, Button>();
        private PageManager pages;
        private readonly OverviewStatus overviewStatus;

        private bool startHidden;
        private Action synchronizeSidebar;
        private Color heroIconTone = AppTheme.Accent;
        private Panel heroSymbol;
        internal bool IsPreparingPresentation { get; private set; }

        internal MainWindow(bool background = false, UserPreferences preferencesOverride = null)
        {
            preferences = preferencesOverride ?? UserPreferences.Load(UserPreferences.DefaultPath);
            LogStore.Initialize(preferences.LogDirectory);
            journal = new OperationLog(PostLogError);
            windowDiagnostics = new WindowDiagnostics(this) { Enabled = preferences.WindowDiagnostics };
            Motion.Reduced = preferences.ReduceMotion; Motion.IsGaming = SteamGameDiscovery.IsGaming;
            SuspendLayout();
            AppTheme.IsDark = preferences.NightMode;
            AppTheme.TryColor(preferences.ThemeColor, out AppTheme.ThemeColor);
            Text = "SteamDirect";
            ownedMainIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); Icon = ownedMainIcon;
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = UiStyle.Body;
            BackColor = AppTheme.Page;
            ForeColor = AppTheme.Ink;
            ClientSize = new Size(1120, 740);
            MinimumSize = new Size(UiStyle.MinimumWindowWidth, UiStyle.MinimumWindowHeight);
            StartPosition = FormStartPosition.CenterScreen;
            DoubleBuffered = true;

            BuildNavigation();
            const int heroHeight = 92, metricsHeight = 84, maintenanceHeight = 100, disclosureRowHeight = 46;
            const int bannerHeight = 44;
            int baseOverviewHeight = UiStyle.HeaderHeight + heroHeight + 16 + metricsHeight + 16 + maintenanceHeight + 16 +
                (disclosureRowHeight * 2 + 1) + UiStyle.PagePadding.Vertical;
            overviewStatus = new OverviewStatus();
            var root = UiStyle.Grid(1, 7);
            root.Padding = UiStyle.PagePadding;
            root.BackColor = AppTheme.Page;
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, UiStyle.HeaderHeight)); // 0: Header
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 0));                    // 1: Optional StatusBanner
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, heroHeight + 16));      // 2: Hero Card
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, metricsHeight + 16));   // 3: 3 Bento Status Cards
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, maintenanceHeight + 16)); // 4: Maintenance Card
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, disclosureRowHeight * 2 + 1)); // 5: Grouped Disclosure Card
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));                   // 6: Flexible remainder
            var overview = new ContentViewport(root, baseOverviewHeight);
            pageHost.Controls.Add(overview);
            pages = new PageManager(pageHost, overview);

            root.Controls.Add(UiStyle.Header("概览"), 0, 0);
            root.Controls.Add(statusBanner, 0, 1);

            var action = UiStyle.Card(true);
            action.Margin = new Padding(0, 0, 0, UiStyle.Space16);
            var actionLayout = UiStyle.Grid(3, 1);
            actionLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 58));
            actionLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            actionLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 212));
            actionLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            heroSymbol = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty, TabStop = false };
            heroSymbol.Paint += (sender, args) =>
            {
                int size = UiStyle.Scale(heroSymbol, 44);
                var tile = new RectangleF(0, (heroSymbol.Height - size) / 2F, size, size);
                args.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using (var path = UiStyle.RoundRect(tile, UiStyle.Scale(heroSymbol, 10)))
                using (var brush = new SolidBrush(AppTheme.SemanticTint(heroIconTone)))
                    args.Graphics.FillPath(brush, path);
                UiStyle.DrawIcon(args.Graphics, UiIcon.Connect, RectangleF.Inflate(tile, -size * .24F, -size * .24F), AppTheme.Text(heroIconTone));
            };
            actionLayout.Controls.Add(heroSymbol, 0, 0);

            var heroText = UiStyle.Grid(1, 2);
            heroText.RowStyles.Add(new RowStyle(SizeType.Percent, 55));
            heroText.RowStyles.Add(new RowStyle(SizeType.Percent, 45));
            heroText.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            var heroTitleRow = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                Margin = Padding.Empty,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false
            };
            heroTitleRow.Controls.Add(new Label
            {
                Text = "Steam 直连",
                AutoSize = true,
                Margin = new Padding(0, UiStyle.Space4, UiStyle.Space8, 0),
                Font = UiStyle.SectionTitle,
                ForeColor = AppTheme.Ink
            });
            heroStatus.BadgeText = "就绪";
            heroStatus.Tone = AppTheme.Success;
            heroStatus.AutoSize = true;
            heroStatus.Margin = new Padding(0, UiStyle.Space4, 0, 0);
            heroTitleRow.Controls.Add(heroStatus);
            heroText.Controls.Add(heroTitleRow, 0, 0);

            elapsedLabel.Text = "等待执行 · 核验通过后重启 Steam";
            elapsedLabel.ForeColor = AppTheme.Muted;
            elapsedLabel.Font = UiStyle.Caption;
            elapsedLabel.Dock = DockStyle.Fill;
            elapsedLabel.Margin = Padding.Empty;
            elapsedLabel.AutoEllipsis = true;
            elapsedLabel.TextAlign = ContentAlignment.MiddleLeft;
            heroText.Controls.Add(elapsedLabel, 0, 1);
            actionLayout.Controls.Add(heroText, 1, 0);

            runButton.Text = "严格直连并重启 Steam";
            runButton.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            runButton.Height = UiStyle.ButtonHeight;
            runButton.MinimumSize = new Size(188, UiStyle.ButtonHeight);
            runButton.Width = 204;
            runButton.Margin = new Padding(UiStyle.Space8, 0, 0, 0);
            AppTheme.ActionButton(runButton, true);
            runButton.Font = UiStyle.Button;
            runButton.Click += async (sender, args) => await RunAsync();
            actionLayout.Controls.Add(runButton, 2, 0);

            action.Controls.Add(actionLayout);
            root.Controls.Add(action, 0, 2);

            var metricsWrap = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, UiStyle.Space16) };
            metricsWrap.Controls.Add(overviewStatus);
            root.Controls.Add(metricsWrap, 0, 3);

            cleanupPanel = new CleanupPanel(Log) { Margin = Padding.Empty };
            var maintenance = UiStyle.Card(true);
            maintenance.Margin = new Padding(0, 0, 0, UiStyle.Space16);
            maintenance.Controls.Add(cleanupPanel);
            root.Controls.Add(maintenance, 0, 4);

            // Grouped macOS Sequoia Disclosure Card (直连流程 + 操作日志)
            var groupCard = UiStyle.Card(true);
            groupCard.Padding = new Padding(UiStyle.Space4, UiStyle.Space4, UiStyle.Space4, UiStyle.Space4);
            var groupGrid = UiStyle.Grid(1, 5);
            groupGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            groupGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, disclosureRowHeight - 4)); // 0: flowToggle
            groupGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, 0));                       // 1: timeline
            groupGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, 1));                       // 2: divider
            groupGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, disclosureRowHeight - 4)); // 3: logToggle
            groupGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, 0));                       // 4: logArea

            var flowHeader = UiStyle.CreateDisclosure("直连流程", UiIcon.Steps, out flowToggle);
            var logHeader = UiStyle.CreateDisclosure("操作日志", UiIcon.LogTerminal, out logToggle);
            groupGrid.Controls.Add(flowHeader, 0, 0);
            groupGrid.Controls.Add(new InsetRule { Dock = DockStyle.Fill, InsetLeft = 38, InsetRight = UiStyle.Space12 }, 0, 2);
            groupGrid.Controls.Add(logHeader, 0, 3);

            var timelineWrap = new Panel { Dock = DockStyle.Fill, Padding = new Padding(UiStyle.Space16, UiStyle.Space8, UiStyle.Space16, UiStyle.Space12), Visible = false };
            timeline.Dock = DockStyle.Fill;
            timeline.BackColor = AppTheme.Surface;
            timeline.Visible = false;
            timelineWrap.Controls.Add(timeline);
            groupGrid.Controls.Add(timelineWrap, 0, 1);

            var logArea = UiStyle.Grid(1, 2);
            logArea.Padding = new Padding(UiStyle.Space16, 0, UiStyle.Space16, UiStyle.Space12);
            logArea.RowStyles.Add(new RowStyle(SizeType.Absolute, UiStyle.Space32 + UiStyle.Space4));
            logArea.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            logArea.Visible = false;
            groupGrid.Controls.Add(logArea, 0, 4);

            var logToolbar = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Margin = Padding.Empty };
            logButton.Text = "打开日志文件";
            logButton.Width = 124;
            logButton.Height = 28;
            logButton.Margin = new Padding(0, UiStyle.Space4, UiStyle.Space8, 0);
            logButton.Font = UiStyle.CaptionStrong;
            AppTheme.ActionButton(logButton, false);
            copyLogButton.Text = "复制日志";
            copyLogButton.Icon = UiIcon.Copy;
            copyLogButton.Width = 120;
            copyLogButton.Height = 28;
            copyLogButton.Margin = new Padding(0, UiStyle.Space4, 0, 0);
            copyLogButton.Font = UiStyle.CaptionStrong;
            AppTheme.ActionButton(copyLogButton, false);
            copyLogButton.Click += (s, e) =>
            {
                try
                {
                    if (logBox.TextLength > 0) Clipboard.SetText(logBox.Text);
                    copyLogButton.Text = "已复制";
                    var resetTimer = new System.Windows.Forms.Timer { Interval = 1600 };
                    resetTimer.Tick += (ts, te) => { resetTimer.Stop(); resetTimer.Dispose(); if (!copyLogButton.IsDisposed) copyLogButton.Text = "复制日志"; };
                    resetTimer.Start();
                }
                catch { }
            };
            logToolbar.Controls.Add(logButton);
            logToolbar.Controls.Add(copyLogButton);
            logArea.Controls.Add(logToolbar, 0, 0);

            groupCard.Controls.Add(groupGrid);
            root.Controls.Add(groupCard, 0, 5);

            Action updateOverviewHeight = () =>
            {
                float scale = UiStyle.Dpi(root) / 96F;
                int extraBanner = statusBanner.Visible ? bannerHeight : 0;
                int extraFlowLogical = (int)Math.Ceiling(groupGrid.RowStyles[1].Height / Math.Max(.5F, scale));
                int extraLogLogical = (int)Math.Ceiling(groupGrid.RowStyles[4].Height / Math.Max(.5F, scale));
                int groupTotalLogical = disclosureRowHeight * 2 + 1 + extraFlowLogical + extraLogLogical;
                root.RowStyles[1].Height = UiStyle.Scale(root, extraBanner);
                root.RowStyles[5].Height = UiStyle.Scale(root, groupTotalLogical);
                overview.SetMinimumHeight(baseOverviewHeight + extraBanner + extraFlowLogical + extraLogLogical);
            };
            statusBanner.VisibilityChangedByBanner += updateOverviewHeight;

            Action<Button, Control, Control, int, int> toggleSection = (button, wrapper, section, row, height) =>
            {
                bool expand = !section.Visible;
                root.SuspendLayout();
                groupGrid.SuspendLayout();
                try
                {
                    wrapper.Visible = expand;
                    section.Visible = expand;
                    groupGrid.RowStyles[row].Height = expand ? UiStyle.Scale(groupGrid, height) : 0;
                    var rounded = button as RoundedButton;
                    if (rounded != null) rounded.ChevronExpanded = expand;
                    button.AccessibleDescription = expand ? "已展开" : "已收起";
                    updateOverviewHeight();
                }
                finally
                {
                    groupGrid.ResumeLayout(true);
                    root.ResumeLayout(true);
                }
                if (expand) overview.RevealTop(wrapper, UiStyle.Scale(root, 125));
            };
            flowToggle.Click += (sender, args) => toggleSection(flowToggle, timelineWrap, timeline, 1, 316);
            logToggle.Click += (sender, args) => toggleSection(logToggle, logArea, logArea, 4, 212);

            logButton.Click += async (s, e) =>
            {
                if (running) return;
                string logPath = LogStore.PathForDay(LogStore.DirectoryPath, DateTime.Today);
                logButton.Enabled = false;
                try
                {
                    await journal.WhenIdle();
                    await Task.Run(() =>
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(logPath));
                        using (File.Open(logPath, FileMode.OpenOrCreate, FileAccess.Read, FileShare.ReadWrite)) { }
                    });
                    if (IsDisposed || Disposing || running) return;
                    Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "notepad.exe"), "\"" + logPath + "\"")
                    { UseShellExecute = false });
                }
                catch (Exception ex)
                {
                    if (!IsDisposed && !Disposing) NoticeDialog.Show(this, "无法打开日志：" + ex.Message + "\n日志路径：" + logPath, "日志", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
                finally { if (!IsDisposed && !Disposing) logButton.Enabled = !running; }
            };

            Shown += (sender, args) => logBox.SyncFont();
            DpiChanged += (sender, args) => logBox.SyncFont();
            logBox.Dock = DockStyle.Fill;
            logBox.Multiline = true;
            logBox.ReadOnly = true;
            logBox.ScrollBars = ScrollBars.Vertical;
            logBox.BackColor = AppTheme.Surface;
            logBox.ForeColor = AppTheme.Muted;
            logBox.Font = UiStyle.MonoCaption;
            logBox.BorderStyle = BorderStyle.None;
            logBox.AccessibleName = "操作记录";
            logArea.Controls.Add(new NativeScrollFrame(logBox) { BackColor = AppTheme.Surface }, 0, 1);
            operationAnimation = new Motion.Value(this, 0F, () =>
            {
                if (!running || !Visible || WindowState == FormWindowState.Minimized || !Motion.Allowed) return;
                long elapsed = operationWatch.ElapsedMilliseconds;
                if (timeline.Visible) timeline.AdvanceSpinner(elapsed);
            });
            timeline.VisibleChanged += (sender, args) => UpdateOperationAnimation();
            Activated += (sender, args) => UpdateOperationAnimation();
            Deactivate += (sender, args) => cleanupPanel.SetWindowActive(false);
            elapsedTimer.Tick += (sender, args) =>
            {
                long elapsed = operationWatch.ElapsedMilliseconds;
                if (displayedSecond == elapsed / 1000 && displayedStep == timeline.ActiveStep) return;
                displayedSecond = elapsed / 1000;
                displayedStep = timeline.ActiveStep;
                if (timeline.ActiveStep >= 0 && timeline.ActiveStep < timeline.StepCount)
                    elapsedLabel.Text = "第 " + (timeline.ActiveStep + 1) + " / " + timeline.StepCount + " 步  ·  " + operationWatch.Elapsed.ToString(@"mm\:ss");
            };
            trayMenu.Items.Add("打开主窗口", null, (sender, args) => ShowMainWindow());
            trayMenu.Items.Add("设置", null, (sender, args) => OpenSettings());
            trayMenu.Opening += (sender, args) =>
            {
                AppTheme.ApplyTray(trayMenu);
            };
            trayMenu.Items.Add(new ToolStripSeparator());
            trayMenu.Items.Add("退出 Steam 直连助手", null, (sender, args) => RequestExit());
            AppTheme.ApplyTray(trayMenu);
            trayIcon.Text = "Steam 直连助手";
            trayIcon.Icon = Icon;
            trayIcon.ContextMenuStrip = trayMenu;
            trayIcon.DoubleClick += (sender, args) => ShowMainWindow();
            trayIcon.Visible = preferences.TrayEnabled && !WindowEnvironment.OffscreenTests;
            FormClosing += (sender, args) =>
            {
                if (savingSettings && args.CloseReason == CloseReason.UserClosing) { args.Cancel = true; exitRequested = false; return; }
                if (args.CloseReason == CloseReason.UserClosing && !exitRequested && preferences.TrayEnabled)
                {
                    args.Cancel = true;
                    Hide();
                    return;
                }
                if (running && args.CloseReason == CloseReason.UserClosing)
                {
                    args.Cancel = true;
                    exitRequested = false;
                    Status("操作正在进行，请等待完成后退出。");
                }
            };

            startHidden = background && preferences.TrayEnabled;
            Log("就绪，请先退出游戏。");
            Shown += (sender, args) => overviewStatus.RequestRefresh();
            AppTheme.Apply(this);
            ResumeLayout(true);
        }

        private void BuildNavigation()
        {
            var shell = UiStyle.Grid(2, 1);
            shell.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, UiStyle.CollapsedSidebarWidth));
            shell.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            shell.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            var rail = UiStyle.Grid(1, 5);
            rail.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            rail.RowStyles.Add(new RowStyle(SizeType.Absolute, UiStyle.Space48 + UiStyle.Space8));
            for (int i = 0; i < 3; i++) rail.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
            rail.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            var brand = UiStyle.Grid(3, 1);
            brand.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 44));
            brand.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 36));
            brand.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            brand.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            Image rawMascot = null;
            using (var stream = System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("SteamDirect.Mascot"))
                if (stream != null)
                    using (var source = Image.FromStream(stream))
                        rawMascot = new Bitmap(source, 128, 128);
            var mascot = new PictureBox { Dock = DockStyle.Fill, TabStop = false, Margin = Padding.Empty };
            mascot.Paint += (sender, args) =>
            {
                int size = UiStyle.Scale(mascot, 28);
                var tile = new RectangleF(UiStyle.Scale(mascot, 4), (mascot.Height - size) / 2F, size, size);
                args.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                args.Graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                using (var path = UiStyle.RoundRect(tile, UiStyle.Scale(mascot, 7)))
                {
                    if (rawMascot != null)
                    {
                        var state = args.Graphics.Save();
                        args.Graphics.SetClip(path);
                        args.Graphics.DrawImage(rawMascot, tile);
                        args.Graphics.Restore(state);
                    }
                    else
                    {
                        using (var brush = new SolidBrush(AppTheme.Background(AppTheme.Accent)))
                            args.Graphics.FillPath(brush, path);
                        UiStyle.DrawIcon(args.Graphics, UiIcon.Connect, RectangleF.Inflate(tile, -size * .2F, -size * .2F), Color.White);
                    }
                    using (var rim = new Pen(Color.FromArgb(AppTheme.IsDark ? 35 : 22, AppTheme.IsDark ? Color.White : Color.Black)))
                        args.Graphics.DrawPath(rim, path);
                }
            };
            mascot.Disposed += (sender, args) => { if (rawMascot != null) rawMascot.Dispose(); };
            var brandText = new Label
            {
                Text = "SteamDirect",
                Dock = DockStyle.Fill,
                Margin = new Padding(UiStyle.Space4, 0, 0, 0),
                TextAlign = ContentAlignment.MiddleLeft,
                Font = UiStyle.Subtitle,
                ForeColor = AppTheme.Ink,
                AutoEllipsis = true
            };
            var toggle = new RoundedButton
            {
                Icon = UiIcon.Sidebar,
                IconOnly = true,
                TextOnly = true,
                Dock = DockStyle.Fill,
                Margin = new Padding(0, UiStyle.Space12, 0, UiStyle.Space12),
                AccessibleName = "折叠侧边栏"
            };
            AppTheme.ActionButton(toggle, false);
            brand.Controls.Add(toggle, 0, 0);
            brand.Controls.Add(mascot, 1, 0);
            brand.Controls.Add(brandText, 2, 0);
            rail.Controls.Add(brand, 0, 0);

            string[] pageNames = { "概览", "网络诊断", "设置" };
            UiIcon[] icons = { UiIcon.Home, UiIcon.Network, UiIcon.Settings };
            for (int i = 0; i < pageNames.Length; i++)
            {
                string page = pageNames[i];
                var button = new RoundedButton
                {
                    Text = page,
                    Dock = DockStyle.Fill,
                    Margin = new Padding(0, 2, 0, 2),
                    AccessibleName = page + "页面",
                    TabIndex = i,
                    Icon = icons[i],
                    CornerRadius = UiStyle.NavigationRadius
                };
                AppTheme.ActionButton(button, false);
                button.Font = UiStyle.BodyStrong;
                button.Click += (sender, args) => NavigateTo(page);
                navigation.Add(page, button);
                rail.Controls.Add(button, 0, i + 1);
            }

            // No version label in sidebar (single canonical version lives in Settings -> About).
            var sidebar = new SidebarPanel { Width = UiStyle.SidebarWidth, BackColor = AppTheme.Rail, Margin = Padding.Empty };
            sidebar.Padding = new Padding(10, 0, 10, 0);
            sidebar.Controls.Add(rail);
            rail.Dock = DockStyle.None;
            Action fitRail = () => rail.SetBounds(sidebar.Padding.Left, 0,
                Math.Max(1, UiStyle.Scale(sidebar, UiStyle.SidebarWidth) - sidebar.Padding.Horizontal), sidebar.Height);

            shell.Controls.Add(pageHost, 1, 0);

            var hints = new FluentTooltip();
            sidebar.Disposed += (sender, args) => hints.Dispose();
            foreach (var item in navigation) hints.SetToolTip(item.Value, item.Key);
            bool sidebarCollapsed = false, appliedCollapse = false, railLayoutPending = false;
            Motion.Value railMotion = null;
            railMotion = new Motion.Value(toggle, 0F, () =>
            {
                float progress = Math.Max(0F, Math.Min(1F, railMotion.Current));
                int expanded = UiStyle.Scale(shell, UiStyle.SidebarWidth);
                int compact = UiStyle.Scale(shell, UiStyle.CollapsedSidebarWidth);
                int width = expanded + (int)Math.Round((compact - expanded) * progress);
                if (sidebar.Width != width)
                {
                    SuspendLayout();
                    try
                    {
                        sidebar.Width = width;
                        foreach (RoundedButton link in navigation.Values)
                            if (link.SelectedNavigation || link.Focused) link.Invalidate();
                    }
                    finally { ResumeLayout(false); }
                }
                toggle.SidebarProgress = progress;
                toggle.Invalidate();

                int offset = width - compact;
                if (progress != (appliedCollapse ? 1F : 0F)) { pageHost.PreviewRail(offset); return; }
                if (pageHost.RailOffset == offset) { pageHost.EndPreview(); return; }
                using (new RedrawBatch(pageHost))
                {
                    pageHost.RailOffset = offset;
                    pageHost.FitPage(pageHost.ActivePage);
                    pageHost.EndPreview();
                }
            });
            Action updateRail = () =>
            {
                bool constrained = shell.Width > 0 && shell.Width < UiStyle.Scale(shell, UiStyle.ExpandedSidebarBreakpoint);
                if (constrained) sidebarCollapsed = true;
                toggle.Enabled = !constrained;
                if (appliedCollapse == sidebarCollapsed) return;
                appliedCollapse = sidebarCollapsed;
                toggle.AccessibleName = appliedCollapse ? "展开侧边栏" : "折叠侧边栏";
                hints.SetToolTip(toggle, toggle.AccessibleName);
                mascot.Visible = brandText.Visible = !appliedCollapse;
                foreach (RoundedButton link in navigation.Values) link.IconOnly = appliedCollapse;
            };
            synchronizeSidebar = () =>
            {
                updateRail();
                railMotion.Set(appliedCollapse ? 1F : 0F);
                int reserve = UiStyle.Scale(shell, UiStyle.CollapsedSidebarWidth);
                if (shell.ColumnStyles[0].Width != reserve) shell.ColumnStyles[0].Width = reserve;
                sidebar.Width = UiStyle.Scale(shell, appliedCollapse ? UiStyle.CollapsedSidebarWidth : UiStyle.SidebarWidth);
                pageHost.RailOffset = sidebar.Width - reserve;
                pageHost.FitPage(pageHost.ActivePage);
                sidebar.Height = shell.Height;
                fitRail();
            };
            hints.SetToolTip(toggle, toggle.AccessibleName);
            toggle.MouseDown += (sender, args) =>
            {
                if (args.Button == MouseButtons.Left && Motion.Allowed) pageHost.BeginPreview(true);
            };
            toggle.MouseUp += (sender, args) => pageHost.ClearPrepared();
            toggle.MouseCaptureChanged += (sender, args) =>
            {
                if (!toggle.Capture) pageHost.ClearPrepared();
            };
            toggle.Click += (sender, args) =>
            {
                sidebarCollapsed = !sidebarCollapsed;
                updateRail();
                if (Motion.Allowed) pageHost.BeginPreview();
                railMotion.GlideTo(appliedCollapse ? 1F : 0F, UiStyle.PageMotion);
                if (railMotion.Current == (appliedCollapse ? 1F : 0F)) pageHost.EndPreview();
            };
            shell.SizeChanged += (sender, args) =>
            {
                if (!IsHandleCreated || railLayoutPending) return;
                railLayoutPending = true;
                BeginInvoke((Action)(() =>
                {
                    railLayoutPending = false;
                    if (!IsDisposed) synchronizeSidebar();
                }));
            };
            Shown += (sender, args) => synchronizeSidebar();
            Controls.Add(shell);
            Controls.Add(sidebar);
            sidebar.BringToFront();
            fitRail();
            SelectNavigation("概览");
        }

        private void SelectNavigation(string page)
        {
            foreach (var entry in navigation)
            {
                AppTheme.SetBackground(entry.Value, entry.Key == page ? AppTheme.Pill : AppTheme.Page);
                AppTheme.SetForeground(entry.Value, entry.Key == page ? AppTheme.Accent : AppTheme.Muted);
                var nav = entry.Value as RoundedButton;
                if (nav != null) nav.SelectedNavigation = entry.Key == page;
            }
        }

        private void NavigateTo(string page)
        {
            if (savingSettings) return;
            if (page != "概览" && running)
            {
                Status("请等待直连流程完成后再切换页面。");
                return;
            }
            pages.DiagnosticsEnabled = preferences.WindowDiagnostics;
            if (pages.Navigate(page, () => CreatePage(page)))
            {
                SelectNavigation(page);
                bool onOverview = page == "概览";
                cleanupPanel.SetWindowActive(onOverview && ActiveForm == this && Visible && WindowState != FormWindowState.Minimized);
                if (onOverview)
                {
                    overviewStatus.RequestRefresh();
                }
            }
        }

        private Form CreatePage(string page)
        {
            if (page == "网络诊断") return new NetworkWindow(Log);
            var settings = new SettingsWindow(preferences.TrayEnabled, StartupSettings.IsEnabled(),
                preferences.RetentionDays, preferences.NightMode, preferences.ThemeColor, preferences.LogDirectory, preferences.ReduceMotion, preferences.WindowDiagnostics);
            settings.Synchronize = () => settings.Reload(preferences, StartupSettings.IsEnabled());
            settings.SaveRequested += () => SaveSettings(settings);
            settings.CancelRequested += () => NavigateTo("概览");
            return settings;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                journal.Complete();
                if (pages != null) pages.Dispose();
                windowDiagnostics.Dispose();
                operationAnimation.Dispose();
                elapsedTimer.Dispose();
                trayIcon.Dispose();
                trayMenu.Dispose();
                if (ownedMainIcon != null) ownedMainIcon.Dispose();
            }
            base.Dispose(disposing);
        }

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == WindowMessages.ShowMain) ShowMainWindow();
            base.WndProc(ref message);
        }

        protected override void OnLoad(EventArgs args)
        {
            // WinForms raises Load after creating child handles and before showing the form.
            CheckWorkArea();
            base.OnLoad(args);
        }

        protected override void SetVisibleCore(bool value)
        {
            if (value && startHidden)
            {
                startHidden = false;
                // Keep a message target for tray and single-instance activation.
                if (!IsHandleCreated) CreateHandle();
                PerformLayout();
                overviewStatus.RequestRefresh(allowHidden: true);
                return;
            }
            bool opening = value && !Visible && TopLevel;
            if (!opening) { base.SetVisibleCore(value); return; }

            if (windowDiagnostics != null) windowDiagnostics.Begin();
            IntPtr window = Handle;
            bool cloaked = WindowEnvironment.TryCloak(window, true);
            IsPreparingPresentation = true;
            try
            {
                base.SetVisibleCore(value);
                if (Visible)
                {
                    RedrawBatch.FlushPendingPaint(this);
                    if (cloaked) WindowEnvironment.GdiFlush();
                    if (windowDiagnostics != null) windowDiagnostics.PaintsFlushed();
                }
            }
            finally
            {
                IsPreparingPresentation = false;
                if (cloaked && IsHandleCreated && Handle == window)
                    WindowEnvironment.TryCloak(window, false);
                if (Visible && windowDiagnostics != null) windowDiagnostics.Displayed();
            }
        }

        internal void ShowMainWindow()
        {
            if (IsDisposed || restoring) return;
            restoring = true;
            try {
                windowDiagnostics.Begin();
                bool opening = !Visible;
                if (WindowState == FormWindowState.Minimized) WindowState = lastVisibleState;
                CheckWorkArea();
                if (opening) Show();
                windowDiagnostics.Displayed();
                if (!WindowEnvironment.OffscreenTests) Activate();
            } finally { restoring = false; }
            overviewStatus.RequestRefresh();
        }

        internal void RequestExit()
        {
            exitRequested = true;
            Close();
        }

        protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); UpdateOperationAnimation(); }
        protected override void OnWindowPresentationSizeChanged()
        {
            if (pageHost == null || !pageHost.IsHandleCreated) return;
            var shell = pageHost.Parent;
            if (shell != null && shell.Bounds != ClientRectangle) PerformLayout();
            if (synchronizeSidebar != null) synchronizeSidebar();
            if (shell != null && pageHost.Right != shell.DisplayRectangle.Right - pageHost.Margin.Right)
                shell.PerformLayout();
            pageHost.FitPage(pageHost.ActivePage);
        }

        protected override void OnResize(EventArgs e) { base.OnResize(e); if (Visible && WindowState != FormWindowState.Minimized) lastVisibleState = WindowState; UpdateOperationAnimation(); }
        private void UpdateOperationAnimation()
        {
            if (operationAnimation == null || Disposing || IsDisposed) return;
            bool active = running && operationWatch.IsRunning && Visible && WindowState != FormWindowState.Minimized;
            if (cleanupPanel != null) cleanupPanel.SetWindowActive(ActiveForm == this && Visible && WindowState != FormWindowState.Minimized);
            elapsedTimer.Enabled = active;
            operationAnimation.SetPulse(active && timeline.Visible);
        }

        private void OpenSettings()
        {
            ShowMainWindow();
            NavigateTo("设置");
        }

        private void SaveSettings(SettingsWindow dialog)
        {
                if (savingSettings) return;
                savingSettings = true;
                try
                {
                    if (!dialog.ValidateThemeColor()) return;
                    Directory.CreateDirectory(dialog.LogDirectory);
                    if (dialog.AutoStart != StartupSettings.IsEnabled()) StartupSettings.SetEnabled(dialog.AutoStart);
                    UserPreferences.Save(UserPreferences.DefaultPath, dialog.TrayEnabled, dialog.RetentionDays, dialog.NightMode, dialog.ThemeColor, dialog.LogDirectory, dialog.ReduceMotion, dialog.DiagnosticsEnabled);
                    preferences.LogDirectory = dialog.LogDirectory; LogStore.DirectoryPath = preferences.LogDirectory;
                    preferences.WindowDiagnostics = dialog.DiagnosticsEnabled; windowDiagnostics.Enabled = preferences.WindowDiagnostics;
                    preferences.ReduceMotion = dialog.ReduceMotion; Motion.Reduced = preferences.ReduceMotion;
                    preferences.NightMode = dialog.NightMode;
                    preferences.ThemeColor = dialog.ThemeColor;
                    AppTheme.SetTheme(preferences.NightMode, preferences.ThemeColor);
                    preferences.RetentionDays = dialog.RetentionDays;
                    preferences.TrayEnabled = dialog.TrayEnabled;
                    trayIcon.Visible = preferences.TrayEnabled && !WindowEnvironment.OffscreenTests;
                    Log("设置已保存：托盘" + (preferences.TrayEnabled ? "开启" : "关闭") + "，开机自启" + (dialog.AutoStart ? "开启" : "关闭") + "。");
                    dialog.ShowSaved();
                }
                catch (Exception ex) { NoticeDialog.Show(this, "设置未能全部保存：" + ex.Message, "设置", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
                finally { savingSettings = false; }
        }

        private void Log(string message)
        {
            if (IsDisposed || Disposing) return;
            if (InvokeRequired)
            {
                try { BeginInvoke(new Action<string>(Log), message); } catch (InvalidOperationException) { }
                return;
            }
            DateTime now = DateTime.Now;
            string line = "[" + now.ToString("yyyy-MM-dd HH:mm:ss") + "] " + message;
            logBox.AppendText(line + Environment.NewLine);
            journal.Enqueue(LogStore.DirectoryPath, preferences.RetentionDays, now, line);
        }

        private void PostLogError(string message)
        {
            if (Disposing || IsDisposed || !logBox.IsHandleCreated) return;
            try { logBox.BeginInvoke((Action)(() => { if (!logBox.IsDisposed) logBox.AppendText(message + Environment.NewLine); })); }
            catch (InvalidOperationException) { }
        }

        internal Task CompleteLogging() { return journal.Complete(); }

        private void Status(string message)
        {
            if (IsDisposed) return;
            if (InvokeRequired) { BeginInvoke(new Action<string>(Status), message); return; }
            bool stopped = message.StartsWith("已停止");
            bool done = message.StartsWith("完成");
            bool waiting = message.StartsWith("就绪");
            Color tone = stopped ? AppTheme.Error : done ? AppTheme.Success : waiting ? AppTheme.Success : AppTheme.Accent;
            heroIconTone = stopped ? AppTheme.Error : done ? AppTheme.Success : AppTheme.Accent;
            if (heroSymbol != null) heroSymbol.Invalidate();
            heroStatus.BadgeText = stopped ? "已停止" : done ? "已完成" : waiting ? "就绪" : "运行中";
            heroStatus.Tone = tone;
            if (stopped || done)
            {
                statusBanner.ShowMessage(message, tone, done);
            }
            else if (waiting)
            {
                statusBanner.Dismiss();
            }
        }

        internal void AdvanceStep(int index, string message)
        {
            if (InvokeRequired) { BeginInvoke(new Action<int, string>(AdvanceStep), index, message); return; }
            timeline.ActiveStep = index;
            timeline.Failed = false;
            timeline.AccessibleDescription = "第 " + (index + 1) + " 步，" + message;
            if (timeline.Visible) timeline.Invalidate();
            elapsedLabel.Font = UiStyle.MonoCaption;
            elapsedLabel.Text = "第 " + (index + 1) + " / " + timeline.StepCount + " 步 · " + message;
            Status(message);
        }

        internal void FinishProgress(bool success)
        {
            operationAnimation.SetPulse(false);
            elapsedTimer.Stop();
            operationWatch.Stop();
            timeline.Failed = !success;
            if (success) timeline.ActiveStep = timeline.StepCount;
            timeline.AccessibleDescription = success ? "直连流程已完成" : "直连流程已停止";
            timeline.Invalidate();
            elapsedLabel.Font = UiStyle.MonoCaption;
            elapsedLabel.Text = (success ? "已完成" : "已停止") + "  ·  耗时 " + operationWatch.Elapsed.ToString(@"mm\:ss");
        }

        private sealed class DirectConnectPreparation
        {
            internal string SteamPath;
            internal ProxyAppShutdown.DetectionResult Detection;
        }

        private async Task RunAsync()
        {
            if (running) return;
            running = true;
            try
            {
                timeline.ActiveStep = 0;
                timeline.Failed = false;
                displayedSecond = -1;
                operationWatch.Restart();
                UpdateOperationAnimation();
                runButton.Enabled = false;
                logButton.Enabled = false;
                cleanupPanel.AllowCleanup(false);
                runButton.Text = "正在执行，请稍候…";
                Log("开始直连流程。");
                var preparation = await Task.Run(() => PrepareDirectConnect());
                HashSet<string> approvedApps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (preparation.Detection.HasRunningApps)
                {
                    string message = ProxyAppShutdown.BuildConfirmationMessage(preparation.Detection);
                    string appList = ProxyAppShutdown.FormatAppList(preparation.Detection);
                    DialogResult choice = NoticeDialog.Show(this, message, "确认关闭需代理软件",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Warning, "同意并关闭", "取消");
                    if (choice != DialogResult.Yes)
                    {
                        Log("用户未同意关闭以下需代理软件，已取消直连：" + appList);
                        FinishProgress(false);
                        Status("已停止 · 已取消关闭代理软件");
                        return;
                    }
                    Log("用户已同意关闭以下需代理软件及其后台进程：" + appList);
                    approvedApps = new HashSet<string>(preparation.Detection.ApprovedNames, StringComparer.OrdinalIgnoreCase);
                }
                await Task.Run(() => ExecuteDirectConnect(preparation.SteamPath, approvedApps));
                FinishProgress(true);
                Status("完成 · Steam 已重新启动");
                Log("成功：已核验范围内代理检查通过，Steam 进程已启动。");
            }
            catch (Exception ex)
            {
                FinishProgress(false);
                Status("已停止 · " + ex.Message.Split('\n')[0]);
                Log("停止：" + ex.Message);
            }
            finally
            {
                running = false;
                runButton.Enabled = true;
                logButton.Enabled = true;
                cleanupPanel.AllowCleanup(true);
                runButton.Text = "严格直连并重启 Steam";
                overviewStatus.RequestRefresh();
            }
        }

        private DirectConnectPreparation PrepareDirectConnect()
        {
            AdvanceStep(0, "检查 Steam 和游戏状态...");
            if (IsProcessRunning("GameOverlayUI") || SteamGameDiscovery.IsSteamGameActive())
                throw new InvalidOperationException("检测到 Steam 游戏或覆盖层，或无法确认游戏已退出。请退出游戏后重试。");
            string steamPath = FindSteamExecutable();
            if (string.IsNullOrEmpty(steamPath))
                throw new InvalidOperationException("未找到 Steam 安装路径。请先正常打开一次 Steam，确认注册表安装路径。软件不会启动未知文件。");
            Log("找到 Steam：" + steamPath);

            using (SteamTrust.OpenVerified(steamPath)) { }
            ProxySettings.CheckPrerequisites();
            ProxySettings.CheckMachineWinInetPolicy();
            var detection = ProxyAppShutdown.DetectRunning();
            return new DirectConnectPreparation { SteamPath = steamPath, Detection = detection };
        }

        private void ExecuteDirectConnect(string steamPath, HashSet<string> approvedApps)
        {
            var session = new ProxySession(ProxySession.BackupPath, new WindowsProxyAccess());
            var ports = session.LocalProxyPorts;
            Action verifyDirect = () => ProxySettings.CheckDirect(ports);
            Log("已保存恢复点，开始本机严格直连检查。");
            try
            {
                AdvanceStep(1, "正在关闭应用和 FlClash…");
                if (approvedApps != null && approvedApps.Count > 0)
                    ProxyAppShutdown.CloseApproved(approvedApps, Log);
                else
                    ProxyAppShutdown.CheckStopped();
                ExitFlClash();
                Log("FlClash 主程序已退出或原本未运行。");

                AdvanceStep(2, "正在清除并检查代理...");
                ProxySettings.CheckProxyProcesses();
                ProxySettings.SetWinInetDirect();
                Log("系统代理已关闭（含代理服务器、旁路与自动配置脚本）。");
                ProxySettings.CleanLocalEnvironmentProxy(Log);
                verifyDirect();
                Log("代理、端口、VPN、出口路由与 DNS 检查通过。");
                Log(ProxySettings.VerificationScopeSummary);

                AdvanceStep(3, "正在关闭 Steam...");
                ShutdownSteam(steamPath);

                AdvanceStep(4, "启动前再次检查代理...");
                ProxySession.VerifyStable(verifyDirect, () => Thread.Sleep(450));
                Log("连续复检通过，准备启动 Steam。");

                var start = new ProcessStartInfo(steamPath);
                start.WorkingDirectory = Path.GetDirectoryName(steamPath);
                start.UseShellExecute = false;
                foreach (string name in ProxySettings.ProxyVariableNames)
                    start.EnvironmentVariables.Remove(name);
                using (SteamTrust.OpenVerified(steamPath))
                    ProxySession.VerifyAndLaunch(() =>
                    {
                        ProxyAppShutdown.CheckStopped();
                        verifyDirect();
                        if (SteamGameDiscovery.IsSteamGameActive())
                            throw new InvalidOperationException("游戏已启动或无法确认游戏状态，已取消重启。");
                    }, () =>
                    {
                        AdvanceStep(4, "正在启动 Steam…");
                        using (Process launched = Process.Start(start))
                        {
                            if (launched == null) throw new InvalidOperationException("Steam 启动请求失败。");
                            Log("Steam 进程启动请求已提交，PID=" + launched.Id);
                            if (launched.WaitForExit(2000) && !IsSteamClientRunning(steamPath))
                                throw new InvalidOperationException("Steam 启动后立即退出，退出码：" + launched.ExitCode + "。");
                            Log("已确认 Steam 客户端进程正在运行。");
                        }
                    });
                session.Complete();
            }
            catch (Exception failure)
            {
                try { session.Rollback(); Log("已恢复到本次操作前的代理设置；如 FlClash 已退出，请重新打开。"); }
                catch (Exception recovery)
                {
                    throw new InvalidOperationException("流程停止：" + failure.Message + "\n自动回滚未完成：" + recovery.Message + "\n备份已保留，请查看日志并重新打开代理软件。", new AggregateException(failure, recovery));
                }
                throw;
            }
            // Steam is live. Never restore proxy settings underneath the running client.
            AdvanceStep(5, "正在复核 Steam 启动后的直连状态…");
            try
            {
                ProxyAppShutdown.CheckStopped();
                verifyDirect();
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("Steam 已启动，直连复检未通过：" + ex.Message, ex);
            }
            Log("Steam 启动后直连复检通过。" + ProxySettings.VerificationScopeSummary);
        }

        private void ExitFlClash()
        {
            FlClashShutdown.Run(Log);
        }

        private static bool IsProcessRunning(string name)
        {
            Process[] processes = Process.GetProcessesByName(name);
            try { return processes.Length != 0; }
            finally { foreach (Process process in processes) process.Dispose(); }
        }

        private static void WaitForProcessesToExit(string name, int timeoutMs)
        {
            var stopwatch = Stopwatch.StartNew();
            while (stopwatch.ElapsedMilliseconds < timeoutMs)
            {
                if (!IsProcessRunning(name)) return;
                Thread.Sleep(250);
            }
        }

        private void ShutdownSteam(string steamPath)
        {
            if (IsProcessRunning("GameOverlayUI") || SteamGameDiscovery.IsSteamGameActive())
                throw new InvalidOperationException("检测到游戏正在运行；不会关闭 Steam。请先退出游戏。");
            if (!IsProcessRunning("steam"))
            {
                Log("Steam 原本未运行，不需要关闭。");
                return;
            }
            Log("通过 Steam 的 -shutdown 参数请求正常退出。");
            try
            {
                using (SteamTrust.OpenVerified(steamPath))
            using (Process p = Process.Start(new ProcessStartInfo(steamPath, "-shutdown")
                {
                    WorkingDirectory = Path.GetDirectoryName(steamPath),
                    UseShellExecute = false,
                    CreateNoWindow = true
                })) { }
            }
            catch (Exception ex) { throw new InvalidOperationException("无法发送 Steam 退出请求：" + ex.Message, ex); }
            WaitForProcessesToExit("steam", 16000);
            if (IsProcessRunning("steam"))
                throw new InvalidOperationException("Steam 未能正常退出。请在任务栏托盘中右键 Steam → 退出，然后重新点击按钮（不会强杀 Steam 或游戏）。");
            Thread.Sleep(1200);
            Log("Steam 已退出。");
        }

        private static bool IsSteamClientRunning(string steamPath)
        {
            Process[] processes = Process.GetProcessesByName("steam");
            try
            {
                foreach (Process process in processes)
                {
                    try
                    {
                        if (string.Equals(process.MainModule.FileName, steamPath, StringComparison.OrdinalIgnoreCase))
                            return true;
                    }
                    catch (System.ComponentModel.Win32Exception) { }
                    catch (InvalidOperationException) { }
                }
                return false;
            }
            finally { foreach (Process process in processes) process.Dispose(); }
        }

        private static string FindSteamExecutable()
        {
            var running = Process.GetProcessesByName("steam");
            try
            {
                foreach (Process process in running)
                {
                    try
                    {
                        var module = process.MainModule;
                        string live = module == null ? null : module.FileName;
                        if (File.Exists(live) && string.Equals(Path.GetFileName(live), "steam.exe", StringComparison.OrdinalIgnoreCase))
                            return Path.GetFullPath(live);
                    }
                    catch (System.ComponentModel.Win32Exception) { }
                    catch (InvalidOperationException) { }
                }
            }
            finally { foreach (Process process in running) process.Dispose(); }
            var candidates = new List<string>();
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam"))
                {
                    if (key != null)
                    {
                        string steamExe = key.GetValue("SteamExe") as string;
                        string steamPath = key.GetValue("SteamPath") as string;
                        if (!string.IsNullOrEmpty(steamExe)) candidates.Add(steamExe);
                        if (!string.IsNullOrEmpty(steamPath)) candidates.Add(Path.Combine(steamPath.Replace('/', '\\'), "steam.exe"));
                    }
                }
            }
            catch { }
            string[] roots = {
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                @"C:\Steam", @"D:\Steam", @"E:\Steam"
            };
            foreach (string root in roots) if (!string.IsNullOrEmpty(root)) candidates.Add(Path.Combine(root, "Steam", "steam.exe"));
            candidates.Add(@"C:\Steam\steam.exe"); candidates.Add(@"D:\Steam\steam.exe"); candidates.Add(@"E:\Steam\steam.exe");
            foreach (string candidate in candidates)
            {
                try
                {
                    string expanded = Environment.ExpandEnvironmentVariables(candidate.Trim('"'));
                    if (File.Exists(expanded) && string.Equals(Path.GetFileName(expanded), "steam.exe", StringComparison.OrdinalIgnoreCase))
                        return Path.GetFullPath(expanded);
                }
                catch { }
            }
            return null;
        }
    }

    internal sealed class SidebarPanel : Panel
    {
        internal SidebarPanel() { DoubleBuffered = true; ResizeRedraw = true; }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (var pen = new Pen(AppTheme.Divider))
                e.Graphics.DrawLine(pen, Width - 1, 0, Width - 1, Height);
        }
    }

    internal class RoundedPanel : Panel
    {
        internal float CornerRadius = UiStyle.CardRadius;
        internal bool EnableHoverLift;
        private bool hovered;
        internal RoundedPanel()
        {
            DoubleBuffered = true;
            ResizeRedraw = true;
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            if (EnableHoverLift && !hovered) { hovered = true; Invalidate(); }
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            if (EnableHoverLift && hovered && !ClientRectangle.Contains(PointToClient(Cursor.Position)))
            {
                hovered = false;
                Invalidate();
            }
            base.OnMouseLeave(e);
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            e.Graphics.Clear(UiStyle.ParentSurface(this));
            if (Width < 2 || Height < 2) return;

            float radius = CornerRadius * UiStyle.Dpi(this) / 96F;
            var rect = new RectangleF(.5F, .5F, Width - 1, Height - 1);
            Color fillColor = hovered && EnableHoverLift ? AppTheme.SurfaceHover : BackColor;
            using (var outline = UiStyle.RoundRect(rect, radius))
            {
                e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using (var fill = new SolidBrush(fillColor)) e.Graphics.FillPath(fill, outline);
                if (!AppTheme.IsDark && AppTheme.CardShadowLine.A > 0)
                {
                    using (var shadow = new Pen(AppTheme.CardShadowLine))
                        e.Graphics.DrawLine(shadow, rect.Left + radius, rect.Bottom, rect.Right - radius, rect.Bottom);
                }
                if (AppTheme.IsDark && AppTheme.TopHighlight.A > 0)
                {
                    using (var highlight = new Pen(AppTheme.TopHighlight))
                        e.Graphics.DrawLine(highlight, rect.Left + radius, rect.Top + 1F, rect.Right - radius, rect.Top + 1F);
                }
                using (var border = new Pen(AppTheme.Divider)) e.Graphics.DrawPath(border, outline);
            }
        }
    }

    internal sealed class StepTimeline : Control
    {
        internal int ActiveStep = -1;
        internal bool Failed;
        private int Angle;
        internal void AdvanceSpinner(long elapsed)
        {
            if (ActiveStep < 0 || ActiveStep >= StepCount || Failed) return;
            Angle = (int)(elapsed % UiStyle.SpinnerPeriodMs * 360 / UiStyle.SpinnerPeriodMs);
            float scale = UiStyle.Dpi(this) / 96F;
            float gap = Math.Min(76, (Height / scale - 16) / StepCount);
            float y = 18 + ActiveStep * gap;
            Invalidate(Rectangle.Ceiling(new RectangleF(8 * scale, (y - 10) * scale, 20 * scale, 20 * scale)));
        }
        private readonly string[] titles = { "准备检查", "关闭应用与代理", "核验本机代理", "退出 Steam", "复检并启动", "完成检查" };
        private readonly string[] descriptions = { "路径与游戏状态", "关闭应用和代理", "系统代理与内核", "等待正常退出", "再次核验后启动", "临时文件单独清理" };
        internal int StepCount { get { return titles.Length; } }
        internal StepTimeline() { DoubleBuffered = true; BackColor = AppTheme.Surface; TabStop = false; AccessibleName = "直连执行步骤"; }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            float scale = UiStyle.Dpi(this) / 96F;
            g.ScaleTransform(scale, scale);
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            float gap = Math.Min(76, (Height / scale - 16) / titles.Length);
            var small = UiStyle.DiagramCaption;
            var normal = UiStyle.DiagramTitle;
            using (var muted = new SolidBrush(AppTheme.Text(AppTheme.Muted)))
            {
                for (int i = 0; i < titles.Length; i++)
                {
                    float y = 20 + i * gap;
                    bool done = ActiveStep > i;
                    bool active = ActiveStep == i;
                    Color accent = active && Failed ? AppTheme.Text(AppTheme.Error) : done ? AppTheme.Text(AppTheme.Success) : AppTheme.Background(AppTheme.Accent);
                    if (i < titles.Length - 1)
                    {
                        using (var line = new Pen(done ? AppTheme.Text(AppTheme.Success) : AppTheme.Edge, 2))
                            g.DrawLine(line, 18, y + 15, 18, y + gap - 15);
                    }
                    using (var fill = new SolidBrush(done || active ? accent : AppTheme.Background(AppTheme.Pill)))
                        g.FillEllipse(fill, 6, y - 12, 24, 24);
                    using (var white = new Pen(active && !Failed ? AppTheme.AccentForeground : Color.White, 2))
                    {
                        if (done) g.DrawLines(white, new PointF[] { new PointF(12.5F, y), new PointF(16, y + 3.5F), new PointF(23.5F, y - 4.5F) });
                        else if (active && !Failed) g.DrawArc(white, 11.5F, y - 6.5F, 13, 13, Angle, 245);
                        else if (active)
                        {
                            g.DrawLine(white, 14, y - 4, 22, y + 4);
                            g.DrawLine(white, 22, y - 4, 14, y + 4);
                        }
                        else g.DrawString((i + 1).ToString(), small, muted, 14, y - 8);
                    }
                    using (var titleBrush = new SolidBrush(active || done ? (active && !Failed ? AppTheme.Text(AppTheme.Accent) : accent) : AppTheme.Text(AppTheme.Ink)))
                        g.DrawString(titles[i], normal, titleBrush, 42, y - 14);
                    g.DrawString(active ? (Failed ? "已停止 · 查看原因" : "正在处理…") : done ? (i == titles.Length - 1 ? "已结束，结果见日志" : "已完成") : descriptions[i], small, muted, 42, y + 6);
                }
            }
        }
    }
}





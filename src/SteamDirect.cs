using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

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
        private readonly DpiLogBox logBox = new DpiLogBox();
        private readonly OperationLog journal;
        private bool running;
        internal bool DirectConnectRunning { get { return running; } }
        private readonly StepTimeline timeline = new StepTimeline();
        private readonly Label elapsedLabel = new Label();
        private readonly StatusBadge heroStatus = new StatusBadge();
        private readonly StatusBanner statusBanner = new StatusBanner();
        private readonly Motion.Value operationAnimation;
        private Motion.Value flowMotion, logMotion;
        private Task settingsWriteChain = Task.FromResult(0);
        private readonly System.Windows.Forms.Timer elapsedTimer = new System.Windows.Forms.Timer { Interval = 1000 };
        private long displayedSecond = -1;
        private int displayedStep = -1;
        private string currentStepMessage = "";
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
        private int settingsRevision;
        private bool cachedAutoStart;
        private readonly System.Windows.Forms.Timer settingsSaveTimer = new System.Windows.Forms.Timer { Interval = 150 };
        private UserPreferences pendingSaveSnapshot;
        private bool pendingSaveAutoStart;
        private bool hasPendingSave;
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
            cachedAutoStart = !WindowEnvironment.OffscreenTests && StartupSettings.IsEnabled();
            settingsSaveTimer.Tick += (sender, args) =>
            {
                settingsSaveTimer.Stop();
                FlushPendingSettingsSave();
            };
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
            const int heroHeight = 88, metricsHeight = 82, disclosureRowHeight = 44, cardGap = 14;
            const int bannerHeight = 44, timelineHeight = 164, logAreaHeight = 212;
            const int groupChromeHeight = disclosureRowHeight * 2 + 1;
            bool flowExpanded = true, logExpanded = false;
            int baseOverviewHeight = UiStyle.HeaderHeight + heroHeight + cardGap + metricsHeight + cardGap +
                groupChromeHeight + UiStyle.PagePadding.Vertical;
            overviewStatus = new OverviewStatus();
            var root = UiStyle.Grid(1, 6);
            root.Padding = UiStyle.PagePadding;
            root.BackColor = AppTheme.Page;
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, UiStyle.HeaderHeight));             // 0: Header
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 0));                                // 1: Optional StatusBanner
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, heroHeight + cardGap));             // 2: Hero Card
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, metricsHeight + cardGap));          // 3: 3 Bento Status Cards
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, groupChromeHeight + timelineHeight)); // 4: Grouped Disclosure Card
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));                               // 5: Flexible remainder
            var overview = new ContentViewport(root, baseOverviewHeight + timelineHeight);
            pageHost.Controls.Add(overview);
            pages = new PageManager(pageHost, overview);

            root.Controls.Add(UiStyle.Header("概览"), 0, 0);
            root.Controls.Add(statusBanner, 0, 1);

            var action = UiStyle.Card(true);
            action.Padding = new Padding(UiStyle.Space20, 14, UiStyle.Space20, 14);
            action.Margin = new Padding(0, 0, 0, cardGap);
            var actionLayout = UiStyle.Grid(3, 1);
            actionLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 56));
            actionLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            actionLayout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            actionLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            heroSymbol = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty, TabStop = false };
            heroSymbol.Paint += (sender, args) =>
            {
                int size = UiStyle.Scale(heroSymbol, 44);
                var tile = new RectangleF(0, (heroSymbol.Height - size) / 2F, size, size);
                args.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using (var path = UiStyle.RoundRect(tile, UiStyle.Scale(heroSymbol, 11)))
                {
                    using (var brush = new SolidBrush(AppTheme.SemanticTint(heroIconTone)))
                        args.Graphics.FillPath(brush, path);
                    using (var rim = new Pen(Color.FromArgb(AppTheme.IsDark ? 26 : 18, AppTheme.IsDark ? Color.White : Color.Black), 1F))
                        args.Graphics.DrawPath(rim, path);
                }
                UiStyle.DrawIcon(args.Graphics, UiIcon.Connect, RectangleF.Inflate(tile, -size * .24F, -size * .24F), AppTheme.Text(heroIconTone));
            };
            actionLayout.Controls.Add(heroSymbol, 0, 0);

            var heroText = UiStyle.Grid(1, 2);
            heroText.RowStyles.Add(new RowStyle(SizeType.Percent, 54));
            heroText.RowStyles.Add(new RowStyle(SizeType.Percent, 46));
            heroText.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            var heroTitleRow = UiStyle.Grid(3, 1);
            heroTitleRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            heroTitleRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            heroTitleRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            heroTitleRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            heroTitleRow.Controls.Add(new Label
            {
                Text = "Steam 直连",
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(0, 0, UiStyle.Space8, 0),
                Font = UiStyle.SectionTitle,
                ForeColor = AppTheme.Ink
            }, 0, 0);
            heroStatus.BadgeText = "就绪";
            heroStatus.Tone = AppTheme.Success;
            heroStatus.AutoSize = true;
            heroStatus.Anchor = AnchorStyles.Left;
            heroStatus.Margin = Padding.Empty;
            heroTitleRow.Controls.Add(heroStatus, 1, 0);
            heroText.Controls.Add(heroTitleRow, 0, 0);

            elapsedLabel.Text = "等待执行 · 核验通过后重启 Steam";
            elapsedLabel.ForeColor = AppTheme.Muted;
            elapsedLabel.Font = UiStyle.Caption;
            elapsedLabel.Dock = DockStyle.Fill;
            elapsedLabel.Margin = new Padding(0, 1, 0, 0);
            elapsedLabel.AutoEllipsis = true;
            elapsedLabel.TextAlign = ContentAlignment.MiddleLeft;
            heroText.Controls.Add(elapsedLabel, 0, 1);
            actionLayout.Controls.Add(heroText, 1, 0);

            runButton.Text = "严格直连并重启 Steam";
            runButton.Dock = DockStyle.None;
            runButton.Anchor = AnchorStyles.Right;
            runButton.Size = new Size(196, UiStyle.ButtonHeight);
            runButton.Margin = new Padding(UiStyle.Space12, 0, 0, 0);
            AppTheme.ActionButton(runButton, true);
            runButton.Font = UiStyle.Button;
            runButton.Click += async (sender, args) => await RunAsync();
            actionLayout.Controls.Add(runButton, 2, 0);

            action.Controls.Add(actionLayout);
            root.Controls.Add(action, 0, 2);

            var metricsWrap = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, cardGap) };
            metricsWrap.Controls.Add(overviewStatus);
            root.Controls.Add(metricsWrap, 0, 3);

            // Grouped macOS Sequoia Disclosure Card (直连流程默认展开 + 操作日志)
            var groupCard = UiStyle.Card(true);
            groupCard.Padding = new Padding(UiStyle.Space4, UiStyle.Space4, UiStyle.Space4, UiStyle.Space4);
            var groupGrid = UiStyle.Grid(1, 5);
            groupGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            groupGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, disclosureRowHeight - 4)); // 0: flowToggle
            groupGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, timelineHeight));          // 1: timeline (expanded by default)
            groupGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, 1));                       // 2: divider
            groupGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, disclosureRowHeight - 4)); // 3: logToggle
            groupGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, 0));                       // 4: logArea

            var flowHeader = UiStyle.CreateDisclosure("直连流程", UiIcon.Steps, out flowToggle);
            var logHeader = UiStyle.CreateDisclosure("操作日志", UiIcon.LogTerminal, out logToggle);
            var flowRounded = flowToggle as RoundedButton;
            if (flowRounded != null) flowRounded.SetChevronExpandedImmediate(true);
            flowToggle.AccessibleDescription = "已展开";
            groupGrid.Controls.Add(flowHeader, 0, 0);
            groupGrid.Controls.Add(new InsetRule { Dock = DockStyle.Fill, InsetLeft = 38, InsetRight = UiStyle.Space12 }, 0, 2);
            groupGrid.Controls.Add(logHeader, 0, 3);

            var timelineWrap = new Panel { Dock = DockStyle.Fill, Padding = new Padding(UiStyle.Space12, UiStyle.Space4, UiStyle.Space12, UiStyle.Space12), Visible = true };
            timeline.Dock = DockStyle.None;
            timeline.BackColor = AppTheme.Surface;
            timeline.Visible = true;
            timelineWrap.Controls.Add(timeline);
            timelineWrap.Layout += (sender, args) =>
            {
                int fullH = Math.Max(1, UiStyle.Scale(timelineWrap, timelineHeight) - timelineWrap.Padding.Vertical);
                int fullW = Math.Max(1, timelineWrap.Width - timelineWrap.Padding.Horizontal);
                if (timeline.Left != timelineWrap.Padding.Left || timeline.Top != timelineWrap.Padding.Top ||
                    timeline.Width != fullW || timeline.Height != fullH)
                    timeline.SetBounds(timelineWrap.Padding.Left, timelineWrap.Padding.Top, fullW, fullH);
            };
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
            root.Controls.Add(groupCard, 0, 4);

            Action updateOverviewHeight = () =>
            {
                int extraBanner = statusBanner.Visible ? bannerHeight : 0;
                float flowProgress = flowMotion == null ? (flowExpanded ? 1F : 0F) : flowMotion.Current;
                float logProgress = logMotion == null ? (logExpanded ? 1F : 0F) : logMotion.Current;
                int extraFlowLogical = (int)Math.Round(timelineHeight * flowProgress);
                int extraLogLogical = (int)Math.Round(logAreaHeight * logProgress);
                int groupTotalLogical = groupChromeHeight + extraFlowLogical + extraLogLogical;
                root.SuspendLayout();
                groupGrid.SuspendLayout();
                try
                {
                    groupGrid.RowStyles[1].Height = UiStyle.Scale(groupGrid, extraFlowLogical);
                    groupGrid.RowStyles[4].Height = UiStyle.Scale(groupGrid, extraLogLogical);
                    root.RowStyles[1].Height = UiStyle.Scale(root, extraBanner);
                    root.RowStyles[4].Height = UiStyle.Scale(root, groupTotalLogical);
                }
                finally
                {
                    groupGrid.ResumeLayout(true);
                    root.ResumeLayout(true);
                }
                overview.SetMinimumHeight(baseOverviewHeight + extraBanner + extraFlowLogical + extraLogLogical);
            };
            flowMotion = new Motion.Value(this, 1F, () =>
            {
                updateOverviewHeight();
                if (!flowExpanded && flowMotion.Current <= .005F)
                {
                    timelineWrap.Visible = false;
                    timeline.Visible = false;
                }
            });
            logMotion = new Motion.Value(this, 0F, () =>
            {
                updateOverviewHeight();
                if (!logExpanded && logMotion.Current <= .005F)
                    logArea.Visible = false;
            });
            statusBanner.VisibilityChangedByBanner += updateOverviewHeight;
            Shown += (sender, args) => updateOverviewHeight();
            DpiChanged += (sender, args) => updateOverviewHeight();

            Action<Button, Control, Control, bool> toggleSection = (button, wrapper, section, isFlow) =>
            {
                bool expand = isFlow ? !flowExpanded : !logExpanded;
                if (isFlow) flowExpanded = expand;
                else logExpanded = expand;
                var rounded = button as RoundedButton;
                if (rounded != null) rounded.ChevronExpanded = expand;
                button.AccessibleDescription = expand ? "已展开" : "已收起";
                var motion = isFlow ? flowMotion : logMotion;
                if (!WindowEnvironment.OffscreenTests && Motion.Allowed)
                {
                    if (expand)
                    {
                        wrapper.Visible = true;
                        section.Visible = true;
                    }
                    motion.GlideTo(expand ? 1F : 0F, 200);
                    if (expand) overview.RevealTop(wrapper, UiStyle.Scale(root, 140));
                    return;
                }
                root.SuspendLayout();
                groupGrid.SuspendLayout();
                try
                {
                    wrapper.Visible = expand;
                    section.Visible = expand;
                    motion.Set(expand ? 1F : 0F);
                    updateOverviewHeight();
                }
                finally
                {
                    groupGrid.ResumeLayout(true);
                    root.ResumeLayout(true);
                }
                if (expand) overview.RevealTop(wrapper, UiStyle.Scale(root, 140));
            };
            flowToggle.Click += (sender, args) => toggleSection(flowToggle, timelineWrap, timeline, true);
            logToggle.Click += (sender, args) => toggleSection(logToggle, logArea, logArea, false);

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
            elapsedTimer.Tick += (sender, args) =>
            {
                long elapsed = operationWatch.ElapsedMilliseconds;
                if (displayedSecond == elapsed / 1000 && displayedStep == timeline.ActiveStep) return;
                displayedSecond = elapsed / 1000;
                displayedStep = timeline.ActiveStep;
                if (timeline.ActiveStep >= 0 && timeline.ActiveStep < timeline.StepCount)
                {
                    string stepSuffix = string.IsNullOrEmpty(currentStepMessage) ? "" : (" · " + currentStepMessage);
                    elapsedLabel.Text = "第 " + (timeline.ActiveStep + 1) + " / " + timeline.StepCount + " 步" + stepSuffix + " · " + operationWatch.Elapsed.ToString(@"mm\:ss");
                }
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
            rail.BackColor = AppTheme.Rail;
            rail.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            rail.RowStyles.Add(new RowStyle(SizeType.Absolute, UiStyle.Space48 + UiStyle.Space8));
            for (int i = 0; i < 3; i++) rail.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
            rail.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            var brand = UiStyle.Grid(3, 1);
            brand.BackColor = AppTheme.Rail;
            brand.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 44));
            brand.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 36));
            brand.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            brand.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            Image rawMascot = null;
            using (var stream = System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("SteamDirect.Mascot"))
                if (stream != null)
                    using (var source = Image.FromStream(stream))
                        rawMascot = new Bitmap(source, 128, 128);
            Bitmap cachedMascot = null;
            int cachedMascotSize = 0;
            bool cachedMascotDark = false;
            var mascot = new PictureBox { Dock = DockStyle.Fill, TabStop = false, Margin = Padding.Empty };
            mascot.Paint += (sender, args) =>
            {
                int size = UiStyle.Scale(mascot, 28);
                int tileX = UiStyle.Scale(mascot, 4);
                int tileY = (mascot.Height - size) / 2;
                if (cachedMascot == null || cachedMascotSize != size || cachedMascotDark != AppTheme.IsDark)
                {
                    if (cachedMascot != null) cachedMascot.Dispose();
                    cachedMascot = new Bitmap(Math.Max(1, size), Math.Max(1, size), System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                    cachedMascotSize = size;
                    cachedMascotDark = AppTheme.IsDark;
                    using (var cg = Graphics.FromImage(cachedMascot))
                    {
                        cg.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                        cg.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                        var rect = new RectangleF(0, 0, size, size);
                        using (var path = UiStyle.RoundRect(rect, UiStyle.Scale(mascot, 7)))
                        {
                            if (rawMascot != null)
                            {
                                cg.SetClip(path);
                                cg.DrawImage(rawMascot, rect);
                                cg.ResetClip();
                            }
                            else
                            {
                                using (var brush = new SolidBrush(AppTheme.Background(AppTheme.Accent)))
                                    cg.FillPath(brush, path);
                                UiStyle.DrawIcon(cg, UiIcon.Connect, RectangleF.Inflate(rect, -size * .2F, -size * .2F), Color.White);
                            }
                            using (var rim = new Pen(Color.FromArgb(AppTheme.IsDark ? 35 : 22, AppTheme.IsDark ? Color.White : Color.Black)))
                                cg.DrawPath(rim, path);
                        }
                    }
                }
                args.Graphics.DrawImageUnscaled(cachedMascot, tileX, tileY);
            };
            mascot.Disposed += (sender, args) =>
            {
                if (cachedMascot != null) cachedMascot.Dispose();
                if (rawMascot != null) rawMascot.Dispose();
            };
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
                    }
                    finally { ResumeLayout(false); }
                }
                toggle.SidebarProgress = progress;
                toggle.Invalidate();
                foreach (RoundedButton link in navigation.Values)
                {
                    link.SidebarProgress = progress;
                    link.Invalidate();
                }

                int offset = width - compact;
                if (progress != (appliedCollapse ? 1F : 0F))
                {
                    pageHost.PreviewRail(offset);
                    if (!WindowEnvironment.OffscreenTests)
                    {
                        if (sidebar.IsHandleCreated && sidebar.Visible) sidebar.Update();
                        pageHost.FlushPreview();
                    }
                    return;
                }
                if (pageHost.RailOffset == offset) { pageHost.EndPreview(); return; }
                pageHost.RailOffset = offset;
                var activePage = pageHost.ActivePage;
                if (activePage != null && !activePage.IsDisposed)
                {
                    var oldSize = activePage.Size;
                    pageHost.FitPage(activePage);
                    if (activePage.Size == oldSize)
                    {
                        pageHost.EndPreview();
                        return;
                    }
                }
                using (new RedrawBatch(pageHost))
                {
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
                float settled = appliedCollapse ? 1F : 0F;
                railMotion.Set(settled);
                toggle.SidebarProgress = settled;
                foreach (RoundedButton link in navigation.Values)
                {
                    link.SidebarProgress = settled;
                    link.Invalidate();
                }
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
            toggle.MouseUp += (sender, args) =>
            {
                if (!toggle.ClientRectangle.Contains(args.Location)) pageHost.ClearPrepared();
            };
            toggle.MouseCaptureChanged += (sender, args) =>
            {
                if (!toggle.Capture && !toggle.ClientRectangle.Contains(toggle.PointToClient(Cursor.Position)))
                    pageHost.ClearPrepared();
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
                bool active = entry.Key == page;
                var nav = entry.Value as RoundedButton;
                if (nav != null && nav.SelectedNavigation == active &&
                    (nav.ForeColor.ToArgb() == AppTheme.Text(active ? AppTheme.Accent : AppTheme.Muted).ToArgb()))
                    continue;
                AppTheme.SetBackground(entry.Value, active ? AppTheme.Pill : AppTheme.Page);
                AppTheme.SetForeground(entry.Value, active ? AppTheme.Accent : AppTheme.Muted);
                if (nav != null) nav.SelectedNavigation = active;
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
                if (page == "概览")
                {
                    overviewStatus.RequestRefresh();
                }
            }
        }

        private Form CreatePage(string page)
        {
            if (page == "网络诊断") return new NetworkWindow(Log);
            int syncedRevision = settingsRevision;
            var settings = new SettingsWindow(preferences.TrayEnabled, cachedAutoStart,
                preferences.RetentionDays, preferences.NightMode, preferences.ThemeColor, preferences.LogDirectory, preferences.ReduceMotion, preferences.WindowDiagnostics);
            settings.Synchronize = () =>
            {
                if (syncedRevision == settingsRevision) return;
                syncedRevision = settingsRevision;
                settings.Reload(preferences, cachedAutoStart);
            };
            settings.SaveRequested += () => SaveSettings(settings);
            settings.CancelRequested += () => NavigateTo("概览");
            return settings;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                settingsSaveTimer.Stop();
                FlushPendingSettingsSave();
                settingsSaveTimer.Dispose();
                journal.Complete();
                if (pages != null) pages.Dispose();
                if (flowMotion != null) flowMotion.Dispose();
                if (logMotion != null) logMotion.Dispose();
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
            elapsedTimer.Enabled = active;
            operationAnimation.SetPulse(active && timeline.Visible);
        }

        private void OpenSettings()
        {
            ShowMainWindow();
            NavigateTo("设置");
        }

        private void FlushPendingSettingsSave()
        {
            if (!hasPendingSave) return;
            hasPendingSave = false;
            var snap = pendingSaveSnapshot;
            bool autoStart = pendingSaveAutoStart;
            pendingSaveSnapshot = null;
            if (snap == null) return;
            settingsWriteChain = settingsWriteChain.ContinueWith(_ =>
            {
                try
                {
                    Directory.CreateDirectory(snap.LogDirectory);
                    if (autoStart != StartupSettings.IsEnabled()) StartupSettings.SetEnabled(autoStart);
                    UserPreferences.Save(UserPreferences.DefaultPath, snap.TrayEnabled, snap.RetentionDays, snap.NightMode, snap.ThemeColor, snap.LogDirectory, snap.ReduceMotion, snap.WindowDiagnostics);
                }
                catch (Exception ex)
                {
                    if (!IsDisposed && !Disposing && IsHandleCreated)
                    {
                        try
                        {
                            BeginInvoke((Action)(() =>
                            {
                                if (!IsDisposed && !Disposing)
                                    NoticeDialog.Show(this, "设置未能全部保存：" + ex.Message, "设置", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                            }));
                        }
                        catch (InvalidOperationException) { }
                    }
                }
            }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }

        private void SaveSettings(SettingsWindow dialog)
        {
                if (savingSettings) return;
                savingSettings = true;
                try
                {
                    if (!dialog.ValidateThemeColor()) return;
                    bool trayEnabled = dialog.TrayEnabled;
                    bool autoStart = dialog.AutoStart;
                    int retentionDays = dialog.RetentionDays;
                    bool nightMode = dialog.NightMode;
                    string themeColor = dialog.ThemeColor;
                    string logDirectory = dialog.LogDirectory;
                    bool reduceMotion = dialog.ReduceMotion;
                    bool diagnosticsEnabled = dialog.DiagnosticsEnabled;

                    preferences.LogDirectory = logDirectory; LogStore.DirectoryPath = preferences.LogDirectory;
                    preferences.WindowDiagnostics = diagnosticsEnabled; windowDiagnostics.Enabled = preferences.WindowDiagnostics;
                    preferences.ReduceMotion = reduceMotion; Motion.Reduced = preferences.ReduceMotion;
                    preferences.NightMode = nightMode;
                    preferences.ThemeColor = themeColor;
                    AppTheme.SetTheme(preferences.NightMode, preferences.ThemeColor);
                    preferences.RetentionDays = retentionDays;
                    preferences.TrayEnabled = trayEnabled;
                    cachedAutoStart = autoStart;
                    settingsRevision++;
                    trayIcon.Visible = preferences.TrayEnabled && !WindowEnvironment.OffscreenTests;
                    Log("设置已保存：托盘" + (preferences.TrayEnabled ? "开启" : "关闭") + "，开机自启" + (autoStart ? "开启" : "关闭") + "。");
                    dialog.ShowSaved();

                    pendingSaveSnapshot = new UserPreferences
                    {
                        TrayEnabled = trayEnabled,
                        RetentionDays = retentionDays,
                        NightMode = nightMode,
                        ThemeColor = themeColor,
                        LogDirectory = logDirectory,
                        ReduceMotion = reduceMotion,
                        WindowDiagnostics = diagnosticsEnabled
                    };
                    pendingSaveAutoStart = autoStart;
                    hasPendingSave = true;
                    settingsSaveTimer.Stop();
                    settingsSaveTimer.Start();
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
            if (logBox.Visible)
            {
                logBox.SelectionStart = logBox.TextLength;
                logBox.ScrollToCaret();
            }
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
            currentStepMessage = message ?? "";
            timeline.ActiveStep = index;
            timeline.Failed = false;
            timeline.AccessibleDescription = "第 " + (index + 1) + " 步，" + message;
            if (timeline.Visible) timeline.Invalidate();
            elapsedLabel.Font = UiStyle.MonoCaption;
            elapsedLabel.Text = "第 " + (index + 1) + " / " + timeline.StepCount + " 步 · " + message + " · " + operationWatch.Elapsed.ToString(@"mm\:ss");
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

        private async Task RunAsync()
        {
            if (running) return;
            running = true;
            try
            {
                timeline.ActiveStep = 0;
                timeline.Failed = false;
                displayedSecond = -1;
                currentStepMessage = "";
                operationWatch.Restart();
                UpdateOperationAnimation();
                runButton.Enabled = false;
                logButton.Enabled = false;
                runButton.Text = "正在执行，请稍候…";
                Log("开始直连流程。");
                var preparation = await Task.Run(() => DirectConnectCoordinator.Prepare(AdvanceStep, Log));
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
                await Task.Run(() => DirectConnectCoordinator.Execute(preparation.SteamPath, approvedApps, AdvanceStep, Log));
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
                runButton.Text = "严格直连并重启 Steam";
                overviewStatus.RequestRefresh(false, true);
            }
        }
    }

    internal sealed class SidebarPanel : Panel
    {
        private int lastWidth;
        internal SidebarPanel() { DoubleBuffered = true; }
        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            if (lastWidth != Width)
            {
                int left = Math.Max(0, Math.Min(lastWidth, Width) - 2);
                int right = Math.Max(lastWidth, Width);
                lastWidth = Width;
                Invalidate(new Rectangle(left, 0, Math.Max(2, right - left), Height));
            }
        }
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
        private readonly Motion.Value hoverMotion;
        private bool hovered;
        private bool hoverAttached;
        private EventHandler enterHandler, leaveHandler;
        private ControlEventHandler addedHandler;

        internal RoundedPanel()
        {
            DoubleBuffered = true;
            ResizeRedraw = true;
            hoverMotion = new Motion.Value(this, 0F);
        }

        private void EnsureHoverTracking()
        {
            if (!EnableHoverLift || hoverAttached) return;
            hoverAttached = true;
            enterHandler = (sender, args) =>
            {
                if (!hovered)
                {
                    hovered = true;
                    hoverMotion.SpringTo(1F, 150);
                }
            };
            leaveHandler = (sender, args) =>
            {
                if (hovered && !IsDisposed && IsHandleCreated && !ClientRectangle.Contains(PointToClient(Cursor.Position)))
                {
                    hovered = false;
                    hoverMotion.SpringTo(0F, 150);
                }
            };
            addedHandler = (sender, args) => AttachHover(args.Control);
            AttachHover(this);
        }

        private void AttachHover(Control root)
        {
            root.MouseEnter += enterHandler;
            root.MouseLeave += leaveHandler;
            root.ControlAdded += addedHandler;
            foreach (Control child in root.Controls) AttachHover(child);
        }

        private void DetachHover(Control root)
        {
            root.MouseEnter -= enterHandler;
            root.MouseLeave -= leaveHandler;
            root.ControlAdded -= addedHandler;
            foreach (Control child in root.Controls) DetachHover(child);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            EnsureHoverTracking();
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            EnsureHoverTracking();
            if (EnableHoverLift && !hovered) { hovered = true; hoverMotion.SpringTo(1F, 150); }
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            if (EnableHoverLift && hovered && !IsDisposed && !ClientRectangle.Contains(PointToClient(Cursor.Position)))
            {
                hovered = false;
                hoverMotion.SpringTo(0F, 150);
            }
            base.OnMouseLeave(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (hoverAttached) { DetachHover(this); hoverAttached = false; }
                if (hoverMotion != null) hoverMotion.Dispose();
            }
            base.Dispose(disposing);
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            if (Width < 2 || Height < 2) return;
            float radius = CornerRadius * UiStyle.Dpi(this) / 96F;
            float lift = EnableHoverLift && hoverMotion != null ? hoverMotion.Current : 0F;
            Color fillColor = lift > 0.001F ? Motion.Blend(BackColor, AppTheme.SurfaceHover, lift) : BackColor;
            int safeInset = (int)Math.Ceiling(radius) + 2;
            var safeInner = new Rectangle(safeInset, safeInset, Math.Max(0, Width - safeInset * 2), Math.Max(0, Height - safeInset * 2));
            if (safeInner.Width > 0 && safeInner.Height > 0 && e.ClipRectangle.Width > 0 && e.ClipRectangle.Height > 0 && safeInner.Contains(e.ClipRectangle))
            {
                using (var fill = new SolidBrush(fillColor)) e.Graphics.FillRectangle(fill, e.ClipRectangle);
                return;
            }
            e.Graphics.Clear(UiStyle.ParentSurface(this));
            var rect = new RectangleF(.5F, .5F, Width - 1, Height - 1);
            Color borderColor = lift > 0.001F ? Motion.Blend(AppTheme.Divider, AppTheme.Edge, lift) : AppTheme.Divider;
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
                using (var border = new Pen(borderColor)) e.Graphics.DrawPath(border, outline);
            }
        }
    }

    internal sealed class StepTimeline : Control
    {
        internal int ActiveStep = -1;
        internal bool Failed;
        private int Angle;
        private Bitmap cachedSurface;
        private int cW, cH, cDpi, cAccent, cStep, cAngle;
        private bool cDark, cFailed;
        internal void AdvanceSpinner(long elapsed)
        {
            if (ActiveStep < 0 || ActiveStep >= StepCount || Failed) return;
            Angle = (int)(elapsed % UiStyle.SpinnerPeriodMs * 360 / UiStyle.SpinnerPeriodMs);
            float scale = UiStyle.Dpi(this) / 96F;
            float w = Width / Math.Max(.5F, scale);
            float h = Height / Math.Max(.5F, scale);
            const float colGap = 16F, rowGap = 10F;
            float cellW = Math.Max(40F, (w - colGap * 2F) / 3F);
            float cellH = Math.Max(32F, (h - rowGap) / 2F);
            int col = ActiveStep % 3, row = ActiveStep / 3;
            float cx = col * (cellW + colGap) + 12F + 13F;
            float cy = row * (cellH + rowGap) + cellH / 2F;
            Invalidate(Rectangle.Ceiling(new RectangleF((cx - 16F) * scale, (cy - 16F) * scale, 32F * scale, 32F * scale)));
        }
        private readonly string[] titles = { "准备检查", "关闭应用与代理", "核验本机代理", "退出 Steam", "复检并启动", "完成检查" };
        private readonly string[] descriptions = { "路径与游戏状态", "关闭应用和代理", "系统代理与内核", "等待正常退出", "再次核验后启动", "确认直连启动结果" };
        internal int StepCount { get { return titles.Length; } }
        internal StepTimeline() { DoubleBuffered = true; BackColor = AppTheme.Surface; TabStop = false; AccessibleName = "直连执行步骤"; }
        protected override void Dispose(bool disposing)
        {
            if (disposing && cachedSurface != null) { cachedSurface.Dispose(); cachedSurface = null; }
            base.Dispose(disposing);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            if (Width < 16 || Height < 16) return;
            int dpi = UiStyle.Dpi(this);
            int accentArgb = AppTheme.ThemeColor.ToArgb();
            bool dark = AppTheme.IsDark;
            bool needRedraw = cachedSurface == null || cW != Width || cH != Height || cDpi != dpi ||
                cDark != dark || cAccent != accentArgb || cStep != ActiveStep || cFailed != Failed ||
                (ActiveStep >= 0 && ActiveStep < StepCount && !Failed && cAngle != Angle);
            if (needRedraw)
            {
                if (cachedSurface == null || cW != Width || cH != Height)
                {
                    if (cachedSurface != null) cachedSurface.Dispose();
                    cachedSurface = new Bitmap(Width, Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                }
                cW = Width; cH = Height; cDpi = dpi; cDark = dark; cAccent = accentArgb;
                cStep = ActiveStep; cFailed = Failed; cAngle = Angle;
                using (var g = Graphics.FromImage(cachedSurface))
                    RenderCache(g, dpi / 96F);
            }
            e.Graphics.DrawImageUnscaled(cachedSurface, 0, 0);
        }
        private void RenderCache(Graphics g, float scale)
        {
            g.Clear(UiStyle.ParentSurface(this));
            g.ScaleTransform(scale, scale);
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            float w = Width / Math.Max(.5F, scale);
            float h = Height / Math.Max(.5F, scale);
            const float colGap = 16F, rowGap = 10F, badgeSize = 26F;
            float cellW = Math.Max(40F, (w - colGap * 2F) / 3F);
            float cellH = Math.Max(32F, (h - rowGap) / 2F);

            var small = UiStyle.DiagramCaption;
            var normal = UiStyle.DiagramTitle;
            Color pendingTile = AppTheme.IsDark ? Color.FromArgb(0x1B, 0x1B, 0x1E) : Color.FromArgb(0xF5, 0xF5, 0xF7);
            Color pendingBadge = AppTheme.IsDark ? Color.FromArgb(0x2E, 0x2E, 0x33) : Color.FromArgb(0xE5, 0xE5, 0xEA);
            Color connectorColor = AppTheme.Text(AppTheme.Subtle);

            using (var centerFormat = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            using (var textFormat = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap, LineAlignment = StringAlignment.Center })
            using (var muted = new SolidBrush(AppTheme.Text(AppTheme.Muted)))
            {
                for (int i = 0; i < titles.Length; i++)
                {
                    int col = i % 3;
                    int row = i / 3;
                    var cell = new RectangleF(col * (cellW + colGap), row * (cellH + rowGap), cellW, cellH);
                    bool done = ActiveStep > i;
                    bool active = ActiveStep == i;
                    Color semantic = active && Failed ? AppTheme.Error : done ? AppTheme.Success : AppTheme.Accent;
                    Color accent = AppTheme.Text(semantic);
                    Color badgeFill = done || active
                        ? (active && !Failed ? AppTheme.Background(AppTheme.Accent) : accent)
                        : pendingBadge;
                    Color tileFill = done || active ? AppTheme.SemanticTint(semantic) : pendingTile;
                    Color tileBorder = done || active
                        ? Color.FromArgb(AppTheme.IsDark ? 120 : 90, accent)
                        : AppTheme.Divider;

                    using (var cardPath = UiStyle.RoundRect(new RectangleF(cell.X + .5F, cell.Y + .5F, cell.Width - 1F, cell.Height - 1F), 10F))
                    {
                        using (var fill = new SolidBrush(tileFill)) g.FillPath(fill, cardPath);
                        using (var border = new Pen(tileBorder, 1F)) g.DrawPath(border, cardPath);
                    }

                    // Draw subtle directional chevron between sequential tiles in the same row
                    if (col < 2)
                    {
                        float ax = cell.Right + colGap / 2F;
                        float ay = cell.Y + cell.Height / 2F;
                        using (var arrowPen = new Pen(done ? AppTheme.Text(AppTheme.Success) : connectorColor, 1.3F)
                        { StartCap = System.Drawing.Drawing2D.LineCap.Round, EndCap = System.Drawing.Drawing2D.LineCap.Round, LineJoin = System.Drawing.Drawing2D.LineJoin.Round })
                        {
                            g.DrawLines(arrowPen, new[] { new PointF(ax - 2F, ay - 3.5F), new PointF(ax + 1.8F, ay), new PointF(ax - 2F, ay + 3.5F) });
                        }
                    }

                    float bx = cell.X + 12F;
                    float by = cell.Y + (cell.Height - badgeSize) / 2F;
                    var badgeRect = new RectangleF(bx, by, badgeSize, badgeSize);
                    using (var fill = new SolidBrush(badgeFill))
                        g.FillEllipse(fill, badgeRect);

                    if (done || active)
                    {
                        Color markColor = active && !Failed ? AppTheme.AccentForeground : Color.White;
                        using (var mark = new Pen(markColor, 2F) { StartCap = System.Drawing.Drawing2D.LineCap.Round, EndCap = System.Drawing.Drawing2D.LineCap.Round, LineJoin = System.Drawing.Drawing2D.LineJoin.Round })
                        {
                            float cx = bx + badgeSize / 2F;
                            float cy = by + badgeSize / 2F;
                            if (done) g.DrawLines(mark, new[] { new PointF(cx - 5F, cy + .5F), new PointF(cx - 1.5F, cy + 4F), new PointF(cx + 5.5F, cy - 3.5F) });
                            else if (!Failed) g.DrawArc(mark, cx - 6.5F, cy - 6.5F, 13F, 13F, Angle, 245);
                            else
                            {
                                g.DrawLine(mark, cx - 4F, cy - 4F, cx + 4F, cy + 4F);
                                g.DrawLine(mark, cx + 4F, cy - 4F, cx - 4F, cy + 4F);
                            }
                        }
                    }
                    else
                    {
                        using (var numBrush = new SolidBrush(AppTheme.Text(AppTheme.Muted)))
                            g.DrawString((i + 1).ToString(), small, numBrush, badgeRect, centerFormat);
                    }

                    float tx = bx + badgeSize + 10F;
                    float tw = Math.Max(10F, cell.Right - tx - 10F);
                    float cyText = cell.Y + cell.Height / 2F;
                    Color titleColor = active && !Failed ? AppTheme.Text(AppTheme.Accent) : done || active ? accent : AppTheme.Text(AppTheme.Ink);
                    string subtitle = active ? (Failed ? "已停止 · 查看原因" : "正在处理…") : done ? (i == titles.Length - 1 ? "已结束，结果见日志" : "已完成") : descriptions[i];

                    using (var titleBrush = new SolidBrush(titleColor))
                        g.DrawString(titles[i], normal, titleBrush, new RectangleF(tx, cyText - 18F, tw, 19F), textFormat);
                    g.DrawString(subtitle, small, muted, new RectangleF(tx, cyText + 2F, tw, 16F), textFormat);
                }
            }
        }
    }
}





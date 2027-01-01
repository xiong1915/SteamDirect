using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
namespace SteamDirect
{
    internal static class RenderAcceptance
    {
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
        [DllImport("user32.dll")] private static extern int GetGuiResources(IntPtr process, int kind);
        [DllImport("user32.dll")] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
        [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr window);
        [DllImport("user32.dll", SetLastError = true)] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);

        private static bool OwnForeground() { uint process; GetWindowThreadProcessId(GetForegroundWindow(), out process); return process == (uint)Process.GetCurrentProcess().Id; }
        private static void Pump(int milliseconds) { var watch = Stopwatch.StartNew(); while (watch.ElapsedMilliseconds < milliseconds) { Application.DoEvents(); Need(!OwnForeground(),"Test process activated a foreground window"); Thread.Sleep(5); } }
        private static void Await(Task task) { var watch = Stopwatch.StartNew(); while (!task.IsCompleted && watch.ElapsedMilliseconds < 10000) Pump(5); if (!task.IsCompleted) throw new TimeoutException("Fixture asynchronous operation timed out"); task.GetAwaiter().GetResult(); }
        private static object Field(object target, string name) { return target.GetType().GetField(name, Private).GetValue(target); }
        private static void Capture(Form form, string path) { form.PerformLayout(); using (var image = new Bitmap(form.Width, form.Height)) { form.DrawToBitmap(image, new Rectangle(Point.Empty, image.Size)); image.Save(path); } }
        private static void Collect(Control root, Dictionary<Control, Font> fonts) { fonts.Add(root, root.Font); foreach (Control child in root.Controls) Collect(child, fonts); }
        private static void Need(bool value, string message) { if (!value) throw new Exception(message); }
        [STAThread] private static int Main(string[] args)
        {
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException); Application.ThreadException += (sender,eventArgs) => { Console.Error.WriteLine(eventArgs.Exception.ToString()); Environment.Exit(1); }; WindowEnvironment.OffscreenTests = true;
            var initializeUi=typeof(HighDpi).GetMethod("InitializeUi",BindingFlags.Static|BindingFlags.NonPublic);
            if(initializeUi!=null)initializeUi.Invoke(null,null);else{HighDpi.EnablePerMonitorContext();Application.EnableVisualStyles();}
            // Reproduce the CI host's 96-DPI native metrics without changing either desktop monitor.
            if (Environment.GetEnvironmentVariable("STEAMDIRECT_TEST_NATIVE_96") == "1")
                Need(SetThreadDpiAwarenessContext(new IntPtr(-1)) != IntPtr.Zero, "Cannot initialize native 96-DPI fixture");
            Motion.Reduced = true;
            bool baseline = args.Length > 1 && args[1] == "baseline";
            string output = Path.GetFullPath(args[0]), temporary = Path.Combine(Path.GetTempPath(), "SteamDirect-render-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(output); Directory.CreateDirectory(temporary); LogStore.DirectoryPath = Path.Combine(temporary, "Logs");
            IntPtr foreground = GetForegroundWindow();
            var awareness=typeof(HighDpi).GetProperty("Awareness",BindingFlags.Static|BindingFlags.NonPublic); Console.WriteLine("Runtime awareness="+(awareness==null?"baseline/not-instrumented":awareness.GetValue(null,null)));
            try {
                    if (args.Length > 1 && args[1] == "visible-performance") { DesktopPerformance.Run(temporary); return 0; }
                    if (args.Length > 1 && args[1] == "tray") { ProbeFirstTrayOpen(output); return 0; }
                    if (args.Length > 1 && args[1] == "monitors") { ProbeMonitors(output); return 0; }
                    if (args.Length > 1 && args[1] == "desktop") { MainMatrix(output); return 0; }
                    MainMatrix(output);
                    using(var main=new MainWindow(false)) {
                        main.ShowInTaskbar=false;main.StartPosition=FormStartPosition.Manual;main.Location=new Point(-24000,-24000);main.Show();Pump(20);
                        int before; using(var process=Process.GetCurrentProcess()) before=GetGuiResources(process.Handle,0);
                        foreach(string page in new[]{"概览","网络诊断","设置"}) {
                            typeof(MainWindow).GetMethod("NavigateTo",Private).Invoke(main,new object[]{page});Pump(50);
                            var diagnostic=Field(main,"windowDiagnostics"); diagnostic.GetType().GetField("Enabled",BindingFlags.Instance|BindingFlags.NonPublic).SetValue(diagnostic,true);
                            IntPtr handle=main.Handle; var watch=Stopwatch.StartNew();
                            for(int n=0;n<20;n++){main.Hide();main.ShowMainWindow();Need(main.Handle==handle,"Unexpected handle reconstruction on restore");diagnostic.GetType().GetMethod("Complete",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(diagnostic,null);}
                            Console.WriteLine("PASS offscreen restore " +page+" 20cycles synchronous_request_mean_ms="+(watch.Elapsed.TotalMilliseconds/20).ToString("F3"));
                            Console.WriteLine(diagnostic.GetType().GetProperty("LastResult",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(diagnostic,null));
                        }
                        main.Hide();Pump(20);Need(Motion.ActiveCount==0,"Hidden animations still active");GC.Collect();GC.WaitForPendingFinalizers();
                        using(var process=Process.GetCurrentProcess()) Console.WriteLine("GDI before/after restore pages="+before+"/"+GetGuiResources(process.Handle,0)+" working_set_MB="+(process.WorkingSet64/1048576.0).ToString("F1"));
                    }
                Need(!OwnForeground(),"Test process owns foreground window");
                if (GetForegroundWindow()!=foreground) Console.WriteLine("User foreground window changed during test; no fixture foreground activation observed.");
                Console.WriteLine("PASS offscreen captures and 60 restores.");return 0;
            } catch(Exception ex) {Console.Error.WriteLine(ex);return 1;}
            finally {Motion.IsGaming=null;try{Directory.Delete(temporary,true);}catch(IOException){}}
        }
        private static void ProbeFirstTrayOpen(string output)
        {
            using (var main = new MainWindow(true, new UserPreferences
            {
                TrayEnabled = true, ReduceMotion = false, WindowDiagnostics = true
            }))
            {
                main.ShowInTaskbar = false;
                main.StartPosition = FormStartPosition.Manual;
                main.Location = new Point(-24000, -24000);
                main.Show();
                Need(main.IsHandleCreated && !main.Visible, "Background startup exposed the main window.");
                IntPtr hwnd = main.Handle;
                bool revealedThroughCloak = false;
                main.VisibleChanged += (sender, args) =>
                {
                    if (!main.Visible) return;
                    int cloak;
                    revealedThroughCloak = main.IsPreparingPresentation &&
                        DwmGetWindowAttribute(hwnd, 14, out cloak, sizeof(int)) == 0 && (cloak & 1) != 0;
                };
                var restore = Stopwatch.StartNew();
                main.ShowMainWindow();
                restore.Stop();
                int after;
                Need(main.Visible && revealedThroughCloak && DwmGetWindowAttribute(hwnd, 14, out after, sizeof(int)) == 0 &&
                    (after & 1) == 0 && !OwnForeground(), "First tray restore did not finish its paint while cloaked.");
                var nav = typeof(MainWindow).GetMethod("NavigateTo", Private);
                nav.Invoke(main, new object[] { "网络诊断" });
                var manager = (PageManager)Field(main, "pages");
                Console.WriteLine("PASS first tray restore " + restore.Elapsed.TotalMilliseconds.ToString("F2") +
                    "ms, " + manager.LastMeasurement);
                Capture(main, Path.Combine(output, "tray-network-first.png"));
            }
        }

        private static void ProbeMonitors(string output)
        {
            var screens = Screen.AllScreens.OrderByDescending(screen => screen.Primary).ToArray();
            Need(screens.Length >= 2, "The hidden-window transition requires at least two active monitors.");
            using (var main = new MainWindow(false, new UserPreferences
            {
                TrayEnabled = false, ReduceMotion = true
            }))
            {
                main.StartPosition = FormStartPosition.Manual;
                main.ShowInTaskbar = false;
                main.MinimumSize = Size.Empty;
                main.Bounds = new Rectangle(screens[0].Bounds.Location, new Size(700, 500));
                var handle = main.Handle;
                int notifications = 0;
                main.DpiChanged += (sender, args) => notifications++;
                uint previous = 0;
                foreach (var screen in new[] { screens[0], screens[1], screens[0] })
                {
                    var bounds = screen.Bounds;
                    int oldNotifications = notifications;
                    Need(SetWindowPos(handle, IntPtr.Zero, bounds.X + 32, bounds.Y + 32, 700, 500, 0x214),
                        "Moving the hidden window failed.");
                    Pump(50);
                    uint dpi = GetDpiForWindow(handle);
                    Need(!main.Visible && !OwnForeground() && Screen.FromHandle(handle).DeviceName == screen.DeviceName,
                        "The hidden window became visible, activated, or did not reach the requested monitor.");
                    Need(dpi > 0 && main.DeviceDpi == dpi && UiStyle.Dpi(main) == dpi,
                        "Native DPI and WinForms layout DPI diverged after the monitor move.");
                    if (previous != 0 && previous != dpi)
                        Need(notifications > oldNotifications, "WinForms missed the real cross-monitor DPI notification.");
                    Console.WriteLine((screen.Primary ? "Primary" : "Secondary") + " " + bounds.Width + "x" +
                        bounds.Height + " native_dpi=" + dpi + " winforms_dpi=" + main.DeviceDpi +
                        " notifications=" + (notifications - oldNotifications) + " visible=" + main.Visible);
                    previous = dpi;
                }
                var navigate = typeof(MainWindow).GetMethod("NavigateTo", Private);
                var start = screens[1].Bounds;
                Need(SetWindowPos(handle, IntPtr.Zero, start.X + 24, start.Y + 24, 0, 0, 0x215), "Preparing the lower-DPI monitor failed.");
                Pump(50);
                main.Show();
                OffscreenGeometry.Resize(main, new Size(1250, 760));
                foreach (string page in new[] { "网络诊断", "设置" })
                { navigate.Invoke(main, new object[] { page }); Pump(40); }
                var manager = Field(main, "pages");
                var settings = (Form)manager.GetType().GetProperty("ActivePage", Private).GetValue(manager, null);
                var github = Descendants(settings).OfType<RoundedButton>().Single(button => button.Icon == UiIcon.External);
                foreach (var screen in new[] { screens[1], screens[0], screens[1] })
                {
                    var bounds = screen.Bounds;
                    Need(SetWindowPos(handle, IntPtr.Zero, bounds.X + 24, bounds.Y + 24, 0, 0, 0x215), "Moving visible test window failed.");
                    Pump(100);
                    foreach (string page in new[] { "网络诊断", "设置" })
                    {
                        navigate.Invoke(main, new object[] { page });
                        Pump(40);
                        var active = (Form)manager.GetType().GetProperty("ActivePage", Private).GetValue(manager, null);
                        Need(GetDpiForWindow(active.Handle) == main.DeviceDpi, "Embedded HWND did not move to the host DPI.");
                        foreach (var combo in Descendants(active).OfType<DarkComboBox>().Where(combo => combo.Visible))
                            foreach (var option in combo.Items)
                                CheckCaption(combo, combo.GetItemText(option), combo.CaptionBounds, page, main.DeviceDpi);
                    }
                    CheckCaption(github, github.Text, github.CaptionBounds, "跨屏设置", main.DeviceDpi);
                    Need(Math.Abs(github.Height - UiStyle.Scale(github, UiStyle.ButtonHeight)) <= 2 &&
                        Math.Abs(github.Width - UiStyle.Scale(github, 168)) <= 2,
                        "Cross-screen settings button kept dimensions from a different DPI: " + github.Bounds);
                    Console.WriteLine("SETTINGS cross-screen dpi=" + main.DeviceDpi + " button=" + github.Size +
                        " text_width=" + TextRenderer.MeasureText(github.Text, github.Font).Width +
                        " available=" + github.CaptionBounds.Width + " foreground=" + OwnForeground());
                    Need(!OwnForeground(), "Cross-monitor fixture took foreground.");
                    if (screen.Primary)
                    {
                        var viewport = github.Parent;
                        while (!(viewport is ScrollableControl) || !((ScrollableControl)viewport).AutoScroll)
                            viewport = viewport.Parent;
                        ((ScrollableControl)viewport).ScrollControlIntoView(github);
                        Capture(main, Path.Combine(output, "settings-after-cross-screen.png"));
                    }
                    if (screen.Primary) navigate.Invoke(main, new object[] { "概览" });
                    Pump(40);
                }
                Need(notifications >= 2, "The physical monitor pair did not produce two DPI transitions.");
                Console.WriteLine("PASS real-monitor DPI transitions with hidden and cached embedded pages.");
            }
        }

        private static IEnumerable<Control> Descendants(Control root){foreach(Control child in root.Controls){yield return child;foreach(Control nested in Descendants(child))yield return nested;}}
        private static void MainMatrix(string output)
        {
            // Keep the real WinForms synchronization context alive while the fixture pumps messages.
            using (var context = new ApplicationContext())
            using (var dispatcher = new Control())
            {
                var handle = dispatcher.Handle;
                Exception failure = null;
                dispatcher.BeginInvoke((Action)(() =>
                {
                    try { RunMainMatrix(output); }
                    catch (Exception error) { failure = error; }
                    finally { context.ExitThread(); }
                }));
                Application.Run(context);
                if (failure != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
            }
        }

        private static void RunMainMatrix(string output)
        {
            int[,] sizes = { {1280,800,96}, {1920,1080,96}, {1920,1080,120}, {1920,1080,144},
                {1920,1080,168}, {1920,1080,192}, {2560,1440,120}, {1440,2560,120},
                {3840,2160,168}, {3840,2160,192} };
            for (int index = 0; index < sizes.GetLength(0); index++) {
                bool lightOverview = sizes[index,0] == 1920 && sizes[index,2] == 168;
                using(var main=new MainWindow(false,new UserPreferences{NightMode=!lightOverview,ThemeColor=lightOverview?"#6750A4":AppTheme.DefaultAccent})){
                    main.ShowInTaskbar=false;main.FormBorderStyle=FormBorderStyle.None;main.StartPosition=FormStartPosition.Manual;main.Location=new Point(-24000,-24000);main.Show();
                    if (Environment.GetEnvironmentVariable("STEAMDIRECT_TEST_NATIVE_96") == "1")
                        Need(main.DeviceDpi == 96, "Fixture did not receive native 96-DPI metrics");
                    var navigate=typeof(MainWindow).GetMethod("NavigateTo",Private);var manager=Field(main,"pages");
                    foreach(string page in new[]{"网络诊断","设置","概览"}){navigate.Invoke(main,new object[]{page});Pump(40);}
                    var original=new Dictionary<Control,Font>();Collect(main,original);var owned=new List<Font>();
                    try{
                        int dpi=sizes[index,2];WindowEnvironment.LayoutDpi=dpi;float factor=dpi/(float)main.DeviceDpi;
                        main.AutoScaleMode=AutoScaleMode.None;main.MinimumSize=Size.Empty;foreach(Control control in Descendants(main)){var form=control as Form;if(form!=null)form.AutoScaleMode=AutoScaleMode.None;}
                        main.Scale(new SizeF(factor,factor));foreach(var entry in original){var font=new Font(entry.Value.FontFamily,entry.Value.Size*factor,entry.Value.Style);owned.Add(font);entry.Key.Font=font;}
                        OffscreenGeometry.Resize(main,new Size(sizes[index,0]-80,sizes[index,1]-100));main.PerformLayout();
                        Need(main.ClientSize==new Size(sizes[index,0]-80,sizes[index,1]-100),"Requested desktop simulation geometry was constrained");
                        foreach(string page in new[]{"概览","网络诊断","设置"}){
                            navigate.Invoke(main,new object[]{page});Pump(30);
                            if (page == "概览")
                            {
                                var status = (Control)Field(main, "overviewStatus");
                                foreach (var value in Descendants(status).OfType<Label>())
                                    Need(status.RectangleToScreen(status.ClientRectangle).Contains(value.RectangleToScreen(value.ClientRectangle)),
                                        "Overview metric text extends outside the status row: " + value.Text);
                                if (index == 0)
                                {
                                    var toggle = Descendants(main).OfType<RoundedButton>().Single(button => button.Icon == UiIcon.Sidebar);
                                    var side = (Dictionary<string, Button>)Field(main, "navigation");
                                    if (side.Values.Cast<RoundedButton>().All(button => button.IconOnly)) toggle.PerformClick();
                                    toggle.PerformClick();
                                    Pump(UiStyle.StatusMotion * 2 + 30);
                                    Need(side.All(item => ((RoundedButton)item.Value).IconOnly && item.Value.Text == item.Key),
                                        "Collapsed navigation must use accessible icon buttons");
                                    toggle.PerformClick();
                                    Pump(UiStyle.StatusMotion * 2 + 30);
                                    Need(side.All(item => !((RoundedButton)item.Value).IconOnly && item.Value.Text == item.Key),
                                        "Expanding navigation did not restore the captions");
                                }
                            }
                            foreach (var control in Descendants(main))
                            {
                                var button = control as RoundedButton;
                                if (button != null && button.Visible && !button.IconOnly && !string.IsNullOrWhiteSpace(button.Text))
                                {
                                    CheckCaption(button, button.Text, button.CaptionBounds, page, dpi);
                                }
                                var combo = control as DarkComboBox;
                                if (combo != null && combo.Visible)
                                    foreach (var option in combo.Items)
                                        CheckCaption(combo, combo.GetItemText(option), combo.CaptionBounds, page, dpi);
                            }
                            Capture(main,Path.Combine(output,"desktop-"+sizes[index,0]+"-"+dpi+"-"+page+".png"));
                            var active=(Form)manager.GetType().GetProperty("ActivePage",Private).GetValue(manager,null);
                            if(active!=null)Need(active.Width<=main.ClientSize.Width&&active.Height>0,"Desktop page exceeds window");
                            if (page == "概览")
                            {
                                var run = (Button)Field(main, "runButton");
                                Need(run.Height >= UiStyle.Scale(run, 32), "Main action collapsed: button=" + run.Bounds + " parent=" + run.Parent.Bounds + " page DPI=" + dpi);
                                var log = (TextBox)Field(main, "logBox");
                                var timeline = (Control)Field(main, "timeline");
                                Need(!log.Visible && timeline.Visible && timeline.Height >= UiStyle.Scale(timeline, 120), "Overview flow should start expanded and log hidden");
                                var toggle = (Button)Field(main, "logToggle");
                                toggle.PerformClick();
                                Need(log.Visible && log.Height >= UiStyle.Scale(log, 80), "Expanded overview log collapsed");
                                toggle.PerformClick();
                            }
                            if (page == "网络诊断")
                            {
                                var conclusion = (TextBox)Field(active, "conclusion");
                                var details = (TextBox)Field(active, "details");
                                Need(conclusion.Height >= UiStyle.Scale(conclusion, 40), "Diagnostic conclusion collapsed");
                                Need(details.Height >= UiStyle.Scale(details, 32), "Diagnostic details collapsed");
                            }
                            if (sizes[index,0] == 1920 && dpi >= 168)
                            {
                                var links = (Dictionary<string, Button>)Field(main, "navigation");
                                Need(links.Values.Cast<RoundedButton>().All(button => button.IconOnly),
                                    "1080p with high Windows scale needs compact navigation.");
                            }
                            if (page == "设置")
                            {
                                var disclosure = Descendants(active).OfType<Button>().Single(b => b.AccessibleName == "日志与诊断");
                                var retention = Descendants(active).OfType<NumericUpDown>().Single();
                                Need(!retention.Visible, "Advanced settings should start collapsed.");
                                var originalDays = retention.Value;
                                disclosure.PerformClick();
                                Pump(30);
                                Need(retention.Visible && retention.Height > 0 && retention.Width > 0, "Log retention not reachable.");
                                Capture(main, Path.Combine(output, "settings-expanded-" + sizes[index, 0] + "-" + dpi + ".png"));
                                disclosure.PerformClick();
                                Pump(30);
                                Need(!retention.Visible && retention.Value == originalDays, "Collapsed settings lost retention.");
                                var project = Descendants(active).OfType<RoundedButton>()
                                    .Single(button => button.Icon == UiIcon.External);
                                Control parent = project.Parent;
                                while (parent != null && (!(parent is ScrollableControl) || !((ScrollableControl)parent).AutoScroll))
                                    parent = parent.Parent;
                                Need(parent != null, "Settings About needs a reachable scroll viewport.");
                                var viewport = (ScrollableControl)parent;
                                viewport.ScrollControlIntoView(project);
                                Pump(30);
                                var visible = viewport.RectangleToScreen(viewport.ClientRectangle);
                                var buttonBounds = project.RectangleToScreen(project.ClientRectangle);
                                Need(project.Height <= UiStyle.Scale(project, UiStyle.ButtonHeight + 2) &&
                                    visible.Contains(buttonBounds), "GitHub action must fit as a compact, fully visible button after scrolling.");
                                Capture(main, Path.Combine(output, "settings-about-" + sizes[index, 0] + "-" + dpi + ".png"));
                            }
                        }
                        Console.WriteLine("PASS desktop simulation "+sizes[index,0]+"x"+sizes[index,1]+" dpi="+dpi+" three pages");
                    }finally{main.Dispose();WindowEnvironment.LayoutDpi=0;foreach(var font in owned)font.Dispose();}
                }
            }
        }
        private static void CheckCaption(Control control, string text, Rectangle bounds, string page, int dpi)
        {
            Size caption = TextRenderer.MeasureText(text, control.Font, Size.Empty, RoundedButton.CaptionFlags);
            Need(caption.Width <= bounds.Width && caption.Height <= bounds.Height,
                page + " clipped caption: " + text + " " + caption + " available=" + bounds.Size + " dpi=" + dpi);
        }
    }
}

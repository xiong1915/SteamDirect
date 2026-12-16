using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
namespace SteamDirect
{
    // Explicit offline visual acceptance harness, separate from fast regression tests.
    internal static class VisualSmoke
    {
        [DllImport("user32.dll")] private static extern int GetGuiResources(IntPtr process, int kind);
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        private static void Pump(int milliseconds)
        {
            var clock = Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < milliseconds) { Application.DoEvents(); Thread.Sleep(15); }
        }
        private static void Navigate(MainWindow main, string page)
        {
            typeof(MainWindow).GetMethod("NavigateTo", Private).Invoke(main, new object[] { page });
            Pump(180);
        }
        private static void Capture(Form form, string file)
        {
            form.PerformLayout();
            using (var image = new Bitmap(form.Width, form.Height))
            {
                form.DrawToBitmap(image, new Rectangle(Point.Empty, image.Size));
                image.Save(file);
            }
        }
        [STAThread] private static int Main(string[] arguments)
        {
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException); WindowEnvironment.OffscreenTests = true; HighDpi.EnablePerMonitorContext();
            Application.EnableVisualStyles();
            string temporary = Path.Combine(Path.GetTempPath(), "SteamDirect-visual-" + Guid.NewGuid().ToString("N"));
            string output = Path.GetFullPath(arguments.Length == 0 ? "dist/visual-smoke" : arguments[0]);
            Directory.CreateDirectory(temporary); Directory.CreateDirectory(output);
            string originalLogs = LogStore.DirectoryPath;
            LogStore.DirectoryPath = Path.Combine(temporary, "Logs");
            try
            {
                    using (var main = new MainWindow(false, new UserPreferences
                    {
                        NightMode = true,
                        ThemeColor = AppTheme.DefaultAccent,
                        TrayEnabled = false
                    }))
                    {
                        main.ShowInTaskbar = false;
                        main.StartPosition = FormStartPosition.Manual; main.Location = new Point(-20000, -20000); main.Show();
                        Pump(250);
                        Console.WriteLine("Native device DPI: " + main.DeviceDpi + "; client: " + main.ClientSize);
                        foreach (string mode in new[] { "dark", "light", "red" })
                        {
                            AppTheme.SetTheme(mode != "light", mode == "red" ? "#FF0000" : AppTheme.DefaultAccent);
                            AppTheme.Apply(main);
                            foreach (string page in new[] { "概览", "网络诊断", "设置" })
                            {
                                Navigate(main, page); Pump(page == "网络诊断" ? 400 : 0);
                                Capture(main, Path.Combine(output, mode + "-" + page + ".png"));
                                if (page == "概览" || page == "网络诊断") { Size normal = main.Size; main.Size = main.MinimumSize; Pump(50); Capture(main, Path.Combine(output, mode + "-" + page + "-minimum.png")); main.Size = normal; }
                            }
                        }
                        AppTheme.SetTheme(true, "#6750A4");
                        Navigate(main, "概览");
                        int before = GetGuiResources(Process.GetCurrentProcess().Handle, 0);
                        for (int i = 0; i < 12; i++) { Navigate(main, "设置"); Navigate(main, "网络诊断"); Navigate(main, "概览"); }
                        GC.Collect(); GC.WaitForPendingFinalizers(); Pump(250);
                        int after = GetGuiResources(Process.GetCurrentProcess().Handle, 0);
                        var process = Process.GetCurrentProcess(); process.Refresh(); TimeSpan cpu = process.TotalProcessorTime; var watch = Stopwatch.StartNew();
                        double peak=0;TimeSpan previous=cpu;var sampleWatch=Stopwatch.StartNew();long last=0;
                        for(int sample=0;sample<15;sample++){Pump(1000);process.Refresh();long now=sampleWatch.ElapsedMilliseconds;peak=Math.Max(peak,(process.TotalProcessorTime-previous).TotalMilliseconds/Math.Max(1,now-last)*100);previous=process.TotalProcessorTime;last=now;}
                        process.Refresh();
                        Console.WriteLine("Idle sampling: 15 x 1s; peak core-percent="+peak.ToString("F2")+"; working-set MB="+(process.WorkingSet64/1048576.0).ToString("F1")+"; private MB="+(process.PrivateMemorySize64/1048576.0).ToString("F1"));
                        Console.WriteLine("Idle CPU core-percent: " + ((process.TotalProcessorTime - cpu).TotalMilliseconds / watch.ElapsedMilliseconds * 100).ToString("F2"));
                        Console.WriteLine("GDI after 12 settings/network/overview cycles: " + before + " -> " + after);
                        if (after - before > 12 || Motion.ActiveCount != 0) throw new Exception("Visual resource/network invariant failed.");
                        foreach (float scale in new[] { 1.75F, 2F })
                        {
                            using (var settings = new SettingsWindow(false, false, 7, true, "#6750A4", temporary, false))
                            {
                                settings.StartPosition = FormStartPosition.Manual; settings.Location = new Point(-20000, -20000); settings.Show();
                                settings.Scale(new SizeF(scale, scale)); Pump(150);
                                Capture(settings, Path.Combine(output, "settings-geometric-" + (int)(scale * 100) + ".png"));
                            }
                        }
                        Console.WriteLine("Visual captures: " + output);
                    }
                return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
            finally
            {
                LogStore.DirectoryPath = originalLogs; Motion.IsGaming = null; Pump(150);
                try { Directory.Delete(temporary, true); } catch (IOException) { }
            }
        }
    }
}

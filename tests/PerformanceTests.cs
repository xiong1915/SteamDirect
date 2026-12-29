using System;
using System.Collections.Generic;
using System.Collections;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
namespace SteamDirect
{
    internal static class PerformanceTests
    {
        private static int count;
        private const BindingFlags Private=BindingFlags.Instance|BindingFlags.NonPublic;
        private static void Need(bool value,string message){count++;if(!value)throw new Exception(message);}
        private sealed class ResizeForm:DesktopForm{
            internal void BeginDrag(){OnResizeBegin(EventArgs.Empty);}
            internal void EndDrag(){OnResizeEnd(EventArgs.Empty);}
        }
        internal static int Run()
        {
            count=0;string folder=Path.Combine(Path.GetTempPath(),"SteamDirect-perf-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
            try{
                using (var entered = new ManualResetEventSlim())
                using (var release = new ManualResetEventSlim())
                {
                    var output = new System.Text.StringBuilder();
                    int writes = 0;
                    var writer = new OperationLog(error => { throw new IOException(error); }, (logFile, batch) =>
                    {
                        entered.Set();
                        if (!release.Wait(5000)) throw new TimeoutException();
                        writes++;
                        output.Append(batch);
                    });
                    writer.Enqueue(folder, 7, DateTime.Today, "first");
                    Need(entered.Wait(5000), "Background writer did not start");
                    try
                    {
                        for (int i = 0; i < OperationLog.Capacity + 1; i++)
                            writer.Enqueue(folder, 7, DateTime.Today, i.ToString());
                    }
                    finally { release.Set(); }
                    Need(writer.Complete().Wait(5000), "Background writer did not drain");
                    Need(output.ToString().StartsWith("first" + Environment.NewLine + "0" + Environment.NewLine) &&
                        output.ToString().Contains("略过 1 条") && writes <= 10, "Queue order, overflow accounting or batching failed");
                }
                Need(Motion.NextDeadline(100, 10, 99) == 110 && Motion.NextDeadline(100, 10, 135) == 140,
                    "Scheduler duplicated an early frame or replayed missed frames");
                using(var view=new SettingsWindow(true,false,30)){
                    view.SetSaving(true);Need(!view.Enabled,"Settings editable during asynchronous recorder transition");
                    view.SetSaving(false);Need(view.Enabled,"Settings did not recover after save");
                }
                Need(UiStyle.SmallRadius == 6 && UiStyle.ControlRadius == 8 && UiStyle.CardRadius == 12 &&
                    UiStyle.DialogRadius == 14 && UiStyle.NavigationRadius == UiStyle.ControlRadius, "macOS concentric radius tokens changed");
                Need(SteamGameDiscovery.IsCounterStrike("CS2.EXE")&&SteamGameDiscovery.IsCounterStrike("csgo.exe")&&!SteamGameDiscovery.IsCounterStrike("cs2-helper.exe"),"Counter-Strike guard must not rely only on Steam's registry flag");
                using(var form=new ResizeForm{StartPosition=FormStartPosition.Manual,Location=new Point(-24000,-24000),ShowInTaskbar=false,ClientSize=new Size(1000,700)})
                using(var host=new PageHost())using(var overview=new Panel()){
                    form.Controls.Add(host);host.Controls.Add(overview);form.Show();Application.DoEvents();
                    using(var manager=new PageManager(host,overview)){
                        var a=new DesktopForm();var b=new DesktopForm();manager.Navigate("a",()=>a);manager.Navigate("b",()=>b);
                        int hiddenLayouts=0;a.Layout+=(s,e)=>hiddenLayouts++;Rectangle old=a.Bounds;
                        for(int i=0;i<50;i++){host.Size=new Size(700+i,450+i);host.PerformLayout();}
                        Need(a.Bounds==old&&hiddenLayouts==0,"Resizing laid out hidden cached page");
                        Need(b.Bounds==host.PageBounds,"Active page failed to follow host bounds");
                        int layouts=0;form.Layout+=(s,e)=>layouts++;form.BeginDrag();
                        for(int i=0;i<50;i++)
                        {
                            form.ClientSize=new Size(900+i,620+i);
                            if (i % 5 == 0) { Thread.Sleep(45); Application.DoEvents(); }
                        }
                        int beforeEnd=layouts;form.EndDrag();
                        Console.WriteLine("RESIZE burst=50 layouts_during="+beforeEnd+" total="+layouts);
                        Need(beforeEnd==0 && layouts==1,"A corner drag must defer full layout until release");
                        Need(host.Bounds==form.ClientRectangle,"Resize end did not flush final layout");
                        OffscreenGeometry.Resize(form,new Size(3760,2060));Application.DoEvents();Need(form.ClientSize==new Size(3760,2060),"4K fixture was constrained to the physical desktop: "+form.ClientSize);
                        int tallHeight = SystemInformation.MaxWindowTrackSize.Height + 64;
                        OffscreenGeometry.Resize(form, new Size(900, tallHeight));
                        Need(form.ClientSize.Height == tallHeight && b.Bounds == host.PageBounds,
                            "An embedded page must follow the host above the native desktop tracking limit: " +
                            "host=" + host.PageBounds + " page=" + b.Bounds + " client=" + form.ClientSize);
                    }
                }
                return count;
            }finally{Directory.Delete(folder,true);}
        }
    }
}

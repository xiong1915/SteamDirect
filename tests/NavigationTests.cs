using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
namespace SteamDirect
{
    internal static class NavigationTests
    {
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        private static int assertions;
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr handle);
        private static void Need(bool value,string message){assertions++;if(!value)throw new Exception(message);}
        private static object Field(object obj,string name){return obj.GetType().GetField(name,Private).GetValue(obj);}
        private static void Wait(Func<bool> ready){var timer=Stopwatch.StartNew();while(true){Application.DoEvents();if(ready())return;if(timer.ElapsedMilliseconds>10000)throw new TimeoutException("Async navigation fixture");Thread.Sleep(1);}}
        private sealed class TestPage : DesktopForm,IManagedPage
        {
            internal int Enters,Leaves;internal bool FailEnter;internal readonly TextBox Input=new TextBox{Dock=DockStyle.Fill};
            internal TestPage(){Controls.Add(Input);}
            public void EnterPage(){Enters++;if(FailEnter)throw new InvalidOperationException("Injected post-handle preparation failure");}public void LeavePage(){Leaves++;}
        }
        internal static int Run()
        {
            assertions=0;WindowEnvironment.OffscreenTests=true;
            using(var window=new DesktopForm{ShowInTaskbar=false,StartPosition=FormStartPosition.Manual,Location=new Point(-24000,-24000),ClientSize=new Size(1000,700)})
            using(var host=new PageHost())using(var overview=new Panel{Dock=DockStyle.Fill})
            {
                window.Controls.Add(host);host.Controls.Add(overview);window.Show();
                using(var pages=new PageManager(host,overview))
                {
                    int constructions=0;TestPage first=null;
                    pages.Navigate("one",()=>{constructions++;return first=new TestPage();});first.Input.Text="preserved";IntPtr handle=first.Handle;
                    pages.Navigate("two",()=>new TestPage());Need(!first.IsDisposed&&!first.Visible,"Hidden page remains alive");
                    pages.Navigate("one",()=>{throw new Exception("Must reuse page");});
                    Need(first.Handle==handle&&first.Input.Text=="preserved"&&first.Enters==2,"Page identity HWND and state retained");
                    Need(first.Leaves==1&&constructions==1&&pages.CachedCount==2,"Lifecycle and lazy construction");
                    Need(!pages.Navigate("one",()=>null)&&first.Enters==2,"Repeated selected navigation is no-op");
                    for(int i=0;i<100;i++)pages.Navigate(i%2==0?"two":"one",()=>null);
                    Need(first.Handle==handle&&pages.CachedCount==2,"100 switches do not rebuild handles");
                    try{pages.Navigate("failure",()=>{throw new InvalidOperationException("injected");});}catch(InvalidOperationException){}
                    Need(first.Visible&&host.Visible,"Failed preparation retains old page and host visibility");
                    TestPage failure=new TestPage{FailEnter=true};try{pages.Navigate("late-failure",()=>failure);}catch(InvalidOperationException){}
                    Need(failure.IsDisposed&&first.Visible&&pages.CachedCount==2,"Post-handle failure disposes prepared page and preserves old page");
                    pages.Navigate("概览",()=>null);Need(overview.Visible&&!first.Visible,"Overview is reused");
                    using(new RedrawBatch(first)){first.Input.Text="hidden update";}Need(!IsWindowVisible(first.Handle),"Updating cached hidden page must not show its HWND");
                    try{using(new RedrawBatch(host)){throw new InvalidOperationException("injected drawing failure");}}catch(InvalidOperationException){}
                    Need(IsWindowVisible(host.Handle),"Drawing failure restores native host visibility");
                }
            }
                using(var settings=new SettingsWindow(true,false,7)){
                    var preferences=new UserPreferences{ThemeColor="#FF0000",NightMode=true,TrayEnabled=false,RetentionDays=30,ReduceMotion=true,WindowDiagnostics=true,LogDirectory=Path.GetTempPath()};settings.Synchronize=()=>settings.Reload(preferences,true);
                    settings.EnterPage();Need(settings.ThemeColor=="#FF0000"&&settings.NightMode&&!settings.TrayEnabled&&settings.RetentionDays==30&&settings.AutoStart&&settings.DiagnosticsEnabled,"Cached settings reload current configuration");
                }
                int calls=0;using(var gate=new ManualResetEventSlim())using(var started=new ManualResetEventSlim())
                using(var network=new NetworkWindow(_=>{},(server,update,log,token)=>{Interlocked.Increment(ref calls);started.Set();gate.Wait(token);return new NetworkEvidence();})){
                    network.StartPosition=FormStartPosition.Manual;network.Location=new Point(-24000,-24000);network.ShowInTaskbar=false;network.Show();
                    var method=typeof(NetworkWindow).GetMethod("RunAsync",Private);Task run=(Task)method.Invoke(network,null);Wait(()=>started.IsSet);network.LeavePage();network.EnterPage();Task duplicate=(Task)method.Invoke(network,null);
                    Need(calls==1&&duplicate.IsCompleted&&!run.IsCompleted,"Navigation preserves one bounded diagnostic without duplication");
                    network.Dispose();Wait(()=>run.IsCompleted);Need(run.Status==TaskStatus.RanToCompletion,"Disposal cancels diagnostic safely");
                }
            return assertions;
        }
    }
}

using System;
using System.Drawing;
using System.Windows.Forms;
using System.Reflection;
using System.Collections.Generic;
namespace SteamDirect {
 internal static class UIRegressionTests {
  private sealed class ButtonInputProbe : RoundedButton
  {
   internal void SimulatePress() { OnMouseDown(new MouseEventArgs(MouseButtons.Left, 1, 2, 2, 0)); }
   internal void SimulatePointer(int x) { OnMouseMove(new MouseEventArgs(MouseButtons.Left, 0, x, 2, 0)); }
   internal void SimulateCaptureLoss() { OnMouseCaptureChanged(EventArgs.Empty); }
   internal void SimulateSpace(bool down)
   {
    var args = new KeyEventArgs(Keys.Space);
    if (down) OnKeyDown(args);
    else OnKeyUp(args);
   }
  }
  private static int checks;
  private static void Check(bool ok,string message){if(!ok)throw new Exception(message);checks++;}
  [STAThread] internal static int Run(){
   double velocity, reversedVelocity;
   double position = Motion.SampleSpring(0, 1, 0, 36, .04, out velocity);
   double reversed = Motion.SampleSpring(position, 0, velocity, 36, 0, out reversedVelocity);
   Check(position > 0 && position < 1 && velocity > 0 && reversed == position &&
    Math.Abs(reversedVelocity - velocity) < .00001, "Spring reversal must preserve instantaneous position and velocity.");
   double stopping = Motion.SampleSpring(position, 0, velocity, 36, .3, out reversedVelocity);
   Check(Math.Abs(stopping) < .001 && Math.Abs(reversedVelocity) < .05, "Critical damping must settle after reversal.");
   WindowEnvironment.OffscreenTests=true; Motion.Reduced=true;
   using(var form=new DesktopForm { StartPosition=FormStartPosition.Manual, Location=new Point(-20000,-20000), ShowInTaskbar=false }) using(var control=new Panel()) {
    form.Controls.Add(control); form.Show(); Application.DoEvents();
    using(var value=new Motion.Value(control,0F)) {
     foreach (int hz in new[] { 60, 160, 180 })
      Check(Math.Abs(Motion.FramePeriodTicks(hz) * hz / System.Diagnostics.Stopwatch.Frequency - 1) < .000001,
       "Motion scheduler must preserve fractional refresh intervals.");
     value.To(1F,180); Check(value.Current==1F&&Motion.ActiveCount==0,"Reduced motion must settle without scheduler.");
     Motion.Reduced=false; Motion.IsGaming=()=>true; value.To(0F,180);
     Check(value.Current==0F&&Motion.ActiveCount==0,"Gaming must settle immediately.");
     Motion.IsGaming=()=>false; bool allowed=Motion.Allowed; value.To(1F,180); Check(Motion.ActiveCount==(allowed?1:0),"Visible animation respects system motion preference.");
     if (allowed)
     {
      typeof(Motion.Value).GetField("started", BindingFlags.NonPublic | BindingFlags.Instance)
       .SetValue(value, System.Diagnostics.Stopwatch.GetTimestamp() - System.Diagnostics.Stopwatch.Frequency / 10);
      value.To(0F,180);
      Check(value.Current > .8F && value.Current <= 1F && Motion.ActiveCount == 1,
       "Reversing between frames must interpolate from the elapsed position.");
      value.To(1F,180);
     }
     control.Hide(); Check(value.Current==1F&&Motion.ActiveCount==0,"Hidden owner completes and releases motion.");
     control.Show(); value.To(0F,180); value.To(.25F,180); WindowEnvironment.OffscreenTests=true; Motion.Reduced=true;
     Check(value.Current==.25F && Motion.ActiveCount==0,"Retarget settles at latest semantic state.");
     Motion.Reduced=false; value.To(0F,180); control.Dispose(); Check(Motion.ActiveCount==0,"Disposed owner releases motion.");
    }
   }
   using (var popupHost = new DesktopForm { StartPosition = FormStartPosition.Manual,
    Location = new Point(-22000, -22000), ShowInTaskbar = false })
   using (var combo = new DarkComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 180 })
   {
    popupHost.Controls.Add(combo);
    combo.Items.AddRange(new object[] { "全部", "当前配置", "其他配置" });
    combo.SelectedIndex = 1;
    AppTheme.Apply(popupHost);
    popupHost.Show();
    IntPtr originalHandle = combo.Handle;
    for (int n = 0; n < 8; n++)
    {
     combo.DroppedDown = true;
     Check(combo.DroppedDown, "Native list must open when its face uses buffered drawing.");
     combo.Update();
     combo.DroppedDown = false;
    }
    using (var bitmap = new Bitmap(combo.Width, combo.Height))
     combo.DrawToBitmap(bitmap, combo.ClientRectangle);
    Check(combo.Handle == originalHandle && combo.SelectedIndex == 1 &&
     combo.ItemHeight >= TextRenderer.MeasureText(combo.Text, combo.Font).Height,
     "Popup cycles must preserve the native handle, selection and readable row height.");
   }
   Motion.Reduced = true;
   using (var button = new ButtonInputProbe())
   {
    var interaction = (Motion.Value)typeof(RoundedButton)
     .GetField("interaction", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(button);
    button.SimulatePress();
    Check(interaction.Current == 1F, "Pointer press should be immediate.");
    button.SimulatePointer(-1);
    Check(interaction.Current == 0F, "Dragging out must release the pressed appearance.");
    button.SimulatePointer(2);
    Check(interaction.Current == 1F, "Dragging back in must restore the pressed appearance.");
    button.SimulateCaptureLoss();
    Check(interaction.Current == .55F, "Losing capture must clear pointer press.");
    button.SimulateSpace(true);
    button.SimulatePointer(-1);
    Check(interaction.Current == 1F, "Moving the pointer away must preserve a held Space key.");
    button.SimulateSpace(false);
    Check(interaction.Current == 0F, "Releasing Space must clear keyboard press.");
   }
   Motion.Reduced = false;
   foreach(bool dark in new[]{false,true}) foreach(string color in new[]{"#6750A4","#FF0000","#FFFFFF","#000000"}) {
    AppTheme.SetTheme(dark,color);
    Check(AppTheme.Contrast(AppTheme.Text(AppTheme.Accent),AppTheme.Background(AppTheme.Surface))>=4.5,"Accent text contrast.");
    Check(AppTheme.Contrast(AppTheme.AccentForeground,AppTheme.Background(AppTheme.Accent))>=4.5,"Primary button contrast.");
   }
   AppTheme.SetTheme(true, AppTheme.DefaultAccent);
   Check(AppTheme.ColorCode(AppTheme.Background(AppTheme.Page)) == "#101216" &&
       AppTheme.ColorCode(AppTheme.Background(AppTheme.Rail)) == "#15191F" &&
       AppTheme.ColorCode(AppTheme.Background(AppTheme.Surface)) == "#1A1F27" &&
       AppTheme.ColorCode(AppTheme.Background(AppTheme.ElevatedSurface)) == "#222832" &&
       AppTheme.ColorCode(AppTheme.Background(AppTheme.Pill)) == "#303640" &&
       AppTheme.ColorCode(AppTheme.Edge) == "#303640" &&
       AppTheme.ColorCode(AppTheme.Divider) == "#262C35" &&
       AppTheme.ColorCode(AppTheme.Focus) == "#A5ABB4", "Neutral dark surface and focus tokens.");
   Check(AppTheme.ColorCode(AppTheme.Text(AppTheme.Ink)) == "#F3F4F6" &&
       AppTheme.ColorCode(AppTheme.Text(AppTheme.Muted)) == "#A5ABB4" &&
       AppTheme.ColorCode(AppTheme.Text(AppTheme.Error)) == "#D96B6B" &&
       AppTheme.ColorCode(AppTheme.Text(AppTheme.Warning)) == "#D9A441" &&
       AppTheme.ColorCode(AppTheme.Text(AppTheme.Success)) == "#4CAF79", "Neutral dark text and state tokens.");
   AppTheme.SetTheme(true, "#6750A4");
   Check(AppTheme.ColorCode(AppTheme.Background(AppTheme.Accent)) == "#D1D5DB" &&
       AppTheme.Focus.R == AppTheme.Focus.G && AppTheme.Focus.G == AppTheme.Focus.B,
       "Saved legacy colors keep a neutral action and keyboard focus.");
   Check(UiStyle.LeadTitle.SizeInPoints == 21 && UiStyle.PageTitle.SizeInPoints == 18 &&
       UiStyle.SectionTitle.SizeInPoints == 13.5F && UiStyle.Body.SizeInPoints == 10.5F &&
       UiStyle.Caption.SizeInPoints == 9, "Fluent typography must use logical pixels at 96 DPI.");
   WindowEnvironment.OffscreenTests=true; Motion.Reduced=true;
   Motion.IsGaming=null; Motion.Reduced=false; return checks;
  }
  [STAThread] private static int Main(){try{Console.WriteLine("UI regression tests: "+Run()+" passed");return 0;}catch(Exception ex){Console.Error.WriteLine(ex);return 1;}}
 }
}

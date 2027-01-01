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
   Check(AppTheme.ColorCode(AppTheme.Background(AppTheme.Page)) == "#141416" &&
       AppTheme.ColorCode(AppTheme.Background(AppTheme.Rail)) == "#1E1E20" &&
       AppTheme.ColorCode(AppTheme.Background(AppTheme.Surface)) == "#222225" &&
       AppTheme.ColorCode(AppTheme.Background(AppTheme.ElevatedSurface)) == "#28282C" &&
       AppTheme.ColorCode(AppTheme.Background(AppTheme.InputSurface)) == "#1A1A1D" &&
       AppTheme.ColorCode(AppTheme.Edge) == "#323235" &&
       AppTheme.ColorCode(AppTheme.Divider) == "#2D2D31", "macOS Sequoia dark surface tokens.");
   Check(AppTheme.ColorCode(AppTheme.Text(AppTheme.Ink)) == "#F5F5F7" &&
       AppTheme.ColorCode(AppTheme.Text(AppTheme.Muted)) == "#98989D" &&
       AppTheme.ColorCode(AppTheme.Background(AppTheme.Accent)) == "#0071E3" &&
       AppTheme.Contrast(AppTheme.AccentForeground, AppTheme.Background(AppTheme.Accent)) >= 4.5 &&
       AppTheme.Contrast(AppTheme.Text(AppTheme.Error), AppTheme.Background(AppTheme.Surface)) >= 4.5 &&
       AppTheme.Contrast(AppTheme.Text(AppTheme.Warning), AppTheme.Background(AppTheme.Surface)) >= 4.5 &&
       AppTheme.Contrast(AppTheme.Text(AppTheme.Success), AppTheme.Background(AppTheme.Surface)) >= 4.5,
       "macOS Sequoia dark text, Apple Blue button contrast, and semantic state tokens.");
   AppTheme.SetTheme(false, AppTheme.DefaultAccent);
   Check(AppTheme.ColorCode(AppTheme.Background(AppTheme.Page)) == "#F5F5F7" &&
       AppTheme.ColorCode(AppTheme.Background(AppTheme.Rail)) == "#EFEFF4" &&
       AppTheme.ColorCode(AppTheme.Background(AppTheme.Accent)) == "#0071E3" &&
       AppTheme.ColorCode(AppTheme.Text(AppTheme.Ink)) == "#1D1D1F" &&
       AppTheme.Contrast(AppTheme.PrimaryHover, AppTheme.Background(AppTheme.Page)) >= 2.5 &&
       AppTheme.Contrast(AppTheme.AccentForeground, AppTheme.PrimaryHover) >= 4.5,
       "macOS Sequoia light tokens and high-contrast primary hover.");
   foreach (string testColor in new[] { "#B8F3CE", "#6750A4", "#FF0000", "#FFFFFF", "#000000", "#30D158" })
   {
       AppTheme.SetTheme(true, testColor);
       Check(AppTheme.Contrast(AppTheme.AccentForeground, AppTheme.Background(AppTheme.Accent)) >= 4.5 &&
           AppTheme.Contrast(AppTheme.Text(AppTheme.Accent), AppTheme.Background(AppTheme.Surface)) >= 4.5,
           "Auto WCAG contrast engine must keep >= 4.5 for " + testColor);
   }
   AppTheme.SetTheme(true, AppTheme.DefaultAccent);
   using (var settings = new SettingsWindow(true, false, 7, true, AppTheme.DefaultAccent))
   {
    Check(AppTheme.AccentPresets.Length == 6, "Settings must expose 6 macOS preset accent dots.");
    var daysField = (NumericUpDown)typeof(SettingsWindow).GetField("days", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(settings);
    Check(daysField is DarkNumericUpDown, "Settings retention input must use themed DarkNumericUpDown.");
    settings.ShowInTaskbar = false;
    settings.StartPosition = FormStartPosition.Manual;
    settings.Location = new Point(-20000, -20000);
    settings.Show();
    Application.DoEvents();
    RoundedButton logsToggle = null;
    RoundedButton cleanupButton = null;
    var pending = new Stack<Control>();
    pending.Push(settings);
    while (pending.Count > 0)
    {
     var node = pending.Pop();
     var rb = node as RoundedButton;
     if (rb != null && rb.AccessibleName == "日志与诊断") logsToggle = rb;
     if (rb != null && rb.Text == "清理过期日志") cleanupButton = rb;
     foreach (Control child in node.Controls) pending.Push(child);
    }
    Check(logsToggle != null && cleanupButton != null, "Settings must include disclosure and cleanup controls.");
    logsToggle.PerformClick();
    Application.DoEvents();
    Check(TextRenderer.MeasureText(cleanupButton.Text, cleanupButton.Font, Size.Empty, RoundedButton.CaptionFlags).Width <= cleanupButton.CaptionBounds.Width,
        "Cleanup button caption must not be clipped after expanding logs section.");
    logsToggle.PerformClick();
    settings.Hide();
    settings.ShowSaved();
    var feedback = (Label)typeof(SettingsWindow).GetField("feedback", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(settings);
    Check(feedback.Text == "设置已保存" && feedback.ForeColor.ToArgb() == AppTheme.Text(AppTheme.Success).ToArgb(),
        "ShowSaved displays success color.");
    var nightToggle = (CheckBox)typeof(SettingsWindow).GetField("night", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(settings);
    nightToggle.Checked = false;
    Check(feedback.Text.Length == 0, "Editing a setting clears stale saved feedback.");
    var colorInput = (TextBox)typeof(SettingsWindow).GetField("colorCode", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(settings);
    colorInput.Text = "bad";
    Check(!settings.ValidateThemeColor() && feedback.ForeColor.ToArgb() == AppTheme.Text(AppTheme.Error).ToArgb(),
        "Invalid color sets error feedback color.");
    settings.Reload(new UserPreferences { ThemeColor = "#30D158", NightMode = true, RetentionDays = 14 }, false);
    var preview = (Color)typeof(SettingsWindow).GetField("selectedColor", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(settings);
    Check(AppTheme.ColorCode(preview) == "#30D158" && feedback.Text.Length == 0,
        "Reload synchronizes color preview and clears feedback.");
   }
   using (var network = new NetworkWindow(msg => { }))
   {
    var progressBar = (ProgressBar)typeof(NetworkWindow).GetField("progressBar", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(network);
    Check(!progressBar.Visible, "Network diagnostics progress bar must stay hidden when idle.");
    var conclusionBox = (TextBox)typeof(NetworkWindow).GetField("conclusion", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(network);
    network.ShowInTaskbar = false;
    network.StartPosition = FormStartPosition.Manual;
    network.Location = new Point(-20000, -20000);
    network.Show();
    Application.DoEvents();
    int beforeHeight = conclusionBox.Height;
    conclusionBox.Text = "1. 本地网络接口可达，DNS 解析正常。\r\n2. 检测到系统代理未开启，直连路由无劫持。\r\n3. Steam 服务节点 TCP 连接正常，延迟约 48ms。\r\n4. CS2 进程当前未运行，跳过对局内抓包诊断。\r\n5. 若仍出现连接超时，请检查路由器 NAT 与防火墙规则。";
    Application.DoEvents();
    Check(conclusionBox.Height > beforeHeight, "Network diagnostics conclusion box must auto-grow for multi-line Chinese text.");
    network.Hide();
    var states = (Label[])typeof(NetworkWindow).GetField("states", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(network);
    var badges = (StatusBadge[])typeof(NetworkWindow).GetField("badges", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(network);
    AppTheme.SetForeground(states[0], AppTheme.Success);
    states[0].Text = "检测中";
    typeof(NetworkWindow).GetMethod("MarkIncomplete", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(network, new object[] { "已取消" });
    Check(states[0].Text == "已取消" && badges[0].BadgeText == "已取消" && states[0].ForeColor.ToArgb() == AppTheme.Text(AppTheme.Muted).ToArgb(),
        "MarkIncomplete resets stale semantic foreground color and badge text.");
   }
   using (var bar = new DarkScrollBar())
   {
    bar.EnableContentHover();
    bar.SetRange(100, 20, 0);
    bar.SetContentHover(true);
   }
   Check(Motion.ActiveCount == 0, "Disposing DarkScrollBar releases its motion subscriptions.");
   using (var toggle = new ToggleSwitch())
   {
       toggle.SetCheckedImmediate(true);
       Check(toggle.Checked && Motion.ActiveCount == 0, "ToggleSwitch.SetCheckedImmediate must not schedule motion.");
       toggle.SetCheckedImmediate(false);
       Check(!toggle.Checked && Motion.ActiveCount == 0, "ToggleSwitch.SetCheckedImmediate(false) must leave zero active motion.");
   }
   using (var navProbe = new RoundedButton { Icon = UiIcon.Settings, IconOnly = true, SidebarProgress = 1F, Text = "设置", Size = new Size(44, 34) })
   {
       using (var bmp = new Bitmap(44, 34))
           navProbe.DrawToBitmap(bmp, new Rectangle(0, 0, 44, 34));
       Check(navProbe.SidebarProgress == 1F && navProbe.IconOnly, "Collapsed navigation button retains clean state.");
   }
   Check(Motion.ActiveCount == 0, "Disposing collapsed RoundedButton releases its motion subscriptions.");
   Button disclosureProbe;
   using (var row = UiStyle.CreateDisclosure("测试折叠", UiIcon.Steps, out disclosureProbe))
   {
       Check(!disclosureProbe.Text.Contains("+") && !disclosureProbe.Text.Contains("−") &&
           ((RoundedButton)disclosureProbe).ShowChevron, "Disclosure rows must use rotating chevron without bare + character.");
   }
   Check(UiStyle.LeadTitle.SizeInPoints == 18 && UiStyle.PageTitle.SizeInPoints == 16.5F &&
       UiStyle.SectionTitle.SizeInPoints == 11.25F && UiStyle.Body.SizeInPoints == 9.75F &&
       UiStyle.Caption.SizeInPoints == 9, "macOS Sequoia typography scale must match 24/22/15/13/12px at 96 DPI.");
   WindowEnvironment.OffscreenTests=true; Motion.Reduced=true;
   Motion.IsGaming=null; Motion.Reduced=false; return checks;
  }
  [STAThread] private static int Main(){try{Console.WriteLine("UI regression tests: "+Run()+" passed");return 0;}catch(Exception ex){Console.Error.WriteLine(ex);return 1;}}
 }
}

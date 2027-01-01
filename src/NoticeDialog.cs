using System;
using System.Drawing;
using System.Windows.Forms;

namespace SteamDirect
{
    internal static class NoticeDialog
    {
        internal static DialogResult Show(IWin32Window owner, string message, string title,
            MessageBoxButtons buttons = MessageBoxButtons.OK, MessageBoxIcon icon = MessageBoxIcon.None,
            string confirmText = null, string cancelText = null)
        {
            if (buttons != MessageBoxButtons.OK && buttons != MessageBoxButtons.YesNo && buttons != MessageBoxButtons.OKCancel) return MessageBox.Show(owner, message, title, buttons, icon);
            using (var window = new Form())
            {
                window.SuspendLayout();
                window.Text = title;
                window.AccessibleDescription = icon == MessageBoxIcon.Warning ? "需要处理的提示" : title;
                window.AutoScaleDimensions = new SizeF(96, 96);
                window.AutoScaleMode = AutoScaleMode.Dpi;
                window.Font = UiStyle.Body;
                window.BackColor = AppTheme.Surface;
                window.ForeColor = AppTheme.Ink;
                window.FormBorderStyle = FormBorderStyle.FixedDialog;
                window.MaximizeBox = window.MinimizeBox = false;
                window.ShowInTaskbar = false;
                window.StartPosition = FormStartPosition.CenterParent;
                window.ClientSize = new Size(480, 320);
                var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(UiStyle.Space24),
                    ColumnCount = 1, RowCount = 3 };
                layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, UiStyle.Space40));
                layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, UiStyle.Space48));
                layout.Controls.Add(new UiStyle.PageTitleLabel { Text = title, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
                    Font = UiStyle.SectionTitle, AutoEllipsis = true,
                    ForeColor = icon == MessageBoxIcon.Error ? AppTheme.Error :
                        icon == MessageBoxIcon.Warning ? AppTheme.Warning : AppTheme.Ink }, 0, 0);
                var card = UiStyle.Card(true);
                card.BackColor = AppTheme.InputSurface;
                card.CornerRadius = UiStyle.CardRadius;
                card.Margin = new Padding(0, UiStyle.Space8, 0, UiStyle.Space12);
                var body = new TextBox { Text = message, TabStop = false };
                UiStyle.ReadOnlyText(body, title + "提示内容");
                body.BackColor = AppTheme.InputSurface;
                card.Controls.Add(new NativeScrollFrame(body, true) { BackColor = AppTheme.InputSurface });
                layout.Controls.Add(card, 0, 1);
                string defaultCancel = buttons == MessageBoxButtons.OK ? "知道了" : "取消";
                string resolvedCancel = string.IsNullOrEmpty(cancelText) ? defaultCancel : cancelText;
                int cancelWidth = Math.Max(112, resolvedCancel.Length * 18 + 36);
                var close = new RoundedButton { Text = resolvedCancel, DialogResult = buttons == MessageBoxButtons.OK ? DialogResult.OK : buttons == MessageBoxButtons.YesNo ? DialogResult.No : DialogResult.Cancel,
                    Dock = DockStyle.Right, Width = cancelWidth, Height = UiStyle.ButtonHeight, Margin = new Padding(0, UiStyle.Space4, 0, UiStyle.Space4) };
                AppTheme.ActionButton(close, buttons == MessageBoxButtons.OK);
                var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
                actions.Controls.Add(close);
                if (buttons != MessageBoxButtons.OK)
                {
                    string resolvedConfirm = string.IsNullOrEmpty(confirmText) ? "确认" : confirmText;
                    int confirmWidth = Math.Max(120, resolvedConfirm.Length * 18 + 36);
                    var yes = new RoundedButton { Text = resolvedConfirm, DialogResult = buttons == MessageBoxButtons.YesNo ? DialogResult.Yes : DialogResult.OK,
                        Width = confirmWidth, Height = UiStyle.ButtonHeight, Margin = new Padding(0, UiStyle.Space4, UiStyle.Space8, UiStyle.Space4) };
                    AppTheme.ActionButton(yes, true);
                    actions.Controls.Add(yes);
                }
                layout.Controls.Add(actions, 0, 2);
                window.CancelButton = close;
                if (buttons == MessageBoxButtons.OK) window.AcceptButton = close;
                window.Controls.Add(layout);
                AppTheme.Apply(window);
                window.ResumeLayout(true);
                var control = owner as Control;
                return window.ShowDialog(control == null ? owner : control.TopLevelControl);
            }
        }
    }
}

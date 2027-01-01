using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Net.NetworkInformation;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace SteamDirect
{
    internal sealed class OverviewStatus : TableLayoutPanel
    {
        private readonly RoundedPanel[] cards = new RoundedPanel[3];
        private readonly Label[] values = new Label[3];
        private readonly StatusDot[] dots = new StatusDot[3];
        private readonly string[] lastSnapshot = new string[3];
        private readonly FluentTooltip hints = new FluentTooltip();
        private bool reading;
        private int lastRefreshTick;
        private bool hasRefreshed;

        private sealed class StatusDot : Control
        {
            private Color color = AppTheme.Subtle;
            internal Color DotColor
            {
                get { return color; }
                set
                {
                    if (color.ToArgb() == value.ToArgb()) return;
                    color = value;
                    Invalidate();
                }
            }
            internal StatusDot()
            {
                DoubleBuffered = true;
                TabStop = false;
                Margin = Padding.Empty;
                Dock = DockStyle.Fill;
            }
            protected override void OnPaint(PaintEventArgs e)
            {
                Color bg = UiStyle.ParentSurface(this);
                e.Graphics.Clear(bg);
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                int halo = UiStyle.Scale(this, 13);
                int size = UiStyle.Scale(this, 7);
                Color haloColor = AppTheme.BlendColor(bg, color, AppTheme.IsDark ? .26 : .18);
                using (var haloBrush = new SolidBrush(haloColor))
                    e.Graphics.FillEllipse(haloBrush, (Width - halo) / 2F, (Height - halo) / 2F, halo, halo);
                using (var brush = new SolidBrush(color))
                    e.Graphics.FillEllipse(brush, (Width - size) / 2F, (Height - size) / 2F, size, size);
            }
        }

        internal OverviewStatus()
        {
            ColumnCount = values.Length;
            RowCount = 1;
            Dock = DockStyle.Fill;
            Margin = Padding.Empty;
            RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            string[] titles = { "Windows 代理", "Steam 客户端", "网络接口" };
            string[] tips = { "当前用户 WinINet 系统代理状态", "本机 Steam 客户端进程状态", "当前系统可用网络接口状态" };
            UiIcon[] icons = { UiIcon.ProxyRoute, UiIcon.Gamepad, UiIcon.WifiSignal };

            for (int i = 0; i < values.Length; i++)
            {
                int index = i;
                ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F / values.Length));
                var card = UiStyle.Card(true);
                card.Padding = new Padding(UiStyle.Space16, UiStyle.Space12, UiStyle.Space16, UiStyle.Space12);
                card.Margin = new Padding(0, 0, i == values.Length - 1 ? 0 : UiStyle.Space12, 0);
                card.EnableHoverLift = true;
                cards[i] = card;

                var grid = UiStyle.Grid(3, 2);
                grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, UiStyle.Space24));
                grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, UiStyle.Space20));
                grid.RowStyles.Add(new RowStyle(SizeType.Absolute, UiStyle.Space20));
                grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

                var iconBox = new PictureBox { Dock = DockStyle.Fill, Margin = Padding.Empty, TabStop = false };
                UiIcon iconKind = icons[i];
                iconBox.Paint += (sender, args) =>
                {
                    int s = UiStyle.Scale(iconBox, 16);
                    UiStyle.DrawIcon(args.Graphics, iconKind,
                        new RectangleF(0, (iconBox.Height - s) / 2F, s, s), AppTheme.Text(AppTheme.Muted));
                };
                var titleLabel = new Label
                {
                    Text = titles[i],
                    Dock = DockStyle.Fill,
                    Margin = Padding.Empty,
                    Font = UiStyle.Caption,
                    ForeColor = AppTheme.Muted,
                    TextAlign = ContentAlignment.MiddleLeft,
                    AutoEllipsis = true
                };
                dots[i] = new StatusDot { DotColor = AppTheme.Text(AppTheme.Subtle) };

                values[i] = new Label
                {
                    Text = "未检查",
                    Dock = DockStyle.Fill,
                    Margin = new Padding(0, UiStyle.Space4, 0, 0),
                    Font = UiStyle.SectionTitle,
                    ForeColor = AppTheme.Ink,
                    TextAlign = ContentAlignment.MiddleLeft,
                    AutoEllipsis = true,
                    AccessibleName = titles[i] + "状态"
                };

                grid.Controls.Add(iconBox, 0, 0);
                grid.Controls.Add(titleLabel, 1, 0);
                grid.Controls.Add(dots[i], 2, 0);
                grid.Controls.Add(values[i], 0, 1);
                grid.SetColumnSpan(values[i], 3);

                card.Controls.Add(grid);
                hints.SetToolTip(card, tips[index]);
                hints.SetToolTip(titleLabel, tips[index]);
                hints.SetToolTip(values[index], tips[index]);
                Controls.Add(card, i, 0);
            }
        }

        internal async void RequestRefresh(bool allowHidden = false, bool force = false)
        {
            if (reading || WindowEnvironment.OffscreenTests || (!allowHidden && (!Visible || !IsHandleCreated))) return;
            int now = Environment.TickCount;
            if (!force && hasRefreshed && unchecked((uint)(now - lastRefreshTick)) < 1500) return;
            reading = true;
            hasRefreshed = true;
            lastRefreshTick = now;
            try
            {
                var snapshot = await Task.Run(() => new[]
                {
                    Observe(ProxySettings.ObserveWindowsProxy),
                    Observe(() =>
                    {
                        var steam = Process.GetProcessesByName("steam");
                        try { return steam.Length == 0 ? "未运行" : "运行中"; }
                        finally { foreach (var process in steam) process.Dispose(); }
                    }),
                    Observe(() => NetworkInterface.GetIsNetworkAvailable() ? "可用" : "无可用接口")
                }).ConfigureAwait(false);
                if (IsDisposed || Disposing || !IsHandleCreated) return;
                BeginInvoke((Action)(() =>
                {
                    if (IsDisposed || Disposing) return;
                    for (int i = 0; i < values.Length; i++)
                    {
                        string text = snapshot[i];
                        if (string.Equals(lastSnapshot[i], text, StringComparison.Ordinal)) continue;
                        lastSnapshot[i] = text;
                        values[i].Text = text;
                        bool warn = text == "代理已配置" || text == "已启用自动检测" || text == "无可用接口";
                        bool ok = text == "运行中" || text == "可用";
                        Color dotSemantic = warn ? AppTheme.Warning : ok ? AppTheme.Success : AppTheme.Subtle;
                        AppTheme.SetForeground(values[i], warn ? AppTheme.Warning : AppTheme.Ink);
                        dots[i].DotColor = AppTheme.Text(dotSemantic);
                        hints.SetToolTip(values[i], text);
                    }
                }));
            }
            catch (InvalidOperationException) { /* The window closed before delivery. */ }
            finally { reading = false; }
        }

        private static string Observe(Func<string> read)
        {
            try { return read(); }
            catch (Exception) { return "未知"; }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) hints.Dispose();
            base.Dispose(disposing);
        }
    }
}

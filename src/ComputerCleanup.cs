using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32.SafeHandles;

namespace SteamDirect
{
    internal sealed class TempCleanupResult
    {
        internal long Bytes;
        internal int Files, Scanned, Candidates, Recent, Protected, ScanSkipped, DeleteSkipped;
        internal bool Limited;
        internal readonly List<CleanupCandidate> Items = new List<CleanupCandidate>();

        internal string SizeText
        {
            get
            {
                if (Bytes < 1024) return Bytes + " B";
                if (Bytes < 1048576) return (Bytes / 1024.0).ToString("0.0") + " KiB";
                return (Bytes / 1048576.0).ToString("0.0") + " MiB";
            }
        }

        internal string Describe()
        {
            string message;
            if (Files > 0) message = "已清理 " + Files + " 个过期临时文件，共 " + SizeText;
            else if (Candidates > 0) message = "找到 " + Candidates + " 个过期临时文件，均未能删除";
            else message = "未找到符合条件的过期临时文件";

            if (Limited) message += "（本次扫描已达上限）";
            int skipped = ScanSkipped + DeleteSkipped + Protected;
            if (skipped > 0) message += "，跳过 " + skipped + " 项";
            return message + "。";
        }

        internal string Details()
        {
            return "已检查 " + Scanned + " 个文件。符合清理规则 " + Candidates + " 个，7 天内有创建、修改或访问 " + Recent +
                " 个，受保护 " + Protected + " 个，扫描跳过 " + ScanSkipped + " 项，删除失败或文件已变化 " + DeleteSkipped + " 个。";
        }
    }
    internal sealed class CleanupCandidate
    {
        internal string Path;
        internal long Length;
        internal uint Volume, IndexHigh, IndexLow;
        internal DateTime Created, Accessed, Written;
    }
    internal static class ComputerStatus
    {
        [StructLayout(LayoutKind.Sequential)] private struct MemoryStatus
        {
            internal uint Length, Load;
            internal ulong Total, Available, TotalPageFile, AvailablePageFile, TotalVirtual, AvailableVirtual, Extended;
        }
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
        internal static uint MemoryPercent()
        {
            var status = new MemoryStatus { Length = (uint)Marshal.SizeOf(typeof(MemoryStatus)) };
            if (!GlobalMemoryStatusEx(ref status)) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            return status.Load;
        }
    }
    internal sealed class TempCleaner
    {
        private static int cleaning;
        [StructLayout(LayoutKind.Sequential)] private struct FileInformation
        {
            internal uint Attributes;
            internal System.Runtime.InteropServices.ComTypes.FILETIME Created, Accessed, Written;
            internal uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
        }
        [StructLayout(LayoutKind.Sequential)] private struct Disposition { internal byte Delete; }
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileInformation information);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int informationClass, ref Disposition information, uint size);
        private const uint ProtectedAttributes = 0x400 | 0x10 | 0x1 | 0x2 | 0x4 | 0x1000;
        private readonly string ownedTemp;
        internal TempCleaner(string localAppData = null)
        {
            var local = localAppData ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!Path.IsPathRooted(local)) throw new InvalidOperationException("无法确定本机应用数据目录。");
            ownedTemp = Path.GetFullPath(Path.Combine(local, "Temp", "SteamDirect"));
        }

        private bool IsAllowedCandidate(string path)
        {
            return FilePathSafety.IsInside(ownedTemp, path) && EligibleName(path);
        }
        private static bool EligibleName(string path)
        {
            string extension = Path.GetExtension(path);
            return string.Equals(extension, ".tmp", StringComparison.OrdinalIgnoreCase) || string.Equals(extension, ".temp", StringComparison.OrdinalIgnoreCase) || string.Equals(extension, ".cache", StringComparison.OrdinalIgnoreCase);
        }
        private static DateTime FileTime(System.Runtime.InteropServices.ComTypes.FILETIME time)
        { return DateTime.FromFileTimeUtc(((long)time.dwHighDateTime << 32) | (uint)time.dwLowDateTime); }
        private bool DeleteEligible(CleanupCandidate candidate, DateTime cutoff, out long bytes)
        {
            bytes = 0;
            string path = candidate.Path;
            if (!IsAllowedCandidate(path) || !FilePathSafety.NoReparseAncestors(path)) return false;
            // Request deletion rights and exclusive ownership, but do not mark for deletion until all checks pass.
            using (var handle = CreateFile(path, 0x10080, 0, IntPtr.Zero, 3, 0x200000, IntPtr.Zero))
            {
                if (handle.IsInvalid) return false;
                FileInformation info;
                if (!GetFileInformationByHandle(handle, out info) || info.Links != 1 || (info.Attributes & ProtectedAttributes) != 0) return false;
                long lengthOnDisk = ((long)info.SizeHigh << 32) | info.SizeLow;
                if (candidate.Volume != info.Volume || candidate.IndexHigh != info.IndexHigh || candidate.IndexLow != info.IndexLow ||
                    candidate.Length != lengthOnDisk || candidate.Created != FileTime(info.Created) ||
                    candidate.Written != FileTime(info.Written) || candidate.Accessed != FileTime(info.Accessed)) return false;
                if (FileTime(info.Created) >= cutoff || FileTime(info.Accessed) >= cutoff || FileTime(info.Written) >= cutoff) return false;
                if (!FilePathSafety.IsSameFinalPath(handle, path)) return false;
                var disposition = new Disposition { Delete = 1 };
                if (!SetFileInformationByHandle(handle, 4, ref disposition, 1)) return false;
                bytes = ((long)info.SizeHigh << 32) | info.SizeLow;
                return true;
            }
        }
        internal TempCleanupResult Scan(DateTime now, CancellationToken token)
        {
            var result = new TempCleanupResult();
            var watch = Stopwatch.StartNew();
            int inspected = 0;
            DateTime cutoff = now.ToUniversalTime().AddDays(-7);
            token.ThrowIfCancellationRequested();
            if (!Directory.Exists(ownedTemp)) return result;
            var pending = new Stack<string>();
            pending.Push(ownedTemp);
            while (pending.Count > 0)
            {
                token.ThrowIfCancellationRequested();
                if (watch.ElapsedMilliseconds > 10000 || inspected > 15000) { result.Limited = true; return result; }
                string directory = pending.Pop();
                try
                {
                    if (!FilePathSafety.NoReparseAncestors(directory)) { result.ScanSkipped++; continue; }
                    // Keep the directory open without delete sharing during enumeration.
                    using (var scope = CreateFile(directory, 0x80, 3, IntPtr.Zero, 3, 0x2200000, IntPtr.Zero))
                    {
                        FileInformation directoryInfo;
                        if (scope.IsInvalid || !GetFileInformationByHandle(scope, out directoryInfo) ||
                            (directoryInfo.Attributes & (0x400 | 0x10)) != 0x10 || !FilePathSafety.IsSameFinalPath(scope, directory))
                        { result.ScanSkipped++; continue; }
                        foreach (string child in Directory.EnumerateDirectories(directory)) { inspected++; if (watch.ElapsedMilliseconds > 10000 || inspected > 15000) { result.Limited = true; return result; } pending.Push(child); }
                        foreach (string file in Directory.EnumerateFiles(directory))
                        {
                            inspected++; token.ThrowIfCancellationRequested();
                            if (watch.ElapsedMilliseconds > 10000 || inspected > 15000) { result.Limited = true; return result; }
                            result.Scanned++;
                            if (!IsAllowedCandidate(file)) continue;
                            try
                            {
                                var info = new FileInfo(file);
                                if (((uint)info.Attributes & ProtectedAttributes) != 0)
                                {
                                    result.Protected++;
                                    continue;
                                }
                                if (info.LastWriteTimeUtc >= cutoff || info.CreationTimeUtc >= cutoff || info.LastAccessTimeUtc >= cutoff)
                                {
                                    result.Recent++;
                                    continue;
                                }
                                // Pin the preview to a file identity, not only a pathname and timestamps.
                                using (var snapshot = CreateFile(file, 0x80, 7, IntPtr.Zero, 3, 0x200000, IntPtr.Zero))
                                {
                                    FileInformation identity;
                                    if (snapshot.IsInvalid || !GetFileInformationByHandle(snapshot, out identity) || identity.Links != 1 ||
                                        (identity.Attributes & ProtectedAttributes) != 0 || !FilePathSafety.IsSameFinalPath(snapshot, file)) { result.Protected++; continue; }
                                    if (FileTime(identity.Created) >= cutoff || FileTime(identity.Accessed) >= cutoff || FileTime(identity.Written) >= cutoff)
                                    { result.Recent++; continue; }
                                    long length = ((long)identity.SizeHigh << 32) | identity.SizeLow;
                                    result.Candidates++;
                                    result.Items.Add(new CleanupCandidate { Path = file, Length = length,
                                        Volume = identity.Volume, IndexHigh = identity.IndexHigh, IndexLow = identity.IndexLow,
                                        Created = FileTime(identity.Created), Accessed = FileTime(identity.Accessed), Written = FileTime(identity.Written) });
                                    result.Bytes += length; result.Files++;
                                    if (result.Items.Count == 500) { result.Limited = true; return result; }
                                }
                            }
                            catch (IOException) { result.ScanSkipped++; }
                            catch (UnauthorizedAccessException) { result.ScanSkipped++; }
                        }
                    }
                }
                catch (IOException) { result.ScanSkipped++; }
                catch (UnauthorizedAccessException) { result.ScanSkipped++; }
            }
            return result;
        }
        internal TempCleanupResult CleanConfirmed(TempCleanupResult preview, CancellationToken token)
        {
            if (preview == null) throw new ArgumentNullException("preview");
            if (Interlocked.CompareExchange(ref cleaning, 1, 0) != 0) throw new InvalidOperationException("已有临时文件清理正在进行。");
            try
            {
                var result = new TempCleanupResult {
                    Scanned = preview.Scanned, Candidates = preview.Items.Count, Recent = preview.Recent,
                    Protected = preview.Protected, ScanSkipped = preview.ScanSkipped, Limited = preview.Limited
                };
                foreach (var item in preview.Items)
                {
                    token.ThrowIfCancellationRequested();
                    long bytes;
                    if (DeleteEligible(item, DateTime.UtcNow.AddDays(-7), out bytes)) { result.Files++; result.Bytes += bytes; }
                    else result.DeleteSkipped++;
                }
                return result;
            }
            finally { Interlocked.Exchange(ref cleaning, 0); }
        }
    }
    internal sealed class CleanupPanel : UserControl
    {
        private readonly Label metadata = new Label(), note = new Label();
        private readonly Button clean = new RoundedButton();
        private readonly ToolTip details = new FluentTooltip();
        private readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
        private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        private readonly Action<string> log;
        private readonly TempCleaner cleaner = new TempCleaner();
        private string memoryText = "读取中", filesText = "未扫描";
        private bool busy, allowed = true;
        internal CleanupPanel(Action<string> saveLog)
        {
            log = saveLog;
            Dock = DockStyle.Fill;
            Margin = Padding.Empty;
            var layout = UiStyle.Grid(2, 3);
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, UiStyle.Space24));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, UiStyle.Space20));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            var title = new Label
            {
                Text = "系统维护",
                Dock = DockStyle.Fill,
                Margin = Padding.Empty,
                Font = UiStyle.Subtitle,
                ForeColor = AppTheme.Ink,
                TextAlign = ContentAlignment.MiddleLeft
            };
            metadata.Text = "内存占用 读取中  ·  临时文件 未扫描";
            metadata.Dock = DockStyle.Fill;
            metadata.Margin = Padding.Empty;
            metadata.Font = UiStyle.MonoCaption;
            metadata.ForeColor = AppTheme.Ink;
            metadata.TextAlign = ContentAlignment.MiddleLeft;
            metadata.AutoEllipsis = true;

            note.Text = "仅扫描 SteamDirect 自有临时目录，保留最近 7 天";
            note.Dock = DockStyle.Fill;
            note.Margin = new Padding(0, 2, UiStyle.Space12, 0);
            note.AutoEllipsis = true;
            note.Font = UiStyle.Caption;
            note.ForeColor = AppTheme.Muted;
            note.TextAlign = ContentAlignment.MiddleLeft;

            clean.Text = "扫描过期临时文件";
            clean.Dock = DockStyle.None;
            clean.Anchor = AnchorStyles.Right;
            clean.Size = new Size(176, UiStyle.CompactHeight);
            clean.Margin = new Padding(UiStyle.Space8, 0, 0, 0);
            AppTheme.ActionButton(clean, false);
            clean.Click += async (sender, args) => await CleanAsync();

            layout.Controls.Add(title, 0, 0);
            layout.Controls.Add(metadata, 0, 1);
            layout.Controls.Add(note, 0, 2);
            layout.Controls.Add(clean, 1, 0);
            layout.SetRowSpan(clean, 3);
            Controls.Add(layout);
            timer.Interval = 5000;
            timer.Tick += (sender, args) =>
            {
                if (Motion.IsGaming == null || !Motion.IsGaming()) UpdateMemory();
            };
        }

        private void RefreshMetadata()
        {
            metadata.Text = "内存占用 " + memoryText + "  ·  临时文件 " + filesText;
        }

        private bool windowActive;
        internal void SetWindowActive(bool active)
        {
            windowActive = active;
            if (timer == null || IsDisposed || Disposing) return;
            bool enabled = active && Visible;
            if (enabled == timer.Enabled) return;
            timer.Enabled = enabled;
            if (enabled) UpdateMemory();
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            SetWindowActive(windowActive);
        }

        internal void AllowCleanup(bool value) { allowed = value; clean.Enabled = allowed && !busy; }

        private void UpdateMemory()
        {
            try { memoryText = ComputerStatus.MemoryPercent() + "%"; }
            catch { memoryText = "不可用"; }
            RefreshMetadata();
        }
        private static bool GameRunning()
        {
            return (Motion.IsGaming != null && Motion.IsGaming()) || SteamGameDiscovery.IsSteamGameActive();
        }
        private async Task CleanAsync()
        {
            if (busy || !allowed) return;
            if (GameRunning()) { note.Text = "游戏运行中，退出游戏后可扫描。"; return; }
            busy = true; clean.Enabled = false; clean.Text = "正在扫描…";
            try
            {
                var token = lifetime.Token;
                var preview = await Task.Run(() => cleaner.Scan(DateTime.UtcNow, token));
                if (IsDisposed || !allowed) return;
                filesText = preview.Files == 0 ? "无可清理项" : preview.Files + " 个 (" + preview.SizeText + ")";
                RefreshMetadata();
                details.SetToolTip(metadata, preview.Details());
                note.Text = preview.Limited ? "扫描达到上限，当前结果仅含已检查的文件。" :
                    preview.Files > 0 ? "请核对文件清单。" :
                    preview.Recent > 0 ? "找到 " + preview.Recent + " 个近期临时文件，已保留。" :
                    preview.Scanned == 0 && preview.ScanSkipped == 0 ? "临时目录里没有文件。" : "未找到符合清理条件的过期文件。";
                details.SetToolTip(note, preview.Details());
                if (preview.Files == 0) return;
                var listing = new StringBuilder();
                foreach (var item in preview.Items) listing.AppendLine(item.Path + "  (" + item.Length + " B)");
                using (var dialog = new DesktopForm { Text = "确认手动清理", ClientSize = new Size(640, 440), BackColor = AppTheme.Surface, AutoScaleMode = AutoScaleMode.Dpi, AutoScaleDimensions = new SizeF(96F, 96F), StartPosition = FormStartPosition.CenterParent, MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false })
                {
                    var dialogLayout = UiStyle.Grid(1, 3);
                    dialogLayout.Padding = new Padding(UiStyle.Space24);
                    dialogLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                    dialogLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, UiStyle.Space48 + UiStyle.Space8));
                    dialogLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
                    dialogLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, UiStyle.Space48));
                    var description = new Label { Dock = DockStyle.Fill, Margin = Padding.Empty, Font = UiStyle.Body, ForeColor = AppTheme.Ink, Text =
                        "将永久删除以下 " + preview.Files + " 个 SteamDirect 临时文件（" + preview.SizeText + "）。" +
                        "仅包含超过 7 天且未改变的 .tmp / .temp / .cache 文件。请核对清单；删除后不能撤销。" };
                    var listCard = UiStyle.Card(true);
                    listCard.BackColor = AppTheme.InputSurface;
                    listCard.Margin = new Padding(0, UiStyle.Space8, 0, UiStyle.Space12);
                    var list = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, BorderStyle = BorderStyle.None, BackColor = AppTheme.InputSurface, ForeColor = AppTheme.Ink, Font = UiStyle.MonoCaption, ScrollBars = ScrollBars.Both, WordWrap = false, Text = listing.ToString() };
                    listCard.Controls.Add(list);
                    var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false, Margin = Padding.Empty };
                    var cancel = new RoundedButton { Text = "取消", Width = 112, Height = UiStyle.ButtonHeight, Margin = new Padding(0, UiStyle.Space4, 0, UiStyle.Space4), DialogResult = DialogResult.Cancel };
                    var confirm = new RoundedButton { Text = "确认删除", Width = 120, Height = UiStyle.ButtonHeight, Margin = new Padding(0, UiStyle.Space4, UiStyle.Space8, UiStyle.Space4), DialogResult = DialogResult.OK };
                    AppTheme.ActionButton(cancel, false); AppTheme.ActionButton(confirm, true);
                    buttons.Controls.Add(cancel); buttons.Controls.Add(confirm);
                    dialogLayout.Controls.Add(description, 0, 0);
                    dialogLayout.Controls.Add(listCard, 0, 1);
                    dialogLayout.Controls.Add(buttons, 0, 2);
                    dialog.Controls.Add(dialogLayout); dialog.CancelButton = cancel;
                    AppTheme.Apply(dialog);
                    if (dialog.ShowDialog(this) != DialogResult.OK || IsDisposed || !allowed) return;
                }
                if (GameRunning()) { note.Text = "游戏已启动，未执行清理。"; return; }
                clean.Text = "正在清理…";
                var result = await Task.Run(() => cleaner.CleanConfirmed(preview, token));
                if (!IsDisposed)
                {
                    note.Text = result.Describe();
                    details.SetToolTip(note, result.Details());
                    log(result.Describe() + result.Details());
                    filesText = "已清理 " + result.Files + " 个 (" + result.SizeText + ")";
                    RefreshMetadata();
                    details.SetToolTip(metadata, result.Details());
                    UpdateMemory();
                }
            }
            catch (Exception ex) { if (!IsDisposed) { note.Text = "清理未完成，部分文件已跳过。"; log("临时文件清理未完成：" + ex.Message); } }
            finally { busy = false; if (!IsDisposed) { clean.Enabled = allowed; clean.Text = "扫描过期临时文件"; } }
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing) { timer.Dispose(); details.Dispose(); lifetime.Cancel(); lifetime.Dispose(); }
            base.Dispose(disposing);
        }
    }
}


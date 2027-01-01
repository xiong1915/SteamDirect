using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace SteamDirect
{
    internal sealed class NetworkEvidence
    {
        internal bool HasGateway, GatewayReplied, GatewayLoss, SteamRunning, GameRunning, SocketScanOk, ProcessScanOk;
        internal int DnsFailures, DirectOk, DirectFailures, SystemOk, SystemTests, RecoveredHosts, SteamTcp, SteamLoopbackTcp, GameUdp, GameTcp;
        internal string ProxyIssue;
        internal bool ServerResponded;
        internal string Conclusion()
        {
            var lines = new List<string>();
            if (GatewayLoss) lines.Add("本地网络有 ICMP 未回复样本：先检查网线、Wi-Fi 信号和路由器负载；短时样本还需复测。");
            else if (!HasGateway) lines.Add("未发现常规网关：检查网络连接；VPN 或特殊路由也可能没有常规网关。");
            else if (!GatewayReplied) lines.Add("网关未回应 Ping：可能禁用了 ICMP，不能单独判定局域网故障。");
            if (!string.IsNullOrEmpty(ProxyIssue)) lines.Add("发现代理/VPN 配置或程序：可能影响路径，但尚不能证明它导致游戏卡顿。");
            if (DnsFailures > 0) lines.Add("部分 Steam 域名解析失败：优先排查 DNS 或上游网络，再重试。");
            if (RecoveredHosts > 0) lines.Add("有 " + RecoveredHosts + " 项 Steam 服务在系统配置路径下成功、直连失败：更应关注这些域名的直连路径/访问限制，建议复测。不能据此认定游戏卡顿由代理造成。");
            else if (DirectFailures > 0) lines.Add("部分 Steam HTTPS 检测失败：查看下方 DNS、TLS 或超时证据；仅凭超时无法区分运营商、路由、防火墙与服务端问题。");
            if (ProcessScanOk && !SteamRunning) lines.Add("Steam 未运行：打开客户端后复测登录连接。");
            else if (SocketScanOk && SteamTcp == 0) lines.Add("未观察到 Steam 的外部 TCP 已建立连接：这是瞬时快照，不能据此断言离线；Steam 也使用 UDP。");
            if (ProcessScanOk && !GameRunning) lines.Add("CS2 未运行：尚未检测实际游戏进程，请进入游戏/对局后复测。");
            else if (GameRunning && !ServerResponded) lines.Add("尚未验证实际对局 UDP 链路：本地 UDP 端口不代表对局已连通；请在 CS2 遥测中核对延迟、抖动和数据包异常。");
            if (ServerResponded) lines.Add("指定服务器返回 UDP 查询响应：该查询链路可达，但不代表官方匹配/中继链路或持续对局质量正常。");
            if (lines.Count == 0) lines.Add("本次已测项目未发现明确异常；短时检测不能排除间歇性抖动和对局链路问题。");
            return string.Join(Environment.NewLine + Environment.NewLine, lines);
        }
    }

    internal sealed class DiagnosticUpdate
    {
        internal int Index;
        internal int CompletedUnits = -1;
        internal string Title, State, Detail;
        internal DiagnosticUpdate(int index, string title, string state, string detail) { Index = index; Title = title; State = state; Detail = detail; }
    }

    internal sealed class ProcessConnections
    {
        internal bool SteamRunning, GameRunning;
        internal bool Complete = true;
        internal string Error;
        internal int SteamTcp, SteamLoopbackTcp, GameTcp, GameUdp;
        internal readonly List<string> Endpoints = new List<string>();
        [DllImport("iphlpapi.dll")] private static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool order, int family, int tableClass, uint reserved);
        [DllImport("iphlpapi.dll")] private static extern uint GetExtendedUdpTable(IntPtr table, ref int size, bool order, int family, int tableClass, uint reserved);
        internal static ProcessConnections Read()
        {
            var result = new ProcessConnections();
            var owners = new Dictionary<int, bool>();
            Process[] processes = Process.GetProcesses();
            try
            {
                foreach (var process in processes)
                {
                    try
                    {
                        string name = process.ProcessName;
                        if (string.Equals(name, "steam", StringComparison.OrdinalIgnoreCase)) result.SteamRunning = true;
                        bool game = string.Equals(name, "cs2", StringComparison.OrdinalIgnoreCase) || string.Equals(name, "csgo", StringComparison.OrdinalIgnoreCase);
                        if (game) result.GameRunning = true;
                        if (game || string.Equals(name, "steam", StringComparison.OrdinalIgnoreCase) || string.Equals(name, "steamwebhelper", StringComparison.OrdinalIgnoreCase)) owners[process.Id] = game;
                    }
                    catch (InvalidOperationException) { }
                }
            }
            finally { foreach (var process in processes) process.Dispose(); }
            foreach (int family in new[] { 2, 23 })
            {
                foreach (bool udp in new[] { false, true })
                {
                    try { ReadTable(result, owners, family, udp); }
                    catch (Exception ex) { result.Complete = false; result.Error = ex.Message; }
                }
            }
            return result;
        }
        private static void ReadTable(ProcessConnections result, Dictionary<int, bool> owners, int family, bool udp)
        {
            int size = 0;
            uint error = udp ? GetExtendedUdpTable(IntPtr.Zero, ref size, false, family, 1, 0) : GetExtendedTcpTable(IntPtr.Zero, ref size, false, family, 5, 0);
            if (error != 0 && error != 122) throw new Win32Exception((int)error, "读取进程连接表失败");
            for (int attempt = 0; attempt < 3; attempt++)
            {
                IntPtr memory = Marshal.AllocHGlobal(Math.Max(size, 4));
                try
                {
                    int allocated = Math.Max(size, 4);
                    error = udp ? GetExtendedUdpTable(memory, ref size, false, family, 1, 0) : GetExtendedTcpTable(memory, ref size, false, family, 5, 0);
                    if (error == 122) continue;
                    if (error != 0) throw new Win32Exception((int)error, "读取进程连接表失败");
                    int count = Marshal.ReadInt32(memory);
                    int rowSize = udp ? (family == 2 ? 12 : 28) : (family == 2 ? 24 : 56);
                    if (count < 0 || (long)count * rowSize + 4 > allocated) throw new InvalidDataException("连接表长度无效。");
                    for (int i = 0; i < count; i++)
                    {
                        IntPtr row = IntPtr.Add(memory, 4 + i * rowSize);
                        int pid = Marshal.ReadInt32(row, rowSize - 4);
                        bool game;
                        if (!owners.TryGetValue(pid, out game)) continue;
                        if (udp) { if (game) result.GameUdp++; continue; }
                        if (Marshal.ReadInt32(row, family == 2 ? 0 : 48) != 5) continue;
                        IPAddress remote;
                        int portOffset;
                        if (family == 2) { remote = new IPAddress((long)(uint)Marshal.ReadInt32(row, 12)); portOffset = 16; }
                        else
                        {
                            byte[] bytes = new byte[16]; Marshal.Copy(IntPtr.Add(row, 24), bytes, 0, 16);
                            remote = new IPAddress(bytes, (uint)Marshal.ReadInt32(row, 40)); portOffset = 44;
                        }
                        int port = (Marshal.ReadByte(row, portOffset) << 8) | Marshal.ReadByte(row, portOffset + 1);
                        if (game) result.GameTcp++;
                        else if (IPAddress.IsLoopback(remote)) result.SteamLoopbackTcp++;
                        else result.SteamTcp++;
                        if (result.Endpoints.Count < 8) result.Endpoints.Add((game ? "CS2" : "Steam") + " PID " + pid + " TCP → " + new IPEndPoint(remote, port));
                    }
                    return;
                }
                finally { Marshal.FreeHGlobal(memory); }
            }
            throw new InvalidOperationException("连接表持续变化，请重试。");
        }
    }

    internal static class NetworkDiagnostics
    {
        internal static IPEndPoint ParseServer(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            text = text.Trim(); IPAddress address; int port = 27015;
            if (!(text.StartsWith("[", StringComparison.Ordinal) && text.Contains("]:")) && IPAddress.TryParse(text, out address)) return new IPEndPoint(address, port);
            int split = text.LastIndexOf(':');
            if (split < 1 || !int.TryParse(text.Substring(split + 1), NumberStyles.None, CultureInfo.InvariantCulture, out port) || port < 1 || port > 65535) throw new ArgumentException("请输入服务器 IP 或 IP:查询端口，例如 1.2.3.4:27015。IPv6 带端口请使用 [地址]:端口。");
            string host = text.Substring(0, split);
            if (host.StartsWith("[", StringComparison.Ordinal) && host.EndsWith("]", StringComparison.Ordinal)) host = host.Substring(1, host.Length - 2);
            if (host.IndexOfAny(new[] { '[', ']' }) >= 0) throw new ArgumentException("服务器 IP 的方括号格式无效。");
            if (!IPAddress.TryParse(host, out address)) throw new ArgumentException("服务器地址必须是有效 IP；可留空。");
            return new IPEndPoint(address, port);
        }
        internal static List<long> PingSamples(IPAddress address, CancellationToken token)
        {
            var samples = new List<long>();
            using (var ping = new Ping())
            {
                for (int i = 0; i < 8; i++)
                {
                    token.ThrowIfCancellationRequested();
                    try { var reply = ping.Send(address, 850); if (reply.Status == IPStatus.Success) samples.Add(reply.RoundtripTime); } catch (PingException) { }
                    if (token.WaitHandle.WaitOne(100)) token.ThrowIfCancellationRequested();
                }
            }
            return samples;
        }
        internal static string SummarizePing(IList<long> samples)
        {
            if (samples.Count == 0) return "8 次 ICMP 均无响应，可能禁用 Ping，不能单独判定断网";
            long sum = 0, max = 0, min = long.MaxValue, variation = 0;
            for (int i = 0; i < samples.Count; i++) { sum += samples[i]; min = Math.Min(min, samples[i]); max = Math.Max(max, samples[i]); if (i > 0) variation += Math.Abs(samples[i] - samples[i - 1]); }
            return string.Format("回复 {0}/8，未回复 {1:0}% · 延迟 {2}/{3:0.0}/{4} ms（低/均/高）· 波动 {5:0.0} ms", samples.Count, 100.0 * (8 - samples.Count) / 8, min, sum / (double)samples.Count, max, samples.Count > 1 ? variation / (double)(samples.Count - 1) : 0);
        }
        internal static bool ErrorResponseProvesTargetReachable(bool systemProxy, int status)
        {
            return !systemProxy && status >= 400 && status <= 599 && status != 407;
        }
        private static bool ProbeHttps(string host, bool systemProxy, Action<string> log, CancellationToken token)
        {
            var request = (HttpWebRequest)WebRequest.Create("https://" + host + (host == "api.steampowered.com" ? "/ISteamWebAPIUtil/GetServerInfo/v1/" : "/"));
            request.Method = "GET"; request.AllowAutoRedirect = false;
            request.Proxy = systemProxy ? WebRequest.GetSystemWebProxy() : null;
            request.Timeout = 4500; request.ReadWriteTimeout = 4500;
            request.UserAgent = "SteamDirect-NetworkCheck/1.7";
            var watch = Stopwatch.StartNew();
            var response = Task.Factory.FromAsync<WebResponse>(request.BeginGetResponse, request.EndGetResponse, null);
            bool consumed = false;
            try
            {
                if (!response.Wait(5000, token)) { log(host + (systemProxy ? " [系统配置]" : " [直连]") + "：HTTPS 超时"); return false; }
                using (var web = (HttpWebResponse)response.Result)
                {
                    consumed = true;
                    int status = (int)web.StatusCode;
                    log(host + (systemProxy ? " [系统配置]" : " [直连]") + "：HTTPS " + status + "，" + watch.ElapsedMilliseconds + " ms");
                    return true; // Any authenticated HTTP response demonstrates HTTPS reachability, not login success.
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                var webError = ex.GetBaseException() as WebException;
                if (webError != null && webError.Response != null)
                {
                    using (var web = (HttpWebResponse)webError.Response)
                    {
                        int status = (int)web.StatusCode;
                        bool reachable = ErrorResponseProvesTargetReachable(systemProxy, status);
                        log(host + (systemProxy ? " [系统配置]" : " [直连]") + "：HTTP " + status +
                            (status == 407 ? "（代理要求认证，未确认目标 HTTPS 连通）" : reachable ? "（目标 HTTPS 可达，但服务拒绝/不支持请求；不代表登录可用）" : "（服务或代理拒绝，不能确认目标 HTTPS 连通）"));
                        return reachable;
                    }
                }
                else log(host + (systemProxy ? " [系统配置]" : " [直连]") + "：" + (webError == null ? ex.GetBaseException().Message : webError.Status + " · " + webError.Message));
                return false;
            }
            finally
            {
                request.Abort();
                if (!consumed) response.ContinueWith(task => { if (task.IsFaulted) { var ignored = task.Exception; } else if (task.Status == TaskStatus.RanToCompletion) task.Result.Dispose(); }, TaskScheduler.Default);
            }
        }
        internal static bool IsInfoReply(byte[] bytes)
        {
            if (bytes == null || bytes.Length < 20 || bytes[0] != 255 || bytes[1] != 255 || bytes[2] != 255 || bytes[3] != 255 || bytes[4] != 0x49) return false;
            int offset = 6;
            for (int i = 0; i < 4; i++)
            {
                int end = Array.IndexOf(bytes, (byte)0, offset);
                if (end < 0) return false;
                offset = end + 1;
            }
            return bytes.Length >= offset + 10 && Array.IndexOf(bytes, (byte)0, offset + 9) >= 0;

        }
        internal static bool ProbeServer(IPEndPoint server, Action<string> log, CancellationToken token)
        {
            byte[] query = new byte[] { 255, 255, 255, 255, 0x54 };
            byte[] text = Encoding.ASCII.GetBytes("Source Engine Query\0");
            var request = new byte[query.Length + text.Length]; Array.Copy(query, request, query.Length); Array.Copy(text, 0, request, query.Length, text.Length);
            using (var udp = new UdpClient(server.AddressFamily))
            {
                udp.Connect(server); udp.Client.ReceiveTimeout = 1800;
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    token.ThrowIfCancellationRequested();
                    udp.Send(request, request.Length);
                    IPEndPoint remote = server;
                    byte[] reply;
                    try { reply = udp.Receive(ref remote); } catch (SocketException ex) { log("服务器 UDP 查询未收到有效响应：" + ex.SocketErrorCode + "。可能不支持公开查询、使用中继或端口不同，不能认定游戏 UDP 被封锁。"); return false; }
                    if (IsInfoReply(reply)) { log("指定服务器 " + server + " 返回有效 A2S_INFO 响应，UDP 查询链路可达。"); return true; }
                    if (reply.Length == 9 && reply[0] == 255 && reply[1] == 255 && reply[2] == 255 && reply[3] == 255 && reply[4] == 0x41 && attempt == 0)
                    {
                        var challenged = new byte[request.Length + 4]; Array.Copy(request, challenged, request.Length); Array.Copy(reply, 5, challenged, request.Length, 4); request = challenged; continue;
                    }
                    log("收到非标准或分片 UDP 响应，当前无法确认服务器查询状态。"); return false;
                }
            }
            return false;
        }
        internal static NetworkEvidence Run(IPEndPoint server, Action<DiagnosticUpdate> update, Action<string> log, CancellationToken token)
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            var evidence = new NetworkEvidence();
            token.ThrowIfCancellationRequested();
            update(new DiagnosticUpdate(0, "本地网络", "检测中", "测量活动网关的延迟与 ICMP 回复"));
            var gateways = new HashSet<string>();
            foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                token.ThrowIfCancellationRequested();
                if (adapter.OperationalStatus != OperationalStatus.Up || adapter.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (var gateway in adapter.GetIPProperties().GatewayAddresses)
                {
                    if (gateway.Address.Equals(IPAddress.Any) || gateway.Address.Equals(IPAddress.IPv6Any) || !gateways.Add(gateway.Address.ToString())) continue;
                    evidence.HasGateway = true;
                    var samples = PingSamples(gateway.Address, token);
                    evidence.GatewayReplied |= samples.Count > 0;
                    evidence.GatewayLoss |= samples.Count > 0 && samples.Count < 8;
                    log("网关 " + gateway.Address + "（" + adapter.Name + "）：" + SummarizePing(samples));
                }
            }
            update(new DiagnosticUpdate(0, "本地网络", evidence.GatewayLoss ? "需关注" : evidence.GatewayReplied ? "有回复" : "待确认", evidence.GatewayLoss ? "出现 ICMP 未回复样本，建议复测局域网" : evidence.GatewayReplied ? "网关采样完成，详细延迟见下方" : "无常规网关或无 Ping 回复，不能单独判定断网"));
            update(new DiagnosticUpdate(-1, "进度", "", "本地网络检查完成") { CompletedUnits = 1 });
            update(new DiagnosticUpdate(1, "代理 / VPN", "检测中", "检查设置、进程、服务和虚拟网卡"));
            evidence.ProxyIssue = ProxySettings.DiagnoseProxyState();
            if (evidence.ProxyIssue != null) log("代理检查：" + evidence.ProxyIssue);
            update(new DiagnosticUpdate(1, "代理 / VPN", evidence.ProxyIssue == null ? "未发现" : "需关注", evidence.ProxyIssue == null ? "常见本机代理检查通过" : "发现配置/进程或检查未通过；不等于已确认卡顿原因"));
            update(new DiagnosticUpdate(-1, "进度", "", "代理状态检查完成") { CompletedUnits = 2 });
            token.ThrowIfCancellationRequested();
            update(new DiagnosticUpdate(3, "Steam 客户端", "检测中", "读取 Steam 与游戏进程的连接快照"));
            try
            {
                var sockets = ProcessConnections.Read(); evidence.SocketScanOk = sockets.Complete; evidence.ProcessScanOk = true;
                if (!sockets.Complete) log("连接表读取不完整：" + sockets.Error);
                evidence.SteamRunning = sockets.SteamRunning; evidence.GameRunning = sockets.GameRunning;
                evidence.SteamTcp = sockets.SteamTcp; evidence.SteamLoopbackTcp = sockets.SteamLoopbackTcp;
                evidence.GameTcp = sockets.GameTcp; evidence.GameUdp = sockets.GameUdp;
                foreach (var line in sockets.Endpoints) log(line);
            }
            catch (Exception ex) { log("进程连接快照未完成：" + ex.Message); }
            update(new DiagnosticUpdate(3, "Steam 客户端", !evidence.SocketScanOk ? "待确认" : !evidence.SteamRunning ? "未运行" : evidence.SteamTcp > 0 ? "有连接" : "待确认", !evidence.SocketScanOk ? "连接表读取失败，不能判断客户端状态" : "外部 TCP " + evidence.SteamTcp + " · 本地 TCP " + evidence.SteamLoopbackTcp + "；快照不等于登录成功"));
            update(new DiagnosticUpdate(4, "CS2 进程", !evidence.SocketScanOk ? "待确认" : !evidence.GameRunning ? "未运行" : "已运行", !evidence.SocketScanOk ? "无法读取游戏连接状态" : !evidence.GameRunning ? "请进入游戏/对局后重新检测" : "本地 UDP 端口 " + evidence.GameUdp + " · TCP " + evidence.GameTcp + "；不代表对局已连通"));
            update(new DiagnosticUpdate(-1, "进度", "", "客户端与游戏连接快照完成") { CompletedUnits = 4 });
            update(new DiagnosticUpdate(2, "Steam 服务", "检测中", "分别测试 DNS、直连 HTTPS 与系统配置路径"));
            int completedUnits = 4;
            foreach (string host in new[] { "store.steampowered.com", "api.steampowered.com", "steamcommunity.com" })
            {
                token.ThrowIfCancellationRequested();
                try
                {
                var dns = Dns.GetHostAddressesAsync(host);
                try
                {
                    if (!dns.Wait(3000, token) || dns.Result.Length == 0) { evidence.DnsFailures++; log(host + "：DNS 查询超时或无地址"); continue; }
                    log(host + "：DNS 返回 " + dns.Result.Length + " 个地址");
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { evidence.DnsFailures++; log(host + "：DNS 失败 · " + ex.GetBaseException().Message); continue; }
                finally { dns.ContinueWith(task => { if (task.IsFaulted) { var ignored = task.Exception; } }, TaskScheduler.Default); }
                bool direct = ProbeHttps(host, false, log, token);
                if (direct) evidence.DirectOk++; else evidence.DirectFailures++;
                if (!direct || evidence.ProxyIssue != null) { evidence.SystemTests++; if (ProbeHttps(host, true, log, token)) { evidence.SystemOk++; if (!direct) evidence.RecoveredHosts++; } }
                }
                finally
                {
                    if (!token.IsCancellationRequested) update(new DiagnosticUpdate(-1, "进度", "", host + " 检查结束") { CompletedUnits = ++completedUnits });
                }
            }
            update(new DiagnosticUpdate(2, "Steam 服务", evidence.DirectOk == 3 ? "直连可达" : evidence.SystemOk > 0 ? "路径差异" : "需关注", "直连成功 " + evidence.DirectOk + "/3 · 系统配置成功 " + evidence.SystemOk + "/" + evidence.SystemTests + " · DNS 失败 " + evidence.DnsFailures + "；不等于客户端/对局正常"));
            token.ThrowIfCancellationRequested();
            if (server == null) update(new DiagnosticUpdate(5, "对局服务器", "未测试", "填写 IP:查询端口可检查指定服务器；官方匹配可能使用中继"));
            else
            {
                update(new DiagnosticUpdate(5, "对局服务器", "检测中", "测试指定地址的 ICMP 与 A2S UDP 查询"));
                log("服务器 ICMP：" + SummarizePing(PingSamples(server.Address, token)));
                try { evidence.ServerResponded = ProbeServer(server, log, token); } catch (SocketException ex) { log("服务器 UDP 查询异常：" + ex.Message); }
                update(new DiagnosticUpdate(5, "对局服务器", evidence.ServerResponded ? "查询可达" : "待确认", evidence.ServerResponded ? "已收到服务器 UDP 查询响应；不代表持续对局质量" : "无有效查询响应；可能不支持查询或查询端口不同"));
            }
            update(new DiagnosticUpdate(-1, "进度", "", "全部检测步骤已结束，未测试项请查看卡片") { CompletedUnits = 8 });
            return evidence;
        }
    }
}

namespace SteamDirect
{
    internal sealed class NetworkWindow : DesktopForm, IManagedPage
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);
        private const int EmSetCueBanner = 0x1501;

        private readonly TextBox target = new TextBox();
        private readonly TextBox details = new TextBox();
        private readonly TextBox conclusion = new TextBox();
        private TableLayoutPanel metaRow;
        private readonly Button start = new RoundedButton();
        private readonly RoundedButton copyDetails = new RoundedButton();
        private readonly Button detailsToggle = new RoundedButton();
        private readonly Label progress = new Label();
        private readonly ProgressBar progressBar = new ThemedProgressBar();
        private readonly Label[] states = new Label[6];
        private readonly StatusBadge[] badges = new StatusBadge[6];
        private readonly Label[] notes = new Label[6];
        private readonly FluentTooltip hints = new FluentTooltip();
        private readonly TableLayoutPanel root;
        private readonly ContentViewport viewport;
        private readonly RoundedPanel detailsCard;
        private readonly int baseFixedHeight;
        private bool detailsExpanded = true;
        private bool adjustingHeights;
        private int lastMeasuredWidth = -1, lastMeasuredDpi = -1;
        private bool lastMeasuredExpanded;
        private string lastMeasuredConc, lastMeasuredDet;

        private readonly object bufferLock = new object();
        private readonly StringBuilder pendingDetails = new StringBuilder();
        private readonly DiagnosticUpdate[] pendingUpdates = new DiagnosticUpdate[6];
        private DiagnosticUpdate pendingProgress;
        private readonly System.Windows.Forms.Timer flushTimer = new System.Windows.Forms.Timer { Interval = 100 };

        private CancellationTokenSource cancellation;
        private readonly Action<string> log;
        private readonly Func<IPEndPoint, Action<DiagnosticUpdate>, Action<string>, CancellationToken, NetworkEvidence> diagnose;
        // A single bounded diagnostic continues across navigation; its result remains on this page.
        public void EnterPage() { SyncAdaptiveHeights(); }
        public void LeavePage() { }
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (cancellation != null) cancellation.Cancel();
                flushTimer.Stop();
                flushTimer.Dispose();
                hints.Dispose();
            }
            base.Dispose(disposing);
        }
        internal NetworkWindow(Action<string> saveLog, Func<IPEndPoint, Action<DiagnosticUpdate>, Action<string>, CancellationToken, NetworkEvidence> diagnose = null)
        {
            log = saveLog;
            this.diagnose = diagnose ?? NetworkDiagnostics.Run;
            SuspendLayout();
            Text = "网络诊断";
            var ownedIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            Icon = ownedIcon;
            Disposed += (sender, args) => { if (ownedIcon != null) ownedIcon.Dispose(); };
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = UiStyle.Body;
            BackColor = AppTheme.Page;
            ForeColor = AppTheme.Ink;
            ClientSize = new Size(920, 740);
            MinimumSize = new Size(820, 640);
            StartPosition = FormStartPosition.CenterParent;

            const int bentoHeight = 192; // 2 rows * 90px + 12px gap (direct flat grid, no outer wrapper frame)
            const int controlHeight = 86;
            const int conclusionMinHeight = 112;
            const int detailsMinHeight = 148;
            baseFixedHeight = UiStyle.HeaderHeight + (bentoHeight + 16) + (controlHeight + 16) + UiStyle.PagePadding.Vertical;

            root = UiStyle.Grid(1, 6);
            root.Padding = UiStyle.PagePadding;
            root.BackColor = AppTheme.Page;
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, UiStyle.HeaderHeight));        // 0: Header
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, bentoHeight + 16));            // 1: 3x2 Flat Bento Cards
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, controlHeight + 16));          // 2: Control Bar Card
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, conclusionMinHeight + 12));    // 3: Auto-height Conclusion Card
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, detailsMinHeight));            // 4: Details Card
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));                          // 5: Flexible space

            root.Controls.Add(UiStyle.Header("网络诊断"), 0, 0);
            root.Controls.Add(BuildStatusCards(), 0, 1);
            root.Controls.Add(BuildControls(), 0, 2);

            conclusion.Text = "等待检测。";
            details.Text = "等待检测，开始后将实时输出各阶段耗时与连接明细。";
            root.Controls.Add(BuildConclusionCard(), 0, 3);
            detailsCard = BuildDetailsCard();
            root.Controls.Add(detailsCard, 0, 4);

            viewport = new ContentViewport(root, baseFixedHeight + conclusionMinHeight + 12 + detailsMinHeight);
            Controls.Add(viewport);

            target.HandleCreated += (sender, args) =>
                SendMessage(target.Handle, EmSetCueBanner, new IntPtr(1), "对局服务器 IP:端口（可选，默认 27015）");
            if (target.IsHandleCreated)
                SendMessage(target.Handle, EmSetCueBanner, new IntPtr(1), "对局服务器 IP:端口（可选，默认 27015）");

            conclusion.TextChanged += (sender, args) => SyncAdaptiveHeights();
            details.TextChanged += (sender, args) => SyncAdaptiveHeights();
            root.SizeChanged += (sender, args) => SyncAdaptiveHeights();

            flushTimer.Tick += (sender, args) => FlushPendingUpdates();

            Shown += (sender, args) =>
            {
                conclusion.Select(0, 0);
                details.Select(0, 0);
                start.Select();
                SyncAdaptiveHeights();
            };
            FormClosing += (sender, args) => { if (cancellation != null) cancellation.Cancel(); };
            AppTheme.Apply(this);
            ResumeLayout(true);
        }

        protected override void OnParentChanged(EventArgs e)
        {
            base.OnParentChanged(e);
            if (!TopLevel) MinimumSize = Size.Empty;
        }

        private RoundedPanel BuildControls()
        {
            var panel = UiStyle.Card(true);
            panel.Padding = new Padding(UiStyle.Space16, UiStyle.Space12 + 2, UiStyle.Space16, UiStyle.Space12);
            panel.Margin = new Padding(0, 0, 0, UiStyle.Space16);
            var layout = UiStyle.Grid(2, 3);
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, UiStyle.ButtonHeight));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, UiStyle.Space8));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            var targetFrame = UiStyle.Entry(target, "对局服务器 IP 和查询端口（可选，默认 27015）");
            targetFrame.Margin = new Padding(0, 0, UiStyle.Space12, 0);
            target.AccessibleDescription = "留空时检测本地网络和 Steam 服务。官方匹配可能使用中继。";
            target.TabIndex = 0;
            layout.Controls.Add(targetFrame, 0, 0);

            start.Text = "开始检测";
            start.Dock = DockStyle.None;
            start.Anchor = AnchorStyles.Right;
            start.Size = new Size(128, UiStyle.ButtonHeight);
            start.Margin = Padding.Empty;
            start.TabIndex = 1;
            start.Font = UiStyle.Button;
            AppTheme.ActionButton(start, true);
            start.Click += async (sender, args) =>
            {
                if (cancellation != null)
                {
                    start.Enabled = false;
                    start.Text = "正在取消…";
                    progress.Text = "正在取消检测…";
                    cancellation.Cancel();
                }
                else
                {
                    await RunAsync();
                }
            };
            layout.Controls.Add(start, 1, 0);

            metaRow = UiStyle.Grid(2, 1);
            metaRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 68));
            metaRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 32));
            metaRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            progress.Text = "等待开始检测 · 留空则探测本地网络与 Steam 服务";
            progress.Dock = DockStyle.Fill;
            progress.Margin = Padding.Empty;
            progress.TextAlign = ContentAlignment.MiddleLeft;
            progress.ForeColor = AppTheme.Muted;
            progress.Font = UiStyle.Caption;
            progress.AutoEllipsis = true;
            metaRow.Controls.Add(progress, 0, 0);

            progressBar.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            progressBar.Height = 3;
            progressBar.Style = ProgressBarStyle.Continuous;
            progressBar.Maximum = 100;
            progressBar.TabStop = false;
            progressBar.Margin = new Padding(UiStyle.Space12, 0, 0, 0);
            progressBar.AccessibleName = "网络检测进度";
            progressBar.Visible = false;
            metaRow.Controls.Add(progressBar, 1, 0);
            metaRow.SetColumnSpan(progress, 2);
            layout.Controls.Add(metaRow, 0, 2);
            layout.SetColumnSpan(metaRow, 2);
            panel.Controls.Add(layout);
            return panel;
        }

        // Direct flat 3x2 Bento grid — zero outer wrapper box!
        private Control BuildStatusCards()
        {
            var cards = UiStyle.Grid(3, 2);
            cards.Margin = new Padding(0, 0, 0, UiStyle.Space16);
            for (int i = 0; i < 3; i++) cards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.333F));
            cards.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            cards.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            string[] titles = { "本地网络", "代理 / VPN", "Steam 服务", "Steam 客户端", "CS2 进程", "对局服务器" };
            for (int i = 0; i < titles.Length; i++)
            {
                int col = i % 3;
                int row = i / 3;
                var cell = UiStyle.Card(true);
                cell.EnableHoverLift = true;
                cell.Padding = new Padding(UiStyle.Space12 + 2, UiStyle.Space12, UiStyle.Space12 + 2, UiStyle.Space12);
                cell.Margin = new Padding(0, row == 0 ? 0 : 5, col == 2 ? 0 : 10, row == 0 ? 5 : 0);

                var inner = UiStyle.Grid(2, 2);
                inner.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                inner.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                inner.RowStyles.Add(new RowStyle(SizeType.Absolute, UiStyle.Space24));
                inner.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

                var nameLabel = new Label
                {
                    Text = titles[i],
                    Dock = DockStyle.Fill,
                    Margin = Padding.Empty,
                    Font = UiStyle.BodyStrong,
                    ForeColor = AppTheme.Ink,
                    TextAlign = ContentAlignment.MiddleLeft,
                    AutoEllipsis = true
                };
                badges[i] = new StatusBadge
                {
                    BadgeText = "待检测",
                    Tone = AppTheme.Subtle,
                    AutoSize = true,
                    Anchor = AnchorStyles.Right,
                    Margin = new Padding(UiStyle.Space4, 0, 0, 0)
                };
                // Keep hidden label mirrored for accessibility and state checks.
                states[i] = new Label { Text = "待检测", Visible = false, AccessibleName = titles[i] + "状态" };
                notes[i] = new Label
                {
                    Text = i == 5 ? "可填服务器 IP:端口" : "等待开始检测",
                    Dock = DockStyle.Fill,
                    Margin = new Padding(0, UiStyle.Space4, 0, 0),
                    Font = UiStyle.Caption,
                    ForeColor = AppTheme.Muted,
                    TextAlign = ContentAlignment.TopLeft,
                    AutoEllipsis = true
                };
                hints.SetToolTip(notes[i], notes[i].Text);

                inner.Controls.Add(nameLabel, 0, 0);
                inner.Controls.Add(badges[i], 1, 0);
                inner.Controls.Add(notes[i], 0, 1);
                inner.SetColumnSpan(notes[i], 2);
                inner.Controls.Add(states[i], 0, 1);
                cell.Controls.Add(inner);
                cards.Controls.Add(cell, col, row);
            }
            return cards;
        }

        private RoundedPanel BuildConclusionCard()
        {
            var frame = UiStyle.Card(true);
            frame.Margin = new Padding(0, 0, 0, UiStyle.Space12);
            var layout = UiStyle.Grid(1, 2);
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, UiStyle.Space24 + UiStyle.Space4));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.Controls.Add(new Label
            {
                Text = "诊断结论与建议",
                Dock = DockStyle.Fill,
                Margin = new Padding(0, 0, 0, UiStyle.Space4),
                Font = UiStyle.Subtitle,
                ForeColor = AppTheme.Ink,
                TextAlign = ContentAlignment.MiddleLeft
            }, 0, 0);

            conclusion.AccessibleName = "诊断结论与建议";
            conclusion.Dock = DockStyle.Fill;
            conclusion.Font = UiStyle.Body;
            conclusion.ReadOnly = true;
            conclusion.Multiline = true;
            conclusion.WordWrap = true;
            conclusion.ScrollBars = ScrollBars.None;
            conclusion.BorderStyle = BorderStyle.None;
            conclusion.BackColor = AppTheme.Surface;
            conclusion.ForeColor = AppTheme.Ink;
            conclusion.Margin = Padding.Empty;
            layout.Controls.Add(conclusion, 0, 1);
            frame.Controls.Add(layout);
            return frame;
        }

        private RoundedPanel BuildDetailsCard()
        {
            var frame = UiStyle.Card(true);
            frame.Margin = Padding.Empty;
            var layout = UiStyle.Grid(1, 2);
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, UiStyle.Space32));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            var headerRow = UiStyle.Grid(3, 1);
            headerRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            headerRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            headerRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            headerRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            headerRow.Controls.Add(new Label
            {
                Text = "检测明细",
                Dock = DockStyle.Fill,
                Margin = Padding.Empty,
                Font = UiStyle.Subtitle,
                ForeColor = AppTheme.Ink,
                TextAlign = ContentAlignment.MiddleLeft
            }, 0, 0);

            copyDetails.Text = "复制";
            copyDetails.Icon = UiIcon.Copy;
            copyDetails.Dock = DockStyle.None;
            copyDetails.Anchor = AnchorStyles.Right;
            copyDetails.Size = new Size(112, 28);
            copyDetails.Margin = new Padding(0, 2, UiStyle.Space8, 2);
            copyDetails.Font = UiStyle.CaptionStrong;
            AppTheme.ActionButton(copyDetails, false);
            copyDetails.Click += (sender, args) =>
            {
                try
                {
                    if (details.TextLength > 0) Clipboard.SetText(details.Text);
                    copyDetails.Text = "已复制";
                    var resetTimer = new System.Windows.Forms.Timer { Interval = 1600 };
                    resetTimer.Tick += (ts, te) => { resetTimer.Stop(); resetTimer.Dispose(); if (!copyDetails.IsDisposed) copyDetails.Text = "复制"; };
                    resetTimer.Start();
                }
                catch { }
            };

            detailsToggle.Text = "收起";
            detailsToggle.Dock = DockStyle.None;
            detailsToggle.Anchor = AnchorStyles.Right;
            detailsToggle.Size = new Size(80, 28);
            detailsToggle.Margin = new Padding(0, 2, 0, 2);
            detailsToggle.Font = UiStyle.CaptionStrong;
            AppTheme.ActionButton(detailsToggle, false);
            detailsToggle.Click += (sender, args) =>
            {
                detailsExpanded = !detailsExpanded;
                details.Visible = detailsExpanded;
                detailsToggle.Text = detailsExpanded ? "收起" : "展开";
                SyncAdaptiveHeights();
            };

            headerRow.Controls.Add(copyDetails, 1, 0);
            headerRow.Controls.Add(detailsToggle, 2, 0);
            layout.Controls.Add(headerRow, 0, 0);

            details.AccessibleName = "检测明细";
            details.Dock = DockStyle.Fill;
            details.Font = UiStyle.MonoCaption;
            details.ReadOnly = true;
            details.Multiline = true;
            details.WordWrap = true;
            details.ScrollBars = ScrollBars.None;
            details.BorderStyle = BorderStyle.None;
            details.BackColor = AppTheme.Surface;
            details.ForeColor = AppTheme.Muted;
            details.Margin = new Padding(0, UiStyle.Space8, 0, 0);
            layout.Controls.Add(details, 0, 1);
            frame.Controls.Add(layout);
            return frame;
        }

        private void SyncAdaptiveHeights()
        {
            if (adjustingHeights || root == null || viewport == null || IsDisposed || Disposing) return;
            int dpi = UiStyle.Dpi(this);
            int availWidth = Math.Max(UiStyle.Scale(this, 240), root.ClientSize.Width - root.Padding.Horizontal - UiStyle.Scale(this, 40));
            string concText = string.IsNullOrEmpty(conclusion.Text) ? "等待检测。" : conclusion.Text;
            string detText = !detailsExpanded ? "" : (string.IsNullOrEmpty(details.Text) ? " " : details.Text);
            if (lastMeasuredWidth == availWidth && lastMeasuredDpi == dpi && lastMeasuredExpanded == detailsExpanded &&
                string.Equals(lastMeasuredConc, concText, StringComparison.Ordinal) &&
                string.Equals(lastMeasuredDet, detText, StringComparison.Ordinal))
                return;
            adjustingHeights = true;
            try
            {
                lastMeasuredWidth = availWidth;
                lastMeasuredDpi = dpi;
                lastMeasuredExpanded = detailsExpanded;
                lastMeasuredConc = concText;
                lastMeasuredDet = detText;
                float scale = dpi / 96F;

                Size concSize = TextRenderer.MeasureText(concText, conclusion.Font,
                    new Size(availWidth, int.MaxValue),
                    TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPrefix);
                int concCardPx = Math.Max(UiStyle.Scale(this, 112), concSize.Height + UiStyle.Scale(this, 92));

                int detailCardPx;
                if (!detailsExpanded)
                {
                    detailCardPx = UiStyle.Scale(this, 64);
                }
                else
                {
                    Size detSize = TextRenderer.MeasureText(detText, details.Font,
                        new Size(availWidth, int.MaxValue),
                        TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPrefix);
                    detailCardPx = Math.Max(UiStyle.Scale(this, 148), detSize.Height + UiStyle.Scale(this, 88));
                }

                int concLogical = (int)Math.Ceiling(concCardPx / Math.Max(.5F, scale));
                int detLogical = (int)Math.Ceiling(detailCardPx / Math.Max(.5F, scale));
                int marginPx = UiStyle.Scale(this, 12);

                if (Math.Abs(root.RowStyles[3].Height - (concCardPx + marginPx)) > 1 ||
                    Math.Abs(root.RowStyles[4].Height - detailCardPx) > 1)
                {
                    root.SuspendLayout();
                    try
                    {
                        root.RowStyles[3].Height = concCardPx + marginPx;
                        root.RowStyles[4].Height = detailCardPx;
                    }
                    finally { root.ResumeLayout(true); }
                }
                viewport.SetMinimumHeight(baseFixedHeight + concLogical + 12 + detLogical + 12);
            }
            finally { adjustingHeights = false; }
        }

        private void Append(string text)
        {
            if (IsDisposed || Disposing) return;
            string line = "[" + DateTime.Now.ToString("HH:mm:ss") + "] " + text + Environment.NewLine;
            lock (bufferLock) pendingDetails.Append(line);
        }

        private void QueueUpdate(DiagnosticUpdate item)
        {
            if (IsDisposed || Disposing) return;
            lock (bufferLock)
            {
                if (item.CompletedUnits >= 0) pendingProgress = item;
                else if (item.Index >= 0 && item.Index < pendingUpdates.Length) pendingUpdates[item.Index] = item;
            }
        }

        private void FlushPendingUpdates()
        {
            if (IsDisposed || Disposing) return;
            string chunk = null;
            DiagnosticUpdate progressItem = null;
            DiagnosticUpdate[] items = null;
            lock (bufferLock)
            {
                if (pendingDetails.Length > 0)
                {
                    chunk = pendingDetails.ToString();
                    pendingDetails.Clear();
                }
                if (pendingProgress != null)
                {
                    progressItem = pendingProgress;
                    pendingProgress = null;
                }
                for (int i = 0; i < pendingUpdates.Length; i++)
                {
                    if (pendingUpdates[i] == null) continue;
                    if (items == null) items = new DiagnosticUpdate[pendingUpdates.Length];
                    items[i] = pendingUpdates[i];
                    pendingUpdates[i] = null;
                }
            }
            if (progressItem != null) Apply(progressItem);
            if (items != null)
            {
                for (int i = 0; i < items.Length; i++)
                    if (items[i] != null) Apply(items[i]);
            }
            if (chunk != null)
            {
                details.AppendText(chunk);
            }
        }

        internal void Apply(DiagnosticUpdate item)
        {
            if (IsDisposed || Disposing) return;
            if (InvokeRequired) { try { BeginInvoke(new Action<DiagnosticUpdate>(Apply), item); } catch (InvalidOperationException) { } return; }
            if (item.CompletedUnits >= 0)
            {
                progressBar.Value = Math.Max(0, Math.Min(100, item.CompletedUnits * 100 / 8));
                progressBar.Invalidate();
                progress.Text = "检查进度 " + progressBar.Value + "% · " + item.CompletedUnits + "/8 · " + item.Detail;
                return;
            }
            states[item.Index].Text = item.State;
            bool warn = item.State == "需关注" || item.State == "路径差异";
            bool good = item.State == "有回复" || item.State == "未发现" || item.State == "直连可达" || item.State == "有连接" || item.State == "查询可达";
            Color tone = warn ? AppTheme.Warning : good ? AppTheme.Success : (item.State == "检测中" ? AppTheme.Accent : AppTheme.Subtle);
            AppTheme.SetForeground(states[item.Index], tone);
            badges[item.Index].BadgeText = item.State;
            badges[item.Index].Tone = tone;
            notes[item.Index].Text = item.Detail;
            hints.SetToolTip(notes[item.Index], item.Detail);
            if (item.State == "检测中") progress.Text = "正在检测 · " + item.Title;
        }
        private async Task RunAsync()
        {
            if (cancellation != null || IsDisposed || Disposing) return;
            if (SteamGameDiscovery.IsSteamGameActive() || Motion.IsGaming != null && Motion.IsGaming())
            {
                conclusion.Text = "游戏进行中，全面检测已暂停。"; progress.Text = "游戏保护"; return;
            }
            IPEndPoint server;
            try { server = NetworkDiagnostics.ParseServer(target.Text); } catch (ArgumentException ex) { NoticeDialog.Show(this, ex.Message, "服务器地址"); return; }
            progressBar.Value = 0;
            metaRow.SetColumnSpan(progress, 1);
            progressBar.Visible = true;
            progressBar.Invalidate();
            target.Enabled = false; start.Enabled = true; start.Text = "取消检测"; details.Clear(); conclusion.Text = "正在收集证据，请等待各项检查完成。";
            for (int i = 0; i < 6; i++)
            {
                states[i].Text = "待检测";
                AppTheme.SetForeground(states[i], AppTheme.Ink);
                badges[i].BadgeText = "待检测";
                badges[i].Tone = AppTheme.Subtle;
                notes[i].Text = "等待检测";
                hints.SetToolTip(notes[i], "等待检测");
            }
            cancellation = new CancellationTokenSource();
            var localCancel = cancellation;
            var token = localCancel.Token;
            flushTimer.Start();
            // Check game activity off the UI thread and batch updates at 100ms intervals.
            Action<DiagnosticUpdate> guardedUpdate = item =>
            {
                if (!token.IsCancellationRequested && SteamGameDiscovery.IsSteamGameActive()) localCancel.Cancel();
                QueueUpdate(item);
            };
            var watch = Stopwatch.StartNew();
            try
            {
                var evidence = await Task.Run(() => diagnose(server, guardedUpdate, Append, token));
                if (!IsDisposed)
                {
                    FlushPendingUpdates();
                    conclusion.Text = evidence.Conclusion();
                    progress.Text = "检测完成 · 耗时 " + watch.Elapsed.TotalSeconds.ToString("0.0") + " 秒";
                    log("网络诊断：" + evidence.Conclusion().Replace(Environment.NewLine, " "));
                    SyncAdaptiveHeights();
                }
            }
            catch (OperationCanceledException)
            {
                if (!IsDisposed) { FlushPendingUpdates(); conclusion.Text = "检测已取消。部分项目尚未完成，不生成最终故障结论。"; progress.Text = "检测已取消"; MarkIncomplete("已取消"); SyncAdaptiveHeights(); }
            }
            catch (Exception ex)
            {
                if (!IsDisposed) { FlushPendingUpdates(); conclusion.Text = "检测未完成：" + ex.GetBaseException().Message + "。请重试；本次无法给出完整结论。"; progress.Text = "检测未完成"; MarkIncomplete("未完成"); SyncAdaptiveHeights(); }
            }
            finally
            {
                flushTimer.Stop();
                if (!IsDisposed) FlushPendingUpdates();
                localCancel.Dispose(); cancellation = null;
                if (!IsDisposed)
                {
                    progressBar.Visible = false;
                    metaRow.SetColumnSpan(progress, 2);
                    start.Enabled = true; start.Text = "重新检测"; target.Enabled = true;
                }
            }
        }
        private void MarkIncomplete(string text)
        {
            for (int i = 0; i < 6; i++)
            {
                if (states[i].Text == "检测中" || states[i].Text == "待检测")
                {
                    states[i].Text = text;
                    AppTheme.SetForeground(states[i], AppTheme.Muted);
                    badges[i].BadgeText = text;
                    badges[i].Tone = AppTheme.Subtle;
                    notes[i].Text = "该项未完成，不能判断结果";
                    hints.SetToolTip(notes[i], notes[i].Text);
                }
            }
        }
    }
}







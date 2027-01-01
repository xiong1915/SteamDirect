using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security;
using System.ServiceProcess;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace SteamDirect
{
    internal static class ProxySettings
    {
        // Proxy environment variables commonly honored by Steam/embedded libraries.
        internal static readonly string[] ProxyVariableNames = {
            "HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY", "FTP_PROXY", "WS_PROXY", "WSS_PROXY"
        };

        internal const string VerificationScopeSummary =
            "已核验范围：WinINet 当前用户设置/注册表与机器策略、WinHTTP 默认/高级代理、进程/用户/机器级代理环境变量、DNS 解析缓存刷新、活跃 VPN/TUN 网卡、IPv4/IPv6 出口路由与 DNS、已知代理进程与后台服务（含 FlClashHelperService）、常见与代理进程持有的本地监听端口（注：不保证识别所有未知代理软件或路由器上游代理）。";

        private const int WmSettingChange = 0x001A;
        private const uint SmtoAbortIfHung = 0x0002;
        private static readonly IntPtr HwndBroadcast = new IntPtr(0xFFFF);

        private static readonly HashSet<int> CommonProxyPorts = new HashSet<int>
        {
            7890, 7891, 7892, 7893, 7897, 10808, 10809
        };

        [StructLayout(LayoutKind.Sequential)]
        private struct ConnOption { public int Option; public IntPtr Value; }
        [StructLayout(LayoutKind.Sequential)]
        private struct ConnOptionList
        {
            public int Size;
            public IntPtr Connection;
            public int OptionCount;
            public int OptionError;
            public IntPtr Options;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct WinHttpProxyInfo
        {
            public int AccessType;
            public IntPtr Proxy;
            public IntPtr ProxyBypass;
        }

        [DllImport("wininet.dll", EntryPoint = "InternetSetOptionW", SetLastError = true)]
        private static extern bool SetConnOption(IntPtr handle, int option, ref ConnOptionList data, int length);
        [DllImport("wininet.dll", EntryPoint = "InternetQueryOptionW", SetLastError = true)]
        private static extern bool QueryConnOption(IntPtr handle, int option, ref ConnOptionList data, ref int length);
        [DllImport("wininet.dll", EntryPoint = "InternetSetOptionW", SetLastError = true)]
        private static extern bool NotifyOption(IntPtr handle, int option, IntPtr data, int length);
        [DllImport("winhttp.dll", SetLastError = true)]
        private static extern bool WinHttpGetDefaultProxyConfiguration(out WinHttpProxyInfo info);
        [DllImport("kernel32.dll")]
        private static extern IntPtr GlobalFree(IntPtr memory);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SendMessageTimeout(IntPtr hWnd, int msg, IntPtr wParam, string lParam, uint flags, uint timeout, out IntPtr result);
        [DllImport("dnsapi.dll", EntryPoint = "DnsFlushResolverCache")]
        private static extern bool DnsFlushResolverCacheNative();
        [DllImport("iphlpapi.dll")]
        private static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool order, int family, int tableClass, uint reserved);

        internal static void SetWinInetDirect()
        {
            // WinINet supported API; also clean stale HKCU Internet Settings values if any remain.
            ApplyDirectConnectionOptions();
            CleanUserWinInetRegistryResiduals();
            RefreshConnection();
        }

        private static void CleanUserWinInetRegistryResiduals()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings", true))
                {
                    if (key == null) return;
                    object enable = key.GetValue("ProxyEnable");
                    if (enable != null && Convert.ToInt32(enable) != 0)
                        key.SetValue("ProxyEnable", 0, RegistryValueKind.DWord);
                    if (!string.IsNullOrEmpty(key.GetValue("ProxyServer") as string))
                        key.DeleteValue("ProxyServer", false);
                    if (!string.IsNullOrEmpty(key.GetValue("AutoConfigURL") as string))
                        key.DeleteValue("AutoConfigURL", false);
                    if (!string.IsNullOrEmpty(key.GetValue("ProxyOverride") as string))
                        key.DeleteValue("ProxyOverride", false);
                }
            }
            catch (SecurityException) { }
            catch (UnauthorizedAccessException) { }
        }

        internal static void CheckWinInetRegistryDirect()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings"))
                {
                    if (key == null) return;
                    object enableObj = key.GetValue("ProxyEnable");
                    int enable = enableObj == null ? 0 : Convert.ToInt32(enableObj);
                    string server = key.GetValue("ProxyServer") as string;
                    string autoConfig = key.GetValue("AutoConfigURL") as string;
                    if (enable != 0)
                        throw new InvalidOperationException("注册表 ProxyEnable 仍为启用状态（值：" + enable + "），请检查是否有代理软件正在重写系统代理。");
                    if (!string.IsNullOrWhiteSpace(server))
                        throw new InvalidOperationException("注册表仍残留 ProxyServer：" + server + "。");
                    if (!string.IsNullOrWhiteSpace(autoConfig))
                        throw new InvalidOperationException("注册表仍残留 AutoConfigURL：" + autoConfig + "。");
                }
            }
            catch (SecurityException ex)
            {
                throw new InvalidOperationException("无法读取当前用户 WinINet 注册表项，不能确认直连状态。", ex);
            }
            catch (UnauthorizedAccessException ex)
            {
                throw new InvalidOperationException("无法读取当前用户 WinINet 注册表项，不能确认直连状态。", ex);
            }
        }

        private static void ApplyDirectConnectionOptions()
        {
            int itemSize = Marshal.SizeOf(typeof(ConnOption));
            IntPtr memory = Marshal.AllocHGlobal(itemSize * 4);
            IntPtr[] values = new IntPtr[3];
            try
            {
                Marshal.StructureToPtr(new ConnOption { Option = 1, Value = new IntPtr(1) }, memory, false); // PROXY_TYPE_DIRECT
                for (int i = 0; i < 3; i++)
                {
                    values[i] = Marshal.StringToHGlobalUni("");
                    Marshal.StructureToPtr(new ConnOption { Option = i + 2, Value = values[i] }, IntPtr.Add(memory, (i + 1) * itemSize), false);
                }
                ConnOptionList options = new ConnOptionList
                {
                    Size = Marshal.SizeOf(typeof(ConnOptionList)),
                    Connection = IntPtr.Zero,
                    OptionCount = 4,
                    OptionError = 0,
                    Options = memory
                };
                if (!SetConnOption(IntPtr.Zero, 75, ref options, options.Size))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "无法修改当前用户 Windows 系统代理（可能被组织策略管理）。");
            }
            finally
            {
                foreach (IntPtr value in values) if (value != IntPtr.Zero) Marshal.FreeHGlobal(value);
                Marshal.FreeHGlobal(memory);
            }
        }

        internal static void ValidateWinInetDirect(ProxySnapshot current)
        {
            if (current == null)
                throw new InvalidOperationException("无法读取 Windows WinINet 当前代理状态。");
            if (current.Flags != 1)
                throw new InvalidOperationException("Windows WinINet 当前未处于纯直连模式（标志：" + current.Flags + "）。");
            if (!string.IsNullOrWhiteSpace(current.Server))
                throw new InvalidOperationException("Windows WinINet 仍残留代理服务器地址：" + current.Server + "。");
            if (!string.IsNullOrWhiteSpace(current.AutoConfigUrl))
                throw new InvalidOperationException("Windows WinINet 仍残留自动配置脚本（PAC）地址：" + current.AutoConfigUrl + "。");
        }

        internal static void CheckMachineWinInetPolicy()
        {
            try
            {
                using (RegistryKey policyKey = Registry.LocalMachine.OpenSubKey(@"Software\Policies\Microsoft\Windows\CurrentVersion\Internet Settings"))
                {
                    if (policyKey == null) return;
                    object perUser = policyKey.GetValue("ProxySettingsPerUser");
                    if (perUser == null) return;
                    if (Convert.ToInt32(perUser) != 0) return;
                }
                using (RegistryKey machineKey = Registry.LocalMachine.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings"))
                {
                    if (machineKey == null) return;
                    object enableObj = machineKey.GetValue("ProxyEnable");
                    int enable = enableObj == null ? 0 : Convert.ToInt32(enableObj);
                    string autoConfig = machineKey.GetValue("AutoConfigURL") as string;
                    if (enable != 0 || !string.IsNullOrWhiteSpace(autoConfig))
                        throw new InvalidOperationException("检测到系统策略启用了机器级 WinINet 代理，当前用户级直连设置无法覆盖。请检查组织策略或管理员代理配置。");
                }
            }
            catch (SecurityException ex)
            {
                throw new InvalidOperationException("无法读取机器级 WinINet 代理策略，不能确认直连状态。", ex);
            }
            catch (UnauthorizedAccessException ex)
            {
                throw new InvalidOperationException("无法读取机器级 WinINet 代理策略，不能确认直连状态。", ex);
            }
            catch (FormatException ex)
            {
                throw new InvalidOperationException("无法识别机器级 WinINet 代理策略值，不能确认直连状态。", ex);
            }
            catch (InvalidCastException ex)
            {
                throw new InvalidOperationException("无法识别机器级 WinINet 代理策略值，不能确认直连状态。", ex);
            }
        }

        private static void RefreshConnection()
        {
            if (!NotifyOption(IntPtr.Zero, 39, IntPtr.Zero, 0) || !NotifyOption(IntPtr.Zero, 37, IntPtr.Zero, 0))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows 未能刷新系统代理设置。");
            Thread.Sleep(300);
        }

        internal static void FlushDnsCache(Action<string> log)
        {
            try
            {
                if (DnsFlushResolverCacheNative())
                    log("已刷新 Windows DNS 解析缓存（清除可能的 Fake-IP 残留）。");
            }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
        }

        internal static ProxySnapshot CaptureConnection()
        {
            int itemSize = Marshal.SizeOf(typeof(ConnOption));
            IntPtr memory = Marshal.AllocHGlobal(itemSize * 4);
            int[] options = { 10, 2, 3, 4 };
            for (int i = 0; i < 4; i++) Marshal.StructureToPtr(new ConnOption { Option = options[i], Value = IntPtr.Zero }, IntPtr.Add(memory, i * itemSize), false);
            try
            {
                var list = new ConnOptionList { Size = Marshal.SizeOf(typeof(ConnOptionList)), OptionCount = 4, Options = memory };
                int length = list.Size;
                if (!QueryConnOption(IntPtr.Zero, 75, ref list, ref length)) throw new Win32Exception(Marshal.GetLastWin32Error(), "无法完整备份系统代理；未执行切换。");
                var result = new ProxySnapshot();
                for (int i = 0; i < 4; i++)
                {
                    var option = (ConnOption)Marshal.PtrToStructure(IntPtr.Add(memory, i * itemSize), typeof(ConnOption));
                    if (i == 0) { result.Flags = (int)option.Value.ToInt64(); continue; }
                    string value = option.Value == IntPtr.Zero ? "" : Marshal.PtrToStringUni(option.Value);
                    if (i == 1) result.Server = value;
                    if (i == 2) result.Bypass = value;
                    if (i == 3) result.AutoConfigUrl = value;
                }
                return result;
            }
            finally
            {
                for (int i = 1; i < 4; i++)
                {
                    var option = (ConnOption)Marshal.PtrToStructure(IntPtr.Add(memory, i * itemSize), typeof(ConnOption));
                    if (option.Value != IntPtr.Zero) GlobalFree(option.Value);
                }
                Marshal.FreeHGlobal(memory);
            }
        }

        internal static void RestoreConnection(ProxySnapshot snapshot)
        {
            snapshot.Validate();
            int itemSize = Marshal.SizeOf(typeof(ConnOption));
            IntPtr memory = Marshal.AllocHGlobal(itemSize * 4);
            IntPtr[] values = new IntPtr[3];
            try
            {
                string[] strings = { snapshot.Server, snapshot.Bypass, snapshot.AutoConfigUrl };
                Marshal.StructureToPtr(new ConnOption { Option = 1, Value = new IntPtr(snapshot.Flags) }, memory, false);
                for (int i = 0; i < 3; i++)
                {
                    values[i] = Marshal.StringToHGlobalUni(strings[i]);
                    Marshal.StructureToPtr(new ConnOption { Option = i + 2, Value = values[i] }, IntPtr.Add(memory, (i + 1) * itemSize), false);
                }
                var list = new ConnOptionList { Size = Marshal.SizeOf(typeof(ConnOptionList)), OptionCount = 4, Options = memory };
                if (!SetConnOption(IntPtr.Zero, 75, ref list, list.Size)) throw new Win32Exception(Marshal.GetLastWin32Error(), "无法恢复系统代理，备份已保留。");
                RefreshConnection();
            }
            finally
            {
                foreach (IntPtr value in values) if (value != IntPtr.Zero) Marshal.FreeHGlobal(value);
                Marshal.FreeHGlobal(memory);
            }
        }

        private static int ReadConnFlags()
        {
            int itemSize = Marshal.SizeOf(typeof(ConnOption));
            IntPtr optionPointer = Marshal.AllocHGlobal(itemSize);
            try
            {
                Marshal.StructureToPtr(new ConnOption { Option = 10, Value = IntPtr.Zero }, optionPointer, false);
                ConnOptionList options = new ConnOptionList {
                    Size = Marshal.SizeOf(typeof(ConnOptionList)), Connection = IntPtr.Zero,
                    OptionCount = 1, OptionError = 0, Options = optionPointer
                };
                int length = options.Size;
                if (!QueryConnOption(IntPtr.Zero, 75, ref options, ref length))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "无法读取系统代理有效状态。");
                ConnOption result = (ConnOption)Marshal.PtrToStructure(optionPointer, typeof(ConnOption));
                return unchecked((int)result.Value.ToInt64());
            }
            finally { Marshal.FreeHGlobal(optionPointer); }
        }

        internal static string ObserveWindowsProxy()
        {
            int flags = ReadConnFlags();
            if ((flags & 6) != 0) return "代理已配置";
            if ((flags & 8) != 0) return "已启用自动检测";
            return flags == 1 ? "未配置代理" : "未知";
        }

        private static void CheckWinHttp()
        {
            WinHttpProxyInfo info;
            if (!WinHttpGetDefaultProxyConfiguration(out info))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "无法读取 WinHTTP 代理配置。");
            try
            {
                if (info.AccessType != 1 || info.Proxy != IntPtr.Zero)
                    throw new InvalidOperationException("检测到 WinHTTP 系统级代理仍生效。未修改系统级配置；请使用管理员终端核实 netsh winhttp show proxy 后手动处理。");
            }
            finally
            {
                if (info.Proxy != IntPtr.Zero) GlobalFree(info.Proxy);
                if (info.ProxyBypass != IntPtr.Zero) GlobalFree(info.ProxyBypass);
            }
            try
            {
                var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "netsh.exe"), "winhttp show advproxy") {
                    UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardOutput = true, RedirectStandardError = true
                };
                using (Process p = Process.Start(psi))
                {
                    string result = ReadProcessOutput(p, 3500);
                    if (p.ExitCode != 0) throw new InvalidOperationException("高级代理查询未成功，无法确认直连；已停止检查。");
                    ValidateAdvancedProxy(result);
                }
            }
            catch (Win32Exception ex) { throw new InvalidOperationException("无法运行高级代理检查，不能确认直连状态。", ex); }
        }

        internal static void ValidateAdvancedProxy(string result)
        {
            Match proxy = Regex.Match(result, "\"Proxy\"\\s*:\\s*\"([^\"]*)\"", RegexOptions.IgnoreCase);
            Match pac = Regex.Match(result, "\"AutoconfigUrl\"\\s*:\\s*\"([^\"]*)\"", RegexOptions.IgnoreCase);
            Match proxyEnabled = Regex.Match(result, "\"ProxyIsEnabled\"\\s*:\\s*(true|false)", RegexOptions.IgnoreCase);
            Match pacEnabled = Regex.Match(result, "\"AutoConfigIsEnabled\"\\s*:\\s*(true|false)", RegexOptions.IgnoreCase);
            Match auto = Regex.Match(result, "\"AutoDetect\"\\s*:\\s*(true|false)", RegexOptions.IgnoreCase);
            bool activeProxy = proxyEnabled.Success ? string.Equals(proxyEnabled.Groups[1].Value, "true", StringComparison.OrdinalIgnoreCase) :
                proxy.Success && !string.IsNullOrWhiteSpace(proxy.Groups[1].Value);
            bool activePac = pacEnabled.Success ? string.Equals(pacEnabled.Groups[1].Value, "true", StringComparison.OrdinalIgnoreCase) :
                pac.Success && !string.IsNullOrWhiteSpace(pac.Groups[1].Value);
            bool activeAuto = auto.Success && string.Equals(auto.Groups[1].Value, "true", StringComparison.OrdinalIgnoreCase);
            if (activeProxy || activePac || activeAuto)
                throw new InvalidOperationException("WinHTTP 高级代理仍启用（代理/PAC/自动检测）。请检查其他代理程序或系统策略。");
            bool complete = (proxyEnabled.Success && pacEnabled.Success && auto.Success) || (proxy.Success && pac.Success && auto.Success);
            if (!complete &&
                !Regex.IsMatch(result, "Direct access|直接访问|直连|直接存取", RegexOptions.IgnoreCase))
                throw new InvalidOperationException("无法识别 WinHTTP 高级代理状态，请先核实配置。");
        }

        internal static string ReadProcessOutput(Process process, int timeoutMs)
        {
            Task<string> output = process.StandardOutput.ReadToEndAsync();
            Task<string> error = process.StandardError.ReadToEndAsync();
            var watch = Stopwatch.StartNew();
            if (!process.WaitForExit(timeoutMs) ||
                !Task.WaitAll(new Task[] { output, error }, Math.Max(0, timeoutMs - (int)watch.ElapsedMilliseconds)))
            {
                try { process.Kill(); } catch { }
                throw new System.TimeoutException("WinHTTP 高级代理查询超时，已停止查询。");
            }
            return output.Result + error.Result;
        }

        private static bool IsProxyVariableName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            foreach (string known in ProxyVariableNames)
            {
                if (string.Equals(known, name, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        private static List<KeyValuePair<string, string>> FindMatchingEnvironmentVariables(EnvironmentVariableTarget target)
        {
            var found = new List<KeyValuePair<string, string>>();
            IDictionary variables = Environment.GetEnvironmentVariables(target);
            foreach (DictionaryEntry entry in variables)
            {
                string key = entry.Key as string;
                string value = entry.Value as string;
                if (IsProxyVariableName(key) && !string.IsNullOrWhiteSpace(value))
                    found.Add(new KeyValuePair<string, string>(key, value));
            }
            return found;
        }

        internal static void CheckPrerequisites()
        {
            foreach (var entry in FindMatchingEnvironmentVariables(EnvironmentVariableTarget.Machine))
                throw new InvalidOperationException("机器级环境变量 " + entry.Key + " 设置了代理；未修改网络，请先核实。");
            foreach (var entry in FindMatchingEnvironmentVariables(EnvironmentVariableTarget.User))
            {
                if (!IsFlClashLocalProxy(entry.Value))
                    throw new InvalidOperationException("用户环境变量 " + entry.Key + " 指向其他代理；未修改网络，请先核实。");
            }
        }

        private static bool IsFlClashLocalProxy(string value)
        {
            return Regex.IsMatch(value.Trim(), @"^(?:(?:http|https|socks|socks4|socks4a|socks5|socks5h)://)?(?:127\.0\.0\.1|localhost|\[::1\]):\d+/?$", RegexOptions.IgnoreCase);
        }

        private static void BroadcastEnvironmentChange()
        {
            try
            {
                IntPtr ignored;
                SendMessageTimeout(HwndBroadcast, WmSettingChange, IntPtr.Zero, "Environment", SmtoAbortIfHung, 500, out ignored);
            }
            catch (Win32Exception) { }
        }

        internal static void CleanLocalEnvironmentProxy(Action<string> log)
        {
            foreach (var entry in FindMatchingEnvironmentVariables(EnvironmentVariableTarget.Machine))
                throw new InvalidOperationException("机器级环境变量 " + entry.Key + " 设置了代理。未覆盖其他配置，请先人工核实清除。");

            bool userChanged = false;
            foreach (var entry in FindMatchingEnvironmentVariables(EnvironmentVariableTarget.User))
            {
                if (!IsFlClashLocalProxy(entry.Value))
                    throw new InvalidOperationException("用户环境变量 " + entry.Key + " 仍指向其他代理。请检查该变量的配置。");
                Environment.SetEnvironmentVariable(entry.Key, null, EnvironmentVariableTarget.User);
                log("已清除用户级本地代理环境变量：" + entry.Key);
                userChanged = true;
            }
            foreach (var entry in FindMatchingEnvironmentVariables(EnvironmentVariableTarget.Process))
                Environment.SetEnvironmentVariable(entry.Key, null, EnvironmentVariableTarget.Process);
            if (userChanged) BroadcastEnvironmentChange();
        }

        private static void CheckEnvironment()
        {
            foreach (EnvironmentVariableTarget level in new[] {
                EnvironmentVariableTarget.Process, EnvironmentVariableTarget.User, EnvironmentVariableTarget.Machine })
            {
                foreach (var entry in FindMatchingEnvironmentVariables(level))
                    throw new InvalidOperationException("检测到 " + level + " 环境变量 " + entry.Key + " 仍指向代理，已停止。");
            }
        }

        private static void CheckTunnels()
        {
            foreach (NetworkInterface adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (adapter.OperationalStatus != OperationalStatus.Up) continue;
                string text = adapter.Name + " " + adapter.Description;
                if (adapter.NetworkInterfaceType == NetworkInterfaceType.Tunnel ||
                    adapter.NetworkInterfaceType == NetworkInterfaceType.Ppp ||
                    Regex.IsMatch(text, @"(?i)Wintun|WireGuard|Tailscale|OpenVPN|Clash|Mihomo|ZeroTier|SoftEther|TAP-Windows|NordLynx"))
                    throw new InvalidOperationException("发现活跃 VPN/TUN 网卡：" + adapter.Name + "。未自动禁用网卡，请先关闭对应 VPN/TUN，再重试。");
            }
        }

        [DllImport("iphlpapi.dll")]
        private static extern uint GetBestInterfaceEx(byte[] destination, out uint index);

        internal static void ValidateDns(IPAddress address)
        {
            if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
            byte[] bytes = address.GetAddressBytes();
            if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any) ||
                (bytes.Length == 4 && bytes[0] == 198 && (bytes[1] == 18 || bytes[1] == 19)))
                throw new InvalidOperationException("出口 DNS 指向本机或保留地址 " + address + "，无法排除 DNS 接管。");
        }

        internal static void CheckRoutes()
        {
            var adapters = NetworkInterface.GetAllNetworkInterfaces();
            bool found = false;
            foreach (string target in new[] { "1.1.1.1", "208.67.222.222", "2606:4700:4700::1111", "2001:4860:4860::8888" })
            {
                var endpoint = new IPEndPoint(IPAddress.Parse(target), 0);
                var socket = endpoint.Serialize();
                var bytes = new byte[socket.Size];
                for (int i = 0; i < bytes.Length; i++) bytes[i] = socket[i];
                uint index;
                uint error = GetBestInterfaceEx(bytes, out index);
                if (error == 1231 || error == 1168 || error == 10051) continue;
                if (error != 0) throw new Win32Exception((int)error, "无法核验出口路由。");
                bool ipv4 = endpoint.AddressFamily == AddressFamily.InterNetwork;
                bool matched = false;
                foreach (var adapter in adapters)
                {
                    if (adapter.OperationalStatus != OperationalStatus.Up ||
                        !adapter.Supports(ipv4 ? NetworkInterfaceComponent.IPv4 : NetworkInterfaceComponent.IPv6)) continue;
                    var properties = adapter.GetIPProperties();
                    if ((ipv4 ? properties.GetIPv4Properties().Index : properties.GetIPv6Properties().Index) != index) continue;
                    if (adapter.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                        properties.GatewayAddresses.Count == 0 ||
                        Regex.IsMatch(adapter.Name + " " + adapter.Description, @"(?i)\b(TUN|TAP|VPN|utun\d*|tun\d*)\b"))
                        throw new InvalidOperationException("出口路由可疑或缺少网关：" + adapter.Name + "，请检查 VPN/TUN。");
                    if (properties.DnsAddresses.Count == 0)
                        throw new InvalidOperationException("出口网卡未配置 DNS：" + adapter.Name);
                    foreach (var dns in properties.DnsAddresses)
                    {
                        ValidateDns(dns);
                        foreach (var local in properties.UnicastAddresses)
                            if (local.Address.Equals(dns))
                                throw new InvalidOperationException("DNS 指向出口网卡自身，无法排除本机转发。");
                    }
                    matched = found = true;
                    break;
                }
                if (!matched) throw new InvalidOperationException("无法匹配出口网卡，已停止启动。");
            }
            if (!found) throw new InvalidOperationException("没有可核验的网络出口。");
        }

        internal static string DiagnoseProxyState()
        {
            var issues = new List<string>();
            Action[] checks = {
                () => ValidateWinInetDirect(CaptureConnection()),
                CheckWinInetRegistryDirect,
                CheckMachineWinInetPolicy,
                CheckWinHttp, CheckEnvironment, CheckTunnels, CheckRoutes, CheckProxyProcesses, () => CheckProxyPorts(null)
            };
            foreach (var check in checks)
            {
                try { check(); }
                catch (Exception ex) { issues.Add(ex.Message); }
            }
            return issues.Count == 0 ? null : string.Join("；", issues);
        }

        internal static void WaitForDirectReady(HashSet<int> previousPorts, int timeoutMs, Action<string> log)
        {
            var watch = Stopwatch.StartNew();
            while (true)
            {
                try
                {
                    CheckDirect(previousPorts);
                    return;
                }
                catch (Exception ex)
                {
                    if (watch.ElapsedMilliseconds >= timeoutMs) throw;
                    // Re-apply WinINet direct in case a dying proxy touched settings right before exit.
                    try { SetWinInetDirect(); } catch { }
                    if (log != null && watch.ElapsedMilliseconds < 400)
                        log("等待本机代理/虚拟网卡完全释放：" + ex.Message);
                    Thread.Sleep(350);
                }
            }
        }

        internal static void CheckDirect(HashSet<int> previousPorts)
        {
            ValidateWinInetDirect(CaptureConnection());
            CheckWinInetRegistryDirect();
            CheckMachineWinInetPolicy();
            CheckWinHttp();
            CheckEnvironment();
            CheckTunnels();
            CheckRoutes();
            CheckProxyProcesses();
            CheckProxyPorts(previousPorts);
            CheckProxyOwnedListeners();
            ValidateWinInetDirect(CaptureConnection());
        }

        private static readonly HashSet<string> ProxyComponents = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "FlClash", "FlClashCore", "FlClashHelperService", "FlClashHelper",
            "clash", "clashcore", "clashmeta", "clashmetaservice", "clashpremium", "clashwin64", "ClashforWindows",
            "clashverge", "clashvergerev", "clashvergeservice", "clashvergeserviceipc", "clashnyanpasu", "nyanpasuservice",
            "clashparty", "vergemihomo", "vergemihomoalpha", "mihomo", "mihomocore", "mihomoparty", "mihomoservice", "mihomohelper",
            "singbox", "singboxservice", "v2rayN", "v2raynservice", "v2ray", "v2raycore", "v2raya", "xray", "xraycore",
            "Shadowsocks", "ShadowsocksR", "sslocal", "ssrlocal", "sstap", "netch", "privoxy", "gost", "brook",
            "trojan", "hysteria", "hysteria2", "tuic", "juicity", "naive", "naiveproxy", "nekoray", "nekobox",
            "hiddify", "hiddifycli", "karing", "karingservice",
            "Proxifier", "ProxyCap", "tun2socks", "OpenVPN", "openvpnserv", "openvpnserv2", "OpenVPNService",
            "WireGuard", "Tailscale", "tailscaled", "ZeroTierOne", "vpnclient", "vpnclientx64"
        };

        internal static bool IsProxyComponent(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return false;
            if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name.Substring(0, name.Length - 4);
            return ProxyComponents.Contains(name.Replace("-", "").Replace("_", "").Replace(" ", ""));
        }

        internal static void CheckProxyProcesses()
        {
            var found = new List<string>();
            Process[] processes = Process.GetProcesses();
            try
            {
                foreach (Process process in processes)
                {
                    try
                    {
                        string name = process.ProcessName;
                        if (IsProxyComponent(name)) found.Add(name + " (PID " + process.Id + ")");
                    }
                    catch (InvalidOperationException) { }
                }
            }
            finally { foreach (Process process in processes) process.Dispose(); }
            if (found.Count > 0)
                throw new InvalidOperationException("仍有代理/VPN 程序或内核运行：" + string.Join("、", found) + "。请正常退出后重试。");
            CheckProxyServices();
        }

        private static void CheckProxyServices()
        {
            var found = new List<string>();
            ServiceController[] services = ServiceController.GetServices();
            try
            {
                foreach (ServiceController service in services)
                {
                    string name = service.ServiceName;
                    if (!IsProxyComponent(name) && !IsProxyComponent(service.DisplayName) &&
                        !name.StartsWith("WireGuardTunnel$", StringComparison.OrdinalIgnoreCase)) continue;
                    if (service.Status != ServiceControllerStatus.Stopped)
                        found.Add(service.DisplayName + " [" + name + "]");
                }
            }
            finally { foreach (ServiceController service in services) service.Dispose(); }
            if (found.Count > 0)
                throw new InvalidOperationException("代理/VPN 后台服务尚未停止：" + string.Join("、", found) + "。请停止对应后台服务后重试。");
        }

        internal static HashSet<int> LocalPorts(ProxySnapshot snapshot)
        {
            var ports = new HashSet<int>();
            var values = new List<string>(snapshot.ProcessEnvironment.Values);
            values.AddRange(snapshot.UserEnvironment.Values);
            if ((snapshot.Flags & ProxySnapshot.ManualProxy) != 0) values.Add(snapshot.Server);
            if ((snapshot.Flags & 4) != 0 || !string.IsNullOrWhiteSpace(snapshot.AutoConfigUrl)) values.Add(snapshot.AutoConfigUrl);
            foreach (string value in values)
            {
                if (string.IsNullOrWhiteSpace(value)) continue;
                foreach (string item in value.Split(';'))
                {
                    string server = item.Substring(item.IndexOf('=') + 1).Trim();
                    Uri uri;
                    if (Uri.TryCreate(server.Contains("://") ? server : "http://" + server, UriKind.Absolute, out uri)
                        && uri.IsLoopback && uri.Port > 0) ports.Add(uri.Port);
                }
            }
            return ports;
        }

        internal static void ValidateListeners(IEnumerable<IPEndPoint> listeners, HashSet<int> previousPorts)
        {
            foreach (var ep in listeners)
            {
                if (CommonProxyPorts.Contains(ep.Port) ||
                    (previousPorts != null && previousPorts.Contains(ep.Port)))
                    throw new InvalidOperationException("本地端口 " + ep.Port + " 仍有程序监听，可能是代理程序。请检查 FlClash/其他代理程序后重试。");
            }
        }

        private static void CheckProxyPorts(HashSet<int> previousPorts)
        {
            var properties = IPGlobalProperties.GetIPGlobalProperties();
            ValidateListeners(properties.GetActiveTcpListeners(), previousPorts);
            ValidateListeners(properties.GetActiveUdpListeners(), previousPorts);
        }

        private static void CheckProxyOwnedListeners()
        {
            var proxyPids = new Dictionary<int, string>();
            Process[] processes = Process.GetProcesses();
            try
            {
                foreach (Process process in processes)
                {
                    try
                    {
                        if (IsProxyComponent(process.ProcessName))
                            proxyPids[process.Id] = process.ProcessName;
                    }
                    catch (InvalidOperationException) { }
                }
            }
            finally { foreach (Process process in processes) process.Dispose(); }
            if (proxyPids.Count == 0) return;

            CheckOwnedTcpListeners(2, 24, 20, 8, proxyPids);  // AF_INET
            CheckOwnedTcpListeners(23, 56, 52, 20, proxyPids); // AF_INET6
        }

        private static void CheckOwnedTcpListeners(int family, int rowSize, int pidOffset, int portOffset, Dictionary<int, string> proxyPids)
        {
            int size = 0;
            GetExtendedTcpTable(IntPtr.Zero, ref size, false, family, 3, 0); // TCP_TABLE_OWNER_PID_LISTENER
            if (size <= 4) return;
            IntPtr buffer = Marshal.AllocHGlobal(size);
            try
            {
                if (GetExtendedTcpTable(buffer, ref size, false, family, 3, 0) != 0) return;
                int count = Marshal.ReadInt32(buffer);
                for (int i = 0; i < count; i++)
                {
                    IntPtr row = IntPtr.Add(buffer, 4 + i * rowSize);
                    int pid = Marshal.ReadInt32(row, pidOffset);
                    string owner;
                    if (!proxyPids.TryGetValue(pid, out owner)) continue;
                    int rawPort = Marshal.ReadInt32(row, portOffset);
                    int port = ((rawPort & 0xFF) << 8) | ((rawPort >> 8) & 0xFF);
                    throw new InvalidOperationException("代理组件 " + owner + " (PID " + pid + ") 仍在监听本地端口 " + port + "。");
                }
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
    }
}

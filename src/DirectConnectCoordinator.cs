using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading;
using Microsoft.Win32;

namespace SteamDirect
{
    internal sealed class DirectConnectPreparation
    {
        internal string SteamPath;
        internal ProxyAppShutdown.DetectionResult Detection;
    }

    internal static class DirectConnectCoordinator
    {
        internal static DirectConnectPreparation Prepare(Action<int, string> advanceStep, Action<string> log)
        {
            advanceStep(0, "检查 Steam 和游戏状态…");
            if (IsProcessRunning("GameOverlayUI") || SteamGameDiscovery.IsSteamGameActive())
                throw new InvalidOperationException("检测到 Steam 游戏或覆盖层，或无法确认游戏已退出。请退出游戏后重试。");

            string steamPath = FindSteamExecutable();
            if (string.IsNullOrEmpty(steamPath))
                throw new InvalidOperationException("未找到 Steam 安装路径。请先正常打开一次 Steam，确认注册表安装路径。软件不会启动未知文件。");
            log("找到 Steam：" + steamPath);

            using (SteamTrust.OpenVerified(steamPath)) { }
            ProxySettings.CheckPrerequisites();
            ProxySettings.CheckMachineWinInetPolicy();
            var detection = ProxyAppShutdown.DetectRunning();
            return new DirectConnectPreparation { SteamPath = steamPath, Detection = detection };
        }

        internal static void Execute(
            string steamPath,
            HashSet<string> approvedApps,
            Action<int, string> advanceStep,
            Action<string> log)
        {
            var session = new ProxySession(ProxySession.BackupPath, new WindowsProxyAccess());
            var ports = session.LocalProxyPorts;
            Action verifyDirect = () => ProxySettings.CheckDirect(ports);
            log("已保存恢复点，开始本机严格直连流程。");

            try
            {
                advanceStep(1, "正在关闭需代理应用与 FlClash…");
                if (approvedApps != null && approvedApps.Count > 0)
                    ProxyAppShutdown.CloseApproved(approvedApps, log);
                else
                    ProxyAppShutdown.CheckStopped();

                FlClashShutdown.Run(log);

                advanceStep(2, "正在清除系统代理并核验零代理…");
                ProxySettings.SetWinInetDirect();
                log("系统代理已关闭（含代理服务器、旁路与自动配置脚本）。");
                ProxySettings.CleanLocalEnvironmentProxy(log);
                ProxySettings.FlushDnsCache(log);
                ProxySettings.WaitForDirectReady(ports, 4000, log);
                log("代理、服务、端口、VPN、出口路由与 DNS 检查通过。");
                log(ProxySettings.VerificationScopeSummary);

                advanceStep(3, "正在安全退出 Steam…");
                ShutdownSteam(steamPath, log);

                advanceStep(4, "启动前连续复检零代理…");
                ProxySession.VerifyStable(verifyDirect, () => Thread.Sleep(450));
                log("连续复检通过，准备启动 Steam。");

                var start = new ProcessStartInfo(steamPath);
                start.WorkingDirectory = Path.GetDirectoryName(steamPath);
                start.UseShellExecute = false;
                foreach (string name in ProxySettings.ProxyVariableNames)
                    start.EnvironmentVariables.Remove(name);

                using (SteamTrust.OpenVerified(steamPath))
                {
                    ProxySession.VerifyAndLaunch(() =>
                    {
                        ProxyAppShutdown.CheckStopped();
                        verifyDirect();
                        if (SteamGameDiscovery.IsSteamGameActive())
                            throw new InvalidOperationException("游戏已启动或无法确认游戏状态，已取消重启。");
                    }, () =>
                    {
                        advanceStep(4, "正在启动 Steam…");
                        using (Process launched = Process.Start(start))
                        {
                            if (launched == null) throw new InvalidOperationException("Steam 启动请求失败。");
                            log("Steam 进程启动请求已提交，PID=" + launched.Id);
                            if (launched.WaitForExit(2000) && !IsSteamClientRunning(steamPath))
                                throw new InvalidOperationException("Steam 启动后立即退出，退出码：" + launched.ExitCode + "。");
                            log("已确认 Steam 客户端进程正在运行。");
                        }
                    });
                }
                session.Complete();
            }
            catch (Exception failure)
            {
                try
                {
                    session.Rollback();
                    log("已恢复到本次操作前的代理设置；如 FlClash 已退出，请重新打开。");
                }
                catch (Exception recovery)
                {
                    throw new InvalidOperationException(
                        "流程停止：" + failure.Message + "\n自动回滚未完成：" + recovery.Message + "\n备份已保留，请查看日志并重新打开代理软件。",
                        new AggregateException(failure, recovery));
                }
                throw;
            }

            // Steam is live. Never restore proxy settings underneath the running client.
            advanceStep(5, "正在复核 Steam 启动后的零代理状态…");
            try
            {
                ProxyAppShutdown.CheckStopped();
                verifyDirect();
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("Steam 已启动，直连复检未通过：" + ex.Message, ex);
            }
            log("Steam 启动后直连复检通过。" + ProxySettings.VerificationScopeSummary);
        }

        private static bool IsProcessRunning(string name)
        {
            Process[] processes = Process.GetProcessesByName(name);
            try { return processes.Length != 0; }
            finally { foreach (Process process in processes) process.Dispose(); }
        }

        private static void WaitForProcessesToExit(string name, int timeoutMs)
        {
            var stopwatch = Stopwatch.StartNew();
            while (stopwatch.ElapsedMilliseconds < timeoutMs)
            {
                if (!IsProcessRunning(name)) return;
                Thread.Sleep(250);
            }
        }

        private static void ShutdownSteam(string steamPath, Action<string> log)
        {
            if (IsProcessRunning("GameOverlayUI") || SteamGameDiscovery.IsSteamGameActive())
                throw new InvalidOperationException("检测到游戏正在运行；不会关闭 Steam。请先退出游戏。");
            if (!IsProcessRunning("steam"))
            {
                log("Steam 原本未运行，不需要关闭。");
                return;
            }
            log("通过 Steam 的 -shutdown 参数请求正常退出。");
            try
            {
                using (SteamTrust.OpenVerified(steamPath))
                using (Process p = Process.Start(new ProcessStartInfo(steamPath, "-shutdown")
                {
                    WorkingDirectory = Path.GetDirectoryName(steamPath),
                    UseShellExecute = false,
                    CreateNoWindow = true
                })) { }
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("无法发送 Steam 退出请求：" + ex.Message, ex);
            }
            WaitForProcessesToExit("steam", 16000);
            if (IsProcessRunning("steam"))
                throw new InvalidOperationException("Steam 未能正常退出。请在任务栏托盘中右键 Steam → 退出，然后重新点击按钮（不会强杀 Steam 或游戏）。");
            Thread.Sleep(1000);
            log("Steam 已退出。");
        }

        private static bool IsSteamClientRunning(string steamPath)
        {
            Process[] processes = Process.GetProcessesByName("steam");
            try
            {
                foreach (Process process in processes)
                {
                    try
                    {
                        if (string.Equals(process.MainModule.FileName, steamPath, StringComparison.OrdinalIgnoreCase))
                            return true;
                    }
                    catch (Win32Exception) { }
                    catch (InvalidOperationException) { }
                }
                return false;
            }
            finally { foreach (Process process in processes) process.Dispose(); }
        }

        internal static string FindSteamExecutable()
        {
            var running = Process.GetProcessesByName("steam");
            try
            {
                foreach (Process process in running)
                {
                    try
                    {
                        var module = process.MainModule;
                        string live = module == null ? null : module.FileName;
                        if (File.Exists(live) && string.Equals(Path.GetFileName(live), "steam.exe", StringComparison.OrdinalIgnoreCase))
                            return Path.GetFullPath(live);
                    }
                    catch (Win32Exception) { }
                    catch (InvalidOperationException) { }
                }
            }
            finally { foreach (Process process in running) process.Dispose(); }

            var candidates = new List<string>();
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam"))
                {
                    if (key != null)
                    {
                        string steamExe = key.GetValue("SteamExe") as string;
                        string steamPath = key.GetValue("SteamPath") as string;
                        if (!string.IsNullOrEmpty(steamExe)) candidates.Add(steamExe);
                        if (!string.IsNullOrEmpty(steamPath)) candidates.Add(Path.Combine(steamPath.Replace('/', '\\'), "steam.exe"));
                    }
                }
            }
            catch { }

            string[] roots = {
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                @"C:\Steam", @"D:\Steam", @"E:\Steam"
            };
            foreach (string root in roots)
                if (!string.IsNullOrEmpty(root)) candidates.Add(Path.Combine(root, "Steam", "steam.exe"));
            candidates.Add(@"C:\Steam\steam.exe");
            candidates.Add(@"D:\Steam\steam.exe");
            candidates.Add(@"E:\Steam\steam.exe");

            foreach (string candidate in candidates)
            {
                try
                {
                    string expanded = Environment.ExpandEnvironmentVariables(candidate.Trim('"'));
                    if (File.Exists(expanded) && string.Equals(Path.GetFileName(expanded), "steam.exe", StringComparison.OrdinalIgnoreCase))
                        return Path.GetFullPath(expanded);
                }
                catch { }
            }
            return null;
        }
    }
}

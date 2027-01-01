using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.ServiceProcess;
using System.Threading;
using Microsoft.Win32;

namespace SteamDirect
{
    internal static class FlClashShutdown
    {
        internal const string HelperServiceName = "FlClashHelperService";
        private static readonly string[] ProcessNames = { "FlClash", "FlClashCore", "FlClashHelperService" };

        internal static bool IsAllowed(string processName, string executable, ISet<string> folders)
        {
            if (string.IsNullOrWhiteSpace(executable) || !Path.IsPathRooted(executable)) return false;
            if (!string.Equals(processName, "FlClash", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(processName, "FlClashCore", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(processName, "FlClashHelperService", StringComparison.OrdinalIgnoreCase))
                return false;
            try
            {
                return string.Equals(Path.GetFileName(executable), processName + ".exe", StringComparison.OrdinalIgnoreCase) &&
                    folders.Contains(Path.GetDirectoryName(Path.GetFullPath(executable)));
            }
            catch (ArgumentException) { return false; }
            catch (NotSupportedException) { return false; }
            catch (PathTooLongException) { return false; }
        }

        internal static string ExtractExecutableFromImagePath(string imagePath)
        {
            if (string.IsNullOrWhiteSpace(imagePath)) return null;
            string trimmed = imagePath.Trim();
            if (trimmed.StartsWith("\"", StringComparison.Ordinal))
            {
                int closing = trimmed.IndexOf('"', 1);
                if (closing <= 1) return null;
                trimmed = trimmed.Substring(1, closing - 1);
            }
            else
            {
                int exeIndex = trimmed.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
                if (exeIndex > 0) trimmed = trimmed.Substring(0, exeIndex + 4);
            }
            try
            {
                string expanded = Environment.ExpandEnvironmentVariables(trimmed);
                if (!Path.IsPathRooted(expanded)) return null;
                return Path.GetFullPath(expanded);
            }
            catch (ArgumentException) { return null; }
            catch (NotSupportedException) { return null; }
            catch (PathTooLongException) { return null; }
        }

        private static HashSet<string> BuildTrustedFolders()
        {
            var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                @"D:\FlClash",
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "FlClash"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "FlClash")
            };
            // Also trust the verified folder registered by the Windows FlClashHelperService entry.
            try
            {
                using (var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + HelperServiceName))
                {
                    if (key != null)
                    {
                        string exe = ExtractExecutableFromImagePath(key.GetValue("ImagePath") as string);
                        if (!string.IsNullOrEmpty(exe) &&
                            string.Equals(Path.GetFileName(exe), HelperServiceName + ".exe", StringComparison.OrdinalIgnoreCase) &&
                            FilePathSafety.NoReparseAncestors(exe))
                        {
                            string dir = Path.GetDirectoryName(exe);
                            if (!string.IsNullOrEmpty(dir)) folders.Add(dir);
                        }
                    }
                }
            }
            catch (System.Security.SecurityException) { }
            catch (UnauthorizedAccessException) { }
            return folders;
        }

        private sealed class Target
        {
            internal int Id;
            internal long Started;
            internal string Path, Name;
        }

        private static List<Target> Snapshot(HashSet<string> folders, string[] namesToCheck)
        {
            var result = new List<Target>();
            foreach (string name in namesToCheck)
            {
                foreach (var process in Process.GetProcessesByName(name))
                {
                    using (process)
                    {
                        try
                        {
                            var info = ProxyAppShutdown.TryInspectProcess(process.Id);
                            if (info == null) continue;
                            if (!IsAllowed(name, info.Path, folders) || !FilePathSafety.NoReparseAncestors(info.Path))
                                throw new InvalidOperationException("无法确认 " + name + " 的可信安装位置。请手动退出自定义目录中的 FlClash 和内核后重试；未关闭未知程序。");
                            result.Add(new Target { Id = info.Id, Started = info.Started, Path = info.Path, Name = name });
                        }
                        catch (ArgumentException) { }
                        catch (Win32Exception ex)
                        {
                            if (ProxyAppShutdown.IsTransientProcessError(ex.NativeErrorCode)) throw;
                            throw new InvalidOperationException("无法确认 FlClash 进程身份（错误码 " + ex.NativeErrorCode + "），请手动退出后重试。", ex);
                        }
                    }
                }
            }
            result.Sort((left, right) =>
            {
                int leftRank = ProcessRank(left.Name);
                int rightRank = ProcessRank(right.Name);
                if (leftRank != rightRank) return leftRank.CompareTo(rightRank);
                return left.Id.CompareTo(right.Id);
            });
            return result;
        }

        private static int ProcessRank(string name)
        {
            if (string.Equals(name, "FlClash", StringComparison.OrdinalIgnoreCase)) return 0;
            if (string.Equals(name, "FlClashHelperService", StringComparison.OrdinalIgnoreCase)) return 1;
            return 2;
        }

        private static ServiceControllerStatus? QueryHelperServiceStatus()
        {
            try
            {
                using (var service = new ServiceController(HelperServiceName))
                    return service.Status;
            }
            catch (InvalidOperationException) { return null; }
            catch (Win32Exception) { return null; }
        }

        private static void StopHelperServiceDirect()
        {
            using (var service = new ServiceController(HelperServiceName))
            {
                if (service.Status == ServiceControllerStatus.Stopped) return;
                if (service.Status != ServiceControllerStatus.StopPending)
                    service.Stop();
            }
        }

        private static bool StopHelperServiceElevated()
        {
            string scPath = Path.Combine(Environment.SystemDirectory, "sc.exe");
            var psi = new ProcessStartInfo(scPath, "stop " + HelperServiceName)
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            };
            try
            {
                using (var proc = Process.Start(psi))
                {
                    if (proc == null) return false;
                    proc.WaitForExit(10000);
                    return proc.HasExited && (proc.ExitCode == 0 || proc.ExitCode == 1062);
                }
            }
            catch (Win32Exception) { return false; } // User cancelled UAC or elevation unavailable.
        }

        internal static void StopHelperServiceCore(
            Func<ServiceControllerStatus?> queryStatus,
            Action directStop,
            Func<bool> elevatedStop,
            Action<int> wait,
            Func<long> elapsed,
            Action<string> log)
        {
            var initial = queryStatus();
            if (!initial.HasValue) return;
            if (initial.Value == ServiceControllerStatus.Stopped)
            {
                log("FlClashHelperService 后台服务已处于停止状态。");
                return;
            }

            log("检测到 FlClashHelperService 后台服务正在运行，正在停止以彻底清理后台残留…");
            bool needsElevation = false;
            try
            {
                directStop();
            }
            catch (InvalidOperationException) { needsElevation = true; }
            catch (Win32Exception) { needsElevation = true; }

            if (needsElevation)
            {
                log("当前权限无法直接停止 FlClashHelperService，正在请求管理员权限停止该服务…");
                if (!elevatedStop())
                    throw new InvalidOperationException("未能停止 FlClashHelperService 后台服务（需要管理员权限）。请允许管理员授权或手动停止该服务后重试。");
            }

            while (true)
            {
                var status = queryStatus();
                if (!status.HasValue || status.Value == ServiceControllerStatus.Stopped)
                {
                    log("已停止 FlClashHelperService 后台服务（保留服务安装与配置，下次打开 FlClash 可正常恢复）。");
                    return;
                }
                if (elapsed() >= 8000)
                    throw new InvalidOperationException("FlClashHelperService 后台服务未能按时停止（当前状态：" + status.Value + "）。请手动停止后重试。");
                wait(200);
            }
        }

        private static void TerminateMatchingProcesses(HashSet<string> folders, string[] names, Action<string> log)
        {
            var watch = Stopwatch.StartNew();
            Win32Exception lastError = null;
            while (true)
            {
                List<Target> targets;
                try
                {
                    targets = Snapshot(folders, names);
                    lastError = null;
                }
                catch (Win32Exception ex)
                {
                    lastError = ex;
                    if (watch.ElapsedMilliseconds >= 8000)
                        throw new InvalidOperationException("FlClash 进程状态复查超时（错误码 " + ex.NativeErrorCode + "），已停止后续步骤。", ex);
                    Thread.Sleep(200);
                    continue;
                }

                if (targets.Count == 0) return;
                if (watch.ElapsedMilliseconds >= 8000)
                {
                    var remaining = new List<string>();
                    foreach (var t in targets) remaining.Add(t.Name + "(PID " + t.Id + ")");
                    throw new InvalidOperationException("FlClash 后台进程未能结束：" + string.Join("、", remaining) + "，已停止后续步骤。", lastError);
                }

                foreach (var target in targets)
                {
                    try
                    {
                        ProxyAppShutdown.KillVerified(
                            new ProxyAppShutdown.AppProcess { Id = target.Id, Started = target.Started, Path = target.Path, Name = target.Name },
                            path => IsAllowed(target.Name, path, folders));
                        log("已结束 " + target.Name + "（PID " + target.Id + "）。");
                    }
                    catch (Win32Exception ex)
                    {
                        lastError = ex;
                    }
                }
                Thread.Sleep(150);
            }
        }

        internal static void Run(Action<string> log)
        {
            var folders = BuildTrustedFolders();

            // Step 1: Close FlClash GUI first so it won't relaunch the service or core.
            TerminateMatchingProcesses(folders, new[] { "FlClash" }, log);

            // Step 2: Stop FlClashHelperService so service/TUN mode cannot respawn FlClashCore or hold local listeners.
            var serviceWatch = Stopwatch.StartNew();
            StopHelperServiceCore(QueryHelperServiceStatus, StopHelperServiceDirect, StopHelperServiceElevated,
                Thread.Sleep, () => serviceWatch.ElapsedMilliseconds, log);

            // Step 3: Terminate any remaining FlClash, FlClashCore, or FlClashHelperService processes.
            TerminateMatchingProcesses(folders, ProcessNames, log);

            // Step 4: Stability recheck to ensure nothing auto-respawned.
            Thread.Sleep(400);
            var respawned = Snapshot(folders, ProcessNames);
            if (respawned.Count > 0)
            {
                TerminateMatchingProcesses(folders, ProcessNames, log);
                Thread.Sleep(300);
                respawned = Snapshot(folders, ProcessNames);
                if (respawned.Count > 0)
                    throw new InvalidOperationException("FlClash 后台进程退出后再次自动拉起，请检查 FlClash 自启/服务设置后重试。");
            }

            var serviceAfter = QueryHelperServiceStatus();
            if (serviceAfter.HasValue && serviceAfter.Value != ServiceControllerStatus.Stopped)
                throw new InvalidOperationException("FlClashHelperService 后台服务仍在运行（状态：" + serviceAfter.Value + "），无法确认后台已清理干净。");

            log("已确认 FlClash 主程序、内核与辅助服务均已完全停止；配置与订阅保留。");
        }
    }
}

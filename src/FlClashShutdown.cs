using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.ServiceProcess;
using System.Threading;

namespace SteamDirect
{
    internal static class FlClashShutdown
    {
        internal static bool IsAllowed(string processName, string executable, ISet<string> folders)
        {
            if (string.IsNullOrWhiteSpace(executable) || !Path.IsPathRooted(executable)) return false;
            if (processName != "FlClash" && processName != "FlClashCore") return false;
            try
            {
                return string.Equals(Path.GetFileName(executable), processName + ".exe", StringComparison.OrdinalIgnoreCase) &&
                    folders.Contains(Path.GetDirectoryName(Path.GetFullPath(executable)));
            }
            catch (ArgumentException) { return false; }
            catch (NotSupportedException) { return false; }
            catch (PathTooLongException) { return false; }
        }

        private sealed class Target
        {
            internal int Id;
            internal long Started;
            internal string Path, Name;
        }

        private static List<Target> Snapshot(HashSet<string> folders)
        {
            var result = new List<Target>();
            foreach (string name in new[] { "FlClash", "FlClashCore" })
                foreach (var process in Process.GetProcessesByName(name))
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
                        catch (Win32Exception ex) { throw new InvalidOperationException("无法确认 FlClash 进程身份，请手动退出后重试。", ex); }
                    }
            result.Sort((left, right) =>
            {
                bool leftMain = string.Equals(left.Name, "FlClash", StringComparison.OrdinalIgnoreCase);
                bool rightMain = string.Equals(right.Name, "FlClash", StringComparison.OrdinalIgnoreCase);
                if (leftMain != rightMain) return leftMain ? -1 : 1;
                return left.Id.CompareTo(right.Id);
            });
            return result;
        }

        private static bool IsHelperServiceRunning()
        {
            try
            {
                using (var service = new ServiceController("FlClashHelperService"))
                {
                    return service.Status != ServiceControllerStatus.Stopped;
                }
            }
            catch (InvalidOperationException) { return false; }
            catch (Win32Exception) { return false; }
        }

        internal static void Run(Action<string> log)
        {
            var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                @"D:\FlClash",
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "FlClash"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "FlClash")
            };
            // Never infer trust from the running executable itself or a same-named neighboring file.
            bool helperChecked = false;
            var watch = Stopwatch.StartNew();
            while (true)
            {
                var targets = Snapshot(folders);
                if (targets.Count == 0)
                {
                    if (watch.ElapsedMilliseconds >= 5000) break;
                    Thread.Sleep(300);
                    targets = Snapshot(folders);
                    if (targets.Count == 0) break;
                }
                if (watch.ElapsedMilliseconds >= 5000) throw new InvalidOperationException("FlClash 或内核未结束，已停止后续步骤。");
                if (!helperChecked && IsHelperServiceRunning())
                {
                    helperChecked = true;
                    log("检测到 FlClashHelperService 辅助服务正在运行（普通权限不会停止该系统服务）；将继续通过内核进程、虚拟网卡和本地代理端口核验无代理残留。");
                }
                foreach (var target in targets)
                {
                    ProxyAppShutdown.KillVerified(new ProxyAppShutdown.AppProcess { Id = target.Id, Started = target.Started, Path = target.Path, Name = target.Name },
                        path => IsAllowed(target.Name, path, folders));
                    log("已结束 " + target.Name + "（PID " + target.Id + "）。");
                }
                Thread.Sleep(100);
            }
            if (!helperChecked && IsHelperServiceRunning())
                log("检测到 FlClashHelperService 辅助服务正在运行（普通权限不会停止该系统服务）；将继续通过内核进程、虚拟网卡和本地代理端口核验无代理残留。");
            log("已确认 FlClash 主程序和内核均已退出；配置与订阅保留。");
        }
    }
}

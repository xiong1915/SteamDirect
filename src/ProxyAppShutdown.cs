using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace SteamDirect
{
    internal static class ProxyAppShutdown
    {
        internal const string YouTubeAppId = "Chrome._crx_agimnkijcamfeangaknmldooml";
        internal const string MuseAppId = "Chrome._crx_hichoggbhebcgfpkjmohpcflhh";
        private const string OpenAiPublisher = "_2p2nqsd0c76g0";
        private const string CodexRuntimePublisher = "_3k8sg7r9htsxt";
        private const string MusePublisher = "_8xx8rvfyw5nnt";
        private const uint CloseMessage = 0x0010;
        private const uint InspectAccess = 0x101000; // SYNCHRONIZE | PROCESS_QUERY_LIMITED_INFORMATION
        private const uint TerminateAccess = 0x0001;
        private const int ErrorAccessDenied = 5;
        private const int ErrorGenFailure = 31;
        private const int ErrorInvalidParameter = 87;
        private const int ErrorPartialCopy = 299;

        private static readonly string[] DisplayOrder = { "Antigravity", "Codex", "ChatGPT", "Muse", "YouTube" };

        private static readonly HashSet<string> DedicatedProcessNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Antigravity",
            "ChatGPT",
            "codex",
            "codex-code-mode-host",
            "codex-computer-use-swift",
            "codex-windows-sandbox-service",
            "Muse.Root",
            "Muse.ChromeHost",
            "Muse.FileWorker"
        };

        private static readonly HashSet<string> PrimaryExecutableNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Antigravity.exe",
            "ChatGPT.exe",
            "Muse.Root.exe",
            "codex.exe"
        };

        internal sealed class AppWindow
        {
            internal IntPtr Handle;
            internal uint ProcessId;
            internal string Name, Path, AppId;
            internal long Started;
        }

        internal sealed class AppProcess
        {
            internal int Id;
            internal string Name, Path;
            internal long Started;
        }

        internal sealed class AppSummary
        {
            internal string Name;
            internal int ProcessCount;
            internal int WindowCount;
        }

        internal sealed class DetectionResult
        {
            internal readonly List<AppProcess> Processes = new List<AppProcess>();
            internal readonly List<AppWindow> Windows = new List<AppWindow>();
            internal readonly List<AppSummary> Apps = new List<AppSummary>();
            internal readonly HashSet<string> ApprovedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            internal bool HasRunningApps
            {
                get { return Apps.Count > 0; }
            }
        }

        private delegate bool WindowCallback(IntPtr window, IntPtr state);
        [DllImport("user32.dll", SetLastError = true)] private static extern bool EnumWindows(WindowCallback callback, IntPtr state);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
        [DllImport("user32.dll", SetLastError = true)] private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
        [DllImport("shell32.dll")] private static extern int SHGetPropertyStoreForWindow(IntPtr window, ref Guid interfaceId, [MarshalAs(UnmanagedType.Interface)] out PropertyStore store);
        [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PropertyValue value);

        [StructLayout(LayoutKind.Sequential)] private struct PropertyKey { internal Guid Format; internal uint Id; }
        [StructLayout(LayoutKind.Explicit, Size = 24)] private struct PropertyValue
        {
            [FieldOffset(0)] internal ushort Type;
            [FieldOffset(8)] internal IntPtr String;
        }
        [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface PropertyStore
        {
            [PreserveSig] int GetCount(out uint count);
            [PreserveSig] int GetAt(uint index, out PropertyKey key);
            [PreserveSig] int GetValue(ref PropertyKey key, out PropertyValue value);
        }

        internal static string DisplayName(string appName)
        {
            if (string.Equals(appName, "Antigravity", StringComparison.OrdinalIgnoreCase)) return "反重力（Antigravity）";
            if (string.Equals(appName, "Codex", StringComparison.OrdinalIgnoreCase)) return "Codex";
            if (string.Equals(appName, "ChatGPT", StringComparison.OrdinalIgnoreCase)) return "ChatGPT";
            if (string.Equals(appName, "Muse", StringComparison.OrdinalIgnoreCase)) return "Muse";
            if (string.Equals(appName, "YouTube", StringComparison.OrdinalIgnoreCase)) return "YouTube（Chrome 应用）";
            return appName;
        }

        internal static bool IsDedicatedProcessName(string processName)
        {
            return !string.IsNullOrWhiteSpace(processName) && DedicatedProcessNames.Contains(processName);
        }

        internal static bool IsPrimaryExecutable(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            return PrimaryExecutableNames.Contains(Path.GetFileName(path));
        }

        internal static bool IsTransientProcessError(int nativeError)
        {
            return nativeError == ErrorAccessDenied || nativeError == ErrorPartialCopy ||
                nativeError == ErrorGenFailure || nativeError == ErrorInvalidParameter;
        }

        internal static string Identify(string path, string appId, string localApps, string programFiles)
        {
            return Identify(path, appId, localApps, programFiles, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
        }

        internal static string Identify(string path, string appId, string localApps, string programFiles, string programFilesX86)
        {
            if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(localApps) || string.IsNullOrEmpty(programFiles) || !Path.IsPathRooted(path)) return null;
            try { if (!string.Equals(path, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase)) return null; }
            catch (ArgumentException) { return null; }
            catch (NotSupportedException) { return null; }
            catch (PathTooLongException) { return null; }

            string executable = Path.GetFileName(path);
            bool isExe = path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);

            if (isExe &&
                (FilePathSafety.IsInside(Path.Combine(localApps, "Programs", "antigravity"), path) ||
                 FilePathSafety.IsInside(Path.Combine(programFiles, "Antigravity"), path)))
                return "Antigravity";

            if (isExe && FilePathSafety.IsInside(Path.Combine(localApps, "OpenAI", "Codex"), path))
                return "Codex";

            if (isExe)
            {
                string windowsApps = Path.Combine(programFiles, "WindowsApps") + Path.DirectorySeparatorChar;
                if (path.StartsWith(windowsApps, StringComparison.OrdinalIgnoreCase))
                {
                    string package = path.Substring(windowsApps.Length).Split(Path.DirectorySeparatorChar)[0];
                    if (package.StartsWith("OpenAI.Codex_", StringComparison.OrdinalIgnoreCase) &&
                        package.EndsWith(OpenAiPublisher, StringComparison.OrdinalIgnoreCase)) return "Codex";
                    if (package.StartsWith("OpenAI.CodexPrimaryRuntime.", StringComparison.OrdinalIgnoreCase) &&
                        package.EndsWith(CodexRuntimePublisher, StringComparison.OrdinalIgnoreCase)) return "Codex";
                    if (package.StartsWith("OpenAI.ChatGPT-Desktop_", StringComparison.OrdinalIgnoreCase) &&
                        package.EndsWith(OpenAiPublisher, StringComparison.OrdinalIgnoreCase)) return "ChatGPT";
                    if (package.StartsWith("Facebook.Muse_", StringComparison.OrdinalIgnoreCase) &&
                        package.EndsWith(MusePublisher, StringComparison.OrdinalIgnoreCase)) return "Muse";
                }
            }

            if (string.Equals(executable, "chrome.exe", StringComparison.OrdinalIgnoreCase) && IsTrustedChromePath(path, localApps, programFiles, programFilesX86))
            {
                if (string.Equals(appId, YouTubeAppId, StringComparison.OrdinalIgnoreCase)) return "YouTube";
                if (string.Equals(appId, MuseAppId, StringComparison.OrdinalIgnoreCase)) return "Muse";
            }

            return null;
        }

        private static bool IsTrustedChromePath(string path, string localApps, string programFiles, string programFilesX86)
        {
            if (string.Equals(path, Path.Combine(programFiles, "Google", "Chrome", "Application", "chrome.exe"), StringComparison.OrdinalIgnoreCase)) return true;
            if (!string.IsNullOrEmpty(programFilesX86) &&
                string.Equals(path, Path.Combine(programFilesX86, "Google", "Chrome", "Application", "chrome.exe"), StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(path, Path.Combine(localApps, "Google", "Chrome", "Application", "chrome.exe"), StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static string ReadAppId(IntPtr window)
        {
            Guid interfaceId = typeof(PropertyStore).GUID;
            PropertyStore store;
            if (SHGetPropertyStoreForWindow(window, ref interfaceId, out store) != 0 || store == null) return null;
            try
            {
                var key = new PropertyKey { Format = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), Id = 5 };
                PropertyValue value;
                int result = store.GetValue(ref key, out value);
                try { return result == 0 && value.Type == 31 ? Marshal.PtrToStringUni(value.String) : null; }
                finally { PropVariantClear(ref value); }
            }
            finally { Marshal.ReleaseComObject(store); }
        }

        private static List<AppWindow> FindChromeAppWindows()
        {
            var windows = new List<AppWindow>();
            string localApps = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);

            if (!EnumWindows((window, state) =>
            {
                uint pid;
                if (GetWindowThreadProcessId(window, out pid) == 0 || pid == 0) return true;
                string name = null;
                try
                {
                    using (var process = Process.GetProcessById((int)pid))
                        name = process.ProcessName;
                }
                catch (ArgumentException) { return true; }
                catch (InvalidOperationException) { return true; }
                catch (Win32Exception) { return true; }

                if (!string.Equals(name, "chrome", StringComparison.OrdinalIgnoreCase)) return true;

                AppProcess info = null;
                try { info = Inspect((int)pid, null); }
                catch (ArgumentException) { return true; }
                catch (Win32Exception) { return true; }
                if (info == null || string.IsNullOrEmpty(info.Path)) return true;

                string appId = null;
                try { appId = ReadAppId(window); }
                catch (COMException) { }
                string app = Identify(info.Path, appId, localApps, programFiles, programFilesX86);
                if (app != null && FilePathSafety.NoReparseAncestors(info.Path))
                {
                    windows.Add(new AppWindow { Handle = window, ProcessId = pid, Name = app, Path = info.Path, AppId = appId, Started = info.Started });
                }
                return true;
            }, IntPtr.Zero)) throw new Win32Exception(Marshal.GetLastWin32Error(), "无法枚举需要关闭的应用窗口。");
            return windows;
        }

        // Only send WM_CLOSE to visible top-level windows to avoid spamming hidden helper/message windows.
        private static List<AppWindow> FindVisibleAppWindows(List<AppProcess> processes, HashSet<string> allowedApps)
        {
            var byPid = new Dictionary<uint, AppProcess>();
            foreach (var process in processes)
            {
                if (allowedApps == null || allowedApps.Contains(process.Name))
                    byPid[(uint)process.Id] = process;
            }
            var windows = new List<AppWindow>();
            if (byPid.Count == 0) return windows;
            if (!EnumWindows((window, state) =>
            {
                if (!IsWindowVisible(window)) return true;
                uint pid;
                if (GetWindowThreadProcessId(window, out pid) == 0) return true;
                AppProcess target;
                if (byPid.TryGetValue(pid, out target))
                    windows.Add(new AppWindow { Handle = window, ProcessId = pid, Name = target.Name, Path = target.Path, Started = target.Started });
                return true;
            }, IntPtr.Zero)) throw new Win32Exception(Marshal.GetLastWin32Error(), "无法枚举需要关闭的桌面应用窗口。");
            return windows;
        }

        private static bool ProcessAlreadyExited(int pid)
        {
            try
            {
                using (var process = Process.GetProcessById(pid))
                    return process.HasExited;
            }
            catch (ArgumentException) { return true; }
            catch (InvalidOperationException) { return true; }
            catch (Win32Exception) { return false; }
        }

        private static List<AppProcess> FindProcesses(bool propagateTransientAsWin32 = false)
        {
            var result = new List<AppProcess>();
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string programsX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            int currentPid = Process.GetCurrentProcess().Id;

            Process[] processes = Process.GetProcesses();
            try
            {
                foreach (var process in processes)
                {
                    int pid;
                    string name;
                    try
                    {
                        pid = process.Id;
                        if (pid == 0 || pid == 4 || pid == currentPid) continue;
                        name = process.ProcessName;
                    }
                    catch (InvalidOperationException) { continue; }
                    catch (Win32Exception) { continue; }

                    bool dedicated = IsDedicatedProcessName(name);
                    AppProcess info;
                    try
                    {
                        info = Inspect(pid, null);
                    }
                    catch (ArgumentException) { continue; }
                    catch (Win32Exception ex)
                    {
                        if (!dedicated) continue;
                        if (ProcessAlreadyExited(pid)) continue;
                        if (propagateTransientAsWin32 && IsTransientProcessError(ex.NativeErrorCode))
                            throw new Win32Exception(ex.NativeErrorCode, "进程 " + name + " (PID " + pid + ") 暂无法检查（可能正在退出，错误码 " + ex.NativeErrorCode + "）。");
                        throw new InvalidOperationException("无法检查 " + name + " 后台进程（PID " + pid + "，错误码 " + ex.NativeErrorCode + "），已停止直连流程。", ex);
                    }

                    if (info == null) continue;
                    string app = Identify(info.Path, null, local, programs, programsX86);
                    if (app != null)
                    {
                        if (!FilePathSafety.NoReparseAncestors(info.Path))
                            throw new InvalidOperationException("发现含重解析路径的 " + name + " 进程，已停止直连流程。");
                        info.Name = app;
                        result.Add(info);
                    }
                    else if (dedicated)
                    {
                        throw new InvalidOperationException("发现身份未能确认的 " + name + " 进程（PID " + pid + "），已停止直连流程。");
                    }
                }
            }
            finally
            {
                foreach (var process in processes) process.Dispose();
            }

            result.Sort((left, right) =>
            {
                bool leftPrimary = IsPrimaryExecutable(left.Path);
                bool rightPrimary = IsPrimaryExecutable(right.Path);
                if (leftPrimary != rightPrimary) return leftPrimary ? -1 : 1;
                return left.Id.CompareTo(right.Id);
            });
            return result;
        }

        private static List<AppProcess> FindProcessesResilient()
        {
            Win32Exception lastError = null;
            for (int attempt = 0; attempt < 4; attempt++)
            {
                try { return FindProcesses(true); }
                catch (Win32Exception ex)
                {
                    lastError = ex;
                    if (attempt < 3) Thread.Sleep(150);
                }
            }
            throw new InvalidOperationException("无法检查需代理软件后台进程：" + lastError.Message, lastError);
        }

        internal static DetectionResult DetectRunning()
        {
            var result = new DetectionResult();
            result.Processes.AddRange(FindProcessesResilient());
            result.Windows.AddRange(FindChromeAppWindows());

            var processCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var windowCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var allNames = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var process in result.Processes)
            {
                int count;
                processCounts.TryGetValue(process.Name, out count);
                processCounts[process.Name] = count + 1;
                if (seen.Add(process.Name)) allNames.Add(process.Name);
            }
            foreach (var window in result.Windows)
            {
                int count;
                windowCounts.TryGetValue(window.Name, out count);
                windowCounts[window.Name] = count + 1;
                if (seen.Add(window.Name)) allNames.Add(window.Name);
            }

            foreach (string ordered in DisplayOrder)
            {
                if (!seen.Contains(ordered)) continue;
                int pCount, wCount;
                processCounts.TryGetValue(ordered, out pCount);
                windowCounts.TryGetValue(ordered, out wCount);
                result.Apps.Add(new AppSummary { Name = ordered, ProcessCount = pCount, WindowCount = wCount });
                result.ApprovedNames.Add(ordered);
            }
            foreach (string extra in allNames)
            {
                if (result.ApprovedNames.Contains(extra)) continue;
                int pCount, wCount;
                processCounts.TryGetValue(extra, out pCount);
                windowCounts.TryGetValue(extra, out wCount);
                result.Apps.Add(new AppSummary { Name = extra, ProcessCount = pCount, WindowCount = wCount });
                result.ApprovedNames.Add(extra);
            }
            return result;
        }

        internal static string FormatAppList(DetectionResult detection)
        {
            var names = new List<string>();
            foreach (var app in detection.Apps) names.Add(DisplayName(app.Name));
            return string.Join("、", names);
        }

        internal static string BuildConfirmationMessage(DetectionResult detection)
        {
            var builder = new StringBuilder();
            builder.Append("检测到以下需要代理的软件正在运行：\r\n\r\n");
            foreach (var app in detection.Apps)
            {
                var details = new List<string>();
                if (app.ProcessCount > 0) details.Add(app.ProcessCount + " 个进程");
                if (app.WindowCount > 0) details.Add(app.WindowCount + " 个窗口");
                builder.Append("• ");
                builder.Append(DisplayName(app.Name));
                if (details.Count > 0)
                {
                    builder.Append("（");
                    builder.Append(string.Join("，", details));
                    builder.Append("）");
                }
                builder.Append("\r\n");
            }
            builder.Append("\r\n同意后将关闭上述软件及其所有后台进程，未保存的内容可能丢失。");
            builder.Append("\r\n如果选择“取消”，将保留这些软件且不会执行直连。");
            return builder.ToString();
        }

        internal static bool ConfirmAndClose(
            Func<DetectionResult> detect,
            Func<DetectionResult, bool> confirm,
            Action<HashSet<string>> closeApproved,
            Action checkStopped,
            Action<string> log)
        {
            var detection = detect();
            if (!detection.HasRunningApps)
            {
                checkStopped();
                return true;
            }
            if (!confirm(detection))
            {
                log("用户未同意关闭以下需代理软件，已取消直连：" + FormatAppList(detection));
                return false;
            }
            var approved = new HashSet<string>(detection.ApprovedNames, StringComparer.OrdinalIgnoreCase);
            log("用户已同意关闭以下需代理软件及其后台进程：" + FormatAppList(detection));
            closeApproved(approved);
            checkStopped();
            return true;
        }

        internal static bool SameIdentity(int id, long started, string path, int actualId, long actualStarted, string actualPath)
        {
            return id > 0 && started > 0 && !string.IsNullOrWhiteSpace(path) && id == actualId &&
                started == actualStarted && string.Equals(path, actualPath, StringComparison.OrdinalIgnoreCase);
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int processId);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool QueryFullProcessImageName(SafeProcessHandle process, int flags, StringBuilder path, ref int size);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetProcessTimes(SafeProcessHandle process, out long created, out long exited, out long kernel, out long user);
        [DllImport("kernel32.dll")]
        private static extern uint WaitForSingleObject(SafeProcessHandle process, uint milliseconds);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool TerminateProcess(SafeProcessHandle process, uint exitCode);

        private static AppProcess ReadIdentity(int id, SafeProcessHandle handle)
        {
            if (WaitForSingleObject(handle, 0) == 0) return null;
            var path = new StringBuilder(32768);
            int size = path.Capacity;
            long created, exited, kernel, user;
            if (!QueryFullProcessImageName(handle, 0, path, ref size) ||
                !GetProcessTimes(handle, out created, out exited, out kernel, out user))
            {
                int error = Marshal.GetLastWin32Error();
                if (WaitForSingleObject(handle, 0) == 0) return null;
                throw new Win32Exception(error);
            }
            return exited != 0 ? null : new AppProcess { Id = id, Path = path.ToString(), Started = DateTime.FromFileTimeUtc(created).Ticks };
        }

        private static AppProcess Inspect(int id, Action<SafeProcessHandle, AppProcess> use)
        {
            uint access = InspectAccess | (use == null ? 0 : TerminateAccess);
            using (var handle = OpenProcess(access, false, id))
            {
                if (handle.IsInvalid)
                {
                    int error = Marshal.GetLastWin32Error();
                    if (error == ErrorInvalidParameter) return null;
                    throw new Win32Exception(error);
                }
                var info = ReadIdentity(id, handle);
                if (info != null && use != null) use(handle, info);
                return info;
            }
        }

        internal static AppProcess TryInspectProcess(int id)
        {
            return Inspect(id, null);
        }

        internal static void KillVerified(AppProcess target, Func<string, bool> trusted)
        {
            Inspect(target.Id, (handle, actual) =>
            {
                if (!SameIdentity(target.Id, target.Started, target.Path, actual.Id, actual.Started, actual.Path) ||
                    !FilePathSafety.NoReparseAncestors(actual.Path) || !trusted(actual.Path))
                    throw new InvalidOperationException("进程身份已变化，拒绝终止。");
                if (!TerminateProcess(handle, 0))
                {
                    int error = Marshal.GetLastWin32Error();
                    // Dying child processes can return ERROR_ACCESS_DENIED while finishing kernel teardown.
                    if (WaitForSingleObject(handle, 500) == 0) return;
                    string label = string.IsNullOrEmpty(target.Name) ? ("PID " + target.Id) : (DisplayName(target.Name) + " (PID " + target.Id + ")");
                    throw new Win32Exception(error, "无法终止已核实的后台进程 " + label + "（错误码 " + error + "）。");
                }
                WaitForSingleObject(handle, 250);
            });
        }

        // Retries transient Win32 teardown errors across the bounded window instead of aborting on the first dying child process.
        internal static void FinishProcesses(Func<List<AppProcess>> find,
            Action<int> wait, Func<long> elapsed, Action<string> log, Action<AppProcess> force)
        {
            Win32Exception lastTransientError = null;
            while (true)
            {
                List<AppProcess> remaining;
                try
                {
                    remaining = find();
                    lastTransientError = null;
                }
                catch (Win32Exception ex)
                {
                    lastTransientError = ex;
                    if (elapsed() >= 8000)
                        throw new InvalidOperationException("后台进程状态核验超时：" + ex.Message + "。已停止流程，不会启动 Steam。", ex);
                    wait(250);
                    continue;
                }

                if (remaining.Count == 0)
                {
                    log("已确认指定独立应用没有后台进程残留。");
                    return;
                }
                if (elapsed() >= 8000)
                {
                    var items = new List<string>();
                    foreach (var process in remaining)
                        items.Add(DisplayName(process.Name) + "(PID " + process.Id + ")");
                    string extra = lastTransientError == null ? "" : ("（最后错误：" + lastTransientError.Message + "）");
                    throw new InvalidOperationException("仍在运行：" + string.Join("、", items) + extra + "。已停止流程，不会启动 Steam。", lastTransientError);
                }
                foreach (var process in remaining.ToArray())
                {
                    try
                    {
                        force(process);
                    }
                    catch (Win32Exception ex)
                    {
                        lastTransientError = ex;
                        if (!IsTransientProcessError(ex.NativeErrorCode) && elapsed() >= 8000)
                            throw new InvalidOperationException(ex.Message, ex);
                    }
                }
                wait(250);
            }
        }

        private static void EnsureAllApproved(DetectionResult detection, HashSet<string> approvedApps)
        {
            var unexpected = new List<string>();
            foreach (var app in detection.Apps)
            {
                if (approvedApps == null || !approvedApps.Contains(app.Name))
                    unexpected.Add(DisplayName(app.Name));
            }
            if (unexpected.Count > 0)
                throw new InvalidOperationException("检测到未在确认列表中的需代理软件：" + string.Join("、", unexpected) + "。已停止直连流程，请重新点击直连确认。");
        }

        private static List<AppProcess> FindApprovedProcesses(HashSet<string> approvedApps, bool propagateTransient)
        {
            var processes = FindProcesses(propagateTransient);
            var unexpected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var process in processes)
            {
                if (approvedApps == null || !approvedApps.Contains(process.Name))
                    unexpected.Add(DisplayName(process.Name));
            }
            if (unexpected.Count > 0)
                throw new InvalidOperationException("检测到未在确认列表中的需代理软件：" + string.Join("、", unexpected) + "。已停止直连流程，请重新点击直连确认。");
            return processes;
        }

        internal static void CheckStopped()
        {
            var detection = DetectRunning();
            if (detection.HasRunningApps)
                throw new InvalidOperationException("以下需代理软件仍在运行：" + FormatAppList(detection) + "，已阻止启动 Steam。请重新执行直连流程。");
        }

        internal static void CloseApproved(HashSet<string> approvedApps, Action<string> log)
        {
            var detection = DetectRunning();
            EnsureAllApproved(detection, approvedApps);
            if (!detection.HasRunningApps)
            {
                log("未检测到需要关闭的需代理软件。");
                return;
            }

            string localApps = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);

            // Stage 1: Request graceful close for visible desktop app windows, then finish remaining processes.
            var desktopWindows = FindVisibleAppWindows(detection.Processes, approvedApps);
            var notifiedCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var window in desktopWindows)
            {
                uint pid;
                if (GetWindowThreadProcessId(window.Handle, out pid) == 0 || pid != window.ProcessId) continue;
                try
                {
                    var current = Inspect((int)pid, null);
                    if (current == null || !SameIdentity((int)window.ProcessId, window.Started, window.Path, current.Id, current.Started, current.Path)) continue;
                    if (!FilePathSafety.NoReparseAncestors(current.Path)) continue;
                    if (PostMessage(window.Handle, CloseMessage, IntPtr.Zero, IntPtr.Zero))
                    {
                        int c;
                        notifiedCounts.TryGetValue(window.Name, out c);
                        notifiedCounts[window.Name] = c + 1;
                    }
                }
                catch (ArgumentException) { }
                catch (Win32Exception) { }
            }
            if (notifiedCounts.Count > 0)
            {
                var summary = new List<string>();
                foreach (var kv in notifiedCounts)
                    summary.Add(DisplayName(kv.Key) + "（" + kv.Value + " 个窗口）");
                log("已请求正常关闭桌面窗口：" + string.Join("、", summary) + "。");

                var gracefulWatch = Stopwatch.StartNew();
                while (gracefulWatch.ElapsedMilliseconds < 1500)
                {
                    try
                    {
                        if (FindApprovedProcesses(approvedApps, true).Count == 0) break;
                    }
                    catch (Win32Exception) { }
                    Thread.Sleep(150);
                }
            }

            var killedCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var processWatch = Stopwatch.StartNew();
            FinishProcesses(() => FindApprovedProcesses(approvedApps, true), Thread.Sleep, () => processWatch.ElapsedMilliseconds, log, target =>
            {
                KillVerified(target, path => string.Equals(Identify(path, null, localApps, programFiles, programFilesX86), target.Name, StringComparison.OrdinalIgnoreCase));
                int c;
                killedCounts.TryGetValue(target.Name, out c);
                killedCounts[target.Name] = c + 1;
            });
            if (killedCounts.Count > 0)
            {
                var summary = new List<string>();
                foreach (var kv in killedCounts)
                    summary.Add(DisplayName(kv.Key) + "（" + kv.Value + " 个进程）");
                log("已结束后台进程：" + string.Join("、", summary) + "。");
            }

            // Stage 2: Request graceful close for approved Chrome PWA windows (never terminate chrome.exe).
            var targets = FindChromeAppWindows();
            foreach (var target in targets)
            {
                if (!approvedApps.Contains(target.Name))
                    throw new InvalidOperationException("检测到未在确认列表中的需代理软件：" + DisplayName(target.Name) + "。已停止直连流程，请重新点击直连确认。");
                string expectedAppId = string.Equals(target.Name, "YouTube", StringComparison.OrdinalIgnoreCase) ? YouTubeAppId :
                    string.Equals(target.Name, "Muse", StringComparison.OrdinalIgnoreCase) ? MuseAppId : null;
                if (expectedAppId == null) continue;
                try { if (!string.Equals(ReadAppId(target.Handle), expectedAppId, StringComparison.OrdinalIgnoreCase)) continue; }
                catch (COMException) { continue; }
                uint pid;
                if (GetWindowThreadProcessId(target.Handle, out pid) == 0 || pid != target.ProcessId) continue;
                try
                {
                    var current = Inspect((int)pid, null);
                    if (current == null) continue;
                    if (!FilePathSafety.NoReparseAncestors(target.Path) || !SameIdentity((int)target.ProcessId, target.Started, target.Path, current.Id, current.Started, current.Path))
                        throw new InvalidOperationException("应用进程身份已变化，已停止关闭请求。");
                    if (GetWindowThreadProcessId(target.Handle, out pid) == 0 || pid != target.ProcessId)
                        throw new InvalidOperationException("应用窗口归属已变化，已停止关闭请求。");
                    if (PostMessage(target.Handle, CloseMessage, IntPtr.Zero, IntPtr.Zero)) log("已请求正常关闭 " + DisplayName(target.Name) + " 窗口。");
                    else log("关闭请求未送达 " + DisplayName(target.Name) + "，将复查窗口状态。");
                }
                catch (ArgumentException) { }
                catch (Win32Exception ex) { throw new InvalidOperationException("无法确认应用身份；请手动保存并退出后重试。", ex); }
            }

            if (targets.Count > 0)
            {
                var watch = Stopwatch.StartNew();
                while (true)
                {
                    var remaining = FindChromeAppWindows();
                    if (remaining.Count == 0) { log("指定应用窗口已关闭。"); break; }
                    if (watch.ElapsedMilliseconds >= 5000)
                    {
                        var names = new HashSet<string>();
                        foreach (var window in remaining) names.Add(DisplayName(window.Name));
                        throw new InvalidOperationException("仍有应用窗口未关闭：" + string.Join("、", names) + "。请处理应用的保存或退出提示后重试。");
                    }
                    Thread.Sleep(250);
                }
            }

            // Stage 3: Delay briefly and re-verify no background process respawned.
            Thread.Sleep(350);
            CheckStopped();
            log("已复查确认所选需代理软件及后台进程无残留。");
        }

        internal static void Run(Action<string> log)
        {
            var detection = DetectRunning();
            CloseApproved(new HashSet<string>(detection.ApprovedNames, StringComparer.OrdinalIgnoreCase), log);
        }
    }
}

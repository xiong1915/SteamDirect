using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
namespace SteamDirect
{
    internal static class SafetyTests
    {
        internal static int Run()
        {
            assertionCount = 0;
            long elapsed = 0;
            try
            {
                ProxyAppShutdown.FinishProcesses(
                    () => new List<ProxyAppShutdown.AppProcess> { new ProxyAppShutdown.AppProcess { Id = 42, Name = "ChatGPT", Path = @"C:\Unknown\ChatGPT.exe", Started = 1 } },
                    ms => elapsed += ms, () => elapsed, s => { }, process => { });
                throw new Exception("Expected exit timeout.");
            }
            catch (InvalidOperationException) { }
            Assert(elapsed == 8000, "A process surviving direct termination must stop the workflow after the verification timeout.");
            elapsed = 0; int terminated = 0;
            var pending = new List<ProxyAppShutdown.AppProcess> { new ProxyAppShutdown.AppProcess { Id = 99, Name = "ChatGPT", Path = @"C:\known\ChatGPT.exe", Started = 1 } };
            ProxyAppShutdown.FinishProcesses(() => pending, ms => elapsed += ms, () => elapsed, text => { }, process => { terminated++; pending.Clear(); });
            Assert(terminated == 1 && elapsed == 250, "ChatGPT must be terminated on the first pass and checked again.");
            var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"C:\Apps\FlClash" };
            Assert(!FlClashShutdown.IsAllowed("FlClash", @"C:\Apps\FlClash2\FlClash.exe", folders), "Reject sibling prefix.");
            Assert(!FlClashShutdown.IsAllowed("Other", @"C:\Apps\FlClash\Other.exe", folders), "Reject unrelated process.");
            Assert(FlClashShutdown.IsAllowed("FlClashHelperService", @"C:\Apps\FlClash\FlClashHelperService.exe", folders), "Allow trusted FlClashHelperService.");
            Assert(!FlClashShutdown.IsAllowed("FlClashHelperService", @"C:\Apps\FlClash2\FlClashHelperService.exe", folders), "Reject sibling FlClashHelperService.");
            Assert(string.Equals(FlClashShutdown.ExtractExecutableFromImagePath(@"D:\FlClash\FlClashHelperService.exe --owner-sid S-1-5-21"), @"D:\FlClash\FlClashHelperService.exe", StringComparison.OrdinalIgnoreCase), "Extract unquoted service ImagePath.");
            Assert(string.Equals(FlClashShutdown.ExtractExecutableFromImagePath("\"D:\\FlClash\\FlClashHelperService.exe\" --flag"), @"D:\FlClash\FlClashHelperService.exe", StringComparison.OrdinalIgnoreCase), "Extract quoted service ImagePath.");

            // Test transient Win32 teardown error retries inside FinishProcesses (fixes 2026-12-30 & 2027-01-01 hangs).
            elapsed = 0; int findCalls = 0, forceCalls = 0;
            var dyingList = new List<ProxyAppShutdown.AppProcess> { new ProxyAppShutdown.AppProcess { Id = 123, Name = "Antigravity", Path = @"C:\known\Antigravity.exe", Started = 1 } };
            ProxyAppShutdown.FinishProcesses(
                () => { findCalls++; if (findCalls == 2) throw new System.ComponentModel.Win32Exception(5, "Access denied during teardown"); return dyingList; },
                ms => elapsed += ms, () => elapsed, s => { },
                proc => { forceCalls++; if (forceCalls == 1) throw new System.ComponentModel.Win32Exception(5, "Access denied"); dyingList.Clear(); });
            Assert(findCalls >= 3 && forceCalls == 2 && dyingList.Count == 0, "Transient Win32Exception(5) in find() and force() must retry and succeed.");

            elapsed = 0;
            bool persistentFailed = false;
            try
            {
                ProxyAppShutdown.FinishProcesses(
                    () => { throw new System.ComponentModel.Win32Exception(5, "Persistent access denied"); },
                    ms => elapsed += ms, () => elapsed, s => { }, proc => { });
            }
            catch (InvalidOperationException) { persistentFailed = true; }
            Assert(persistentFailed && elapsed >= 8000, "Persistent transient error must still fail closed after timeout.");

            elapsed = 0; int idMismatchAttempts = 0;
            bool identityFailedFast = false;
            try
            {
                ProxyAppShutdown.FinishProcesses(
                    () => new List<ProxyAppShutdown.AppProcess> { new ProxyAppShutdown.AppProcess { Id = 456, Name = "Codex", Path = @"C:\known\Codex.exe", Started = 1 } },
                    ms => elapsed += ms, () => elapsed, s => { },
                    proc => { idMismatchAttempts++; throw new InvalidOperationException("identity changed"); });
            }
            catch (InvalidOperationException) { identityFailedFast = true; }
            Assert(identityFailedFast && idMismatchAttempts == 1 && elapsed == 0, "InvalidOperationException must abort immediately without retrying.");

            // Test FlClashHelperService stop orchestration across all 4 scenarios.
            var svcLogs = new List<string>();
            bool directCalled = false, elevatedCalled = false;
            FlClashShutdown.StopHelperServiceCore(() => null, () => { directCalled = true; }, () => { elevatedCalled = true; return true; }, ms => { }, () => 0, svcLogs.Add);
            Assert(!directCalled && !elevatedCalled, "Missing helper service must return cleanly.");

            int svcState = 0; elapsed = 0; directCalled = false; elevatedCalled = false;
            FlClashShutdown.StopHelperServiceCore(
                () => svcState == 0 ? System.ServiceProcess.ServiceControllerStatus.Running : System.ServiceProcess.ServiceControllerStatus.Stopped,
                () => { directCalled = true; svcState = 1; },
                () => { elevatedCalled = true; return false; },
                ms => elapsed += ms, () => elapsed, svcLogs.Add);
            Assert(directCalled && !elevatedCalled, "Direct service stop succeeds without elevation.");

            svcState = 0; elapsed = 0; directCalled = false; elevatedCalled = false;
            FlClashShutdown.StopHelperServiceCore(
                () => svcState == 0 ? System.ServiceProcess.ServiceControllerStatus.Running : System.ServiceProcess.ServiceControllerStatus.Stopped,
                () => { directCalled = true; throw new System.ComponentModel.Win32Exception(5, "Access denied"); },
                () => { elevatedCalled = true; svcState = 1; return true; },
                ms => elapsed += ms, () => elapsed, svcLogs.Add);
            Assert(directCalled && elevatedCalled, "Access denied direct stop falls back to elevated stop.");

            bool elevatedDeniedThrew = false; elapsed = 0;
            try
            {
                FlClashShutdown.StopHelperServiceCore(
                    () => System.ServiceProcess.ServiceControllerStatus.Running,
                    () => { throw new System.ComponentModel.Win32Exception(5, "Access denied"); },
                    () => false,
                    ms => elapsed += ms, () => elapsed, svcLogs.Add);
            }
            catch (InvalidOperationException) { elevatedDeniedThrew = true; }
            Assert(elevatedDeniedThrew, "Denied elevation for helper service stop must fail closed.");

            string localApps = @"C:\Users\u\AppData\Local";
            string programFiles = @"C:\Program Files";
            string programFilesX86 = @"C:\Program Files (x86)";
            Assert(ProxyAppShutdown.Identify(@"C:\Unknown\ChatGPT.exe", null, localApps, programFiles, programFilesX86) == null, "Reject same-name app outside trusted root.");
            Assert(ProxyAppShutdown.Identify(localApps + @"\Programs\antigravity\Antigravity.exe", null, localApps, programFiles, programFilesX86) == "Antigravity", "Identify Antigravity main executable under LocalAppData.");
            Assert(ProxyAppShutdown.Identify(programFiles + @"\Antigravity\Antigravity.exe", null, localApps, programFiles, programFilesX86) == "Antigravity", "Identify Antigravity main executable under ProgramFiles.");
            Assert(ProxyAppShutdown.Identify(localApps + @"\Programs\antigravity\resources\bin\language_server.exe", null, localApps, programFiles, programFilesX86) == "Antigravity", "Identify Antigravity background language_server.");
            Assert(ProxyAppShutdown.Identify(@"C:\OtherIde\language_server.exe", null, localApps, programFiles, programFilesX86) == null, "Reject unrelated language_server.");
            Assert(ProxyAppShutdown.Identify(localApps + @"\Programs\antigravity2\Antigravity.exe", null, localApps, programFiles, programFilesX86) == null, "Reject sibling antigravity2 directory.");

            Assert(ProxyAppShutdown.Identify(programFiles + @"\WindowsApps\OpenAI.Codex_26.1.0.0_x64__2p2nqsd0c76g0\app\ChatGPT.exe", null, localApps, programFiles, programFilesX86) == "Codex", "Identify Codex desktop app.");
            Assert(ProxyAppShutdown.Identify(programFiles + @"\WindowsApps\OpenAI.Codex_26.1.0.0_x64__2p2nqsd0c76g0\app\resources\codex-windows-sandbox-service.exe", null, localApps, programFiles, programFilesX86) == "Codex", "Identify Codex sandbox service.");
            Assert(ProxyAppShutdown.Identify(programFiles + @"\WindowsApps\OpenAI.CodexPrimaryRuntime.v26-1123-915-0_26.1123.915.0_x64__3k8sg7r9htsxt\dependencies\node\bin\node.exe", null, localApps, programFiles, programFilesX86) == "Codex", "Identify Codex runtime node.exe.");
            Assert(ProxyAppShutdown.Identify(localApps + @"\OpenAI\Codex\bin\abc123\codex.exe", null, localApps, programFiles, programFilesX86) == "Codex", "Identify Codex CLI executable.");
            Assert(ProxyAppShutdown.Identify(localApps + @"\OpenAI\Codex\bin\abc123\codex-code-mode-host.exe", null, localApps, programFiles, programFilesX86) == "Codex", "Identify Codex code mode host.");
            Assert(ProxyAppShutdown.Identify(localApps + @"\OpenAI\Codex\runtimes\cua_node\xyz\bin\node_repl.exe", null, localApps, programFiles, programFilesX86) == "Codex", "Identify Codex node_repl.");
            Assert(ProxyAppShutdown.Identify(@"C:\Program Files\nodejs\node.exe", null, localApps, programFiles, programFilesX86) == null, "Reject unrelated node.exe.");
            Assert(ProxyAppShutdown.Identify(programFiles + @"\WindowsApps\OpenAI.Codex_1.0_x64__evil\app\ChatGPT.exe", null, localApps, programFiles, programFilesX86) == null, "Reject forged Codex publisher.");
            Assert(ProxyAppShutdown.Identify(localApps + @"\OpenAI\Codex\..\Other\codex.exe", null, localApps, programFiles, programFilesX86) == null, "Reject unnormalized parent traversal.");
            Assert(ProxyAppShutdown.Identify(programFiles + @"\WindowsApps\OpenAI.ChatGPT-Desktop_1.0_x64__2p2nqsd0c76g0\app\ChatGPT.exe", null, localApps, programFiles, programFilesX86) == "ChatGPT", "Identify ChatGPT Desktop app.");

            Assert(ProxyAppShutdown.Identify(programFiles + @"\WindowsApps\Facebook.Muse_7.19.0.0_x64__8xx8rvfyw5nnt\Muse.Root.exe", null, localApps, programFiles, programFilesX86) == "Muse", "Identify Muse AppX root.");
            Assert(ProxyAppShutdown.Identify(programFiles + @"\WindowsApps\Facebook.Muse_7.19.0.0_x64__8xx8rvfyw5nnt\Muse.ChromeHost.exe", null, localApps, programFiles, programFilesX86) == "Muse", "Identify Muse ChromeHost.");
            Assert(ProxyAppShutdown.Identify(programFiles + @"\WindowsApps\Facebook.Muse_7.19.0.0_x64__8xx8rvfyw5nnt\sandbox\x64\sandbox.exe", null, localApps, programFiles, programFilesX86) == "Muse", "Identify Muse sandbox executable.");
            Assert(ProxyAppShutdown.Identify(@"C:\Other\Muse.Root.exe", null, localApps, programFiles, programFilesX86) == null, "Reject unrelated Muse.Root.exe.");
            Assert(ProxyAppShutdown.Identify(programFiles + @"\WindowsApps\Facebook.Muse_1.0_x64__evil\Muse.Root.exe", null, localApps, programFiles, programFilesX86) == null, "Reject forged Muse publisher.");
            Assert(ProxyAppShutdown.Identify(programFiles + @"\Google\Chrome\Application\chrome.exe", ProxyAppShutdown.MuseAppId, localApps, programFiles, programFilesX86) == "Muse", "Identify Muse Chrome PWA.");
            Assert(ProxyAppShutdown.Identify(programFilesX86 + @"\Google\Chrome\Application\chrome.exe", ProxyAppShutdown.YouTubeAppId, localApps, programFiles, programFilesX86) == "YouTube", "Identify YouTube Chrome PWA.");
            Assert(ProxyAppShutdown.Identify(@"C:\Unknown\chrome.exe", ProxyAppShutdown.MuseAppId, localApps, programFiles, programFilesX86) == null, "Muse App ID alone cannot trust executable.");
            Assert(ProxyAppShutdown.Identify(programFiles + @"\Google\Chrome\Application\chrome.exe", "Chrome._crx_unknown", localApps, programFiles, programFilesX86) == null, "Reject unknown Chrome PWA App ID.");

            var sampleDetection = new ProxyAppShutdown.DetectionResult();
            sampleDetection.Apps.Add(new ProxyAppShutdown.AppSummary { Name = "Antigravity", ProcessCount = 3, WindowCount = 0 });
            sampleDetection.Apps.Add(new ProxyAppShutdown.AppSummary { Name = "Muse", ProcessCount = 0, WindowCount = 1 });
            sampleDetection.ApprovedNames.Add("Antigravity");
            sampleDetection.ApprovedNames.Add("Muse");
            string confirmText = ProxyAppShutdown.BuildConfirmationMessage(sampleDetection);
            Assert(confirmText.Contains("反重力（Antigravity）") && confirmText.Contains("3 个进程") &&
                confirmText.Contains("Muse") && confirmText.Contains("1 个窗口") && confirmText.Contains("未保存"),
                "Confirmation message lists detected apps, counts, and unsaved data warning.");

            bool closeCalled = false, stoppedChecked = false;
            var logs = new List<string>();
            bool declinedProceed = ProxyAppShutdown.ConfirmAndClose(
                () => sampleDetection,
                d => false,
                approved => { closeCalled = true; },
                () => { stoppedChecked = true; },
                logs.Add);
            Assert(!declinedProceed && !closeCalled && !stoppedChecked, "Declining confirmation must not close apps or continue direct connect.");

            HashSet<string> receivedApproved = null;
            bool acceptedProceed = ProxyAppShutdown.ConfirmAndClose(
                () => sampleDetection,
                d => true,
                approved => { closeCalled = true; receivedApproved = approved; },
                () => { stoppedChecked = true; },
                logs.Add);
            Assert(acceptedProceed && closeCalled && stoppedChecked && receivedApproved != null &&
                receivedApproved.SetEquals(new[] { "Antigravity", "Muse" }), "Accepting confirmation closes only approved apps and rechecks.");

            bool confirmCalledWhenEmpty = false;
            stoppedChecked = false;
            bool emptyProceed = ProxyAppShutdown.ConfirmAndClose(
                () => new ProxyAppShutdown.DetectionResult(),
                d => { confirmCalledWhenEmpty = true; return false; },
                approved => { throw new Exception("Should not close when nothing is detected."); },
                () => { stoppedChecked = true; },
                logs.Add);
            Assert(emptyProceed && !confirmCalledWhenEmpty && stoppedChecked, "Empty detection skips prompt and verifies stopped state.");

            Assert(ProxyAppShutdown.SameIdentity(42, 100, @"C:\Apps\x.exe", 42, 100, @"c:\apps\x.exe"), "Identity match accepts path casing.");
            Assert(!ProxyAppShutdown.SameIdentity(42, 100, @"C:\Apps\x.exe", 42, 101, @"C:\Apps\x.exe"), "Reject PID reuse.");
            Assert(!ProxyAppShutdown.SameIdentity(42, 100, @"C:\Apps\x.exe", 42, 100, @"C:\Apps\y.exe"), "Reject replaced executable path.");
            string fixture = typeof(CoreTests).Assembly.Location;
            using (var child = Process.Start(new ProcessStartInfo(fixture, "--process-shutdown-fixture")
            {
                UseShellExecute = false, CreateNoWindow = true
            }))
            {
                try
                {
                    var target = new ProxyAppShutdown.AppProcess { Id = child.Id, Path = fixture,
                        Started = child.StartTime.ToUniversalTime().Ticks + 1 };
                    bool rejected = false;
                    try { ProxyAppShutdown.KillVerified(target, path => path == fixture); }
                    catch (InvalidOperationException) { rejected = true; }
                    Assert(rejected && !child.HasExited, "A changed process identity must remain alive.");
                    target.Started--;
                    ProxyAppShutdown.KillVerified(target, path => string.Equals(path, fixture, StringComparison.OrdinalIgnoreCase));
                    Assert(child.WaitForExit(3000), "The verified fixture must exit without window messages or confirmation.");
                    ProxyAppShutdown.KillVerified(target, path => false);
                }
                finally { if (!child.HasExited) child.Kill(); }
            }

            // Simulate closing a mock main + background child pair while leaving an untrusted target untouched.
            using (var mockMain = Process.Start(new ProcessStartInfo(fixture, "--process-shutdown-fixture") { UseShellExecute = false, CreateNoWindow = true }))
            using (var mockWorker = Process.Start(new ProcessStartInfo(fixture, "--process-shutdown-fixture") { UseShellExecute = false, CreateNoWindow = true }))
            using (var mockUnrelated = Process.Start(new ProcessStartInfo(fixture, "--process-shutdown-fixture") { UseShellExecute = false, CreateNoWindow = true }))
            {
                try
                {
                    var mockTargets = new List<ProxyAppShutdown.AppProcess>
                    {
                        new ProxyAppShutdown.AppProcess { Id = mockMain.Id, Name = "Antigravity", Path = fixture, Started = mockMain.StartTime.ToUniversalTime().Ticks },
                        new ProxyAppShutdown.AppProcess { Id = mockWorker.Id, Name = "Antigravity", Path = fixture, Started = mockWorker.StartTime.ToUniversalTime().Ticks }
                    };
                    var watch = Stopwatch.StartNew();
                    ProxyAppShutdown.FinishProcesses(
                        () => mockTargets.FindAll(item => !ProcessHasExited(item.Id)),
                        System.Threading.Thread.Sleep,
                        () => watch.ElapsedMilliseconds,
                        logs.Add,
                        item => ProxyAppShutdown.KillVerified(item, path => string.Equals(path, fixture, StringComparison.OrdinalIgnoreCase)));
                    Assert(mockMain.WaitForExit(3000) && mockWorker.WaitForExit(3000), "Both simulated main and background fixture processes must exit.");
                    Assert(!mockUnrelated.HasExited, "Unrelated fixture process must remain untouched.");
                }
                finally
                {
                    if (!mockMain.HasExited) mockMain.Kill();
                    if (!mockWorker.HasExited) mockWorker.Kill();
                    if (!mockUnrelated.HasExited) mockUnrelated.Kill();
                }
            }

            Assert(!FilePathSafety.IsInside(@"C:\Temp\SteamDirect", @"C:\Temp\SteamDirect-other\x.tmp"), "Reject sibling prefix.");
            Assert(!FilePathSafety.IsInside(@"C:\Temp\SteamDirect", @"C:\Temp\SteamDirect\..\personal.tmp"), "Reject parent traversal.");
            Assert(!FilePathSafety.IsInside(@"C:\Temp\SteamDirect", @"x.tmp"), "Reject relative cleanup paths.");
            Assert(FilePathSafety.IsInside(@"C:\Temp\SteamDirect", @"C:\Temp\SteamDirect\nested\x.tmp"), "Accept actual descendant.");
            Assert(ProxyAppShutdown.Identify(@"C:\Unknown\chrome.exe", ProxyAppShutdown.YouTubeAppId, @"C:\Local", @"C:\Program Files") == null, "App ID alone cannot trust executable.");
            string root = Path.Combine(Path.GetTempPath(), "SteamDirectSafetyTest-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                bool blocked = false;
                try { SteamTrust.OpenVerified("steam.exe").Dispose(); }
                catch (InvalidOperationException) { blocked = true; }
                Assert(blocked, "The Steam trust gate requires an absolute path.");
                string unsignedSteam = Path.Combine(root, "steam.exe");
                File.Copy(fixture, unsignedSteam);
                blocked = false;
                try { SteamTrust.OpenVerified(unsignedSteam).Dispose(); }
                catch (InvalidOperationException) { blocked = true; }
                Assert(blocked, "An unsigned executable under the expected name must be rejected.");
                var cleaner = new TempCleaner(root);
                var token = System.Threading.CancellationToken.None;
                string shared = Directory.CreateDirectory(Path.Combine(root, "Temp")).FullName;
                string owned = Directory.CreateDirectory(Path.Combine(shared, "SteamDirect")).FullName;
                string nested = Directory.CreateDirectory(Path.Combine(owned, "cache")).FullName;
                string stale = Path.Combine(owned, "stale.tmp");
                string recent = Path.Combine(owned, "recent.tmp");
                string document = Path.Combine(owned, "personal.txt");
                string privateTemp = Path.Combine(shared, "not-steamdirect.tmp");
                string nestedFile = Path.Combine(nested, "nested.cache");
                foreach (string file in new[] { stale, recent, document, privateTemp, nestedFile })
                    File.WriteAllText(file, "fixture");
                var old = DateTime.UtcNow.AddDays(-10);
                foreach (string file in new[] { stale, document, privateTemp, nestedFile })
                { File.SetCreationTimeUtc(file, old); File.SetLastWriteTimeUtc(file, old); File.SetLastAccessTimeUtc(file, old); }
                var scan = cleaner.Scan(DateTime.UtcNow, token);
                Assert(scan.Scanned == 4 && scan.Items.Count == 2 && scan.Recent == 1, "Scan includes only the owned root, with nested files and retention.");
                Assert(scan.Items.Exists(item => item.Path == stale) && scan.Items.Exists(item => item.Path == nestedFile),
                    "Preview contains the eligible root and nested files.");
                Assert(File.Exists(stale) && File.Exists(nestedFile), "Scanning must leave previewed files intact.");
                File.AppendAllText(nestedFile, "changed after preview");
                scan.Items.Add(new CleanupCandidate { Path = privateTemp });
                var deleted = cleaner.CleanConfirmed(scan, token);
                Assert(deleted.Files == 1 && !File.Exists(stale), "Only the unchanged confirmed owned file was cleaned.");
                Assert(deleted.DeleteSkipped == 2 && File.Exists(privateTemp) && File.Exists(nestedFile), "Changed and out-of-scope files must remain intact.");
                Assert(File.Exists(recent) && File.Exists(document), "Recent files and unrelated extensions must be retained.");
            }
            finally { Directory.Delete(root, true); }
            return assertionCount;
        }
        private static int assertionCount;
        private static bool ProcessHasExited(int pid)
        {
            try { return ProxyAppShutdown.TryInspectProcess(pid) == null; }
            catch (ArgumentException) { return true; }
        }
        private static void Assert(bool value, string message) { assertionCount++; if (!value) throw new Exception(message); }
        private static int Main() { try { Console.WriteLine("Safety tests: " + Run() + " passed"); return 0; } catch (Exception ex) { Console.Error.WriteLine(ex); return 1; } }
    }
}

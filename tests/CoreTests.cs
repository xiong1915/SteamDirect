using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

namespace SteamDirect
{
    internal static class CoreTests
    {
        private static int assertions, failures;
        private static void Need(bool condition, string message)
        { assertions++; if (!condition) throw new InvalidOperationException(message); }
        private static void Throws<T>(Action action, string message) where T : Exception
        {
            assertions++;
            try { action(); } catch (T) { return; }
            throw new InvalidOperationException(message);
        }
        private static void Check(string name, Action test)
        {
            try { test(); Console.WriteLine("PASS " + name); }
            catch (Exception ex) { failures++; Console.WriteLine("FAIL " + name + ": " + ex.GetBaseException()); }
        }
        [STAThread]
        private static int Main(string[] args)
        {
            if (args.Length == 2 && args[0] == "--verify-steam-image")
            {
                using (SteamTrust.OpenVerified(args[1])) Console.WriteLine("PASS local Steam Authenticode and image identity (read-only)");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--process-shutdown-fixture")
            {
                System.Threading.Thread.Sleep(15000);
                return 0;
            }
            HighDpi.InitializeUi();
            System.Windows.Forms.Application.SetUnhandledExceptionMode(System.Windows.Forms.UnhandledExceptionMode.ThrowException);
            WindowEnvironment.OffscreenTests = true;
            Check("proxy backup and fault injection", ProxyRecovery);
            Check("proxy cleanup and verification", ProxyCleanupAndVerification);
            Check("strict diagnostic input", Parsing);
            Check("settings corruption and atomic save", Settings);
            foreach (var type in typeof(CoreTests).Assembly.GetTypes())
            {
                if (type == typeof(CoreTests) || !type.Name.EndsWith("Tests", StringComparison.Ordinal)) continue;
                var run = type.GetMethod("Run", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public, null, Type.EmptyTypes, null);
                if (run != null) Check(type.Name, () => { object result = run.Invoke(null, null); if (result is int) assertions += (int)result; });
            }
            Console.WriteLine("Assertions: " + assertions + "; failing groups: " + failures);
            return failures == 0 ? 0 : 1;
        }
        private sealed class FakeProxy : IProxyAccess
        {
            internal ProxySnapshot Current;
            internal bool IgnoreRestore;
            internal int Failures;
            public ProxySnapshot Capture() { return Copy(Current); }
            public void Restore(ProxySnapshot value)
            {
                if (IgnoreRestore) return;
                Current = Copy(value);
                if (Failures > 0) { Failures--; Current.Server = "partial"; throw new IOException("injected partial write"); }
            }
        }
        private static ProxySnapshot Snapshot(string value)
        {
            var result = new ProxySnapshot { Flags = 1, Server = value };
            foreach (string name in ProxySettings.ProxyVariableNames)
            { result.UserEnvironment.Add(name, null); result.ProcessEnvironment.Add(name, "original"); }
            return result;
        }
        private static ProxySnapshot Copy(ProxySnapshot source)
        {
            var result = new ProxySnapshot { Flags = source.Flags, Server = source.Server, Bypass = source.Bypass, AutoConfigUrl = source.AutoConfigUrl };
            foreach (string name in ProxySettings.ProxyVariableNames)
            { result.UserEnvironment.Add(name, source.UserEnvironment[name]); result.ProcessEnvironment.Add(name, source.ProcessEnvironment[name]); }
            return result;
        }
        private static void Temporary(Action<string> test)
        {
            string directory = Path.Combine(Path.GetTempPath(), "SteamDirect-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try { test(directory); } finally { Directory.Delete(directory, true); }
        }
        private static void ProxyRecovery()
        {
            Temporary(directory =>
            {
                string path = Path.Combine(directory, "backup.xml");
                var original = Snapshot("original"); original.SaveNew(path);
                Need(original.SameAs(ProxySnapshot.Load(path)), "backup lost absent environment variables");
                byte[] protectedBytes = File.ReadAllBytes(path);
                Need(!Encoding.UTF8.GetString(protectedBytes).Contains("original") && !ProxySnapshot.IsLegacy(path), "new backup persisted plaintext settings");
                byte[] tampered = (byte[])protectedBytes.Clone(); tampered[tampered.Length - 1] ^= 1; File.WriteAllBytes(path, tampered);
                Throws<InvalidDataException>(() => ProxySnapshot.Load(path), "modified DPAPI backup accepted");
                Need(File.ReadAllBytes(path).SequenceEqual(tampered), "tampered backup silently deleted");
                File.WriteAllBytes(path, protectedBytes);
                int headerLength = Encoding.ASCII.GetByteCount("SteamDirect.ProxyBackup.DPAPI.v2\n");
                byte[] encrypted = protectedBytes.Skip(headerLength).ToArray();
                byte[] legacyBytes = ProtectedData.Unprotect(encrypted, Encoding.ASCII.GetBytes("SteamDirect.ProxyBackup.DPAPI.v2\n"), DataProtectionScope.CurrentUser);
                string legacyPath = Path.Combine(directory, "old.xml"); File.WriteAllBytes(legacyPath, legacyBytes);
                Need(ProxySnapshot.IsLegacy(legacyPath), "legacy recovery point not identified");
                Throws<InvalidDataException>(() => ProxySnapshot.Load(legacyPath), "unprotected downgrade automatically accepted");
                Need(File.ReadAllBytes(legacyPath).SequenceEqual(legacyBytes), "legacy backup changed without migration consent");
                ProxySnapshot.MigrateLegacy(legacyPath);
                Need(original.SameAs(ProxySnapshot.Load(legacyPath)) && !ProxySnapshot.IsLegacy(legacyPath) &&
                    File.ReadAllBytes(legacyPath + ".legacy").SequenceEqual(legacyBytes), "explicit legacy migration lost recovery contents");
                File.WriteAllBytes(legacyPath, legacyBytes);
                Throws<IOException>(() => ProxySnapshot.MigrateLegacy(legacyPath), "migration overwrote previous .legacy recovery point");
                Need(File.ReadAllBytes(legacyPath).SequenceEqual(legacyBytes) && File.ReadAllBytes(legacyPath + ".legacy").SequenceEqual(legacyBytes), "migration collision damaged existing files");
                Throws<IOException>(() => Snapshot("new").SaveNew(path), "old recovery point overwritten");
                Need(Directory.GetFiles(directory, "*.new-*").Length == 0 &&
                    File.ReadAllBytes(path).SequenceEqual(protectedBytes), "failed publishing changed the backup or left a staging file");
                var access = new FakeProxy { Current = original, IgnoreRestore = true };
                var rollbackProbe = new ProxySession(path, access); access.Current = Snapshot("changed");
                Throws<InvalidOperationException>(rollbackProbe.Rollback, "unverified rollback accepted");
                Need(File.Exists(path), "unverified rollback deleted backup");
                access.IgnoreRestore = false; access.Failures = 1;
                Throws<IOException>(rollbackProbe.Rollback, "partial rollback did not fail");
                Need(File.Exists(path) && original.SameAs(ProxySnapshot.Load(path)), "partial rollback damaged backup");
                rollbackProbe.Rollback();
                Need(original.SameAs(access.Current) && File.Exists(path), "rollback lost older recovery point");
                string fresh = Path.Combine(directory, "fresh.xml");
                var session = new ProxySession(fresh, access);
                access.Current = Snapshot("changed"); access.IgnoreRestore = true;
                Throws<InvalidOperationException>(session.Rollback, "unverified workflow rollback accepted");
                Need(File.Exists(fresh), "failed workflow rollback deleted backup");
                access.IgnoreRestore = false; session.Rollback();
                Need(!File.Exists(fresh) && original.SameAs(access.Current), "workflow rollback failed");
                var replaced = new ProxySession(fresh, access);
                File.Delete(fresh);
                var newerBackup = Snapshot("other recovery point");
                newerBackup.SaveNew(fresh);
                access.Current = Snapshot("drifted");
                replaced.Rollback();
                Need(original.SameAs(access.Current) && newerBackup.SameAs(ProxySnapshot.Load(fresh)),
                    "rollback removed a different recovery snapshot");
                var failedRollback = new ProxySession(path, access); access.Current = Snapshot("another"); access.Failures = 1;
                Throws<IOException>(failedRollback.Rollback, "repeated rollback failure not surfaced");
                Need(File.Exists(path) && original.SameAs(ProxySnapshot.Load(path)), "double failure damaged original recovery point");
                access.Current = Snapshot("current");
                var olderRecovery = new ProxySession(path, access); access.Current = Snapshot("changed"); olderRecovery.Rollback();
                Need(File.Exists(path) && original.SameAs(ProxySnapshot.Load(path)) && access.Current.Server == "current", "existing original recovery point lost on workflow rollback");
                int checks = 0, pauses = 0;
                ProxySession.VerifyStable(() => checks++, () => pauses++);
                Need(checks == 3 && pauses == 2, "stability check count changed");
                bool launched = false;
                Throws<IOException>(() => ProxySession.VerifyAndLaunch(() => { throw new IOException("injected verification failure"); }, () => launched = true), "launch verification failure ignored");
                Need(!launched, "launch ran before verification succeeded");
                var configured = new ProxySnapshot { Flags = 3, Server = "http=localhost:8098;https=[::1]:8099" };
                configured.UserEnvironment["ALL_PROXY"] = "socks5://127.0.0.1:10808";
                configured.ProcessEnvironment["HTTPS_PROXY"] = "http://example.org:443";
                var localPorts = ProxySettings.LocalPorts(configured);
                Need(localPorts.SetEquals(new[] { 8098, 8099, 10808 }), "custom local proxy ports not isolated");
                foreach (int port in new[] { 7890, 7891, 8098, 8099, 10808 })
                {
                    var listeners = new[] { new IPEndPoint(IPAddress.Any, port) };
                    Throws<InvalidOperationException>(() => ProxySession.VerifyAndLaunch(
                        () => ProxySettings.ValidateListeners(listeners, localPorts), () => launched = true),
                        "proxy listener did not block launch");
                }
                Need(!launched, "Steam started with residual listener");
                ProxySettings.ValidateListeners(new[] { new IPEndPoint(IPAddress.Any, 443) }, localPorts);
                foreach (string dns in new[] { "127.0.0.1", "::1", "::ffff:127.0.0.1", "198.18.0.2", "198.19.255.254" })
                    Throws<InvalidOperationException>(() => ProxySettings.ValidateDns(IPAddress.Parse(dns)), "local or fake DNS accepted");
                ProxySettings.ValidateDns(IPAddress.Parse("192.168.1.1"));
                ProxySettings.ValidateDns(IPAddress.Parse("223.6.6.6"));
                File.WriteAllText(path, "<!DOCTYPE ProxyBackup [<!ENTITY x SYSTEM 'file:///invalid'>]><ProxyBackup Version='1'>&x;</ProxyBackup>");
                Throws<System.Xml.XmlException>(() => ProxySnapshot.Load(path), "DTD accepted in recovery file");
            });
        }
        private static void ProxyCleanupAndVerification()
        {
            ProxySettings.ValidateWinInetDirect(new ProxySnapshot { Flags = 1, Server = "", Bypass = "", AutoConfigUrl = "" });
            Throws<InvalidOperationException>(() => ProxySettings.ValidateWinInetDirect(null), "null WinINet snapshot accepted");
            Throws<InvalidOperationException>(() => ProxySettings.ValidateWinInetDirect(new ProxySnapshot { Flags = 3, Server = "", AutoConfigUrl = "" }), "non-direct WinINet flags accepted");
            Throws<InvalidOperationException>(() => ProxySettings.ValidateWinInetDirect(new ProxySnapshot { Flags = 1, Server = "127.0.0.1:7890", AutoConfigUrl = "" }), "residual WinINet Server accepted");
            Throws<InvalidOperationException>(() => ProxySettings.ValidateWinInetDirect(new ProxySnapshot { Flags = 1, Server = "", AutoConfigUrl = "http://127.0.0.1:9090/pac" }), "residual WinINet AutoConfigUrl accepted");

            var pacSnapshot = new ProxySnapshot { Flags = 4, AutoConfigUrl = "http://127.0.0.1:9090/proxy.pac" };
            var pacPorts = ProxySettings.LocalPorts(pacSnapshot);
            Need(pacPorts.SetEquals(new[] { 9090 }), "local PAC port not extracted");
            var remotePacSnapshot = new ProxySnapshot { Flags = 4, AutoConfigUrl = "https://example.com:8443/proxy.pac" };
            Need(ProxySettings.LocalPorts(remotePacSnapshot).Count == 0, "remote PAC port mistakenly added to local ports");

            foreach (int port in new[] { 7892, 7893, 7897, 10808, 10809, 9090 })
            {
                var listeners = new[] { new IPEndPoint(IPAddress.Loopback, port) };
                Throws<InvalidOperationException>(() => ProxySettings.ValidateListeners(listeners, pacPorts),
                    "expected proxy listener port was not blocked: " + port);
            }
            ProxySettings.ValidateListeners(new[] { new IPEndPoint(IPAddress.Loopback, 443) }, pacPorts);

            foreach (string component in new[] { "FlClashHelperService", "clash-nyanpasu", "hiddify", "sing-box", "karing", "clash_verge_rev" })
                Need(ProxySettings.IsProxyComponent(component), "proxy component not recognized: " + component);
            foreach (string nonProxy in new[] { "notepad", "node", "chrome", "steam" })
                Need(!ProxySettings.IsProxyComponent(nonProxy), "non-proxy process misclassified: " + nonProxy);

            Throws<InvalidOperationException>(() => ProxySettings.ValidateAdvancedProxy("unrecognized output"), "unrecognized WinHTTP advproxy output accepted");
            Need(ProxySettings.VerificationScopeSummary.Contains("FlClashHelperService") &&
                ProxySettings.VerificationScopeSummary.Contains("不保证识别所有未知"),
                "verification scope summary must cover FlClashHelperService and unknown proxy limitation");
        }
        private static void Parsing()
        {
            Need(NetworkDiagnostics.ParseServer(" ") == null, "empty optional target rejected");
            Need(NetworkDiagnostics.ParseServer("1.2.3.4").Port == 27015, "default port incorrect");
            Need(NetworkDiagnostics.ParseServer("[2001:db8::1]:65535").Address.Equals(IPAddress.Parse("2001:db8::1")), "IPv6 parse failed");
            foreach (string invalid in new[] { "example.com:80", "1.2.3.4:0", "1.2.3.4:65536", "[127.0.0.1]]:27015", "[::1]:+80" })
                Throws<ArgumentException>(() => NetworkDiagnostics.ParseServer(invalid), "malformed server accepted: " + invalid);
            Need(!NetworkDiagnostics.IsInfoReply(new byte[6]) && !NetworkDiagnostics.IsInfoReply(null), "truncated A2S reply accepted");
            Need(NetworkDiagnostics.ErrorResponseProvesTargetReachable(false, 403) && !NetworkDiagnostics.ErrorResponseProvesTargetReachable(false, 407) &&
                !NetworkDiagnostics.ErrorResponseProvesTargetReachable(true, 403), "proxy error mistaken for target reachability");
        }
        private static void Settings()
        {
            Temporary(directory =>
            {
                string path = Path.Combine(directory, "settings.ini");
                Need(UserPreferences.Load(path).RetentionDays == 7, "missing settings lack defaults");
                File.WriteAllText(path, "RetentionDays=-3\nThemeColor=invalid\nTrayEnabled=broken\nLogDirectory=relative\nReduceMotion=broken");
                var value = UserPreferences.Load(path);
                Need(value.RetentionDays == 7 && value.TrayEnabled && !value.ReduceMotion && Path.IsPathRooted(value.LogDirectory), "malformed settings corrupted defaults");
                using (var locked = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                    Need(UserPreferences.Load(path).RetentionDays == 7, "temporarily unreadable settings crash startup");
                UserPreferences.Save(path, false, 30, true, "#CC0000", directory, true);
                value = UserPreferences.Load(path);
                Need(!value.TrayEnabled && value.RetentionDays == 30 && value.NightMode && value.ThemeColor == "#CC0000" && value.LogDirectory == directory && value.ReduceMotion, "settings round trip failed");
                string before = File.ReadAllText(path);
                Throws<ArgumentOutOfRangeException>(() => UserPreferences.Save(path, true, 0), "invalid retention saved");
                Need(File.ReadAllText(path) == before && Directory.GetFiles(directory, "*.new-*").Length == 0, "failed save damaged existing preferences");
                string fake = Path.Combine(directory, "steam.exe"); File.WriteAllText(fake, "not an executable");
                Throws<InvalidOperationException>(() => { using (SteamTrust.OpenVerified(fake)) { } }, "unsigned executable trusted");
            });
        }
    }
}

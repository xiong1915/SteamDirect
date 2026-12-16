using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace SteamDirect
{
    internal static class SteamGameDiscovery
    {
        private static long nextCheck;
        private static bool playing;

        // UI-thread only. Check on demand without a background polling timer.
        internal static bool IsGaming()
        {
            long now = Stopwatch.GetTimestamp();
            if (now >= nextCheck)
            {
                playing = IsSteamGameReported();
                nextCheck = now + Stopwatch.Frequency;
            }
            return playing;
        }

        private static bool IsSteamGameReported()
        {
            if (WindowEnvironment.OffscreenTests) return false;
            try {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam"))
                {
                    long app;
                    if(key != null && long.TryParse(Convert.ToString(key.GetValue("RunningAppID")), out app) && app > 0)return true;
                }
            } catch (System.Security.SecurityException) { return true; } catch (UnauthorizedAccessException) { return true; }
            return false;
        }

        internal static bool IsSteamGameActive()
        {
            if (WindowEnvironment.OffscreenTests) return false;
            if (IsSteamGameReported()) return true;
            // Steam can report RunningAppID=0 while CS2 is still running. This snapshot
            // is only requested before manual expensive work, never by an idle timer.
            using(var snapshot=CreateToolhelp32Snapshot(ProcessSnapshot,0)){
                if(snapshot.IsInvalid)return true;
                var entry=new ProcessEntry{Size=(uint)Marshal.SizeOf(typeof(ProcessEntry))};
                if(!Process32First(snapshot,ref entry))return true;
                do{if(IsCounterStrike(entry.Executable))return true;}while(Process32Next(snapshot,ref entry));
                return Marshal.GetLastWin32Error()!=NoMoreFiles;
            }
        }
        internal static bool IsCounterStrike(string executable){return string.Equals(executable,"cs2.exe",StringComparison.OrdinalIgnoreCase)||string.Equals(executable,"csgo.exe",StringComparison.OrdinalIgnoreCase);}
        private const uint ProcessSnapshot = 0x00000002;
        private const int NoMoreFiles = 18;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct ProcessEntry
        {
            internal uint Size, Usage, Id;
            internal IntPtr DefaultHeap;
            internal uint ModuleId, ThreadCount, ParentId;
            internal int BasePriority;
            internal uint Flags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] internal string Executable;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern SafeFileHandle CreateToolhelp32Snapshot(uint flags, uint processId);
        [DllImport("kernel32.dll", EntryPoint = "Process32FirstW", SetLastError = true)]
        private static extern bool Process32First(SafeFileHandle snapshot, ref ProcessEntry entry);
        [DllImport("kernel32.dll", EntryPoint = "Process32NextW", SetLastError = true)]
        private static extern bool Process32Next(SafeFileHandle snapshot, ref ProcessEntry entry);
    }
}

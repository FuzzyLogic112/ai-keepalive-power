using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Management;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace AIKeepAlivePower
{
    internal static class NativeMethods
    {
        public const uint ES_CONTINUOUS       = 0x80000000;
        public const uint ES_SYSTEM_REQUIRED  = 0x00000001;
        public const uint ES_DISPLAY_REQUIRED = 0x00000002;

        public const uint SPI_GETSCREENSAVEACTIVE = 0x0010;
        public const uint SPI_SETSCREENSAVEACTIVE = 0x0011;
        public const uint SPIF_UPDATEINIFILE      = 0x0001;
        public const uint SPIF_SENDCHANGE         = 0x0002;

        public const uint INPUT_MOUSE             = 0;
        public const uint MOUSEEVENTF_MOVE        = 0x0001;

        [StructLayout(LayoutKind.Sequential)]
        public struct LASTINPUTINFO
        {
            public uint cbSize;
            public uint dwTime;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct MOUSEINPUT
        {
            public int dx;
            public int dy;
            public uint mouseData;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct INPUT
        {
            public uint type;
            public MOUSEINPUT mi;
        }

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool DestroyIcon(IntPtr hIcon);

        [DllImport("user32.dll")]
        public static extern bool SetProcessDPIAware();

        [DllImport("psapi.dll")]
        public static extern bool EmptyWorkingSet(IntPtr hProcess);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern uint SetThreadExecutionState(uint esFlags);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool SystemParametersInfo(uint uiAction, uint uiParam, IntPtr pvParam, uint fWinIni);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool SystemParametersInfo(uint uiAction, uint uiParam, ref bool pvParam, uint fWinIni);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

        [DllImport("powrprof.dll", SetLastError = true)]
        public static extern uint PowerGetActiveScheme(IntPtr UserRootPowerKey, out IntPtr ActivePolicyGuid);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr LocalFree(IntPtr hMem);

        public static string TryGetActiveSchemeGuidNative()
        {
            IntPtr ptr = IntPtr.Zero;
            try
            {
                uint err = PowerGetActiveScheme(IntPtr.Zero, out ptr);
                if (err != 0 || ptr == IntPtr.Zero) return null;
                Guid g = (Guid)Marshal.PtrToStructure(ptr, typeof(Guid));
                return g.ToString("D").ToLowerInvariant();
            }
            catch
            {
                return null;
            }
            finally
            {
                if (ptr != IntPtr.Zero) LocalFree(ptr);
            }
        }

        public static bool TryGetLastInputTick(out uint dwTime)
        {
            var lii = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf(typeof(LASTINPUTINFO)) };
            if (!GetLastInputInfo(ref lii))
            {
                dwTime = 0;
                return false;
            }
            dwTime = lii.dwTime;
            return true;
        }

        public static uint GetUserIdleMilliseconds()
        {
            var lii = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf(typeof(LASTINPUTINFO)) };
            if (!GetLastInputInfo(ref lii)) return 0;
            return unchecked((uint)Environment.TickCount - lii.dwTime);
        }

        public static bool SendZeroMoveKeepAlive()
        {
            var inputs = new INPUT[1];
            inputs[0].type = INPUT_MOUSE;
            inputs[0].mi.dx = 0;
            inputs[0].mi.dy = 0;
            inputs[0].mi.mouseData = 0;
            inputs[0].mi.dwFlags = MOUSEEVENTF_MOVE;
            inputs[0].mi.time = 0;
            inputs[0].mi.dwExtraInfo = IntPtr.Zero;
            return SendInput(1, inputs, Marshal.SizeOf(typeof(INPUT))) == 1;
        }
    }

    internal static class BrightnessHelper
    {
        public static int GetBrightness()
        {
            try
            {
                using (var searcher = new ManagementObjectSearcher("root\\wmi", "SELECT CurrentBrightness FROM WmiMonitorBrightness"))
                using (var results = searcher.Get())
                {
                    foreach (ManagementObject obj in results)
                    {
                        using (obj)
                        {
                            object val = obj["CurrentBrightness"];
                            if (val != null) return Convert.ToInt32(val);
                        }
                    }
                }
            }
            catch
            {
            }
            return -1;
        }

        public static bool SetBrightness(int level)
        {
            if (level < 0) level = 0;
            if (level > 100) level = 100;
            try
            {
                using (var searcher = new ManagementObjectSearcher("root\\wmi", "SELECT * FROM WmiMonitorBrightnessMethods"))
                using (var results = searcher.Get())
                {
                    bool ok = false;
                    foreach (ManagementObject obj in results)
                    {
                        using (obj)
                        {
                            obj.InvokeMethod("WmiSetBrightness", new object[] { (uint)1, (byte)level });
                            ok = true;
                        }
                    }
                    return ok;
                }
            }
            catch
            {
                return false;
            }
        }
    }

    internal sealed class AppState
    {
        public string AiSchemeGuid { get; set; }
        public string PreviousSchemeGuid { get; set; }
        public string PreviousSchemeName { get; set; }
        public bool RemoteEnabled { get; set; }
        public int RemotePort { get; set; }
        public string RemoteToken { get; set; }
        public bool RemoteTailscaleOnly { get; set; }
        public bool ScreenSaverSuppressed { get; set; }
        public bool PreviousScreenSaveActive { get; set; }
        public bool LowPowerAutoDim { get; set; }
        public int SavedBrightness { get; set; }

        public AppState()
        {
            RemotePort = 18765;
            RemoteTailscaleOnly = false;
            LowPowerAutoDim = true;
            SavedBrightness = -1;
        }
    }

    internal sealed class PowerSchemeInfo
    {
        public string Guid { get; set; }
        public string Name { get; set; }
        public bool Active { get; set; }
    }

    internal sealed class SettingPair
    {
        public int Ac { get; set; }
        public int Dc { get; set; }
    }

    internal sealed class NetworkEndpoints
    {
        public string TailscaleIp { get; set; }
        public string LanIp { get; set; }
        public string BestHost { get { return !string.IsNullOrEmpty(TailscaleIp) ? TailscaleIp : LanIp; } }
    }

    internal static class JsonMini
    {
        public static string Escape(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(s.Length + 8);
            foreach (char c in s)
            {
                switch (c)
                {
                    case '\\': sb.Append("\\\\"); break;
                    case '"':  sb.Append("\\\""); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 32) sb.AppendFormat("\\u{0:x4}", (int)c);
                        else sb.Append(c);
                        break;
                }
            }
            return sb.ToString();
        }

        public static string ExtractString(string json, string key)
        {
            var m = Regex.Match(json, "\"" + Regex.Escape(key) + "\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"");
            if (!m.Success) return null;
            return Regex.Unescape(m.Groups[1].Value);
        }

        public static bool? ExtractBool(string json, string key)
        {
            var m = Regex.Match(json, "\"" + Regex.Escape(key) + "\"\\s*:\\s*(true|false)", RegexOptions.IgnoreCase);
            if (!m.Success) return null;
            return string.Equals(m.Groups[1].Value, "true", StringComparison.OrdinalIgnoreCase);
        }

        public static int? ExtractInt(string json, string key)
        {
            var m = Regex.Match(json, "\"" + Regex.Escape(key) + "\"\\s*:\\s*(-?\\d+)");
            if (!m.Success) return null;
            int val;
            return int.TryParse(m.Groups[1].Value, out val) ? (int?)val : null;
        }
    }

    internal static class NetworkHelper
    {
        public static bool IsTailscaleIp(IPAddress ip)
        {
            if (ip == null) return false;
            if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
            if (ip.AddressFamily != AddressFamily.InterNetwork) return false;
            byte[] b = ip.GetAddressBytes();
            return b[0] == 100 && b[1] >= 64 && b[1] <= 127;
        }

        public static bool IsPrivateLanIp(IPAddress ip)
        {
            if (ip == null) return false;
            if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
            if (ip.AddressFamily != AddressFamily.InterNetwork) return false;
            byte[] b = ip.GetAddressBytes();
            if (b[0] == 10) return true;
            if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return true;
            if (b[0] == 192 && b[1] == 168) return true;
            return false;
        }

        public static bool IsAllowedRemoteClient(IPAddress ip, bool tailscaleOnly)
        {
            if (ip == null) return false;
            if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
            if (IPAddress.IsLoopback(ip)) return true;
            if (IsTailscaleIp(ip)) return true;
            if (!tailscaleOnly && IsPrivateLanIp(ip)) return true;
            return false;
        }

        private static readonly Regex MagicDnsHostRegex = new Regex(
            @"^[a-z0-9]([a-z0-9-]*[a-z0-9])?(\.[a-z0-9]([a-z0-9-]*[a-z0-9])?)*\.ts\.net$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        public static bool IsAllowedHostHeader(string hostHeader, int expectedPort)
        {
            if (string.IsNullOrEmpty(hostHeader)) return false;
            string hostOnly = hostHeader.Trim();

            // Strip optional :port (handles both IPv4:port and [IPv6]:port)
            int colonIdx = hostOnly.LastIndexOf(':');
            if (colonIdx > 0 && hostOnly.IndexOf(']') < colonIdx)
            {
                string portPart = hostOnly.Substring(colonIdx + 1);
                int parsedPort;
                if (!int.TryParse(portPart, out parsedPort) || parsedPort != expectedPort) return false;
                hostOnly = hostOnly.Substring(0, colonIdx);
            }
            hostOnly = hostOnly.Trim('[', ']');

            if (string.Equals(hostOnly, "localhost", StringComparison.OrdinalIgnoreCase)) return true;
            string normMachine = Environment.MachineName.Replace('_', '-');
            if (string.Equals(hostOnly, Environment.MachineName, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(hostOnly, normMachine, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            if (MagicDnsHostRegex.IsMatch(hostOnly))
            {
                return true;
            }

            IPAddress parsedIp;
            if (IPAddress.TryParse(hostOnly, out parsedIp))
            {
                return IPAddress.IsLoopback(parsedIp) || IsTailscaleIp(parsedIp) || IsPrivateLanIp(parsedIp);
            }
            return false;
        }

        public static NetworkEndpoints DetectEndpoints()
        {
            var ep = new NetworkEndpoints();
            try
            {
                string fallbackLan = null;
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;

                    string nameDesc = (ni.Name + " " + ni.Description).ToLowerInvariant();
                    bool isTailscaleAdapter = nameDesc.Contains("tailscale");
                    bool isVirtual = !isTailscaleAdapter && (
                        nameDesc.Contains("vmware") ||
                        nameDesc.Contains("virtual") ||
                        nameDesc.Contains("hyper-v") ||
                        nameDesc.Contains("vethernet") ||
                        nameDesc.Contains("wsl") ||
                        nameDesc.Contains("vbox") ||
                        nameDesc.Contains("docker") ||
                        nameDesc.Contains("zerotier") ||
                        nameDesc.Contains("loopback"));

                    var ipProps = ni.GetIPProperties();
                    bool hasGateway = ipProps.GatewayAddresses != null && ipProps.GatewayAddresses.Count > 0;

                    foreach (var ua in ipProps.UnicastAddresses)
                    {
                        if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                        byte[] b = ua.Address.GetAddressBytes();
                        if (b[0] == 127 || (b[0] == 169 && b[1] == 254)) continue;
                        string ip = ua.Address.ToString();

                        bool isCgnat = (b[0] == 100 && b[1] >= 64 && b[1] <= 127);
                        if (isTailscaleAdapter || isCgnat)
                        {
                            if (string.IsNullOrEmpty(ep.TailscaleIp)) ep.TailscaleIp = ip;
                            continue;
                        }

                        if (!isVirtual && hasGateway && string.IsNullOrEmpty(ep.LanIp))
                        {
                            ep.LanIp = ip;
                        }
                        else if (!isVirtual && string.IsNullOrEmpty(fallbackLan))
                        {
                            fallbackLan = ip;
                        }
                    }
                }
                if (string.IsNullOrEmpty(ep.LanIp)) ep.LanIp = fallbackLan;
            }
            catch
            {
            }
            return ep;
        }

        public static string GenerateSecureToken()
        {
            byte[] bytes = new byte[16];
            using (var rng = new RNGCryptoServiceProvider())
            {
                rng.GetBytes(bytes);
            }
            var sb = new StringBuilder(32);
            foreach (byte b in bytes) sb.AppendFormat("{0:x2}", b);
            return sb.ToString();
        }

        public static bool ConstantTimeEquals(string a, string b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
            byte[] ba = Encoding.UTF8.GetBytes(a);
            byte[] bb = Encoding.UTF8.GetBytes(b);
            if (ba.Length != bb.Length) return false;
            int diff = 0;
            for (int i = 0; i < ba.Length; i++) diff |= ba[i] ^ bb[i];
            return diff == 0;
        }
    }

    internal static class PowerEngine
    {
        public static readonly object SyncLock = new object();
        private const string StateMutexName = "Local\\AIKeepAlivePower_StateLock_v1";
        private static readonly string PowerCfgExePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.System),
            "powercfg.exe");

        public const string AiSchemeName = "AI 远程常驻";
        public const string AiSchemeDesc = "专为 AI 远程连接极致低功耗优化：插电/电池全天候不休眠、防 S0 息屏冻结、闲置极暗背光省电、空闲 CPU 5% 降频控温";

        private static readonly object SchemeCacheLock = new object();
        private static readonly Dictionary<string, string> KnownSchemeNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "381b4222-f694-41f0-9685-ff5bb260df2e", "平衡" },
            { "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c", "高性能" },
            { "a1841308-3541-4fab-bc81-f71556f20b4a", "节能" },
            { "e9a42b02-d5df-448d-aa00-03f14749eb61", "卓越性能" }
        };

        public const string GuidSchemeBalanced = "381b4222-f694-41f0-9685-ff5bb260df2e";
        public const string GuidSubSleep       = "238c9fa8-0aad-41ed-83f4-97be242c8f20";
        public const string GuidStandbyIdle    = "29f6c1db-86da-48c5-9fdb-f2b67b1f44da";
        public const string GuidHibernateIdle  = "9d7815a6-7ee4-497e-8888-515a05f02364";
        public const string GuidUnattendSleep  = "7bc4a2f9-d8fc-4469-b07b-33eb785aaca0";

        public const string GuidSubVideo       = "7516b95f-f776-4464-8c53-06167f40cc99";
        public const string GuidVideoIdle      = "3c0bc021-c8a8-4e07-a973-6b14cbcb2b7e";
        public const string GuidVideoConLock   = "8ec4b3a5-6868-48c2-be75-4f3044be88a7";

        public const string GuidSubButtons     = "4f971e89-eebd-4455-a8de-9e59040e7347";
        public const string GuidLidAction      = "5ca83367-6e45-459f-a27b-476b1d01c936";

        public const string GuidSubWlan        = "19cbb8fa-5279-450e-9fac-8a3d5fedd0c1";
        public const string GuidWlanSaving     = "12bbebe6-58d6-4636-95bb-3217ef867c1a";

        public const string GuidSubDisk        = "0012ee47-9041-4b5d-9b77-535fba8b1442";
        public const string GuidDiskIdle       = "6738e2c4-e8a5-4a42-b16a-e040e769756e";

        public const string GuidSubUsb         = "2a737441-1930-4402-8d77-b2bebba308a3";
        public const string GuidUsbSuspend     = "48e6b7a6-50f5-4782-a5d4-53bb8f07e226";

        public const string GuidSubProcessor   = "54533251-82be-4824-96c1-47b60b740d00";
        public const string GuidProcMin        = "893dee8e-2bef-41e0-89c6-b55d0929964c";
        public const string GuidProcMax        = "bc5038f7-23e0-4960-96da-33abaf5935ec";

        private static readonly Regex GuidRegex = new Regex(
            @"([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})",
            RegexOptions.Compiled);

        private static readonly Regex SchemeLineRegex = new Regex(
            @"([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})\s+\((.+?)\)(\s+\*)?",
            RegexOptions.Compiled);

        private static readonly Regex HexValRegex = new Regex(@"0x([0-9a-fA-F]{8})", RegexOptions.Compiled);

        private static readonly object StatusCacheLock = new object();
        private static string _cachedStatusJson;
        private static DateTime _cachedStatusAtUtc = DateTime.MinValue;

        public static string StatePath
        {
            get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "state.json"); }
        }

        private static string StateBackupPath
        {
            get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "state.json.bak"); }
        }

        public static void InvalidateStatusCache()
        {
            lock (StatusCacheLock)
            {
                _cachedStatusJson = null;
                _cachedStatusAtUtc = DateTime.MinValue;
            }
        }

        private static T WithCrossProcessStateLock<T>(Func<T> action)
        {
            lock (SyncLock)
            {
                using (var mutex = new Mutex(false, StateMutexName))
                {
                    bool acquired = false;
                    try
                    {
                        try
                        {
                            acquired = mutex.WaitOne(5000);
                        }
                        catch (AbandonedMutexException)
                        {
                            acquired = true;
                        }
                        if (!acquired)
                        {
                            throw new TimeoutException("等待 state.json 跨进程锁超时。");
                        }
                        return action();
                    }
                    finally
                    {
                        if (acquired)
                        {
                            try { mutex.ReleaseMutex(); } catch { }
                        }
                    }
                }
            }
        }

        private static int RunPowerCfg(string args, out string output)
        {
            var psi = new ProcessStartInfo
            {
                FileName = PowerCfgExePath,
                Arguments = args,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            var stderrBuf = new StringBuilder();
            using (var proc = new Process { StartInfo = psi })
            {
                proc.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs e)
                {
                    if (e.Data != null)
                    {
                        lock (stderrBuf) { stderrBuf.AppendLine(e.Data); }
                    }
                };

                proc.Start();
                proc.BeginErrorReadLine();
                string stdout = proc.StandardOutput.ReadToEnd();

                if (!proc.WaitForExit(10000))
                {
                    try { proc.Kill(); } catch { }
                    try { proc.WaitForExit(2000); } catch { }
                    throw new TimeoutException("powercfg.exe 执行超时: " + args);
                }
                // Wait for async stderr event handler to drain completely
                proc.WaitForExit();

                string stderr;
                lock (stderrBuf) { stderr = stderrBuf.ToString(); }
                output = string.IsNullOrEmpty(stderr) ? stdout : (stdout + Environment.NewLine + stderr);
                return proc.ExitCode;
            }
        }

        private static AppState TryParseStateFile(string path)
        {
            if (!File.Exists(path)) return null;
            string raw = File.ReadAllText(path, Encoding.UTF8);
            if (string.IsNullOrWhiteSpace(raw) || !raw.TrimStart().StartsWith("{")) return null;

            var state = new AppState();
            state.AiSchemeGuid = JsonMini.ExtractString(raw, "aiSchemeGuid");
            state.PreviousSchemeGuid = JsonMini.ExtractString(raw, "previousSchemeGuid");
            state.PreviousSchemeName = JsonMini.ExtractString(raw, "previousSchemeName");
            bool? remEnabled = JsonMini.ExtractBool(raw, "remoteEnabled");
            if (remEnabled.HasValue) state.RemoteEnabled = remEnabled.Value;
            int? remPort = JsonMini.ExtractInt(raw, "remotePort");
            if (remPort.HasValue && remPort.Value >= 1024 && remPort.Value <= 65535) state.RemotePort = remPort.Value;
            state.RemoteToken = JsonMini.ExtractString(raw, "remoteToken");
            bool? tsOnly = JsonMini.ExtractBool(raw, "remoteTailscaleOnly");
            if (tsOnly.HasValue) state.RemoteTailscaleOnly = tsOnly.Value;
            bool? ssSup = JsonMini.ExtractBool(raw, "screenSaverSuppressed");
            if (ssSup.HasValue) state.ScreenSaverSuppressed = ssSup.Value;
            bool? prevSs = JsonMini.ExtractBool(raw, "previousScreenSaveActive");
            if (prevSs.HasValue) state.PreviousScreenSaveActive = prevSs.Value;
            bool? autoDim = JsonMini.ExtractBool(raw, "lowPowerAutoDim");
            if (autoDim.HasValue) state.LowPowerAutoDim = autoDim.Value;
            int? savedBri = JsonMini.ExtractInt(raw, "savedBrightness");
            if (savedBri.HasValue && savedBri.Value >= -1 && savedBri.Value <= 100) state.SavedBrightness = savedBri.Value;
            return state;
        }

        public static AppState LoadState()
        {
            return WithCrossProcessStateLock(delegate
            {
                try
                {
                    var primary = TryParseStateFile(StatePath);
                    if (primary != null) return primary;
                }
                catch
                {
                }
                try
                {
                    var backup = TryParseStateFile(StateBackupPath);
                    if (backup != null) return backup;
                }
                catch
                {
                }
                return new AppState();
            });
        }

        public static void SaveState(AppState state)
        {
            WithCrossProcessStateLock(delegate
            {
                var sb = new StringBuilder();
                sb.AppendLine("{");
                sb.AppendFormat("  \"aiSchemeGuid\": \"{0}\",{1}", JsonMini.Escape(state.AiSchemeGuid ?? ""), Environment.NewLine);
                sb.AppendFormat("  \"previousSchemeGuid\": \"{0}\",{1}", JsonMini.Escape(state.PreviousSchemeGuid ?? ""), Environment.NewLine);
                sb.AppendFormat("  \"previousSchemeName\": \"{0}\",{1}", JsonMini.Escape(state.PreviousSchemeName ?? ""), Environment.NewLine);
                sb.AppendFormat("  \"remoteEnabled\": {0},{1}", state.RemoteEnabled ? "true" : "false", Environment.NewLine);
                sb.AppendFormat("  \"remotePort\": {0},{1}", state.RemotePort > 0 ? state.RemotePort : 18765, Environment.NewLine);
                sb.AppendFormat("  \"remoteToken\": \"{0}\",{1}", JsonMini.Escape(state.RemoteToken ?? ""), Environment.NewLine);
                sb.AppendFormat("  \"remoteTailscaleOnly\": {0},{1}", state.RemoteTailscaleOnly ? "true" : "false", Environment.NewLine);
                sb.AppendFormat("  \"screenSaverSuppressed\": {0},{1}", state.ScreenSaverSuppressed ? "true" : "false", Environment.NewLine);
                sb.AppendFormat("  \"previousScreenSaveActive\": {0},{1}", state.PreviousScreenSaveActive ? "true" : "false", Environment.NewLine);
                sb.AppendFormat("  \"lowPowerAutoDim\": {0},{1}", state.LowPowerAutoDim ? "true" : "false", Environment.NewLine);
                sb.AppendFormat("  \"savedBrightness\": {0}{1}", state.SavedBrightness, Environment.NewLine);
                sb.AppendLine("}");

                string tmpPath = StatePath + ".tmp." + Process.GetCurrentProcess().Id;
                File.WriteAllText(tmpPath, sb.ToString(), new UTF8Encoding(false));
                if (File.Exists(StatePath))
                {
                    File.Replace(tmpPath, StatePath, StateBackupPath, true);
                }
                else
                {
                    File.Move(tmpPath, StatePath);
                }
                return true;
            });
        }

        public static List<PowerSchemeInfo> GetPowerSchemes()
        {
            string output;
            RunPowerCfg("/list", out output);
            var list = new List<PowerSchemeInfo>();
            if (string.IsNullOrEmpty(output)) return list;

            foreach (string line in output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var m = SchemeLineRegex.Match(line);
                if (m.Success)
                {
                    list.Add(new PowerSchemeInfo
                    {
                        Guid = m.Groups[1].Value.ToLowerInvariant(),
                        Name = m.Groups[2].Value.Trim(),
                        Active = m.Groups[3].Success && m.Groups[3].Value.Contains("*")
                    });
                }
            }
            return list;
        }

        public static PowerSchemeInfo GetActiveScheme(AppState stateHint = null)
        {
            if (stateHint != null)
            {
                lock (SchemeCacheLock)
                {
                    if (!string.IsNullOrEmpty(stateHint.AiSchemeGuid))
                    {
                        KnownSchemeNames[stateHint.AiSchemeGuid] = AiSchemeName;
                    }
                    if (!string.IsNullOrEmpty(stateHint.PreviousSchemeGuid) &&
                        !string.IsNullOrEmpty(stateHint.PreviousSchemeName))
                    {
                        KnownSchemeNames[stateHint.PreviousSchemeGuid] = stateHint.PreviousSchemeName;
                    }
                }
            }

            // Fast zero-subprocess Win32 powrprof.dll path (0 powercfg.exe spawns during periodic polling)
            string nativeGuid = NativeMethods.TryGetActiveSchemeGuidNative();
            if (!string.IsNullOrEmpty(nativeGuid))
            {
                string cachedName;
                lock (SchemeCacheLock)
                {
                    KnownSchemeNames.TryGetValue(nativeGuid, out cachedName);
                }
                if (!string.IsNullOrEmpty(cachedName))
                {
                    return new PowerSchemeInfo
                    {
                        Guid = nativeGuid,
                        Name = cachedName,
                        Active = true
                    };
                }
            }

            string output;
            if (RunPowerCfg("/getactivescheme", out output) == 0 && !string.IsNullOrEmpty(output))
            {
                var m = SchemeLineRegex.Match(output);
                if (m.Success)
                {
                    string g = m.Groups[1].Value.ToLowerInvariant();
                    string n = m.Groups[2].Value.Trim();
                    lock (SchemeCacheLock)
                    {
                        KnownSchemeNames[g] = n;
                    }
                    return new PowerSchemeInfo
                    {
                        Guid = g,
                        Name = n,
                        Active = true
                    };
                }
            }

            foreach (var s in GetPowerSchemes())
            {
                lock (SchemeCacheLock)
                {
                    KnownSchemeNames[s.Guid] = s.Name;
                }
                if (s.Active) return s;
            }
            return null;
        }

        public static bool IsAiSchemeActive(PowerSchemeInfo active, AppState state)
        {
            if (active == null) return false;
            if (!string.IsNullOrEmpty(state.AiSchemeGuid) &&
                string.Equals(active.Guid, state.AiSchemeGuid, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            return string.Equals(active.Name, AiSchemeName, StringComparison.Ordinal);
        }

        private static void SetPowerValue(string schemeGuid, string subGroup, string setting, int acVal, int dcVal)
        {
            string outAc;
            if (RunPowerCfg(string.Format("/setacvalueindex {0} {1} {2} {3}", schemeGuid, subGroup, setting, acVal), out outAc) != 0)
            {
                throw new InvalidOperationException("设置交流电源项失败: " + setting + " -> " + outAc.Trim());
            }
            string outDc;
            if (RunPowerCfg(string.Format("/setdcvalueindex {0} {1} {2} {3}", schemeGuid, subGroup, setting, dcVal), out outDc) != 0)
            {
                throw new InvalidOperationException("设置直流电源项失败: " + setting + " -> " + outDc.Trim());
            }
        }

        public static void SuppressWindowsScreenSaver(AppState state)
        {
            if (state == null) return;
            bool previous = state.PreviousScreenSaveActive;
            if (!state.ScreenSaverSuppressed &&
                !NativeMethods.SystemParametersInfo(NativeMethods.SPI_GETSCREENSAVEACTIVE, 0, ref previous, 0))
                return; // Do not change a setting we cannot restore.

            if (!NativeMethods.SystemParametersInfo(
                NativeMethods.SPI_SETSCREENSAVEACTIVE, 0, IntPtr.Zero,
                NativeMethods.SPIF_UPDATEINIFILE | NativeMethods.SPIF_SENDCHANGE))
                return;
            if (!state.ScreenSaverSuppressed)
            {
                state.PreviousScreenSaveActive = previous;
                state.ScreenSaverSuppressed = true;
                SaveState(state);
            }
        }

        public static void RestoreWindowsScreenSaver(AppState state)
        {
            if (state == null || !state.ScreenSaverSuppressed) return;
            if (!NativeMethods.SystemParametersInfo(
                NativeMethods.SPI_SETSCREENSAVEACTIVE,
                state.PreviousScreenSaveActive ? 1u : 0u,
                IntPtr.Zero,
                NativeMethods.SPIF_UPDATEINIFILE | NativeMethods.SPIF_SENDCHANGE))
                throw new InvalidOperationException("恢复屏保失败，已保留原始设置以便重试。");
            state.ScreenSaverSuppressed = false;
            SaveState(state);
        }

        public static void EnableAiMode()
        {
            lock (SyncLock)
            {
                var state = LoadState();
                var schemes = GetPowerSchemes();
                var active = GetActiveScheme();

                string aiGuid = null;
                bool createdNewScheme = false;

                if (!string.IsNullOrEmpty(state.AiSchemeGuid))
                {
                    foreach (var s in schemes)
                    {
                        if (string.Equals(s.Guid, state.AiSchemeGuid, StringComparison.OrdinalIgnoreCase))
                        {
                            aiGuid = s.Guid;
                            break;
                        }
                    }
                }
                if (aiGuid == null)
                {
                    foreach (var s in schemes)
                    {
                        if (string.Equals(s.Name, AiSchemeName, StringComparison.Ordinal))
                        {
                            aiGuid = s.Guid;
                            break;
                        }
                    }
                }
                if (aiGuid == null)
                {
                    string dupOut;
                    if (RunPowerCfg("/duplicatescheme " + GuidSchemeBalanced, out dupOut) != 0)
                    {
                        throw new InvalidOperationException("复制电源方案失败: " + dupOut.Trim());
                    }
                    var m = GuidRegex.Match(dupOut);
                    if (!m.Success)
                    {
                        throw new InvalidOperationException("无法解析新电源方案 GUID: " + dupOut.Trim());
                    }
                    aiGuid = m.Groups[1].Value.ToLowerInvariant();
                    createdNewScheme = true;
                }

                try
                {
                    string renameOut;
                    if (RunPowerCfg(string.Format("/changename {0} \"{1}\" \"{2}\"", aiGuid, AiSchemeName, AiSchemeDesc), out renameOut) != 0)
                    {
                        throw new InvalidOperationException("重命名电源方案失败: " + renameOut.Trim());
                    }

                    SetPowerValue(aiGuid, GuidSubSleep,     GuidStandbyIdle,   0,   0);
                    SetPowerValue(aiGuid, GuidSubSleep,     GuidHibernateIdle, 0,   0);
                    SetPowerValue(aiGuid, GuidSubSleep,     GuidUnattendSleep, 0,   0);
                    SetPowerValue(aiGuid, GuidSubVideo,     GuidVideoIdle,     0,   0);
                    SetPowerValue(aiGuid, GuidSubVideo,     GuidVideoConLock,  0,   0);
                    SetPowerValue(aiGuid, GuidSubButtons,   GuidLidAction,     0,   0);
                    SetPowerValue(aiGuid, GuidSubWlan,      GuidWlanSaving,    0,   1);
                    SetPowerValue(aiGuid, GuidSubDisk,      GuidDiskIdle,      0,   120);
                    SetPowerValue(aiGuid, GuidSubUsb,       GuidUsbSuspend,    0,   1);
                    SetPowerValue(aiGuid, GuidSubProcessor, GuidProcMin,       5,   5);
                    SetPowerValue(aiGuid, GuidSubProcessor, GuidProcMax,       100, 100);

                    string actOut;
                    if (RunPowerCfg("/setactive " + aiGuid, out actOut) != 0)
                    {
                        throw new InvalidOperationException("激活「AI 远程常驻」失败: " + actOut.Trim());
                    }
                }
                catch
                {
                    if (createdNewScheme && !string.IsNullOrEmpty(aiGuid))
                    {
                        string ignoreOut;
                        try { RunPowerCfg("/delete " + aiGuid, out ignoreOut); } catch { }
                    }
                    throw;
                }

                string prevGuid = state.PreviousSchemeGuid;
                string prevName = state.PreviousSchemeName;
                if (active != null && !string.Equals(active.Guid, aiGuid, StringComparison.OrdinalIgnoreCase))
                {
                    prevGuid = active.Guid;
                    prevName = active.Name;
                }
                else if (string.IsNullOrEmpty(prevGuid))
                {
                    prevGuid = GuidSchemeBalanced;
                    prevName = "平衡";
                }

                state.AiSchemeGuid = aiGuid;
                state.PreviousSchemeGuid = prevGuid;
                state.PreviousSchemeName = prevName;
                SuppressWindowsScreenSaver(state);
                SaveState(state);
                InvalidateStatusCache();
            }
        }

        public static PowerSchemeInfo RestoreDailyMode()
        {
            lock (SyncLock)
            {
                var state = LoadState();
                bool restored = false;

                if (!string.IsNullOrEmpty(state.PreviousSchemeGuid) &&
                    !string.Equals(state.PreviousSchemeGuid, state.AiSchemeGuid, StringComparison.OrdinalIgnoreCase))
                {
                    string outPrev;
                    if (RunPowerCfg("/setactive " + state.PreviousSchemeGuid, out outPrev) == 0)
                    {
                        restored = true;
                    }
                }

                if (!restored)
                {
                    string outBal;
                    if (RunPowerCfg("/setactive " + GuidSchemeBalanced, out outBal) != 0)
                    {
                        throw new InvalidOperationException("切回日常电源方案失败: " + outBal.Trim());
                    }
                }

                RestoreWindowsScreenSaver(state);
                InvalidateStatusCache();
                return GetActiveScheme();
            }
        }

        public static Dictionary<string, SettingPair> QueryAllSettingPairs(string schemeGuid)
        {
            var map = new Dictionary<string, SettingPair>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrEmpty(schemeGuid)) return map;

            string output;
            if (RunPowerCfg("/qh " + schemeGuid, out output) != 0 || string.IsNullOrEmpty(output))
            {
                return map;
            }

            var guidMatches = GuidRegex.Matches(output);
            for (int i = 0; i < guidMatches.Count; i++)
            {
                string guid = guidMatches[i].Groups[1].Value.ToLowerInvariant();
                int start = guidMatches[i].Index + guidMatches[i].Length;
                int end = (i + 1 < guidMatches.Count) ? guidMatches[i + 1].Index : output.Length;
                if (end <= start) continue;

                string slice = output.Substring(start, end - start);
                var hexMatches = HexValRegex.Matches(slice);
                if (hexMatches.Count >= 2)
                {
                    int ac = Convert.ToInt32(hexMatches[hexMatches.Count - 2].Groups[1].Value, 16);
                    int dc = Convert.ToInt32(hexMatches[hexMatches.Count - 1].Groups[1].Value, 16);
                    map[guid] = new SettingPair { Ac = ac, Dc = dc };
                }
            }
            return map;
        }

        private static SettingPair LookupPair(Dictionary<string, SettingPair> map, string settingGuid)
        {
            SettingPair pair;
            return map.TryGetValue(settingGuid, out pair) ? pair : null;
        }

        public static SettingPair QuerySettingPair(string schemeGuid, string subGroup, string setting)
        {
            string output;
            if (RunPowerCfg(string.Format("/qh {0} {1} {2}", schemeGuid, subGroup, setting), out output) != 0)
            {
                return null;
            }
            var matches = HexValRegex.Matches(output);
            if (matches.Count < 2) return null;
            int ac = Convert.ToInt32(matches[matches.Count - 2].Groups[1].Value, 16);
            int dc = Convert.ToInt32(matches[matches.Count - 1].Groups[1].Value, 16);
            return new SettingPair { Ac = ac, Dc = dc };
        }

        public static string FormatSeconds(int sec)
        {
            if (sec == 0) return "从不";
            if (sec >= 60 && sec % 60 == 0) return (sec / 60) + " 分钟";
            return sec + " 秒";
        }

        public static string FormatLid(int v)
        {
            switch (v)
            {
                case 0: return "不采取任何操作";
                case 1: return "睡眠";
                case 2: return "休眠";
                case 3: return "关机";
                default: return "未知(" + v + ")";
            }
        }

        public static string FormatWlan(int v)
        {
            switch (v)
            {
                case 0: return "最高性能（不节能）";
                case 1: return "低节能";
                case 2: return "中等节能";
                case 3: return "最高节能";
                default: return "未知(" + v + ")";
            }
        }

        public static string FormatOnOff(int v)
        {
            return v == 0 ? "已禁用" : "已启用";
        }

        public static List<string> GetRecentStandbyEvents(int maxEvents)
        {
            var result = new List<string>();
            try
            {
                string xpath = "*[System[Provider[@Name='Microsoft-Windows-Kernel-Power'] and (EventID=506 or EventID=507 or EventID=42 or EventID=107)]]";
                var query = new EventLogQuery("System", PathType.LogName, xpath)
                {
                    ReverseDirection = true
                };
                using (var reader = new EventLogReader(query))
                {
                    EventRecord record;
                    while (result.Count < maxEvents && (record = reader.ReadEvent()) != null)
                    {
                        using (record)
                        {
                            string timeStr = record.TimeCreated.HasValue
                                ? record.TimeCreated.Value.ToString("yyyy-MM-dd HH:mm:ss")
                                : "未知时间";
                            string msg = string.Empty;
                            try { msg = record.FormatDescription() ?? string.Empty; } catch { }
                            msg = Regex.Replace(msg, @"\s+", " ").Trim();
                            if (msg.Length > 100) msg = msg.Substring(0, 100) + "...";
                            result.Add(string.Format("[{0}] Event {1}: {2}", timeStr, record.Id, msg));
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                result.Add("读取系统事件日志失败: " + ex.Message);
            }
            if (result.Count == 0)
            {
                result.Add("近期无睡眠/现代待机事件（Event 506/507/42/107）。");
            }
            return result;
        }

        public static string BuildStatusJson(bool allowCache)
        {
            if (allowCache)
            {
                lock (StatusCacheLock)
                {
                    if (_cachedStatusJson != null && (DateTime.UtcNow - _cachedStatusAtUtc).TotalSeconds < 2.0)
                    {
                        return _cachedStatusJson;
                    }
                }
            }

            var state = LoadState();
            var active = GetActiveScheme(state);
            var ps = SystemInformation.PowerStatus;
            bool onAc = ps.PowerLineStatus == PowerLineStatus.Online;
            int pct = (int)Math.Round(ps.BatteryLifePercent * 100);
            if (pct < 0 || pct > 100) pct = 100;

            bool isAi = IsAiSchemeActive(active, state);
            string g = active != null ? active.Guid : "";
            string name = active != null ? active.Name : "未知";
            var ep = NetworkHelper.DetectEndpoints();

            var allPairs = QueryAllSettingPairs(g);
            var standby  = LookupPair(allPairs, GuidStandbyIdle);
            var video    = LookupPair(allPairs, GuidVideoIdle);
            var conLock  = LookupPair(allPairs, GuidVideoConLock);
            var unattend = LookupPair(allPairs, GuidUnattendSleep);
            var lid      = LookupPair(allPairs, GuidLidAction);
            var wlan     = LookupPair(allPairs, GuidWlanSaving);
            var pMin     = LookupPair(allPairs, GuidProcMin);
            var pMax     = LookupPair(allPairs, GuidProcMax);
            var events   = GetRecentStandbyEvents(5);

            var sb = new StringBuilder();
            sb.Append("{");
            sb.Append("\"ok\":true,");
            sb.AppendFormat("\"hostName\":\"{0}\",", JsonMini.Escape(Environment.MachineName));
            sb.AppendFormat("\"activeSchemeName\":\"{0}\",", JsonMini.Escape(name));
            sb.AppendFormat("\"activeSchemeGuid\":\"{0}\",", JsonMini.Escape(g));
            sb.AppendFormat("\"isAiActive\":{0},", isAi ? "true" : "false");
            sb.AppendFormat("\"previousSchemeName\":\"{0}\",", JsonMini.Escape(state.PreviousSchemeName ?? "平衡"));
            sb.AppendFormat("\"onAc\":{0},", onAc ? "true" : "false");
            sb.AppendFormat("\"batteryPercent\":{0},", pct);
            sb.AppendFormat("\"tailscaleIp\":\"{0}\",", JsonMini.Escape(ep.TailscaleIp ?? ""));
            sb.AppendFormat("\"lanIp\":\"{0}\",", JsonMini.Escape(ep.LanIp ?? ""));
            sb.Append("\"settings\":{");
            sb.AppendFormat("\"standbyAc\":\"{0}\",\"standbyDc\":\"{1}\",",
                standby != null ? JsonMini.Escape(FormatSeconds(standby.Ac)) : "-",
                standby != null ? JsonMini.Escape(FormatSeconds(standby.Dc)) : "-");
            sb.AppendFormat("\"videoAc\":\"{0}\",\"videoDc\":\"{1}\",",
                video != null ? JsonMini.Escape(FormatSeconds(video.Ac)) : "-",
                video != null ? JsonMini.Escape(FormatSeconds(video.Dc)) : "-");
            sb.AppendFormat("\"conLockAc\":\"{0}\",\"conLockDc\":\"{1}\",",
                conLock != null ? JsonMini.Escape(FormatSeconds(conLock.Ac)) : "-",
                conLock != null ? JsonMini.Escape(FormatSeconds(conLock.Dc)) : "-");
            sb.AppendFormat("\"unattendAc\":\"{0}\",\"unattendDc\":\"{1}\",",
                unattend != null ? JsonMini.Escape(FormatSeconds(unattend.Ac)) : "-",
                unattend != null ? JsonMini.Escape(FormatSeconds(unattend.Dc)) : "-");
            sb.AppendFormat("\"lidAc\":\"{0}\",\"lidDc\":\"{1}\",",
                lid != null ? JsonMini.Escape(FormatLid(lid.Ac)) : "-",
                lid != null ? JsonMini.Escape(FormatLid(lid.Dc)) : "-");
            sb.AppendFormat("\"wlanAc\":\"{0}\",\"wlanDc\":\"{1}\",",
                wlan != null ? JsonMini.Escape(FormatWlan(wlan.Ac)) : "-",
                wlan != null ? JsonMini.Escape(FormatWlan(wlan.Dc)) : "-");
            sb.AppendFormat("\"cpuAc\":\"{0}\",\"cpuDc\":\"{1}\"",
                (pMin != null && pMax != null) ? (pMin.Ac + "% ~ " + pMax.Ac + "%") : "-",
                (pMin != null && pMax != null) ? (pMin.Dc + "% ~ " + pMax.Dc + "%") : "-");
            sb.Append("},");
            sb.Append("\"events\":[");
            for (int i = 0; i < events.Count; i++)
            {
                if (i > 0) sb.Append(",");
                sb.AppendFormat("\"{0}\"", JsonMini.Escape(events[i]));
            }
            sb.Append("],");
            sb.AppendFormat("\"timestamp\":\"{0}\"", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            sb.Append("}");

            string built = sb.ToString();
            lock (StatusCacheLock)
            {
                _cachedStatusJson = built;
                _cachedStatusAtUtc = DateTime.UtcNow;
            }
            return built;
        }

        public static string BuildStatusReport(string lastError)
        {
            var state = LoadState();
            var active = GetActiveScheme(state);
            var ps = SystemInformation.PowerStatus;
            bool onAc = ps.PowerLineStatus == PowerLineStatus.Online;
            int pct = (int)Math.Round(ps.BatteryLifePercent * 100);
            if (pct < 0 || pct > 100) pct = 100;

            var sb = new StringBuilder();
            if (active == null)
            {
                sb.AppendLine("当前电源方案：读取失败");
                return sb.ToString();
            }

            bool isAi = IsAiSchemeActive(active, state);
            sb.AppendFormat("当前电源方案：{0}  [{1}]{2}",
                active.Name,
                isAi ? "AI 远程常驻已开启" : "日常模式",
                Environment.NewLine);
            sb.AppendFormat("方案 GUID   ：{0}{1}", active.Guid, Environment.NewLine);
            sb.AppendFormat("当前供电状态：{0}（电量 {1}%）{2}",
                onAc ? "已插电 (AC)" : "使用电池 (DC)",
                pct,
                Environment.NewLine);
            bool ssActiveNow = false;
            bool ssKnown = NativeMethods.SystemParametersInfo(NativeMethods.SPI_GETSCREENSAVEACTIVE, 0, ref ssActiveNow, 0);
            string ssLabel = ssKnown ? (ssActiveNow ? "开" : "关") : "未知";
            sb.AppendFormat("防屏保触发  ：{0}{1}",
                isAi ? ("常驻模式（系统屏保=" + ssLabel + " · ES_DISPLAY_REQUIRED + 零位移空闲重置）") : ("跟随日常模式（系统屏保=" + ssLabel + "）"),
                Environment.NewLine);
            int curBri = BrightnessHelper.GetBrightness();
            string briTag = curBri >= 0 ? ("当前背光 " + curBri + "%") : "外接/台式显示器";
            sb.AppendFormat("极致低功耗  ：powrprof 原生零子进程轮询 · 闲置 1 分钟极暗背光={0}（{1}）{2}",
                state.LowPowerAutoDim ? "已开启" : "已关闭",
                briTag,
                Environment.NewLine);
            string scopeDesc = state.RemoteTailscaleOnly ? "仅 Tailscale + 本机" : "Tailscale + 局域网 + 本机";
            sb.AppendFormat("手机远程控制：{0}{1}",
                state.RemoteEnabled ? ("已开启（端口 " + state.RemotePort + " · " + scopeDesc + "）") : "未开启（可在托盘右键菜单启用）",
                Environment.NewLine);
            if (!string.IsNullOrEmpty(lastError))
            {
                sb.AppendFormat("最近后台提示：{0}{1}", lastError, Environment.NewLine);
            }
            sb.AppendLine();

            string g = active.Guid;
            var allPairs = QueryAllSettingPairs(g);
            AppendSettingRow(sb, "空闲自动睡眠",       LookupPair(allPairs, GuidStandbyIdle),   FormatSeconds);
            AppendSettingRow(sb, "空闲关闭屏幕",       LookupPair(allPairs, GuidVideoIdle),     FormatSeconds);
            AppendSettingRow(sb, "锁屏后关闭屏幕",     LookupPair(allPairs, GuidVideoConLock),  FormatSeconds);
            AppendSettingRow(sb, "无人参与睡眠超时",   LookupPair(allPairs, GuidUnattendSleep), FormatSeconds);
            AppendSettingRow(sb, "合上笔记本盖子",     LookupPair(allPairs, GuidLidAction),     FormatLid);
            AppendSettingRow(sb, "Wi-Fi 无线网卡节能", LookupPair(allPairs, GuidWlanSaving),    FormatWlan);
            AppendSettingRow(sb, "空闲关闭硬盘",       LookupPair(allPairs, GuidDiskIdle),      FormatSeconds);
            AppendSettingRow(sb, "USB 选择性暂停",     LookupPair(allPairs, GuidUsbSuspend),    FormatOnOff);

            var pMin = LookupPair(allPairs, GuidProcMin);
            var pMax = LookupPair(allPairs, GuidProcMax);
            if (pMin != null && pMax != null)
            {
                sb.AppendFormat("CPU 最小/最大状态 ：插电 {0}% ~ {1}%  |  电池 {2}% ~ {3}%{4}",
                    pMin.Ac, pMax.Ac, pMin.Dc, pMax.Dc, Environment.NewLine);
            }

            sb.AppendLine();
            sb.AppendLine("最近 5 条系统睡眠/现代待机日志（验证合盖是否触发 S0 待机）：");
            foreach (string line in GetRecentStandbyEvents(5))
            {
                sb.AppendLine("  " + line);
            }

            return sb.ToString();
        }

        private static void AppendSettingRow(StringBuilder sb, string label, SettingPair pair, Func<int, string> fmt)
        {
            if (pair == null) return;
            sb.AppendFormat("{0} ：插电 {1}  |  电池 {2}{3}",
                label, fmt(pair.Ac), fmt(pair.Dc), Environment.NewLine);
        }
    }

    internal sealed class RemoteApiServer : IDisposable
    {
        private const int MaxConcurrentConnections = 4;
        private const int MaxRequestsPerWindow = 20;
        private const int MaxAuthFailuresBeforeLockout = 5;
        private static readonly TimeSpan RateWindow = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan AuthLockoutDuration = TimeSpan.FromSeconds(30);

        private TcpListener _listener;
        private Thread _acceptThread;
        private volatile bool _running;
        private int _port;
        private volatile string _token;
        private volatile bool _tailscaleOnly;
        private readonly Action _onPowerChanged;
        private readonly SemaphoreSlim _connGate = new SemaphoreSlim(MaxConcurrentConnections, MaxConcurrentConnections);
        private readonly object _rateLock = new object();
        private readonly Dictionary<string, Queue<DateTime>> _ipHits = new Dictionary<string, Queue<DateTime>>();
        private readonly Dictionary<string, int> _authFailCounts = new Dictionary<string, int>();
        private readonly Dictionary<string, DateTime> _authLockedUntil = new Dictionary<string, DateTime>();

        public bool IsRunning { get { return _running; } }
        public int Port { get { return _port; } }
        public bool TailscaleOnly { get { return _tailscaleOnly; } }
        public string LastError { get; private set; }

        public RemoteApiServer(Action onPowerChanged)
        {
            _onPowerChanged = onPowerChanged;
        }

        public bool Start(int port, string token, bool tailscaleOnly)
        {
            Stop();
            LastError = null;
            _port = port;
            _token = token;
            _tailscaleOnly = tailscaleOnly;
            try
            {
                _listener = new TcpListener(IPAddress.Any, port);
                _listener.Start(8);
                _running = true;
                _acceptThread = new Thread(AcceptLoop)
                {
                    IsBackground = true,
                    Name = "RemoteApiAccept"
                };
                _acceptThread.Start();
                return true;
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                Stop();
                return false;
            }
        }

        public void UpdateToken(string token)
        {
            _token = token;
        }

        public void UpdateTailscaleOnly(bool tailscaleOnly)
        {
            _tailscaleOnly = tailscaleOnly;
        }

        public void Stop()
        {
            _running = false;
            try
            {
                if (_listener != null) _listener.Stop();
            }
            catch
            {
            }
            _listener = null;
        }

        private bool IsRateLimited(string ipKey)
        {
            lock (_rateLock)
            {
                DateTime now = DateTime.UtcNow;
                Queue<DateTime> q;
                if (!_ipHits.TryGetValue(ipKey, out q))
                {
                    if (_ipHits.Count > 64) _ipHits.Clear();
                    q = new Queue<DateTime>();
                    _ipHits[ipKey] = q;
                }
                while (q.Count > 0 && (now - q.Peek()) > RateWindow)
                {
                    q.Dequeue();
                }
                if (q.Count >= MaxRequestsPerWindow) return true;
                q.Enqueue(now);
                return false;
            }
        }

        private bool IsAuthLockedOut(string ipKey)
        {
            lock (_rateLock)
            {
                DateTime until;
                if (_authLockedUntil.TryGetValue(ipKey, out until))
                {
                    if (DateTime.UtcNow < until) return true;
                    _authLockedUntil.Remove(ipKey);
                    _authFailCounts.Remove(ipKey);
                }
                return false;
            }
        }

        private bool RecordAuthFailure(string ipKey)
        {
            lock (_rateLock)
            {
                if (_authFailCounts.Count > 64) { _authFailCounts.Clear(); _authLockedUntil.Clear(); }
                int c;
                _authFailCounts.TryGetValue(ipKey, out c);
                c++;
                _authFailCounts[ipKey] = c;
                if (c >= MaxAuthFailuresBeforeLockout)
                {
                    _authLockedUntil[ipKey] = DateTime.UtcNow.Add(AuthLockoutDuration);
                    return true;
                }
                return false;
            }
        }

        private void ClearAuthFailures(string ipKey)
        {
            lock (_rateLock)
            {
                _authFailCounts.Remove(ipKey);
                _authLockedUntil.Remove(ipKey);
            }
        }

        private void AcceptLoop()
        {
            while (_running)
            {
                try
                {
                    var client = _listener.AcceptTcpClient();
                    if (!_connGate.Wait(0))
                    {
                        try { client.Close(); } catch { }
                        continue;
                    }
                    ThreadPool.QueueUserWorkItem(HandleClient, client);
                }
                catch
                {
                    if (!_running) break;
                    Thread.Sleep(100);
                }
            }
        }

        private void HandleClient(object obj)
        {
            try
            {
                using (var client = (TcpClient)obj)
                {
                    var remoteEp = client.Client.RemoteEndPoint as IPEndPoint;
                    IPAddress remoteIp = remoteEp != null ? remoteEp.Address : null;
                    if (!NetworkHelper.IsAllowedRemoteClient(remoteIp, _tailscaleOnly))
                    {
                        try
                        {
                            using (var s = client.GetStream())
                            {
                                WriteResponse(s, "403 Forbidden", "application/json; charset=utf-8",
                                    "{\"ok\":false,\"error\":\"source_ip_not_allowed\"}");
                            }
                        }
                        catch { }
                        return;
                    }

                    string ipKey = remoteIp.ToString();
                    if (IsRateLimited(ipKey))
                    {
                        try
                        {
                            using (var s = client.GetStream())
                            {
                                WriteResponse(s, "429 Too Many Requests", "application/json; charset=utf-8",
                                    "{\"ok\":false,\"error\":\"rate_limited\"}");
                            }
                        }
                        catch { }
                        return;
                    }

                    client.ReceiveTimeout = 2000;
                    client.SendTimeout = 3000;
                    using (var stream = client.GetStream())
                    {
                        string requestText = ReadHttpHeadersWithDeadline(stream, 3000);
                        if (string.IsNullOrEmpty(requestText)) return;

                        string[] lines = requestText.Split(new[] { "\r\n" }, StringSplitOptions.None);
                        if (lines.Length == 0) return;
                        string[] reqParts = lines[0].Split(' ');
                        if (reqParts.Length < 2) return;

                        string method = reqParts[0].ToUpperInvariant();
                        string rawPath = reqParts[1];
                        int qIdx = rawPath.IndexOf('?');
                        string path = qIdx >= 0 ? rawPath.Substring(0, qIdx) : rawPath;

                        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        for (int i = 1; i < lines.Length; i++)
                        {
                            int col = lines[i].IndexOf(':');
                            if (col > 0)
                            {
                                string k = lines[i].Substring(0, col).Trim();
                                string v = lines[i].Substring(col + 1).Trim();
                                headers[k] = v;
                            }
                        }

                        // Strict Host header validation (anti-DNS-rebinding)
                        string hostHeader;
                        if (!headers.TryGetValue("Host", out hostHeader) ||
                            !NetworkHelper.IsAllowedHostHeader(hostHeader, _port))
                        {
                            WriteResponse(stream, "403 Forbidden", "application/json; charset=utf-8",
                                "{\"ok\":false,\"error\":\"invalid_host\"}");
                            return;
                        }

                        // Reject cross-origin browser requests (no wildcard CORS)
                        string originHeader;
                        if (headers.TryGetValue("Origin", out originHeader) && !string.IsNullOrEmpty(originHeader))
                        {
                            string expectedHttpOrigin = "http://" + hostHeader.Trim();
                            string expectedHttpsOrigin = "https://" + hostHeader.Trim();
                            if (!string.Equals(originHeader, expectedHttpOrigin, StringComparison.OrdinalIgnoreCase) &&
                                !string.Equals(originHeader, expectedHttpsOrigin, StringComparison.OrdinalIgnoreCase))
                            {
                                WriteResponse(stream, "403 Forbidden", "application/json; charset=utf-8",
                                    "{\"ok\":false,\"error\":\"cross_origin_forbidden\"}");
                                return;
                            }
                        }

                        if (method == "GET" && path == "/api/ping")
                        {
                            WriteResponse(stream, "200 OK", "application/json; charset=utf-8",
                                "{\"ok\":true,\"service\":\"ai-keepalive-power\",\"version\":\"2.4.0\"}");
                            return;
                        }

                        if (method == "GET" && path == "/")
                        {
                            WriteResponse(stream, "200 OK", "text/html; charset=utf-8", BuildFallbackWebHtml());
                            return;
                        }

                        if (IsAuthLockedOut(ipKey))
                        {
                            WriteResponse(stream, "429 Too Many Requests", "application/json; charset=utf-8",
                                "{\"ok\":false,\"error\":\"auth_locked_out\"}");
                            return;
                        }

                        string suppliedToken = null;
                        string authHeader;
                        if (headers.TryGetValue("Authorization", out authHeader) &&
                            authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                        {
                            suppliedToken = authHeader.Substring(7).Trim();
                        }
                        else
                        {
                            string xTok;
                            if (headers.TryGetValue("X-Auth-Token", out xTok))
                            {
                                suppliedToken = xTok.Trim();
                            }
                        }

                        if (!NetworkHelper.ConstantTimeEquals(suppliedToken, _token))
                        {
                            bool lockedNow = RecordAuthFailure(ipKey);
                            WriteResponse(
                                stream,
                                lockedNow ? "429 Too Many Requests" : "401 Unauthorized",
                                "application/json; charset=utf-8",
                                lockedNow ? "{\"ok\":false,\"error\":\"auth_locked_out\"}" : "{\"ok\":false,\"error\":\"unauthorized\"}");
                            return;
                        }

                        ClearAuthFailures(ipKey);

                        if (method == "GET" && path == "/api/status")
                        {
                            WriteResponse(stream, "200 OK", "application/json; charset=utf-8", PowerEngine.BuildStatusJson(true));
                            return;
                        }

                        if (method == "POST" && path == "/api/enable")
                        {
                            PowerEngine.EnableAiMode();
                            if (_onPowerChanged != null) _onPowerChanged();
                            WriteResponse(stream, "200 OK", "application/json; charset=utf-8", PowerEngine.BuildStatusJson(false));
                            return;
                        }

                        if (method == "POST" && path == "/api/restore")
                        {
                            PowerEngine.RestoreDailyMode();
                            if (_onPowerChanged != null) _onPowerChanged();
                            WriteResponse(stream, "200 OK", "application/json; charset=utf-8", PowerEngine.BuildStatusJson(false));
                            return;
                        }

                        WriteResponse(stream, "404 Not Found", "application/json; charset=utf-8",
                            "{\"ok\":false,\"error\":\"not_found\"}");
                    }
                }
            }
            catch
            {
            }
            finally
            {
                try { _connGate.Release(); } catch { }
            }
        }

        private static string ReadHttpHeadersWithDeadline(NetworkStream stream, int maxTotalMs)
        {
            byte[] buf = new byte[4096];
            int total = 0;
            var sw = Stopwatch.StartNew();
            while (total < buf.Length && sw.ElapsedMilliseconds < maxTotalMs)
            {
                int remaining = (int)(maxTotalMs - sw.ElapsedMilliseconds);
                if (remaining <= 0) break;
                stream.ReadTimeout = Math.Min(remaining, 1500);
                int n = stream.Read(buf, total, buf.Length - total);
                if (n <= 0) break;
                total += n;
                string s = Encoding.UTF8.GetString(buf, 0, total);
                int idx = s.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                if (idx >= 0) return s.Substring(0, idx);
            }
            return null;
        }

        private static void WriteResponse(NetworkStream stream, string status, string contentType, string body)
        {
            byte[] bodyBytes = Encoding.UTF8.GetBytes(body ?? "");
            string header = string.Format(
                "HTTP/1.1 {0}\r\n" +
                "Content-Type: {1}\r\n" +
                "Content-Length: {2}\r\n" +
                "X-Content-Type-Options: nosniff\r\n" +
                "X-Frame-Options: DENY\r\n" +
                "Cache-Control: no-store\r\n" +
                "Connection: close\r\n\r\n",
                status, contentType, bodyBytes.Length);
            byte[] headerBytes = Encoding.ASCII.GetBytes(header);
            stream.Write(headerBytes, 0, headerBytes.Length);
            if (bodyBytes.Length > 0) stream.Write(bodyBytes, 0, bodyBytes.Length);
        }

        private static string BuildFallbackWebHtml()
        {
            return "<!doctype html><html lang='zh-CN'><head><meta charset='utf-8'/>" +
                "<meta name='viewport' content='width=device-width,initial-scale=1'/>" +
                "<title>AI 远程常驻控制台</title>" +
                "<style>body{margin:0;font-family:system-ui,-apple-system,sans-serif;background:#0d1117;color:#e6edf3;padding:20px;}" +
                ".card{max-width:460px;margin:0 auto;background:#161b22;border:1px solid #30363d;border-radius:14px;padding:18px;}" +
                "h2{margin:0 0 12px;font-size:20px;}input,button{width:100%;box-sizing:border-box;padding:11px;border-radius:9px;border:1px solid #30363d;font-size:15px;margin-top:8px;}" +
                "input{background:#0d1117;color:#e6edf3;}button{cursor:pointer;border:none;font-weight:600;color:#fff;background:#10b981;}" +
                "button.sec{background:#475569;}pre{background:#0d1117;border:1px solid #30363d;border-radius:9px;padding:10px;white-space:pre-wrap;font-size:13px;line-height:1.5;}</style></head><body>" +
                "<div class='card'><h2>AI 远程常驻 · 网页控制台</h2>" +
                "<input id='tok' type='password' placeholder='粘贴电脑端访问 Token'/>" +
                "<button onclick='act(\"GET\",\"/api/status\")'>刷新电脑状态</button>" +
                "<button onclick='act(\"POST\",\"/api/enable\")'>开启 AI 远程常驻（合盖不休眠）</button>" +
                "<button class='sec' onclick='act(\"POST\",\"/api/restore\")'>恢复日常电源模式</button>" +
                "<pre id='out'>请输入电脑托盘中的访问 Token 后点击刷新（建议通过 Tailscale 加密隧道访问）。</pre></div>" +
                "<script>const tokEl=document.getElementById('tok');tokEl.value=sessionStorage.getItem('akp_tok')||'';" +
                "async function act(m,p){const t=tokEl.value.trim();sessionStorage.setItem('akp_tok',t);" +
                "const out=document.getElementById('out');out.textContent='请求中...';" +
                "try{const r=await fetch(p,{method:m,headers:{'Authorization':'Bearer '+t}});" +
                "const d=await r.json();if(!r.ok){out.textContent='鉴权失败或错误: '+JSON.stringify(d);return;}" +
                "out.textContent='主机: '+d.hostName+'\\n模式: '+d.activeSchemeName+(d.isAiActive?' [已开启常驻]':' [日常模式]')+" +
                "'\\n供电: '+(d.onAc?'已插电 AC ':'电池 DC ')+d.batteryPercent+'%\\n合盖(AC/DC): '+d.settings.lidAc+' / '+d.settings.lidDc+" +
                "'\\nWi-Fi(AC): '+d.settings.wlanAc+'\\nCPU(AC): '+d.settings.cpuAc+'\\n\\n近期待机日志:\\n'+d.events.join('\\n');" +
                "}catch(e){out.textContent='连接失败: '+e;}}</script></body></html>";
        }

        public void Dispose()
        {
            Stop();
            try { _connGate.Dispose(); } catch { }
        }
    }

    internal static class StartupHelper
    {
        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string ValueName = "AIKeepAlivePowerTray";

        public static bool IsEnabled()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false))
                {
                    if (key == null) return false;
                    object val = key.GetValue(ValueName);
                    return val != null && !string.IsNullOrEmpty(val.ToString());
                }
            }
            catch
            {
                return false;
            }
        }

        public static void SetEnabled(bool enable)
        {
            using (var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true))
            {
                if (key == null) return;
                if (enable)
                {
                    key.SetValue(ValueName, "\"" + Application.ExecutablePath + "\"");
                }
                else
                {
                    key.DeleteValue(ValueName, false);
                }
            }
        }
    }

    internal static class TrayIconFactory
    {
        public static Icon CreateStatusIcon(Color badgeColor, bool activeBolt)
        {
            using (var bmp = new Bitmap(32, 32))
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);

                using (var bgBrush = new SolidBrush(Color.FromArgb(245, 22, 27, 34)))
                using (var ringPen = new Pen(badgeColor, 3.0f))
                {
                    g.FillEllipse(bgBrush, 2, 2, 28, 28);
                    g.DrawEllipse(ringPen, 3.5f, 3.5f, 25f, 25f);
                }

                if (activeBolt)
                {
                    PointF[] bolt =
                    {
                        new PointF(17.5f, 7.5f),
                        new PointF(10.5f, 17.0f),
                        new PointF(15.5f, 17.0f),
                        new PointF(14.0f, 24.5f),
                        new PointF(21.5f, 14.5f),
                        new PointF(16.5f, 14.5f)
                    };
                    using (var boltBrush = new SolidBrush(badgeColor))
                    {
                        g.FillPolygon(boltBrush, bolt);
                    }
                }
                else
                {
                    using (var dotBrush = new SolidBrush(badgeColor))
                    {
                        g.FillEllipse(dotBrush, 11.5f, 11.5f, 9f, 9f);
                    }
                }

                IntPtr hIcon = bmp.GetHicon();
                try
                {
                    using (var tempIcon = Icon.FromHandle(hIcon))
                    {
                        return (Icon)tempIcon.Clone();
                    }
                }
                finally
                {
                    NativeMethods.DestroyIcon(hIcon);
                }
            }
        }
    }

    internal sealed class StatusDialog : Form
    {
        private readonly TextBox _reportBox;
        private readonly Button _toggleBtn;
        private readonly Action _onToggle;
        private readonly Func<bool> _isAiActive;
        private readonly Func<string> _getLastError;

        public StatusDialog(Action onToggle, Func<bool> isAiActive, Func<string> getLastError)
        {
            _onToggle = onToggle;
            _isAiActive = isAiActive;
            _getLastError = getLastError;

            Text = "AI 远程常驻 · 电源与合盖状态";
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ClientSize = new Size(640, 430);
            BackColor = Color.FromArgb(24, 28, 36);
            ForeColor = Color.FromArgb(230, 237, 243);
            Font = new Font("Microsoft YaHei UI", 9.5f);

            _reportBox = new TextBox
            {
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                BorderStyle = BorderStyle.FixedSingle,
                BackColor = Color.FromArgb(16, 20, 26),
                ForeColor = Color.FromArgb(224, 232, 240),
                Font = new Font("Consolas", 9.5f),
                Location = new Point(16, 16),
                Size = new Size(608, 354)
            };

            _toggleBtn = new Button
            {
                Location = new Point(16, 382),
                Size = new Size(190, 32),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(16, 185, 129),
                ForeColor = Color.White,
                Cursor = Cursors.Hand
            };
            _toggleBtn.FlatAppearance.BorderSize = 0;
            _toggleBtn.Click += delegate
            {
                _onToggle();
                RefreshReport();
            };

            var refreshBtn = new Button
            {
                Text = "刷新状态",
                Location = new Point(428, 382),
                Size = new Size(92, 32),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(48, 56, 68),
                ForeColor = Color.White,
                Cursor = Cursors.Hand
            };
            refreshBtn.FlatAppearance.BorderSize = 0;
            refreshBtn.Click += delegate { RefreshReport(); };

            var closeBtn = new Button
            {
                Text = "关闭",
                Location = new Point(532, 382),
                Size = new Size(92, 32),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(48, 56, 68),
                ForeColor = Color.White,
                Cursor = Cursors.Hand
            };
            closeBtn.FlatAppearance.BorderSize = 0;
            closeBtn.Click += delegate { Close(); };

            Controls.Add(_reportBox);
            Controls.Add(_toggleBtn);
            Controls.Add(refreshBtn);
            Controls.Add(closeBtn);

            RefreshReport();
        }

        public void RefreshReport()
        {
            _reportBox.Text = PowerEngine.BuildStatusReport(_getLastError());
            _reportBox.SelectionStart = 0;
            _reportBox.SelectionLength = 0;

            bool aiOn = _isAiActive();
            _toggleBtn.Text = aiOn ? "切回日常电源模式" : "开启 AI 远程常驻";
            _toggleBtn.BackColor = aiOn
                ? Color.FromArgb(71, 85, 105)
                : Color.FromArgb(16, 185, 129);
        }
    }

    internal sealed class PairingDialog : Form
    {
        private readonly TextBox _infoBox;
        private readonly Button _toggleRemoteBtn;
        private readonly Button _copyPairBtn;
        private readonly Action _onToggleRemote;
        private readonly Action _onRegenerateToken;
        private readonly Func<bool> _isRemoteRunning;
        private string _latestPairUri;

        public PairingDialog(Action onToggleRemote, Action onRegenerateToken, Func<bool> isRemoteRunning)
        {
            _onToggleRemote = onToggleRemote;
            _onRegenerateToken = onRegenerateToken;
            _isRemoteRunning = isRemoteRunning;

            Text = "手机远程控制与 Tailscale 配对信息";
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ClientSize = new Size(640, 420);
            BackColor = Color.FromArgb(24, 28, 36);
            ForeColor = Color.FromArgb(230, 237, 243);
            Font = new Font("Microsoft YaHei UI", 9.5f);

            _infoBox = new TextBox
            {
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                BorderStyle = BorderStyle.FixedSingle,
                BackColor = Color.FromArgb(16, 20, 26),
                ForeColor = Color.FromArgb(224, 232, 240),
                Font = new Font("Consolas", 9.5f),
                Location = new Point(16, 16),
                Size = new Size(608, 344)
            };

            _toggleRemoteBtn = new Button
            {
                Location = new Point(16, 372),
                Size = new Size(146, 32),
                FlatStyle = FlatStyle.Flat,
                ForeColor = Color.White,
                Cursor = Cursors.Hand
            };
            _toggleRemoteBtn.FlatAppearance.BorderSize = 0;
            _toggleRemoteBtn.Click += delegate
            {
                _onToggleRemote();
                RefreshInfo();
            };

            _copyPairBtn = new Button
            {
                Text = "复制安卓配对码",
                Location = new Point(172, 372),
                Size = new Size(140, 32),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(37, 99, 235),
                ForeColor = Color.White,
                Cursor = Cursors.Hand
            };
            _copyPairBtn.FlatAppearance.BorderSize = 0;
            _copyPairBtn.Click += delegate
            {
                if (!string.IsNullOrEmpty(_latestPairUri))
                {
                    Clipboard.SetText(_latestPairUri);
                    MessageBox.Show("已复制配对码！在安卓端「远程电脑」页面点击「从剪贴板解析配对码」即可一键绑定。",
                        "配对码已复制", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            };

            var regenBtn = new Button
            {
                Text = "重置 Token",
                Location = new Point(322, 372),
                Size = new Size(92, 32),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(71, 85, 105),
                ForeColor = Color.White,
                Cursor = Cursors.Hand
            };
            regenBtn.FlatAppearance.BorderSize = 0;
            regenBtn.Click += delegate
            {
                _onRegenerateToken();
                RefreshInfo();
            };

            var fwBtn = new Button
            {
                Text = "放行防火墙",
                Location = new Point(422, 372),
                Size = new Size(94, 32),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(48, 56, 68),
                ForeColor = Color.White,
                Cursor = Cursors.Hand
            };
            fwBtn.FlatAppearance.BorderSize = 0;
            fwBtn.Click += delegate { ConfigureFirewallRule(); };

            var closeBtn = new Button
            {
                Text = "刷新 / 关闭",
                Location = new Point(524, 372),
                Size = new Size(100, 32),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(48, 56, 68),
                ForeColor = Color.White,
                Cursor = Cursors.Hand
            };
            closeBtn.FlatAppearance.BorderSize = 0;
            closeBtn.Click += delegate { Close(); };

            Controls.Add(_infoBox);
            Controls.Add(_toggleRemoteBtn);
            Controls.Add(_copyPairBtn);
            Controls.Add(regenBtn);
            Controls.Add(fwBtn);
            Controls.Add(closeBtn);

            RefreshInfo();
        }

        private void ConfigureFirewallRule()
        {
            try
            {
                var state = PowerEngine.LoadState();
                int port = state.RemotePort > 0 ? state.RemotePort : 18765;
                string exe = Application.ExecutablePath.Replace("'", "''");
                string remoteAddr = state.RemoteTailscaleOnly
                    ? "@('100.64.0.0/10')"
                    : "@('100.64.0.0/10','LocalSubnet')";
                string psCmd =
                    "$r='AI KeepAlive Power Remote API';" +
                    "Get-NetFirewallRule -DisplayName $r -ErrorAction SilentlyContinue | Remove-NetFirewallRule;" +
                    "New-NetFirewallRule -DisplayName $r -Direction Inbound -Action Allow -Protocol TCP -LocalPort " + port +
                    " -Program '" + exe + "' -RemoteAddress " + remoteAddr + " -Profile Any | Out-Null";
                var psi = new ProcessStartInfo
                {
                    FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"WindowsPowerShell\v1.0\powershell.exe"),
                    Arguments = "-NoProfile -ExecutionPolicy Bypass -Command \"" + psCmd + "\"",
                    UseShellExecute = true,
                    Verb = "runas"
                };
                using (var p = Process.Start(psi))
                {
                    if (p != null) p.WaitForExit(15000);
                }
                MessageBox.Show("防火墙规则已更新（TCP " + port + "，仅放行" + (state.RemoteTailscaleOnly ? "Tailscale" : "Tailscale 与局域网") + "）。",
                    "防火墙配置完成", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show("配置防火墙取消或失败：" + ex.Message, "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        public void RefreshInfo()
        {
            var state = PowerEngine.LoadState();
            bool running = _isRemoteRunning();
            int port = state.RemotePort > 0 ? state.RemotePort : 18765;
            string token = state.RemoteToken ?? "";
            var ep = NetworkHelper.DetectEndpoints();

            string tsUrl = !string.IsNullOrEmpty(ep.TailscaleIp)
                ? string.Format("http://{0}:{1}", ep.TailscaleIp, port)
                : "未检测到 Tailscale 虚拟网卡（跨外网控制请先安装 Tailscale）";
            string lanUrl = !string.IsNullOrEmpty(ep.LanIp)
                ? string.Format("http://{0}:{1}", ep.LanIp, port)
                : "未检测到局域网 IPv4";
            string bestUrl = !string.IsNullOrEmpty(ep.BestHost)
                ? string.Format("http://{0}:{1}", ep.BestHost, port)
                : string.Format("http://127.0.0.1:{0}", port);

            _latestPairUri = string.Format("aikeepalive://pair?url={0}&token={1}&name={2}",
                Uri.EscapeDataString(bestUrl),
                Uri.EscapeDataString(token),
                Uri.EscapeDataString(Environment.MachineName));

            var sb = new StringBuilder();
            sb.AppendFormat("远程接口状态  ：{0}{1}", running ? ("运行中（监听端口 " + port + "）") : "已停止", Environment.NewLine);
            sb.AppendFormat("访问来源限制  ：{0}{1}", state.RemoteTailscaleOnly ? "仅限 Tailscale (100.64.0.0/10) 与本机（推荐，防局域网嗅探）" : "Tailscale + 局域网 + 本机（公网已拦截）", Environment.NewLine);
            sb.AppendFormat("本机主机名    ：{0}{1}", Environment.MachineName, Environment.NewLine);
            sb.AppendFormat("Tailscale 地址：{0}{1}", tsUrl, Environment.NewLine);
            sb.AppendFormat("局域网地址    ：{0}{1}", lanUrl, Environment.NewLine);
            sb.AppendFormat("访问 Token    ：{0}{1}", string.IsNullOrEmpty(token) ? "（开启后自动生成）" : token, Environment.NewLine);
            sb.AppendLine();
            sb.AppendLine("安卓一键配对码（点击下方「复制安卓配对码」发送给手机）：");
            sb.AppendLine("  " + _latestPairUri);
            sb.AppendLine();
            sb.AppendLine("安全提示：");
            sb.AppendLine("  1. 优先使用 Tailscale 地址（WireGuard 端到端加密），可在右键菜单勾选「仅允许 Tailscale」；");
            sb.AppendLine("  2. 在公共/不信任 Wi-Fi 下请务必勾选「仅允许 Tailscale」或关闭远程控制；");
            sb.AppendLine("  3. 已强制校验来源 IP、Host 头与同源策略（无通配 CORS），并内置限流保护。");

            _infoBox.Text = sb.ToString();
            _infoBox.SelectionStart = 0;
            _infoBox.SelectionLength = 0;

            _toggleRemoteBtn.Text = running ? "停止远程控制" : "开启远程控制";
            _toggleRemoteBtn.BackColor = running
                ? Color.FromArgb(180, 83, 9)
                : Color.FromArgb(16, 185, 129);
            _copyPairBtn.Enabled = running && !string.IsNullOrEmpty(token);
        }
    }

    internal sealed class TrayAppContext : ApplicationContext
    {
        private const int AutoDimIdleSeconds = 60;

        private readonly Control _uiMarshal;
        private readonly NotifyIcon _trayIcon;
        private readonly ContextMenuStrip _menu;
        private readonly ToolStripMenuItem _headerItem;
        private readonly ToolStripMenuItem _enableItem;
        private readonly ToolStripMenuItem _restoreItem;
        private readonly ToolStripMenuItem _autoDimItem;
        private readonly ToolStripMenuItem _remoteItem;
        private readonly ToolStripMenuItem _tailscaleOnlyItem;
        private readonly ToolStripMenuItem _startupItem;
        private readonly System.Windows.Forms.Timer _syncTimer;
        private readonly System.Windows.Forms.Timer _wakeWatchTimer;
        private readonly RemoteApiServer _remoteServer;

        private readonly Icon _iconAiAc;
        private readonly Icon _iconAiDc;
        private readonly Icon _iconDaily;

        private StatusDialog _statusDialog;
        private PairingDialog _pairingDialog;
        private bool _currentIsAi;
        private bool _displayWakeLockHeld;
        private bool _isAutoDimmed;
        private int _preDimBrightness = -1;
        private uint _lastObservedInputTick;
        private uint _lastSyntheticInputTick;
        private bool _hasSyntheticTick;
        private Point _lastObservedCursorPos;
        private DateTime _lastRealHumanInputUtc;
        private volatile bool _exiting;
        private string _lastBgError;

        public TrayAppContext()
        {
            // Force a real HWND on the WinForms UI thread before any background callbacks fire
            _uiMarshal = new Control();
            IntPtr _ = _uiMarshal.Handle;

            _iconAiAc  = TrayIconFactory.CreateStatusIcon(Color.FromArgb(16, 185, 129), true);
            _iconAiDc  = TrayIconFactory.CreateStatusIcon(Color.FromArgb(245, 158, 11), true);
            _iconDaily = TrayIconFactory.CreateStatusIcon(Color.FromArgb(148, 163, 184), false);

            _remoteServer = new RemoteApiServer(OnRemotePowerChanged);

            _menu = new ContextMenuStrip();
            _menu.Opening += delegate { RefreshState(); };

            _headerItem = new ToolStripMenuItem("正在检测电源状态...")
            {
                Enabled = false,
                Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold)
            };

            _enableItem = new ToolStripMenuItem("开启 AI 远程常驻（插电/电池极致低功耗不休眠）", null, delegate { OnEnableClicked(); });
            _restoreItem = new ToolStripMenuItem("恢复日常电源模式", null, delegate { OnRestoreClicked(); });
            _autoDimItem = new ToolStripMenuItem("闲置 1 分钟自动极暗省电（动鼠/按键即亮）", null, delegate { OnToggleAutoDim(); });
            _remoteItem = new ToolStripMenuItem("开启手机远程控制（端口 18765）", null, delegate { OnToggleRemote(); });
            _tailscaleOnlyItem = new ToolStripMenuItem("仅允许 Tailscale 与本机访问（更安全）", null, delegate { OnToggleTailscaleOnly(); });
            var pairingItem = new ToolStripMenuItem("手机配对信息与远程地址...", null, delegate { ShowPairingDialog(); });
            var statusItem = new ToolStripMenuItem("查看电源参数与合盖日志...", null, delegate { ShowStatusDialog(); });
            _startupItem = new ToolStripMenuItem("开机自动启动托盘", null, delegate { OnToggleStartup(); });
            var openDirItem = new ToolStripMenuItem("打开工具目录", null, delegate { OpenAppDirectory(); });
            var exitItem = new ToolStripMenuItem("退出托盘（不影响当前电源方案）", null, delegate { ExitApp(); });

            _menu.Items.Add(_headerItem);
            _menu.Items.Add(new ToolStripSeparator());
            _menu.Items.Add(_enableItem);
            _menu.Items.Add(_restoreItem);
            _menu.Items.Add(_autoDimItem);
            _menu.Items.Add(new ToolStripSeparator());
            _menu.Items.Add(_remoteItem);
            _menu.Items.Add(_tailscaleOnlyItem);
            _menu.Items.Add(pairingItem);
            _menu.Items.Add(statusItem);
            _menu.Items.Add(_startupItem);
            _menu.Items.Add(openDirItem);
            _menu.Items.Add(new ToolStripSeparator());
            _menu.Items.Add(exitItem);

            _trayIcon = new NotifyIcon
            {
                ContextMenuStrip = _menu,
                Visible = true,
                Icon = _iconDaily,
                Text = "AI 远程常驻电源管理"
            };
            _trayIcon.MouseClick += OnTrayMouseClick;

            SystemEvents.PowerModeChanged += OnSystemPowerModeChanged;

            _lastRealHumanInputUtc = DateTime.UtcNow;
            _lastObservedCursorPos = SafeGetCursorPos();
            uint initTick;
            if (NativeMethods.TryGetLastInputTick(out initTick))
            {
                _lastObservedInputTick = initTick;
            }

            var initState = PowerEngine.LoadState();
            // Crash-safe brightness recovery if previous session terminated while auto-dimmed
            if (initState.SavedBrightness > 5)
            {
                int curBri = BrightnessHelper.GetBrightness();
                if (curBri >= 0 && curBri <= 5)
                {
                    BrightnessHelper.SetBrightness(initState.SavedBrightness);
                }
                initState.SavedBrightness = -1;
                PowerEngine.SaveState(initState);
            }

            if (initState.RemoteEnabled)
            {
                if (string.IsNullOrEmpty(initState.RemoteToken))
                {
                    initState.RemoteToken = NetworkHelper.GenerateSecureToken();
                    PowerEngine.SaveState(initState);
                }
                if (!_remoteServer.Start(initState.RemotePort > 0 ? initState.RemotePort : 18765, initState.RemoteToken, initState.RemoteTailscaleOnly))
                {
                    _lastBgError = "远程接口启动失败: " + _remoteServer.LastError;
                }
            }

            _wakeWatchTimer = new System.Windows.Forms.Timer { Interval = 400 };
            _wakeWatchTimer.Tick += delegate
            {
                if (_exiting || !_isAutoDimmed)
                {
                    _wakeWatchTimer.Stop();
                    return;
                }
                if (DetectRealHumanActivity())
                {
                    RestoreAutoDimBrightness(PowerEngine.LoadState());
                }
            };

            _syncTimer = new System.Windows.Forms.Timer { Interval = 25000 };
            _syncTimer.Tick += delegate
            {
                RefreshState();
                // Keep resident footprint minimal after HTTP bursts when no UI dialog is open
                if ((_statusDialog == null || _statusDialog.IsDisposed) &&
                    (_pairingDialog == null || _pairingDialog.IsDisposed))
                {
                    try
                    {
                        using (var p = Process.GetCurrentProcess())
                        {
                            if (p.WorkingSet64 > 10L * 1024L * 1024L) TrimMemory();
                        }
                    }
                    catch { }
                }
            };
            _syncTimer.Start();

            RefreshState();
            TrimMemory();
        }

        private void RunOnUiThread(Action action)
        {
            if (_exiting || _uiMarshal.IsDisposed || !_uiMarshal.IsHandleCreated) return;
            try
            {
                if (_uiMarshal.InvokeRequired)
                {
                    _uiMarshal.BeginInvoke(action);
                }
                else
                {
                    action();
                }
            }
            catch (Exception ex)
            {
                _lastBgError = "UI 线程调度异常: " + ex.Message;
            }
        }

        private void OnRemotePowerChanged()
        {
            RunOnUiThread(delegate
            {
                RefreshState();
                if (_statusDialog != null && !_statusDialog.IsDisposed) _statusDialog.RefreshReport();
            });
        }

        private void OnTrayMouseClick(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                ShowStatusDialog();
            }
        }

        private void OnSystemPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            RunOnUiThread(delegate
            {
                PowerEngine.InvalidateStatusCache();
                RefreshState();
                if (_statusDialog != null && !_statusDialog.IsDisposed) _statusDialog.RefreshReport();
            });
        }

        private static Point SafeGetCursorPos()
        {
            try { return Cursor.Position; }
            catch { return Point.Empty; }
        }

        private bool DetectRealHumanActivity()
        {
            Point curPos = SafeGetCursorPos();
            bool cursorMoved = (curPos != _lastObservedCursorPos);

            uint curTick;
            bool gotTick = NativeMethods.TryGetLastInputTick(out curTick);
            bool tickChangedByHuman = false;
            if (gotTick && curTick != _lastObservedInputTick)
            {
                if (!_hasSyntheticTick)
                {
                    tickChangedByHuman = true;
                }
                else
                {
                    uint deltaFromSyn = unchecked(curTick - _lastSyntheticInputTick);
                    if (cursorMoved || deltaFromSyn > 32)
                    {
                        tickChangedByHuman = true;
                    }
                }
                _lastObservedInputTick = curTick;
            }

            if (cursorMoved || tickChangedByHuman)
            {
                _lastObservedCursorPos = curPos;
                _lastRealHumanInputUtc = DateTime.UtcNow;
                return true;
            }
            return false;
        }

        private void RestoreAutoDimBrightness(AppState state)
        {
            _wakeWatchTimer.Stop();
            if (!_isAutoDimmed) return;
            _isAutoDimmed = false;

            int target = _preDimBrightness;
            if (target <= 5 && state != null && state.SavedBrightness > 5)
            {
                target = state.SavedBrightness;
            }
            if (target > 0)
            {
                BrightnessHelper.SetBrightness(target);
            }
            _preDimBrightness = -1;
            if (state != null && state.SavedBrightness != -1)
            {
                state.SavedBrightness = -1;
                try { PowerEngine.SaveState(state); } catch { }
            }
        }

        private void ApplyDisplayWakeAndScreenSaverGuard(bool holdActive, AppState state)
        {
            bool humanActiveNow = DetectRealHumanActivity();

            if (holdActive)
            {
                // Layer 1: Assert kernel execution state (prevents sleep, monitor pipeline off, and native screensaver)
                NativeMethods.SetThreadExecutionState(
                    NativeMethods.ES_CONTINUOUS |
                    NativeMethods.ES_SYSTEM_REQUIRED |
                    NativeMethods.ES_DISPLAY_REQUIRED);
                _displayWakeLockHeld = true;

                // Layer 2: Ensure Windows ScreenSaveActive is persisted as 0 (session + registry)
                bool ssNow = false;
                if (!state.ScreenSaverSuppressed ||
                    (NativeMethods.SystemParametersInfo(NativeMethods.SPI_GETSCREENSAVEACTIVE, 0, ref ssNow, 0) && ssNow))
                {
                    PowerEngine.SuppressWindowsScreenSaver(state);
                }

                // Layer 3: Zero-pixel mouse move ONLY when idle >= 20s to reset GetLastInputInfo()
                // Defeats stubborn third-party screensavers without confusing our own real-human idle clock
                if (NativeMethods.GetUserIdleMilliseconds() >= 20000)
                {
                    if (NativeMethods.SendZeroMoveKeepAlive())
                    {
                        uint synTick;
                        if (NativeMethods.TryGetLastInputTick(out synTick))
                        {
                            _lastSyntheticInputTick = synTick;
                            _lastObservedInputTick = synTick;
                            _hasSyntheticTick = true;
                        }
                    }
                }

                // Layer 4: Ultra-low-power pseudo-blackout (0% WMI backlight without turning off VIDEOIDLE pipeline)
                if (!state.LowPowerAutoDim || humanActiveNow)
                {
                    if (_isAutoDimmed) RestoreAutoDimBrightness(state);
                }
                else if (!_isAutoDimmed && (DateTime.UtcNow - _lastRealHumanInputUtc).TotalSeconds >= AutoDimIdleSeconds)
                {
                    int curBri = BrightnessHelper.GetBrightness();
                    if (curBri > 5)
                    {
                        _preDimBrightness = curBri;
                        if (BrightnessHelper.SetBrightness(0))
                        {
                            _isAutoDimmed = true;
                            state.SavedBrightness = curBri;
                            try { PowerEngine.SaveState(state); } catch { }
                            _wakeWatchTimer.Start();
                        }
                    }
                }
            }
            else
            {
                if (_isAutoDimmed)
                {
                    RestoreAutoDimBrightness(state);
                }
                if (_displayWakeLockHeld)
                {
                    NativeMethods.SetThreadExecutionState(NativeMethods.ES_CONTINUOUS);
                    _displayWakeLockHeld = false;
                }
                if (state != null && state.ScreenSaverSuppressed)
                {
                    PowerEngine.RestoreWindowsScreenSaver(state);
                }
            }
        }

        private void RefreshState()
        {
            if (_exiting) return;
            try
            {
                var state = PowerEngine.LoadState();
                var active = PowerEngine.GetActiveScheme(state);
                bool isAi = PowerEngine.IsAiSchemeActive(active, state);
                _currentIsAi = isAi;

                var ps = SystemInformation.PowerStatus;
                bool onAc = ps.PowerLineStatus == PowerLineStatus.Online;
                int pct = (int)Math.Round(ps.BatteryLifePercent * 100);
                if (pct < 0 || pct > 100) pct = 100;

                string powerTag = onAc ? ("已插电 " + pct + "%") : ("电池 " + pct + "%");
                string remoteTag = _remoteServer.IsRunning ? " · 远程开" : "";
                string activeName = active != null ? active.Name : "未知";

                // Hold display wake lock + disable screensaver + manage low-power auto-dim whenever AI mode is active
                ApplyDisplayWakeAndScreenSaverGuard(isAi, state);

                if (isAi)
                {
                    _trayIcon.Icon = _iconAiAc;
                    _headerItem.Text = "● AI 远程常驻（已开启 · " + powerTag + remoteTag + "）";
                    string tip = "AI 远程常驻：低功耗运行中（" + powerTag + remoteTag + "）";
                    _trayIcon.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
                }
                else
                {
                    _trayIcon.Icon = _iconDaily;
                    _headerItem.Text = "○ 日常模式（" + activeName + " · " + powerTag + remoteTag + "）";
                    string tip = "电源：日常模式（" + activeName + remoteTag + "）";
                    _trayIcon.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
                }

                _enableItem.Checked = isAi;
                _restoreItem.Checked = !isAi;
                _autoDimItem.Checked = state.LowPowerAutoDim;
                _remoteItem.Checked = _remoteServer.IsRunning;
                _tailscaleOnlyItem.Checked = state.RemoteTailscaleOnly;
                if (!string.IsNullOrEmpty(state.PreviousSchemeName))
                {
                    _restoreItem.Text = "恢复日常电源模式（" + state.PreviousSchemeName + "）";
                }
                else
                {
                    _restoreItem.Text = "恢复日常电源模式";
                }

                _startupItem.Checked = StartupHelper.IsEnabled();
                _lastBgError = null;
            }
            catch (Exception ex)
            {
                _lastBgError = "状态刷新异常: " + ex.Message;
            }
        }

        private void OnEnableClicked()
        {
            try
            {
                PowerEngine.EnableAiMode();
                RefreshState();
                _trayIcon.ShowBalloonTip(
                    2500,
                    "AI 远程常驻已开启",
                    "插电与电池下均保持不睡眠/不息屏/合盖不休眠/Wi-Fi 最高性能。",
                    ToolTipIcon.Info);
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "开启失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            TrimMemory();
        }

        private void OnRestoreClicked()
        {
            try
            {
                RestoreAutoDimBrightness(PowerEngine.LoadState());
                var restored = PowerEngine.RestoreDailyMode();
                RefreshState();
                string name = restored != null ? restored.Name : "日常方案";
                _trayIcon.ShowBalloonTip(
                    2500,
                    "已恢复日常电源模式",
                    "当前已切回：" + name,
                    ToolTipIcon.Info);
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "恢复失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            TrimMemory();
        }

        private void OnToggleAutoDim()
        {
            var state = PowerEngine.LoadState();
            state.LowPowerAutoDim = !state.LowPowerAutoDim;
            PowerEngine.SaveState(state);
            _lastRealHumanInputUtc = DateTime.UtcNow;
            if (!state.LowPowerAutoDim && _isAutoDimmed)
            {
                RestoreAutoDimBrightness(state);
            }
            RefreshState();
            if (_statusDialog != null && !_statusDialog.IsDisposed) _statusDialog.RefreshReport();
            _trayIcon.ShowBalloonTip(
                2200,
                "极致低功耗自动极暗",
                state.LowPowerAutoDim
                    ? "已开启：常驻模式下闲置 1 分钟自动将背光降至 0%（不触发 S0 冻结，动鼠或按键即刻恢复原亮度）。"
                    : "已关闭：常驻模式下保持当前屏幕亮度不变。",
                ToolTipIcon.Info);
        }

        private void OnToggleRemote()
        {
            var state = PowerEngine.LoadState();
            if (_remoteServer.IsRunning)
            {
                _remoteServer.Stop();
                state.RemoteEnabled = false;
                PowerEngine.SaveState(state);
                RefreshState();
                _trayIcon.ShowBalloonTip(2000, "手机远程控制已停止", "本机不再监听远程接口。", ToolTipIcon.Info);
            }
            else
            {
                if (string.IsNullOrEmpty(state.RemoteToken))
                {
                    state.RemoteToken = NetworkHelper.GenerateSecureToken();
                }
                int port = state.RemotePort > 0 ? state.RemotePort : 18765;
                if (!_remoteServer.Start(port, state.RemoteToken, state.RemoteTailscaleOnly))
                {
                    MessageBox.Show("启动远程接口失败（端口 " + port + "）：" + _remoteServer.LastError,
                        "启动失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }
                state.RemoteEnabled = true;
                state.RemotePort = port;
                PowerEngine.SaveState(state);
                RefreshState();
                _trayIcon.ShowBalloonTip(
                    2500,
                    "手机远程控制已开启",
                    "正在监听端口 " + port + "，点击「手机配对信息」可复制配对码。",
                    ToolTipIcon.Info);
            }
            TrimMemory();
        }

        private void OnToggleTailscaleOnly()
        {
            var state = PowerEngine.LoadState();
            state.RemoteTailscaleOnly = !state.RemoteTailscaleOnly;
            PowerEngine.SaveState(state);
            _remoteServer.UpdateTailscaleOnly(state.RemoteTailscaleOnly);
            RefreshState();
            if (_pairingDialog != null && !_pairingDialog.IsDisposed) _pairingDialog.RefreshInfo();
            _trayIcon.ShowBalloonTip(
                2200,
                "远程访问范围已更新",
                state.RemoteTailscaleOnly
                    ? "已切换为仅允许 Tailscale (100.64.0.0/10) 与本机访问。"
                    : "已允许 Tailscale、同 Wi-Fi 局域网与本机访问。",
                ToolTipIcon.Info);
        }

        private void OnRegenerateToken()
        {
            var state = PowerEngine.LoadState();
            state.RemoteToken = NetworkHelper.GenerateSecureToken();
            PowerEngine.SaveState(state);
            _remoteServer.UpdateToken(state.RemoteToken);
        }

        private void OnToggleStartup()
        {
            try
            {
                bool target = !StartupHelper.IsEnabled();
                StartupHelper.SetEnabled(target);
                RefreshState();
                _trayIcon.ShowBalloonTip(
                    2000,
                    "开机自启已更新",
                    target ? "已开启：开机后自动在右下角显示托盘图标。" : "已关闭开机自启（不影响已激活的电源方案）。",
                    ToolTipIcon.Info);
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "设置自启失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void ShowStatusDialog()
        {
            if (_statusDialog != null && !_statusDialog.IsDisposed)
            {
                _statusDialog.RefreshReport();
                _statusDialog.Activate();
                return;
            }

            _statusDialog = new StatusDialog(
                delegate
                {
                    if (_currentIsAi) OnRestoreClicked();
                    else OnEnableClicked();
                },
                delegate { return _currentIsAi; },
                delegate { return _lastBgError; });
            _statusDialog.Icon = _currentIsAi ? _iconAiAc : _iconDaily;
            _statusDialog.FormClosed += delegate
            {
                _statusDialog = null;
                TrimMemory();
            };
            _statusDialog.Show();
            _statusDialog.Activate();
        }

        private void ShowPairingDialog()
        {
            if (_pairingDialog != null && !_pairingDialog.IsDisposed)
            {
                _pairingDialog.RefreshInfo();
                _pairingDialog.Activate();
                return;
            }

            _pairingDialog = new PairingDialog(
                delegate { OnToggleRemote(); },
                delegate { OnRegenerateToken(); },
                delegate { return _remoteServer.IsRunning; });
            _pairingDialog.Icon = _iconAiAc;
            _pairingDialog.FormClosed += delegate
            {
                _pairingDialog = null;
                TrimMemory();
            };
            _pairingDialog.Show();
            _pairingDialog.Activate();
        }

        private void OpenAppDirectory()
        {
            try
            {
                string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                Process.Start(explorer, AppDomain.CurrentDomain.BaseDirectory);
            }
            catch
            {
            }
        }

        private void TrimMemory()
        {
            try
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                using (var p = Process.GetCurrentProcess())
                {
                    NativeMethods.EmptyWorkingSet(p.Handle);
                }
            }
            catch
            {
            }
        }

        private void ExitApp()
        {
            _exiting = true;
            try
            {
                if (_isAutoDimmed)
                {
                    RestoreAutoDimBrightness(PowerEngine.LoadState());
                }
            }
            catch { }
            if (_displayWakeLockHeld)
            {
                NativeMethods.SetThreadExecutionState(NativeMethods.ES_CONTINUOUS);
                _displayWakeLockHeld = false;
            }
            _wakeWatchTimer.Stop();
            _wakeWatchTimer.Dispose();
            _syncTimer.Stop();
            _syncTimer.Dispose();
            SystemEvents.PowerModeChanged -= OnSystemPowerModeChanged;
            _remoteServer.Dispose();

            if (_statusDialog != null && !_statusDialog.IsDisposed) _statusDialog.Close();
            if (_pairingDialog != null && !_pairingDialog.IsDisposed) _pairingDialog.Close();

            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _menu.Dispose();
            _iconAiAc.Dispose();
            _iconAiDc.Dispose();
            _iconDaily.Dispose();
            _uiMarshal.Dispose();
            ExitThread();
        }
    }

    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            bool createdNew;
            using (var mutex = new Mutex(true, "Local\\AIKeepAlivePowerTray_SingleInstance_v1", out createdNew))
            {
                if (!createdNew)
                {
                    MessageBox.Show(
                        "「AI 远程常驻托盘」已在右下角系统托盘运行中（若未看到，请点击任务栏右侧向上箭头 ^ 查看）。",
                        "AI 远程常驻托盘",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Information);
                    return;
                }

                try { NativeMethods.SetProcessDPIAware(); } catch { }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new TrayAppContext());
            }
        }
    }
}

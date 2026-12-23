using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace AIKeepAlivePower
{
    internal static class NativeMethods
    {
        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool DestroyIcon(IntPtr hIcon);

        [DllImport("user32.dll")]
        public static extern bool SetProcessDPIAware();

        [DllImport("psapi.dll")]
        public static extern bool EmptyWorkingSet(IntPtr hProcess);
    }

    internal sealed class AppState
    {
        public string AiSchemeGuid { get; set; }
        public string PreviousSchemeGuid { get; set; }
        public string PreviousSchemeName { get; set; }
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

    internal static class PowerEngine
    {
        public const string AiSchemeName = "AI 远程常驻";
        public const string AiSchemeDesc = "专为 AI 远程连接优化：插电永不睡眠/不息屏/合盖不休眠/Wi-Fi最高性能/空闲CPU低频降热；拔电自动恢复睡眠保护";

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

        public static string StatePath
        {
            get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "state.json"); }
        }

        private static int RunPowerCfg(string args, out string output)
        {
            var psi = new ProcessStartInfo
            {
                FileName = "powercfg.exe",
                Arguments = args,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            using (var proc = Process.Start(psi))
            {
                string stdout = proc.StandardOutput.ReadToEnd();
                string stderr = proc.StandardError.ReadToEnd();
                proc.WaitForExit(10000);
                output = string.IsNullOrEmpty(stderr) ? stdout : (stdout + Environment.NewLine + stderr);
                return proc.ExitCode;
            }
        }

        public static AppState LoadState()
        {
            var state = new AppState();
            try
            {
                if (!File.Exists(StatePath)) return state;
                string raw = File.ReadAllText(StatePath, Encoding.UTF8);
                state.AiSchemeGuid = ExtractJsonString(raw, "aiSchemeGuid");
                state.PreviousSchemeGuid = ExtractJsonString(raw, "previousSchemeGuid");
                state.PreviousSchemeName = ExtractJsonString(raw, "previousSchemeName");
            }
            catch
            {
                // Ignore corrupt state file and regenerate cleanly on next enable.
            }
            return state;
        }

        public static void SaveState(AppState state)
        {
            var sb = new StringBuilder();
            sb.AppendLine("{");
            sb.AppendFormat("  \"aiSchemeGuid\": \"{0}\",{1}", EscapeJson(state.AiSchemeGuid ?? ""), Environment.NewLine);
            sb.AppendFormat("  \"previousSchemeGuid\": \"{0}\",{1}", EscapeJson(state.PreviousSchemeGuid ?? ""), Environment.NewLine);
            sb.AppendFormat("  \"previousSchemeName\": \"{0}\"{1}", EscapeJson(state.PreviousSchemeName ?? ""), Environment.NewLine);
            sb.AppendLine("}");
            File.WriteAllText(StatePath, sb.ToString(), new UTF8Encoding(false));
        }

        private static string ExtractJsonString(string json, string key)
        {
            var m = Regex.Match(json, "\"" + Regex.Escape(key) + "\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"");
            if (!m.Success) return null;
            return Regex.Unescape(m.Groups[1].Value);
        }

        private static string EscapeJson(string s)
        {
            return s.Replace("\\", "\\\\").Replace("\"", "\\\"");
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

        public static PowerSchemeInfo GetActiveScheme()
        {
            string output;
            if (RunPowerCfg("/getactivescheme", out output) == 0 && !string.IsNullOrEmpty(output))
            {
                var m = SchemeLineRegex.Match(output);
                if (m.Success)
                {
                    return new PowerSchemeInfo
                    {
                        Guid = m.Groups[1].Value.ToLowerInvariant(),
                        Name = m.Groups[2].Value.Trim(),
                        Active = true
                    };
                }
            }

            foreach (var s in GetPowerSchemes())
            {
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

        public static void EnableAiMode()
        {
            var state = LoadState();
            var schemes = GetPowerSchemes();
            var active = GetActiveScheme();

            string aiGuid = null;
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
            }

            string renameOut;
            if (RunPowerCfg(string.Format("/changename {0} \"{1}\" \"{2}\"", aiGuid, AiSchemeName, AiSchemeDesc), out renameOut) != 0)
            {
                throw new InvalidOperationException("重命名电源方案失败: " + renameOut.Trim());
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

            SaveState(new AppState
            {
                AiSchemeGuid = aiGuid,
                PreviousSchemeGuid = prevGuid,
                PreviousSchemeName = prevName
            });

            SetPowerValue(aiGuid, GuidSubSleep,     GuidStandbyIdle,   0,   300);
            SetPowerValue(aiGuid, GuidSubSleep,     GuidHibernateIdle, 0,   0);
            SetPowerValue(aiGuid, GuidSubSleep,     GuidUnattendSleep, 0,   120);
            SetPowerValue(aiGuid, GuidSubVideo,     GuidVideoIdle,     0,   240);
            SetPowerValue(aiGuid, GuidSubVideo,     GuidVideoConLock,  0,   30);
            SetPowerValue(aiGuid, GuidSubButtons,   GuidLidAction,     0,   1);
            SetPowerValue(aiGuid, GuidSubWlan,      GuidWlanSaving,    0,   2);
            SetPowerValue(aiGuid, GuidSubDisk,      GuidDiskIdle,      0,   60);
            SetPowerValue(aiGuid, GuidSubUsb,       GuidUsbSuspend,    0,   1);
            SetPowerValue(aiGuid, GuidSubProcessor, GuidProcMin,       5,   5);
            SetPowerValue(aiGuid, GuidSubProcessor, GuidProcMax,       100, 100);

            string actOut;
            if (RunPowerCfg("/setactive " + aiGuid, out actOut) != 0)
            {
                throw new InvalidOperationException("激活「AI 远程常驻」失败: " + actOut.Trim());
            }
        }

        public static PowerSchemeInfo RestoreDailyMode()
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

            return GetActiveScheme();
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

        public static string BuildStatusReport()
        {
            var active = GetActiveScheme();
            var state = LoadState();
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
                onAc ? "已插电 (AC)" : "使用电池 (DC) — 提示：挂机请插电源",
                pct,
                Environment.NewLine);
            sb.AppendLine();

            string g = active.Guid;
            AppendSettingRow(sb, "空闲自动睡眠",       QuerySettingPair(g, GuidSubSleep, GuidStandbyIdle),   FormatSeconds);
            AppendSettingRow(sb, "空闲关闭屏幕",       QuerySettingPair(g, GuidSubVideo, GuidVideoIdle),     FormatSeconds);
            AppendSettingRow(sb, "锁屏后关闭屏幕",     QuerySettingPair(g, GuidSubVideo, GuidVideoConLock),  FormatSeconds);
            AppendSettingRow(sb, "无人参与睡眠超时",   QuerySettingPair(g, GuidSubSleep, GuidUnattendSleep), FormatSeconds);
            AppendSettingRow(sb, "合上笔记本盖子",     QuerySettingPair(g, GuidSubButtons, GuidLidAction),   FormatLid);
            AppendSettingRow(sb, "Wi-Fi 无线网卡节能", QuerySettingPair(g, GuidSubWlan, GuidWlanSaving),     FormatWlan);
            AppendSettingRow(sb, "空闲关闭硬盘",       QuerySettingPair(g, GuidSubDisk, GuidDiskIdle),       FormatSeconds);
            AppendSettingRow(sb, "USB 选择性暂停",     QuerySettingPair(g, GuidSubUsb, GuidUsbSuspend),      FormatOnOff);

            var pMin = QuerySettingPair(g, GuidSubProcessor, GuidProcMin);
            var pMax = QuerySettingPair(g, GuidSubProcessor, GuidProcMax);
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

                // Dark rounded background plate for crisp visibility on both light & dark taskbars
                using (var bgBrush = new SolidBrush(Color.FromArgb(245, 22, 27, 34)))
                using (var ringPen = new Pen(badgeColor, 3.0f))
                {
                    g.FillEllipse(bgBrush, 2, 2, 28, 28);
                    g.DrawEllipse(ringPen, 3.5f, 3.5f, 25f, 25f);
                }

                if (activeBolt)
                {
                    // Crisp lightning bolt in badgeColor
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
                    // Subtle moon / pause dot for daily mode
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

        public StatusDialog(Action onToggle, Func<bool> isAiActive)
        {
            _onToggle = onToggle;
            _isAiActive = isAiActive;

            Text = "AI 远程常驻 · 电源与合盖状态";
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ClientSize = new Size(640, 420);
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
                Size = new Size(608, 344)
            };

            _toggleBtn = new Button
            {
                Location = new Point(16, 372),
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
                Location = new Point(428, 372),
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
                Location = new Point(532, 372),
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
            _reportBox.Text = PowerEngine.BuildStatusReport();
            _reportBox.SelectionStart = 0;
            _reportBox.SelectionLength = 0;

            bool aiOn = _isAiActive();
            _toggleBtn.Text = aiOn ? "切回日常电源模式" : "开启 AI 远程常驻";
            _toggleBtn.BackColor = aiOn
                ? Color.FromArgb(71, 85, 105)
                : Color.FromArgb(16, 185, 129);
        }
    }

    internal sealed class TrayAppContext : ApplicationContext
    {
        private readonly NotifyIcon _trayIcon;
        private readonly ContextMenuStrip _menu;
        private readonly ToolStripMenuItem _headerItem;
        private readonly ToolStripMenuItem _enableItem;
        private readonly ToolStripMenuItem _restoreItem;
        private readonly ToolStripMenuItem _startupItem;
        private readonly System.Windows.Forms.Timer _syncTimer;

        private readonly Icon _iconAiAc;
        private readonly Icon _iconAiDc;
        private readonly Icon _iconDaily;

        private StatusDialog _statusDialog;
        private bool _currentIsAi;

        public TrayAppContext()
        {
            _iconAiAc  = TrayIconFactory.CreateStatusIcon(Color.FromArgb(16, 185, 129), true);
            _iconAiDc  = TrayIconFactory.CreateStatusIcon(Color.FromArgb(245, 158, 11), true);
            _iconDaily = TrayIconFactory.CreateStatusIcon(Color.FromArgb(148, 163, 184), false);

            _menu = new ContextMenuStrip();
            _menu.Opening += delegate { RefreshState(); };

            _headerItem = new ToolStripMenuItem("正在检测电源状态...")
            {
                Enabled = false,
                Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold)
            };

            _enableItem = new ToolStripMenuItem("开启 AI 远程常驻（插电合盖不休眠）", null, delegate { OnEnableClicked(); });
            _restoreItem = new ToolStripMenuItem("恢复日常电源模式", null, delegate { OnRestoreClicked(); });
            var statusItem = new ToolStripMenuItem("查看电源参数与合盖日志...", null, delegate { ShowStatusDialog(); });
            _startupItem = new ToolStripMenuItem("开机自动启动托盘", null, delegate { OnToggleStartup(); });
            var openDirItem = new ToolStripMenuItem("打开工具目录", null, delegate { OpenAppDirectory(); });
            var exitItem = new ToolStripMenuItem("退出托盘（不影响当前电源方案）", null, delegate { ExitApp(); });

            _menu.Items.Add(_headerItem);
            _menu.Items.Add(new ToolStripSeparator());
            _menu.Items.Add(_enableItem);
            _menu.Items.Add(_restoreItem);
            _menu.Items.Add(new ToolStripSeparator());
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

            // Low-overhead 30s check in case OEM hotkey (e.g. Fn+Q) or CLI changes power scheme
            _syncTimer = new System.Windows.Forms.Timer { Interval = 30000 };
            _syncTimer.Tick += delegate { RefreshState(); };
            _syncTimer.Start();

            RefreshState();
            TrimMemory();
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
            RefreshState();
        }

        private void RefreshState()
        {
            try
            {
                var active = PowerEngine.GetActiveScheme();
                var state = PowerEngine.LoadState();
                bool isAi = PowerEngine.IsAiSchemeActive(active, state);
                _currentIsAi = isAi;

                var ps = SystemInformation.PowerStatus;
                bool onAc = ps.PowerLineStatus == PowerLineStatus.Online;
                int pct = (int)Math.Round(ps.BatteryLifePercent * 100);
                if (pct < 0 || pct > 100) pct = 100;

                string powerTag = onAc ? ("已插电 " + pct + "%") : ("电池 " + pct + "%");
                string activeName = active != null ? active.Name : "未知";

                if (isAi)
                {
                    _trayIcon.Icon = onAc ? _iconAiAc : _iconAiDc;
                    _headerItem.Text = onAc
                        ? ("● AI 远程常驻（已开启 · " + powerTag + "）")
                        : ("▲ AI 远程常驻（未插电警告 · " + powerTag + "）");
                    string tip = onAc
                        ? ("AI 远程常驻：运行中（" + powerTag + "）")
                        : ("AI 远程常驻：未插电，电池下会自动睡眠");
                    _trayIcon.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
                }
                else
                {
                    _trayIcon.Icon = _iconDaily;
                    _headerItem.Text = "○ 日常模式（" + activeName + " · " + powerTag + "）";
                    string tip = "电源：日常模式（" + activeName + "）";
                    _trayIcon.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
                }

                _enableItem.Checked = isAi;
                _restoreItem.Checked = !isAi;
                if (!string.IsNullOrEmpty(state.PreviousSchemeName))
                {
                    _restoreItem.Text = "恢复日常电源模式（" + state.PreviousSchemeName + "）";
                }
                else
                {
                    _restoreItem.Text = "恢复日常电源模式";
                }

                _startupItem.Checked = StartupHelper.IsEnabled();
            }
            catch
            {
                // Keep tray alive even if a transient WMI/powercfg query fails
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
                    "插电下永不睡眠/不息屏/合盖不休眠/Wi-Fi 最高性能（底层方案 0 占用）。",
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
                delegate { return _currentIsAi; });
            _statusDialog.Icon = _currentIsAi ? _iconAiAc : _iconDaily;
            _statusDialog.FormClosed += delegate
            {
                _statusDialog = null;
                TrimMemory();
            };
            _statusDialog.Show();
            _statusDialog.Activate();
        }

        private void OpenAppDirectory()
        {
            try
            {
                Process.Start("explorer.exe", AppDomain.CurrentDomain.BaseDirectory);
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
            _syncTimer.Stop();
            _syncTimer.Dispose();
            SystemEvents.PowerModeChanged -= OnSystemPowerModeChanged;

            if (_statusDialog != null && !_statusDialog.IsDisposed)
            {
                _statusDialog.Close();
            }

            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _menu.Dispose();
            _iconAiAc.Dispose();
            _iconAiDc.Dispose();
            _iconDaily.Dispose();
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

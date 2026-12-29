# AI KeepAlive Power · AI 远程常驻多端套件（Windows + Android）

![AI 远程常驻多端套件封面](docs/cover.png)

> 专为远程 AI / Agent 长期运行设计的 **Windows + Android 双端原生工具（v2.4.0 极致低功耗保活版）**：`powrprof.dll` 原生 0 子进程轮询、闲置 1 分钟自动 0% 极暗背光省电（不触发 S0 现代待机冻结，动鼠/按键即亮）、防屏保触发与合盖不休眠、安卓端二合一（本机低功耗防休眠 + 经 **Tailscale / 局域网** 远程控制 Windows 电脑），**插电或电池下均可随时激活，无需自购服务器**。

---

## 核心特性

### 1. Windows 端（C# + PowerShell + Batchfile）
- **底层真正 0 占用 + 零子进程轮询（v2.4.0）**：基于 Windows 原生 `powercfg` 创建独立「AI 远程常驻」电源方案，不改动原有「平衡 / 高性能」方案；托盘后台通过 Win32 `powrprof.dll`（`PowerGetActiveScheme`）进程内直读当前方案，**0 次 `powercfg.exe` 子进程派生**，常驻工作集仅数 MB、~0% CPU。
- **闲置自动 0% 极暗背光省电 & 电池外设分级（防 S0 息屏冻结）**：常驻模式下若真实键鼠闲置满 1 分钟（托盘右键可随时开关，带崩溃恢复保护），通过 WMI 将笔记本屏幕物理背光自动降至 `0%`，同时保持显示管线不断电（`VIDEOIDLE=0`），**既省去屏幕背光耗电又绝不触发 S0 现代待机后台冻结，也不影响远程桌面画面**，真实移动鼠标或按键 0.4 秒内即刻恢复原亮度；电池（DC）模式下自动启用无线网卡低节能、USB 选择性暂停与空闲硬盘停转，CPU 最小状态降至 `5%` 降温降噪。
- **专治 S0 现代待机与定时屏保坑**：无论插电（AC）或电池（DC）均可激活常驻——禁用空闲睡眠、空闲息屏、`Win+L` 锁屏灭屏、无人参与 2 分钟回睡，合盖不休眠；内置**三层防屏保触发引擎**（内核 `ES_DISPLAY_REQUIRED` + 同步写入系统与注册表关闭 `ScreenSaveActive` + 闲置每 25 秒零像素位移 `SendInput` 且不干扰真实人工闲置计时），切回日常模式自动还原原屏保设置。
- **轻量单文件托盘（免外部依赖）**：纯 C# WinForms 源码（`src/AIKeepAliveTray.cs`），调用 Windows 自带 `.NET Framework 4.x csc.exe` 一键编译成约 90 KB 可执行文件。
- **免管理员远程控制 API（默认关闭，按需开启）**：内置基于 `TcpListener` 的极简 HTTP 接口（默认端口 `18765`，无需管理员 `urlacl`），自动识别 Tailscale (`100.64.0.0/10`) 与真实物理局域网 IP（自动过滤 VMware/WSL/Hyper-V 虚拟网卡），32 位随机 Bearer Token 鉴权，**仅开放查状态 / 开启常驻 / 恢复日常 3 个白名单动作**，并附带浏览器兜底控制页（`GET /`）。

### 2. Android 端（原生 Kotlin · 二合一 App）
- **Tab 1 · 本机安卓极致低功耗保活（把手机/备用机当 24×7 AI 节点）**：
  - 前台常驻服务（符合 Android 14 `specialUse` 规范）默认采用 **`PARTIAL_WAKE_LOCK` + 省电 Wi-Fi 不断流锁（`WIFI_MODE_FULL_HIGH_PERF`，保留 DTIM 射频微休眠省电）**，并提供可选的「超低延迟无线模式」开关（默认关闭以省电）；
  - **零后台电量广播空转（v2.4.0）**：后台仅监听插拔电离散事件（`ACTION_POWER_CONNECTED/DISCONNECTED`），移除高频 `BATTERY_CHANGED` 唤醒；
  - **任何供电状态均可随时激活（充电或电池下均立即生效，不限充电）**；
  - 支持通知栏一键停止、系统下拉控制中心 **Quick Settings Tile 快捷磁贴**、电池优化白名单一键跳转自检。
- **Tab 2 · 远程 Windows 电脑控制台（支持管理多台电脑）**：
  - 支持「从剪贴板一键解析配对码」（粘贴电脑托盘复制的 `aikeepalive://pair?...` 一键绑定）；
  - 实时查看电脑在线延迟、电源方案、插电与电量、9 项核心电源参数及最近 5 条 S0 待机日志（`Kernel-Power Event 506/507`）；
  - 一键远程切换「开启 AI 远程常驻（合盖不休眠）」与「恢复日常电源模式」。

---

## 快速开始

### 一、Windows 端编译与启动

1. 双击根目录 `build.bat`（直接调用 Windows 内置 `csc.exe`，无需安装 Visual Studio 或 .NET SDK），生成 `AIKeepAliveTray.exe`。
2. 双击运行 `AIKeepAliveTray.exe`（可发送快捷方式到桌面方便启动）：
   - **绿灯闪电**：AI 远程常驻已开启（插电与电池均可随时激活）
   - **灰灯圆点**：日常电源模式
3. 如需纯零占用命令行切换（不跑托盘进程），直接双击 `1-开启AI远程常驻.bat`、`2-恢复日常电源模式.bat`、`3-查看当前电源与合盖检测.bat`。

### 二、Android 端获取 APK 与配对（Tailscale / 局域网）

1. **获取 APK（无需在本地装 Android SDK）**：
   - **推荐（手机直接点开下载安装）**：前往本仓库 [Releases](https://github.com/FuzzyLogic112/ai-keepalive-power/releases/latest) 直接下载最新版 APK 与 Windows EXE；
   - 也可在 **Actions → Build Android APK & Windows Tray** 下载最新一次自动构建产出物，或在已安装 Android SDK 的环境下进入 `android/` 运行 `gradle assembleDebug`。
2. **手机配对 Windows 电脑**：
   - 在 Windows 右下角托盘右键勾选 **「开启手机远程控制（Tailscale / 局域网）」**；
   - 点击 **「手机配对信息与远程地址...」** → 点击 **「复制安卓配对码」** 发送到手机；
   - 打开安卓端 **「远程电脑」** Tab → 点 **「+ 配对 / 添加电脑」** → **「从剪贴板一键解析电脑配对码」** → 保存连接。
3. **同 Wi-Fi vs 外网跨网（Tailscale）**：
   - **同一 Wi-Fi 下**：直接用电脑局域网地址（`http://192.168.x.x:18765`），无需任何额外软件；
   - **出门在外（4G/5G 跨网）**：在 Windows 电脑与安卓手机上各自安装免费的 [Tailscale](https://tailscale.com) 并登录同一账号，在电脑配对窗口点 **「刷新网卡」** 即可自动识别 `http://100.x.y.z:18765`，手机重新配对或修改地址即可全程加密直连。

---

## 目录结构

```text
ai-keepalive-power/
├── src/
│   └── AIKeepAliveTray.cs                # Windows 原生 C# 轻量托盘 + 免管理员远程 API
├── android/                              # Android 原生 Kotlin 二合一应用（本机保活 + 远程控电脑）
│   ├── app/src/main/java/.../
│   │   ├── data/PrefsStore.kt            # 本地策略与多节点配置 + 配对码解析
│   │   ├── net/PcApiClient.kt            # 轻量 HTTP + Bearer Token 远程控制客户端
│   │   ├── service/KeepAliveService.kt   # Android 14 前台服务（CPU/Wi-Fi 锁 + 拔电保护）
│   │   ├── service/KeepAliveTileService.kt # 系统下拉快捷开关磁贴
│   │   ├── service/BootReceiver.kt       # 可选重启恢复
│   │   └── ui/MainActivity.kt            # 双 Tab 暗色主界面
│   └── ...
├── .github/workflows/android-apk.yml     # GitHub Actions 云端自动构建 APK
├── assets/app.ico                        # 多分辨率应用图标
├── docs/cover.png                        # README 封面图
├── build.bat                             # 调用 Windows 内置 csc.exe 一键编译 EXE
├── power-manager.ps1                     # PowerShell 核心电源方案引擎
├── 1-开启AI远程常驻.bat                   # CLI 一键开启
├── 2-恢复日常电源模式.bat                 # CLI 一键恢复日常方案
├── 3-查看当前电源与合盖检测.bat           # CLI 状态与 Event 506 检测
├── .gitattributes                        # 规范 GitHub Linguist 主力语言统计
├── .gitignore                            # 忽略本地 state.json 与编译产物
└── LICENSE                               # MIT License
```

---

## 安全与使用提醒

- **鉴权与纵深防御**：远程接口默认关闭，开启后仅接受 32 位随机 Token（恒定时间比对），强制校验来源 IP（仅允许 Tailscale `100.64.0.0/10` / 局域网 / 本机，并支持右键一键切为「仅允许 Tailscale」）、`Host` 头防 DNS 重绑定、同源限制（无通配 CORS）及并发/频率限流；Android 端默认关闭 `allowBackup`、使用 `AndroidKeyStore` AES-256-GCM 硬件加密存储 Token，并拦截对公网地址的明文 HTTP 发送。
- **一致签名提示**：CI 在配置仓库签名 Secrets（`ANDROID_KEYSTORE_BASE64` / `ANDROID_KEYSTORE_PASSWORD` / `ANDROID_KEY_ALIAS` / `ANDROID_KEY_PASSWORD`）时自动产出正式签名 Release APK（支持覆盖升级），未配置时自动产出 Debug APK，并附带 Windows EXE 与 `SHA256SUMS` 校验和。
- **国产安卓防杀后台**：首次使用本机保活功能时，请在 App 首页点击「加入电池白名单」，并按手机厂商习惯允许后台无限制运行。
- **合盖散热与 OEM 快捷键**：插电合盖跑高负载 AI 时请放于硬质桌面保持通风；部分笔记本按 `Fn+Q` 切换性能模式后可能重置系统电源方案，点击托盘或手机端重新开启即可。

## License

[MIT License](LICENSE)

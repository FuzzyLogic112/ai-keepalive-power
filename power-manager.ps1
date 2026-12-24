param(
    [ValidateSet('enable', 'restore', 'status', 'remove')]
    [string]$Action = 'status'
)

$ErrorActionPreference = 'Stop'

$PowerCfgExe = Join-Path $env:SystemRoot 'System32\powercfg.exe'
$StatePath = Join-Path $PSScriptRoot 'state.json'
$StateBackupPath = Join-Path $PSScriptRoot 'state.json.bak'
$StateMutexName = 'Local\AIKeepAlivePower_StateLock_v1'
$AiSchemeName = 'AI 远程常驻'
$AiSchemeDesc = '专为 AI 远程连接优化：无论插电或电池均保持不睡眠/不息屏/合盖不休眠/Wi-Fi最高性能/空闲CPU低频降热'

$GUID_SCHEME_BALANCED = '381b4222-f694-41f0-9685-ff5bb260df2e'
$GUID_SUB_SLEEP       = '238c9fa8-0aad-41ed-83f4-97be242c8f20'
$GUID_STANDBYIDLE     = '29f6c1db-86da-48c5-9fdb-f2b67b1f44da'
$GUID_HIBERNATEIDLE   = '9d7815a6-7ee4-497e-8888-515a05f02364'
$GUID_UNATTENDSLEEP   = '7bc4a2f9-d8fc-4469-b07b-33eb785aaca0'

$GUID_SUB_VIDEO       = '7516b95f-f776-4464-8c53-06167f40cc99'
$GUID_VIDEOIDLE       = '3c0bc021-c8a8-4e07-a973-6b14cbcb2b7e'
$GUID_VIDEOCONLOCK    = '8ec4b3a5-6868-48c2-be75-4f3044be88a7'

$GUID_SUB_BUTTONS     = '4f971e89-eebd-4455-a8de-9e59040e7347'
$GUID_LIDACTION       = '5ca83367-6e45-459f-a27b-476b1d01c936'

$GUID_SUB_WLAN        = '19cbb8fa-5279-450e-9fac-8a3d5fedd0c1'
$GUID_WLAN_SAVING     = '12bbebe6-58d6-4636-95bb-3217ef867c1a'

$GUID_SUB_DISK        = '0012ee47-9041-4b5d-9b77-535fba8b1442'
$GUID_DISKIDLE        = '6738e2c4-e8a5-4a42-b16a-e040e769756e'

$GUID_SUB_USB         = '2a737441-1930-4402-8d77-b2bebba308a3'
$GUID_USB_SUSPEND     = '48e6b7a6-50f5-4782-a5d4-53bb8f07e226'

$GUID_SUB_PROCESSOR   = '54533251-82be-4824-96c1-47b60b740d00'
$GUID_PROCTHROTTLEMIN = '893dee8e-2bef-41e0-89c6-b55d0929964c'
$GUID_PROCTHROTTLEMAX = 'bc5038f7-23e0-4960-96da-33abaf5935ec'

# Accurate Win32 GetSystemPowerStatus (avoids Win32_Battery.BatteryStatus 3/11 ambiguity)
if (-not ('AIKeepAlive.PowerApi' -as [type])) {
    Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
namespace AIKeepAlive {
    [StructLayout(LayoutKind.Sequential)]
    public struct SYSTEM_POWER_STATUS {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }
    public static class PowerApi {
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS lpSystemPowerStatus);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool SystemParametersInfo(uint uiAction, uint uiParam, IntPtr pvParam, uint fWinIni);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool SystemParametersInfo(uint uiAction, uint uiParam, ref bool pvParam, uint fWinIni);
    }
}
"@
}

function Invoke-WithStateLock([scriptblock]$ScriptBlock) {
    $mutex = New-Object System.Threading.Mutex($false, $StateMutexName)
    $acquired = $false
    try {
        try {
            $acquired = $mutex.WaitOne(5000)
        } catch [System.Threading.AbandonedMutexException] {
            $acquired = $true
        }
        if (-not $acquired) {
            throw '等待 state.json 跨进程锁超时。'
        }
        return (& $ScriptBlock)
    } finally {
        if ($acquired) {
            try { $mutex.ReleaseMutex() } catch {}
        }
        $mutex.Dispose()
    }
}

function Try-ParseStateFile([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path)) { return $null }
    try {
        $raw = [System.IO.File]::ReadAllText($Path, [System.Text.Encoding]::UTF8)
        if ([string]::IsNullOrWhiteSpace($raw)) { return $null }
        return ($raw | ConvertFrom-Json)
    } catch {
        return $null
    }
}

function Load-State {
    return (Invoke-WithStateLock {
        $primary = Try-ParseStateFile $StatePath
        if ($null -ne $primary) { return $primary }
        $backup = Try-ParseStateFile $StateBackupPath
        if ($null -ne $backup) { return $backup }
        return [PSCustomObject]@{}
    })
}

function Save-State($obj) {
    Invoke-WithStateLock {
        $json = $obj | ConvertTo-Json -Depth 4
        $tmpPath = "$StatePath.tmp.$PID"
        [System.IO.File]::WriteAllText($tmpPath, $json, (New-Object System.Text.UTF8Encoding($false)))
        if (Test-Path -LiteralPath $StatePath) {
            [System.IO.File]::Replace($tmpPath, $StatePath, $StateBackupPath, $true)
        } else {
            [System.IO.File]::Move($tmpPath, $StatePath)
        }
    } | Out-Null
}

function Get-PowerSchemes {
    $lines = & $PowerCfgExe /list 2>&1
    $schemes = @()
    foreach ($line in $lines) {
        $text = "$line"
        if ($text -match '([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})\s+\((.+?)\)(\s+\*)?') {
            $schemes += [PSCustomObject]@{
                Guid   = $Matches[1].ToLower()
                Name   = $Matches[2].Trim()
                Active = [bool]($Matches[3] -and $Matches[3].Contains('*'))
            }
        }
    }
    return $schemes
}

function Get-ActiveScheme {
    $line = (& $PowerCfgExe /getactivescheme 2>&1) -join ' '
    if ($LASTEXITCODE -eq 0 -and $line -match '([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})\s+\((.+?)\)') {
        return [PSCustomObject]@{
            Guid   = $Matches[1].ToLower()
            Name   = $Matches[2].Trim()
            Active = $true
        }
    }
    $schemes = Get-PowerSchemes
    return ($schemes | Where-Object { $_.Active } | Select-Object -First 1)
}

function Get-AllPowerSettings([string]$SchemeGuid) {
    $map = @{}
    $output = (& $PowerCfgExe /qh $SchemeGuid 2>&1) -join "`n"
    if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($output)) {
        return $map
    }
    $guidMatches = [regex]::Matches($output, '([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})')
    for ($i = 0; $i -lt $guidMatches.Count; $i++) {
        $gid = $guidMatches[$i].Groups[1].Value.ToLower()
        $start = $guidMatches[$i].Index + $guidMatches[$i].Length
        $end = if ($i + 1 -lt $guidMatches.Count) { $guidMatches[$i + 1].Index } else { $output.Length }
        if ($end -le $start) { continue }
        $slice = $output.Substring($start, $end - $start)
        $hexes = [regex]::Matches($slice, '0x([0-9a-fA-F]{8})')
        if ($hexes.Count -ge 2) {
            $acVal = [Convert]::ToInt32($hexes[$hexes.Count - 2].Groups[1].Value, 16)
            $dcVal = [Convert]::ToInt32($hexes[$hexes.Count - 1].Groups[1].Value, 16)
            $map[$gid] = [PSCustomObject]@{ AC = $acVal; DC = $dcVal }
        }
    }
    return $map
}

function Get-PowerSettingPair([string]$SchemeGuid, [string]$SubGroup, [string]$Setting) {
    $output = (& $PowerCfgExe /qh $SchemeGuid $SubGroup $Setting 2>&1) -join "`n"
    if ($LASTEXITCODE -ne 0) {
        return $null
    }
    $matches = [regex]::Matches($output, '0x([0-9a-fA-F]{8})')
    if ($matches.Count -lt 2) {
        return $null
    }
    $acVal = [Convert]::ToInt32($matches[$matches.Count - 2].Groups[1].Value, 16)
    $dcVal = [Convert]::ToInt32($matches[$matches.Count - 1].Groups[1].Value, 16)
    return [PSCustomObject]@{ AC = $acVal; DC = $dcVal }
}

function Set-PowerValue([string]$SchemeGuid, [string]$SubGroup, [string]$Setting, [Nullable[int]]$AcValue, [Nullable[int]]$DcValue) {
    if ($null -ne $AcValue) {
        & $PowerCfgExe /setacvalueindex $SchemeGuid $SubGroup $Setting $AcValue | Out-Null
        if ($LASTEXITCODE -ne 0) {
            throw "设置交流电源项失败: $SubGroup / $Setting = $AcValue"
        }
    }
    if ($null -ne $DcValue) {
        & $PowerCfgExe /setdcvalueindex $SchemeGuid $SubGroup $Setting $DcValue | Out-Null
        if ($LASTEXITCODE -ne 0) {
            throw "设置直流电源项失败: $SubGroup / $Setting = $DcValue"
        }
    }
}

function Format-Seconds([int]$sec) {
    if ($sec -eq 0) { return '从不' }
    if ($sec -ge 60 -and ($sec % 60 -eq 0)) { return "$([int]($sec / 60)) 分钟" }
    return "$sec 秒"
}

function Format-Lid([int]$val) {
    switch ($val) {
        0 { '不采取任何操作' }
        1 { '睡眠' }
        2 { '休眠' }
        3 { '关机' }
        default { "未知($val)" }
    }
}

function Format-Wlan([int]$val) {
    switch ($val) {
        0 { '最高性能（不节能）' }
        1 { '低节能' }
        2 { '中等节能' }
        3 { '最高节能' }
        default { "未知($val)" }
    }
}

function Format-OnOff([int]$val) {
    if ($val -eq 0) { return '已禁用' }
    return '已启用'
}

function Ensure-AiScheme {
    $state = Load-State
    $schemes = Get-PowerSchemes
    $active = Get-ActiveScheme

    $aiGuid = $null
    $createdNew = $false
    if ($state.aiSchemeGuid) {
        $found = $schemes | Where-Object { $_.Guid -eq $state.aiSchemeGuid.ToLower() } | Select-Object -First 1
        if ($found) { $aiGuid = $found.Guid }
    }
    if (-not $aiGuid) {
        $byName = $schemes | Where-Object { $_.Name -eq $AiSchemeName } | Select-Object -First 1
        if ($byName) { $aiGuid = $byName.Guid }
    }
    if (-not $aiGuid) {
        $dupOut = (& $PowerCfgExe /duplicatescheme $GUID_SCHEME_BALANCED 2>&1) -join "`n"
        if ($LASTEXITCODE -ne 0 -or $dupOut -notmatch '([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})') {
            throw "创建独立电源方案失败: $dupOut"
        }
        $aiGuid = $Matches[1].ToLower()
        $createdNew = $true
    }

    try {
        & $PowerCfgExe /changename $aiGuid $AiSchemeName $AiSchemeDesc | Out-Null
        if ($LASTEXITCODE -ne 0) {
            throw "重命名电源方案失败: $aiGuid"
        }

        # 插电（AC）与电池（DC）均保持常驻不休眠、防 S0 息屏冻结、合盖不休眠、不断网、空闲 CPU 降频控温
        Set-PowerValue $aiGuid $GUID_SUB_SLEEP     $GUID_STANDBYIDLE     0   0
        Set-PowerValue $aiGuid $GUID_SUB_SLEEP     $GUID_HIBERNATEIDLE   0   0
        Set-PowerValue $aiGuid $GUID_SUB_SLEEP     $GUID_UNATTENDSLEEP   0   0
        Set-PowerValue $aiGuid $GUID_SUB_VIDEO     $GUID_VIDEOIDLE       0   0
        Set-PowerValue $aiGuid $GUID_SUB_VIDEO     $GUID_VIDEOCONLOCK    0   0
        Set-PowerValue $aiGuid $GUID_SUB_BUTTONS   $GUID_LIDACTION       0   0
        Set-PowerValue $aiGuid $GUID_SUB_WLAN      $GUID_WLAN_SAVING     0   0
        Set-PowerValue $aiGuid $GUID_SUB_DISK      $GUID_DISKIDLE        0   0
        Set-PowerValue $aiGuid $GUID_SUB_USB       $GUID_USB_SUSPEND     0   0
        Set-PowerValue $aiGuid $GUID_SUB_PROCESSOR $GUID_PROCTHROTTLEMIN 5   5
        Set-PowerValue $aiGuid $GUID_SUB_PROCESSOR $GUID_PROCTHROTTLEMAX 100 100
    } catch {
        if ($createdNew -and $aiGuid) {
            try { & $PowerCfgExe /delete $aiGuid 2>$null | Out-Null } catch {}
        }
        throw
    }

    # 仅在当前激活方案不是 AI 远程常驻方案时，更新“恢复目标”
    $prevGuid = $state.previousSchemeGuid
    $prevName = $state.previousSchemeName
    if ($active -and ($active.Guid -ne $aiGuid)) {
        $prevGuid = $active.Guid
        $prevName = $active.Name
    } elseif (-not $prevGuid) {
        $prevGuid = $GUID_SCHEME_BALANCED
        $prevName = '平衡'
    }

    $prevSsActive = $false
    if ($null -ne $state.screenSaverSuppressed -and [bool]$state.screenSaverSuppressed) {
        $prevSsActive = [bool]$state.previousScreenSaveActive
    } else {
        $curSs = $false
        if ([AIKeepAlive.PowerApi]::SystemParametersInfo(0x0010, 0, [ref]$curSs, 0)) {
            $prevSsActive = $curSs
        }
    }
    [AIKeepAlive.PowerApi]::SystemParametersInfo(0x0011, 0, [IntPtr]::Zero, 0x0003) | Out-Null

    $newState = [ordered]@{
        aiSchemeGuid             = $aiGuid
        previousSchemeGuid       = $prevGuid
        previousSchemeName       = $prevName
        screenSaverSuppressed    = $true
        previousScreenSaveActive = $prevSsActive
    }
    if ($null -ne $state.remoteEnabled)       { $newState['remoteEnabled']       = [bool]$state.remoteEnabled }
    if ($null -ne $state.remotePort)          { $newState['remotePort']          = [int]$state.remotePort }
    if ($null -ne $state.remoteToken)         { $newState['remoteToken']         = [string]$state.remoteToken }
    if ($null -ne $state.remoteTailscaleOnly) { $newState['remoteTailscaleOnly'] = [bool]$state.remoteTailscaleOnly }
    Save-State ([PSCustomObject]$newState)

    return $aiGuid
}

function Pad-DisplayRight([string]$Text, [int]$Width) {
    $w = 0
    foreach ($ch in $Text.ToCharArray()) {
        if ([int]$ch -gt 127) { $w += 2 } else { $w += 1 }
    }
    $pad = $Width - $w
    if ($pad -gt 0) { return $Text + (' ' * $pad) }
    return $Text
}

function Get-AcPowerInfo {
    $sps = New-Object AIKeepAlive.SYSTEM_POWER_STATUS
    if ([AIKeepAlive.PowerApi]::GetSystemPowerStatus([ref]$sps)) {
        $hasBattery = ($sps.BatteryFlag -band 128) -eq 0
        $pct = if ($sps.BatteryLifePercent -le 100) { [int]$sps.BatteryLifePercent } else { 100 }
        return [PSCustomObject]@{
            HasBattery = $hasBattery
            OnAc       = ($sps.ACLineStatus -eq 1)
            Percent    = $pct
        }
    }
    $battery = Get-CimInstance Win32_Battery -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($battery) {
        $onAc = ($battery.BatteryStatus -in @(2, 3, 6, 7, 8, 9))
        return [PSCustomObject]@{
            HasBattery = $true
            OnAc       = $onAc
            Percent    = [int]$battery.EstimatedChargeRemaining
        }
    }
    return [PSCustomObject]@{ HasBattery = $false; OnAc = $true; Percent = 100 }
}

function Show-Status {
    $active = Get-ActiveScheme
    $state = Load-State
    $pwr = Get-AcPowerInfo

    Write-Host ''
    Write-Host '================ AI 远程常驻 · 电源状态 ================' -ForegroundColor Cyan
    if ($active) {
        $isAi = ($state.aiSchemeGuid -and $active.Guid -eq $state.aiSchemeGuid.ToLower()) -or ($active.Name -eq $AiSchemeName)
        $tag = if ($isAi) { '[已开启 AI 远程常驻]' } else { '[日常模式]' }
        $color = if ($isAi) { 'Green' } else { 'Yellow' }
        Write-Host ("当前电源方案 : {0} ({1}) {2}" -f $active.Name, $active.Guid, $tag) -ForegroundColor $color
    } else {
        Write-Host '当前电源方案 : 读取失败' -ForegroundColor Red
        return
    }

    if ($pwr.HasBattery) {
        if ($pwr.OnAc) {
            Write-Host ("当前供电状态 : 已插电 (AC) | 电量 {0}%" -f $pwr.Percent) -ForegroundColor Green
        } else {
            Write-Host ("当前供电状态 : 使用电池 (DC) | 电量 {0}%" -f $pwr.Percent) -ForegroundColor Yellow
        }
    } else {
        Write-Host '当前供电状态 : 台式机/交流供电 (AC)' -ForegroundColor Green
    }

    $g = $active.Guid
    $allMap = Get-AllPowerSettings $g
    $rows = @(
        @{ Label = '空闲自动睡眠';         Pair = $allMap[$GUID_STANDBYIDLE];   Fmt = { param($v) Format-Seconds $v } }
        @{ Label = '空闲关闭屏幕';         Pair = $allMap[$GUID_VIDEOIDLE];     Fmt = { param($v) Format-Seconds $v } }
        @{ Label = '锁屏后关闭屏幕';       Pair = $allMap[$GUID_VIDEOCONLOCK];  Fmt = { param($v) Format-Seconds $v } }
        @{ Label = '无人参与睡眠超时';     Pair = $allMap[$GUID_UNATTENDSLEEP]; Fmt = { param($v) Format-Seconds $v } }
        @{ Label = '合上笔记本盖子';       Pair = $allMap[$GUID_LIDACTION];     Fmt = { param($v) Format-Lid $v } }
        @{ Label = 'Wi-Fi 无线网卡节能';   Pair = $allMap[$GUID_WLAN_SAVING];   Fmt = { param($v) Format-Wlan $v } }
        @{ Label = '空闲关闭硬盘';         Pair = $allMap[$GUID_DISKIDLE];      Fmt = { param($v) Format-Seconds $v } }
        @{ Label = 'USB 选择性暂停';       Pair = $allMap[$GUID_USB_SUSPEND];   Fmt = { param($v) Format-OnOff $v } }
        @{ Label = 'CPU 最小/最大状态';    Pair = $null; Fmt = $null }
    )

    Write-Host ''
    Write-Host ("{0} | {1} | {2}" -f (Pad-DisplayRight '设置项' 20), (Pad-DisplayRight '插电 (AC)' 20), (Pad-DisplayRight '电池 (DC)' 14)) -ForegroundColor White
    Write-Host ('-' * 62)
    foreach ($r in $rows) {
        if ($r.Label -eq 'CPU 最小/最大状态') {
            $pMin = $allMap[$GUID_PROCTHROTTLEMIN]
            $pMax = $allMap[$GUID_PROCTHROTTLEMAX]
            if ($pMin -and $pMax) {
                $acStr = "$($pMin.AC)% ~ $($pMax.AC)%"
                $dcStr = "$($pMin.DC)% ~ $($pMax.DC)%"
                Write-Host ("{0} | {1} | {2}" -f (Pad-DisplayRight $r.Label 20), (Pad-DisplayRight $acStr 20), (Pad-DisplayRight $dcStr 14))
            }
            continue
        }
        if ($r.Pair) {
            $acStr = & $r.Fmt $r.Pair.AC
            $dcStr = & $r.Fmt $r.Pair.DC
            Write-Host ("{0} | {1} | {2}" -f (Pad-DisplayRight $r.Label 20), (Pad-DisplayRight $acStr 20), (Pad-DisplayRight $dcStr 14))
        }
    }

    Write-Host ''
    Write-Host '---- 最近 5 条系统睡眠/现代待机日志（用于实测合盖是否触发 S0 待机）----' -ForegroundColor Cyan
    $events = Get-WinEvent -FilterHashtable @{
        LogName      = 'System'
        ProviderName = 'Microsoft-Windows-Kernel-Power'
        Id           = 506, 507, 42, 107
    } -MaxEvents 5 -ErrorAction SilentlyContinue

    if ($events) {
        foreach ($ev in $events) {
            $firstLine = (($ev.Message -split "`r?`n") | Where-Object { $_.Trim() -ne '' }) -join ' | '
            Write-Host ("[{0}] Event {1}: {2}" -f $ev.TimeCreated.ToString('yyyy-MM-dd HH:mm:ss'), $ev.Id, $firstLine)
        }
    } else {
        Write-Host '未检测到近期睡眠/待机事件。'
    }
    Write-Host ''
}

try {
    switch ($Action) {
        'enable' {
            try { $Host.UI.RawUI.WindowTitle = '开启 AI 远程常驻电源模式' } catch {}
            $aiGuid = Ensure-AiScheme
            & $PowerCfgExe /setactive $aiGuid | Out-Null
            if ($LASTEXITCODE -ne 0) {
                throw "激活电源方案失败: $aiGuid"
            }
            Write-Host '[成功] 已切换到「AI 远程常驻」独立电源方案（0 后台常驻进程 / 0 资源占用）。' -ForegroundColor Green
            Show-Status
        }
        'restore' {
            try { $Host.UI.RawUI.WindowTitle = '恢复日常电源模式' } catch {}
            $state = Load-State
            $restored = $false
            if ($state.previousSchemeGuid) {
                & $PowerCfgExe /setactive $state.previousSchemeGuid 2>$null | Out-Null
                if ($LASTEXITCODE -eq 0) {
                    $restored = $true
                }
            }
            if (-not $restored) {
                & $PowerCfgExe /setactive $GUID_SCHEME_BALANCED | Out-Null
                if ($LASTEXITCODE -ne 0) {
                    throw '切回日常电源方案失败。'
                }
            }
            if ($null -ne $state.screenSaverSuppressed -and [bool]$state.screenSaverSuppressed) {
                $restoreVal = if ([bool]$state.previousScreenSaveActive) { 1 } else { 0 }
                [AIKeepAlive.PowerApi]::SystemParametersInfo(0x0011, [uint32]$restoreVal, [IntPtr]::Zero, 0x0003) | Out-Null
                $upd = [ordered]@{
                    aiSchemeGuid             = $state.aiSchemeGuid
                    previousSchemeGuid       = $state.previousSchemeGuid
                    previousSchemeName       = $state.previousSchemeName
                    screenSaverSuppressed    = $false
                    previousScreenSaveActive = [bool]$state.previousScreenSaveActive
                }
                if ($null -ne $state.remoteEnabled)       { $upd['remoteEnabled']       = [bool]$state.remoteEnabled }
                if ($null -ne $state.remotePort)          { $upd['remotePort']          = [int]$state.remotePort }
                if ($null -ne $state.remoteToken)         { $upd['remoteToken']         = [string]$state.remoteToken }
                if ($null -ne $state.remoteTailscaleOnly) { $upd['remoteTailscaleOnly'] = [bool]$state.remoteTailscaleOnly }
                Save-State ([PSCustomObject]$upd)
            }
            $nowActive = Get-ActiveScheme
            if ($nowActive) {
                Write-Host ("[成功] 已恢复日常电源方案：{0} ({1})" -f $nowActive.Name, $nowActive.Guid) -ForegroundColor Green
            } else {
                Write-Host '[成功] 已恢复日常电源方案。' -ForegroundColor Green
            }
            Show-Status
        }
        'status' {
            try { $Host.UI.RawUI.WindowTitle = 'AI 远程常驻 - 电源与合盖状态检测' } catch {}
            Show-Status
        }
        'remove' {
            try { $Host.UI.RawUI.WindowTitle = '卸载 AI 远程常驻电源方案' } catch {}
            $state = Load-State
            $schemes = Get-PowerSchemes
            $ai = $null
            if ($state.aiSchemeGuid) {
                $ai = $schemes | Where-Object { $_.Guid -eq $state.aiSchemeGuid.ToLower() } | Select-Object -First 1
            }
            if (-not $ai) {
                $ai = $schemes | Where-Object { $_.Name -eq $AiSchemeName } | Select-Object -First 1
            }
            if (-not $ai) {
                Write-Host '未找到「AI 远程常驻」电源方案，无需清理。' -ForegroundColor Yellow
                break
            }
            if ($ai.Active) {
                $switched = $false
                if ($state.previousSchemeGuid -and ($state.previousSchemeGuid.ToLower() -ne $ai.Guid)) {
                    & $PowerCfgExe /setactive $state.previousSchemeGuid 2>$null | Out-Null
                    if ($LASTEXITCODE -eq 0) { $switched = $true }
                }
                if (-not $switched) {
                    & $PowerCfgExe /setactive $GUID_SCHEME_BALANCED | Out-Null
                }
            }
            & $PowerCfgExe /delete $ai.Guid | Out-Null
            if ($LASTEXITCODE -ne 0) {
                throw "删除电源方案失败: $($ai.Guid)"
            }
            if ($null -ne $state.screenSaverSuppressed -and [bool]$state.screenSaverSuppressed) {
                $restoreVal = if ([bool]$state.previousScreenSaveActive) { 1 } else { 0 }
                [AIKeepAlive.PowerApi]::SystemParametersInfo(0x0011, [uint32]$restoreVal, [IntPtr]::Zero, 0x0003) | Out-Null
            }
            Invoke-WithStateLock {
                if (Test-Path -LiteralPath $StatePath) { Remove-Item -LiteralPath $StatePath -Force }
                if (Test-Path -LiteralPath $StateBackupPath) { Remove-Item -LiteralPath $StateBackupPath -Force }
            } | Out-Null
            Write-Host ("[成功] 已恢复日常方案并删除「{0}」({1})。" -f $ai.Name, $ai.Guid) -ForegroundColor Green
        }
    }
} catch {
    Write-Host "[错误] $($_.Exception.Message)" -ForegroundColor Red
    exit 1
}

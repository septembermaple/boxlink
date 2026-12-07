# Drive-Original-Search.ps1
# Launch the ORIGINAL app, drive UIA to search "wenli", capturing the agent subprocess args.
param(
    [string]$ExePath = "D:\soft\Remote Access Assistant\Remote Access Assistant.exe",
    [string]$SearchText = "wenli",
    [switch]$DumpOnly
)

Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Windows.Forms

$proc = Get-Process | Where-Object { $_.ProcessName -like "Remote Access Assistant*" } | Select-Object -First 1
if (-not $proc) {
    Start-Process -FilePath $ExePath | Out-Null
    Start-Sleep -Seconds 4
    $proc = Get-Process | Where-Object { $_.ProcessName -like "Remote Access Assistant*" } | Select-Object -First 1
}
if (-not $proc) { Write-Host "original app not started"; exit 1 }
Write-Host ("original app pid={0}" -f $proc.Id)

$root = [System.Windows.Automation.AutomationElement]::FromHandle($proc.MainWindowHandle)
Write-Host ("window: {0}" -f $root.Current.Name)

$cond = [System.Windows.Automation.Condition]::TrueCondition
$all = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $cond)
Write-Host ("total elements: {0}" -f $all.Count)

$edits = @()
$buttons = @()
foreach ($e in $all) {
    $c = $e.Current
    $line = "[{0}] name='{1}' id={2}" -f $c.ControlType.ProgrammaticName, $c.Name, $c.AutomationId
    if ($c.ControlType -eq [System.Windows.Automation.ControlType]::Edit) {
        $edits += $e
        Write-Host $line
        try {
            $vp = $e.GetCurrentPattern([System.Windows.Automation.ValuePattern])
            Write-Host ("   value='{0}'" -f $vp.Current.Value)
        } catch {}
    }
    elseif ($c.ControlType -eq [System.Windows.Automation.ControlType]::Button) {
        $buttons += $e
        Write-Host $line
    }
}

if ($DumpOnly) { return }

# 找"设备名称"输入框：AccessKeyID 是第一个有 LTAI 前缀值的 Edit；设备名称框是另一个 Edit
# 策略：找值为空的 Edit（设备名称/标注值框），聚焦后发送文本
$target = $null
foreach ($e in $edits) {
    $hasValue = $false
    try {
        $vp = $e.GetCurrentPattern([System.Windows.Automation.ValuePattern])
        $hasValue = -not [string]::IsNullOrEmpty($vp.Current.Value)
    } catch {}
    if (-not $hasValue) { $target = $e; break }
}
if (-not $target) { Write-Host "no empty edit found"; return }

try { $target.SetFocus() } catch { Write-Host "SetFocus failed, trying click" }
Start-Sleep -Milliseconds 500
[System.Windows.Forms.SendKeys]::SendWait($SearchText)
Start-Sleep -Milliseconds 500
Write-Host ("typed '{0}'" -f $SearchText)

# 找"搜索"按钮
foreach ($b in $buttons) {
    if ($b.Current.Name -match "搜索|Search") {
        Write-Host ("clicking button: {0}" -f $b.Current.Name)
        try {
            $ip = $b.GetCurrentPattern([System.Windows.Automation.InvokePattern])
            $ip.Invoke()
        } catch {
            $b.SetFocus()
            [System.Windows.Forms.SendKeys]::SendWait("{ENTER}")
        }
        break
    }
}
Write-Host "search triggered - agent subprocess should appear in watcher log"

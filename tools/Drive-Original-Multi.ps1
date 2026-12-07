# Drive-Original-Multi.ps1
# Drive the ORIGINAL app: 3 rounds of (focus search box -> clear -> type wenli -> click search).
param([string]$ExePath = "D:\soft\Remote Access Assistant\Remote Access Assistant.exe")

Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
Add-Type @"
using System;
using System.Runtime.InteropServices;
public class W3 {
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out R r);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern void mouse_event(uint f, uint dx, uint dy, uint d, UIntPtr e);
    public struct R { public int L, T, Rt, B; }
}
"@

$proc = Get-Process | Where-Object { $_.ProcessName -like "Remote Access Assistant*" } | Select-Object -First 1
if (-not $proc) { Start-Process $ExePath | Out-Null; Start-Sleep 5; $proc = Get-Process | Where-Object { $_.ProcessName -like "Remote Access Assistant*" } | Select-Object -First 1 }
$hwnd = $proc.MainWindowHandle
[W3]::SetForegroundWindow($hwnd) | Out-Null
Start-Sleep -Milliseconds 800
$r = New-Object W3+R
[W3]::GetWindowRect($hwnd, [ref]$r) | Out-Null
$w = $r.Rt - $r.L; $h = $r.B - $r.T
Write-Host ("window {0}x{1}" -f $w, $h)

function Click([double]$fx, [double]$fy) {
    $cx = [int]($r.L + $w * $fx); $cy = [int]($r.T + $h * $fy)
    [W3]::SetCursorPos($cx, $cy) | Out-Null
    Start-Sleep -Milliseconds 100
    [W3]::mouse_event(2,0,0,0,[UIntPtr]::Zero); [W3]::mouse_event(4,0,0,0,[UIntPtr]::Zero)
    Start-Sleep -Milliseconds 250
}

for ($round = 1; $round -le 3; $round++) {
    Write-Host ("--- round {0} ---" -f $round)
    [W3]::SetForegroundWindow($hwnd) | Out-Null
    Start-Sleep -Milliseconds 200
    Click 0.08 0.085                       # 设备名称输入框
    [System.Windows.Forms.SendKeys]::SendWait("^a{DEL}")
    Start-Sleep -Milliseconds 150
    [System.Windows.Forms.SendKeys]::SendWait("wenli")
    Start-Sleep -Milliseconds 250
    Click 0.53 0.085                       # 搜索按钮
    Start-Sleep -Seconds 7
}
Shot "C:\Users\a\AppData\Local\Temp\orig_drive3.png" 2>$null
Write-Host "3 rounds done"

function Shot([string]$p) {
    $b = New-Object System.Drawing.Bitmap $w, $h
    $g = [System.Drawing.Graphics]::FromImage($b)
    $g.CopyFromScreen($r.L, $r.T, 0, 0, $b.Size)
    $b.Save($p, [System.Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose(); $b.Dispose()
    Write-Host "saved: $p"
}

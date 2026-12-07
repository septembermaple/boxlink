# Drive-Original-Full.ps1
# Drive the ORIGINAL app: clear search box, type wenli, click search.
# A watcher must be running in the background to capture agent cmdlines.
param(
    [string]$ExePath = "D:\soft\Remote Access Assistant\Remote Access Assistant.exe"
)

Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
Add-Type @"
using System;
using System.Runtime.InteropServices;
public class W2 {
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
[W2]::SetForegroundWindow($hwnd) | Out-Null
Start-Sleep -Milliseconds 800
$r = New-Object W2+R
[W2]::GetWindowRect($hwnd, [ref]$r) | Out-Null
$w = $r.Rt - $r.L; $h = $r.B - $r.T
Write-Host ("window {0}x{1} @({2},{3})" -f $w, $h, $r.L, $r.T)

function Click([double]$fx, [double]$fy) {
    $cx = [int]($r.L + $w * $fx); $cy = [int]($r.T + $h * $fy)
    [W2]::SetCursorPos($cx, $cy) | Out-Null
    Start-Sleep -Milliseconds 120
    [W2]::mouse_event(2,0,0,0,[UIntPtr]::Zero); [W2]::mouse_event(4,0,0,0,[UIntPtr]::Zero)
    Write-Host ("click {0},{1}" -f $cx, $cy)
    Start-Sleep -Milliseconds 300
}

function Shot([string]$p) {
    $b = New-Object System.Drawing.Bitmap $w, $h
    $g = [System.Drawing.Graphics]::FromImage($b)
    $g.CopyFromScreen($r.L, $r.T, 0, 0, $b.Size)
    $b.Save($p, [System.Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose(); $b.Dispose()
}

# 1. 点设备名称输入框（窗口上方第一行输入框，fx≈0.08 fy≈0.085）
Click 0.08 0.085
[System.Windows.Forms.SendKeys]::SendWait("^a")
[System.Windows.Forms.SendKeys]::SendWait("wenli")
Start-Sleep -Milliseconds 300
Shot "C:\Users\a\AppData\Local\Temp\orig_drive1.png"

# 2. 点搜索按钮（fx≈0.53 fy≈0.085）
Click 0.53 0.085
Start-Sleep -Seconds 6
Shot "C:\Users\a\AppData\Local\Temp\orig_drive2.png"
Write-Host "search triggered - watcher should have captured api calls"

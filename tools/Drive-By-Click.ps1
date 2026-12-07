# Drive-By-Click.ps1
# Drive the original app by fractional-coordinate clicks + screenshots.
param(
    [string]$ExePath = "D:\soft\Remote Access Assistant\Remote Access Assistant.exe",
    [string]$Step = "screenshot",   # screenshot | search
    [double]$X = 0.12,              # fractional click coords within window
    [double]$Y = 0.57,
    [string]$Text = "wenli"
)

Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
Add-Type @"
using System;
using System.Runtime.InteropServices;
public class Win32Drv {
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT r);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern void mouse_event(uint f, uint dx, uint dy, uint d, UIntPtr e);
    public struct RECT { public int Left, Top, Right, Bottom; }
}
"@

$proc = Get-Process | Where-Object { $_.ProcessName -like "Remote Access Assistant*" } | Select-Object -First 1
if (-not $proc) {
    Start-Process -FilePath $ExePath | Out-Null
    Start-Sleep -Seconds 5
    $proc = Get-Process | Where-Object { $_.ProcessName -like "Remote Access Assistant*" } | Select-Object -First 1
}
if (-not $proc) { Write-Host "app not running"; exit 1 }
$hwnd = $proc.MainWindowHandle
[Win32Drv]::SetForegroundWindow($hwnd) | Out-Null
Start-Sleep -Milliseconds 800

$r = New-Object Win32Drv+RECT
[Win32Drv]::GetWindowRect($hwnd, [ref]$r) | Out-Null
$w = $r.Right - $r.Left; $h = $r.Bottom - $r.Top
Write-Host ("window rect: L={0} T={1} W={2} H={3}" -f $r.Left, $r.Top, $w, $h)

function Take-Shot([string]$path) {
    $b = New-Object System.Drawing.Bitmap $w, $h
    $g = [System.Drawing.Graphics]::FromImage($b)
    $g.CopyFromScreen($r.Left, $r.Top, 0, 0, $b.Size)
    $b.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose(); $b.Dispose()
    Write-Host "saved: $path"
}

function Click-At([double]$fx, [double]$fy) {
    $cx = [int]($r.Left + $w * $fx)
    $cy = [int]($r.Top + $h * $fy)
    [Win32Drv]::SetCursorPos($cx, $cy) | Out-Null
    Start-Sleep -Milliseconds 150
    [Win32Drv]::mouse_event(2, 0, 0, 0, [UIntPtr]::Zero)   # down
    [Win32Drv]::mouse_event(4, 0, 0, 0, [UIntPtr]::Zero)   # up
    Write-Host ("clicked at {0},{1} (fx={2} fy={3})" -f $cx, $cy, $fx, $fy)
}

if ($Step -eq "screenshot") {
    Take-Shot "C:\Users\a\AppData\Local\Temp\orig_step1.png"
}
elseif ($Step -eq "type") {
    Click-At $X $Y
    Start-Sleep -Milliseconds 400
    [System.Windows.Forms.SendKeys]::SendWait($Text)
    Start-Sleep -Milliseconds 400
    Take-Shot "C:\Users\a\AppData\Local\Temp\orig_step2.png"
}
elseif ($Step -eq "search") {
    Click-At $X $Y
    Start-Sleep -Milliseconds 600
    Take-Shot "C:\Users\a\AppData\Local\Temp\orig_step3.png"
}

# E2E-Tunnel-Real.ps1 - tunnel mode with REAL credentials against a real device
param(
    [Parameter(Mandatory = $true)][string]$AgentPath,
    [Parameter(Mandatory = $true)][string]$GorootDir,
    [Parameter(Mandatory = $true)][string]$AccessKey,
    [Parameter(Mandatory = $true)][string]$AccessSecret,
    [Parameter(Mandatory = $true)][string]$ProductKey,
    [Parameter(Mandatory = $true)][string]$DeviceName
)

$ErrorActionPreference = "Continue"
$ts = [DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds()
$uuid = [Guid]::NewGuid().ToString("N")
$token = "clientId${uuid}deviceName${DeviceName}productKey${ProductKey}timestamp${ts}"
$hmac = New-Object System.Security.Cryptography.HMACSHA1
$hmac.Key = [System.Text.Encoding]::UTF8.GetBytes($AccessSecret)
$sig = [Convert]::ToBase64String($hmac.ComputeHash([System.Text.Encoding]::UTF8.GetBytes($token)))
Write-Host "token: $token"

$psi = New-Object System.Diagnostics.ProcessStartInfo
$psi.FileName = $AgentPath
$psi.Arguments = "-productKey $ProductKey -deviceName $DeviceName -accessKey $AccessKey -accessSecret $AccessSecret -serviceName SSH -serviceIP 127.0.0.1 -servicePort 22 -serviceType SSH -localAddr 127.0.0.1:21022 -domain iot.aliyuncs.com -region cn-shanghai -token $token -signature $sig"
$psi.UseShellExecute = $false
$psi.RedirectStandardOutput = $true
$psi.RedirectStandardError = $true
$psi.CreateNoWindow = $true
$psi.EnvironmentVariables["GOROOT"] = $GorootDir

$p = [System.Diagnostics.Process]::Start($psi)
$outTask = $p.StandardOutput.ReadToEndAsync()
$errTask = $p.StandardError.ReadToEndAsync()
Start-Sleep -Milliseconds 1500

try {
    $c = New-Object System.Net.Sockets.TcpClient
    $c.Connect("127.0.0.1", 21022)
    Write-Host "[connected to local 21022 - tunnel trigger sent]"
    Start-Sleep -Seconds 30
    $c.Close()
} catch {
    Write-Host ("[tcp failed: {0}]" -f $_.Exception.Message)
    Start-Sleep -Seconds 25
}

if (-not $p.HasExited) { try { $p.Kill() } catch {} }
Start-Sleep -Milliseconds 800
$out = $outTask.GetAwaiter().GetResult()
$err = $errTask.GetAwaiter().GetResult()
Write-Host "--- STDOUT ---"
Write-Host $out
Write-Host "--- STDERR ---"
Write-Host $err

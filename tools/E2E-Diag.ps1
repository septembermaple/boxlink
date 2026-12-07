# E2E-Diag.ps1 - synchronous diagnostic run of the agent API mode
param(
    [Parameter(Mandatory = $true)][string]$AgentPath,
    [Parameter(Mandatory = $true)][string]$GorootDir,
    [Parameter(Mandatory = $true)][string]$AccessKey,
    [Parameter(Mandatory = $true)][string]$AccessSecret
)

$ErrorActionPreference = "Continue"

$psi = New-Object System.Diagnostics.ProcessStartInfo
$psi.FileName = $AgentPath
$psi.Arguments = "-apiName QueryReceivedAuthProductList -domain iot.aliyuncs.com -region cn-shanghai -accessKey $AccessKey -accessSecret $AccessSecret"
$psi.UseShellExecute = $false
$psi.RedirectStandardOutput = $true
$psi.RedirectStandardError = $true
$psi.CreateNoWindow = $true
$psi.EnvironmentVariables["GOROOT"] = $GorootDir

$p = [System.Diagnostics.Process]::Start($psi)
Write-Host ("started pid={0}" -f $p.Id)

# 同步读取（必须在 WaitForExit 之前启动读取线程以避免管道缓冲区阻塞）
$outTask = $p.StandardOutput.ReadToEndAsync()
$errTask = $p.StandardError.ReadToEndAsync()

if (-not $p.WaitForExit(20000)) {
    Write-Host "[timeout, killing]"
    try { $p.Kill() } catch {}
} else {
    Write-Host ("exited normally, code={0}" -f $p.ExitCode)
}
$out = $outTask.GetAwaiter().GetResult()
$err = $errTask.GetAwaiter().GetResult()
Write-Host ("stdout length: {0}" -f $out.Length)
Write-Host ("stderr length: {0}" -f $err.Length)
Write-Host "--- STDOUT ---"
Write-Host $out
Write-Host "--- STDERR ---"
Write-Host $err

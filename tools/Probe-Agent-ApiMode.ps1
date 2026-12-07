# Probe-Agent-ApiMode.ps1
# Test whether -apiName triggers an API-query mode (stdout JSON) in the agent.
param(
    [Parameter(Mandatory = $true)][string]$AgentPath,
    [Parameter(Mandatory = $true)][string]$GorootDir
)

$ErrorActionPreference = "Continue"
$token = "clientIdtestagent001deviceNametestbox01productKeya1B2c3D4e5timestamp1764648000"

function Invoke-ApiCase([string]$label, [string]$argString, [int]$waitMs) {
    Write-Host ("=== {0} ===" -f $label)
    Write-Host ("args: {0}" -f $argString)
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $AgentPath
    $psi.Arguments = $argString
    $psi.UseShellExecute = $false
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.CreateNoWindow = $true
    $psi.EnvironmentVariables["GOROOT"] = $GorootDir
    $p = [System.Diagnostics.Process]::Start($psi)
    Start-Sleep -Milliseconds $waitMs
    if (-not $p.HasExited) {
        Write-Host "[still running, killing]"
        try { $p.Kill() } catch {}
    }
    Start-Sleep -Milliseconds 800
    $out = $p.StandardOutput.ReadToEndAsync().GetAwaiter().GetResult()
    $err = $p.StandardError.ReadToEndAsync().GetAwaiter().GetResult()
    Write-Host "--- STDOUT (first 40 lines) ---"
    $out -split "`n" | Select-Object -First 40 | ForEach-Object { Write-Host $_ }
    Write-Host "--- STDERR (first 15 lines) ---"
    $err -split "`n" | Select-Object -First 15 | ForEach-Object { Write-Host $_ }
    Write-Host ""
}

# Case 1: apiName mode with credentials
Invoke-ApiCase "apiName-QueryDevicePage" "-apiName QueryDevicePage -apiVersion 2018-01-20 -domain iot.aliyuncs.com -region cn-shanghai -accessKey AKTEST123 -accessSecret SECRETTEST456 -pageSize 2 -curPage 1" 6000

# Case 2: apiName QueryReceivedAuthProductList
Invoke-ApiCase "apiName-QueryReceivedAuthProductList" "-apiName QueryReceivedAuthProductList -region cn-shanghai -accessKey AKTEST123 -accessSecret SECRETTEST456" 6000

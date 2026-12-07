# Probe-Agent-Env.ps1
# Test which environment variable names feed the agent's AccessKeyId.
param(
    [Parameter(Mandatory = $true)][string]$AgentPath,
    [Parameter(Mandatory = $true)][string]$GorootDir
)

$ErrorActionPreference = "Continue"
$token = "clientIdtestagent001deviceNametestbox01productKeya1B2c3D4e5timestamp1764648000"

function Invoke-EnvCase([string]$label, [hashtable]$envVars) {
    Write-Host ("=== {0} ===" -f $label)
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $AgentPath
    $psi.Arguments = "-token $token -signature dummysignature"
    $psi.UseShellExecute = $false
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.CreateNoWindow = $true
    $psi.EnvironmentVariables["GOROOT"] = $GorootDir
    foreach ($k in $envVars.Keys) { $psi.EnvironmentVariables[$k] = [string]$envVars[$k] }
    $p = [System.Diagnostics.Process]::Start($psi)
    Start-Sleep -Milliseconds 1500
    try {
        $client = New-Object System.Net.Sockets.TcpClient
        $client.Connect("127.0.0.1", 3333)
        Start-Sleep -Milliseconds 4000
        $client.Close()
    } catch { Write-Host ("[tcp failed: {0}]" -f $_.Exception.Message) }
    Start-Sleep -Milliseconds 1000
    if (-not $p.HasExited) { try { $p.Kill() } catch {} }
    Start-Sleep -Milliseconds 800
    $out = $p.StandardOutput.ReadToEndAsync().GetAwaiter().GetResult()
    $urlLine = ($out -split "`n" | Where-Object { $_ -match "AccessKeyId=" } | Select-Object -First 1)
    if ($urlLine) {
        $m = [regex]::Match($urlLine, "AccessKeyId=([^&]*)")
        Write-Host ("parsed AccessKeyId = '{0}'" -f $m.Groups[1].Value)
    } else {
        Write-Host "[no API URL found]"
        Write-Host $out
    }
    Write-Host ""
}

Invoke-EnvCase "AccessKeyId/AccessKeySecret" @{ "AccessKeyId" = "ENVKEY111"; "AccessKeySecret" = "ENVSECRET111" }
Invoke-EnvCase "accessKey/accessSecret"     @{ "accessKey" = "ENVKEY222"; "accessSecret" = "ENVSECRET222" }
Invoke-EnvCase "ALIYUN_*"                   @{ "ALIYUN_ACCESS_KEY_ID" = "ENVKEY333"; "ALIYUN_ACCESS_KEY_SECRET" = "ENVSECRET333" }

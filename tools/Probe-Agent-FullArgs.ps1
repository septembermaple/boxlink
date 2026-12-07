# Probe-Agent-FullArgs.ps1
# Test whether the agent manually parses dash-style args beyond -token/-signature.
param(
    [Parameter(Mandatory = $true)][string]$AgentPath,
    [Parameter(Mandatory = $true)][string]$GorootDir
)

$ErrorActionPreference = "Continue"
$token = "clientIdtestagent001deviceNametestbox01productKeya1B2c3D4e5timestamp1764648000"

function Invoke-ArgsCase([string]$label, [string]$argString) {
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
    Start-Sleep -Milliseconds 1500
    try {
        $client = New-Object System.Net.Sockets.TcpClient
        $client.Connect("127.0.0.1", 3333)
        Start-Sleep -Milliseconds 4500
        $client.Close()
    } catch { Write-Host ("[tcp failed: {0}]" -f $_.Exception.Message) }
    Start-Sleep -Milliseconds 1000
    if (-not $p.HasExited) { try { $p.Kill() } catch {} }
    Start-Sleep -Milliseconds 800
    $out = $p.StandardOutput.ReadToEndAsync().GetAwaiter().GetResult()
    $err = $p.StandardError.ReadToEndAsync().GetAwaiter().GetResult()
    $urlLine = ($out -split "`n" | Where-Object { $_ -match "AccessKeyId=" } | Select-Object -First 1)
    if ($urlLine) {
        $m = [regex]::Match($urlLine, "AccessKeyId=([^&]*)")
        Write-Host ("parsed AccessKeyId = '{0}'" -f $m.Groups[1].Value)
    } else {
        Write-Host "[no API URL]"
    }
    Write-Host ("stdout first 3 lines: " + (($out -split "`n" | Select-Object -First 3) -join " | "))
    $hs = ($err -split "`n" | Where-Object { $_ -match "handshake with cloud &" } | Select-Object -First 1)
    if ($hs) { Write-Host ("handshake payload: {0}" -f $hs) }
    Write-Host ""
}

# Case 1: full dash args (token/signature last)
$args1 = "-productKey a1B2c3D4e5f1 -deviceName testbox01 -accessKey ENVKEY777 -accessSecret ENVSECRET777 -serviceName SSH -serviceIP 127.0.0.1 -servicePort 2200 -serviceType SSH -localAddr 127.0.0.1:12022 -token $token -signature dummysignature"
Invoke-ArgsCase "full-dash-args" $args1

# Case 2: dash args BEFORE token/signature but with -servicePort only
$args2 = "-accessKey ENVKEY888 -accessSecret ENVSECRET888 -serviceIP 192.168.1.50 -servicePort 80 -token $token -signature dummysignature"
Invoke-ArgsCase "partial-dash-args" $args2

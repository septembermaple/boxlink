# Probe-Agent-Goroot.ps1
# Run the agent with GOROOT pointing to a dir containing lib\time\zoneinfo.zip
# so the SDK signing works, then test the local control protocol on 3333.
param(
    [Parameter(Mandatory = $true)][string]$AgentPath,
    [Parameter(Mandatory = $true)][string]$GorootDir
)

$ErrorActionPreference = "Continue"
$token = "clientIdtestagent001deviceNametestbox01productKeya1B2c3D4e5timestamp1764648000"

function Invoke-Case([string]$label, [string]$json, [int]$waitMs) {
    Write-Host ("=== {0} ===" -f $label)
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $AgentPath
    $psi.Arguments = "-token $token -signature dummysignature"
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
        $stream = $client.GetStream()
        if ($json) {
            $payload = [System.Text.Encoding]::UTF8.GetBytes($json + "`n")
            $stream.Write($payload, 0, $payload.Length)
            $stream.Flush()
        }
        Start-Sleep -Milliseconds $waitMs
        $client.Close()
    } catch {
        Write-Host ("[tcp failed: {0}]" -f $_.Exception.Message)
    }
    Start-Sleep -Milliseconds 1500
    if (-not $p.HasExited) { try { $p.Kill() } catch {} }
    Start-Sleep -Milliseconds 800
    $out = $p.StandardOutput.ReadToEndAsync().GetAwaiter().GetResult()
    $err = $p.StandardError.ReadToEndAsync().GetAwaiter().GetResult()
    Write-Host "--- STDOUT ---"
    Write-Host $out
    Write-Host "--- STDERR (last 60 lines) ---"
    $errLines = $err -split "`n"
    $errLines | Select-Object -Last 60 | ForEach-Object { Write-Host $_ }
    Write-Host ""
}

# Case 1: send a JSON request with dummy credentials
Invoke-Case "json-request" '{"accessKey":"LTAI5tDummyKey123456","accessSecret":"dummysecret","productKey":"a1B2c3D4e5f1","deviceName":"testbox01","serviceName":"SSH","serviceIP":"127.0.0.1","servicePort":22,"serviceType":"ssh"}' 6000
# Case 2: connect and send nothing (params from token?)
Invoke-Case "no-data" "" 6000

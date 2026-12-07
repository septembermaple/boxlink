# Probe-Agent-Snake.ps1
# Test snake_case JSON request on port 3333 to confirm the request schema.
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
    Write-Host "--- STDERR (handshake lines) ---"
    $err -split "`n" | Where-Object { $_ -match "handshake|token|connect|cloud|server|service" } | ForEach-Object { Write-Host $_ }
    Write-Host ""
}

# Case 1: snake_case with dummy AK + custom local addr + custom service
$json1 = '{"access_key":"LTAI5tDummyKey123456","access_secret":"dummysecret","product_key":"a1B2c3D4e5f1","device_name":"testbox01","service_name":"SSH","service_ip":"127.0.0.1","service_port":2222,"service_type":"SSH","local_addr":"127.0.0.1:12022"}'
Invoke-Case "snake-case-full" $json1 5000

# Case 2: minimal snake_case AK only
$json2 = '{"access_key":"AKTEST123","access_secret":"SECRETTEST456"}'
Invoke-Case "snake-case-min" $json2 5000

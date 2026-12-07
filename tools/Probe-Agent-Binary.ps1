# Probe-Agent-Binary.ps1
# Probe the agent's local control port with candidate binary frame formats.
param(
    [Parameter(Mandatory = $true)][string]$AgentPath
)

$ErrorActionPreference = "Continue"
$token = "clientIdtestagent001deviceNametestbox01productKeya1B2c3D4e5timestamp1764648000"

function Start-Agent {
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $AgentPath
    $psi.Arguments = "-token $token -signature dummysignature"
    $psi.UseShellExecute = $false
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.CreateNoWindow = $true
    $p = [System.Diagnostics.Process]::Start($psi)
    Start-Sleep -Milliseconds 1500
    return $p
}

function Send-Frame([byte[]]$frame, [int]$waitMs) {
    $client = New-Object System.Net.Sockets.TcpClient
    $client.Connect("127.0.0.1", 3333)
    $stream = $client.GetStream()
    $stream.Write($frame, 0, $frame.Length)
    $stream.Flush()
    Start-Sleep -Milliseconds $waitMs
    $result = ""
    while ($stream.DataAvailable) {
        $buf = New-Object byte[] 65536
        $n = $stream.Read($buf, 0, $buf.Length)
        if ($n -le 0) { $result += "[closed]"; break }
        $result += ([System.Text.Encoding]::UTF8.GetString($buf, 0, $n)) + " | "
    }
    $client.Close()
    return $result
}

# Candidate payload: JSON with service info
$json = '{"serviceName":"SSH","serviceIP":"127.0.0.1","servicePort":22,"serviceType":"ssh","localAddr":"127.0.0.1:11022"}'
$payload = [System.Text.Encoding]::UTF8.GetBytes($json)

# Format A: [type:1B=1][len:4B LE][payload]
$fa = New-Object byte[] (5 + $payload.Length)
$fa[0] = 1
[Array]::Copy([BitConverter]::GetBytes([int]$payload.Length), 0, $fa, 1, 4)
[Array]::Copy($payload, 0, $fa, 5, $payload.Length)

# Format B: [len:4B LE][type:1B=1][payload]
$fb = New-Object byte[] (5 + $payload.Length)
[Array]::Copy([BitConverter]::GetBytes([int]$payload.Length), 0, $fb, 0, 4)
$fb[4] = 1
[Array]::Copy($payload, 0, $fb, 5, $payload.Length)

# Format C: [len:4B BE][payload] (no type)
$fc = New-Object byte[] (4 + $payload.Length)
$bl = [BitConverter]::GetBytes([int]$payload.Length)
[Array]::Reverse($bl)
[Array]::Copy($bl, 0, $fc, 0, 4)
[Array]::Copy($payload, 0, $fc, 4, $payload.Length)

foreach ($t in @(@("A-type1-lenLE", $fa), @("B-lenLE-type1", $fb), @("C-lenBE", $fc))) {
    Write-Host ("=== format {0} ===" -f $t[0])
    $p = Start-Agent
    try {
        $resp = Send-Frame $t[1] 4000
        Write-Host ("resp: {0}" -f $resp)
    } catch {
        Write-Host ("[failed: {0}]" -f $_.Exception.Message)
    }
    Start-Sleep -Milliseconds 500
    if (-not $p.HasExited) { try { $p.Kill() } catch {} }
    Start-Sleep -Milliseconds 800
    $out = $p.StandardOutput.ReadToEndAsync().GetAwaiter().GetResult()
    $err = $p.StandardError.ReadToEndAsync().GetAwaiter().GetResult()
    Write-Host ("stdout: {0}" -f $out.Trim())
    Write-Host ("stderr: {0}" -f $err.Trim())
    Write-Host ""
}

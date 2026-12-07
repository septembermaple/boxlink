# Probe-Agent-Control.ps1
# Start the agent, connect TCP to its local control server (3333), send JSON
# commands, and capture responses to reverse the control protocol.
param(
    [Parameter(Mandatory = $true)][string]$AgentPath
)

$ErrorActionPreference = "Continue"
$token = "clientIdtestagent001deviceNametestbox01productKeya1B2c3D4e5timestamp1764648000"

$psi = New-Object System.Diagnostics.ProcessStartInfo
$psi.FileName = $AgentPath
$psi.Arguments = "-token $token -signature dummysignature"
$psi.UseShellExecute = $false
$psi.RedirectStandardOutput = $true
$psi.RedirectStandardError = $true
$psi.CreateNoWindow = $true
$p = [System.Diagnostics.Process]::Start($psi)

# Drain stdout in background into a StringBuilder via async reader
$stdoutSb = New-Object System.Text.StringBuilder
$null = $p.StandardOutput.ReadToEndAsync().ContinueWith([Action[System.Threading.Tasks.Task[string]]]{ param($t) [void]$stdoutSb.Append($t.Result) })

Start-Sleep -Milliseconds 2000
Write-Host ("agent alive: {0}" -f (-not $p.HasExited))

function Test-ControlCommand([string]$label, [string]$json) {
    Write-Host ("=== {0} ===" -f $label)
    Write-Host ("send: {0}" -f $json)
    try {
        $client = New-Object System.Net.Sockets.TcpClient
        $ar = $client.BeginConnect("127.0.0.1", 3333, $null, $null)
        if (-not $ar.AsyncWaitHandle.WaitOne(3000)) {
            Write-Host "[tcp connect timeout - port 3333 not accepting]"
            $client.Close()
            return
        }
        $client.EndConnect($ar)
        Write-Host "[connected to 127.0.0.1:3333]"
        $stream = $client.GetStream()
        $stream.ReadTimeout = 4000
        $buf = New-Object byte[] 65536
        # read initial banner if any
        try {
            $n = $stream.Read($buf, 0, $buf.Length)
            if ($n -gt 0) {
                Write-Host ("banner({0}B): {1}" -f $n, ([System.Text.Encoding]::UTF8.GetString($buf, 0, $n)))
            } else {
                Write-Host "[no banner - server waits for input]"
            }
        } catch { Write-Host "[no banner (read timeout)]" }
        $payload = [System.Text.Encoding]::UTF8.GetBytes($json + "`n")
        $stream.Write($payload, 0, $payload.Length)
        $stream.Flush()
        try {
            $n = $stream.Read($buf, 0, $buf.Length)
            if ($n -gt 0) {
                Write-Host ("response({0}B): {1}" -f $n, ([System.Text.Encoding]::UTF8.GetString($buf, 0, $n)))
            } else {
                Write-Host "[closed with no response]"
            }
        } catch {
            Write-Host ("[no response: {0}]" -f $_.Exception.InnerException.Message)
        }
        $client.Close()
    }
    catch {
        Write-Host ("[failed: {0}]" -f $_.Exception.Message)
    }
}

Test-ControlCommand "bare-json" '{"apiName":"QueryReceivedAuthProductList","accessKey":"x","accessSecret":"y"}'
Test-ControlCommand "type-api" '{"type":"api","apiName":"QueryReceivedAuthProductList","accessKey":"x","accessSecret":"y"}'
Test-ControlCommand "op-api"   '{"op":"api_request","apiName":"QueryReceivedAuthProductList","accessKey":"x","accessSecret":"y"}'

Start-Sleep -Milliseconds 1000
try { $p.Kill() } catch {}
Start-Sleep -Milliseconds 800
Write-Host "--- agent STDOUT so far ---"
Write-Host $stdoutSb.ToString()

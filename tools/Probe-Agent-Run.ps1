# Probe-Agent-Run.ps1
# Run the agent with a regex-valid dummy token/signature and observe behavior.
# Also test whether it reads commands from stdin.
param(
    [Parameter(Mandatory = $true)][string]$AgentPath
)

$ErrorActionPreference = "Continue"

# Token must match: ^clientId([a-zA-Z0-9_\-]+)deviceName([a-zA-Z0-9_\-]+)productKey([a-zA-Z0-9_\-]+)timestamp([0-9]+)$
$token = "clientIdtestagent001deviceNametestbox01productKeya1B2c3D4e5timestamp1764648000"
$sig   = "dummysignature"

function Invoke-Agent([string]$exe, [string[]]$argList, [string]$stdinText, [int]$waitMs, [string]$label) {
    Write-Host ("=== {0} ===" -f $label)
    Write-Host ("args: {0}" -f ($argList -join " "))
    try {
        $psi = New-Object System.Diagnostics.ProcessStartInfo
        $psi.FileName = $exe
        $psi.Arguments = ($argList -join " ")
        $psi.UseShellExecute = $false
        $psi.RedirectStandardOutput = $true
        $psi.RedirectStandardError = $true
        $psi.RedirectStandardInput = $true
        $psi.StandardOutputEncoding = [System.Text.Encoding]::UTF8
        $psi.StandardErrorEncoding = [System.Text.Encoding]::UTF8
        $psi.CreateNoWindow = $true
        $p = [System.Diagnostics.Process]::Start($psi)
        if ($stdinText) {
            $p.StandardInput.WriteLine($stdinText)
            $p.StandardInput.Flush()
        }
        Start-Sleep -Milliseconds $waitMs
        # Try reading a JSON command via stdin after startup
        if ($stdinText -eq $null -or $stdinText -eq "") {
            try {
                $p.StandardInput.WriteLine('{"apiName":"QueryReceivedAuthProductList","accessKey":"x","accessSecret":"y"}')
                $p.StandardInput.Flush()
            } catch {}
        }
        Start-Sleep -Milliseconds $waitMs
        if (-not $p.HasExited) {
            # read whatever is available via async tasks with short wait
            Write-Host "[process still running - killing]"
            try { $p.Kill() } catch {}
            Start-Sleep -Milliseconds 500
        }
        $out = $p.StandardOutput.ReadToEndAsync().GetAwaiter().GetResult()
        $err = $p.StandardError.ReadToEndAsync().GetAwaiter().GetResult()
        Write-Host ("exit code: {0}" -f $p.ExitCode)
        if ($out) { Write-Host "--- STDOUT ---"; Write-Host $out }
        if ($err) { Write-Host "--- STDERR ---"; Write-Host $err }
    }
    catch {
        Write-Host ("[failed: {0}]" -f $_.Exception.Message)
    }
}

Invoke-Agent $AgentPath @("-token", $token, "-signature", $sig) $null 4000 "run-with-dummy-token"
Invoke-Agent $AgentPath @("-token", $token, "-signature", "") 2000 "empty-signature"

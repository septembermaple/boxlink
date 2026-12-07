# Probe-Agent.ps1
# Probe the extracted Go agent to capture its CLI contract.
# Go's flag package prints the full usage (all defined flags + defaults) when
# given an unknown flag, e.g. "-zzz". We also run it with no args.
# Usage: powershell -File Probe-Agent.ps1 -AgentPath "<exe path>"
param(
    [Parameter(Mandatory = $true)][string]$AgentPath
)

$ErrorActionPreference = "Continue"
Write-Host ("=== Probing: {0} ===" -f $AgentPath)
Write-Host ("File exists: {0}, size: {1}" -f (Test-Path $AgentPath), (Get-Item $AgentPath).Length)

function Invoke-Agent([string]$exe, [string[]]$argList, [string]$label) {
    Write-Host ("--- {0}: args = {1} ---" -f $label, ($argList -join " "))
    try {
        $psi = New-Object System.Diagnostics.ProcessStartInfo
        $psi.FileName = $exe
        # PowerShell 5 runs on .NET Framework which has no ProcessStartInfo.ArgumentList
        $psi.Arguments = ($argList -join " ")
        $psi.UseShellExecute = $false
        $psi.RedirectStandardOutput = $true
        $psi.RedirectStandardError = $true
        $psi.StandardOutputEncoding = [System.Text.Encoding]::UTF8
        $psi.StandardErrorEncoding = [System.Text.Encoding]::UTF8
        $psi.CreateNoWindow = $true
        $p = [System.Diagnostics.Process]::Start($psi)
        $outTask = $p.StandardOutput.ReadToEndAsync()
        $errTask = $p.StandardError.ReadToEndAsync()
        if (-not $p.WaitForExit(15000)) {
            try { $p.Kill() } catch {}
            Write-Host "[timeout after 15s, killed]"
        }
        $out = $outTask.GetAwaiter().GetResult()
        $err = $errTask.GetAwaiter().GetResult()
        Write-Host ("exit code: {0}" -f $p.ExitCode)
        if ($out) { Write-Host "--- STDOUT ---"; Write-Host $out }
        if ($err) { Write-Host "--- STDERR ---"; Write-Host $err }
    }
    catch {
        Write-Host ("[failed to start: {0}]" -f $_.Exception.Message)
    }
}

Invoke-Agent $AgentPath @() "no-args"
Invoke-Agent $AgentPath @("-zzz") "unknown-flag"
Invoke-Agent $AgentPath @("-h") "help-flag"

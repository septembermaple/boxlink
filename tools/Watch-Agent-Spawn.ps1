# Watch-Agent-Spawn.ps1
# Poll Win32_Process for the ORIGINAL app's agent subprocesses and log their command lines.
# Run in background while the user operates the original GUI.
param([int]$DurationSec = 120)

$log = "C:\Users\a\AppData\Local\Temp\agent_spawn_log.txt"
$seen = @{}
$start = Get-Date
Write-Host "Polling for agent processes for ${DurationSec}s ..."
while ((Get-Date) - $start -lt [TimeSpan]::FromSeconds($DurationSec)) {
    try {
        $procs = Get-CimInstance Win32_Process -Filter "Name like '%iotx%' or Name like '%agent%' or Name like '%Assistant%' or CommandLine like '%apiName%'" -ErrorAction SilentlyContinue
        foreach ($p in $procs) {
            $key = "$($p.ProcessId)"
            if (-not $seen.ContainsKey($key)) {
                $seen[$key] = $true
                $line = "[{0:HH:mm:ss.fff}] pid={1} name={2}`n  CMDLINE: {3}" -f (Get-Date), $p.ProcessId, $p.Name, $p.CommandLine
                Add-Content -Path $log -Value $line -Encoding utf8
                Write-Host $line
            }
        }
    } catch { }
    Start-Sleep -Milliseconds 400
}
Write-Host "Done. Log saved to $log"

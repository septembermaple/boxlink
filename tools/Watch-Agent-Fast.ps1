# Watch-Agent-Fast.ps1
# Fast-poll (150ms) watcher for iotx_ssh_agent.exe subprocess command lines.
param([int]$DurationSec = 100)

$log = "C:\Users\a\AppData\Local\Temp\agent_spawn_log2.txt"
$seen = @{}
$start = Get-Date
Write-Host "fast-polling for ${DurationSec}s ..."
while ((Get-Date) - $start -lt [TimeSpan]::FromSeconds($DurationSec)) {
    try {
        $procs = Get-CimInstance Win32_Process -Filter "Name='iotx_ssh_agent.exe'" -ErrorAction SilentlyContinue
        foreach ($p in $procs) {
            $key = "$($p.ProcessId)"
            if (-not $seen.ContainsKey($key)) {
                $seen[$key] = $true
                $line = "[{0:HH:mm:ss.fff}] pid={1}`n  CMDLINE: {2}" -f (Get-Date), $p.ProcessId, $p.CommandLine
                Add-Content -Path $log -Value $line -Encoding utf8
                Write-Host $line
            }
        }
    } catch { }
    Start-Sleep -Milliseconds 150
}
Write-Host "done, log: $log"

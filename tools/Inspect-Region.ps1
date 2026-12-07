# Inspect-Region.ps1
# Dump printable strings around given file offsets of the main exe.
param(
    [Parameter(Mandatory = $true)][string]$Source,
    [Parameter(Mandatory = $true)][int[]]$Offsets,
    [int]$Radius = 2048
)

$ErrorActionPreference = "Stop"
$bytes = [System.IO.File]::ReadAllBytes($Source)
$text = [System.Text.Encoding]::GetEncoding(28591).GetString($bytes)

foreach ($off in $Offsets) {
    $start = [Math]::Max(0, $off - $Radius)
    $len = [Math]::Min(2 * $Radius, $text.Length - $start)
    $region = $text.Substring($start, $len)
    Write-Host ("=== region around 0x{0:X} (0x{1:X} - 0x{2:X}) ===" -f $off, $start, ($start + $len))
    # show first 64 bytes as hex
    $hex = ""
    for ($i = 0; $i -lt 64 -and ($start + $i) -lt $bytes.Length; $i++) {
        $hex += "{0:X2} " -f $bytes[$start + $i]
        if (($i + 1) % 16 -eq 0) { $hex += "  " }
    }
    Write-Host $hex
    $runs = [regex]::Matches($region, '[\x20-\x7E]{8,}')
    foreach ($m in $runs | Select-Object -First 40) {
        Write-Host ("  +0x{0:X}: {1}" -f ($start + $m.Index), $m.Value.Substring(0, [Math]::Min(160, $m.Value.Length)))
    }
    Write-Host ""
}

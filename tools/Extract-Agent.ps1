# Extract-Agent.ps1
# Extract embedded Go agent PEs from the installed Remote Access Assistant.exe
# Usage: powershell -File Extract-Agent.ps1 -Source "<exe path>" -OutDir "<out dir>"
param(
    [Parameter(Mandatory = $true)][string]$Source,
    [Parameter(Mandatory = $true)][string]$OutDir
)

$ErrorActionPreference = "Stop"
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

$bytes = [System.IO.File]::ReadAllBytes($Source)
$text = [System.Text.Encoding]::GetEncoding(28591).GetString($bytes)
Write-Host ("Source size: {0} bytes" -f $bytes.Length)

function Read-U16([int]$off) {
    return [int]$bytes[$off] + [int]$bytes[$off + 1] * 256
}
function Read-U32([int]$off) {
    return [long]$bytes[$off] + [long]$bytes[$off + 1] * 256 + [long]$bytes[$off + 2] * 65536 + [long]$bytes[$off + 3] * 16777216
}

# Locate all "MZ ... PE\0\0" PE starts (skip the main exe itself at offset 0)
$peStarts = New-Object System.Collections.Generic.List[long]
$idx = 0
while (($idx = $text.IndexOf("MZ", $idx)) -ge 0) {
    if ($idx -gt 0 -and ($idx + 0x40) -lt $text.Length) {
        $lf = Read-U32 ($idx + 0x3C)
        if ($lf -gt 0 -and $lf -lt 0x100000 -and (($idx + $lf + 6) -lt $text.Length)) {
            # PE signature + Machine field (0x14c=x86 / 0x8664=x64) double check
            if ($text.Substring($idx + $lf, 2) -eq "PE") {
                $machine = Read-U16 ($idx + $lf + 4)
                if ($machine -eq 0x14C -or $machine -eq 0x8664) {
                    $peStarts.Add($idx)
                }
            }
        }
    }
    $idx++
}

$formatted = ($peStarts | ForEach-Object { "0x{0:X}" -f $_ }) -join ", "
Write-Host ("Found {0} PE starts: {1}" -f $peStarts.Count, $formatted)

$found = 0
foreach ($start in $peStarts) {
    try {
        $lf      = Read-U32 ($start + 0x3C)                      # e_lfanew
        $machine = Read-U16 ($start + $lf + 4)                   # Machine
        $numSec  = Read-U16 ($start + $lf + 6)                   # NumberOfSections
        $optSize = Read-U16 ($start + $lf + 20)                  # SizeOfOptionalHeader
        $optBase = $start + $lf + 24                             # OptionalHeader base
        $magic   = Read-U16 $optBase                             # PE32=0x10B / PE32+=0x20B

        # Walk the section table, file length = max(PointerToRawData + SizeOfRawData)
        $secBase = $optBase + $optSize
        $end = 0
        for ($s = 0; $s -lt $numSec; $s++) {
            $secOff  = $secBase + $s * 40
            $rawSize = Read-U32 ($secOff + 16)                   # SizeOfRawData
            $rawPtr  = Read-U32 ($secOff + 20)                   # PointerToRawData
            $e = $rawPtr + $rawSize
            if ($e -gt $end) { $end = $e }
        }
        if ($end -le 0 -or ($start + $end) -gt $bytes.Length) {
            Write-Host ("Skip 0x{0:X}: bad section length end=0x{1:X}" -f $start, $end)
            continue
        }

        $arch = if ($machine -eq 0x8664) { "x64" } else { "x86" }
        $slice = New-Object byte[] $end
        [Array]::Copy($bytes, $start, $slice, 0, $end)

        # Verify Go build ID string exists inside the slice
        $sliceText = [System.Text.Encoding]::GetEncoding(28591).GetString($slice)
        $hasGoBuildId = $sliceText.Contains("Go build ID:")

        $outFile = Join-Path $OutDir ("agent_{0}_{1:X8}.exe" -f $arch, $start)
        [System.IO.File]::WriteAllBytes($outFile, $slice)
        Write-Host ("Extracted: {0}" -f $outFile)
        Write-Host ("  arch={0} length={1} Machine=0x{2:X} Magic=0x{3:X} GoBuildId={4}" -f $arch, $end, $machine, $magic, $hasGoBuildId)
        $found++
    }
    catch {
        Write-Host ("Skip 0x{0:X}: {1}" -f $start, $_.Exception.Message)
    }
}

Write-Host ("Done, extracted {0} PE(s)" -f $found)

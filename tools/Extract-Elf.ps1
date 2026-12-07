# Extract-Elf.ps1
# Extract embedded ELF binaries (Linux Go agents) from the main exe for string analysis.
param(
    [Parameter(Mandatory = $true)][string]$Source,
    [Parameter(Mandatory = $true)][string]$OutDir
)

$ErrorActionPreference = "Stop"
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

$bytes = [System.IO.File]::ReadAllBytes($Source)
$text = [System.Text.Encoding]::GetEncoding(28591).GetString($bytes)
$magic = [string][char]0x7F + "ELF"

function Read-U16([int]$off) { return [int]$bytes[$off] + [int]$bytes[$off + 1] * 256 }
function Read-U32([int]$off) { return [long]$bytes[$off] + [long]$bytes[$off + 1] * 256 + [long]$bytes[$off + 2] * 65536 + [long]$bytes[$off + 3] * 16777216 }
function Read-U64([int]$off) { return [long](Read-U32 $off) + [long](Read-U32 ($off + 4)) * 4294967296 }

$idx = 0
$count = 0
while (($idx = $text.IndexOf($magic, $idx)) -ge 0) {
    # ELF header: 64-bit check at offset 4 (1=32bit, 2=64bit), machine at 18 (0x3E=x86-64, 0x03=x86)
    if (($idx + 0x40) -lt $text.Length) {
        $class = $bytes[$idx + 4]
        $machine = Read-U16 ($idx + 18)
        if (($class -eq 1 -or $class -eq 2) -and ($machine -eq 0x3E -or $machine -eq 0x03 -or $machine -eq 0xB7)) {
            try {
                # e_shoff at 0x28 (64-bit) or 0x20 (32-bit); e_shnum at 0x3C (64-bit) or 0x30 (32-bit)
                if ($class -eq 2) {
                    $shoff = Read-U64 ($idx + 0x28)
                    $shentsize = Read-U16 ($idx + 0x3A)
                    $shnum = Read-U16 ($idx + 0x3C)
                } else {
                    $shoff = Read-U32 ($idx + 0x20)
                    $shentsize = Read-U16 ($idx + 0x2E)
                    $shnum = Read-U16 ($idx + 0x30)
                }
                $end = 0
                if ($shoff -gt 0 -and $shnum -gt 0 -and $shentsize -ge 40) {
                    $end = $shoff + $shnum * $shentsize
                }
                if ($end -gt 0 -and $end -lt 100MB -and ($idx + $end) -le $bytes.Length) {
                    $arch = if ($machine -eq 0x3E) { "amd64" } elseif ($machine -eq 0x03) { "i386" } else { "arm64" }
                    $outFile = Join-Path $OutDir ("agent_linux_{0}_{1:X8}" -f $arch, $idx)
                    $slice = New-Object byte[] $end
                    [Array]::Copy($bytes, $idx, $slice, 0, $end)
                    [System.IO.File]::WriteAllBytes($outFile, $slice)
                    Write-Host ("Extracted: {0} ({1} bytes, class={2}, machine=0x{3:X})" -f $outFile, $end, $class, $machine)
                    $count++
                } else {
                    Write-Host ("ELF at 0x{0:X}: bad section table shoff=0x{1:X} shnum={2}" -f $idx, $shoff, $shnum)
                }
            } catch {
                Write-Host ("ELF at 0x{0:X}: parse error {1}" -f $idx, $_.Exception.Message)
            }
        }
    }
    $idx++
}
Write-Host ("Done, extracted {0} ELF(s)" -f $count)

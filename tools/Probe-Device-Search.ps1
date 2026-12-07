# Probe-Device-Search.ps1 - probe device search APIs with real credentials
param(
    [Parameter(Mandatory = $true)][string]$AccessKey,
    [Parameter(Mandatory = $true)][string]$AccessSecret,
    [Parameter(Mandatory = $true)][string]$Action,
    [string]$Region = "cn-shanghai",
    [string]$ProductKey = "",
    [string]$DeviceName = "",
    [string]$CurrentPage = "",
    [string]$PageSize = "",
    [string]$Type = "",
    [string]$IotInstanceId = "",
    [string]$Domain = ""
)

function PercentEncode([string]$s) {
    $sb = New-Object System.Text.StringBuilder
    foreach ($b in [System.Text.Encoding]::UTF8.GetBytes($s)) {
        $c = [char]$b
        if (($c -ge 'A' -and $c -le 'Z') -or ($c -ge 'a' -and $c -le 'z') -or ($c -ge '0' -and $c -le '9') -or $c -eq '-' -or $c -eq '.' -or $c -eq '_' -or $c -eq '~') { [void]$sb.Append($c) }
        elseif ($c -eq ' ') { [void]$sb.Append('%20') }
        elseif ($c -eq '*') { [void]$sb.Append('%2A') }
        else { [void]$sb.Append('%').Append($b.ToString('X2')) }
    }
    return $sb.ToString()
}

$all = @{
    AccessKeyId = $AccessKey; Action = $Action; Format = "JSON"; RegionId = $Region
    SignatureMethod = "HMAC-SHA1"; SignatureNonce = [Guid]::NewGuid().ToString()
    SignatureVersion = "1.0"; Timestamp = [DateTime]::UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"); Version = "2018-01-20"
}
if ($ProductKey -ne "") { $all["ProductKey"] = $ProductKey }
if ($DeviceName -ne "") { $all["DeviceName"] = $DeviceName }
# GetRemoteDebugToken 等接口要求小写参数名
if ($ProductKey -ne "" -and $Action -eq "GetRemoteDebugToken") {
    $all.Remove("ProductKey") | Out-Null; $all["productKey"] = $ProductKey
    if ($DeviceName -ne "") { $all.Remove("DeviceName") | Out-Null; $all["deviceName"] = $DeviceName }
}
if ($CurrentPage -ne "") { $all["CurrentPage"] = $CurrentPage }
if ($PageSize -ne "") { $all["PageSize"] = $PageSize }
if ($Type -ne "") { $all["Type"] = $Type }
if ($IotInstanceId -ne "") { $all["IotInstanceId"] = $IotInstanceId }

$sorted = $all.GetEnumerator() | Sort-Object { $_.Key }
# 严格 ASCII 字节序排序（PowerShell 默认文化排序会排错大小写混杂的 key）
$keys = @($all.Keys)
for ($i = 1; $i -lt $keys.Count; $i++) {
    $k = $keys[$i]; $j = $i - 1
    while ($j -ge 0 -and [string]::CompareOrdinal($keys[$j], $k) -gt 0) { $keys[$j + 1] = $keys[$j]; $j-- }
    $keys[$j + 1] = $k
}
$parts = @()
foreach ($kk in $keys) { $parts += ("{0}={1}" -f (PercentEncode $kk), (PercentEncode ([string]$all[$kk]))) }
$canon = $parts -join "&"
$stringToSign = "GET&" + (PercentEncode "/") + "&" + (PercentEncode $canon)
$hmac = New-Object System.Security.Cryptography.HMACSHA1
$hmac.Key = [System.Text.Encoding]::UTF8.GetBytes($AccessSecret + "&")
$sig = [Convert]::ToBase64String($hmac.ComputeHash([System.Text.Encoding]::UTF8.GetBytes($stringToSign)))
$hostName = if ($Domain -ne "") { $Domain } else { "iot.$Region.aliyuncs.com" }
$url = "https://$hostName/?$canon&Signature=" + [Uri]::EscapeDataString($sig)

Write-Host ("Action: {0}  Host: {1}" -f $Action, $hostName)
curl.exe -sS -m 15 $url 2>&1

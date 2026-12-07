# Test-Aliyun-Rpc.ps1
# Validate the Aliyun RPC V1 signature algorithm and capture raw API response shapes.
param(
    [Parameter(Mandatory = $true)][string]$AccessKey,
    [Parameter(Mandatory = $true)][string]$AccessSecret,
    [Parameter(Mandatory = $true)][string]$Action,
    [string]$Region = "cn-shanghai",
    [string]$ProductKey = "",
    [string]$CurrentPage = "",
    [string]$PageSize = ""
)

$ErrorActionPreference = "Continue"

# RFC3986 percent encoding per Aliyun Pop RPC rules
function PercentEncode([string]$s) {
    $sb = New-Object System.Text.StringBuilder
    $bytes = [System.Text.Encoding]::UTF8.GetBytes($s)
    foreach ($b in $bytes) {
        $c = [char]$b
        if (($c -ge 'A' -and $c -le 'Z') -or ($c -ge 'a' -and $c -le 'z') -or ($c -ge '0' -and $c -le '9') -or $c -eq '-' -or $c -eq '.' -or $c -eq '_' -or $c -eq '~') {
            [void]$sb.Append($c)
        } elseif ($c -eq ' ') { [void]$sb.Append('%20') }
        elseif ($c -eq '*') { [void]$sb.Append('%2A') }
        else { [void]$sb.Append('%').Append($b.ToString('X2')) }
    }
    return $sb.ToString()
}

$endpoint = "iot.$Region.aliyuncs.com"

# 公共参数
$all = @{
    AccessKeyId      = $AccessKey
    Action           = $Action
    Format           = "JSON"
    RegionId         = $Region
    SignatureMethod  = "HMAC-SHA1"
    SignatureNonce   = [Guid]::NewGuid().ToString()
    SignatureVersion = "1.0"
    Timestamp        = [DateTime]::UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ")
    Version          = "2018-01-20"
}
if ($ProductKey -ne "") { $all["ProductKey"] = $ProductKey }
if ($CurrentPage -ne "") { $all["CurrentPage"] = $CurrentPage }
if ($PageSize -ne "") { $all["PageSize"] = $PageSize }

# 按 key 排序拼接（均需编码）；DictionaryEntry 的属性是 Key/Value
$sorted = $all.GetEnumerator() | Sort-Object { $_.Key }
$canon = ($sorted | ForEach-Object { "{0}={1}" -f (PercentEncode $_.Key), (PercentEncode $_.Value) }) -join "&"
$stringToSign = "GET&" + (PercentEncode "/") + "&" + (PercentEncode $canon)

$hmac = New-Object System.Security.Cryptography.HMACSHA1
$hmac.Key = [System.Text.Encoding]::UTF8.GetBytes($AccessSecret + "&")
$sig = [Convert]::ToBase64String($hmac.ComputeHash([System.Text.Encoding]::UTF8.GetBytes($stringToSign)))

$url = "https://$endpoint/?$canon&Signature=" + [Uri]::EscapeDataString($sig)
Write-Host ("endpoint: https://{0}/  Action={1}" -f $endpoint, $Action)

# 输出签名 URL 供 curl 复用（响应体读取在 PS5 下不稳定，统一用 curl 验证）
$url | Out-File "C:\Users\a\AppData\Local\Temp\rpc_signed_url.txt" -Encoding ascii
Write-Host ("URL saved: {0}" -f $url)

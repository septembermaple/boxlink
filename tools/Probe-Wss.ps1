# Probe-Wss.ps1
# Probe the cloud debug WebSocket: find the path and validate the handshake format.
param(
    [Parameter(Mandatory = $true)][string]$AccessKey,
    [Parameter(Mandatory = $true)][string]$AccessSecret,
    [Parameter(Mandatory = $true)][string]$ProductKey,
    [Parameter(Mandatory = $true)][string]$DeviceName,
    [string]$Region = "cn-shanghai",
    [string[]]$Paths = @("/", "/websocket", "/ws", "/debug", "/tunnel")
)

$ErrorActionPreference = "Continue"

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

# 1. 取 tenant_token（GetRemoteDebugToken 要求小写参数名）
$all = @{
    AccessKeyId = $AccessKey; Action = "GetRemoteDebugToken"; Format = "JSON"; RegionId = $Region
    SignatureMethod = "HMAC-SHA1"; SignatureNonce = [Guid]::NewGuid().ToString()
    SignatureVersion = "1.0"; Timestamp = [DateTime]::UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"); Version = "2018-01-20"
    productKey = $ProductKey; deviceName = $DeviceName
}
Write-Host ("DEBUG all.Count={0} keys={1}" -f $all.Count, (($all.Keys | ForEach-Object { $_ }) -join ","))
# 严格 ASCII 字节序排序（PowerShell Sort-Object 是文化排序，会排错大小写混杂的 key）
$keys = @($all.Keys)
for ($i = 1; $i -lt $keys.Count; $i++) {
    $k = $keys[$i]; $j = $i - 1
    while ($j -ge 0 -and [string]::CompareOrdinal($keys[$j], $k) -gt 0) { $keys[$j + 1] = $keys[$j]; $j-- }
    $keys[$j + 1] = $k
}
$parts = @()
foreach ($kk in $keys) {
    $parts += ("{0}={1}" -f (PercentEncode $kk), (PercentEncode ([string]$all[$kk])))
}
$canon = $parts -join "&"
Write-Host ("DEBUG canon: {0}" -f $canon)
$hmac = New-Object System.Security.Cryptography.HMACSHA1
$hmac.Key = [System.Text.Encoding]::UTF8.GetBytes($AccessSecret + "&")
$sts = "GET&" + (PercentEncode "/") + "&" + (PercentEncode $canon)
$sig = [Convert]::ToBase64String($hmac.ComputeHash([System.Text.Encoding]::UTF8.GetBytes($sts)))
$tokenResp = curl.exe -sS -m 15 ("https://iot.$Region.aliyuncs.com/?$canon&Signature=" + [Uri]::EscapeDataString($sig)) 2>&1
Write-Host ("token resp: {0}" -f $tokenResp)
$tenantToken = ""
try { $j = $tokenResp | ConvertFrom-Json; $tenantToken = $j.Data } catch {}
if (-not $tenantToken) { Write-Host "no tenant token, abort"; exit 1 }
Write-Host ("tenantToken: {0}" -f $tenantToken)

# 2. 逐路径探测 WSS
$clientId = [Guid]::NewGuid().ToString("N")
$ts = [DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds()
$payload = @{
    tenant_token = $tenantToken
    uuid         = $clientId
    product_key  = $ProductKey
    device_name  = $DeviceName
    service_port = 80
    service_ip   = "127.0.0.1"
    service_name = "http_localhost"
    service_type = "HTTP"
} | ConvertTo-Json -Compress
$envelope = @{
    msg_type    = 2
    service_type = 0
    payload_len = [System.Text.Encoding]::UTF8.GetByteCount($payload)
    msg_id      = [Guid]::NewGuid().ToString()
    timestamp   = $ts
    token       = "connect_token"
} | ConvertTo-Json -Compress

foreach ($p in $Paths) {
    Write-Host ("=== path '{0}' ===" -f $p)
    try {
        $ws = New-Object System.Net.WebSockets.ClientWebSocket
        $ct = [System.Threading.CancellationToken]::None
        $uri = [Uri]("wss://frontend-iotx-remote-debug.aliyun.com" + $p)
        $connTask = $ws.ConnectAsync($uri, $ct)
        if (-not $connTask.Wait(10000)) { Write-Host "[connect timeout]"; $ws.Dispose(); continue }
        Write-Host ("connect state: {0}" -f $ws.State)

        # 发送握手：信封 + \r\n\r\n + 载荷（与云端响应格式对称）
        $msg = $envelope + "`r`n`r`n" + $payload
        $bytes = [System.Text.Encoding]::UTF8.GetBytes($msg)
        $seg = New-Object System.ArraySegment[byte] (, $bytes)
        $sendTask = $ws.SendAsync($seg, [System.Net.WebSockets.WebSocketMessageType]::Text, $true, $ct)
        if (-not $sendTask.Wait(8000)) { Write-Host "[send timeout]"; $ws.Dispose(); continue }
        Write-Host "handshake sent"

        # 读响应
        $buf = New-Object byte[] 65536
        $ms = New-Object System.IO.MemoryStream
        $deadline = (Get-Date).AddSeconds(8)
        while ($ws.State -eq [System.Net.WebSockets.WebSocketState]::Open -and (Get-Date) -lt $deadline) {
            $rseg = New-Object System.ArraySegment[byte] (, $buf)
            $rTask = $ws.ReceiveAsync($rseg, $ct)
            if (-not $rTask.Wait(3000)) { break }
            $res = $rTask.Result
            if ($res.Count -gt 0) { $ms.Write($buf, 0, $res.Count) }
            if ($res.EndOfMessage) { break }
        }
        $respText = [System.Text.Encoding]::UTF8.GetString($ms.ToArray())
        Write-Host ("response ({0}B): {1}" -f $ms.Length, $respText)
        $ws.Dispose()
    } catch {
        $m = $_.Exception.Message; if ($m.Length -gt 120) { $m = $m.Substring(0, 120) }
        Write-Host ("FAIL: {0}" -f $m)
        try { if ($ws) { $ws.Dispose() } } catch {}
    }
}

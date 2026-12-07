# E2E-Agent-Real.ps1
# End-to-end test of the agent with REAL Aliyun credentials.
# Stage 1: API mode (product list, device page)
# Stage 2: tunnel mode handshake against a real online device
param(
    [Parameter(Mandatory = $true)][string]$AgentPath,
    [Parameter(Mandatory = $true)][string]$GorootDir,
    [Parameter(Mandatory = $true)][string]$AccessKey,
    [Parameter(Mandatory = $true)][string]$AccessSecret,
    [string]$ProductKey = "",
    [string]$DeviceName = "",
    [string]$Stage = "api"
)

$ErrorActionPreference = "Continue"

function Invoke-Agent([string]$label, [string]$argsLine, [int]$waitMs, [switch]$Connect3333) {
    Write-Host ("===== {0} =====" -f $label)
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $AgentPath
    $psi.Arguments = $argsLine
    $psi.UseShellExecute = $false
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.CreateNoWindow = $true
    $psi.EnvironmentVariables["GOROOT"] = $GorootDir
    $p = [System.Diagnostics.Process]::Start($psi)
    Start-Sleep -Milliseconds 1200
    if ($Connect3333) {
        try {
            $c = New-Object System.Net.Sockets.TcpClient
            $c.Connect("127.0.0.1", 3333)
            Start-Sleep -Milliseconds $waitMs
            $c.Close()
        } catch { Write-Host ("[tcp failed: {0}]" -f $_.Exception.Message) }
        Start-Sleep -Milliseconds 2500
    } else {
        Start-Sleep -Milliseconds $waitMs
    }
    if (-not $p.HasExited) { try { $p.Kill() } catch {} }
    Start-Sleep -Milliseconds 600
    $out = $p.StandardOutput.ReadToEndAsync().GetAwaiter().GetResult()
    $err = $p.StandardError.ReadToEndAsync().GetAwaiter().GetResult()
    Write-Host "--- STDOUT ---"
    Write-Host $out
    Write-Host "--- STDERR (filtered) ---"
    $err -split "`n" | Where-Object { $_ -match "token|connect|cloud|handshake|server|Start" } | ForEach-Object { Write-Host $_ }
    Write-Host ""
    return $out
}

if ($Stage -eq "api") {
    # 1. 产品列表
    $out = Invoke-Agent "QueryReceivedAuthProductList" `
        "-apiName QueryReceivedAuthProductList -domain iot.aliyuncs.com -region cn-shanghai -accessKey $AccessKey -accessSecret $AccessSecret" 6000
    # 2. 提取第一个 ProductKey
    $pk = ""
    try {
        $m = [regex]::Match($out, '\{[^{}]*"AuthProductInfo"\s*:\s*(\[.*?\])')
        if ($out -match '"ProductKey":"([^"]+)"') { $pk = $Matches[1] }
    } catch {}
    if ($pk -and -not $ProductKey) {
        Write-Host (">> detected ProductKey: {0}" -f $pk)
        Invoke-Agent "QueryDevicePage" `
            "-apiName QueryDevicePage -domain iot.aliyuncs.com -region cn-shanghai -accessKey $AccessKey -accessSecret $AccessSecret -productKey $pk -curPage 1 -pageSize 20" 8000
    } elseif ($ProductKey) {
        Invoke-Agent "QueryDevicePage" `
            "-apiName QueryDevicePage -domain iot.aliyuncs.com -region cn-shanghai -accessKey $AccessKey -accessSecret $AccessSecret -productKey $ProductKey -curPage 1 -pageSize 20" 8000
    } else {
        Write-Host ">> no ProductKey detected"
    }
}
elseif ($Stage -eq "tunnel") {
    if (-not $ProductKey -or -not $DeviceName) { Write-Host "tunnel stage needs ProductKey/DeviceName"; exit 1 }
    $ts = [DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds()
    $uuid = [Guid]::NewGuid().ToString("N")
    $token = "clientId${uuid}deviceName${DeviceName}productKey${ProductKey}timestamp${ts}"
    # HMAC-SHA1(token, secret) base64 签名（推测算法）
    $hmac = New-Object System.Security.Cryptography.HMACSHA1
    $hmac.Key = [System.Text.Encoding]::UTF8.GetBytes($AccessSecret)
    $sig = [Convert]::ToBase64String($hmac.ComputeHash([System.Text.Encoding]::UTF8.GetBytes($token)))
    Write-Host "token: $token"
    Write-Host "signature(hmac-sha1): $sig"
    Invoke-Agent "TunnelMode" `
        "-productKey $ProductKey -deviceName $DeviceName -accessKey $AccessKey -accessSecret $AccessSecret -serviceName SSH -serviceIP 127.0.0.1 -servicePort 22 -serviceType SSH -localAddr 127.0.0.1:21022 -domain iot.aliyuncs.com -region cn-shanghai -token $token -signature $sig" 6000 -Connect3333
}

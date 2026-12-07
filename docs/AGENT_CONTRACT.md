# AGENT_CONTRACT.md —— 协议契约（Go 代理逆向 + C# 原生实现）

> **2026-12-03 重大更新：原生隧道协议已完全打通并通过真实设备验证 ✓**
> BoxLink 已不再依赖 Go 代理（保留仅作备用）。隧道由 `NativeTunnelSession` 用 C# 直接实现：
> 本地 TCP → WSS 云端 → MQTT → 盒子 → 目标服务，实测通过盒子 nginx HTTP 200 全链路。

## 原生隧道协议（来源：上游 net_protocol.h + 实测验证 ✓）

### 1. 取一次性 tenant_token
`GET https://iot.{region}.aliyuncs.com/?Action=GetRemoteDebugToken&Version=2018-01-20&ProductKey=..&DeviceName=..`
→ `{"Data":"<uuid>","Code":"Success","Success":true}`，Data 即 tenant_token。
（参数名必须 PascalCase；RPC 签名按 ASCII 字节序排序——小写参数名排在所有大写之后）

### 2. WSS 连接
`wss://frontend-iotx-remote-debug.aliyun.com/`（路径就是 `/`）
（设备端 daemon 连 `backend-iotx-remote-debug.aliyun.com:443`）

### 3. 握手（TEXT 帧，一条消息 = 信封 + \r\n\r\n + 载荷）
```
信封: {"msg_type": 2,"payload_len": N,"msg_id": "<uuid>","timestamp":<ms>,"token":"connect_token"}\r\n\r\n
载荷: {"tenant_token":"<上一步>","uuid":"<32位hex>","product_key":"..","device_name":"..",
       "service_port":80,"service_ip":"127.0.0.1","service_name":"..","service_type":"HTTP"}
```
成功响应: 信封(msg_type:0, **token=会话令牌**) \r\n\r\n {"code":0,"message":"connect successfully"}
失败: code=101003 tenant token auth error / 101050 format illegal / 101699 unexpected messageType

### 4. 数据中继
- 助手→云端: **BINARY** 帧 = `{"msg_type": 22,"payload_len": N,"msg_id":..,"timestamp":..,"token":"<会话令牌>"}\r\n\r\n` + N 字节原始数据
  （22 = MSG_SERVICE_CONSUMER_RAW_PROTOCOL）
- 云端→助手: 帧头同构，msg_type=**21**（PROVIDER_RAW），载荷为设备返回字节；BINARY/TEXT 帧均可能出现
- 其他类型: 0=RESP_OK, 1=PROVIDER_CONN_REQ, 4=NEW_SESSION, 5=RELEASE_SESSION
- 错误码: 101600 签名错 / 101601 参数错 / 101602 会话上限 / 101603 会话不存在 / 101604 服务不可达 / 101606 连接断

### 5. 服务类型枚举（service_type 数字版）
SSH=1, HTTP=2, RDP=3, FTP=4, OPENAPI=5, TELNET=6；帧头格式见 `MSG_HEAD_FMT`（C 版无 service_type 字段，Go 版加了，云端两者都接受）

### 6. 全局设备搜索（与原软件一致 ✓ 实测）
`QueryDevicePage` **不带 ProductKey** + `DeviceName=<关键字>` → 服务端跨产品模糊搜索
（实测搜 "wenli" 精确返回 sx-wenli-school-new/sx-wenli-school 两台 IotEdge 网关）

## 消息类型常量（上游 net_protocol.h RemoteTerminalMsgType）

| 值 | 含义 |
|---|---|
| 0 | MSG_RESP_OK |
| 1 | 服务提供者（设备端）握手 |
| 2 | 服务消费者（助手端）握手 |
| 21 | 服务提供者原始协议数据（下行） |
| 22 | 服务消费者原始协议数据（上行） |
| 4 | 新增 session |
| 5 | 释放 session |

---

# 以下为 Go 代理逆向契约（备用路径，保留参考） + 联调结论

> **2026-12-02 联调更新**：真实凭据联调发现，本机（装有深信服 aTrust/ECA + 本地代理 127.0.0.1:7897）环境下
> Go 代理的所有 HTTP(80) 请求都会被拦截（TCP 可建立但响应体丢失，`Client.Timeout exceeded while awaiting headers`），
> 而 HTTPS(443)/TLS 流量正常（WSS 握手可通），curl/C#/.NET 亦正常。
> 因此 **BoxLink 的 API 层已改为 C# 原生 HTTPS 实现（AliyunRpcClient）**，代理仅保留隧道职责。
> 该环境下原版 Remote Access Assistant 的 API 调用（同为 Go HTTP）预计也会同样失败。

## C# 原生 API 层（已用真实凭据验证 ✓）

- 签名：Pop RPC V1，HMAC-SHA1(secret+"&")，RFC3986 编码，端点 `https://iot.{region}.aliyuncs.com/`
- `QueryProductList`（自己产品）：`Data.List.ProductInfo[]`，顶层 `Data.Total/PageCount`（本账号 325 产品）
- `QueryReceivedAuthProductList`（被授权产品）：`Data.AuthProductInfo[]`（作为自己产品为空时的回退）
- `QueryDevicePage`：顶层 `Total/Page/PageCount/PageSize`，`Data.SimpleDeviceInfo[]`
  （字段 Status=ONLINE/OFFLINE/UNACTIVE、LastOnlineTime、DeviceName、ProductKey、IotId、NodeType）
- `EnableDeviceRemoteDebug` / `DisableDeviceRemoteDebug`：ProductKey+DeviceName，Success 判定
- 注意：网关对业务错误也返回 HTTP 404/400 + JSON 体，必须读体解析而非只看状态码

## 真实凭据联调结论（2026-12-02）

| 项 | 结果 |
|---|---|
| AK 鉴权/签名算法 | ✓ 验证通过（325 个产品成功拉取） |
| BoxLink --probe | ✓ exit 0，产品列表完整 |
| 单文件版发布+probe | ✓ |
| 代理 API 模式（Go HTTP） | ✗ 本机被环境拦截（换域名/加代理 env/换路径均无效） |
| 代理隧道模式 | 云端 WSS 443 可达；但流程卡在 `fetch token start..`（其内部 HTTP 调用被拦截） |
| 隧道完整链路 | 需在无拦截环境 + 在线的物联网盒子上验证（本机现有设备均离线） |

> 安全提示：该 AK 具 AliyunIOTFullAccess 权限且已在聊天中明文传输，建议联调完成后到 RAM 控制台轮换。

---

# 以下为原始逆向契约（仍然有效，供隧道层参考）

> 本文档是 BoxLink 编码的**唯一事实来源**。所有结论均通过运行时探测实测确认（见 tools\Probe-*.ps1），
> 探测对象：从 Remote Access Assistant.exe 提取的 agent_x64_014F9043.exe（windows/amd64, Go 1.x, MinGW Qt 主程序内嵌）。

## 1. 二进制资产

| 文件 | 架构 | 大小 | 来源偏移 |
|---|---|---|---|
| agent_x64_014F9043.exe | x64 | 10,684,416 B | 主 exe 0x14F9043 |
| agent_x86_0318E53F.exe | x86 | 9,438,208 B | 主 exe 0x318E53F |
| lib\time\zoneinfo.zip | 时区数据 | 366,113 B | 主程序目录 lib\time\ |

**必须设置环境变量 `GOROOT=<agent所在目录>`**，且该目录下有 `lib\time\zoneinfo.zip`，
否则 SDK 签名时 panic（`GetTimeInFormatISO8601` 加载时区失败）。

## 2. flag 包注册的参数（仅 2 个）

```
-token      string  格式: clientId{uuid}deviceName{dn}productKey{pk}timestamp{毫秒时间戳}
                    校验正则: ^clientId([a-zA-Z0-9_\-]+)deviceName([a-zA-Z0-9_\-]+)productKey([a-zA-Z0-9_\-]+)timestamp([0-9]+)$
                    缺失时: stdout 打印 "token must be set"，exit 1
-signature  string  "signature of token"，语义未完全确认（见 §6 未决项）
```

## 3. 手动解析的参数（剥离后不进 flag.Parse，所以不报 unknown flag）

实测全部生效：
`-productKey -deviceName -domain -region -accessKey -accessSecret -serviceName -serviceIP -serviceType -servicePort -localAddr`
以及 API 模式的 `-apiName -apiVersion -pageSize -curPage -tagKey -tagValue`。
（传未知 flag 如 `-zzz` 会报 `flag provided but not defined` 并 exit 2。）

## 4. API 模式（短命进程，打印 JSON 后自行退出）

```
agent.exe -apiName <API名> -domain iot.aliyuncs.com -region cn-shanghai \
          -accessKey <AK> -accessSecret <SK> [-pageSize N] [-curPage N] [-tagKey K] [-tagValue V] [-productKey PK]
```

**必须传 `-domain iot.aliyuncs.com`**（默认域名 iot.cn-shanghai.com 已无法解析）。

stdout 输出（可能先有 error 行，最后一行 JSON 为信封）：
- 错误时先打印：`error occured: %v  SDK.ServerError\nErrorCode: ...\nMessage: ...`
- `QueryDevicePage` → `{"PageCount":N,"PageSize":N,"Page":N,"Total":N,"Success":bool,"Data":{"SimpleDeviceInfo":[...]},"RequestId":"..."}`
- `QueryReceivedAuthProductList` → `{"AuthProductInfo":[...]}`（空结果为 `{"AuthProductInfo":null}`）
- 实测（假 AK）已确认请求真实到达阿里云（返回 InvalidAccessKeyId.NotFound + 真实 RequestId）

## 5. 隧道模式（长命进程）

```
agent.exe -productKey PK -deviceName DN -accessKey AK -accessSecret SK \
          -serviceName SSH -serviceIP 127.0.0.1 -servicePort 22 -serviceType SSH \
          -localAddr 127.0.0.1:12022 \
          -token clientId{uuid}deviceName{dn}productKey{pk}timestamp{ts} \
          -signature <sig> -domain iot.aliyuncs.com
+ env GOROOT=<agent目录>
```

行为时序（实测日志）：
1. stdout 打印 `start local server :<localAddr端口>`，开始本地 TCP 监听
2. **首个本地 TCP 客户端连入时**才触发隧道建立（惰性连接）：
   `fetch token start..` → 调 OpenAPI `GetRemoteDebugToken`(Version=2018-01-20, 用 -accessKey/-accessSecret 签名)
   → `StartDeviceDebug` → `connect cloud start..`（WSS 连 frontend-iotx-remote-debug.aliyun.com）
   → `handshake start..` → 握手帧（JSON 信封+载荷）→ 成功后双向转发（local->cloud / cloud->ssh）
3. 握手失败示例：`handshake with cloud failed code=101003 msg=tenant token auth error`（进程存活但隧道不可用）
4. 详细日志全部走 **stderr**，stdout 保留给状态行

握手帧结构（实测 dump）：
- 信封：`{"msg_type":2,"service_type":0,"payload_len":185,"msg_id":"<uuid>","timestamp":<ts>,"token":"connect_token"}`
- 载荷：`{"tenant_token":"<GetRemoteDebugToken返回>","uuid":"...","product_key":"...","device_name":"...","service_port":22,"service_ip":"127.0.0.1","service_name":"ssh_local","service_type":"SSH"}`
- 默认值（未传对应参数时）：ServiceType=SSH、ServiceIP=127.0.0.1、ServicePort=22、ServiceName=ssh_local

## 6. serviceType 语义（来自上游 README，权威）

支持 SSH/SFTP/TELNET/HTTP/RDP/FTP/ADB 等；默认端口：SSH=22、SFTP=22、TELNET=23、HTTP=80、RDP=3389、FTP=21、ADB=5555。
serviceIP 可指向网关同网段的其他内网设备（如 192.168.1.138）。

## 7. 未决项（真实 AK 联调时确认）

1. `-signature` 的计算方式：推测 HMAC-SHA1(token, accessSecret)；若云端校验失败需调整（不影响 token 获取路径，agent 自身会用 AK 调 GetRemoteDebugToken 获取 tenant_token）
2. EnableDeviceRemoteDebug / DisableDeviceRemoteDebug 经 API 模式的 stdout 信封字段
3. QueryDeviceListByAuthProduct 的入参名与响应信封
4. 隧道成功后的 stdout 附加行（预期 `handshake done ....`）

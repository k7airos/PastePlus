# PastePlus 中继服务器

[English](#english)

在 PastePlus 的界面里，你自己架的叫「自己的服务器」；下面说的「准入码」，界面上叫「邀请码」。自己架的一直免费，功能和官方的一样。

两台电脑不在同一个网络、也没装 Tailscale 这类工具时，PastePlus 可以经过一台中继服务器同步。这里就是中继的全部代码，一个独立的 Go 程序，不需要数据库，你可以架在自己的服务器上。

- **它看不到内容。** 加密在两台电脑之间完成（端到端加密），中继手里没有任何钥匙，只看到密文、大小和时间。
- **它不保存内容。** 对方不在线就不转发，硬盘上只有准入码的哈希和每个准入码用了多少流量。
- **大文件撑不爆内存。** 每份传输只占固定大小的缓冲，和文件多大没有关系；对方收得慢，发的一方就自动停下来等。
- **能直接连上时不经过它。** 两台电脑一旦能直连，会自动换过去。

## 架一台

需要：一台有公网地址的 Linux 服务器（最低 1 核、512 MB 内存），装好 Docker；一个解析到它的域名；防火墙放行 443 端口。证书会自动申请和续期。

```bash
git clone https://github.com/k7airos/PastePlus.git
cd PastePlus/relay
cp .env.example .env      # 填上域名和准入码
docker compose up -d --build
curl https://你的域名/healthz   # 看到 ok 就好了，第一次要等几秒申请证书
```

然后在任意一台电脑上打开「PastePlus → 设置 → 同步 → 更多 → 用自己的服务器」，填上域名和准入码。其他开着的电脑会自动跟上；原来用早早集市的，也是在这里直接换。

要添加不在同一个网络的新电脑：在已有的电脑上点「添加设备 → 生成连接码」，在新电脑上点「加入已有的设备」，把连接码整段粘贴进去。它自己会带上服务器的地址，不用另外填准入码。

> 服务器在中国大陆的，域名一般需要先备案，443 端口才能访问。

## 给多个人用

每人一个准入码，可以分别限流量、设到期日，随时停用：

```bash
# .env 里不填 RELAY_CODE，改填 RELAY_CODES=/data/codes.json
docker compose run --rm relay code -file /data/codes.json -name zhang -daily-mb 200 -monthly-mb 3072 -days 90
docker compose up -d
```

| 选项 | 意思 |
| --- | --- |
| `-days 90` | 有效 90 天，**从第一次使用开始算**，提前发出去也不亏 |
| `-until 2027-03-01` | 或者写一个固定的日期，当天仍可用 |
| `-count 50` | 一次生成 50 个，一行一个 |
| `-daily-mb`、`-monthly-mb`、`-devices` | 单独给它定流量和台数，不写就用服务器的默认值 |
| `-disable 准入码` | 停用一个 |

准入码只显示一次，名单里只存它的哈希。名单改了以后 10 秒内生效，不用重启；停用或到期的会立刻断开。名单格式：

```json
{ "codes": [ { "name": "zhang", "hash": "…", "dailyMB": 200, "monthlyMB": 3072, "rateKBps": 2048, "devices": 8, "days": 90, "disabled": false } ] }
```

每个准入码每天、每月用了多少，记在 `/data/usage.json`。

**续费和换一张是两回事。** 在 PastePlus 里填新码时要选：

- **续费**：新码的天数接在现在这个后面，用着旧码的人不用动，也接着用。只能拿没有用过的码来续。
- **换一张**：只有自己的电脑换过去，原来那个不变，天数也不会少。和朋友合用一个、自己又另要一个时选它。

试用不用选，没用完的天数直接接上。

### 让自己的店铺生成、查询和停用

在 `.env` 里填 `RELAY_ADMIN_KEY`（至少 32 个字符，可以用 `openssl rand -hex 32` 生成），店铺就能通过 HTTPS 操作名单，不用登录服务器：

```bash
curl https://relay.example.com/v1/admin/codes -H "Authorization: Bearer $KEY" -d '{"name":"year","days":365,"count":50}'
curl https://relay.example.com/v1/admin/codes/disable -H "Authorization: Bearer $KEY" -d '{"codes":["XXXXX-XXXXX-XXXXX-XXXXX"]}'
curl https://relay.example.com/v1/admin/codes/status -H "Authorization: Bearer $KEY" -d '{"codes":["XXXXX-XXXXX-XXXXX-XXXXX"]}'
```

- 第一条返回 `{"codes":[…]}`，一次最多 500 个，名字后面自动编号。
- 第二条返回 `{"results":["off"]}`，正在用的马上断开；名单里没有的是 `unknown`。重复停用不会出错，没连上时放心重试。
- 第三条查有没有用过，一次最多 500 个，返回 `{"results":["unused"]}`，和请求里的一一对应。只是看一眼，不会开始计时，也不影响正在用的人：
  - `used`：用过，拿来续费也算。以后到期、停用了也还是 `used`。
  - `unused`：在名单里，从没用过。没用过就停用的也是。
  - `unknown`：名单里没有，或者没有记录可看：不限天数的、写了固定到期日的，用了也不留记录。
- 只给没用过的退款时，查到 `unused` 后先停用，再查一次，还是 `unused` 才退。这样查完到停用之间刚好有人用了，也看得出来。
- 用没用过记在 `/data/usage.json` 里。这个文件丢了，或者换回了旧备份，用过的会变成 `unused`，要和名单一起备份。
- 这把钥匙只能做这三件事，看不到谁在用、用了多少、用到哪天。不填就没有这三个地址。
- 店铺的地址固定的话，再填上 `RELAY_ADMIN_FROM`，例如 `203.0.113.7`，也可以写一段，用逗号分开。其他地方来的一律看到 404，钥匙泄露了也用不了。
- 停用时只拿走这个码没用完的天数：后面续的码往前挪；停用的是最后一个，就回到前一个还没用完的码。

## 限制

在 `.env` 里改，改完运行 `docker compose up -d`。

| 设置 | 默认 | 意思 |
| --- | --- | --- |
| `RELAY_DAILY_MB` | 1024 | 每个准入码每天的流量，用完后只传文字，大内容要等第二天。0 不限 |
| `RELAY_MONTHLY_MB` | 0 | 每个准入码每个自然月的流量，用完后同上，等下个月。0 不限 |
| `RELAY_SERVER_MONTHLY_GB` | 0 | **整台服务器**每个计费周期的流量，见下一节。0 不限 |
| `RELAY_SERVER_MONTHLY_DAY` | 1 | 服务商每月几号重新计算流量，1 到 28 |
| `RELAY_NAME` | 空 | 给它起的名字，设备上会显示 |
| `RELAY_RATE_KBPS` | 2048 | 每个准入码传大内容的速度，单位 KB/s。0 不限 |
| `RELAY_DEVICES` | 8 | 每个准入码同时在线的设备 |
| `RELAY_AUTO_MB` | 10 | 超过这个大小先询问再传 |
| `RELAY_TRANSFER_MB` | 100 | 单次复制最大多少 |
| `RELAY_BANDWIDTH_MBPS` | 0 | 这台服务器传大内容的总带宽，单位 Mbps。0 不限 |
| `RELAY_MEMORY` | 256m | 容器的内存上限，能接多少设备由它决定 |

中继看不懂内容，所以「单次最大多少」由 PastePlus 自己遵守；改过的客户端绕得开这一条，绕不开每日流量、速度和同时传几份。

流量按线路上真实收发的字节算，心跳、空消息和很碎的小消息都算在内。额度用完后，文字还能再用额度的一成（至少 16 MB），平常打字复制远远用不完；连这些也用完了，这个准入码就要等到额度恢复。

同一个来源地址最多同时 128 条连接，一分钟最多新开 256 条，登录失败 20 次后 10 分钟内不再理它。很多人从同一个出口上网时，用 `-per-address` 加大。

## 别用超每月流量

云服务器多半按月给流量，用完就停机或者加钱。把 `RELAY_SERVER_MONTHLY_GB` 设成套餐的九成左右，中继会自己停在前面：

- **按进出加起来算。** 转发 1 GB 文件，收进来 1 GB、发出去 1 GB，一共记 2 GB 多一点，加密、协议和网络包头的开销也算在内。只对发出去的流量收费的服务商，可以把数字翻倍。
- **用到 95%**：对所有人停掉图片和文件，只传文字。
- **用到 100%**：断开所有设备，界面上写明「下个月自动恢复」。设备大约每半小时才再来问一次，几乎不耗流量。
- 免费试用（`RELAY_TRIAL_DAYS`）同时最多 100 份、一天最多新开 30 份，用 `RELAY_TRIALS_MAX` 和 `RELAY_TRIALS_PER_DAY` 改。到期、换成买来的码，或者 3 天没有人用，名额就空出来。
- 免费试用加起来最多用掉这里的 30%：快用完时试用的人只传文字，用完后断开试用的，到计费日恢复，买了码的不受影响。
- 用量记在 `/data/usage.json`，每分钟存一次，重启不会清零。
- 它只数中继自己的流量。同一台服务器上还有别的程序时，要给它们留出余量。

## 内存和容量

启动时按内存上限算好最多接多少，日志第一行会写出来。真实占用到 70% 就不再开始新的大内容，80% 不接新连接，90% 断开一部分大内容（电脑会自动续传）。

在 1 核的容器里实测，全程带 HTTPS：

| 内存上限 | 最多连接 | 大约多少台设备同时在线 | 最多同时传几份大内容 |
| --- | --- | --- | --- |
| 256 MB | 2,621 | 1,300 | 42 |
| 512 MB | 5,242 | 2,600 | 84 |
| 2 GB | 20,971 | 10,000 | 338 |

- 512 MB 下开满 84 份大内容、对方全都不收，1,600 台设备同时猛灌：最高 213 MB。256 MB 下同样猛灌：最高 108 MB。
- 先不够用的几乎总是带宽，不是内存或处理器。
- 上面 2 GB 那一行是按同样的算法推出来的，没有带 HTTPS 实测。

## 看它好不好

日志每分钟一行总数：在线几台、内存、流量、试用和付费各多少份。拒绝过谁的话再多一行，只有原因和次数，例如 `refused signin:access=3 session:quota=1`，不写地址、设备和准入码。

| 前半段 | 什么时候 |
| --- | --- |
| `connect` | 还没登录就挡住：`crowded` 同一来源连接太多，`blocked` 猜错太多次，`full` 总连接数满了，`memory` 内存紧张 |
| `signin` `redeem` `trial` `meet` | 登录、填卡号、领试用、用连接码加入：`access` 不对或停用，`expired` 到期，`devices` 台数满了，`full` 名额满了，`invite` 连接码不对 |
| `open` `session` `drop` `invite` | 请求接通、传到一半、被请下线、登记连接码：`quota` 今天的流量用完，`month` 这个月的用完，`closed` 整台服务器的用完，`offline` 对方不在 |
| `shop` `guess` | 店铺接口被拒；`guess` 是有来源猜满了次数，刚刚被挡住 |

把 `RELAY_ALERT_WEBHOOK` 填成飞书群机器人的地址，下面这些会发到群里，同一件事隔一阵子才再说一次：有人反复试卡号、最近一小时的流量是平均的 3 倍以上、整台服务器的流量用到 80%、内存紧张、试用名额快满或今天的发完了。机器人的安全设置选「自定义关键词」，填「提醒」。没填的话只写进日志。

服务器断网或停机时，它自己发不出消息。要在另一台机器上定时看 `GET /healthz`。

## 不用 Docker

需要 Go 1.27 以上。`go build -o pasteplus-relay .`，然后：

```bash
./pasteplus-relay -host relay.example.com -code 至少12个字符 -listen :443 -auto-tls ./certificates
```

已经有证书的，用 `-tls-cert` 和 `-tls-key` 代替 `-auto-tls`，续期后会自动换上新的，这时端口也可以不是 443。`./pasteplus-relay -h` 列出全部选项，每一项都能用环境变量设置。

不建议在前面再加 Nginx、Caddy 这类反向代理：它们为每条连接占的内存不归中继管，压测时先被撑爆的就是它们。一定要加的话，给代理也设好内存和连接数上限，并打开 `-trust-proxy`。

## 接口

| 地址 | 用途 |
| --- | --- |
| `GET /healthz` | 活着就返回 `ok` |
| `GET /v1/control` | WebSocket，登录、谁在线、请求接通 |
| `GET /v1/session` | WebSocket，凭一次性口令进来，和对方接在一起 |
| `POST /v1/admin/codes`、`…/disable`、`…/status` | 店铺生成、停用准入码，查有没有用过，设了 `RELAY_ADMIN_KEY` 才有 |

细节见[同步设计文档](../docs/superpowers/specs/2026-12-23-cross-device-sync-design.md)的「自有中继」一节。

`Scripts/test-relay.sh` 会编译中继，让 macOS 和 Windows 两端的同步核心经过它真实互传。压测工具在 `loadtest/`，只对自己的服务器用。

---

## English

A small standalone server that lets PastePlus sync between computers that can't reach each other directly. One Go binary, no database.

- **It can't read anything.** Encryption is end-to-end between your computers. The relay only sees ciphertext, sizes and timing.
- **It stores no content.** Only hashes of access codes and traffic totals are kept on disk.
- **Large files can't exhaust its memory.** Each transfer uses a fixed buffer whatever the file size, and a slow receiver simply pauses the sender.
- **It's a fallback.** Computers switch to a direct connection as soon as one works.

You need a Linux server with a public address, Docker, a domain pointing to it, and port 443 open. Certificates are obtained and renewed automatically.

```bash
cd PastePlus/relay
cp .env.example .env      # set your domain and an access code
docker compose up -d --build
```

Then open PastePlus → Settings → Sync → More → Use Your Own Server on one computer, and enter the domain and access code. You can switch from Z-Market here too. Your other computers follow automatically. To add a computer on another network, click Add Device, then Get a Code, and paste the whole code on the new computer.

To serve several people, leave `RELAY_CODE` empty, set `RELAY_CODES=/data/codes.json`, and create one code per person with `docker compose run --rm relay code -file /data/codes.json -name NAME`. `-days` counts from the first use, `-count` creates several at once and `-disable CODE` turns one off. Quotas, speed and device count can be set per code. Changes apply within 10 seconds. If you set `RELAY_ADMIN_KEY`, your own shop can create codes, turn them off and check whether they have been used over HTTPS, as in the `curl` examples above. The check changes nothing and answers `used`, `unused` or `unknown` (not listed, or a code without `-days`, whose first use is not recorded). To refund unused codes only, turn the code off and check again before paying back. Set `RELAY_ADMIN_FROM` to your shop's address as well, and everyone else gets 404. The tables above list all limits and measured capacity.

If your provider limits monthly traffic, set `RELAY_SERVER_MONTHLY_GB` to about 90% of your plan. Traffic in and out is added together. At 95% only text gets through, at 100% everyone is disconnected until the billing day set by `RELAY_SERVER_MONTHLY_DAY`. `RELAY_MONTHLY_MB` limits each code per calendar month. Traffic is counted as bytes on the wire, pings included. Once a code's quota is used up, text may use another 10% (at least 16 MB). If you offer free trials with `RELAY_TRIAL_DAYS`, at most 100 are in use at the same time and 30 start per day; change that with `RELAY_TRIALS_MAX` and `RELAY_TRIALS_PER_DAY`. A trial that ends, turns into a paid code or sits unused for 3 days makes room for the next one.

When someone enters a new code in PastePlus, they choose Renew or Switch. Renew adds the days to the current code, so everyone sharing it keeps going, and only takes a code nobody has used yet. Switch moves their own computers and leaves the old code as it is.

In PastePlus, the access code is called an invite code.

Avoid putting another reverse proxy in front: its memory isn't covered by the relay's limits.

Once a minute the log gets one line of totals and, if anyone was turned away, one more line such as `refused signin:access=3 session:quota=1`: reasons and counts only, never addresses, devices or codes. Set `RELAY_ALERT_WEBHOOK` to a Feishu or Lark group bot to be told about code guessing, unusual traffic, tight memory and trials running out (messages are in Chinese and always contain “提醒”, which you can use as the bot's keyword). A server that is down can't send anything, so check `GET /healthz` from another machine.

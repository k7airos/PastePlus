# Windows 版开发交接

给接手 Windows 版开发的人（或 agent）看：与 mac 的差异、接下来做什么、在 Windows 上踩过的坑。
环境安装、编译发布、验证清单见 [README.md](README.md)；界面设计规范见 [DESIGN.md](DESIGN.md)；与 mac 的对齐情况见 [PARITY.md](PARITY.md)。

**完成一个阶段就更新“后续计划”；踩到新坑就补进“踩过的坑”。**

---

## 1. 与 mac 的差异

- 删除确认框按用户要求放在面板内（与 mac 0.18.12 一致），未使用 DESIGN 第 8 节原先的 `ContentDialog`；确认按钮写「删除」，条数显示在说明里。设置里的「清空历史」等高危确认双端均已统一改用窗口内非模态确认框（Windows 为 `PanelConfirmationView`，mac 为 `PanelConfirmationDialog`）。
- 「发送反馈」不能像 mac 用 Mail 自动附带日志：mailto 不支持附件，改为同时打开日志文件夹，由用户拖入。
- 托盘面板 360×440（与 mac 菜单栏面板同宽）；左右键在文本 / 收藏 / 待办 / 二维码标签里仍切换标签（Windows 已有习惯），图片网格里移动选择。
- 钉图反馈提示：mac 在钉图窗口内显示轻量自动消失 HUD 胶囊，Windows 沿用系统通知（`Notifier`），同时钉图菜单额外保留与 Windows 历史卡片一致的「加入拼图」入口，且新建收藏夹浮层通过临时放开 `SetWindowRgn` 客户区并包一层纯色半透明底板显示（不在 `TransparentBackdrop` 上使用 `RoundedShadow`）。
- HDR 抓帧判断「画面里有没有 HDR 高光」：mac 以 Display P3 抓浮点帧、按最大分量判断，没有高光就用 Quartz 原始像素；Windows 抓的是 scRGB（sRGB 原色，P3 饱和色单个通道就会超过 SDR 白），按 Rec. 709 亮度判断，没有高光时用拐点 1.0 从 scRGB 原样还原，不回落 GDI（开着 HDR 时 GDI 抓帧的色彩未验证）。阈值与面积门槛两端一致（亮度 > 1.01 倍 SDR 白、至少占整帧 0.1%）。
- 晾衣架重开与收藏夹拖拽：重新呼出晾衣架且搜索框非空时，Windows 会自动展开悬浮工具条（因 Windows 收起胶囊不含搜索框，与 `CanCollapseToolbar` 一致，区别于 macOS 始终展示 `PanelSearchField`）；从晾衣架收藏夹弹窗（`FolderGridWindow`）拖出卡片时，弹窗通过 `WS_EX_LAYERED | WS_EX_TRANSPARENT`（`LWA_ALPHA = 64`）变淡并点击穿透。
- 跨设备同步（协议、规则与文案和 mac 相同，见设计文档 `docs/superpowers/specs/2026-12-23-cross-device-sync-design.md`）：
  - 密钥存成 DPAPI 加密的文件 `Sync/sync-secrets.bin`，不用凭据管理器（一条最多 2560 字节，放不下要保留 30 天的旧钥匙）。
  - 是不是本人在这台电脑上复制：看写剪贴板的进程是否在前台、有键盘焦点或刚离开前台，以及是否正按着 Ctrl / 鼠标键；远程桌面、虚拟机、共用键鼠、手机互联的程序在后台写入的不算（名单在 `ClipboardActivity`）。
  - 收到的文件带「来自互联网」标记；Mac 发来的符号链接不还原；发送时跳过 `Thumbs.db` / `desktop.ini`。
  - 尊重应用写的 `CanUploadToCloudClipboard = 0`，不发送。
  - 设置页里复制版本号、邮箱、Agent 配置用的是系统剪贴板接口，会和普通复制一样入库并发送；mac 不发送。
  - 系统只通知局域网里新出现的名字，不通知谁离开了，所以每次停留在寻找界面都会重新核对。
  - 中继服务器（分支 `feat/sync-relay`，2026-12-26）：引擎在 macOS 上用真实中继和 mac 版互通过；设置卡片、核对数字卡片、加入表单只在 macOS 上编译通过，**Windows 实机未验证**。需要看：五种主题下的样子、编辑时设备上下线会不会打断输入、准入码能否存进 DPAPI 文件并在重启后还在、系统代理下能否连上中继。界面文案改过以后还要看：图标字形（E719）能否显示、设备连线中间的服务器图标位置对不对、流量进度条的颜色、限速时的变色和小卡片第五行、断网后「没有网络」能否出现（`GetIsNetworkAvailable` 会把虚拟网卡也算上）、「安全与隐私」和「搭建方法」的链接按钮。
  - 试用、上网卡、连接码和补收（分支 `feat/sync-hosted`，2026-12-27）：文案和步骤与 mac 相同，核心和 mac 版互通过，界面只在 macOS 上编译通过，**Windows 实机未验证**。官方地址和买卡的网页写在 `SyncMarket.OfficialAddress`、`SyncMarket.ShopPage`。需要看：
    - 早早集市那一行两个按钮在最小窗口宽度和英文下放不放得下，点「免费试用」「开通」时按钮上的圈是否居中、宽度变不变。
    - 连线中间的早早集市图标 `SyncMarketStop`：光标移上去、点开时变色放大是否顺畅，正在连接时外圈转动是否居中，全部直接连上时有没有和「添加电脑」对齐，点开后换到填卡号那一页时卡片大小变不变、两个按钮是否一样宽、三列数字在英文下放不放得下。
    - 上网卡的票（`SyncTicket`）：开通、续费后是不是一行一行打出来、中间停两下；弹出卡片会不会把刚走出来的纸裁掉；四条撕条的虚线、缺口和锯齿在 125%、150% 缩放下齐不齐；复制卡号后空位那条翘起来再放回去；正在添加电脑时只在图标下面露出一小截；关掉系统动画后直接出现。CI 会截图 `31-sync-ticket`。
    - 已经在用买来的卡时，填卡号那一页的标题换成两段选择「续费 / 换一张」：英文下和右边的「Buy a Pass」会不会挤在一起，切换时说明跟着变、卡片高度不变。加入表单里也有这一行。
    - 剪贴板上有上网卡卡号或连接码时，打开输入框是否已经填好。
    - 填码时设备上下线、服务器重试会不会打断输入（填写区是单独的一块，只跟着「正在填哪个」重建）。
    - 「添加设备」卡片里的连接码能否选中、复制，自己的服务器那种长的会不会折行；窗口过了 5 分钟后，连接码是否还留在上面，点「取消」是否作废。
    - 另一台合盖一段时间再打开：历史里按当时的时间补上，剪贴板不被旧内容盖掉，角落只提示一次。
  - 流量用完停在半路、恢复后接着传（分支 `feat/sync-beta2`，2026-12-28）：核心在 macOS 上和 mac 版互通过，**Windows 实机未验证**。需要看：角落提示的时钟图标（E823，mac 是沙漏）能否显示；历史里锁着的卡片写「等待继续」、圆环变淡；发送方卡片上的「等流量恢复」放不放得下；重启电脑后能否接着传。
  - Tailscale 换到同一 Wi-Fi（分支 `feat/sync-relay`，2026-12-26）：在 macOS 上用本机回环测过，和 mac 版也互通过，**两台真电脑之间未验证**。需要看：都连着 Tailscale 时，把一台带回同一个 Wi-Fi，设备列表是否在十几秒内从 Tailscale 变成同一 Wi-Fi；关掉 Wi-Fi 后能否退回 Tailscale；访客网络下会不会来回换。
  - 手动输入地址单独成一张卡片（mac 在设备列表里），设备上下线时不会打断输入。角落卡片没有阴影。
  - 没传完的内容在托盘列表里是两行字（名称、来源），mac 只有一行名称，来源在提示文字里；和两边各自的普通条目一致。
- 待办与二维码在 Windows 上是带系统标题栏的独立窗口（mac 是无边框抽屉）；边缘滑出的无标题栏外壳留给后续单独的改动。
- 长图分页仍是不带预览的对话框（比例改为下拉）；mac 的实时切分线工作台留给后续单独的改动。
- 截图里的鼠标指针（GitHub #22，mac 暂无）：冻结的画面始终不含指针，按下快捷键时记下指针和位置，把「画上指针后的那一小块像素」单独存着（`CursorPatch`），开关只换这一块，所以反色的文本光标也对。设置存在 `screenshotStyle.showsCursor`。
  - 系统指针按所在屏幕的缩放重新载入（`CursorBaseSize` × DPI）；应用自带的指针按它自己的尺寸画。
  - 只画在热点所在的屏幕上，跨到相邻屏幕的那部分不画；吸附被遮挡窗口时补丁仍按屏幕原像素合成；长截图和录屏不受影响。
- 长截图拼接（GitHub #23）：算法在 `ScrollingCapture.cs`，与 mac 的 `ScrollingCaptureAligner.swift` 逐步对应，阈值相同。`ScrollingCaptureTests` 里的对照表两端各有一份，改一边必须同时改另一边。
- 「打开设置」快捷键：设置窗口在最前时再按一次是关闭窗口（mac 是隐藏，下次回到原来那一页）。截图选区进行中按下不响应（mac 是录制 / 导出中不响应）。
- 隐藏托盘图标：快捷键被别的程序占用、注册失败时图标照常显示（不改设置）。图标隐藏时，系统通知走 `AppNotificationManager` 不受影响，只有它注册失败退回托盘气泡时会临时加回图标，气泡结束后移除。
  - 仍能进入的入口：再次启动 PastePlus 打开历史面板（工具栏有设置按钮）、`--settings`、快捷键；通用页出现「退出」按钮；更新提示改为指向「设置 › 关于与支持」；穿透贴图用快捷键或按住 Ctrl+Alt 右键取消。
  - 缺口：「恢复最近关闭的贴图」只在托盘菜单、托盘面板和已打开贴图的右键菜单里，没有打开中的贴图且图标隐藏时够不到（mac 同样只在菜单栏和贴图菜单）；「清除剪贴板格式」只能改用「粘贴为纯文本」快捷键。
- 「快速操作」在 Windows 上改叫「自定义快捷键」（搜旧名仍能找到，代码类型名和 JSON 键不变）。
- 以上几项（分支 `cindy/calm-archimedes`，2026-12-25，未打包）在 macOS 上单测与全方案编译通过，**Windows 实机未验证**。需要看：
  - 指针在 100% / 150% / 200% 缩放与多屏下的大小和位置（箭头、文本光标、手形、应用自定义指针），以及开 HDR 的屏幕。
  - 开关指针后马赛克、取色、复制、保存、贴图、OCR、截图记忆（`,` `.`）看到的画面一致。
  - 隐藏图标后：重启、资源管理器重启、快捷键被别的程序占用、清掉快捷键。
  - 「打开设置」快捷键能把最小化或被挡住的设置窗口带到最前，再按一次关闭。
  - `ui-snapshots.ps1` 的 `pointer-and-settings` 步骤尚未在云端跑过。


## 2. 后续计划

用户最新顺序（2026-11-10）：移除详细信息 → x64 支持 → 0.3.0 只做托盘多标签 → 截图及后续版本 → 最后待办与二维码。

后续各阶段按 2026-11-14 的 x64 打包标准验收，不再依赖本机虚拟机；下列已完成阶段的运行验证是历史记录。

本次优先项：晾衣架连续 Tab 闪退修复已随 0.10.2 发布（x64 打包、安装启动与连续 Tab 回归均通过），等待用户在原机器上确认不再退出；见“当前进度”。

1. **风险验证（已完成）**：晾衣架需要的两项能力已在 WinUI 3 上验证——
   - 透明窗口背景（卡片直接悬在桌面上）；
   - 点击穿透（横杆区和工具条以外的区域，点击落到下层应用；使用 `SetWindowRgn`，拖动期间才临时开启整窗点穿）。
   结论：真透明与跨进程点穿可用，无需半透明深色条退路；实现和边界见“当前进度”。
2. **晾衣架形态（已完成，待本人验收）**：对照 mac `Sources/PastePlus/Clothesline*.swift`——横杆、木夹子、按记录 ID 固定的随机倾角、悬停摆正放大、
   选中夹子变强调色、入场弹簧摆动、收起式工具条胶囊；点穿后以用户最后点进的应用为粘贴目标；
   拖拽卡片到其他应用（接收拖放就直接放入，不接收则切到落点应用模拟粘贴）；设置 → 通用 → “历史面板形态”切换（卡片栏 / 晾衣架）。
3. **其余历史增强与更新机制（已完成）**：收藏、快速操作、上下贴靠、右侧信息、分架构打包与签名更新的本地完整升级。
4. **0.9.0 本轮交付已完成**：截图进阶、长截图、拼图、录屏、点击运镜、待办与二维码，以及 macOS 对齐自检和补充轮均已完成当前 x64 打包验收。平台跳过项、简化项和未验证项见 `PARITY.md`。后续由本人试用后处理反馈，不把 1.0 稳定性、ARM64 包或正式发布当成本次已完成；发布仍待本人授权（main 已于 2026-11-16 合并）。
5. **0.10.0 对齐与性能（已发布，2026-11-19）**：见“当前进度”第一段；剩余差距（设计软件私有剪贴板格式、晾衣架拖出文件载荷、跨屏选区、拼图 / 钉图实时换主题、HDR）在 PARITY.md。
6. **截图贴图清晰度（已合并 main，2026-11-20）**：`fix/windows-pin-image-clarity` 已补原始像素显示与定向检查；待做 x64 打包、Windows PNG 编解码检查与 Win11 1080p 实机对比，尚未发布。
7. **截图复制入历史（已合并 main，2026-11-20）**：`fix/windows-screenshot-history` 待完成 x64 打包；Windows 上分别检查普通截图 / 标注截图 / 长截图复制后进入晾衣架，重复复制不产生多条记录。打包与运行验证完成后再决定合并和发布。
8. **文件保存位置、截图钉图入历史与钉图动态右键菜单（分支 `feat/pin-history-and-save-dir`）**：
   - 新增共享设置键 `exportDirectoryPath`（空值回落系统「下载」文件夹，不可写或无效路径自动回落），在「设置 › 通用 › 文件保存」统一管理「图片与下载位置」「录屏保存位置」「录屏每次询问保存位置」，从「录屏」分区迁出「保存」分组；接入截图/长截图保存、钉图下载/另存、历史下载、快速操作下载、拼图/二维码导出、OCR 保存 TXT 以及录屏「每次询问」默认目录。
   - 截图与长截图钉图直接调用 `HistoryService.IngestImageAsync` 写入历史（不覆盖系统剪贴板、暂停监听仍入库、遵循收集模式、超预算降级为未关联钉图），`HistoryStore.Upsert` 返回规范记录、`FindById` 按主键实时查询，并将 `recordId` 关联到所有钉图入口（截图钉图 + 历史/托盘/收藏夹/快速操作钉图）。
   - `PinWindow` 改为动态 `ContextRequested` + `ShouldConstrainToRootBounds = false` 菜单（避免 `SetWindowRgn` 裁切），支持复制原记录、下载、另存为 PNG、一键 OCR 识别并复制、加入拼图、打开链接、实时收藏/取消收藏、收藏到（含免裁切的新建收藏夹浮层）、恢复原始尺寸、从历史中删除并关闭与关闭钉图。
   - **验证状态**：macOS 上 `dotnet test windows/tests/PastePlus.Tests` 与 `bash windows/scripts/check-on-mac.sh`（解决方案 + MediaChecks 编译）通过；Windows x64 打包及实机交互（含 `SetWindowRgn` 下菜单弹出、新建收藏夹遮罩与 OCR）记为待验收。
9. **晾衣架收藏夹拖拽与重开状态保留（macOS `v0.20.7` 同步，分支 `fix/windows-clothesline-sync`）**：
   - 新增 `ClotheslineDropPolicy.SessionTracker` 校验拖拽会话，为晾衣架内的 `FolderGridWindow` 接入卡片拖出、点击穿透/半透明（`LWA_ALPHA = 64`），并在隐藏、销毁、主题/语言重建及延迟回调时统一复位拖拽视觉、指针状态与点击穿透；拖放落点窗口查询排在恢复点击穿透与关闭收藏夹之前。
   - 晾衣架重开保留上次筛选标签、搜索词、选中项与横向滚动位置，收起态胶囊新增当前激活筛选标签胶囊；隐藏/粘贴导致历史重排后在后台刷新晾衣架并延迟恢复滚动位置；修复 `ResetToLatest` 与 `Escape` 清空搜索防抖竞态。
   - **验证状态**：macOS 上 `bash windows/scripts/check-on-mac.sh` 通过（`PastePlus.Tests` 385/385，`PastePlus.Windows.sln` + `PastePlus.MediaChecks` 0 错误、0 代码告警）；Windows x64 打包与实机验收（含 `glass` 主题 `DesktopAcrylicBackdrop` 下拖拽半透明、脱离窗口 `DropCompleted`、不接收拖放时的模拟粘贴回退以及重开滚动位置恢复）待完成。
10. **Windows 11 23H2（22631）启动崩溃修复（GitHub Issue #1，已合并 `main` 并发布 `windows-v0.14.4` / build 26）**：
    - `AppWindow.IsShownInSwitchers = false` 在 Windows 11 23H2（22631）等系统上抛出 `NotImplementedException`（`E_NOTIMPL` / `SetShownInSwitchers failed.`），导致启动或打开浮窗直接崩溃退出。
    - 在 `WindowHelper.HideFromSwitchers` 新增 Win32 降级实现（加上 `WS_EX_TOOLWINDOW`、移除 `WS_EX_APPWINDOW` 并调用 `SetWindowPos(..., SWP_FRAMECHANGED)`），在 `WindowChrome.HideFromSwitchers` 统一捕获异常并缓存降级状态，替换 `HistoryWindow` / `TrayWindow` / `FolderGridWindow` / `CaptureHost` / `PinWindow` / `RecordingWindow`（含倒计时窗）/ `ScrollingCaptureWindow`（含预览窗）共 9 处调用。
    - **验证状态**：macOS 上 `bash windows/scripts/check-on-mac.sh` 通过，已触发 GitHub Actions Windows x64 打包与冒烟测试；Windows 11 23H2（22631）实机启动/切窗验收待用户复测确认。
11. **自定义历史面板 7 标签栏与待办快捷键路由（分支 `feat/custom-history-tabs`，已合并 `main` 并发布 `windows-v0.15.0` / build 27）**：
    - 统一 7 项标签枚举 `HistoryTab`（`All` / `Favorites` / `Text` / `Link` / `Image` / `Todos` / `QrCodes`）与不可变配置 `HistoryTabSettings`（顺序、隐藏、至少保留一项、快捷键位映射与 `lastHistoryTab` 持久化）；卡片栏、晾衣架、跟随光标与托盘面板共用配置并跨窗同步 `lastHistoryTab`（750ms 防抖落盘 + 退出 flush）。
    - `HistoryWindow` 补齐 `TodoCard` / `QrCard` 与 macOS 统一（二维码卡片图片存在性检查移至后台线程预计算），移除旧版硬编码「文件」标签（文件记录仍可在「全部」「收藏」中查看）；`TrayWindow` 补齐「全部」「链接」标签、静默清空搜索防重复刷新，并支持 `Ctrl+1–7` / `Tab` 按可见顺序切换。
    - 「设置 › 通用 › 历史面板标签栏」提供实时胶囊预览、拖拽与上下按钮排序、显隐开关（最后一项禁关）、隐藏「待办」自动关闭提示与「在历史面板中打开待办」（`openTodoInHistoryPanel`）联动开关，「快捷键」页同步展示该开关与 `Tab / Ctrl+1–7` 提示。
    - **验证状态**：macOS 上 `bash windows/scripts/check-on-mac.sh` 通过（`PastePlus.Tests` 396/396，`PastePlus.Windows.sln` + `PastePlus.MediaChecks` 0 错误）；Windows x64 打包及实机验收（含设置页拖拽排序、卡片栏/晾衣架内待办与二维码卡片交互及 `openTodoInHistoryPanel` 快捷键路由）待完成。
12. **图片导出格式（PNG / JPEG）与录屏默认 30 秒 / MP4 不限时长（已合并 `main` 并发布 `windows-v0.15.1` / build 28）**：
    - 新增顶层设置 `imageExportFormat`（`Png` 默认 / `Jpeg`，兼容解析 `jpg`/`jpeg` 并在未知值如 `heic` 时回落 `Png`）；「设置 › 通用 › 文件保存」在「图片与下载位置」下方新增 `PNG / JPEG` 分段选择及双语说明。
    - `ImageCodec` 扩展支持原生 WIC 编码（JPEG 设 `ImageQuality = 0.9f`，导出前经 `ImageExport` 将透明像素合成到白色背景防止圆角/阴影变黑）；接入截图/长截图、拼图、钉图另存为与快速下载、历史下载与快速操作下载（历史文件格式已匹配时直接拷贝不重编码；剪贴板复制、历史原图存储与二维码 PNG 保持不变）。
    - `RecordingPreferences.Duration` 与 `durationSeconds` 默认值由 `5` 调整为 `30`；MP4 允许 `0`（不限时长、手动停止），GIF 始终保持有界（`0` 自动回落 `30` 且界面禁用不限选项）；`ScreenRecorder` 支持 `double? MaxDuration` 与每 ~2 秒检查临时/输出卷可用空间（低于 500 MB 自动安全停止保存并通知）；`RecordingWindow` 在不限时长下隐藏进度环、仅显示已录计时；录屏面板与「设置 › 录屏」补齐不限时长与每分钟占用估算。
    - **验证状态**：macOS 上 `bash windows/scripts/check-on-mac.sh` 通过（`PastePlus.Tests` 401/401，`PastePlus.Windows.sln` + `PastePlus.MediaChecks` 0 错误、0 代码告警）；Windows x64 打包与实机编码/录屏交互验收待完成。
13. **设置窗口重设计、渐进式折叠与新手/版本引导（已合并 `main` 并发布 `windows-v0.15.2` / build 29）**：
    - 窗口默认尺寸调整为 `760 × 560`（保留 `PreferredMinimumWidth = 660 * scale`、`PreferredMinimumHeight = 420 * scale` 以兼容 CI `theme-switch-regression.ps1` 的 `MoveWindow 680×440`）；侧栏改为 3 组 7 分区（「偏好」：通用、外观、快捷键；「功能」：历史与存储、截图、录屏；「系统」：诊断），独立「快速操作」并入「快捷键 › 高级设置」，页脚补充 `使用指南 ↗` 与 `更新日志 ↗`，并保留 `theme`/`主题`/`appearance`/`外观` 与 `quick-actions`/`快速操作` 路由兼容（后者自动展开高级设置）。
    - 新增跨平台 `SettingsGuidance` 与 `FeatureBadgeCatalog`（`history_tabs` / `image_export_format` / `recording_unlimited_mp4`），以 JSON 键 `settingsGuidance` 持久化（`schemaVersion = 1` 不变）；启动时在 `App.cs` 调用 `SettingsService.ReconcileGuidanceOnLaunch` 区分全新安装（显示快速上手卡片、抑制更新横幅与所有 NEW 红点）与老用户升级（跳过快速上手、激活对应版本 NEW 红点与单行更新微横幅），并实现“看过即消”自动清理侧栏 6pt 强调圆点与行内 NEW 徽章。
    - 新增 `SettingsWindow.Guidance.cs`，为通用、历史与存储、截图、录屏、快捷键接入统一可折叠「高级设置」抽屉（含 `含新功能 · NEW` / `已自定义 X 项` 状态胶囊）、快速上手卡片、更新微横幅与行内引导链接（包含 80% 磁盘占用提示、跟随光标隐藏面板位置、晾衣架提示、关闭自动运镜隐藏参数、快捷键页移除重复待办开关并改为深链跳转）。
    - **验证状态**：macOS 上 `bash windows/scripts/check-on-mac.sh` 通过（`PastePlus.Tests` 409/409，`PastePlus.Windows.sln` + `PastePlus.MediaChecks` 0 错误、0 代码告警）；Windows x64 打包与实机交互验收（快速上手、微横幅、各页高级抽屉展开与深链滚动）待完成。
14. **M1–M4 全量能力落地：截图直出预设、标注工具箱、HDR 校正与多屏跨界框选、钉图穿透/再编辑/持久化（准备发布 `windows-v0.16.0` / build 30）**：
    - **M1**：新增 `ScreenshotPostSelectionAction` 与 `ScreenshotQuickPreset`（`screenshotQuickPresets` 全局快捷键），松手直出（`Alt` 临时回退标注态）且后台异步执行。
    - **M2**：`CaptureDocument` 与工具栏新增 `StepStamp`、`Ellipse`、`Highlighter`（自由/直线/矩形）与 `Eraser`（矢量单步撤销批量擦除 + `restoreMask` 局部还原）。
    - **M3**：`DisplayColorInfo` + `HdrScreenCapture` + `HdrToneMapper` 支持 HDR 显示器原生高位深抓屏与感知膝点色调映射（SDR 零额外开销）；`MultiMonitorRegion` + `MultiMonitorCaptureSession` 支持跨多屏混合 DPI 连续框选与拼接导出（复用 `CaptureHost` 池）。
    - **M4**：`PinWindow` + `PinBoardManager` + `PinPersistence` 支持 `Alt+滚轮`/快捷键/右键透明度、`WS_EX_TRANSPARENT` 鼠标穿透（默认 `Ctrl+Alt+Shift+P` 全局切换 + 托盘恢复，重启重置穿透态）、`imageMode` 原地矢量再编辑及 `Pins\manifest.json` 异步持久化与重启恢复。
    - **验证状态**：macOS 上 `bash windows/scripts/check-on-mac.sh` 通过（`PastePlus.Tests` 443/443，`PastePlus.Windows.sln` + `PastePlus.MediaChecks` 0 错误、0 代码告警）；Windows x64 实机 HDR/跨屏/穿透渲染待 CI 打包后实测验收。
15. **可选 Beta 更新通道与预发布支持（准备发布 `windows-v0.16.1` / build 31）**：
    - `AppSettings.ReceiveBetaUpdates`（`windowsReceiveBetaUpdates`，默认 `false`）在「设置 › 通用 › 高级设置 › 更新方式」提供「接收测试版更新」开关；`SignedFeedSource` 在开启时合并拉取并 Ed25519 验签 `releases.win.json` 与 `releases.win-beta.json`（404 静默回退稳定源，验签失败严格拦截），关闭或从 `win-beta` 包恢复时自动归一化回 `win` 稳定通道。
    - `Directory.Build.props` 剥离预发布后缀至 `VersionPrefix` 供 `AssemblyVersion`/`FileVersion` 使用，`AppInfo` 读取 `ProductVersion` 保留完整 SemVer 并在运行 `-beta` 版本时于设置页侧栏展示 `BETA` 标签；`UpdateAnnouncementPolicy.CompareVersions` 补全 SemVer 2.0 预发布比较；`windows-x64-package.yml` 与 `release.ps1` 自动识别 `-beta` 切换 `win-beta` 通道与 `--prerelease`。
    - **验证状态**：macOS 上 `bash windows/scripts/check-on-mac.sh` 通过（`PastePlus.Tests` 449/449，`PastePlus.Windows.sln` + `PastePlus.MediaChecks` 0 错误）。
16. **截图标注导出缩放与偏移修复（GitHub Issue #9，准备发布 `windows-v0.16.2` / build 32）**：
    - 定位原因：`ScreenshotWindow.BuildScene()` 在选区尺寸的 `_scene`（`Canvas`）里以负坐标（`-_region.X / Scale, -_region.Y / Scale`）放置了整屏尺寸 `Image` 并依赖 `Clip` 裁切；`RenderTargetBitmap.RenderAsync(_scene, _region.Width, _region.Height)` 在 WinUI 3 中按未裁切子树整屏包围盒计算原图再缩放到目标宽高，导致带标注导出被缩小并偏移，且偶发 1px 舍入触发「截图超出当前图形设备可渲染的尺寸」。
    - 修复方案：移除 `_scene` 内冗余整屏底图；带标注导出改为按 `_region` 精确裁剪像素生成仅含选区像素的 `exportCanvas`（由 `CaptureExportLayout.ComputePadding` 为贴边图章/序号/弯箭头/荧光笔/波浪线自动扩出外边距并在渲染后用 `CropBgraPixels` 裁回选区），在临时宿主内经一帧布局稳定后渲染，同时在 `ImageRendering.RenderPixelsAsync` 容忍 ±2px 舍入并裁剪/补齐。
    - **验证状态**：macOS 上 `bash windows/scripts/check-on-mac.sh` 通过（`PastePlus.Tests` 454/454，`PastePlus.Windows.sln` + `PastePlus.MediaChecks` 0 错误）；Windows x64 打包与实机截图标注双击复制 / 保存 / 贴图验收待完成。

17. **可选离线 OCR 模型（PP-OCRv6 轻量 / 标准 / 高精度，仅 Windows x64；已合并 `main` 并发布 `windows-v0.17.0` / build 33）**：
    - **默认仍是 Windows 自带 OCR**；离线 PP-OCRv6 属于安装后的可选下载，不随安装包分发，安装包体积不变。非 x64 架构（如 Windows ARM64）保持使用系统 OCR。
    - 档位提供**三档**：轻量（约 7 MB）、标准（约 31 MB，默认）、高精度（约 133 MB）。切换只改偏好，不会自动下载；三档各自独立目录与标记，互不覆盖。
    - **注意一个容易误判的历史**：早期觉得「轻量档识别很差」其实是送图通道写错（BGRA 当 BGR）造成的，不是模型问题。修好通道后，用同一张 395×305 样图实测**轻量档**相似度 97.9%（62 ms），与官方绑定一致；2× 放大 98.5%（78 ms）。所以三档按体积/精度取舍即可，轻量档并不是"不能用"。
    - `Core.Settings` 新增三个键：`ocrEngine`（`system` / `ppocrv6`）、`ocrModelVariant`（`tiny` / `small` / `medium`，未知取值回落标准档 `small`）、`ocrIdleReleaseSeconds`（默认 `30`，`0` 表示常驻）。`Core.Storage.OcrPackLayout` 统一管安装位置、SHA-256 摘要校验与「装好没有」：运行时在 `<数据目录>\ocr\ocr-runtime\ppocr-v6\`（三档共用），模型在 `<数据目录>\ocr\ocr-models\ppocr-v6-tiny|ppocr-v6|ppocr-v6-medium\`；两样都用「文件清单 + 标记文件（runtime.id / pack.id）」校验，覆盖重装前先清旧标记。
    - `Native.Ocr.PpOcrEngine` 用 `LoadLibraryEx(..., LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_DEFAULT_DIRS)` 按绝对路径加载 `lw_ppocr_c.dll`（上游 [lw.PPOCR.C](https://github.com/lxw112190/lw.PPOCR.C) v1.2.2，MIT），确保未预装系统 VC++ 运行库的机器也能加载同目录依赖库；使用 `ArrayPool<byte>` 避免 4K 图 LOH 频繁分配，按 `Environment.NewLine` 拼接行结果与系统 OCR 一致，释放时通过 `FreeLibrarySafeHandle` 与 `lw_ocr_free` 归还资源。
    - `App.Services.OcrService` 实现「偏好 vs 可用性」：在后台线程完成安装检查与 PNG 解码，选了离线但运行时/模型没装或架构不支持时**直接走系统 OCR**，不先失败一次；只有引擎自身异常才回落系统 OCR；进程退出时在 `App.Shutdown()` 调用 `OcrService.Shutdown()`，空闲释放后仅对该引擎调用 `WorkingSet.Trim()`（不在全局 `MemoryTrim.Run()` 裁剪整个进程工作集）。`App.Services.OcrPackInstaller` 并发测速并动态跟随系统代理，所有下载包必须通过固定 **SHA-256 完整性校验** 才允许解压安装，并在删除全部模型后自动清理孤立运行时目录。
    - 设置 › 截图 新增「文字识别」分区：选中「Windows 自带」时收敛离线选项，切到「PP-OCRv6」后展开三档切换、模型下载/取消/删除（带测速、百分比与 MB/s）及引擎空闲释放时间；磁盘状态与目录体积全部在后台计算，不阻塞 UI 线程。顺带修复了 `TextResultDialog` 与 `UtilitiesWindow` 中 `TextBox.AcceptsReturn` 赋值顺序导致多行文本截断的既有问题。
    - **验证状态**：macOS 上 `bash windows/scripts/check-on-mac.sh`（`PastePlus.Tests` 471/471，`PastePlus.Windows.sln` + `PastePlus.MediaChecks` 0 错误、0 代码告警）与 Release AOT/Trim 静态分析通过；Windows x64 Native AOT 打包、设置页下载/取消/删除流程与实机识别效果待验收。
18. **Windows「快速异常检测失败」防御性修复（已发布 Beta `windows-v0.17.1-beta.1` / build 34）**：
    - 针对用户反馈的 0.17.0 使用过程中弹出 `PastePlus.exe - 快速异常检测失败` 且点击确定后主程序仍正常运行（说明是辅助/重启/二次启动的 `PastePlus.exe` 触发了 `STATUS_FAIL_FAST_EXCEPTION`），排查并修复了以下高概率触发点：
      - `SingleInstance.TryAcquire`：捕获 `new Mutex(...)` 的 `UnauthorizedAccessException`（主实例以更高权限运行、二次启动或通知激活以普通权限拉起时原先会未捕获抛出并在 Native AOT 下直接快速失败），改为通知已有实例后安静退出。
      - `UpdateService.RestartToApply` 与 `App.RestartForUpdate`：不再在 WinUI 3 UI 回调里直接调用 Velopack 的 `ApplyUpdatesAndRestart`（内部直接 `Environment.Exit(0)` 强退，容易在 XAML/WinRT 线程未退出时触发进程销毁期快速失败），改为先 `WaitExitThenApplyUpdates(..., silent: true, restart: true, restartArgs: ...)` 再走正常 `Shutdown() + Exit()` 退出消息循环。
      - `Program.Main`：补齐顶层 `try/catch` 与 `AppDomain.CurrentDomain.UnhandledException` 日志兜底（日志未初始化时回落默认 `Logs` 目录），避免早期/二次实例异常直接静默快速失败且无日志；卸载钩子 `OnBeforeUninstallFastCallback` 调用 `Notifier.RemoveRegistration()` 前先执行 `WinRT.ComWrappersSupport.InitializeComWrappers()`。
      - `OcrService.ReleaseIdleEngine`：为 `System.Threading.Timer` 后台线程回调补 `try/catch` 日志兜底，避免闲置释放离线 OCR 引擎时异常逃逸。
    - **验证状态**：macOS 上 `bash windows/scripts/check-on-mac.sh` 通过（`PastePlus.Tests` 471/471，`PastePlus.Windows.sln` + `PastePlus.MediaChecks` 0 错误、0 代码告警）；Windows x64 打包与实机复测待完成。
19. **OCR 翻译服务配置入口、键盘焦点修复与可用性打磨（GitHub Issue #13，已发布 Beta `windows-v0.17.1-beta.2` / build 35）**：
    - 定位原因：（1）`ScreenshotWindow.RecognizeAsync` 在整个 `TextResultDialog.ShowAsync` 期间保持 `_saving = true`，导致 `_root.PreviewKeyDown` 吞掉按键且输入放行列表漏掉 `PasswordBox`，同时无边框置顶 `CaptureHost` 在弹窗内点击或从外部切回时未主动抢回 Win32 前台激活，导致输入框大多无法键入；（2）设置页缺少独立配置入口，弹窗也缺少「保存配置」按钮与「已保存密钥」提示；（3）`TextResultDialog` 此前用裸 `HttpClientHandler` 未显式跟随 Windows 系统代理，且不支持填写 `/v1` Base URL 自动补全 `/chat/completions`。
    - 修复方案：
      - 新增 `Core.Services.TranslationEndpointPolicy`（支持 HTTPS 与本机 loopback HTTP、自动补齐 `/v1/chat/completions`、解析 OpenAI 兼容错误报文）及 `App.Services.TranslationService`（统一 `PasswordVault` 密钥存取、显式环境变量/Windows 系统代理切换与 2 MB 响应上限）。
      - `ScreenshotWindow` 引入 `_modalDialogOpen` 替代弹窗期 `_saving` 锁、`OnKeyDown` 放行 `_modalDialogOpen` 与 `PasswordBox`；`TextResultDialog` 补充打开/点击时强拉前台激活、独立「保存配置」按钮、「已保存密钥（留空沿用）」提示、可折叠翻译配置区与「恢复原文」按钮。
      - `SettingsWindow` 在「设置 › 截图」的「文字识别」下方新增「OCR 翻译服务」卡片，支持提前配置与保存 API 地址、模型与密钥（与截图弹窗完全共用 `TranslationService`）。
    - **验证状态**：macOS 上 `bash windows/scripts/check-on-mac.sh` 通过（`PastePlus.Tests` 493/493，`PastePlus.Windows.sln` + `PastePlus.MediaChecks` 0 错误、0 代码告警）；Windows x64 打包与实机 OCR 弹窗输入、配置保存及代理翻译验收待完成。
20. **OCR 翻译测试连接、获取可用模型与识别弹窗即时呼出（GitHub Issue #13 续，已发布 Beta `windows-v0.17.1-beta.3` / build 36）**：
    - `Core.Services.TranslationEndpointPolicy` 新增 `TryDeriveModelsEndpoint`（从 `/chat/completions` 推导 `/models`）与 `ParseModelIds`（解析 OpenAI `data[].id` 及 Ollama `models[].name`，去重排序）。
    - `App.Services.TranslationService` 新增 `TestConnectionAsync`（极简 `max_tokens: 8` 探测请求并返回耗时 ms 或具体报错）与 `FetchModelsAsync`（走系统代理拉取可用模型列表）。
    - `SettingsWindow.Ocr.cs` 在「OCR 翻译服务」中新增「测试连接」按钮与「获取模型」按钮（带可筛选的 `Flyout` 模型选择器，支持百余模型快速搜索，切换/关闭设置页自动取消未完成请求）。
    - `ScreenshotWindow.Advanced.cs` 与 `TextResultDialog.cs` 改为点击 OCR 后立即弹出结果窗口显示 `ProgressRing` +「正在识别文字…」，后台异步完成裁剪与识别后自动填入编辑框并启用复制/翻译/保存 TXT，关闭弹窗同步取消识别，避免 1–2 秒无反馈导致重复点击。
    - **验证状态**：macOS 上 `bash windows/scripts/check-on-mac.sh` 通过（`PastePlus.Tests` 500/500，`PastePlus.Windows.sln` + `PastePlus.MediaChecks` 0 错误、0 代码告警）；Windows x64 打包与实机验收待完成。
21. **macOS → Windows P0 同步波次：历史四入口导出闭环、隐藏空闲回收、截图秒退预渲染、HDR LUT 加速与高对比度配色修复（已合并 `main` 并发布正式版 `windows-v0.18.0` / build 37，汇总 `0.17.1-beta.1~3` 全部能力）**：
    - **M1（历史四入口右键导出与资源管理器定位）**：`ClipboardRecordExport` 新增单图 `ClipboardKind.File` 按 `imageExportFormat` 转码、`ExportToAsync` 原子覆盖与 `BuildExplorerRevealArguments` 安全参数构造；`Native.Shell.FileExplorer` 封装 `explorer.exe /select,"<path>"`；`HistoryWindow`（卡片栏/晾衣架）、`TrayWindow`、`FolderGridWindow` 统一补齐「下载」「另存为…」「钉到屏幕」菜单（复用 Win32 `SaveFileDialog`，不碰 `FileSavePicker`）及带「在资源管理器中显示」操作按钮的成功横幅。
    - **M5（隐藏面板 2s 空闲回收与缓存上限收紧）**：`HistoryWindow` 与 `TrayWindow` 在 `Hide()` 后启动 2s `UiTimer` 空闲回收（快速重开/换主题/换语言/销毁立即取消，回收前二次校验可见/弹窗/拖拽状态），卸载离屏视觉子树、调用线程安全且带 `_clearGeneration` 防回写的 `FileThumbnails.Clear()` 并触发 `MemoryTrim.Schedule()`；收紧 `PageSize` `100→60`、`CardCacheLimit` `240→80`、`TrayWindow.MaxLoadedRecords` `600→240`、`FileThumbnails` 上限 `48` 张 / `10 MB`。
    - **A4（截图立即收起遮罩 + 保存框并发预渲染 + 单遍 BGRA 合成）**：`ScreenshotWindow.CompleteAsync` 与 `ExecuteDirectActionAsync` 改为仅在存在标注时于 UI 线程且 `_finish()` 前走 `RenderAnnotatedPixelsAsync`（保留 Issue #9 `CaptureExportLayout.ComputePadding` + `CropBgraPixels` 防偏移），随后立即收起遮罩并通过 `private static` detached 任务后台执行单遍直通 BGRA 合成（`SetOpaqueAlphaInPlace` / `UnpremultiplyBgraInPlace` → `ApplyOutputDirect` 不透明行 `Buffer.BlockCopy` 快路径 → 单次 `ImageCodec.EncodePixelsAsync`）、`CaptureCopyOrderGate` 保序写剪贴板与 `QueueMemorySave` 后台记存；保存时通过 `CaptureSavePrerenderSlot` 在 Win32 `SaveFileDialog` 期间并发预渲染，确认即移交落盘、取消即释放，后台失败经 `Notifier` 提示。
    - **A5a / A5b（HDR 色调映射加速 + 抓屏单飞意图合并）**：`HdrToneMapper` 改用惰性精确 sRGB 量化阈值表 + 4096 下界 LUT、`invSdrScale == 1f` 64K `HalfToSrgbLut` 直查快路径与 `≥ 65,536` 像素 `ArrayPool` 波次 `Parallel.For`（65,536 half 全枚举与大帧并行测试 0 LSB 误差）；新增 `ScreenshotCaptureFlightState` 并接入 `App.BeginScreenshotAsync`，在途合并重复热键并保留最新 OCR/预设意图。
    - **M4c（高对比度粗野主义配色 + 玻璃截图工具条修复）**：`Palette.Brutalism` 同步 macOS `dfaec04` 高对比度配色（`#F25C2A` / `#38D9E8` / `#F5A623` / `#FF3B5C` / `#2CE59B` / `#FF6B8B`）；`CaptureChrome` 去掉 `AppTheme.Glass` 工具条写死纯白假设，改按 `Palette.OpaqueComposite` 与 `Light` 语义适配明暗对比度。
    - **验证状态**：macOS 上 `bash windows/scripts/check-on-mac.sh` 全部通过（`PastePlus.Tests` **530/530**，新增 30 条定向回归测试；`PastePlus.Windows.sln` 与 `PastePlus.MediaChecks` 0 错误、0 代码告警）；Windows x64 打包与全量 UI 回归通过（Actions run `48454035536`），已正式发布 `windows-v0.18.0`。
22. **macOS → Windows P1 同步波次：贴图光标锚点/触控板缩放、按住 `Ctrl+Alt` 临时解锁穿透、托盘恢复贴图双胶囊与截图面板 5 项可自定义快捷键（已合并 `main` 并发布 Beta `windows-v0.19.0-beta.1` / build 38）**：
    - **M3 / M2（贴图光标锚点缩放 + 屏幕边缘柔回落 + 精确触控板捏合/智能缩放/滚动过滤）**：新增 `Core.Presentation.PinZoomPolicy`（`ZoomedImageOrigin` 光标锚点防漂移、`SettledImageOrigin` 8pt×DPI 边距与大图防单侧留白悬空、`PinScrollGestureFilter` 过滤横滑与惯性尾段、`ScaleAfterMagnification` / `ScaleAfterPinchFactor` / `ScaleAfterSmartMagnify` 100%↔150%）；`PinWindow` 接入 220ms 柔和回落动画（尊重系统减弱动画，过程帧并集更新 `SetWindowRgn`、终帧精确收缩，拖动/打断即同步复位 `_targetZoom = _zoom`），隔离 `Ctrl+Wheel`/`ManipulationModes.Scale` 捏合与 `Alt+滚轮` 透明度，非可编辑图双击切换 100%↔150%（可编辑图保留双击进入再编辑）。
    - **A3（穿透按住 `Ctrl+Alt` 临时解锁交互 + 托盘顶栏双胶囊）**：新增按需启停的 `Native.Input.ClickThroughModifierMonitor`（35ms `GetAsyncKeyState` 轮询，仅在存在 ≥1 张穿透贴图时创建运行，归零/关闭即释放，严格要求左右 `Ctrl+Alt` 且排除 `Shift`/`Win` 避开 `Ctrl+Alt+Shift+P`）；`PinBoardManager` 与 `PinWindow` 接入 `PinClickThroughUnlockState`（拖拽、右键菜单与内嵌新建收藏夹浮层 `_groupEditor` 期间保持可交互，窗口失活经 `SyncClickThroughModifiersNow()` 统一对齐单一事实源）；`TrayWindow` 顶栏对齐 macOS `pinControlsBar` 支持「取消穿透」+「恢复最近关闭贴图」双胶囊并实时刷新。
    - **A1（截图面板 5 项可自定义快捷键）**：`AppSettings` / `SettingsCodec` 新增 5 个截图面板快捷键（Windows 无冲突默认键位：保存 `Ctrl+S`、长截图 `S`、OCR `Ctrl+O`、录屏 `Ctrl+R`、取色 `C`；JSON 键名对齐 macOS `screenshotSaveHotKey`/`screenshotLongCaptureHotKey`/`screenshotOCRHotKey`/`screenshotRecordHotKey`/`screenshotColorPickerHotKey` 并兼容小写 `screenshotOcrHotKey`）；`HotKey` / `HotKeyAssignment` / `HotKeyBox` 仅对截图面板槽位开放单键录制与面板内作用域冲突隔离（不放开全局热键单键）；`ScreenshotWindow` 优先分发自定义面板快捷键（忽略 `WasKeyDown` 长按连发，文字编辑/输入控件/`_modalDialogOpen` 全程暂停，长图/贴图再编辑态禁用录屏并给提示）、工具条 Tooltip 动态展示当前键位；`FeatureBadgeCatalog` 补齐 `screenshot_panel_shortcuts`（`0.18.1`）及设置页标注单键冲突告警条。
    - **验证状态**：macOS 上 `bash windows/scripts/check-on-mac.sh` 全部通过（`PastePlus.Tests` **566/566**，新增 36 条定向回归测试；`PastePlus.Windows.sln` 与 `PastePlus.MediaChecks` 0 错误、0 代码告警）；Windows x64 打包与全量 UI 回归通过（Actions run `48466223849`），已发布 Beta `windows-v0.19.0-beta.1`。
23. **设置窗口交互与防闪烁打磨（分支 `fix/windows-settings-polish`，基于 `windows-v0.19.0-beta.1` / build 38）**：
    - **滑块式分段选择器（对齐 macOS `SettingsSegmentedPicker`）**：在 `PanelControls` 新增共享 `SegmentedControl`（供 `SettingsWindow` 全部 14 处分段选择与 `CollageWindow` 比例/倍率选择器共用），以纯 `Border` 承接选项交互彻底消除 WinUI 默认 `Button` 悬停/按下模板闪烁，底层单块带边框选中指示器（`BgElevated` + `Accent@0.38`）通过 `CompositionTarget.Rendering` + `SegmentedSlideMath` 180ms 三次缓出在各选项间平滑滑动（支持不等宽、快速改点重定位与减弱动画偏好）；语言切换与 OCR 引擎/档位开关启用 `commitAfterSlide`，先完成滑块滑动再重建容器。
    - **外观不透明度滑块防抖与原地预览**：新增 `Core.Presentation.SurfaceSolidityEditState` 与 150ms `Debouncer`，拖动不透明度滑块时仅原地更新 `SettingsWindow` 的读数、重置按钮状态与画刷颜色（`ApplyWindowBackdrop` 与 `SetSolidBackground` 改为原地修改现有 `GradientStop.Color` / `SolidColorBrush.Color`，消除替换画刷导致的亚克力单帧闪烁），停顿 150ms 或松开鼠标/按键/切页/关窗时再统一持久化并刷新其它面板；同步修复 `BuildTheme` 卡片网格初建 2→3 列跳动、`ThemeCard` 重复点击无操作以及 `HistoryWindow.ApplyTheme` 仅改不透明度时不调用 `FocusInput()` 抢焦点。
    - **验证状态**：macOS 上 `bash windows/scripts/check-on-mac.sh` 全部通过（`PastePlus.Tests` **571/571**，新增 5 条定向单测；`PastePlus.Windows.sln` 与 `PastePlus.MediaChecks` 0 错误、0 代码告警）；Windows 真机滑块顺滑度与分段滑动视觉待打包验收。
24. **截图自动吸附穿透截取被遮挡窗口与假性透视预览（双端同步，分支 `feat/occluded-window-capture`）**：
    - `AppSettings.ScreenshotCaptureOccludedWindows` / `SettingsCodec` 新增 `screenshotStyle.captureOccludedWindows`（默认 `false`，与 macOS `ScreenshotStyle.captureOccludedWindows` 对齐），在「设置 › 截图 › 高级设置 › 选区与吸附」提供「穿透截取被遮挡窗口」开关并计入自定义项计数。
    - `CaptureElementPolicy` 新增 `IsWindowOccluded`（按 Z 序判定顶层窗口或其子元素矩形是否被上方窗口遮挡）、`NormalizeCapturedWindowPixels`（裁剪 `PrintWindow` 的 `GetWindowRect` 隐形边框至 `DWMWA_EXTENDED_FRAME_BOUNDS`、拒绝全 0 防截屏空白帧、补齐传统 GDI 窗口 Alpha 并保留现代 DWM 圆角透明通道）与 `CompositeWindowOntoScreen`（跨屏安全裁剪与圆角预乘混合）；`Native.Capture.WindowCapture` 在后台线程以 `IsHungAppWindow` + `SendMessageTimeoutW(WM_NULL)` + 250ms 超时保护调用 `PrintWindow(..., PW_RENDERFULLCONTENT)` 独立抓帧。
    - `ScreenshotWindow` 在遮罩层 `_mask` 下方新增纯视觉局部裁剪层 `_xrayHost`（`Clip = _xrayClip` 实时跟随悬停弹簧选区框）：悬停命中被遮挡窗口/子元素时按需单抓并在会话内缓存、在高亮框内假性透视预览，绝不改变系统窗口 Z 序或 `_windows` 命中表 Z 序（鼠标移入上方窗口立即撤除透视并切回上方窗口）；单击或回车锁定选区时合成到底图副本（同步服务于标注、马赛克、涂抹还原、取色、OCR、复制/保存/贴图与松手直出，切回 `Select` 重新框选时自动从 `_pristinePixels` 还原原始桌面，`Dismiss()` 全量释放预览纹理）。
    - **验证状态**：macOS 上 `swift run PastePlusCoreBehaviorTests`、`swift build` 与 `bash windows/scripts/check-on-mac.sh` 通过；Windows x64 打包与真机多窗口叠放悬停透视 / 锁定标注验收待完成。
25. **macOS → Windows P2 同步波次：两层主题架构、3 套新配色、全主题 50–100% 通用毛玻璃、拼图/钉图实时换肤与自定义面板背景图（合并 `main`，准备发布 Beta `windows-v0.19.0-beta.2` / build 39）**：
    - **M4a（两层主题架构 + 3 套新配色 + 跟随系统明暗）**：`AppSettings` / `SettingsCodec` 落地 5 套第一层主题形态（`Standard` / `Glass` / `Cyberpunk`[兼容 `blueprint`] / `Pixel` / `Brutalism`）与 9 套形态内独立记忆配色（补齐对齐 macOS `PanelDesign.swift` 的 `Sakura`「绯樱和纸」、`GlassDark`「曜石流光」、`BrutalLight`「报刊白纸」），支持 `Standard`/`Glass`/`Brutalism` 形态内 `System` 跟随系统明暗自动切换；跨端 JSON 键 `themeStyle`、`themePalettes`、`themeStyleSurfaceOpacity`、`themeStyleSurfaceSolidity` 与旧 `theme`/`themeSurfaceSolidity` 双向兼容迁移并回写；`SettingsWindow.BuildTheme` 升级为无闪烁双层选择器，同步更新 `windows/scripts/ci/theme-switch-regression.ps1`（保留 UTF-8 BOM）覆盖双层外观回归。
    - **M4b（全 5 套主题通用 50–100% 表面不透明度 + 系统毛玻璃）**：`ThemeSurfaceOpacity` 与 `SettingsControlMath` 升级至 50%–100% 通用不透明度（流光玻璃默认 78%、其余默认 100%），全部 5 套形态在 `< 99.5%` 时对卡片栏、托盘、设置窗、待办/二维码窗启用 `DesktopAcrylicBackdrop`（首行守卫 `TransparentBackdrop` 严禁覆盖晾衣架/钉图），保留 150ms 防抖与原地画刷改色防闪烁。
    - **全窗口实时换肤**：解除 `CollageWindow` 与 `PinWindow` 的 `readonly Palette` 限制，`App.ApplyTheme` 广播至拼图与所有活跃钉图（`CollageWindow` 导出中延迟落地、保留全部拼图编辑状态；`PinWindow` 不动 `Layout`/`SetWindowRgn`，零抖动保留位置/缩放/透明度/穿透态/标注并原地刷新文本卡、8 切片阴影与在场新建收藏夹浮层）。
    - **M4g（自定义面板背景图 `panelBackdrop`）**：新增 `Core.Presentation.PanelBackdropPolicy` / `PanelBackdropCodec`（1:1 对齐 macOS `panelBackdrop` JSON 与裁剪/3 套 scrim 公式）、AOT 安全 Win32 `OpenFileDialog`、`PanelBackdropImageStore`（后台 WIC 预降采样/EXIF 旋转/3 趟高斯近似模糊/空闲 `ClearCache()`）、`SettingsWindow.Backdrop.cs`（开关/选图/预览条/三项 150ms 防抖滑块）与 `HistoryWindow.Backdrop.cs`（严格插在 `_root` index 0 并压制卡片栏亚克力对齐 `fcaf7ec`，空闲 2s 回收后重开自动恢复）。
    - **验证状态**：macOS 上 `bash windows/scripts/check-on-mac.sh` 全部通过（`PastePlus.Tests` **613/613**，`PastePlus.Windows.sln` 与 `PastePlus.MediaChecks` 0 错误、0 代码告警）；Windows x64 打包及实机交互验收（双层主题切换、全主题毛玻璃、拼图/钉图实时换肤与自定义面板背景图层级）待完成。
26. **macOS → Windows P3 同步波次：可选系统操作音效、晾衣架 5 套主题硬件与悬链/横滚物理、以及核心算法微优化尾项（随正式版 `windows-v0.19.0` / build 41 发布）**：
    - **A2（可选系统操作音效反馈，默认关闭）**：新增 `Core.Settings.SoundFeedback`（5 事件模型、冷却防刷屏、录屏静音判定、无反射 `SoundFeedbackCodec` 对齐 `soundFeedback` JSON、纯托管 `WavVolumeScaler` 严格校验 RIFF 长度/首 `data` chunk/帧对齐与音量缩放）与 `FeatureBadgeCatalog` 的 `sound_feedback` 徽章；新增 `Native.Audio.SoundPlayer`（扫描 `%SystemRoot%\Media\*.wav` + 共享读限流加载 + `NativeMemory.Alloc` + `Lock` 内代际原子确认与同步 `PlaySoundW` 停播防 UAF + `SND_NODEFAULT` 静默降级 + 退出期终结器防死锁）与 `SoundFeedbackService`（关闭态零分配快路径、全后台路径解析与异步 `Stop`、24 MB 字节上限校验后入缓存的大小写不敏感 `LinkedList` LRU）；`SettingsWindow.Sound.cs` 落地总开关、150ms 防抖音量滑块、5 事件懒加载菜单/安全模态 `Hwnd` 自定义 `.wav`/即时试听；`HistoryService`、`ScreenshotWindow`、`MultiMonitorCaptureSession`、`RecordingWindow`（原子 `_activeRecordingCount` 线程安全抑制）与 `App.cs` 接通全部触发路径（含直出保存/跨屏/长截图/直出 OCR）。
    - **M4d / M4e / M4f（晾衣架 5 套主题定制横杆挂具 + 预烘焙位图缓存 + 软硬度悬链物理 + 横滚余摆）**：新增 `Core.Presentation.ClotheslineHardware`（5 形态默认软硬度、`ClotheslineRailSoftnessCodec` 写独立键 `windowsClotheslineRailSoftnessByStyle` 完整保留 macOS 标量 `clotheslineRailSoftness` 无损双向兼容、二次悬链 `4*sag*u*(1-u)`、`0.90` 切线倾角、拖起 `18%` 卸力回弹、滚动冲量与脏 ROI + `ArrayPool` 加速的纯 CPU 预乘 BGRA8 `ClotheslineFastenerRasterizer`）；新增 `ClotheslineHardwareRenderer`（5 套等厚分层悬链横杆 + 像素链游程合并量化节流 + 含表面透明度通道的共享 `WriteableBitmap` 挂具缓存与 `ClearCache()`）；`HistoryWindow.Clothesline.cs` 与 `ClotheslineSlot.cs` 改用 `UiTimer` 消除 COM 环引用并退订卡片指针事件、程序化 `ChangeView` 前复位惯性基线防幽灵甩摆、隐藏即停悬链弹簧，并在空闲 2s 回收与 `Destroy()` 释放挂具缓存；`SettingsWindow.ClotheslineRail.cs` 落地外观页「晾衣杆软硬度」150ms 防抖滑块（独立无障碍名 + 异步回调代际校验），同步收紧 CI `theme-switch-regression.ps1` 设置窗高度（440→420）避免与 290 DIP 晾衣架重叠。
    - **M6（v0.23.0-beta.1 核心微优化尾项 5 处）**：`RecordingAutoZoom` 单调指针 `MonotonicCursorPosition`（O(N+M) 且乱序自动回退）、`CaptureSpatialIndex` 同面积严格弱序 tie-break（面积→深度→角色→周长）、`OverlayRenderer` 64 条 / 16 MB LRU 预乘 BGRA 按键胶囊缓存与非有限值/64 位 stride 防护、`HistoryTabSettings.Normalize()` 零分配快路径、`ScrollingCapture` 列偏移查表降采样与零尺寸防护。
    - **验证状态**：完成 4 路并行深度审查（AOT/音频、晾衣架性能与内存、核心微优化、跨端 JSON/CI 回归）并修复全部 P0/P1 与高价值 P2；macOS 上 `bash windows/scripts/check-on-mac.sh` 全部通过（`PastePlus.Tests` **640/640**，新增 27 条定向回归测试；`PastePlus.Windows.sln` 与 `PastePlus.MediaChecks` 0 错误、0 代码告警）；Windows x64 打包及实机交互验收待完成。
27. **Windows P0 差异追齐（设置搜索/UI 对齐 `afdc061`/自动配额、设计软件原始剪贴板快照、收藏夹一键导出 Markdown，合并 `main`，准备发布 Beta `windows-v0.20.0-beta.1` / build 42）**：
    - **P0-1（设置窗口对齐 macOS `v0.25.0` / `afdc061`）**：新增 `Core.Settings.SettingsSearchCatalog` 与 `SettingsWindow.Search.cs`（侧栏置顶搜索框 + `Ctrl+F` 聚焦 / `Esc` 清空、跨语言多词匹配、点击跳转并自动展开高级设置/事件音效/标签栏并定位目标分组）；精简侧边栏（去品牌行、单色轻量导航项且仅赛博/粗野显示左竖条、单行版本号胶囊 + 右侧 `?` 帮助/指南/日志/反馈菜单页脚）；外观页移除顶部预览舞台（删除 `SettingsWindow.AppearanceStage.cs`）、配色方案平铺无外框、「表面不透明度」与「晾衣杆软硬度」合并为「质感与物理」分组卡片（保留 `theme-switch-regression.ps1` UIA 名称与 `680×420` 兼容）；详情页去掉分区副标题与高级抽屉副标题，新增 `?` 悬浮提示（`HelpBadge`）替代次要长说明，统一 `42pt` 行高、`16pt` 内边距与 `0.5pt` hairline 分割线；新增 `SettingsWindow.Storage.cs`（图片/文本分段配额进度条卡片 + ≥80% 警示态、保留时间与配额改为 400ms 防抖/预设即时自动生效、移除手动「应用预算」按钮，缩减配额先通过 `HistoryStore.PreviewCleanup` / `HistoryService.PreviewCleanup` 只读预演并在有误删风险时展示内联确认横幅）。
    - **P0-2（设计软件可编辑原始剪贴板快照）**：新增 `Core.Records.ClipboardRawSnapshot` 与 `ClipboardRawFormatPolicy`（无反射 `PPCS` v1 二进制编码、过滤易失/句柄/承诺格式并识别 `AICB`/`PDF`/`SVG`/`CF_ENHMETAFILE`/设计软件原生可编辑格式，同时不劫持普通富文本或表格复制）；扩展 `ClipboardPayload.Image`、`ClipboardRecordFactory`（`<hash>.source.png` 命名约定，零 SQLite 架构变更）、`ImageFileStore`（`.source.pasteboard` 边车写入/读取/计入配额/随删清理）、`IClipboard.WriteImageSnapshotAsync` 与 `HistoryService` 优雅降级；`Native.Clipboard.WindowsClipboard` 接入 `EnumClipboardFormats` / `GetEnhMetaFileBits` / `SetEnhMetaFileBits` 捕获与回放（前置全量校验、序号防撕裂、`HGLOBAL` 与 `HENHMETAFILE` 安全释放）。
    - **P0-3（收藏夹一键导出 Markdown + 本地图片目录）**：新增 `Core.Storage.CollectionMarkdownExport`（完整移植 macOS `SanitizeName` 含 Windows 保留名与 64 字素簇截断、原子暂存移动、冲突序号、Text/Link/File/Image 渲染、图片去重与缺失回退、UTF-8 无 BOM 与目录回退）；在 `AppSettings`/`SettingsCodec` 对齐 `markdownExportDirectoryPath`、`HistoryStore.Groups`/`HistoryService` 补齐无分页 `ListGroupRecordsForExport`、`App.Services.CollectionExportService` 提供去重后台导出与资源管理器定位通知，并接入 `HistoryWindow.Groups.cs`、`FolderGridWindow.cs`、`TrayWindow.cs` 与 `SettingsWindow.MarkdownExport.cs`。
    - **验证状态**：macOS 上 `bash windows/scripts/check-on-mac.sh` 全部通过（`PastePlus.Tests` **729/729**，`PastePlus.Windows.sln` 与 `PastePlus.MediaChecks` 0 错误）；Windows x64 CI 打包、`theme-switch-regression.ps1` 及真机设计软件复制粘贴/设置交互/Markdown 导出待通过 `windows-v0.20.0-beta.1` CI 与实机验收。
28. **截图标注导出 `Image exceeds maximum render size` 根因修复（GitHub Issue #14，分支 `swarm-win-render-ddbf6a0c-PastePlus`）**：
    - **根因定位**：`ScreenshotWindow.RenderAnnotatedPixelsAsync` 此前无论选区大小与标注类型，一律通过 WinUI `RenderTargetBitmap.RenderAsync(exportCanvas, totalWidth, totalHeight)` 整块重绘底图与标注；在 Windows 11 26H2 / WinAppSDK 2.6.4 下，一旦添加较长 `Line`（无显式 `Width`/`Height`）/ `Rectangle`、存在未裁切视觉子树溢出（`exportCanvas` / `_annotations` / `layer` 无 `Clip`、`UseLayoutRounding` 差异、负坐标 `exportHost` 宿主越界、局部溢出或 `MaxSidePadding = 400` 截断）、高分辨率/高 DPI 触及 `RenderTargetBitmap` 设备表面尺寸上限（如 4096 px）时，WinUI 会按未裁切包围盒或设备上限缩放导致 `PixelWidth`/`PixelHeight` 与期望相差 `> 2px`，从而被 `ImageRendering.RenderPixelsAsync` 拦截并抛出「截图超出当前图形设备可渲染的尺寸（`Image exceeds the maximum render size of this graphics device`）」。
    - **修复方案**：
      - 在 `PastePlus.Core.Presentation` 新增纯托管、Native AOT 安全的 CPU BGRA8 抗锯齿光栅化器 `CaptureAnnotationRenderer`（覆盖 `Line` 实线/虚线/波浪线、`Rectangle` 圆角描边、`Ellipse` 实线/虚线、`Arrow` 直线/弯箭头+箭头三角、`Pen`、`Highlighter`、`Mosaic` 与 `Eraser` 局部还原，严格复用 `CaptureExportLayout.OrderAnnotationsForRender` 图层顺序并在 `[0, width) × [0, height)` 内裁切），免去 GPU 纹理上限与 `RenderTargetBitmap` 视觉树包围盒依赖；纯矢量/像素标注导出全部在后台线程完成，不等待界面帧也不接触 `RenderTargetBitmap`。
      - 当存在 `Text`、`StepStamp` 或带编号徽标（`SequenceNumber != null`）时，`ScreenshotWindow.RenderTightOverlayElementAsync` 按 `Measure()` 实测尺寸与安全外边距将单个文字/序号控件置于始终落在窗口内的紧凑宿主中渲染，并经 `ImageRendering.RenderOverlayPixelsAsync`（`±2px` 裁剪 + `CaptureExportLayout.ResampleBgraPixels` 双线性重采样兜底）写回工作像素缓冲；同步清理 `Draw()` 中的 `UseLayoutRounding = false` 与弯箭头圆角连接并消除 `OrderedForRender` 重复逻辑。
    - **验证状态**：macOS 上 `bash windows/scripts/check-on-mac.sh` 全部通过（`PastePlus.Tests` **739/739**，新增 `CaptureAnnotationRendererTests` 与 `CaptureExportLayoutTests` 定向回归共 10 条；`PastePlus.Windows.sln` 与 `PastePlus.MediaChecks` 0 错误、0 代码告警）；Windows 11 26H2 x64 实机交互验收（全屏/小选区下长直线、矩形、序号标注、文字与贴图/保存/复制及高 DPI 视觉一致性）仍属运行时未验证项，需打包后实机确认。
29. **繁體中文（`zh-Hant`）本地化支持**：
    - `AppLocalization` 新增 `AppLanguage.ZhHant` / `ResolvedAppLanguage.ZhHant`、`Resolve` 对 `zh-Hant`/`zh-TW`/`zh-HK`/`zh-MO`/`zh-CHT` 与 `zh-Hans-TW` 等区域的分段判定、`Decode` 多格式解析以及 3 参 `L(zhHans, zhHant, en)`；`L(zh, en)` 在 `ZhHant` 下通过零反射、无 Globalization 依赖的 `TraditionalChineseConverter`（双阶段词组消歧 + 单字映射）自动转换，并同步链入 `PastePlus.Installer` 与更新安装器 `GetUserDefaultUILanguage()` 子语言识别（`0x01`/`0x03`/`0x05`/`0x1F`）。
    - 接入 `FeedbackMail.Body`、`CollageLayout.Titles`、`ClipboardGroupPalette.Names`、`TodoRecord.NormalizeCategory`（兼容 `"最近待辦"`）、`SettingsSearchCatalog`（`gen.language` 条目与 `Matches` 检索繁体关键词）、`SettingsWindow` 四段语言选择器（显式 `AppLanguage[]` 映射，含 `跟随系统` / `简体中文` / `繁體中文` / `English`）、`TranslationService` 与 `TextResultDialog` 默认译文目标。
    - **验证状态**：macOS 上 `bash windows/scripts/check-on-mac.sh` 全部通过（`PastePlus.Tests` **758/758**，新增/扩展 `LocalizationTests`、`SettingsSearchCatalogTests`、`FeedbackMailTests` 定向验证；`PastePlus.Windows.sln` 与 `PastePlus.MediaChecks` 0 错误）；Windows 运行时与安装包打包（含安装向导语言识别、设置页 4 段控件排版与热切换）在 macOS 上未验证，待 Windows x64 CI 打包与真机验收。
30. **截图工具条直译按钮、右键取消与全局直接模式快捷键（汇总 27–30 项转正发布正式版 `windows-v0.20.0` / build 45）**：
    - **Core 状态与快捷键配置**：在 `ScreenshotCaptureFlightState.cs` 新增 `ScreenshotCapturePostSelectionAction`（`None` / `Ocr` / `Translate` / `Record`，保留 `AutoOpenOcr` 兼容构造函数与属性）；`HotKey` / `AppSettings` / `HotKeyAssignment` / `SettingsCodec` / `SettingsSearchCatalog` 新增全局 `TranslateHotKey`（默认 `Unset`，JSON `translateScreenshotHotKey` 并兼容 `translateHotKey`）、`RecordHotKey`（默认 `Unset`，JSON `recordScreenshotHotKey` 并兼容 `recordHotKey`）及截图面板 `ScreenshotTranslateHotKey`（默认 `Ctrl+T`，JSON `screenshotTranslateHotKey`，作用域隔离且支持单键）。
    - **全局注册、选区后自动触发与右键取消**：`App.cs` 注册并响应 `TranslateHotKey` / `RecordHotKey`，将 `BeginScreenshotAsync` 泛化为 `ScreenshotCapturePostSelectionAction` 并经 `ScreenshotCaptureFlightState` 单飞合并（同步覆盖跨屏合并窗口 `MultiMonitorCaptureSession`）；`ScreenshotWindow` 锁选区后按意图自动执行 `RecognizeAsync` / `TranslateAsync` / `ShowRecordSettings`，工具条在 `_ocrButton` 右侧新增翻译按钮并更新取消 Tooltip（`Esc / 右键`），`OnKeyDown` 响应 `ScreenshotTranslateHotKey`（文字输入/IME 组合/弹窗期暂停），`BeginSelection`（`_overlay.PointerPressed`）在取色态右键退出取色、在未锁定或锁定且无标注/非贴图再编辑/非文字输入/非弹窗态右键取消截图（有标注时忽略右键防止误丢工作，工具条/录屏设置/文本框/色盘浮层不冒泡）；`TextResultDialog` 新增 `autoTranslate` 参数，识别完成后自动发起翻译并在缺失 API Key 时展开配置面板并提示引导。
    - **设置页入口**：`SettingsWindow` 在「全局快捷键 › 识别文字」下方新增「截图翻译（直接翻译）」与「区域录屏（直接录屏）」，在「高级设置 › 截图面板快捷键 › 文字识别（OCR）」下方新增「翻译选区文字」（计入自定义计数、标注单键冲突横幅与恢复默认）。
    - **验证状态**：macOS 上 `bash windows/scripts/check-on-mac.sh` 全部通过（`PastePlus.Tests` **775/775**，新增 7 条定向回归测试；`PastePlus.Windows.sln` 与 `PastePlus.MediaChecks` 0 错误、0 代码告警）；Windows x64 打包及实机交互（全局直译/直录、工具条翻译按钮、`Ctrl+T`、右键取消与无 Key 自动翻译引导）待打包后验收。
31. **双端选区缩放指针与防遮挡智能可拖拽截图工具栏（GitHub Issue #15，已合并 `main` 并准备发布 `windows-v0.20.1` / build 46）**：
    - **边界缩放指针与贴边容差**：新增 `Core.Presentation.CaptureResizeHitTest`（对齐 macOS `ScreenshotSelectionResize.handle`），角点优先于四边，贴近屏幕物理边界（`≤ 2 DIP`）时内侧容差由 `8 DIP` 放宽至 `12 DIP`；在 `CaptureChrome` 新增 `CursorCanvas` / `CursorGrid`（按 `InputSystemCursorShape` 缓存并仅变化时更新 `ProtectedCursor`），`ScreenshotWindow` 补齐 8 方向双向缩放指针与 9×9 强调色圆点悬停高亮。
    - **工具栏收紧、三段式定位与拖拽避让**：新增 `Core.Presentation.CaptureToolbarPlacement`（对齐 macOS `ScreenshotToolbarPlacement`），工具栏宽度改按内容自适应（不再随大选区撑满整屏），按「选区外部下方 → 外部上方（尺寸标签自动避让）→ 选区内部底侧并保留 `26 DIP` 底部安全通道」自动落位；工具栏左侧新增 6 点拖拽把手（支持整条空白底板拖动、会话内位置记忆、双击复位，并随位置自适应切换 `ShowColorWheel` 色盘 `FlyoutPlacementMode.Bottom/Top`），仅当工具栏与选区相交时在拖拽选区或标注操作期间临时降至 `Opacity = 0.15` 并关闭命中拦截（松手立即恢复）。
    - **验证状态**：macOS 上 `bash windows/scripts/check-on-mac.sh` 全部通过（`PastePlus.Tests` **779/779**，新增 4 条定向回归测试；`PastePlus.Windows.sln` 与 `PastePlus.MediaChecks` 0 错误、0 代码告警），同步完成 macOS `swift run PastePlusCoreBehaviorTests` 与 `swift build --product PastePlus` 验证；Windows x64 打包及实机指针反馈、工具栏拖拽与全屏底边收缩交互待打包后在 Windows 上实机确认。
32. **开着 Windows HDR 截图整张发灰修复（与 macOS `fd1002a` 同步，分支 `fix/windows-hdr-sdr-white`）**：
    - **原因**：只要显示器开着 HDR，`HdrScreenCapture` 就把整帧 scRGB 按 0.8 拐点压缩，SDR 白（归一化 1.0）被压到 0.9，编码后是 243，比 sRGB 231 更亮的浅色也一起变暗；画面里其实没有 HDR 内容时也一样。
    - **做法**：新增 `HdrToneMapper.ConvertCapturedFrameToBgra8`：先用 `CountHighlightPixelsRgba16F` 统计亮度超过 1.01 倍 SDR 白的像素（`Vector128` 按位模式两像素一组预筛，只对可疑像素算亮度，NaN / 负值 / Alpha / 行尾填充不计），至少占整帧 0.1%（`ShouldToneMap`）才按 0.8 拐点压缩；否则用 `SdrPassthroughKnee`（1.0）原样还原，SDR 白保持 255，个别超出的像素按最大分量等比缩回白色。`ClampKnee` 上限由 0.999 放宽到 1.0。设置「HDR 色调映射」说明改用 mac 同一句文案；`HdrScreenCapture` 每次抓帧记一行日志（高光像素数、是否压缩）。
    - **性能**：mac 上 Release 实测 3840×2160、200 nits 的纯 SDR 帧，高光统计 2.5 ms；统计加原样还原共 14.8 ms，原来整帧压缩 31.6 ms。
    - **验证状态**：macOS 上 `bash windows/scripts/check-on-mac.sh` 全部通过（`PastePlus.Tests` **793/793**，新增 11 条定向回归测试，并用两种变异（按最大分量计数、始终压缩）确认新测试会失败；`PastePlus.Windows.sln` 与 `PastePlus.MediaChecks` 0 错误、0 代码告警，NuGet 仍有既有的 `Microsoft.DotNet.ILCompiler 10.0.10` NU1903 公告）；Windows x64 打包与 CI 冒烟测试通过（`gh workflow run windows-x64-package.yml --ref fix/windows-hdr-sdr-white`，run `49446146089`，提交 `96a3d19`，产物在该 run 的 Artifacts）；HDR 显示器实机抓帧（SDR 白 255、HDR 视频高光压缩）待有 HDR 屏的 Windows 机器确认。

33. **图片 OCR 索引与顺序粘贴（wave1，`697cb9a`）审查修复（双端，分支 `fix/wave1-review-issues`）**：
    - **库版本不升**：`ocr_text` / `ocr_indexed_at` 是可空新增列，`HistoryStore.SchemaVersion` 回到 2，每次打开按需补列；能读开发版写过的 3 并写回 2，4 及以上仍拒绝打开。原先升到 3 后，旧版本（含已发布的 `windows-v0.20.1`）会报「数据库版本更新」打不开历史。
    - **默认关闭**：`IndexClipboardImagesWithOcr` 默认 `false`（与 mac 一致），用户开启后才在后台识别。Windows 目前只有存储层与 Core 代码，App 里还没有接 OCR 索引、文本处理和顺序粘贴入口。
    - **与 mac 同步的小修**：`PasteQueueState.ToggleOrder` 只反转未贴部分，进度保持（不再从 1 重数）；`ClipboardTextTransforms.AvailableTransforms` 对超过 64 KB 的文本不提供处理（右键菜单要逐项试跑）。
    - **验证状态**：macOS 上 `bash windows/scripts/check-on-mac.sh` 通过（`PastePlus.Tests` **794/794**，新增库版本回读测试、`%2B` 链接清理用例并改了默认值断言；解决方案与 `PastePlus.MediaChecks` 0 错误、0 代码告警）；Windows x64 打包与 CI 冒烟测试通过（`gh workflow run windows-x64-package.yml --ref fix/wave1-review-issues`，run `49450421216`，提交 `c9523d8`，产物在该 run 的 Artifacts）。

34. **Waves 1–4 核心与桌面能力对齐 + 审计全量修复（离线图片 OCR 索引、开发者文本工具、顺序粘贴队列、AI Agent 生态、结构化 OCR 与长图智能分页，分支 `feat/wave4-smart-pager-and-windows-parity`）**：
    - **Wave 1（Core + App 接入）**：保持 7 表 `schemaVersion = 2`（向下兼容回退）SQLite 不变，`HistoryStore.FetchUnindexedImages`/`UpdateImageOcrText` + `App.Services.BackgroundImageOcrIndexer` 实现后台离线图片文字索引与历史搜索（`SettingsWindow.Ocr.cs` 提供默认关闭开关）；`HistoryWindow` 与 `TrayWindow` 右键菜单补齐「复制图中文字」「文本处理（6 项 `ClipboardTextTransforms`：去追踪链接参数、密钥脱敏、时间戳/ISO 转换、格式化 JSON、压缩 JSON、合并换行）」；`HistoryWindow.Groups` 多选栏补齐「顺序粘贴（FIFO/LIFO `PasteQueueState`）」与全局快捷键 `PasteQueueNextHotKey`。
    - **Wave 2（AI Agent 出站与核心注册表）**：`Core.Services.AgentRegistry` 与 `ModelEndpointPolicy` 对齐 14 个内置桌面/CLI Agent、自定义描述符、8 个本地（Ollama `:11434` / LM Studio `:1234`）及云端预设；`App.Services.AgentOutboundService` 落地「发送到 AI」与「复制 CLI 引用 (`@path`)」并接入 `HistoryWindow`、`TrayWindow`、`PinWindow` 右键菜单及 `QuickAction.SendToPreferredAgent`。
    - **Wave 3（结构化 OCR + 核心策略对齐）**：新增 `Core.Services.StructuredOcrFormatter`、`ChatPrivacyRedactionPolicy` 与 `ScreenshotStyle` Backdrop/WindowChrome 设置编解码；`PixelImages.RecognizeDetailedAsync`、`PpOcrEngine.RecognizeDetailed` 与 `OcrService.RecognizeDetailedAsync` 返回词块坐标，并在 `TextResultDialog` 新增「复制 Markdown 表格」「复制 TSV」「去行号代码」按钮（自动检测表格行结构）。
    - **Wave 4（长图智能分页与审计加固）**：新增 `Core.Services.LongImagePagePlanner`（RGBA/BGRA 通道无关行能量统计与空白行谷底切分）及 `CollageWindow.Pager.cs`（「长图切页…」比例选择、预览与批量导出到指定目录），并完成 Waves 2–4 多 Agent 审计全部并发、安全与性能缺陷修复。
    - **与 mac 的差异 / 待扩展项**：macOS 端额外提供基于 `AF_UNIX` `0600` 本地 Socket 的 `pasteplus` CLI / `pasteplus mcp` Server 与 `⌘K` 截图标注 AI 助手（`ScreenshotCanvasAgentSurface`）、截屏背景框与窗口顶栏（`ScreenshotRenderer`）、离线一键聊天隐私打码（`ScreenshotChatPrivacyRedactor`）与原地译文覆盖图；Windows 端目前完成了出站发送到 AI、`@path`、后台 OCR 索引、文本处理、顺序粘贴、结构化 OCR 与长图分页，其余本地 Socket 守护进程与图形合成渲染留待后续 Windows 专项按需跟进。
    - **验证状态**：通过 `bash windows/scripts/check-on-mac.sh` 检查全套 `PastePlus.Tests` 单元测试与 `PastePlus.Windows.sln` + `PastePlus.MediaChecks` 编译；Windows x64 实际安装包打包与真机 UI 交互验收待打包后确认。

35. **设置窗口按用途重新归类（与 macOS 同步，随 0.21.0 发布）**：
    - **分区**：侧栏改为 3 组 8 分区，功能组新增「面板」（`panels`，`SettingsWindow.Panels.cs`），「诊断」改为「关于与支持」（`support`，`SettingsWindow.Support.cs`）。`--settings` 仍接受 `diagnostics` / `诊断`，并新增 `updates` / `about`，都会打开「关于与支持」。设置键与已保存的值没有变化。
    - **搬动**：历史面板形态与位置、晾衣杆软硬度、标签栏、待办打开方式与位置、点击外部自动隐藏 → 面板；暂停监听、图片离线文字索引 → 历史与存储 › 记录；录屏保存位置、每次询问、帧率、画面叠加 → 录屏（取消抽屉）；软件更新 4 项、指南、更新日志、反馈 → 关于与支持（侧栏底部只留版本号）；图片导出格式直接显示在通用 › 文件保存；HDR 并入截图 › 高级设置 › 选区与画面；全局快捷键按剪贴板 / 截图与录屏 / 待办与拼图分三组。通用、录屏页不再有「高级设置」抽屉。
    - **红点**：`history_tabs` 归「面板」，`image_export_format` 归「通用」主区域；`SettingsSearchCatalog` 条目随之搬动，旧关键词仍能搜到。
    - **与 mac 的差异**：没有「权限」「AI 与 Agent」分区；「数据位置」仍在历史与存储页，关于与支持不再重复列出数据目录。
    - **验证状态**：只在 macOS 上跑过单元测试与编译检查；尚未在 Windows 真机或 CI 截图中核对（`ui-snapshots.ps1` 已加「面板」「关于与支持」两页）。

36. **GitHub #19 缩略图空白、#20 Print Screen 单键与 `Win+V` 开关（随 0.21.0 发布）**：
    - **#19**：反馈截图里预览框已画出、但没有图，未能复现，按两种可能一起处理。（1）所有本地图片改走 `ImageRendering.FromFile`（文件流 + `SetSourceAsync`），不再把路径拼成 `file://` 网址交给 `BitmapImage.UriSource`；加载失败写日志，历史卡片显示「图片无法显示」。（2）`DibConverter` 遇到声明了透明通道、但全部像素透明度为 0 的 32 位位图时按不透明处理。旧版本已存成全透明的图片不会自动修复，需要重新复制。
    - **#20**：全局快捷键可单独绑定 `Print Screen`（系统只发送“松开”消息，`HotKeyBox` 在 `PreviewKeyUp` 录入；截图面板内快捷键不支持）。被 Windows 截图工具占用时，快捷键页和冲突通知会引导用户去系统键盘设置里关闭；程序只读取 `PrintScreenKeyForSnippingEnabled`，不改系统设置。
    - **接管 `Win+V`（可选开关，默认关闭）**：多名用户提出，改变了 #6 的结论。设置键 `windowsTakeOverWinV`，入口在快捷键页「全局 · 剪贴板」。`Native.Input.WinVTakeover` 只在开关打开时于专用线程安装 `WH_KEYBOARD_LL`，判断逻辑在 `Core.Presentation.WinVKeyFilter`；不改注册表，关闭或退出即恢复。拦下 V 后补发未分配键码 `0xE8`：避免弹出开始菜单，并触发预先注册的 `Win+0xE8` 热键，让面板正常取得前台焦点；注册失败时直接打开面板。前台是管理员窗口时钩子收不到按键，仍会打开系统剪贴板。系统极度卡顿时 Windows 会悄悄摘掉钩子，所以开关打开期间由 `Native.Lifecycle.SessionResumeMonitor` 监听睡眠唤醒和解锁，各重装一次钩子；重装失败只在“原本有效”时提醒。
    - **验证状态**：`PastePlus.Tests` 868/868。CI（Windows Server 2025，run 50957549174，`ui-snapshots.ps1` 第 6、7 步）实际按键确认：`Win+V` 开启后打开面板、焦点进搜索框、不弹开始菜单，重启程序后仍有效，关闭后不再响应；关闭系统占用后单按 `Print Screen` 进入截图；数据目录为 `数据 目录 100%` 时缩略图正常。未验证：Windows 10、睡眠唤醒与锁屏解锁后的重装、安全软件提示。两位反馈者已用 0.21.0-beta.4 确认 #19 与 #20 正常。
37. **面板细节与 macOS 对齐（随 0.21.0 发布）**：
    - **历史工具栏**：「回到最新记录」改用 `Icons.BackToStart`（`E892`），不再像刷新；右侧按钮由 `BuildToolbarActions` 统一构建，卡片栏与晾衣架共用，竖线左边作用于当前卡片，右边作用于整个面板。
    - **托盘面板**：删除、完整历史、设置移到搜索框一行，标签栏独占整行；待办和二维码标签下删除按钮收起，搜索框变宽；每次打开都让当前标签露出来。
    - **待办卡片**：「普通」优先级不再显示标签，标签颜色只表示优先级；编辑、打开链接、删除浮在卡片右下角，悬停或选中时出现，不占标题宽度。
    - **拼图顶栏**：去掉与系统标题栏重复的「拼图」标题。
    - **录屏选项弹层**：限制在屏幕高度内，中间滚动，「取消 / 开始录制」固定在底部（内容约 525 高，150%–200% 缩放的小屏幕此前会超出屏幕）。
    - **没有改**：识别文字窗口。它是独立对话框，文本框可滚动，也没有重复的复制按钮。
    - **验证状态**：单元测试与编译通过；历史工具栏、托盘、待办、拼图和设置新页面已在 CI 截图中核对（Windows Server 2025，run 50957549174 与 50960404887，浅色主题），录屏弹层、倒计时、录制与保存框也已走通。未验证：其他主题下待办悬停按钮的底色，以及高缩放小屏幕上录屏弹层的滚动。
38. **AI 与 Agent（Beta，随 0.22.0 发布）**：补齐 macOS 的 AI 功能，按 Windows 的习惯实现，没有增加依赖和可执行文件。
    - **截图 AI 助手**（`ScreenshotWindow.Agent.cs`，逻辑在 `Core/Agents` 与 `CaptureAgentPlacement`）：`Ctrl+K` 或工具栏 ✦ 打开对话面板，悬停图标出快捷操作（解释、打码、按序号标注、圈重点、翻译）；处理时选区发光、左上角显示引擎和用时，`Esc` 依次收起面板、停止处理、退出截图。一轮结果只占一个撤销节点。
    - **引擎**（`LocalAgentRuntime`）：直接调用已登录的 Claude Code / Codex / Antigravity / Gemini / OpenCode，或 `ModelChatClient` 连接 OpenAI 兼容、Anthropic、本机 Ollama / LM Studio。CLI 从进程 PATH + 注册表里最新的用户 / 系统 PATH + 常见安装目录查找；npm / pnpm 的 `.cmd` 外壳还原成 `node.exe + 脚本`，认不出才走 `cmd.exe`；**提示词一律走标准输入**，不受命令行长度和转义限制；结束、超时、取消时连同子进程树清理，临时截图立即删除。日志只记命令、参数和用时。
    - **设置 › AI 与 Agent**（`SettingsWindow.Agents.cs`）：默认引擎与测试、模型、思考强度、附带画面、发送到 AI 的默认目标与图片尺寸、模型服务增删改与扫描、自定义目标。API Key 存 Windows 凭据库。截图翻译可在「截图 › OCR 翻译服务」改用这些引擎。
    - **发送到 AI**：目标没在运行时，会从开始菜单或商店应用里找到并打开它，提示用户自己粘贴（刚启动的应用可能停在登录页，不自动按键）。
    - **命令行与 MCP**（默认关闭）：`PastePlus.exe cli …` / `PastePlus.exe mcp` 在启动界面之前处理（`AgentConsole`），经仅限当前用户的命名管道交给常驻进程（`AgentInboundHost`）。工具名和参数与 mac 相同，共 9 个；坐标是物理像素。终端里的 `pasteplus` 是放在 `%LOCALAPPDATA%\PastePlusCli` 的批处理：`pasteplus.exe` 与 `PastePlus.exe` 在 Windows 上重名，且 cmd 只在批处理里才会等图形程序结束。
    - **与 mac 的差异**：① 用户已打的马赛克会先画上再识别和发送，mac 发的是原图；② 打码动作同时带文字和矩形时两者都执行，并在有动作没找到位置时提醒用户检查；③ 管道只接受 PastePlus 自己的进程，因此没有 mac 的「允许 / 拒绝调用方」弹窗和授权列表；④ AI 正在打码时不能导出；⑤ 长截图与钉图编辑窗口里不提供 AI 助手。仍未做（非 AI 引擎类）：截屏背景框与窗口顶栏、离线聊天打码、译文覆盖原图。
    - **验证状态**：`PastePlus.Tests` 926/926（新增 58 项）；整个方案编译通过。命令行参数、标准输入和流解析已在 macOS 上用真实的 Claude Code 2.1.355 与 agy 1.6.2 跑通（读图、打码、圈按钮）；Codex 0.178.0 接受了参数，但本机配置的模型地址不通，没有拿到回复；Gemini CLI 未安装、OpenCode 需升级，均未得到回复。CI（Windows Server 2025，run 51096495852）实际运行确认：安装启动、命令行与 MCP 全部工具、中文、自动启动、拒绝其他程序直连；助手从刚加入 PATH 的 npm 外壳找到 CLI，提示词和截图都送到，标注、进度徽章、一次撤销正常；设置页外观正常。安装包比 0.21.0 大约 0.5 MB，连续截图 12 次内存不涨。踩坑：查找引擎期间输入框是收起的，这时取焦点会失败，按键会落到截图快捷键上。未验证：真实账号的 CLI 在 Windows 上登录后的调用、Windows 10、高缩放与多屏、其他主题。
39. **跨设备同步第一期（Beta 功能，随 0.23.0 发布）**：同一局域网或 Tailscale 等组网里的 Mac 与 Windows 直接互传剪贴板，全程加密，不经过我们的服务器。
    - **分层**：`PastePlus.Sync`（协议、配对、连接、传输，纯 .NET，与 mac 的 `PastePlusSync` 逐项对应）→ `Core/Services/SyncController`（接剪贴板、历史和设置）与 `SyncHud`（角落卡片显示什么）→ `Native/Sync`（局域网发现、密钥文件、判断是谁写的剪贴板）→ `SettingsWindow.Sync.cs` 与 `SyncHudWindow.cs`。
    - **没有加入同步的用户**：不创建引擎，不监听端口，不读密钥。
    - **收到的文件**：放在数据文件夹的 `Sync/Received`，跟着历史走：卡片没了就删；合计超过 2 GB 时从最早的开始删，收藏了的保留（`SyncReceivedFiles`）。更改数据位置后由 `HistoryStore.RelocateFiles` 改写历史里的路径。
    - **防火墙**：首次监听端口时 Windows 会询问；没有允许时这台只能主动连别人，两台都没有允许就连不上。设置页和「添加设备」旁边有说明。
    - **不打断粘贴**：正从历史粘贴时收到别处的内容，等 1 秒再写进剪贴板（`WindowsClipboard.IsAboutToPaste`）。立刻写的话，粘贴出去的会变成收到的那份。mac 同样处理。
    - **第二个 Beta 的改动**（起因是用户在两台 Mac 上试用，两端一起改）：
      - 又复制了新内容时，没传完的大内容不再自动取消，后复制的先传；进度按字节更新，带速度和剩余时间；右上角的卡片可以收起。
      - 没传完的内容先在历史里占着位置（`IncomingTransfer` → `HistoryTimeline` → `IncomingCard` / `IncomingTrayItem`）。面板记下的版本号因此有两个：历史的和正在接收的，任何一个变了都要重排；进度变化只刷新卡片上的数字，不重排。
      - 别的工具也在搬运剪贴板时，来源仍写最初复制的设备，也不会把内容当成新复制发回去。`HistoryService.Copied` 的 `LocalCopy.Origin` 由 `SyncController` 填写，入库前最多等 1 秒；`WindowsClipboard.Written` 让同步知道从历史粘贴的内容也已经在剪贴板上。UU 远程的进程加进了 `ClipboardActivity` 的名单。
    - **第三个 Beta 的改动**（两端一起改）：
      - 卡片写明在哪个应用里复制的，前面有来源设备颜色的圆点。Mac 上装了同一个应用时还显示它的图标，Windows 的卡片只写名称。
      - 设备可以改名、换颜色，同组的设备都会更新；颜色没选过时按设备自动分配，互不相同。
      - 设置页的「我的设备」由 `SyncDeviceMap` 画出连线、状态和连上时的动画；页面底部写明支持的连接方式和安全说明。渐变用绝对坐标，起点是线自己的左上角，不是画布。设备本身就是按钮，点了弹出改名、换颜色和移除的小卡片，右键菜单里也有；点别处收起时改好名字，按 Esc 不改。
    - **检查方法**：`Scripts/test-sync-interop.sh` 让两端的核心在 Mac 上真实对连；`PastePlus.Tests` 里 `Sync*` 开头的是单元测试。打包工作流里另有两项在真实 Windows 上跑：`tools/PastePlus.MediaChecks/SyncChecks.cs` 查密钥文件、图片指纹和局域网发现，`scripts/ci/sync-regression.ps1` 操作安装好的应用，和一台模拟的电脑（`tools/PastePlus.SyncPeer`）配对、互传并截图。只改了后者的脚本时，用 `windows-ui-snapshots.yml` 加 `sync_only=true` 和已有的打包编号，约 2 分钟就能重跑。脚本里的测试窗口要在用鼠标点 PastePlus 之前先显示一次，否则系统不让它置顶，会被设置窗口压住。
    - **验证状态**：两端核心对连（配对、互传、断线续传、换钥匙、大文件）与单元测试通过。第二个 Beta 在 CI（Windows Server 2025）上跑通了 `sync-regression.ps1` 的全部步骤，包括第 10 步（线路很慢时，三种历史面板里锁着的卡片和「取消接收」），设置页、角落卡片和截图 `33` 到 `36` 都看过；第三个 Beta 的改名、换颜色、连线状态和卡片来源也在同一套脚本里跑通并看过截图，连上时的动画只在 Mac 上看过。第一个 Beta 在两台真实 Mac 上走 Tailscale 互传通过。未验证：第三个 Beta 在两台真实 Mac 上的复测；用户自己的 Windows 电脑上的防火墙询问、Windows 10、高缩放与深色外观、和 Mac 在同一个 Wi-Fi 里互相找到。
40. **指定发给一台设备（Beta 功能，随 0.23.0 发布）**：在历史里拎起卡片，工具栏变成一排设备，松手就发；也可以右键「发送到设备」、多选后一起发，或在「快捷键 › 快捷操作」里给常用的设备绑一个。规则和协议见设计文档「指定发给一台设备」。
    - **分层**：`OutgoingDeliveries`（一次发送从开始到送达的状态）→ `SyncController.Send` → `DeviceBar`（三种面板共用的流程，只在界面线程用）→ `DeviceBarWindow` 与 `DeviceChip`（盖在工具栏上的透明小窗和里面的设备）。`DeviceMenu` 是右键和多选入口，`OutgoingBadge` 是原卡片上的进度，`SyncHud` 负责快捷键发送和收到时的角落提示。位置计算在 `DeviceBarLayout`，拎起来的图在 `CardPicture.cs` 里合成，都有单元测试。
    - **拖拽合成一份**：`RecordDrag` 管从拎起到落地，晾衣架原来那套也换成了它；面板只需实现 `IDeviceBarHost`。结束回调不一定送达，所以每次拖拽有会话编号，面板隐藏、换形态时直接复位。
    - **松在别处**：目标应用自己收下最优先；没收下时，落在面板范围内（晾衣架也算）、桌面、任务栏或资源管理器上等于放回去，其余应用改为粘贴（`ClotheslineDropPolicy.TakesPaste`）。晾衣架粘贴后不收起，和对方自己收下时一样；卡片栏和托盘列表照旧收起。mac 放弃时卡片会从松手的地方飞回原位，Windows 只在原处复原。
    - **没有加入同步的用户**：不建设备栏的窗口，右键和多选里没有入口。卡片栏和托盘列表仍然多了一项能力：可以直接拖到别的应用里。
    - **设备栏自己接收拖放**：它是单独的窗口，`DragOver` 决定哪台亮起，只有能收的设备才返回「可以放」。拖动时只有设备这一块接收鼠标，旁边留给下面的面板和应用；松手后整个窗口让鼠标穿过去。
    - **与 mac 的差异**：① 拎起来的图由系统拖放显示，停到设备上时换成一张小图（`DragUIOverride`），没有缩小的过渡动画；松手后由设备栏画着它飞进图标；② `OutgoingBadge` 没有阴影，用描边和底色区分；③ 鼠标和笔的拖动由 `DragStarter` 自己发起，不用系统的 `CanDrag`，按 Esc 才能马上取消；手指仍走系统的长按拖拽，托盘列表里手指只用来滚动。
    - **验证状态**：CI 的 Windows Server 2025 上，`sync-regression.ps1` 按住鼠标在三种面板里逐步走过：拎起、靠近、移开、按 Esc 取消、再拖一次松手、进度转到原卡片、送到，另一台收到的内容逐字节一致。单条文字、右键、两条一起拖、对方关了接收、对方离线、拖进别的应用和快捷键也各走一次。卡片栏和晾衣架开着系统动画，托盘列表关着（「减弱动态效果」的样子）。还没有验证：手指拖动、Windows 10、高缩放、深色和其他主题、用户自己的电脑。
41. **Windows 调试自控通道、控件树检查与通用 UI 交互（分支 `cindy/noble-hodgkin`）**：对齐 macOS `PASTEPLUS_DEBUG_TOOLS` 隔离机制，为 Windows 端补齐基于命名管道（JSON-RPC 2.0 NDJSON + 256 位会话令牌 + `CurrentUserOnly`）的自调试控制通道与 `pasteplus-debug-cli` 工具，并重点实现 WinUI 3 全窗口控件树检查与通用交互能力。
    - **零正式包侵入**：在 `Directory.Build.props` 中仅于 `Debug` 配置或显式传入 `-p:PastePlusDebugTools=true` 时定义 `PASTEPLUS_DEBUG_TOOLS`；正式版 `Release` 完全不编译任何调试代码。`scripts/build.ps1`（新增 `-DebugTools` 开关）与 `scripts/release.ps1` 均加入二进制字符串门禁，正式包命中任意调试标识即中止打包。
    - **Core 协议与选择器（`PastePlus.Core/DebugTools/`）**：`DebugLaunchOptions`（`--control-plane` / `--data-dir` / `--instance-id` / `--no-hotkeys` / `--no-clipboard-monitor` / `--no-updates` / `--demo-seed` / `--reset-seed`）、`DebugDataDirectoryPolicy`（防正式目录重叠 + `.pasteplus-debug-data` 标记文件）、`ControlPlaneProtocol`（无反射 AOT 安全 JSON-RPC 2.0 与 `DebugSecretRedactor`）、`UiNodeSnapshot` / `UiSelector`（按 `ref`/`window`/`automationId`/`name`/`text`/`type`/`role`/`interactive`/`index` 查询与树裁剪）、`UiKeySpec`（组合键解析）与 `DebugControlClient`。
    - **控件树检查与通用交互（`PastePlus.App/DebugTools/` + `PastePlus.Native/DebugTools/`）**：`DebugUiTreeInspector` 遍历全部活动 PastePlus 窗口（含 `VisualTreeHelper.GetOpenPopupsForXamlRoot` 打开的 Popup/Flyout/Dialog），输出 `ref` 句柄、DIP 与物理屏幕坐标、语义状态与支持动作列表；`DebugInteraction` 经 `ConditionalWeakTable` 为 `PanelControls` 自绘 `Border` 控件（`IconButton`/`FilterPill`/`ActionPillButton`/`SegmentedControl`）挂接调试点击与选中状态；`DebugUiInteractor` 实现 `ui.windows` / `ui.tree` / `ui.query` / `ui.inspect` / `ui.wait` / `ui.click` / `ui.hover` / `ui.drag` / `ui.setText` / `ui.setValue` / `ui.toggle` / `ui.select` / `ui.focus` / `ui.scroll` / `ui.key`（进程内语义调用优先，自绘/输入模式回退 `DebugInputInjector` 虚拟桌面坐标 `SendInput`），并同步支持 `state.dump` / `panel.show` / `panel.hide` / `settings.patch` / `capture.self` / `clipboard.search` / `todo.*` / `pin.clear` / `seed.reset` / `diag.tail` / `app.quit`。
    - **CLI（`windows/tools/PastePlus.DebugCli/`）**：独立控制台程序 `pasteplus-debug-cli`，支持 `status`/`windows`/`tree`/`query`/`inspect`/`click`/`hover`/`focus`/`set-text`/`set-value`/`toggle`/`scroll`/`key`/`wait`/`show`/`hide`/`capture`/`rpc`/`quit`。
    - **验证状态**：已完成双 Orca Worker（`gemini-4-neon` + `gemini-4-carbon`）全分支审查并修复全部 2 项 macOS P0 与 11 项双端 P1 问题（含 `Directory.Build.targets` 修复使不带 `-c Debug` 的 `dotnet test` 实际执行 `DebugToolsTests`、`DebugSecretRedactor.SearchResultPreview` 防侧信道脱敏、Native AOT `.As<T>()` COM 查询、UTF-8 + UTF-16LE 双编码门禁、异步双击、单实例锁前移、管道原子就绪与取消传播）。macOS 上 `bash windows/scripts/check-on-mac.sh` 与 `dotnet test --filter DebugToolsTests`（8/8 通过）均 0 错误、0 代码告警；常规 Release 产物 UTF-8/UTF-16LE 双编码零调试符号校验通过（`WIN_RELEASE_HITS=0`），macOS 端已通过实机 `PastePlus` + `pasteplus-cli` 端到端 SwiftUI 控件树与交互验证（点击、开关切换、搜索绑定更新全部生效，`MACOS_RELEASE_HITS=0`）。Windows x64 打包与实机运行时控件树/交互验收待在 Windows 环境或 GitHub Actions runner 完成。
42. **Windows 双击偶发无法直接粘贴 & 文件重命名框粘贴失焦新建 txt 修复（GitHub Issue #31，分支 `fix/windows-paste-focus`）**：
    - **根因与修复一（粘贴目标追踪与切回前台加固）**：
      - 新增 `Core.Presentation.PasteTargetPolicy`：统一粘贴目标解析顺序（当前外部前台 › `_lastExternalTarget` › 已有目标），将切回超时由 `150ms` 放宽至与 macOS 一致的 `500ms`（`120ms` 补切一次、真正发生前台切换后留 `15ms` `WM_SETFOCUS` 缓冲），允许同进程归属弹窗/子窗口激活匹配，并在桌面（`Progman`/`WorkerW`）焦点处于 `Edit` 行内重命名输入框时将其保留为有效粘贴目标。
      - `HistoryWindow`（卡片栏与晾衣架）、`TrayWindow`、`App` 补齐 `_lastExternalTarget` 兜底（覆盖托盘入口、滑出动画期间重开及焦点瞬时为空场景）、全形态开启 `ForegroundWatcher` 目标跟踪、双击直传卡片记录并增加 `_pasting` 防重入锁。
      - `PasteTarget` 新增 `PrepareForegroundTransfer`（若面板处于激活态，先趁本进程仍持有前台权限调用 `AllowSetForegroundWindow` + `SetForegroundWindow` 让渡焦点再隐藏面板），切回失败时补上 `AttachThreadInput` + `BringWindowToTop` 回退（对齐 `WindowHelper.BringToForeground`），并在空目标/窗口失效/超时/发送不足时记录目标与实际前台窗口诊断信息。
    - **根因与修复二（快捷键呼出历史/跟随光标/收藏夹面板改为非激活展示，根治 Issue #31）**：
      - 快捷键呼出的 `HistoryWindow`（卡片栏 / 晾衣架）、`TrayWindow`（跟随光标）与子弹窗 `FolderGridWindow` 默认以 `WS_EX_NOACTIVATE` + `AppWindow.Show(activateWindow: false)` 展示（前台为管理员窗口或输入钩子受阻时自动回退常规激活态；手动启动与单实例唤起保持激活态，兼容 `history-tab-regression.ps1`）。
      - 新增 `Native.Input.NonActivatingPanelInputMonitor`（仅在非激活面板显示期间挂载 `WH_KEYBOARD_LL` + `WH_MOUSE_LL`，激活或隐藏即卸载）与 `PanelKeyPolicy.ClassifyNonActivatingKey`：方向键、`Enter` / `Shift+Enter`、`Esc`、`Tab`、`Ctrl+1..7` 与面板快捷键均在不抢焦点的前提下执行；点击外部或切走前台自动收起；点击搜索框、`Ctrl+F`、卡片栏/托盘直接打字（激活后补发首个按键兼容中文 IME）或打开右键菜单/编辑器/确认框时平滑切换回激活态。
    - **验证状态**：
      - macOS：`bash windows/scripts/check-on-mac.sh` 全部通过（`PastePlus.Tests` **1400/1400**，新增 `PasteTargetPolicyTests` 16 项；Debug / Release / DebugCli / MediaChecks 0 警告 0 错误）。
      - Windows 11 真机（`win-test`，Build 26200，x64）：使用 `.\scripts\build.ps1` 编译 Native AOT 正式版 `publish\win-x64\PastePlus.exe`（33,477,120 字节，零调试标识门禁通过），在 Session-1 真实桌面下实测通过：卡片栏 / 晾衣架 / 跟随光标三种形态在 Windows 文件资源管理器 `F2` 重命名状态下呼出均保持 `fgStillExplorer=True` 与 `focusStillEdit=True`，鼠标双击与键盘 `→` + `Enter` 均直接贴入改名框并重命名为 `956281.txt`；同一编辑器连续 10 次双击粘贴 10/10（Debug + Native AOT 正式版均通过）；滑出动画中重开、任务栏前台 `_lastExternalTarget` 回退、点击搜索框与直接打字激活搜索再回贴、`Esc` 与外部点击收起均通过；官方 CI `scripts/ci/history-tab-regression.ps1`（120 次 `Tab`/`Shift+Tab`）在 Native AOT 正式版上通过；全程日志 0 `[ERROR]`、0 `[WARN]`。
43. **对齐 macOS v0.30.3：全历史面板沉浸式记录预览、键盘快捷发送到设备 & 简化设备栏、裁剪图命中测试加固（分支 `cindy/inspiring-engelbart`）**：
    - **全历史面板沉浸式记录预览**：
      - **Core（`PastePlus.Core/Presentation/RecordPreview.cs` + `RecordPreviewMarkdown.cs`）**：实现 Windows 向下坐标系 `RecordPreviewStage`（卡片栏/晾衣架按边缘在上方/下方/左/右，托盘/跟随光标选屏幕空侧）、`RecordPreviewLayout`、`RecordPreviewKeys`（`Space` / `Ctrl+Y` / `Esc` / `Ctrl++`/`-`/`0` / `PageUp`/`PageDown` / `Alt+↑`/`↓` / `Ctrl+C` 复制选区）、`RecordPreviewImagePolicy`（自适应比例、长截屏 92% 宽度、双击 100%/200%、40M 像素上限与分级缩放解码）、`RecordPreviewText`（Markdown 自动识别、忽略大小写搜索匹配、UTF-16 代理对安全长行折行、文本文件编码读取）与 100% Native AOT 安全的纯 C# Markdown 解析器（支持 YAML front matter、标题、段落、代码块、引用、嵌套/任务列表、表格、加粗/斜体/行内代码/删除线/链接与不发起网络请求的图片占位）。
      - **App（`RecordPreviewModels.cs` + `RecordPreviewWindow.cs` + `RecordPreviewController.cs` + `HistoryWindow.Preview.cs` + `TrayWindow.Preview.cs`）**：全应用复用单一 `WS_EX_NOACTIVATE` 非激活预览窗（`SetBorderAndTitleBar(true, false)` + `UseDarkTitleBar` 避免无边框 `WS_DLGFRAME` 白边，不抢夺粘贴目标或面板焦点）；图片全幅铺满且随缩放自适应扩展窗口并渐进提清，文本/Markdown 沿用 5 套主题表面并按字数收缩、支持搜索高亮、看原文/看排版切换、选区复制与平滑滚动；文件记录展示清单与「在资源管理器中显示」「打开」；鼠标移入窗内才浮现的圆角悬浮浮条（按面板相对方向贴边，窄宽/矮高时按优先级依次收起元信息、缩放组、缩放按钮）；全历史面板（卡片栏、晾衣架、托盘/跟随光标）统一支持悬停小眼睛按钮、右键「预览」、`Space` / `Ctrl+Y` 开关、方向键切换连看、拖拽卡片让位以及跨面板隐藏隔离（隐藏其一绝不误关另一面板打开的预览）；搜索框聚焦时用方向键选中记录后按 `Space` 仍触发预览（`_isBrowsingResults` 跟踪，重新输入即交还搜索框），且与 Issue #31 非激活焦点交接完全兼容（`PanelKeyPolicy.ClassifyNonActivatingKey`）。
    - **键盘快捷发送到设备 & 简化设备栏**：
      - `DeviceBarLayout.cs` 新增 `DeviceBarKeys`（卡片栏/晾衣架 `↑` 或 `Ctrl+↑`，托盘/跟随光标 `Ctrl+↑` 打开；`←`/`→` 选设备、`Enter` 发送、`1`–`9` 按序号直发、`↓`/`Esc` 关闭、其余打字键关闭并交回面板），并在 `Sync/last-device.id` 持久化上次发送设备。
      - `DeviceBarWindow.cs` / `DeviceChip.cs` / `DeviceBar.cs` 视觉简化：整条设备栏共享单层半透明底板与一枚跟随移动的强调色高亮胶囊，去除单个设备独立边框/阴影/在线圆点；送达/失败后环形进度淡出只留实心图标；键盘选设备时在可发送设备旁显示等宽序号且支持鼠标直接点击发送。
    - **收藏/历史裁剪图点击遮挡排查（对齐 macOS `1d41b57`）**：WinUI 3 的 `Image`（`Stretch.UniformToFill`）默认裁剪在自身布局槽位内，不存在 SwiftUI `.aspectRatio(.fill).clipped()` 溢出拦截相邻卡片命中测试的问题；但仍对 `GroupCard`、`FolderGridWindow` 及 `TrayWindow`（3 处）全部 `UniformToFill` 缩略图显式设置 `IsHitTestVisible = false` 做防御性加固。
    - **平台合理差异**：快捷键按 Windows 习惯用 `Ctrl+Y` / `Ctrl+↑` / `Ctrl++`/`-`/`0` / `Alt+↑`/`↓` / `Ctrl+C`（对应 macOS `⌘`/`⌥`）；图片缩放支持 `Ctrl+滚轮`、双击、浮条与键盘快捷键（无 macOS 触控板双指捏合手势）；Markdown 排版用 WinUI 3 `RichTextBlock` + 原生表格/引用/任务框组合实现（无反射，Native AOT 安全）。
    - **验证状态**：
      - macOS：`bash windows/scripts/check-on-mac.sh` 全部通过（`PastePlus.Tests` **1430/1430**，新增 `RecordPreviewTests`、`DeviceBarLayoutTests` 键盘规则与 `PanelKeyPolicyTests` 非激活路由回归测试；Debug / Release / DebugCli / MediaChecks 0 警告 0 错误）。
      - Windows 11 实机（x64，隔离调试数据目录 + Session-1 真实桌面）：`PastePlus.Tests` **1430/1430** 全过；卡片栏、晾衣架与托盘/跟随光标三种形态实测通过并逐张人工看图复核——图片全幅预览（640×400）与 `Ctrl++` 放大窗口扩展（1000×625）、短文本自动收缩（572×70）、Markdown 排版与「看原文」切换、搜索框聚焦方向键+`Space` 打开预览与搜索词高亮、`Esc` 关闭预览保留面板、隐藏历史面板不误关托盘预览、深色（Midnight）与浅色（Paper）主题视觉、卡片栏/晾衣架 `↑` 与托盘 `Ctrl+↑` 键盘简化设备栏及 `←`/`→`/`Esc` 全部通过，当前轮日志 0 `[ERROR]`。待人工在真机手测确认：真实鼠标悬停触发卡片/托盘小眼睛按钮、真实鼠标移入预览窗显隐悬浮浮条、图片 `Ctrl+滚轮` 缩放与鼠标拖拽平移。
44. **双端统一「钉图双击自定义行为」与右键菜单动态双击标注（分支 `cindy/cheerful-feynman`）**：
    - **共享设置键与枚举**：新增 `PinDoubleClickAction` / `PinDoubleClickPolicy`（JSON 键 `pinDoubleClickAction`，默认 `editAnnotations` 重新编辑，向后兼容旧配置缺省与非法值回落），覆盖 9 项双端对齐预置动作：`editAnnotations`（重新编辑）、`closePin`（关闭钉图）、`actualSize`（恢复原始尺寸 100%）、`copy`（复制）、`download`（下载）、`saveAs`（另存为…）、`recognizeText`（识别文字）、`toggleClickThrough`（鼠标穿透）、`none`（无操作）。
    - **设置入口**：在 **设置 › 快捷键 › 高级设置** 新增「钉图」分组与「双击」下拉选择（接入高级设置已自定义计数、恢复默认快捷键复位与 `SettingsSearchCatalog` 跨语言搜索跳转）。
    - **双击派发与交互边界**：`PinWindow` 按最新配置动态派发左键双击，在点击穿透态、按住修饰键（Ctrl/Alt/Win）、右键菜单/新建收藏夹浮层打开或触控捏合中安全拦截不误触，触发前释放拖拽与指针捕获；默认「重新编辑」在不可编辑钉图上保持原有 100%↔150% 智能缩放回落，非图片钉图配置 OCR 时安全忽略。
    - **右键菜单动态标注**：`PinDoubleClickPolicy.FormatMenuTitle` 按菜单项原文本与快捷键提示动态拼接（带快捷键项合并至同一对括号，如 `关闭钉图（Esc / 双击）` / `Close Pin (Esc / Double-click)`；无快捷键项直接追加 `下载（双击）` / `Download (Double-click)`，无重复括号；设为「无操作」时不标注），切换设置后已打开的钉图下次右键立即生效。
    - **验证状态**：macOS 上 `PastePlusCoreBehaviorTests`、`swift build --product PastePlus` 与 `bash windows/scripts/check-on-mac.sh`（`PastePlus.Tests` **1434/1434**，Debug/Release/DebugCli/MediaChecks 0 警告 0 错误）全绿通过；Windows 11 x64 真机跑通 `PastePlus.Tests` **1434/1434** 与隔离调试桌面端实机验证（中英文设置页排版与下拉切换、已打开钉图切换设置后右键菜单即时更新 `关闭钉图（Esc / 双击）` / `Download (Double-click)` / 无操作去标注，以及双击 `none` 保持打开、`closePin` 立即关闭）。
45. **双端大图预览内存回收修复（`windows-v0.26.2` / build `68`，提交 `ecce556`）**：
    - **`RecordPreviewWindow` 显式释放原生位图**：跟踪高清大图解码与文件缩略图创建的 `SoftwareBitmapSource`，在 `ClearContent()`、`Present()` 切图、`Destroy()` 及异步解码/缩略图取消与过时分支中先将 `Image.Source = null` 解绑再显式调用 `Dispose()`，避免最高 40MP 原生表面依赖 Gen2 GC/Finalizer 滞留；并接入 `LiveObjects.Track("预览")` 与完整事件/引用清理。
    - **`RecordPreviewController` 3 秒静置销毁与内存修剪**：新增 `RecordPreviewIdleReleaseState` 状态机，关闭预览且退场完成后 3 秒内未重开时自动销毁预览窗并触发 `MemoryTrim.Schedule()`（即使历史面板/托盘保持打开或钉住）；3 秒内重开立即取消计时器无缝复用窗口，宿主面板隐藏满 2 秒提前释放时自动作废旧令牌。
    - **验证状态**：macOS 上 `bash windows/scripts/check-on-mac.sh` 全绿通过（`PastePlus.Tests` **1435/1435**，新增 `IdleWindowReleaseStateSchedulesCancelsAndPreventsDoubleDestroy`，Debug/Release/DebugCli/MediaChecks 0 警告 0 错误）；Windows 11 x64 真机跑通 `PastePlus.Tests` **1435/1435**、Native AOT Release 正式版编译（`scripts\build.ps1`）及隔离调试桌面端大图预览实机回归（3 张 4800×3200 PNG 放大/切图峰值 Private 407.0 MB，3 秒内秒重开正常，仅关预览保留历史面板 3 秒静置后预览窗自动销毁且触发 `MemoryTrim` 回落至 105.9 MB、托管堆 62.8 MB → 1.2 MB、`LiveObjects` 0 泄漏、日志 0 `[ERROR]`）。

界面规格（字号、间距、圆角、配色、动效、交互、文案和取舍原则）整理在 [DESIGN.md](DESIGN.md)，数值来自 mac Swift 源码；
两者不一致时以 mac 源码为准并修正 DESIGN.md。文末有 Swift ↔ C# 文件对照。

### UI 待打磨

做功能时注意到、但这次没处理的界面细节记在这里（哪个界面、哪里不满意、可能的做法），留给 UI 审查统一处理。处理完就删掉。

- 全部 5 套主题形态 × 9 套配色（`Standard`: `ink` / `paper` / `sakura`、`Glass`: `glassLight` / `glassDark`、`Cyberpunk`: `cyberNight`、`Pixel`: `pixelNight`、`Brutalism`: `brutalDark` / `brutalLight`，含全形态通用表面不透明度滑块与 `DesktopAcrylicBackdrop`、像素硬偏移阴影与直角、粗野主义无阴影高对比）及收藏夹界面（`FolderGridWindow`、`GroupCard`、`GroupEditorView`、`TrayWindow` 收藏夹网格）：当前仅完成 macOS 上单测与编译检查，尚未在 Windows 真机或 CI 截图（`ui-snapshots.ps1`）中核对各主题的视觉层次、字体行高、网格内边距、晾衣架错开纸片层次及 `FolderGridWindow` 弹出定位。
- 晾衣架收起胶囊中的当前筛选标签胶囊对齐，以及 `glass` 主题（`DesktopAcrylicBackdrop`）下 `FolderGridWindow` 拖拽半透明（`LWA_ALPHA = 64`）效果：需在 Windows 真机或 CI 截图中核对视觉表现。
- 设置中心、待办与二维码、拼图、识别结果弹窗、同步提示窗这一轮改版只在 macOS 上做过单测和编译检查，**Windows 真机全部未验证**。要看的点：
  - 设置 812×600 和最小 700×460 下各页有没有裁切或行内说明被省略得看不懂（尤其英文）；快速操作 / 快速预设两行规则在最小宽度下放不放得下。
  - 设置里确认框的焦点圈和 `Esc`、撤销条位置、下拉菜单打勾、搜索框 ↑↓ Enter Esc 和跳转高亮、中文输入法组词时的按键。
  - 待办窗口：快捷键开关 / 切页 / 叫到前面，失焦自动隐藏与钉住、弹出框、保存对话框的配合，从别的应用按住左键往待办 / 二维码窗口拖入内容时保持不收起（未拖入直接松开则正常收起），编辑框内容在隐藏后是否还在，最小尺寸在高缩放下是否正确。
  - 拼图最小尺寸、比例下拉、移除按钮、`Esc` 两段退出、切换语言，右栏版式 / 风格 / 色板 / 文字链接的键盘 Tab、方向键切换与焦点框；长图分页对话框的下拉。
  - 外观设置页主题形态卡与配色芯片的键盘 Tab、方向键切换、焦点框及读屏选中态。
  - 识别结果弹窗在深浅主题和英文下顶栏是否放得下。
- `PastePlus.Native/Windowing/MessageBoxes.cs` 主程序已经不用，但安装程序（`PastePlus.Installer`）还在引用，不能删。
- 历史面板卡片栏在 1024 宽屏幕 + 英文界面下，工具栏最右侧的「关闭」按钮会被裁掉（`Esc` 仍可关闭，0.21.0-beta.3 就有）：窄屏时可以收起计数胶囊或缩短搜索框。

---

## 3. 踩过的坑

### WinUI 3（纯代码、无 XAML、unpackaged）

| 现象 | 原因与做法 |
| :--- | :--- |
| 一启动就崩，事件查看器：`Microsoft.UI.Xaml.dll`，`0xc000027b` | 没有 App.xaml 时 XAML 编译器不生成类型元数据。`App` 必须实现 `IXamlMetadataProvider`，转给 `XamlControlsXamlMetaDataProvider`（见 `App.cs`） |
| 发布版一启动就崩：`Cannot locate resource from 'ms-appx:///Microsoft.UI.Xaml/Themes/themeresources.xaml'` | 没有 .xaml 文件时 `dotnet publish` 不复制本项目的 `PastePlus.pri`。csproj 里的 `PublishProjectPri` 目标负责补上 |
| Native AOT 下 `(Style)Application.Current.Resources[...]` 抛 `InvalidCastException` | 原生创建的对象在 AOT 下只投影成 `DependencyObject`。用 `.As<T>()`（`WindowChrome.Style`）；托管代码自己 `new` 出来的对象强转没问题 |
| WinAppSDK 2.6.4 里没有 `TitleBarTheme` | 标题栏深浅色用 DWM `DWMWA_USE_IMMERSIVE_DARK_MODE`（`WindowHelper.UseDarkTitleBar`），并在 `ActualThemeChanged` 时同步 |
| 设定的窗口高度放不下内容，底边被裁 | 系统边框会占客户区。按 `AppWindow.Size - AppWindow.ClientSize` 补足（`HistoryWindow.PlaceOnCursorDisplay`） |
| 发布目录 195 MB | 元包 `Microsoft.WindowsAppSDK` 会带进 AI / ML / Search / Widgets。只引用 `Microsoft.WindowsAppSDK.WinUI`；`CopyOutputSymbolsToPublishDirectory=false` 去掉 PDB |
| macOS 上编译检查报“需要引用 Microsoft.WindowsAppSDK.Runtime” | 非 Windows 上 `WindowsAppSDKSelfContained=false`，csproj 里只在非 Windows 条件下引用 Runtime 包，不影响 Windows 发布 |
| 透明背景画成黑色、创建系统 Compositor 失败 | WinUI 的队列是 `Microsoft.UI.Dispatching`，还需创建并保留 `Windows.System.DispatcherQueue`；透明画刷配合屏幕外空区域的 DWM blur-behind 才能逐像素合成 |
| 图片拖放在 `SetStorageItems` 抛 `Failed to create a CCW` | 应用工程要打开 `AllowUnsafeBlocks`，生成器才会为 `List<IStorageItem>` 写出封送代码。打开后文件和多张图片都用 `SetStorageItems` 带走；单张图片仍用 `SetBitmap` |
| 拎起卡片时应用直接退出，`0xC000027B`（`-1073741189`），日志里没有任何错误 | 两件事叠在一起。① 有 `RenderTransform` 的元素不能再设 `OpacityTransition`，会抛 `UnauthorizedAccessException`；变淡改用 `Motion.To(元素, "Opacity", …)`。② 异常发生在 `async` 事件处理的 `await` 之后，已经不归界面框架管，会让进程直接退出。这类位置要自己 `try/catch` 并写日志 |
| 显示图片时应用偶尔直接退出，`0xC000027B`，堆栈里有 `AsyncCopyToSurfaceTask::CopyOperation` | `SoftwareBitmapSource.SetBitmapAsync` 返回时像素还没有上传，界面第一次显示它时才在后台读。`SoftwareBitmap` 交出去以后不能 `Dispose`，留给回收（`ImageRendering.FromPixelsAsync`） |
| CI 的截图里没有任何动画 | GitHub 的 Windows 默认关着系统动画，`Motion.IsEnabled` 为假，动画那部分代码一行都没有跑。脚本启动应用前用 `SPI_SETCLIENTAREAANIMATION` 打开 |
| CI 里应用崩溃，只有退出码，看不出在哪 | `scripts/ci/crash-dumps.ps1`：`Enable-CrashDumps` 打开系统的本地转储，失败时 `Show-CrashDumps` 用调试器打印堆栈，没有调试器就把转储放进截图产物里 |
| `DisplayArea.FindAll().Select(...)` 枚举抛 `InvalidCastException` | 当前 WinRT 集合枚举投影不可用，用 `Count` 和索引读取显示器，不经 LINQ 枚举原生集合 |
| `FileSavePicker.FileTypeChoices.Add` 在 AOT 下无法为 `List<string>` 创建 CCW | 截图第一阶段直接写系统下载目录，文件名包含时间和 UUID，并用 `CreateNew` 防止覆盖 |
| 从隐藏托盘打开后粘贴目标变成系统托盘 | Windows 11 隐藏图标窗口类名为 `TopLevelWindowForOverflowXamlIsland`，与旧 `NotifyIconOverflowWindow` 一起排除，沿用之前激活的外部应用 |
| 拖动时按 Esc，面板关了或者没有任何反应，松手后文件落到了下面的桌面上 | 鼠标不动时系统的拖动不会因为 Esc 结束，`CanDrag` 开始的拖动又没有办法取消。改由 `DragStarter` 调用 `StartDragAsync`，钩子看到 Esc 就取消这次操作；被取消时没有 `DropCompleted`，要自己收尾。同一次按键随后还会送到面板，`TakesEscape` 让面板不要跟着关掉 |
| 按 Esc 取消拖放后反而模拟粘贴 | 系统拖放循环会消费 `GetAsyncKeyState` 的低位；只在拖拽期间装低级键盘钩子记录 Esc，结束即卸载；面板的 Esc 快捷键在拖拽期间也不执行关闭 |
| 0.9.2 双击即弹「启动失败：Index was outside the bounds of the array」 | 筛选列表加了一项，平行的颜色数组没跟着加（`HistoryWindow.BuildFilters`）。这类只在界面创建时才会触发的错误，macOS 上编译和单元测试都发现不了；x64 workflow 的冒烟测试会安装并启动一次，看 20 秒后进程是否还在、日志有无 `[ERROR]` |
| Velopack `Setup.exe --installto` 指向非空目录时，把整个目录改名后替换 | 安装程序只交出空目录、不存在的目录或已有的 PastePlus 安装目录；选中整个盘或有其他文件的文件夹时在里面建 `PastePlus` 子文件夹（`FolderLocations.Resolve`） |
| 晾衣架等透明窗口底色不透明（白 / 黑），阴影在窗口区域边缘被截断 | 只用 DWM blur-behind 在部分机器上无效。第一次显示前加 `WS_EX_LAYERED`、**不要**调用 `SetLayeredWindowAttributes`，再配透明 SystemBackdrop（`FloatingWindow.Prepare`） |
| 阴影在元素边缘被生硬切断 / 出现深色矩形 | 把 `RoundedShadow` 的 LayerVisual 放大到元素外会把整块范围画成深色矩形，不要这样做；透明分层窗口里合成阴影也会画成深色块，那类窗口（晾衣架）不加阴影 |
| 晾衣架格子被移除后仍可能收到入场 / 指针回调 | 入场计时器用 `UiTimer` 并退订，移除前停止 Composition 动画，后续指针回调不再启动动画；筛选刷新重建格子，同查询重开才复用整排。连续 Tab 的用户闪退仍待 Windows 回归确认 |
| 无边框 WinUI 窗口客户区比窗口小 6px，全屏遮罩里的冻结画面错位、边缘一圈白框 | OverlappedPresenter 保留 3px `WS_DLGFRAME`，改样式会被改回。全屏遮罩把窗口外扩让客户区盖住屏幕；小浮窗用窗口区域裁掉细框 |
| 1080p 截图贴图后文字比屏幕略糊，PNG 尺寸却正确 | 原始尺寸贴图仍按工作区缩小；全屏选区 + 默认留白 + 任务栏会让 100% 变成约 91.49%。截图贴图初始始终保留原始像素，超出的部分允许拖动；历史预览才自动适配工作区。图片直接用 `Image` 填充目标像素矩形，避免在原始像素与有效像素之间再套 `Viewbox` |
| 录出的 MP4 上下颠倒 | Media Foundation 把未压缩 RGB 帧当作自下而上。输入类型设正的 `MF_MT_DEFAULT_STRIDE`（宽 × 4）声明自上而下，不用再翻转像素（`MediaWriter`），MediaChecks 有方向检查 |
| 连续截图后私有内存一直涨（每次约 1.5 MB，闲置不回落） | WinUI 每新建、关闭一个窗口都会留下一些原生内存。截图遮罩改成每块屏幕一个隐藏复用的宿主窗口（`CaptureHost`），截图状态仍每次新建；宿主按屏幕位置和 DPI 配对复用，不让隐藏窗口换到缩放不同的屏幕 |
| CI 截图里看不到录屏浮条、倒计时和选区框 | 它们设置了 `WDA_EXCLUDEFROMCAPTURE`，截屏同样截不到；CI 设置 `PASTEPLUS_CAPTURE_VISIBLE=1` 跳过排除 |
| PowerShell 7 的 `Start-Process -Wait` 一直不返回 | 它会等整个进程树，Velopack 装完启动的 PastePlus 不会退出。用 `-PassThru` 再 `WaitForExit(毫秒)` |
| Windows 11 23H2（22631）等系统启动即崩：`AppWindow.IsShownInSwitchers` 抛 `NotImplementedException`（`SetShownInSwitchers failed.`） | WinAppSDK 2.6.4 的 `AppWindow.IsShownInSwitchers` 在旧版 Windows 上可能返回 `E_NOTIMPL`。统一收口到 `WindowChrome.HideFromSwitchers`：首次失败捕获异常并缓存降级标记，回退到 Win32 `WindowHelper.HideFromSwitchers`（加 `WS_EX_TOOLWINDOW`、去 `WS_EX_APPWINDOW` 并 `SWP_FRAMECHANGED`） |
| `RenderTargetBitmap.RenderAsync` 对含负偏移大子元素 + `Clip` 的 `Canvas` 渲染时，把整张子元素包围盒缩小进目标尺寸并产生透明偏移，偶发 1px 舍入差异 | WinUI `RenderTargetBitmap` 按未裁切视觉子树包围盒计算源尺寸后再按指定宽高缩放（Issue #9：1920×1080 底图在 913×430 选区被缩成 434×171）。导出容器绝不能依赖负偏移 + `Clip` 裁切大底图；改为预先按选区裁剪位图 + `CaptureExportLayout` 为贴边标注预留外边距渲染后再裁回选区，且 `ImageRendering.RenderPixelsAsync` 容忍 ±2px 舍入微调 |
| 运行期间弹出 `PastePlus.exe - 快速异常检测失败`，点确定后主程序仍在运行 | 常见于二次启动 / 自动更新重启时另一个 `PastePlus.exe` 触发 Native AOT 快速失败：（1）主实例与二次实例权限不同时 `new Mutex` 抛 `UnauthorizedAccessException` 且 `Main` 无顶层捕获；（2）Velopack `ApplyUpdatesAndRestart` 在 WinUI 3 UI 回调中直接调用 `Environment.Exit(0)` 强退，打断 XAML/WinRT 正常退出。现在 `SingleInstance.TryAcquire` 捕获 `UnauthorizedAccessException`、`RestartForUpdate` 改用 `WaitExitThenApplyUpdates(..., restart: true)` + `Shutdown()` + `Exit()`、`Program.Main` 补顶层异常日志兜底 |
| 截图 OCR 弹窗（`TextResultDialog`）内 `TextBox`/`PasswordBox` 无法键入（Issue #13） | `RecognizeAsync` 在整个弹窗期间保持 `_saving = true` 使 `OnKeyDown` 直接吞键，且 `OnKeyDown` 放行控件漏了 `PasswordBox`；另 `CaptureHost` 是无边框置顶浮窗，`ContentDialog` 挂在 `PopupRoot` 上点击不触发 `_overlay.PointerPressed`。改为独立 `_modalDialogOpen` 状态放行 `OnKeyDown`，并在打开弹窗及 `panel` 任意 `PointerPressed`（`handledEventsToo: true`）时调用 `Activate()` + `WindowHelper.BringToForeground` 抢回前台焦点 |
| 添加长直线或矩形框即报 `Image exceeds the maximum render size of this graphics device`（Issue #14） | `RenderAnnotatedPixelsAsync` 此前对整块选区和全部分层无条件调用 `RenderTargetBitmap.RenderAsync`，受未裁切 `Line`/`Rectangle` 视觉子树包围盒、`UseLayoutRounding`、负坐标宿主偏移及设备表面尺寸上限影响极易触发 `PixelWidth`/`PixelHeight` 与目标相差 `> 2px`。现改由纯托管 CPU BGRA8 光栅化器 `CaptureAnnotationRenderer` 直接渲染全部几何/马赛克/还原遮罩标注，仅 `Text`/`StepStamp`/序号徽标走紧凑测量宿主 + `RenderOverlayPixelsAsync` 重采样兜底 |
| 打开设置窗口即退出 `0xC000027B`（`-1073741189`） | WinUI 3 中新建 `TextBlock` 的默认 `Foreground` 并非 `null`，而是 XAML 引擎持有的只读 `SolidColorBrush`；原地改 `brush.Color` 会抛原生异常，若在 `DispatcherQueue.TryEnqueue` 回调里未捕获跨越 WinRT 边界就会触发 `STATUS_STOWED_EXCEPTION` 快速退出（且严禁对 `Palette.Brush` 共享缓存画刷原地改色）。`SegmentedControl.PaintLabels` 改为直接赋 `Palette.Brush(color)`，`SetSolidBackground` 排除共享缓存并对只读画刷降级新建，`App` 单实例激活回调补 `try/catch` 日志落盘 |

### Win32 / 系统行为

| 现象 | 原因与做法 |
| :--- | :--- |
| 截图遮罩盖住全屏时，UIA `ElementFromPoint` 只能取到遮罩自己 | 按坐标找元素的 API 都先走 `WindowFromPoint`。改为用截图前的窗口快照找目标 HWND，再 `ElementFromHandleBuildCache` + `FindAllBuildCache`（CacheRequest 批量取 BoundingRectangle / ControlType / IsOffscreen，一个容器一次往返），结果写进会话空间缓存 `CaptureSpatialIndex`；UIA 拿不到树时退回 `AccessibleObjectFromWindow` + `accHitTest`（`CaptureElementDetector`）。跨进程调用放在 3 条按进程分派的 MTA 后台线程，UIA 连接 / 事务超时 150ms，MSAA 单次调用超 150ms 用 `CoCancelCall`，整次超 1.2s 丢弃线程并临时跳过该进程。CsWin32 `allowMarshaling:false` 生成的 UIA 结构体指针不经封送，AOT 安全；用到的方法要写进 `NativeMethods.json` 的 `preserveSigMethods` |
| 开机自启后、或设置窗口开着时，快捷键呼出的面板拿不到键盘焦点，输入落在原窗口 | 前台锁拒绝激活。`WindowHelper.BringToForeground`：失败时临时 `AttachThreadInput` 到前台线程再 `SetForegroundWindow` |
| 托盘气泡通知完全看不到 | 勿扰 / 专注模式下旧式 `NIF_INFO` 气泡直接被丢弃。改用 `AppNotificationManager`：**必须先订阅 `NotificationInvoked` 再 `Register`**；卸载钩子里 `UnregisterAll` |
| 全新系统上更新签名校验失败（`libsodium` 加载不了） | NSec 的 libsodium.dll 依赖 VC++ 运行库。已换成纯托管的 BouncyCastle（密钥格式不变，有 RFC 8032 测试向量） |
| 开机自启开关在 Debug 版和发布版显示不一致 | 判断依据是 Run 项里的 exe 路径。测试时两个 exe 混用会残留 Run 项，注意清理 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\PastePlus` |
| 开着 Windows HDR 截图，整张图发灰（白色变成 243） | 「开着 HDR」不等于「画面里有 HDR 内容」，整帧走拐点压缩会把 SDR 白压暗。先统计亮度超过 SDR 白的高光像素，够多才压缩（`HdrToneMapper.ConvertCapturedFrameToBgra8`）；不要按最大分量判断，scRGB 里 P3 饱和色单个通道就超过 1.0 |
| CsWin32 生成的 `IDXGIOutputDuplication.AcquireNextFrame` 一超时就抛异常 | `allowMarshaling:false` 下返回 HRESULT 的方法默认失败即抛。需要自己判断返回值的方法写进 `NativeMethods.json` 的 `comInterop.preserveSigMethods` |
| 桌面复制在 CI runner、远程桌面、UAC 安全桌面或显卡重置时不可用 / 中途失效（`ACCESS_LOST`） | 先用 GDI 抓第一帧（桌面复制在画面变化前拿不到帧）；创建失败或连续失败几次，本次录屏整段改用 GDI（`ScreenGrabber`），录制不中断 |
| 硬件 H.264 编码器能创建，写第一帧时失败 | 部分显卡驱动 / 没有显卡的机器上会这样。第一帧失败就关掉写入器，改用软件编码器重建（`ScreenRecorder`） |
| 录屏声音比画面早 / 晚几百毫秒 | 音频时间轴的起点要和画面时钟同一刻定下：打开声卡、编码器都要时间，起点早于画面时钟就会整段错位。`_audioOrigin` 在画面时钟启动时才设，之前到达的音频包丢掉 |
| 低级键盘 / 鼠标钩子线程偶发 `ObjectDisposedException` | 钩子线程启动慢时会晚于 `Dispose` 才 `Set` 就绪信号。`ManualResetEventSlim` 不释放（`InputMonitor`、`AudioCapture`） |
| 读 GIF 像素颜色通道错位 | `BitmapDecoder.GetPixelDataAsync()` 不指定格式时 GIF 返回 RGBA。读像素时显式要 `BitmapPixelFormat.Bgra8`（MediaChecks） |
| 从历史复制后，记录的来源变成了前台应用；收到其他设备的图片会多记一条 | 写完后 `CloseClipboard` 会补上别的格式（`CF_LOCALE`、`CF_TEXT`、`CF_BITMAP` 等），序号随之又变大，关闭之前记下的已经过时，自己写的内容就被当成新的复制再读一遍。`WindowsClipboard.CloseWritten` 在关闭之后、剪贴板仍归自己所有时再记一次；MediaChecks 有检查 |

### 离线 OCR（lw.PPOCR.C）

| 现象 | 原因与做法 |
| :--- | :--- |
| 建完引擎后一调用就 `0xC0000005` 访问冲突 | 缓冲容量没问引擎：`lw_ocr_info_init` **只填 `struct_size`**，`max_line_capacity` / `max_text_capacity` 必须再调 `lw_ocr_get_info` 取；拿 0 当容量去分配，引擎会直接越界写。现在 `TryCreate` 里取不到有效容量就判失败，不硬跑 |
| 同上，另一种踩法 | `lw_ocr_info_init` 的签名只有 `lw_ocr_info*` 一个参数。C# 委托多写一个 `nint ocr` 会让后续参数整体错位，同样表现为访问冲突。核对签名以发布包里的 `examples/csharp-common/NativeOcr.cs` 为准 |
| 程序目录里塞了一百多个 `api-ms-win-*.dll` 和 `ucrtbase.dll` | 上游 zip 的 `bin` 目录是整套 MSVC 运行库，这些是系统组件，拷进程序目录会和系统那份冲突。只按白名单拷 `lw_ppocr_c.dll` + `msvcp140*` / `vcruntime140*` / `concrt140` |
| GitHub 直连下载断流 | 依次试 `gh-proxy.com` / `ghfast.top` / `ghproxy.net` 前缀，最后才回落原始地址；下载完校验 zip 头（`PK\x03\x04`）与尾部 `PK\x05\x06`，1 MB 以下的当作错误页丢弃 |
| 下载很慢，卡在个位数百分比 | 镜像之间速度能差四五倍（实测同一时刻 gh-proxy 0.20 MB/s、ghproxy.net 0.05 MB/s、GitHub 直连 0.04 MB/s），固定顺序「能通就用到底」会一直卡在最慢的那个。现在先让每个候选各下最多 512 KB / 2 秒做测速，按实测速度排序再下；按钮上同时显示百分比与 MB/s，便于判断是真慢还是卡死。并行多连接实测反而更差（0.09 vs 0.20 MB/s），不要加 |
| 下载速度只有几十 KB/s，但浏览器/命令行很快 | .NET 的 `HttpClient` **默认不读 Windows 系统代理**（IE 设置里 ProxyEnable=1 也照样直连）。现在显式解析：先环境变量 `HTTPS_PROXY`/`HTTP_PROXY`/`ALL_PROXY`，没有再用 `WebRequest.GetSystemWebProxy()`，两者都没有才直连。实测同一时刻走代理 168 KB/s、直连 46 KB/s |
| 识别出 9 行，结果对话框只显示第一行 | `TextBox` 的 `AcceptsReturn` 与 `Text` **赋值顺序敏感**：先赋带换行的 `Text`、后开 `AcceptsReturn`，第一个换行之后的内容会被丢掉（[microsoft-ui-xaml#10956](https://github.com/microsoft/microsoft-ui-xaml/issues/10956)）。对象初始化器里必须把 `AcceptsReturn` 写在 `Text` 前面。`UtilitiesWindow` 的待办详情输入框有同样的写法，一并改了 |
| 识别结果"能认出来但错得很多"（`A.bout`、`推理里运行时`、`Tinw/Small`） | 上游是 `lw_ocr_run_bgr_u8`，只吃 **3 通道 BGR**；直接送 4 通道 BGRA 不报错、但引擎按 3 字节步进读像素，整幅图错位。同一张图（395×305）实测相似度 73.8% → 转成 BGR 后 **97.9%（轻量档，62 ms）**。`PpOcrEngine.Recognize` 现在统一在内部把 BGRA 转 BGR（`stride = width * 3`），调用方仍传 BGRA。另测 2× 放大只得 98.5%，却把耗时从 62 ms 拉到 78 ms、内存翻倍，暂不默认开启 |

### 工程约定

- 部分 .cs 文件带 UTF-8 BOM，部分不带：用脚本改文件时保持原样，不要统一加或去。
- ARM64 机器上编译运行加 `-p:Platform=ARM64`（csproj 会据此选 `win-arm64`）。
- Native AOT 需要 VS Build Tools 的 C++ 工具（ARM64 要勾 ARM64 生成工具）。

---

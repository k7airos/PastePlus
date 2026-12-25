# Phase 2 跨模型互审辩论立场书 — 首席视觉与系统架构师（Neon）

> **作者角色**：首席视觉与系统架构师（Gemini Neon xhigh / `design-architect`）  
> **基准文档**：[01-audit-tokens-and-history-neon.md](01-audit-tokens-and-history-neon.md) / [02-audit-settings-and-utilities-carbon.md](02-audit-settings-and-utilities-carbon.md) / [03-audit-capture-and-interactions-opus.md](03-audit-capture-and-interactions-opus.md)  
> **评审分支**：`feat/ui-design-overhaul`（Phase 2 只读源码、不修改任何业务代码）  
> **核验说明**：本文所有 WCAG 2.1 对比度与半透明叠色数值均通过 Python 逐色实算验证，拒绝拍脑袋估算。

---

## 一、10 项联合议题总表决速览

| # | 联合议题 | Neon 最终表决 | 核心量化拍板 |
| :---: | :--- | :--- | :--- |
| **1** | 字号阶梯与小数点裁决 | **反对 `.5` 半像素；采纳渐进式披露** | 锁死纯整数 6 级 **`22 / 14 / 13 / 12 / 11 / 10`**（绝对下限 `10`）；设置 `detail`/Footnote 提至 **`12 Regular`**（解决 Win 100% DPI 发虚与雅黑无 Medium 补偿）；采纳 `detail ≤ 1 行` + `?` HelpBadge |
| **2** | 9 套配色 WCAG AA 与语义按钮令牌 | **否决拆 `accentSolidFill`；采纳 `dangerFill` + `successForeground`** | `sakura #C73A6D`、`glassLight #006AD6`、`glassDark #3EA6FF + #081320`；9 配色全部达标 **`textMuted / bgHover ≥ 4.57:1`**；暗色实底危险 CTA 用深绯红 **`dangerFill + #FFFFFF`**（5.08–6.06:1） |
| **3** | 同心圆角 + 选中描边分级 + Win DWM 8px | **采纳分级权重但修补 `0.65` 漏洞；DWM 动态对齐** | 实算 `Accent@0.65` 在 4 套浅色主题全部 `< 3.0:1`，改定大卡 **`1.5px Accent@0.80` + `3px Accent@1.0` 左竖条**，小控件与晾衣架卡 **`1.5px Accent@1.0`**（Pixel/Brutal `2.0px`）；Win 非透明弹出窗按主题动态切换 DWM `ROUND/DONOTROUND` 并齐平 8px 外框 |
| **4** | 全应用控件高度阶梯与历史顶栏减负 | **统一 3 档高度；顶栏采纳「方案 B 精炼 Ghost」** | 高度阶梯 **`28`（高频工具栏）/ `30`（表单与对话框）/ `32`（侧栏搜索与主 CTA）** + `24×24` 微热区下限；macOS 顶栏右区保留 `星标/贴图/收藏夹/⋯` Ghost 化，折叠待办/二维码入 `⋯` |
| **5** | 截图第二行套壳参数去留 | **采纳「第二行上下文动态复用」+ 第一行完整弹窗** | 选区空闲态第二行展示圆角/留白/阴影/预设快捷控，选绘图工具或选中标注后原位切换工具属性（定高 `28`，120ms 淡切防抖）；Windows 补齐第一行完整外观弹窗 |
| **6** | 菜单栏下拉 / 托盘「收藏」页形态与宽度 | **双端扩宽对齐 `352/360` + 精修 2 列紧凑卡片网格** | 放弃单列文本列表取代「收藏」看板，改治原卡片 4 大病灶（扩宽、正文降为 `12 Regular` ≤4 行、`FolderDots` 移入独立底行、补色块预览）；Win 图片页改纯 1:1 `mediaTile` |
| **7** | 窗口外壳契约与设置表单密度 | **全面赞同两类契约与表单密度；Win 待办分步落位** | 设置卡 `44/58`、水平边距全端 **`16`**、侧栏 **`212`**、内容限宽 **`600`**、槽宽 **`124/168/220`**；`Settings`/`Collage` 严禁 `.premiumPanelBackground()`；Win `UtilitiesWindow` 归属抽屉契约，Phase 3 先落单例+失焦隐藏+最小尺寸 |
| **8** | 5 套主题下自绘表单控件与统一焦点环 | **外壳自绘、内核原生；全端统一主题 `Accent` 键盘焦点环** | 采纳 `InteractiveSurfaceButton` / `HotKeyRecorder` / `PanelTextField`，`PanelMenuPicker` 限缩为外壳+原生 `NSMenu`/`MenuFlyout`；聚焦统一 `1px BgBase + 2px Accent@1.0`（仅键盘焦点显示，Win 走原生 `FocusVisual*`） |
| **9** | 破坏性确认、10 层 Esc 栈与防毁档 | **全面采纳；截图 Esc 升级为「自动暂存 + 2.5s 可撤销退出浮条」** | 可逆单删零弹窗+5s撤销；不可逆全走主题化 `PanelConfirmationDialog`（清零阻塞弹窗）；IME Layer 0 强制放行；录屏全局停止热键 + ≥1s 3 键退出保护 + macOS 取消保存留档 |
| **10** | Phase 3 实施边界与风险把控 | **严守 5 波必落核心 + 明确拆出 4 项高风险后续 PR** | 必落全部 P0、设计令牌+跨端防漂移单测、双端 UI 精修与安全底线；拆出 Win `CollageWindow.Pager` 交互画布重写、Win `UtilitiesWindow` 透明边缘滑出壳、长截图底层流重构、重型 Shader |

---

## 二、逐项深度评审、互审质疑与最终量化规范

---

### 议题 1：字号阶梯与小数点裁决

#### 1. 明确表决
- **强烈反对 Carbon 提出的 `13.5` / `11.5` 半像素字号**，支持 Neon & Opus 的 **严格纯整数 6 级字号阶梯 + `10` 全局绝对下限**。
- **完全采纳 Carbon 的「设置行 `detail ≤ 1 行`（≤28 中文 / ≤55 英文）渐进式披露」规则**（超长说明迁入行尾 `?` HelpBadge Popover 或分组底部 Footnote），以及全应用数字强制 `.monospacedDigit()` / `Tabular`。

#### 2. 对 Carbon 方案的质疑与反驳
Carbon 提出 `13.5`（设置行标题）和 `11.5`（设置说明）的出发点是真实痛点：**Windows 中文默认字体微软雅黑（Microsoft YaHei UI）缺失 Medium 字重**（`FontWeights.Medium` 退化为 Regular，`SemiBold` 直接跳变 Bold），如果标题和正文同为 `13 Regular` 会缺乏层级。

但用 `.5` 半像素找补会引入两个更严重的工程与视觉隐患：
1. **Windows 100% / 125% 非 Retina 屏渲染模糊**：DirectWrite ClearType 对 `.5epx` 字号的栅格对齐极其敏感，在 100% DPI 屏上 `13.5px` / `11.5px` 的横竖笔画易出现发虚、上下行高跳动，且违背 Apple HIG（纯整数 pt）与 Windows Fluent 2（`12/14/18/20` 纯整数 epx）的铁律。
2. **破坏统一令牌系统的整洁性**：只要允许设置页开 `.5` 口子，后续开发者会迅速在卡片、托盘、截图栏重新滋生 `10.5`、`11.5`、`12.5`，使本次清理 23 种碎片字号的成果前功尽弃。

#### 3. 最终精确数值裁决（解决雅黑无 Medium 且保持纯整数）
解决 `caption/detail` 选 `11` 还是 `12` 的最佳架构答案是**职责解耦，让 `12 Regular` 承接可读说明，`11` 退守紧凑元数据**：

| Token 名 | 精确字号 | 行高 / 行距（macOS / Win） | 字重（macOS / Win） | 适用范围 |
| :--- | ---: | :--- | :--- | :--- |
| `font-page-title` | **`22`** | `28`（+6） | `SemiBold` / `SemiBold`（Brutal: `Black`/`Bold` 系统字体，**废除 `Impact`**） | 设置页大标题 |
| `font-section-title` | **`14`** | `20`（+6） | `SemiBold` / `SemiBold` | 品牌名、空状态主标题、确认框标题 |
| `font-body` | **`13`** | `19`（mac `lineSpacing: 2.5` / Win `LineHeight: 19`） | 正文 `Regular`；**设置行主标题 mac `Medium` / Win `SemiBold`** | 历史卡片正文、搜索输入、托盘列表行、设置行主标题 |
| `font-label` | **`12`** | `17`（+5） | 控件 `SemiBold`；**设置说明 `detail` & 分组 `Footnote` & 托盘收藏卡正文用 `Regular`** | 按钮文字、筛选胶囊、收藏夹名、**设置行说明（`textMuted`）**、提示条 |
| `font-caption` | **`11`** | `15`（+4） | `Medium` / `Regular`（`font-mono` 同为 `11 Medium Mono`） | 链接域名、接收中文件名、分组栏小标题、截图第二行参数标签、快捷键/版本号 |
| `font-micro` | **`10`** | `14`（+4） | `Medium` / `Medium` | **全应用绝对底线**：卡片时间、字数/来源、格式微徽标、`+N` 计数、设备栏小提示 |

> **为何此解法两全其美**：Windows 设置行主标题 `13 SemiBold`（`textPrimary`）配下方说明 `12 Regular`（`textMuted`），同时具备 **1px 字号差 + 字重差 + 颜色亮度差**，在 100% DPI 屏上比 `11.5px` 更清晰，且彻底消灭全部 `.5` 与 `< 10` 字号。

---

### 议题 2：9 套配色 WCAG AA 与语义按钮令牌终版

#### 1. 明确表决
- **否决 Opus 提出的拆出 `accentSolidFill` 令牌**，坚持全应用统一一套 **`accent` + `accentForeground`**。
- **确立 3 组语义填充/前景令牌架构**：
  1. `accent` + `accentForeground`（主交互色、焦点环、主 CTA、勾选框）
  2. `danger`（文字/图标/边框）+ **`dangerFill`**（实底危险 CTA 背景）+ **`dangerForeground`**（恒为 `#FFFFFF`）
  3. `success` + **`successForeground`**（送达绿勾徽标/成功态实底前景，不另建 `successFill`）
- **全面采纳并解决 Opus P1-23**：全量 9 套配色 `textMuted` 统一调校至 **`textMuted / bgHover ≥ 4.57:1`**，彻底消除悬停态次级文字可读性坍塌。

#### 2. 对 Opus 候选色值与拆分方案的反驳（Python 实算证据）
1. **为什么否决 Opus 的 `sakura #D6336C` 与 `glassLight #0071E3`**：
   - 实测 `#D6336C` 在纯白 `#FFFFFF` 上仅 `4.62:1`（安全余量仅 `0.12`），一旦落在 `bgHighlight #FFEBF2` 上立刻跌破 AA 至 **`4.05:1`**、在 `bgHover #FFE0EC` 上跌至 **`3.76:1`**；
   - 实测 `#0071E3` 在纯白 `#FFFFFF` 上仅 `4.70:1`，叠加半透明 `bgElevated (white@0.88 over #F3F6FA)` 仅 `4.65:1`，落在 `bgHighlight` 上跌至 **`4.09:1`**，遇深色桌面透底风险更高；
   - 定版 **`sakura #C73A6D`**（纯白 `4.94:1`、`bgBase #FDF2F6` 上 `4.51:1`，HSL 338°/55%/50% 依然是明快通透的日本绯樱玫红）与 **`glassLight #006AD6`**（纯白 `5.21:1`、`bgElevated` `5.16:1`、连 `bgHighlight` 都达标 **`4.54:1`**！）；
   - `glassDark` 定版 **`#3EA6FF` + `#081320`**（`7.21:1` > Opus `#38A3FF + #0F1218` 的 `7.01:1`，且深海蓝黑 `#081320` 与冷蓝光晕更契合）。
2. **为什么否决拆分 `accentSolidFill`，却强烈主张保留 `dangerFill`**：
   - 若把 `sakura` 拆成浅粉装饰 `accent #E85587` + 深玫红 `accentSolidFill #C73A6D`，链接/激活标签文字又必须用深色，立刻衍生出 `accent` / `accentText` / `accentSolidFill` 三重语义，开发极易误用并引入 WCAG 回归；而樱花氛围 90% 由 `bgBase #FDF2F6`、`bgHighlight #FBE6EE`、`border #F7C7D8` 与 `accent@0.12` 柔和底纹承载，单一 `#C73A6D` 零失误且氛围更高级。
   - **相反，暗色主题下的 `danger` 必须拆分 `dangerFill`**：在 `ink` / `glassDark` 上，`danger` 文字必须用高亮粉红（`#FF7A90` / `#FF6B8B`，对暗卡 `6.23–7.08:1`），但若直接把实底“删除”确认主按钮涂成淡粉红 + 黑字（我 Phase 1 方案中的隐患自查！），虽然对比度 7:1，视觉上却像「草莓糖按钮」，违背 macOS/Windows 原生深红危险 CTA 直觉！引入 **`dangerFill`（深绯红 `#CF2843`/`#D12848`/`#D61F42`/`#C93045`/`#D12242`）+ `dangerForeground = #FFFFFF`**（全部 `5.08–6.06:1`），浅色主题 `dangerFill == danger`，兼得视觉权威感与 100% AA 合规。
3. **新发现的隐藏 WCAG 陷阱（浅色主题 `Accent@0.14` 选中胶囊文字）**：
   - Python 实算发现：在 4 套浅色主题上，若活跃筛选胶囊用 `Accent@0.14` 底色叠在 `bgBase` 上，再用 **`accent` 色**写 12pt 标签文字，对比度会跌至 **`3.73–4.01:1`（不达标）**！
   - **终版强制规范**：浅色/深色所有 `Accent@0.12–0.14` 选中态胶囊/选项，**图标用 `accent`（UI 图形 ≥ 3:1），文字一律用 `textPrimary SemiBold`（≥ 10:1）**，彻底消灭低对比度彩字压彩底！

#### 3. 终版 9 套配色精确 Hex 与实算对比度矩阵（100% AA 验证）

| 配色 ID（双端统一名） | 表面阶梯 `Base / Elevated / Highlight / Hover` | 文字阶梯 `Primary / Secondary / Muted / Dim` | 核心语义色 `Accent (Fg)` / `Danger` / `DangerFill (#FFF)` / `Success (Fg)` | 实算关键比值 `tM/ho` · `acFg` · `dngFill` · `dng/el` · `sucFg` |
| :--- | :--- | :--- | :--- | :--- |
| **`ink`** 暗夜墨色 / Midnight Ink | `#0B0E14` / `#131924` / `#1C2434` / `#253044` | `#EEF2F8` / `#C7D0DF` / **`#94A3B8`** / `#738096` | `#BB9AF7` (`#101624`) · `#FF7A90` · **`#CF2843`** · `#73D5A2` (`#0A1C14`) | `5.17` · `7.81` · `5.20` · `7.08` · `9.90` |
| **`paper`** 晨雾微光 / Morning Paper | `#F0F3F7` / `#FFFFFF` / `#E8EDF4` / `#DCE3EE` | `#1B2430` / `#3A4656` / **`#546275`** / `#768396` | **`#4C62CC`** (`#FFFFFF`) · **`#C53B59`** · `#C53B59` · **`#1F7A54`** (`#FFFFFF`) | `4.81` · `5.35` · `5.07` · `5.07` · `5.29` |
| **`sakura`** 绯樱和纸 / Sakura Paper | `#FDF2F6` / `#FFFFFF` / `#FBE6EE` / `#F5D8E4` | `#2E2429` / `#56474F` / **`#66565F`** / `#8A7882` | **`#C73A6D`** (`#FFFFFF`) · **`#C42F47`** · `#C42F47` · **`#1D7E5A`** (`#FFFFFF`) | `5.17` · `4.94` · `5.46` · `5.46` · `5.02` |
| **`glassLight`** 冰蓝流光 / Frosted Ice | `#F3F6FA` / `#FFF@0.88` / `#E8EEF5@0.76` / `#DCE4F0@0.88` | `#111A26` / `#344152` / **`#515F71`** / `#738092` | **`#006AD6`** (`#FFFFFF`) · **`#C9264B`** · `#C9264B` · **`#147A54`** (`#FFFFFF`) | `5.19` · `5.21` · `5.44` · `5.39` · `5.33` |
| **`glassDark`** 曜石流光 / Obsidian Glass | `#0E1218` / `#1A202B@0.78` / `#242C3A@0.72` / `#2E3747@0.80` | `#EEF3FA` / `#C3CCD9` / **`#9AA6B8`** / `#748094` | **`#3EA6FF`** (**`#081320`**) · `#FF6B8B` · **`#D12848`** · `#4ADE9B` (`#081D14`) | `5.41` · `7.21` · `5.11` · `6.23` · `10.21` |
| **`cyberNight`** 夜城霓虹 / Night City | `#08090B` / `#12161C` / `#1B222B` / `#252E38` | `#EAFBFF` / `#C3D4D9` / **`#93A6AE`** / `#6D7E86` | `#FCEE0A` (`#08090B`) · **`#FF4769`** · **`#D61F42`** · `#34F5A4` (`#061912`) | `5.44` · `16.48` · `5.08` · `5.49` · `12.76` |
| **`pixelNight`** 暗夜地牢 / Retro RPG | `#17182B` / `#262A43` / `#343B5A` / `#424E70` | `#FFF3C4` / `#D2D8CE` / **`#B4C2DA`** / `#7C8CA8` | `#FFD35A` (`#17182B`) · **`#F26878`** · **`#C93045`** · `#64C260` (`#101F12`) | `4.57` · `12.24` · `5.26` · `4.70` · `7.68` |
| **`brutalDark`** 暗黑工业 / Carbon Signal | `#0A0A0A` / **`#121212`** / `#1A1A1A` / `#262626` | `#FFFFFF` / `#EDEDED` / **`#B8B8B8`** / `#8F8F8F` | `#F25C2A` (`#0A0A0A`) · **`#FF4D6A`** · **`#D12242`** · `#2CE59B` (`#061A12`) | `7.63` · `5.98` · `5.23` · `5.82` · `10.98` |
| **`brutalLight`** 报刊白纸 / Newsprint | `#F5F3EC` / `#FFFFFF` / `#EAE6DC` / `#DDD7C9` | `#0A0A0A` / `#1F1F1F` / **`#4F4F4F`** / `#707070` | **`#C93218`** (`#FFFFFF`) · **`#C01C37`** · `#C01C37` · `#0F7A53` (`#FFFFFF`) | `5.71` · `5.31` · `6.06` · `6.06` · `5.34` |

> `sakura` 其余语义色同步收紧至全达标 AA（vs `#FFFFFF`）：`accentSecondary #BA3D56`（5.40）、`warning #965E08`（5.38）、`kindText #2F66B0`（5.76）、`kindLink #6A4CB8`（6.29）、`kindImage #1B7B6F`（5.11）、`qrTint #C73A6D`（4.94）。`textDim` 严禁用于任何信息性可读文字，仅限装饰性分隔图标与禁用态占位。

---

### 议题 3：同心圆角表 + 选中描边分级权重 + Windows DWM 8px 协调

#### 1. 明确表决
1. **锁定 Neon 7 级同心圆角表**（macOS 全窗口 + Windows 透明分层窗口）。
2. **赞同 Opus「按容器体量分级选中描边」的视觉克制理念，但必须把大卡片外框透明度从 `0.65` 上调至 `0.80`，且晾衣架卡走 `1.0`**。
3. **Windows 非透明无标题栏弹窗（`FolderGridWindow`、`TrayWindow`、卡片栏 `HistoryWindow`）彻底与 DWM 8px 协同，禁止 12/16px 内框撞 8px 系统裁切，并在 Pixel/Brutalism 动态关闭 DWM 圆角**。

#### 2. 对 Opus `Accent@0.65` 方案的数学反驳
Opus 提议大卡片外框用 `1px Accent@0.65` + `3px Accent@1.0` 左竖条。Python 实算证明：**`Accent@0.65` 在全部 4 套浅色主题上均跌破 WCAG 1.4.11 的 `3.0:1` 图形边界红线**：
- `paper`：`2.73`（vs `bgElevated`）/ **`2.58`**（vs `bgBase`）❌
- `sakura`：`2.78` / **`2.64`** ❌
- `glassLight`：`2.80` / **`2.70`** ❌
- `brutalLight`：`2.99` / **`2.83`** ❌

而上调至 **`Accent@0.80`** 后，4 套浅色主题全部达标（`paper 3.35`、`sakura 3.36`、`glassLight 3.47`、`brutalLight 3.62` vs `bgBase`；vs `bgElevated` 为 `3.60–3.90:1`），同时比 `1.0` 柔和 20%、不刺眼！此外**晾衣架卡片没有左侧 3px 竖条**，若用 `0.80` 减弱视觉锚点，在自定义背景图上不够清晰，故晾衣架选中卡必须用 `Accent@1.0`。

#### 3. 终版几何与选中描边矩阵

| 层级 / 场景 | `Standard` | `Glass` | `Cyberpunk`（切角） | `Pixel` / `Brutalism` | 选中态精确规格 |
| :--- | ---: | ---: | ---: | ---: | :--- |
| `panelCorner`（大面板外框） | `20` | `24` | `14` | `0` | — |
| `popoverCorner`（托盘/气泡/确认框） | `16` | `20` | `12` | `0` | — |
| `cardCorner` / `hangingCardCorner` | `12` | `14` | `8` | `0` | **标准历史大卡**：`BgElevated`（叠 `Accent@0.06` 轻光）+ **`1.5px Accent@0.80`** 外框 + **`3px Accent@1.0`** 左竖条；**晾衣架挂卡**：**`1.5px Accent@1.0`**（Pixel/Brutal 全为 **`2.0px Accent@1.0`**） |
| `tileCorner`（托盘小卡 / 收藏夹格） | `8` | `10` | `6` | `0` | **`Accent@0.12` 底 + `1.5px Accent@1.0` 边**（Pixel/Brutal `2.0px`） |
| `controlCorner`（按钮/输入框/分段框） | `8` | `10` | `6` | `0` | **`Accent@0.14` 底 + `1.5px Accent@1.0` 边** + `Accent` 图标 + `textPrimary SemiBold` 文字 |
| `mediaCorner`（内嵌图片/拼贴格） | `6` | `6` | `4` | `0` | — |

#### 4. Windows DWM 8px 协调终版方案（彻底消除双角伪影）
实查 `FolderGridWindow.cs:76` 与 `TrayWindow.cs:148`，二者皆为 WinUI 3 `OverlappedPresenter` 非透明窗口，构造函数硬调用 `WindowHelper.UseRoundedCorners(Hwnd)`（强制 DWM `DWMWCP_ROUND` = **8px**，甚至把 Pixel/Brutalism 也强切成了 8px 圆角！）。终版硬规矩：
1. **动态 DWM 圆角 API**：新增 `WindowHelper.SetCornerPreference(hwnd, rounded: palette.PanelCorner > 0)`，在 `BuildChrome()` 主题重建时自动切换 `DWMWCP_ROUND`（圆角主题）与 `DWMWCP_DONOTROUND`（Pixel/Brutalism 0px 锐角）。
2. **非透明弹出宿主（`TrayWindow`、`FolderGridWindow`、卡片栏 `HistoryWindow`）**：外层 `Border` 圆角与 DWM 严格齐平（圆角主题 **`8px`**、锐角主题 **`0px`**），内边距 `8px` 内的瓷砖/控件取 **`6px`**（`tileCornerWinPopup = 6`），**严禁把 12/16px 内圆角塞进 8px DWM 窗口里**。
3. **透明分层窗口**（Windows `Clothesline`、`SyncHudWindow`、截图浮层）与 **macOS 全部窗口**：不受 8px 限制，100% 执行上方同心圆角表。

---

### 议题 4：全应用控件高度阶梯与历史顶栏减负幅度

#### 1. 明确表决：统一 3 档控件高度阶梯
三方此前分别提出 `28`（Neon 历史顶栏 / Opus 截图栏）与 `30 / 32`（Carbon 设置页表单），**二者并不冲突，本质是桌面高频工具栏 vs 表单工作区的密度梯度**。最终收束为全应用 3 档语义高度 + 1 档微热区下限：

| 高度档位 Token | 数值（pt/epx） | 适用场景（全应用严守，彻底废除 24/26/29/34 等杂散值） |
| :--- | ---: | :--- |
| **`controlHeightCompact`** | **`28`** | 历史面板 44 高顶栏全元素（搜索框、筛选胶囊、状态胶囊、收集胶囊、Ghost 图标按钮）、托盘搜索行与图标按钮、分段选择器（限 2–4 项）、截图主工具栏（`28×28`，6 组 5 线：组内 `2` / 组间 `8+1+8` / 复制↔取消 `17`，复制为唯一实底主 CTA）与第二行属性栏（`28`） |
| **`controlHeightStandard`** | **`30`** | 设置页全部输入槽、下拉选择、热键录制器、滑块行控件（搭配 Carbon 三档右对齐槽宽 **`124 / 168 / 220`**）、全部对话框主次按钮（统一 macOS 26 / Win 30 确认框按钮至 **`30`**） |
| **`controlHeightProminent`** | **`32`** | 设置页侧栏搜索框、页面主 CTA 按钮、新建收藏夹/规则强调按钮 |
| **`hitTargetMicro`** | **`≥ 24×24`** | 卡片内微操作图标、收藏夹网格头部微按钮（带圆角 hover 底色，严禁裸 11pt 图标） |

#### 2. 历史顶栏减负表决：**选定「方案 B（Ghost 化 + 保留高频 3 键 + 折叠低频）」**
- **为什么否决方案 A（极简对齐现版 Windows，只留收藏夹 + `⋯`）**：对 PastePlus 核心重度用户而言，「星标」和「贴图到桌面（Pin）」是日均几十次的一键动作，塞进 `⋯` 会增加 1 次点击 + 视觉扫描延迟，属于为视觉洁癖牺牲核心效率。
- **为什么否决方案 C（全靠卡片悬浮微操作）**：176×176 卡片内信息已很紧凑，悬浮条必然遮挡卡片头/正文，且对纯键盘流用户（快捷键呼出 + 方向键选卡）完全不可用。
- **终版「方案 B」双端统一结构（44 高顶栏，全 `28` 控件）**：
  - **左区**：`[回到最新 28×28 Ghost]`（统一用 `arrow.left.to.line` / `BackToStart`，修复晾衣架误用 `arrow.clockwise`）+ `SearchField(28, 宽 200–240, 短占位 "搜索历史或应用" / "Search history or app")` + 筛选胶囊组（`spacing: 4`）。
  - **右区**：全部改用 **`ToolbarGhostIconButtonStyle`（常态透明无框、Hover 显 `bgHover`、Active 显 `selectedFill + accent` 图标）**，终结“一排方框栅栏”噪声！保留 **`[星标]` `[贴图]` `[收藏夹]` `[⋯ 更多（内含转待办、转二维码、文本清洗/处理、复制路径）]` `| 1×16 分隔线` `[多选]` `[删除]` `[设置]` `[关闭]`**。
  - **收益**：macOS 顶栏右区从 11–12 个带框按钮精简为 8 个轻量 Ghost 图标，净省约 **110pt** 横向空间，13" 屏从容呼吸；Windows 同步补上 Ghost 态星标/贴图快捷入口，双端效率与清爽度同步对齐。
  - **晾衣架顶栏同步收敛**：收起态采用紧凑胶囊条（高 `32` 浮条内嵌 `28` 控件），占位符缩为 `"搜索..." / "Search..."` 或点击放大镜展开搜索框；展开态强制启用紧凑间距与分组折叠，彻底根治 C-01 的 1380pt 溢出事故。

---

### 议题 5：截图第二行套壳参数去留

#### 1. 明确表决
**采纳 Opus 的「第二行上下文动态复用」方案（选区空闲态展示套壳快捷参数，选中绘图工具/标注后原位切换为工具笔触属性），同时保留第一行「外观与边框」完整弹窗（Windows 补齐）！**

#### 2. 架构权衡与防坑细则
- **为何不全部移入弹窗**：一键输出带优雅圆角、留白、柔和阴影的「套壳截图」是 PastePlus 区别于系统原生截图的核心杀手锏。若每次调圆角/阴影都要点开第一行弹窗，既多 1 步操作又可能被弹窗盖住截图四角，破坏所见即所得的爽感。
- **为何必须动态复用而非双轨常驻**：把圆角/留白/阴影和画笔颜色/线宽同时平铺，会直接把工具栏撑成难看的三行或 900px 宽巨兽。而用户在同一瞬间要么在“定套壳外观”（未选画笔），要么在“画标注”（已选画笔/选中对象），二者天然互斥！
- **三条落地工程约束**：
  1. **严防工具条横跳**：第二行容器锁定 `height = 28`，左右最小宽度取两态较大值或居中锚定在第一行下方，切换状态仅做 `120ms` 交叉淡入（尊重 `reduceMotion`），绝不引起整体悬浮框剧烈位移。
  2. **空闲态精简 4 项**：仅放最高频 4 个微控——`圆角`（快选/滑块）、`留白`、`阴影`（开关/档位）、`外观预设快捷切换`（`11pt` 标签 + `20/24` 热区）。
  3. **第一行「外观与边框」弹窗**（双端补齐）：收纳背景壁纸/渐变、画布比例、自定义外边距与预设管理，与第二行快捷参数双向同步。

---

### 议题 6：菜单栏下拉 / 托盘「收藏」页形态与宽度

#### 1. 明确表决
- **双端宽度统一对齐**：macOS 菜单栏下拉从 `320pt` 扩宽至 **`352pt`**（向 Windows `360epx` 靠拢，仅差 8px，双端同构）。
- **「收藏」页形态裁决：双端统一采用「精修 2 列紧凑卡片网格（2-Column Compact Grid）」+ 顶部收藏夹网格**，**不降级为单列 2 行纯文本列表**。

#### 2. 架构论证（为何「全部/文本」用列表，而「收藏」坚持 2 列卡片）
- **区分两类用户心智**：「全部」与「文本」Tab 是按时间倒序流动的剪贴板日志，Raycast 风格的**高密度单列 2 行列表**扫读效率最高，应继续保留并优化（macOS `textRow` 改回 `13 Regular` + 统一行分割线）。而「收藏」Tab 是用户的**固定常驻资产面板**（色值、截图、常用模板、收藏夹），空间记忆与视觉缩略（颜色实块、图片、文件夹色条）比纯时间轴文字快得多，2 列网格同屏视野是单列的 2 倍。
- **根治 `preview-themes.png` 难看的真正病灶**（不是 2 列错了，而是 4 处实现缺陷叠加）：
  1. 宽度 `320pt` 过窄 → 扩至 `352pt`（Win `360epx`），减去 `12×2` 边距与 `8` 列间距，每列达到宽裕的 **`160pt`**；
  2. 正文误用 `12pt Semibold` 粗体 + 8 行无行距 → 改为 **`12pt Regular`（行高 `17`），最多 4 行截断**，压迫感瞬间消失；
  3. `FolderDots` `.overlay(topTrailing)` 撞正文 → 卡片改三段式布局，底部独立 `16pt` 元数据行左放类型/时间（`10pt Medium`）、右放 `FolderDots`，**永不重叠**；
  4. 常态底色 `bgHighlight` 与 hover `bgHighlight` 同色失效（M-03）→ 常态改为 **`bgElevated`**、Hover 显现 `bgHover` + 轻描边；同时补齐颜色值实色块预览。
- **Windows「图片」Tab 同步必改（修复 M-02 严重事故）**：废弃把完整 `176×176` `HistoryCard` 硬缩进 `164×164`（导致 `FolderDots` 正面撞右上角星标），改为与 macOS 对齐的纯净 1:1 `mediaTile`（仅铺图 + 底部半透明微胶囊显示尺寸/时间 + `FolderDots` 居左上角安全边距）。

---

### 议题 7：窗口外壳契约与设置表单密度

#### 1. 明确表决
- **全面赞同 Carbon 提出的「两类窗口外壳契约」与「设置中心紧凑分组卡」量化标准**。
- **明确拍板 Windows `UtilitiesWindow`（待办/二维码）归属为「边缘抽屉契约」，但在 Phase 3 采取务实的低风险落地路径**。

#### 2. 精确规范收敛
1. **设置中心双端统一量化表**（合并 Carbon 与 Neon 审校）：
   - 窗口默认尺寸 **`812×600`**，最小尺寸 **`700×460`**；左侧导航宽 **`212`**；右侧正文最大内容宽 **`600`**（居中留白）；页面外边距上/左/右 `24`、下 `28`；
   - 分组间距 **`20`**；分组标题到卡片 **`8`**；分组卡片内水平边距全端统一 **`16`**（根治 macOS `14 vs 16` 锯齿）；
   - 设置行高：单行 **`MinHeight 44`**、双行 **`MinHeight 58`**，垂直内边距 **`10`**；右侧交互控件槽宽三档严格对齐 **`124`（短步进/语言/短下拉）/ `168`（热键录制器/标准下拉/中等输入）/ `220`（滑块+数值/长路径输入）**；
   - 行内说明 `detail` 严格 **`≤ 1 行`**（`12 Regular textMuted`），超长技术说明迁入 `?` HelpBadge 或组底 Footnote。
2. **两类窗口外壳铁律**：
   - **类别 A：边缘抽屉与弹出浮层**（History、Clothesline、Todo/QR、MenuBar/Tray、FolderGrid）：无标题栏主题化外壳、未钉住失焦自动隐藏、支持 ESC 栈逐层退场。
   - **类别 B：带标题栏工作区窗口**（Settings、Collage 拼图）：由操作系统承接原生窗口标题栏/圆角/可缩放能力，**绝对禁止在内部根视图再套一层 `.premiumPanelBackground()` 裁圆角与重复描边**（彻底根治 macOS `CollagePanelView.swift:195` 四角漏底缝隙与双框问题）。
3. **Windows `UtilitiesWindow`（待办/二维码）的务实架构拍板**：
   - `SettingsWindow.Panels.cs:57` 已向用户承诺待办面板自动隐藏，且 macOS `TodoPanelView` 是边缘抽屉，因此从产品心智上 **它属于类别 A（抽屉契约）**。
   - **但向 Carbon 提出一项关键工程警示**：在没有 Windows 实机可现场验证多屏 DPI / 任务栏避让 / 焦点闪断的情况下，本轮切忌贸然把 `UtilitiesWindow` 改成无标题栏透明边缘滑出层。**Phase 3 正确落法**：① 立即修复 `App.cs:1504` 多实例泄漏改为单例切换；② 补齐 `Deactivated` 失焦自动隐藏（当 `!_pinned` 且无弹窗/菜单打开时），兑现设置页承诺；③ 设最小尺寸 `560×480`、顶栏 `44` + 全 `28` 控件、同步 DWM 圆角偏好。纯无边框侧边滑出动效留待后续独立 PR 实机验真。

---

### 议题 8：5 套主题下的自绘表单控件与统一焦点环

#### 1. 明确表决
- **控件架构总原则：「Themed Chrome, Native Engine（外壳主题自绘、交互与无障碍走原生引擎）」**。
- **焦点环终版裁决：全端统一主题 `Accent` 焦点环（`1px BgBase` 隔离缝 + `2px Accent@1.0` 外环），仅在键盘焦点触发，豁免卡片流/列表（由 Selected 态独占）**。

#### 2. 对 Carbon 4 项组件提案的逐项评审与限缩
| 组件提案 | 表决 | 架构细则与防过设计红线 |
| :--- | :---: | :--- |
| **Windows `InteractiveSurfaceButton`** | **100% 采纳（P0 必落）** | 以 WinUI 原生 `Button`（极简无铬 `ControlTemplate`）替换裸 `Border`，零风险恢复 `Tab` 焦点链、`Space/Enter` 激活与 UIA `Button` 无障碍语义 |
| **双端 `HotKeyRecorder`** | **100% 采纳** | 固定 `168×30` 槽宽、`11 Medium Mono` 快捷键胶囊、Hover 才显右侧 `×` 清空按钮；录制冲突提示移至下方内联 `12pt` 红字或 Banner，严禁挤爆输入框 |
| **双端 `PanelTextField` / `PanelSecureField`** | **采纳外壳自绘** | 底层继续绑定原生 `NSTextField`/`TextField` 与 WinUI `TextBox`/`PasswordBox`（零破坏 IME、右键菜单、粘贴撤销与密码防泄漏），仅去原生边框并套用统一 `30` 高 + `controlCorner` + `bgElevated` + 主题聚焦环 |
| **双端 `PanelMenuPicker`** | **有条件采纳（严控边界）** | **只封装触发按钮外壳（统一 `30` 高、主题形状与右箭头），弹出菜单必须 100% 使用系统原生 `Menu`/`NSMenu`（macOS）与 `MenuFlyout`（Windows）**！绝不允许手写自绘下拉列表（避免破坏键盘首字母跳转、屏底自动上翻与读屏无障碍） |

#### 3. 统一主题 `Accent` 焦点环的跨端极简落地（回应 Opus 开放问题）
为什么不能在设置表单里放任系统原生蓝色焦点环？因为在 **Sakura（绯樱粉）、Cyberpunk（荧光黄切角）、Pixel（像素金直角）、Brutalism（橘红直角）** 四套风格主题下，系统原生蓝圆角框会瞬间击穿整体美术体系！
- **macOS 实现**：在自绘外壳的自定义控件与表单槽上应用 `.focusEffectDisabled()` + `PanelChromeShape` 绘制 `1px bgBase` 内缝 + `2px accent@1.0` 外环（Cyberpunk 自动切角、Pixel/Brutalism 自动 0px 直角），仅在 `@FocusState` 激活或键盘导航模式可见，鼠标单击按钮不遗留焦点框。
- **Windows 实现**：在 `ApplySystemControlTheme(_root, palette)` 中一行级覆写 WinUI 3 内置主题资源：
  - `FocusVisualPrimaryBrush = Accent`、`FocusVisualSecondaryBrush = BgBase`、`FocusVisualPrimaryThickness = 2`、`FocusVisualSecondaryThickness = 1`、`FocusVisualMargin = -3`。
  - WinUI 3 引擎**天然仅在 `FocusState.Keyboard` 时渲染**，且自动适配控件形状与 `InteractiveSurfaceButton`，维护成本趋近于零！

---

### 议题 9：破坏性确认、10 层 Esc 栈与截图/录屏保护

#### 1. 明确表决
- **全面采纳 Carbon 的「两级破坏性确认」机制**。
- **全面采纳 Opus 的「10 层 Esc 状态机」与「录屏/长截图防毁档」铁律**。
- **对 Opus 截图带标注按 Esc 的开放问题拍板：采纳「双端原子自动存入 `CaptureMemory` + `2.5s` 带【撤销退出】按钮的轻量浮条」，否决阻塞二次确认弹窗**。

#### 2. 关键交互与安全底线定稿
1. **两级破坏性确认（消灭全部系统阻塞弹窗）**：
   - **可逆单条操作**（删单条历史 / 待办 / 二维码 / 清空 Agent 对话）：**零确认框** + `5s` 带「撤销」按钮的 `PanelFeedbackBanner`（同步绑定 `⌘Z / Ctrl+Z` 撤销）。
   - **不可逆 / 批量操作**（清空历史、批量删除、移除同步设备、退出同步组、删除 AI 服务、迁移数据目录）：双端统一窗口内非模态 **`PanelConfirmationDialog`**（按钮高 `30`、危险 CTA 用 `dangerFill + #FFFFFF`、边框遵循 `PanelChromeShape`；仅无宿主窗口时降级 `NonModalAlert`），**彻底清零 macOS `NSAlert.runModal()` 与 Windows Win32 `MessageBox`**。
2. **截图有标注按 Esc 的最终决策（兼顾 0 打断与 0 失误）**：
   - Opus 原提议「自动入 `CaptureMemory` + `1.6s` 只读 toast（`已暂存标注，下次截图按 , 恢复`）」，并询问是否需要加撤销按钮。
   - **拍板**：`1.6s` 太短来不及看清且“重新唤起截图再按 `,`”心智负担仍高。升级为 **`2.5s` 轻量悬浮提示条**（`已暂存标注，下次截图按 , 恢复` + 紧凑 **`[撤销退出]`** 按钮）：
     - 用户手滑误按 Esc 时，2.5 秒内点一下 `[撤销退出]` 立刻原地恢复选区与全部标注；
     - 用户本就想退出时，完全不被弹窗打断，2.5 秒后自动静默消失，数据依然原子保存在 `CaptureMemory` 中（Windows 同步补齐此能力，修复 P0-3）。
3. **10 层 Esc 栈与录屏保护（全部列为 P0 不可妥协项）**：
   - **Layer 0 绝对最高优**：IME 组合输入（`hasMarkedText` / Win 输入法组合态）按 Esc **永远只取消拼音候选，绝不穿透关闭窗口**（修复 macOS History/Todo 误关 Bug）。
   - **录屏防毁档（修复 P0-1 / P0-2）**：HUD 永不抢焦点；注册真正的会话级全局停止热键；录制时长 `≥ 1s` 时触发 Esc/关闭弹 3 键保护对话框 `[继续录制（默认焦点）] [停止并保存] [丢弃录制（dangerFill）]`；macOS 保存面板点「取消」必须保留已录文件并停留在「未保存」HUD 态（对齐 Windows）。

---

### 议题 10：Phase 3 实施边界与风险把控

作为首席系统架构师，本轮 `feat/ui-design-overhaul` 必须同时满足三条硬性工程门禁：
1. **双端零编译警告/错误**：`swift run PastePlusCoreBehaviorTests`、`swift build --product PastePlus`、`bash windows/scripts/check-on-mac.sh` 100% 绿灯；
2. **盲改红线**：当前环境在 macOS 上可实机编译运行 macOS App，但 **Windows 端仅能静态编译 + 跑 Core/Updates 单元测试，无法实时肉眼验收复杂 WinUI 布局与 Win32 鼠标手势**——因此 Windows 端只做确定性高的 Token/配色/组件/防御修复，严禁盲写数千行全新 WinUI 复杂交互画布；
3. **严守最小化回归原则**：先筑底座与自动化护栏，再按模块并行落地。

#### Phase 3 实施范围切分矩阵

| 类别 | 具体落地项 | 风险等级 | 验证手段 |
| :--- | :--- | :---: | :--- |
| **【必须全量落地】**<br>Wave 1：Design Token 2.0 与跨端防漂移护栏 | 1. 落地终版 9 套 WCAG AA 配色、`dangerFill/dangerForeground/successForeground`、6 级纯整数阶梯（清零 `<10` 与 `.5`）、Brutal 弃 `Impact` / Cyber 弃 `italic`、同心圆角与 1.5/2.0 选中边（`PanelDesign.swift` & `Palette.cs`）<br>2. 新增单一真源校验表 `docs/design-tokens.json`（或测试共享 JSON）并在 `PastePlusCoreBehaviorTests` + `PastePlus.Tests` 加入自动化单测：**强制校验 9 配色所有文本/按钮对比度 ≥ 4.5:1、UI 边 ≥ 3.0:1、字号纯整数 ≥ 10、双端 Hex 与命名 100% 一致**<br>3. Windows 新增 `SetCornerPreference` 动态 DWM 圆角 + `ApplySystemControlTheme` 全局 `FocusVisual*` 主题焦点环 | **低** | Swift & .NET 自动化单测直接数学断言 100% 通过 |
| **【必须全量落地】**<br>Wave 2：共享组件与确认体系 | 1. `ToolbarGhostIconButtonStyle`（双端）<br>2. Windows `InteractiveSurfaceButton`（WinUI `Button` 替换裸 `Border`）<br>3. 主题化 `PanelConfirmationDialog` 替换阻塞弹窗（清零 `NSAlert.runModal` / Win32 `MessageBox`）+ 可逆单删 5s 撤销 `PanelFeedbackBanner`<br>4. 统一 `PanelTextField` / `HotKeyRecorder`（`168×30`）/ 轻量外观壳 `PanelMenuPicker`（原生菜单）与键盘焦点环 | **低–中** | macOS 实跑验证 + Windows 编译与单测 |
| **【必须全量落地】**<br>Wave 3：历史、晾衣架、托盘、同步与检查器 | 1. 历史顶栏全 `28` 统高 + 方案 B Ghost 减负 + Win 选中卡底色修复 + macOS 文件卡补文件名 + 收藏夹色带避让<br>2. 晾衣架收起/展开顶栏防溢出 + 多选对勾 `accentForeground` + 空状态图标尺寸修复 + scrim 安全底线<br>3. 菜单栏/托盘扩宽 `352/360` + 精修 2 列收藏卡（`12 Regular` ≤4 行 + 底行 `FolderDots` + 颜色卡）+ Win 图片页纯 1:1 `mediaTile` + 补齐 Win 缺失 `L()`<br>4. 同步 `DeviceBar` 送达前景色 + `IncomingCard` 提亮 + `OutgoingBadge` 形状适配 + `FolderGrid` 同心圆角与 24×24 热区 | **中** | macOS Debug App + `pasteplus-cli` 截图目视验收 + Win 编译检查 |
| **【必须全量落地】**<br>Wave 4：设置中心与工具窗收敛 | 1. 双端设置页统一紧凑分组卡（`44/58`、水平边距 `16`、侧栏 `212`、限宽 `600`、槽宽 `124/168/220`、detail ≤ 1 行 + `?` 提示）<br>2. 窗口外壳契约修复：macOS `CollagePanelView` 去 `.premiumPanelBackground()`；Win `UtilitiesWindow` 单例化 + 失焦自动隐藏 + 最小尺寸 `560×480`；Win `CollageWindow.ApplyLanguage()` & `TextResultDialog` 主题适配 | **中** | macOS 实测遍历全设置页 + Win 编译检查 |
| **【必须全量落地】**<br>Wave 5：截图/录屏与 Esc 安全底线 | 1. 全量 P0：IME Layer 0 Esc 放行、录屏会话级全局停止热键 + ≥1s 3 键退出保护 + macOS 取消保存保留文件、Windows 截图 Esc 原子存 `CaptureMemory`、双端 `2.5s` 可撤销退出浮条<br>2. 截图主工具栏 6 组 5 线 `28×28` + 唯一实底复制按钮 + 第二行空闲/工具动态复用 + Windows 补齐第一行外观弹窗<br>3. Agent 清空对话 5s 撤销保护 | **中** | macOS 全链路手测截图/录屏/IME Esc + Win 编译与单测 |
| **【拆分后续独立 PR】**<br>Defer 1：Win `CollageWindow.Pager` 重写 | 将 Windows 拼图长图分页器重写为对标 macOS 的全交互式自由画布 | **极高** | 数千行全新 WinUI 手势/命中状态机，**必须待 Windows 真机环境单开 PR 验收**；本轮仅修语言/主题/按钮统高 |
| **【拆分后续独立 PR】**<br>Defer 2：Win `UtilitiesWindow` 透明边缘滑出壳 | 将 Windows 待办窗口改造为无标题栏透明边缘滑出动画抽屉 | **高** | 涉及多屏 DPI/任务栏遮挡/Win32 焦点边界，须 Windows 真机验证；本轮先落地单例+失焦隐藏+视觉统一 |
| **【拆分后续独立 PR】**<br>Defer 3：长截图（ScrollCapture）交互流大改 | 重构长截图实时预览面板结构与高级手势 | **高** | 本轮仅修 P0 焦点/Esc/视觉 Token 对齐，避免触碰核心图像拼接管线 |
| **【拆分后续独立 PR】**<br>Defer 4：重型物理/Shader 动效体系 | 自定义实时折射着色器、弹性物理动画重写 | **中–高** | 本轮只统一 `120/180/220ms` 克制动效时长与 `reduceMotion` 遵守，不引入额外 GPU 渲染风险 |

---

## 三、给 Lead 的最终收敛建议

1. **先落 `design-tokens.json` + 双端对比度/几何自动化单测**：把本次三模型辩论达成的所有量化数字（9 套 Hex、6 级字号、7 级圆角、3 档高度）固化成**可执行测试断言**，防止任何一位实施者在后续 PR 中无意把 `.5` 字号或 `Color.white` 硬编码带回来。
2. **三线并行的最优分工**：Phase 3 建议按「底座 Token + 共享组件（先合入基线）」→ 随后并行展开「A 线：历史/晾衣架/托盘/同步」「B 线：设置/待办/拼图/弹窗」「C 线：截图/录屏/Esc 栈与焦点安全」，最终统一用 `Scripts/build-app.sh --debug-tools` + `pasteplus-cli` 在 5 套风格 × 9 套配色下跑一遍自动化截图巡检。

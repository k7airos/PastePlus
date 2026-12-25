# 04c · Phase 2 跨模型联合辩论与规范收敛立场书（Opus）

- **评审席位**：`opus-56`（`interaction-critic` · 交互状态机、图形画布、无障碍数学校验与跨端键盘/动效一致性）
- **审阅基线**：
  - Neon 报告：`docs/ui-review/01-audit-tokens-and-history-neon.md`
  - Carbon 报告：`docs/ui-review/02-audit-settings-and-utilities-carbon.md`
  - Opus 报告：`docs/ui-review/03-audit-capture-and-interactions-opus.md`
- **阶段纪律**：Phase 2 只读互审与数值定案，未改动任何业务源码。所有色彩与透明度建议均经过 WCAG 2.1/2.2 相对亮度脚本交叉复算，所有 Windows 窗口圆角建议均已核对 `PastePlus.Native/Windowing/WindowHelper.cs` 实际互操作能力。

---

## 十项联合议题总表决速览

| # | 联合议题 | Opus 最终表决 | 核心数值 / 机制裁决摘要 |
|---:|---|---|---|
| **1** | 字号阶梯与小数点裁决 | **支持 Neon 纯整数字阶，驳回 `.5` 小数号** | 锁定 **`22 / 14 / 13 / 12 / 11 / 10`** 纯整数；截图二级条 **`11`**，全局硬底线 **`10`**；设置说明从 Carbon `11.5` 升为整数 **`12/16 Regular`** 兼顾 Win 雅黑可读性 |
| **2** | 9 套配色 WCAG AA 与语义按钮令牌 | **支持 Neon 9 色板 + 复合实心语义令牌（附 2 处修正）** | 采纳 `sakura #C73A6D` / `glassLight #006CE0` / `glassDark #3EA6FF+#081320` / `brutalDark elev #121212`；深色 `dangerFill` 微调至 **`#D6304F` + 白字 (`4.78:1`)** 补足容器边界 `>3:1` |
| **3** | 同心圆角 + 选中描边分级 + Win DWM 8px | **支持 Neon 圆角表 + 两级选中描边 (`1.0` / `0.75`)** | 小控件 `1.5px Accent@1.0`；**大卡片外框必须用 `Accent@0.75`（实算 `0.65` 在 4 套浅色 `<3:1` 违规，`0.75` 全 9 套 `≥3.06:1`）+ `3px Accent@1.0` 指示轨**；Win 按透明裁剪窗与亚克力窗分流处理 DWM 8px |
| **4** | 控件高度阶梯与历史顶栏减负 | **确立 `24 / 28 / 30(32)` 三档 + Neon 顶栏方案 B** | 截图工具栏与历史/晾衣架 `44` 顶栏统一 **`28`**；设置控件槽 **`30`**（侧栏搜索/导航 **`32`**）；Ghost 图标必保激活底框与键盘焦点环，全仓独立点击热区 **`≥ 24×24`** |
| **5** | 截图第二行套壳参数去留 | **裁决「三态上下文动态复用第二行 + 对等外观弹窗」** | **空闲选区态**第二行展示高频 `背景 / 圆角 / 留白 / 阴影`；**标注工具态**切换为 `11pt` 纯工具属性条；**录屏/OCR 态**自动收起第二行 |
| **6** | 菜单栏 / 托盘「收藏」页形态与宽度 | **面板宽统一 `352`，反对瀑布流，主推高密单列双行卡** | 2 列不等高瀑布流破坏 `↑/↓/←/→` 键盘确定性导航且 `140pt` 列宽切碎代码/URL；统一为 **`352` 宽 + `64–72` 等高单列双行预览卡**（保留图片/二维码 1:1 双列方格） |
| **7** | 窗口外壳契约与设置表单密度 | **支持 Carbon 方案 A (`MinHeight 44` / `212` / `600` / `Pad 16`) + 两类外壳** | Win `UtilitiesWindow` 单例化 + 顶栏补 **`Pin` 图钉钮** + 兑现 `AutoHidePanels`（**强制加子 `Flyout` / 文件框 / 拖拽 3 道失焦防误收守卫**）；持久工作台（拼图/设置）Esc 不闪退主窗 |
| **8** | 自绘表单控件与统一焦点环 | **支持自绘输入/热键/Win 真按钮原语 + 双层焦点环统一** | Win `InteractiveSurfaceButton` (`Margin -3, 2px Accent + 1px BgBase`) 与 macOS `1px 缝 + 2px Accent@1.0` **像素级完全同构**；输入框用内聚 `1.5px Accent` 描边，卡片流用 Selected 态代焦点环 |
| **9** | 破坏性确认、10 层 Esc 栈与截图/录屏保护 | **无缝合并 Carbon 两级确认入 10 层 Esc 栈** | 单条删除与 **Agent 清空对话**走 `5s` 撤销条；不可逆走宿主内 `PanelConfirmationDialog`（默认焦点在取消、Focus Trap、Esc 仅关遮罩）；有标注按 Esc 双端进 `CaptureMemory` + `2.2s` 提示；录屏全路径零静默删档 |
| **10** | Phase 3 实施边界与风险把控 | **划定 4 批 Must-Have，剥离 3 项重型新业务入后续 PR** | 本分支必做：P0 止血 + Token 2.0/无障碍原语 + 历史/托盘/截图/设置 UI 统一；**剥离** Win 长图分页纯 C# 可视化画布重写、Win 新增套壳渲染管线及跨端新存储/识码业务逻辑 |

---

## 逐项深度评议、隐患排雷与精确数值方案

### 议题 1：字号阶梯与小数点裁决（Neon 纯整数 vs Carbon `.5` 半像素）

#### 1.1 明确表决
**裁决采用 Neon 的纯整数字号阶梯（`22 / 14 / 13 / 12 / 11 / 10`），全面废除 Carbon 方案中的 `13.5 / 12.5 / 11.5 / 10.5` 半像素字号；全局绝对下限锁定 `10pt/epx`（严控适用范围），截图第二行锁定 `11pt/epx`，并将设置说明/脚注向上收敛至整数 `12 / 16 Regular`（或 `11` 配高对比 `TextMuted` + 单行渐进披露）。**

#### 1.2 另两位方案中的隐患剖析
1. **Carbon `13.5 / 11.5` 在非 Retina 与 Windows 100%–150% DPI 下的栅格化失真隐患**：
   - 在桌面办公极常见的 **100% DPI（1× 外接显示器）** 上，`11.5epx` 与 `13.5epx` 落在 `0.5` 物理像素边界；在 Windows 笔记本最主流的 **150% DPI（1.5×）** 上，`11.5 × 1.5 = 17.25px`、`13.5 × 1.5 = 20.25px` 仍落在 `0.25` 亚像素上。对于多横笔汉字（如「置」「史」「录」「键」），DirectWrite / CoreText 的灰阶次像素抗锯齿会导致同一汉字内部**有的横笔 1px 浓黑、相邻横笔 2px 发灰**（阴阳笔画）。
   - 反观纯整数 `10 / 12 / 14` 在 100%（`10/12/14px`）、150%（`15/18/21px`）、200%（`20/24/28px`）下 100% 命中整数物理像素栅格。事实上，Carbon 自己引用的 Fluent 2 官方 Type Ramp（`12 / 14 / 18 / 20 / 28`）与 Apple HIG 均无任何 `.5` 字号。
2. **Neon `font-caption = 11` 直接用于 Windows 多行设置说明的可读性隐患**：
   - Carbon 指出的 Windows 字体基因差异完全属实：**`Microsoft YaHei UI` 没有 `Medium (500)` 字重**（请求 `500` 会直接回退到 `400 Regular`），`11epx Regular` 灰字在多行设置解释中确实偏单薄（这也是 Fluent 2 将 `Caption` 定为 `12/16` 的根本原因）。

#### 1.3 最终收敛字阶表（双端零小数点、中英混排安全）

| 语义 Token | 字号 (`pt`/`epx`) | 行高 (`pt`/`epx`) | 字重（mac / win） | 精确职责边界 |
|---|---:|---:|---|---|
| `font-page-title` | **`22`** | `28` | SemiBold / SemiBold（Brutal 用 `.black`） | 设置页一级大标题。**采纳 Neon `T-05`**：`Brutalism` 废除无中文字形的 `Impact`/`Menlo`，`Cyberpunk` 移除 `.italic()` 消除英斜中直割裂 |
| `font-section-title` | **`14`** | `20` | SemiBold / SemiBold | 模态确认框标题、空状态主标题、高级折叠抽屉主标题 |
| `font-body` | **`13`** | `19` (`lineSpacing 2.5`) | Regular（设置行标题用 Medium / Win `TextPrimary`） | 历史/晾衣架/托盘预览正文、搜索输入、**设置行主标题**（从 Carbon `13.5` 收敛至整数 `13`，靠 `15–19:1` 主文高对比度稳住层级） |
| `font-label` | **`12`** | `16` | SemiBold（**设置行 `detail` 与 `Footnote` 用 `12 Regular`**） | 按钮、筛选胶囊、设置分组头 `GroupHeader`、横幅标题；**设置行辅助说明与组底脚注统一采用整数 `12 / 16 Regular`**（替代 Carbon `11.5`，100% 对齐 Fluent 2 `Caption`！） |
| `font-caption` | **`11`** | `15` | Medium / Regular | **截图工具栏第二行标签与数值**、套壳/录屏弹窗字段标签、AI 快捷气泡、文件卡文件名、链接域名、分段选择器 |
| `font-mono` | **`11`** | `15` | Medium Monospaced | 快捷键、版本号、滑块读数、录屏/长截图计时与尺寸（全局强制 `monospacedDigit` / `Tabular`） |
| `font-micro` | **`10`** | `14` | Medium / SemiBold | **全局绝对底线**（消灭全部 `7.5 / 8 / 8.5 / 9 / 9.5`）：仅限 `NEW / BETA` 微徽章、卡片时间戳、卡片底栏来源与字数、格式角标、`+N` 计数 |

---

### 议题 2：9 套配色 WCAG AA 与语义按钮令牌终版

#### 2.1 明确表决
**采纳 Neon 全面重校后的 9 套配色表（含双端统一命名「绯樱和纸 / Sakura Paper」、双端 `glassLight / glassDark` 表面色收敛、`brutalDark bgElevated #121212`），并拍板新增 `dangerFill` + `dangerForeground` + `successForeground` 三个语义前景色/实底令牌；同时对 Neon 色板中的深色 `dangerFill` 容器对比度与绯樱胶囊底叠加做 2 处精确微调。**

#### 2.2 交叉数学复算结论与隐患修正
1. **为什么 Neon 的 `sakura #C73A6D` 与 `glassLight #006CE0` 优于我 Phase 1 的候选值**：
   - 经脚本双向验算：我 Phase 1 候选的 `sakura #D6336C` 对白字虽达 `4.62:1`，但作为强调色文字压在绯樱底板 `#FDF2F6` 上仅 **`4.22:1`**（`< 4.5:1`）；`glassLight #0071E3` 压在 `#F3F6FA` 上仅 **`4.33:1`**。
   - Neon 选定的 **`sakura #C73A6D`**（对白字 **`4.94:1`**、对 `#FDF2F6` 底板 **`4.51:1`**）与 **`glassLight #006CE0`**（对白字 **`4.97:1`**、对 `#F3F6FA` 底板 **`4.59:1`**）实现了**单色双向同时打穿 AA `4.5:1`**，无需额外拆分 `accentSolidFill`！`glassDark` 采用 `#3EA6FF` + 深墨前景色 `#081320` 达 **`7.21:1` AAA**，同样完美。
2. **修正隐患 1 — Neon 深色 `dangerFill #C92A47` 的容器边界对比度不足 `3.0:1`**：
   - 实算 `#C92A47` 对白字为 `5.38:1`，但当删除主按钮落在深色弹窗/高亮表面（如 `glassDark #242C3A` 或 `ink #1C2434`）上时，按钮底色与背景的对比度仅 **`2.61:1–2.89:1`**（低于 WCAG 1.4.11 非文本边界 `3.0:1`）。
   - **精确修正**：5 套深色主题统一取 **`dangerFill = #D6304F`** + **`dangerForeground = #FFFFFF`**（白字对比度 **`4.78:1` ✅**，对 `#1A202B` 浮层底 **`3.42:1` ✅**），且实心危险按钮统一叠 `1px danger@0.65` 高光内描边（边界对比度 `> 4.8:1`）。4 套浅色主题 `dangerFill = danger`（`#C53B59 / #C42F47 / #C9264B / #C01C37`）+ `#FFFFFF`（`5.07–6.06:1`）。这样**全 9 套主题的危险主按钮永远符合用户“红底白字”直觉，且文字与按钮边界双双达标 AA**！
3. **修正隐患 2 — `sakura` 语义色压在灰粉 `bgHighlight` 上的对比度回落**：
   - `sakura` 的 10 个语义色在 `#FFFFFF` 上达 `4.86–6.29:1`，但若直接把语义色文字画在灰粉 `bgHighlight (#F7E6EC)` 上，`accent` / `success` / `kindImage` 会回落至 `4.11–4.25:1`。
   - **精确规则**：凡承载语义色文字的徽标/类型胶囊，其背景固定采用 `该语义色 @ 0.10` 叠在 `bgElevated` 上（而非灰底 `bgHighlight`），并严格执行 Neon 提出的 **`textDim` 禁用于任何可读文本**（可读次要元数据一律走 `textMuted`，9 套全场景 `≥ 4.65:1`）。

---

### 议题 3：同心圆角表 + 选中描边分级权重 + Windows DWM 8px 协调

#### 3.1 明确表决
**采纳 Neon 的 5 形态同心圆角矩阵（`panel 20/24/14/0/0`、`popover 16/20/12/0/0`、`card & hangingCard 12/14/8/0/0`、`tile & control 8/10/6/0/0`、`media 6/6/4/0/0`）；确立「小控件 `1.5px Accent@1.0` vs 大卡片 `1.5px(2.0px) Accent@0.75` + `3px Accent@1.0` 指示轨」两级选中描边；Windows 无边框窗口按「透明分层裁剪窗」与「DWM 亚克力窗」两套机制精确消解 8px 冲突。**

#### 3.2 选中描边透明度的关键数学排雷（为什么必须是 `0.75` 而非 `0.65`）
我在 Phase 1 曾探讨大卡片用 `Accent@0.65` 减轻高饱和主题刺眼感，但对 Neon 修订后的 9 套色板执行全矩阵 Alpha 合成实算后发现：
- **`Accent@0.65` 违规**：在 `paper`（`2.58:1`）、`sakura`（`2.64:1`）、`glassLight`（`2.64:1`）、`brutalLight`（`2.82:1`）四套浅色主题下均 **`< 3.0:1`**，未通过 WCAG 1.4.11！
- **`Accent@0.75` 恰好全线过关**：当透明度定在 **`0.75`** 时，全 9 套配色在 `bgBase` 与 `bgElevated` 上的最差对比度升至 **`3.06:1`（`paper on base`）**，其余为 `3.15–11.8:1`——**100% 独立通过 WCAG 1.4.11 AA**，同时在 `cyberNight` / `ink` / `pixelNight` 深色主题下削减了 25% 刺眼眩光！

| 控件层级 | 选中底色 | 选中描边 | 辅助几何锚点 |
|---|---|---|---|
| **小控件（`≤ 40` 高：截图按钮、筛选/分段胶囊、色板、复选框）** | `Accent@0.14` 叠当前层 | **`1.5px`（Pixel/Brutal `2.0px`）`Accent@1.0`** | — |
| **大卡片（`176×176` 历史/挂卡、托盘收藏卡、收藏夹瓷砖、主题大卡）** | **保持 `BgElevated` 不变**（修复 Win 浅色选中变暗下陷 Bug `H-06`！） | **`1.5px`（Pixel/Brutal `2.0px`）`Accent@0.75`** | 左侧 **`3px Accent@1.0` `PanelAccentRail`** |

#### 3.3 Windows 11 DWM `8epx` 裁切伪影根治规则（核对 `WindowHelper.cs` 实况）
源码核查表明：`TrayWindow.cs:149` 与 `FolderGridWindow.cs:98` 无条件调用了 `WindowHelper.UseRoundedCorners(Hwnd)`（强制 DWM `8epx` 圆角，连 `Pixel`/`Brutalism` 0px 直角主题也被错误切成圆角，且内部 `12/16px` 描边四角漏出双圆角伪影）。双端协调铁律如下：
1. **瞬态气泡与 HUD 窗（`FolderGridWindow`、`PinWindow`、`SyncHudWindow`、`RecordingWindow`、`ScrollingCaptureWindow`）**：统一使用仓库现成的透明裁剪宿主 **`FloatingWindow.Prepare(this)` + `FloatingWindow.ClipToClient(this)`**，不调 `UseRoundedCorners`，由内部根 `Border` 精确渲染 `popoverCorner`（`16 / 20 / 12 / 0 / 0`），实现与 macOS 1:1 的同心圆角与赛博切角/像素直角。
2. **挂载系统 `DesktopAcrylicBackdrop` 的面板窗（`HistoryWindow`、`TrayWindow`）**：统一调用 **`WindowHelper.SetRoundedCorners(Hwnd, palette.PanelCorner > 0)`**（确保 Pixel/Brutal 真正切回 `DWMWCP_DONOTROUND` 锐利直角！）；当 `PanelCorner > 0` 时，Windows 侧 HWND 最外圈贴边描边锁定为与 DWM 一致的 **`8epx`**，内部卡片/瓷砖圆角按 `8epx` 同心递减（或留 `≥ 8epx` 透明外边距），严禁在 `8epx` DWM 裁切边上直接画 `16/20epx` 贴边线框。

---

### 议题 4：全应用控件高度阶梯与历史顶栏减负幅度

#### 4.1 明确表决
**确立全应用 `24 / 28 / 30(32)` 三档标准控件高度；历史面板与晾衣架顶栏采纳 Neon 的「`44` 顶栏内全控件统一 `28` 高 + Ghost 无框图标 + 方案 B（双端统一右侧 8 钮：`Star / Pin / Folder / ⋯ | Multi / Delete / Settings / Close`）」。**

#### 4.2 高度分工与无障碍防误触守卫
| 档位 | 标准高度 (`pt`/`epx`) | 适用范围 | 热区与交互约束 |
|---|---:|---|---|
| **Tier 1 · 微附属控件** | **`24 × 24`** | 搜索框清空 `×`、横幅关闭 `✕`、AI 徽章停止 `✕`、设置问号 `?`、步进器 `−/+`、收藏夹气泡顶栏小钮、HUD 取消 `✕` | **全仓最小独立点击热区硬锁 `24×24`**（彻底清除现存 `9×9 / 12×12 / 15×15 / 18×18 / 20×20`，满足 WCAG 2.5.8 AA） |
| **Tier 2 · 高密工具栏控件** | **`28`** | **截图主工具栏 22 钮 & 二级属性条**、**历史卡片栏/晾衣架 `44` 顶栏全控件**（搜索框、筛选胶囊、状态胶囊、Ghost 图标）、**菜单栏/托盘搜索行** | 截图 22 钮维持 `28×28` 可保证满配宽 `~733` 不超屏；历史 `44` 顶栏内上下各留 `8` 对称留白，终结 `24/26/28/30/32` 混排 |
| **Tier 3 · 表单与导航控件** | **`30`**（侧栏 **`32`**） | **设置页右侧三档控件槽**（`PanelTextField`、`HotKeyRecorder`、下拉框、操作胶囊钮）；设置侧栏置顶搜索框与导航行取 **`32`** | 匹配设置行 `MinHeight = 44 / 58` 的舒展表单节奏，给文本编辑光标与等宽快捷键留足纵向空间 |

- **对 Neon Ghost 无框图标的两条强制交互补丁**：
  1. **激活态绝不隐身**：常态无底无框（`textSecondary`），Hover 出 `bgHover` 底，Pressed 缩 `0.94`；但凡处于**已激活/已勾选状态**（如当前卡已星标 `Star`、已开启 `Multi` 多选、已展开 `Folder`），必须渲染 **`Accent@0.14` 底 + `1.5px Accent@1.0` 实色描边**，且键盘 Tab 聚焦时绘制完整双层焦点环。
  2. **破坏性隔离**：「批量删除 `Delete`」右侧或与单卡操作组之间必须隔开 `8 + 1px×16 竖线 + 8`，且 Windows 历史顶栏同步补齐 `Star`、`Pin`、`⋯`，消除双端功能可见度落差。

---

### 议题 5：截图第二行套壳参数去留

#### 5.1 明确表决
**裁决采用「三态上下文动态复用第二行（Contextual Sub-Toolbar）+ 外观弹窗进阶配置」方案！**

#### 5.2 为什么这是兼顾「一键美化效率」与「11pt / 24px 无障碍改造」的唯一最优解
- 若按现状把 `Width / Curve / ① / Color` 与 `Radius / Pad / Shadow` 永远拼在一行，升至 `11pt` 字号与 `20–24` 色板热区后第二行总宽将突破 `820`，在小屏必溢出；
- 但若把 `Radius / Pad / Shadow` 彻底逐出第二行、强迫用户每次点开弹窗，又会重创「框选完不画标注、直接微调圆角/阴影点复制」这一高频路径。
- **三态动态切换精确规则（macOS & Windows 双端统一）**：
  1. **空闲选区态（未选中任何绘图工具，且未展开录屏/OCR/Agent 面板）**：第二行（高 `28`，标签/数值 `11`）默认作为 **「画布快捷外观条」**，展示 `[圆角 滑块] [留白 滑块] [阴影 开关]`（macOS 右附 `[更多外观▾]` 直达完整 `ScreenshotFramingPopover` 配置渐变背景、窗口顶栏与外框比例），总宽仅 `~420–480`。
  2. **绘图工具激活态 / 选中标注对象态**：第二行**即时切换为纯粹的「当前工具属性条」**（线宽/字号/马赛克强度 + 曲率/序号 + `14×14` 视觉 / `20–24` 热区色板），总宽 `~420–500`，永不超过第一行！
  3. **录屏设置弹窗 / OCR 抽屉 / 长截图进行态**：第二行**自动收起隐藏**，彻底根治 `preview-recording.png` 中配置录屏时底下还亮着箭头属性条的交互混乱。

---

### 议题 6：菜单栏下拉 / 托盘「收藏」页形态与宽度

#### 6.1 明确表决
**支持将双端菜单栏/托盘面板宽度收敛至 `352`（macOS `320 → 352pt`，Windows `360 → 352epx` 或保持 `352–360`），但明确投票反对在「收藏」页保留 2 列不等高瀑布流；裁决双端「收藏」页统一为「单列高密双行等高预览卡（高 `64–72`）」。**

#### 6.2 交互与键盘导航硬伤论证
1. **2 列不等高瀑布流会摧毁紧凑面板的键盘盲操确定性**：
   - 托盘面板的核心场景是 `热键呼出 → ↓/↑ 选条 → Enter 粘贴`。在 2 列不等高瀑布流中，左右卡片底边错位，按 `↓` 键无论按数组索引走（跳到右上方）还是按空间 Y 坐标走，焦点轨迹都会忽左忽右跳跃；用户眼球也被迫做 Z 字形双列折返扫读。
2. **窄列严重切碎高价值收藏内容**：
   - 收藏页里最高频的是常用提示词、代码片段、URL、地址与命令。即便面板扩至 `352`，2 列每列文本净宽仍仅 `~142`（每行仅 10 个汉字 / 18 个等宽字符）；改为**单列全宽卡片行**（净宽 `~316`，每行 24 个汉字 / 42 个字符），2 行 `13pt Regular`（`lineSpacing 2.5`）即可完整呈现语义，一屏稳定容纳 **6–7 条**（瀑布流仅 3–4 条）。
3. **收藏卡片行内部精确结构（根治 `preview-themes.png` 全部缺陷）**：
   - 外框 `tileCorner`（`8 / 10 / 6 / 0`），底色 `BgElevated`（Hover 切 `BgHover`，选中 `1.5px Accent@0.75` + 左侧 `3px Accent` 轨，修复 `M-03` 同色零悬停与双描边）；
   - 主体：文本/链接显示 2 行 `13pt Regular`；颜色记录左侧带 `28×28` 实色圆角块 + Hex 值；图片记录右侧带 `44×44` 缩略图；
   - 底栏单行：`[⌘1..9 快捷键角标 10pt Mono]` + `[类型/长度 10pt TextMuted]` + 右侧 `[● 收藏夹色点]`（彻底消灭右上角圆点盖住正文首行的 `M-01` 事故）；
   - 同时保留「图片」与「二维码」标签页为**严格 1:1 等高双列方格**（Windows `TrayWindow` 图片页废除塞入 `164×164 HistoryCard` 的 `M-02` 做法，1:1 对齐 macOS 纯净缩略图格），此时 `←/→` 水平 ±1、`↑/↓` 垂直 ±2 完全线性可预期！

---

### 议题 7：窗口外壳契约与设置表单密度

#### 7.1 明确表决
1. **设置表单密度**：**完全赞同 Carbon 方案 A**——双端统一紧凑分组卡片结构，窗口默认 `812×600`（最小 `700×460`），侧栏宽 **`212`**，阅读列 **`MaxWidth = 600`**（外边距 `L28/T24/R28/B28`），分区间距 **`20`**，**组内所有行与分隔线水平内边距 100% 强制统一为 `16`**（清除 macOS 全部 14 处 `14pt` 锯齿），单行 `MinHeight = 44`、双行 `58`，右侧强制对齐 **`124 / 168 / 220`** 三档控件宽度槽（且行内 `detail` 限 1 行 ≤28 汉字，长机制说明收进 `?` 气泡或组底 `Footnote`）。
2. **窗口外壳两类契约与 Windows `UtilitiesWindow`**：支持划为 **「速查抽屉/浮层」** 与 **「独立工作台窗口（设置 + 拼图）」** 两类；Windows `UtilitiesWindow`（待办/二维码）改为**单例窗口（最小 `560×420`）+ 顶栏补 `Pin` 钉住按钮 + 未钉住时响应 `AutoHidePanels` 失焦自动收起**。

#### 7.2 防止失焦自动收起变交互事故的 3 道必加守卫
Windows `UtilitiesWindow` 在接入 `WindowActivationState.Deactivated` 自动隐藏时，**严禁裸写失焦即 `Hide()`**，必须照搬 macOS 面板验证过的 3 道守卫：
1. **内部子浮层/系统对话框豁免**：当待办编辑 `Flyout`、右键 `MenuFlyout`、日期选择浮层或二维码保存 `SaveFileDialog` 处于打开状态时，主窗失焦**绝不自动隐藏**；
2. **跨应用拖放豁免**：从待办/二维码向外发起拖拽会话期间挂起自动隐藏；
3. **显式图钉锁（Pin Toggle）**：顶栏右上角提供与 macOS 对齐的图钉按钮（开启后 `IsAlwaysOnTop = true` 且忽略失焦收起），保障用户「钉在屏幕一角对照待办写文档」的核心工作流。
- **持久工作台的 Esc 边界**：设置窗口与拼图窗口属于持久工作台，按 `Esc` 仅退出搜索词、关闭子弹窗或取消当前选中的拼图槽位（Windows `CollageWindow.cs:1202` 必须对齐 macOS 先取消槽位选中，**禁止在已有拼图素材时单次按 Esc 直接关窗毁进度**！关工作台走 `⌘W / Ctrl+W` 或关闭钮）。

---

### 议题 8：5 套主题下的自绘表单控件与统一焦点环

#### 8.1 明确表决
1. **自绘表单边界**：双端全面落地 **`PanelTextField` / `PanelSecureField`**（消灭 macOS 15+ 处 `.roundedBorder`）、**`HotKeyRecorder`**（消灭 Win 裸 `TextBox` 并补悬停清空 `×` 与框外横幅报错）与 **Windows `InteractiveSurfaceButton`**（彻底消灭全仓 `Border + Tapped` 伪按钮！）；分段选择器严格锁死 **`2–4` 项**（4 处违规 5 段全部改为 `168` 宽下拉框或比例列表）；下拉菜单外框在双端统一走 `124 / 168 / 220` 槽位与主题圆角，点击仍弹系统原生 `NSMenu` / `MenuFlyout` 以保留原生加速键与读屏兼容。
2. **统一焦点环契约**：**确立「`1px BgBase` 内隔离缝 + `2px Accent@1.0` 外环（总外扩 `3px`）」为双端唯一标准键盘焦点环！**

#### 8.2 双端焦点环像素级同构证明与适用细则
- Carbon 为 WinUI `InteractiveSurfaceButton` 设计的系统焦点参数（`FocusVisualPrimaryBrush = Accent (2epx)`、`FocusVisualSecondaryBrush = BgBase (1epx)`、`FocusVisualMargin = -3`）与我报告 §4.1 推导的无障碍焦点环（`1px BgBase 隔离缝 + 2px Accent@1.0`）**在几何与色彩上 100% 等价**！全 9 套修订配色下聚焦前后对比度变化均 `≥ 3.17:1`（满足 WCAG 2.4.7 AA 与 2.4.13 AAA）。
- **三条执行细则**：
  1. **仅键盘导航显示（`:focus-visible`）**：鼠标点击不残留外环，仅 Tab / 方向键聚焦时显现；
  2. **文本输入框内聚聚焦**：`PanelTextField` / 搜索框聚焦时不外扩 `3px` 双环，改用 **`1.5px Accent@1.0` 内聚描边 + 底色提亮**（非法输入切 `1.5px Danger@1.0`），避免相邻设置行外环相撞；
  3. **内容卡片流免双框**：历史面板、晾衣架、托盘列表的卡片/行继续由 Selected 态（`1.5px Accent@0.75` + `3px Accent@1.0` 轨）兼任键盘焦点指示；设置窗内保留的原生 `ToggleSwitch` / `Slider` 将焦点框画刷同步设为 `Accent` + `BgBase`。

---

### 议题 9：破坏性确认、10 层 Esc 栈与截图/录屏保护

#### 9.1 明确表决
**将 Carbon 的两级破坏性确认（可逆 `5s` 撤销条 + 不可逆宿主内非模态 `PanelConfirmationDialog`）正式合入全应用 10 层 Esc 栈，全仓清零 `NSAlert.runModal()` 与 Win32 `MessageBox`；拍板截图有标注按 Esc「双端自动写入 `CaptureMemory` 秒退 + `2.2s` 轻提示」，录屏执行「录制中/导出中/保存取消全路径零静默删档」。**

#### 9.2 统一状态机整合契约（Esc 栈 × 破坏性确认 × 截图录屏）
1. **两级破坏性操作精确分流**：
   - **Level 1 · 单项可逆操作（零弹窗 + 面板底部 `5s` `PanelFeedbackBanner` 撤销条 + 支持 `⌘Z/Ctrl+Z`）**：单条历史删除、单条待办删除、单个二维码删除、拼图单格移除、**截图 Agent 对话「清空对话记录」**（修复 `P1-21`，且清空钮热区升至 `24×24` 并与关闭钮间隔 `≥ 8`）。
   - **Level 2 · 批量或不可逆操作（宿主窗口内非模态遮罩 `PanelConfirmationDialog`）**：清空历史、批量删除多选历史、移除同步设备、退出同步、删除 AI 模型服务、迁移数据目录。主按钮统一用 **`dangerFill` + `dangerForeground`（红底白字）** 并写出明确动词（如「清空记录」「移除设备」）。
2. **`PanelConfirmationDialog` 在 10 层 Esc 栈中的位置与焦点锁**：
   - 位于 **Layer 2.5（高于子面板 Layer 3，低于输入法 Layer 0 与 Tooltip Layer 1）**：
     - 弹出瞬间默认焦点强制落在 **`[取消]`**，启用对话框内 **Tab / `←` / `→` 焦点闭环（Focus Trap）**；
     - 按 **`Esc`** 仅关闭确认遮罩并将焦点还给原触发按钮，**严禁事件继续冒泡关闭底下的历史面板或设置窗**；
     - 全程非模态（不调 `runModal()` / `MessageBox`），后台全局快捷键 100% 畅通。
3. **截图 10 层 Esc 退出与标注记忆终版体验**：
   - 严格逐层剥离：`0. 输入法组词放行` → `1. 关 Tooltip/取色盘/AI 悬停气泡` → `2. 取消正在拖拽的当前一笔` → `3. 停 AI 生成 / 关套壳·录屏·OCR·Agent 子面板` → `4. 提交非空文字草稿` → **`5. 取消当前选中的标注对象`** → **`6. 放下当前绘图工具回到指针选择态`** → `8. 无标注直接退出` → **`9. 有标注退出`**：
   - 因为有了第 5、6 两层缓冲，用户按 `Esc` 想放下画笔时不会再误退截图；当处于空闲选择态再按 `Esc` 触发第 9 层退出时，**macOS 与 Windows 双端统一先将选区与全部标注原子写入 `CaptureMemory`（修复 Windows `P0-3`），立即退出并在屏幕底部/顶部给出 `2.2s` 非抢焦轻提示：「已暂存标注，下次截图按 `,` 恢复」**（仅当用户在设置中关闭了截图记忆时，才在工具栏上方弹内联二次确认胶囊）。右键退出截图与第 8/9 层共享同一判断函数。
4. **录屏与长截图防毁档终版契约**：
   - **双端录屏 HUD 与长截图 HUD 统一不抢焦点**（修复 macOS 开录后按空格即停录与吞打字 `P1-9`）；需要键盘停录/完成时通过注册会话级全局快捷键实现，HUD Tooltip 只显示真实全局生效的按键（修复 Windows 死键提示 `P1-8 / P1-30`）；
   - **录制中防误触删档（`P0-1`）**：点取消 `✕`（或聚焦 HUD 按 `Esc`）且录制 `≥ 1s` 时，录制不停，展开内联保护三选 **`[继续录制（默认焦点）]` `[停止并保存]` `[丢弃录像（dangerFill）]`**；导出合成中禁用取消；
   - **macOS 保存框点「取消」对齐 Windows（`P0-2`）**：严禁调 `tearDown()` 删文件，退回 HUD「未保存」态并提供 **`[重新保存]` `[丢弃]`**；双端 HUD 改为弹性宽度（`MinWidth 360, MaxWidth WorkArea - 48`），彻底消除英文提示裁切（`P1-26`）。

---

### 议题 10：Phase 3 实施边界与风险把控（Must-Have vs 拆分后续 PR）

#### 10.1 风险评估
三份评审共识别 **150+ 项** 问题，而本仓库同时维护 **macOS Swift 6（含严格包体积优化约束 `ViewPart` / `dynamic`）** 与 **Windows .NET 10 WinUI 3 Native AOT（100% 纯代码无 XAML、零反射）**，且当前在 macOS 开发机上只能通过 `bash windows/scripts/check-on-mac.sh` 做 Windows 编译与单元测试校验，无法在 Mac 上直接跑 WinUI 3 GPU 画布渲染。若把「重型新画布/新业务功能开发」混入本轮 UI 设计系统升级分支，极易引入未经 Windows 真机渲染验证的回归缺陷。

#### 10.2 本轮 `feat/ui-design-overhaul` 必做范围（Must-Have · 建议分 4 个原子批次推进）

1. **Batch 3.1 · P0 安全止血、输入法守卫与窗口外壳纠偏（零视觉分歧，最先落袋）**：
   - 录屏防毁档（Esc 三选保护 + macOS 保存取消不删文件 + HUD 不抢焦与弹性宽度防英文裁切）；
   - Windows 截图 Esc 写入 `CaptureMemory` + 钉图关闭钮改 `Tapped/PointerReleased`（WCAG 2.5.2）；
   - macOS 历史/晾衣架/待办补齐 `PanelEventRouting.hasMarkedText` 输入法守卫；
   - 落地宿主内非模态 `PanelConfirmationDialog`，清除 macOS `NSAlert.runModal()` 与 Windows 设置页 Win32 `MessageBox`；
   - 修复 macOS `CollagePanelView` `.premiumPanelBackground()` 顶角缺口、Windows `UtilitiesWindow`（单例 + 最小尺寸 + `Pin` + 三守卫 `AutoHidePanels`）、Windows `CollageWindow`（最小尺寸 + `ApplyLanguage()` + Esc 先退槽位选中）、Windows `TextResultDialog`（`RequestedTheme` 绑定 + 顶栏收纳）及全仓漏网硬编码中文 `L(zh, en)`。
2. **Batch 3.2 · Design Token 2.0、WCAG AA 9 色板与无障碍交互原语基建**：
   - 双端 `PanelDesign.swift` & `Palette.cs` 同步更新 9 色板 + `dangerFill / dangerForeground / successForeground` + 纯整数字阶（`≥ 10pt`，清理 `Impact/Menlo` 与赛博 `.italic()`）+ 同心圆角表 + 两级选中描边（`1.0` / `0.75`）+ 禁用态 `0.40` + Windows `Motion.AnimationsEnabled` 实时读取与退场加速曲线；
   - 落地 Windows `InteractiveSurfaceButton`（补齐全部自定义按钮/侧栏/分段器/截图按钮的 Tab 焦点与 `-3` 双层焦点环）与 `HotKeyRecorder`；落地 macOS 自定义按钮焦点环、`PanelTextField`（替换 15+ 处 `.roundedBorder`）、`BrutalToggleStyle` 无障碍值与全仓 `≥ 24×24` 热区；
   - 在 `PastePlusCoreBehaviorTests` 与 `PastePlus.Tests` 增加 9 套配色 WCAG 对比度下限自动化回归测试。
3. **Batch 3.3 · 历史面板、晾衣架、托盘与同步界面重构**：
   - 历史/晾衣架 `44` 顶栏统一 `28` 高度 + Ghost 无框图标 + 方案 B 双端 8 钮 + 晾衣架展开防溢出 + 挂件避让色带 + 背景图 scrim 保底 + macOS 文件卡补文件名 + Windows 选中卡保 `BgElevated`；
   - 托盘/菜单栏扩至 `352`、DWM 圆角分流（`SetRoundedCorners` / `ClipToClient`）、收藏页单列高密双行卡片、Windows 托盘图片页 1:1 缩略图格、`IncomingCard` 与 `DeviceBar` 高对比度改造。
4. **Batch 3.4 · 截图/录屏浮层精修与设置页栅格统一**：
   - 截图主工具栏 6 组 5 线、「复制」唯一实底 CTA 与工具 Selected 解耦、第二行三态动态复用（`28` 高 / `11` 字 / `20–24` 热区）、选区三明治黑白双色护边、截图层全覆盖应用内 Tooltip、AI 气泡 `250ms` 延迟、录屏弹窗双列开关 `Spacer()` 右对齐 + 废除 `"Sens."` 缩写、10 层 Esc 栈与方向键 `1px/10px` 微调（含钉图）；
   - 设置窗口 `212` 侧栏 / `600` 阅读列 / 统一 `16` 水平内边距 / 右侧 `124 / 168 / 220` 三档宽度槽 / 4 处违规 5 段选择器整改 / Windows 快速操作与预设迁移紧凑单卡复合行 / macOS 外观页补回 `104pt` 背景实时微缩预览条 / 搜索 `↑/↓` 键盘选行与高亮修复；同步更新 `windows/DESIGN.md`。

#### 10.3 明确建议拆分至后续独立 Feature PR 的 3 项（Defer out of UI Overhaul）

| 建议拆分项 | 拆分理由（工程与质量把控） | 本分支先行保底措施 |
|---|---|---|
| **1. Windows `CollageWindow.Pager` 长图分页可视化三栏画布重写**（Carbon `UTL-P1-07`） | 需在无 XAML 的纯 C# WinUI 3 中手写长图缩放视口、虚线切线实时渲染与单页命中复制，在 Mac 上仅靠 `check-on-mac.sh` 盲编无法验证 DPI 坐标与大图显存表现 | 本分支先修复现有 `Pager` 弹窗的主题绑定，并将违规 5 段比例选择器改为清晰列表 |
| **2. Windows 完整复刻 macOS `ScreenshotFramingPopoverView`**（渐变背景预设、窗口顶栏模拟、画布比例裁切） | 不仅涉及 UI 弹窗，还需在 `PastePlus.Core` / `PastePlus.App` 截图合成导出管线中新增窗口顶栏绘制与比例扩边渲染逻辑，属跨层新特性 | 本分支先把 Windows 现有的圆角/留白/阴影滑块迁入统一的动态第二行与 `11epx / 24epx` 规范 |
| **3. 跨端新存储/识码业务逻辑补齐**（Win 新增「粘贴后保持原位」排序逻辑、macOS 二维码页新增文本生成二维码与剪贴板图片识码业务） | 触及 `PastePlusCore` / `PastePlus.Core` 数据库更新策略与图像编解码新调用链，不应与纯界面/交互重构耦合在同一分支 | 仅涉及已有数据展示的对齐（如 macOS 存储卡补显示已有收藏数、macOS 外观页补背景预览条）保留在本分支 Batch 3.4 |

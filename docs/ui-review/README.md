# PastePlus 全量界面与交互设计评审与优化（交接总控文档）

> 本文档为多模型协同评审、规范收敛、实施与验收的唯一交接索引（SSOT）。若会话中断，新会话只需读取本目录文档即可无缝续接。

## 1. 工作区与分支信息

- **主仓库**：`/Users/aatrox/.oh-my-zzhub/PastePlus`
- **独立 Worktree**：`/Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul`
- **开发分支**：`feat/ui-design-overhaul`（基于 `main` @ `68ca3b6`）
- **合并约定**：未经用户明确确认，所有产出仅保留在 `feat/ui-design-overhaul` 分支与独立 worktree 中，不合并回 `main`。

## 2. 协同成员分工

| Worker Label | 模型与推理档位 | 角色 | 对标公开设计规范 | Phase 1 评审范围 | Phase 1 报告 |
| :--- | :--- | :--- | :--- | :--- | :--- |
| `gemini-neon` | Gemini Neon (`xhigh`) | `design-architect` | Apple HIG (macOS / Liquid Glass)、Linear / Raycast 桌面工具规范 | 全局 Design Token、6 套主题、主历史面板（卡片栏 / 晾衣架 / 菜单栏托盘 / 收藏夹 / 同步设备栏 / 检查器 / 删除确认），含 macOS 与 Windows 对齐 | `01-audit-tokens-and-history-neon.md` |
| `gemini-carbon` | Gemini Carbon (`high`) | `ux-settings-auditor` | Microsoft Fluent 2 (WinUI 3)、Vercel Geist / Radix UI / macOS System Settings | 设置窗口全部分区（通用 / 外观 / 快捷键 / 历史与存储 / 面板 / 截图 / 录屏 / 同步 / Agent / 诊断 / 引导与搜索）、工具面板（待办 / 二维码 / 拼图 / 同步 HUD / 非模态提示） | `02-audit-settings-and-utilities-carbon.md` |
| `opus-56` | Claude Opus 5.6 (`high`) | `interaction-critic` | Material Design 3 (State Layers / WCAG / Motion)、Figma UI3 / CleanShot X / Arc / Shottr | 截图遮罩 / 工具栏 / 框选 / 套壳弹窗 / Agent 画布 / 钉图 / 长截图 / 录屏 HUD；全应用交互状态机、键盘焦点与 Esc 分层、拖拽反馈、动效曲线与减弱动态效果、双语排版与截断边界 | `03-audit-capture-and-interactions-opus.md` |

## 3. 阶段进度追踪

| 阶段 | 状态 | 核心产物 | 说明 |
| :--- | :--- | :--- | :--- |
| **Phase 0：环境与团队初始化** | ✅ 已完成 | 本 `README.md`、worktree、Orca 团队 | 已创建独立分支与 3 个协同 Worker |
| **Phase 1：全量界面/交互评审 + 大厂规范研习** | ✅ 已完成 | [01-audit-tokens-and-history-neon.md](01-audit-tokens-and-history-neon.md)<br>[02-audit-settings-and-utilities-carbon.md](02-audit-settings-and-utilities-carbon.md)<br>[03-audit-capture-and-interactions-opus.md](03-audit-capture-and-interactions-opus.md) | 三个模型已全部产出精确到 `file:line` 的双端评审与外部大厂规范量化对标（共 126 项分级问题） |
| **Phase 2：跨模型辩论与规范定稿** | ✅ 已完成 | [04a-debate-position-neon.md](04a-debate-position-neon.md)<br>[04b-debate-position-carbon.md](04b-debate-position-carbon.md)<br>[04c-debate-position-opus.md](04c-debate-position-opus.md)<br>[04-debate-and-consensus.md](04-debate-and-consensus.md)<br>[DESIGN-SYSTEM-SPEC.md](DESIGN-SYSTEM-SPEC.md)<br>[IMPLEMENTATION-PLAN.md](IMPLEMENTATION-PLAN.md)<br>[`docs/design-tokens.json`](../design-tokens.json) | 10 项联合议题全部达成量化共识，90/90 项 WCAG 2.1 对比度 Python 实算 100% 达标，已落盘交接总规范与分波次实施清单 |
| **Phase 3：新分支代码改造与构建验证** | 🔄 进行中（Wave 2 收尾，见第 5 节） | macOS + Windows 代码改动、`windows/DESIGN.md` 同步、双端 WCAG 单测与构建日志 | Wave 1（Token 2.0 底座 + P0 安全止血）→ Wave 2（三线并行界面重构）→ 全量构建测试 |
| **Phase 4：原设计模型逐项验收** | ⏳ 待开始 | `VERIFICATION-REPORT.md` | 交回 Neon / Carbon / Opus 对照 `DESIGN-SYSTEM-SPEC.md` 逐项复查并闭环问题 |

## 4. 中断续接指引

1. 检查当前阶段进度表，定位最近一份已完成产物与未勾选事项。
2. 确认 worktree 状态：`git -C /Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul status -sb`。
3. 按阶段依次阅读：
   - Phase 1 → 3 份独立评审报告（`01-*.md` ~ `03-*.md`）
   - Phase 2 → `DESIGN-SYSTEM-SPEC.md` 与 `IMPLEMENTATION-PLAN.md`
   - Phase 3/4 → 本文第 5 节、`git log` 与 `VERIFICATION-REPORT.md`

## 5. 改造进度（2026-12-25 傍晚）

所有提交都只在 `feat/ui-design-overhaul`，没有推送，也没有合并。

### 人员变动

第 2 节的三个 Worker 因 Gemini 额度用完停下，已归档；产出都在本目录，代码由三个 Claude Sonnet 5.6（`high`）接手：

| Worker | 负责 |
| :--- | :--- |
| `sonnet-mac-tokens` | macOS 令牌、历史、设置、拼图、待办 |
| `sonnet-win-tokens` | Windows 令牌、历史、设置、工具窗口、拼图 |
| `sonnet-interaction` | 双端截图、录屏、Esc 与焦点 |

归档时发现 `opus-56` 实际运行的是 Gemini Carbon，不是 Opus，所以 `03`、`04c` 两份报告可能部分或全部出自 Carbon。Phase 4 要用真正的 Opus 5.6（`claude-opus-5-6`，`high`）独立验收。

### 已提交

| 提交 | 内容 |
| :--- | :--- |
| `8da4f97` `b187c39` | 双端令牌 2.0 与公共控件（1A、1B） |
| `b4780bb` | 双端录屏防丢与 Esc 分层（1C） |
| `4568eed` `f813047` | 双端历史、晾衣架、菜单栏 / 托盘（2A） |
| `72e72b0` `03e7650` | 双端设置、拼图、同步与工具窗口（2B） |
| `e4f62de` `a249c4e` | Agent 授权弹窗：回车默认「允许到退出」（用户已确认名称与行为）；确认框勾选项键盘可达 |
| `ac85ea2` `e16fb83` | 双端二维码方格说明行、输入框占位对比度与文件缩略图描边修正 |
| `14a9790` | 修复文档截图脚本引用不存在拼图版式 ID 的问题 |
| `766cd27` | 双端截图工具栏重构（2C）、录屏退出/异常恢复、设置窗口默认尺寸与非阻塞翻译隐私确认（全量行为测试 + macOS 构建 + Windows 1186 测试 & 构建通过） |

### 进行中（Wave 2 最后两项收尾，因 Anthropic 5 小时额度耗尽待路由续跑）

- **macOS 设置中心看图 8 处精修**（原派 `sonnet-mac-tokens`，尚未写码）：英文外观页配色芯片防截断、像素主题实底主按钮去文字阴影、像素/粗野中文卡片名去糊、开关/滑块 `.tint(accent)` 色差排查、切主题搜索框光标颜色残留、左下角版本号改 `textMuted`、带 `?` 行间距统一、700 最小宽英文说明缩短与悬停补全。
- **Windows 待办拖入与键盘可达 2 处精修**（原派 `sonnet-win-tokens`，尚未写码）：`UtilitiesWindow` 失焦时左键按住拖入延迟判断（放进 `UtilitiesPanelPolicy` + 单测并核实 `AllowDrop`）；拼图版式/风格/色板/链接及设置主题卡/配色芯片补键盘焦点与方向键选择，并更新 `windows/HANDOFF.md`。

### 还没验证

- Windows 所有界面都只做过编译和单元测试（当前 1186/1186 通过），没有在真机上看过；清单在 `windows/HANDOFF.md`。
- macOS 看过历史、菜单栏下拉、设置、拼图和待办；还需在最后两项收尾后复看设置页 8 处修正，以及展开的晾衣架、截图工具栏、录屏浮条和键盘焦点环。
- Phase 4 最终验收：交回原参与设计的模型（Gemini Neon xhigh、Gemini Carbon high、真 Opus 5.6 high）对照 `DESIGN-SYSTEM-SPEC.md` 逐项复核并产出 `VERIFICATION-REPORT.md`。

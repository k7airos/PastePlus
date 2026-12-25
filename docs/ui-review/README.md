# PastePlus 全量界面与交互设计评审与优化（交接总控文档）

> 本文档为多模型协同评审、规范收敛、实施与验收的唯一交接索引（SSOT）。

## 1. 工作区与分支信息

- **主仓库**：`/Users/aatrox/.oh-my-zzhub/PastePlus`
- **独立 Worktree**：`/Users/aatrox/.oh-my-zzhub/PastePlus-ui-overhaul`
- **开发分支**：`feat/ui-design-overhaul`（基于 `main` @ `68ca3b6`）
- **合并约定**：未经用户明确确认，所有产出仅保留在 `feat/ui-design-overhaul` 分支与独立 worktree 中，不合并回 `main`，不推送远程。

## 2. 协同成员与阶段分工

### Phase 1–2（评审与规范定稿）
| Worker Label | 模型与推理档位 | 角色 | 对标公开设计规范 | Phase 1 评审范围 | Phase 1 报告 |
| :--- | :--- | :--- | :--- | :--- | :--- |
| `gemini-neon` | Gemini Neon (`xhigh`) | `design-architect` | Apple HIG (macOS / Liquid Glass)、Linear / Raycast 桌面工具规范 | 全局 Design Token、主题配色、主历史面板（卡片栏 / 晾衣架 / 菜单栏托盘 / 收藏夹 / 同步设备栏 / 检查器 / 删除确认），含 macOS 与 Windows 对齐 | `01-audit-tokens-and-history-neon.md` |
| `gemini-carbon` | Gemini Carbon (`high`) | `ux-settings-auditor` | Microsoft Fluent 2 (WinUI 3)、Vercel Geist / Radix UI / macOS System Settings | 设置窗口全部分区、工具面板（待办 / 二维码 / 拼图 / 同步 HUD / 非模态提示） | `02-audit-settings-and-utilities-carbon.md` |
| `opus-56` | Claude Opus 5.6 / Carbon (`high`) | `interaction-critic` | Material Design 3 (State Layers / WCAG / Motion)、Figma UI3 / CleanShot X / Arc / Shottr | 截图遮罩 / 工具栏 / 框选 / 套壳弹窗 / Agent 画布 / 钉图 / 长截图 / 录屏 HUD；全应用交互状态机、键盘焦点与 Esc 分层、动效与减弱动态效果 | `03-audit-capture-and-interactions-opus.md` |

### Phase 3（代码改造）与 Phase 4（独立验收与闭环）
- **Phase 3 实施**：Wave 1–2C 由 3 位 `Claude Sonnet 5.6 (high)` Worker（`sonnet-mac-tokens`、`sonnet-win-tokens`、`sonnet-interaction`）落地；随后因 Anthropic 额度耗尽，按用户指令切换并收尾：Windows 精修由 `carbon-polish` 完成，macOS 8 项设置精修与全部 Phase 4 验收及闭环修复均由 3 位 **`Gemini Neon (xhigh)`** Orca Worker 完成：
  - `neon-verify-a`（`verifier-tokens-history`）：Track A 独立验收、闭环修复与终局复验签发
  - `neon-verify-b`（`verifier-settings-utilities`）：Track B 独立验收、闭环修复与终局复验签发
  - `neon-polish`（`macos-polish-verifier`）：macOS 设置精修 + Track C 交叉验收、闭环修复与终局复验签发

## 3. 阶段进度追踪

| 阶段 | 状态 | 核心产物 | 说明 |
| :--- | :--- | :--- | :--- |
| **Phase 0：环境与团队初始化** | ✅ 已完成 | 本 `README.md`、worktree、Orca 团队 | 已创建独立分支与协同团队 |
| **Phase 1：全量界面/交互评审 + 大厂规范研习** | ✅ 已完成 | [01-audit-tokens-and-history-neon.md](01-audit-tokens-and-history-neon.md)<br>[02-audit-settings-and-utilities-carbon.md](02-audit-settings-and-utilities-carbon.md)<br>[03-audit-capture-and-interactions-opus.md](03-audit-capture-and-interactions-opus.md) | 精确到 `file:line` 的双端评审与外部大厂规范量化对标（共 126 项分级问题） |
| **Phase 2：跨模型辩论与规范定稿** | ✅ 已完成 | [04a-debate-position-neon.md](04a-debate-position-neon.md)<br>[04b-debate-position-carbon.md](04b-debate-position-carbon.md)<br>[04c-debate-position-opus.md](04c-debate-position-opus.md)<br>[04-debate-and-consensus.md](04-debate-and-consensus.md)<br>[DESIGN-SYSTEM-SPEC.md](DESIGN-SYSTEM-SPEC.md)<br>[IMPLEMENTATION-PLAN.md](IMPLEMENTATION-PLAN.md)<br>[`docs/design-tokens.json`](../design-tokens.json) | 10 项联合议题量化收敛，185/185 项 WCAG 2.1 对比度复算 100% 达标，落盘交接总规范与实施清单 |
| **Phase 3：新分支代码改造与两轮精修** | ✅ 已完成 | Commit `8da4f97`..`7e3efe2`（Wave 1A–2C + 双端视觉/无障碍精修） | 全量 Design System 2.0 双端落地 |
| **Phase 4：独立规范验收、闭环修复与终局签发** | ✅ 已完成 | [05a-verify-tokens-history.md](05a-verify-tokens-history.md)<br>[05b-verify-settings-utilities.md](05b-verify-settings-utilities.md)<br>[05c-verify-capture-interactions.md](05c-verify-capture-interactions.md)<br>[VERIFICATION-REPORT.md](VERIFICATION-REPORT.md)<br>Commit `880b06c` | 三轨独立验收检出 2 P0 / 14 P1 / 16 组 P2 并全部闭环（@ `880b06c`）；macOS 行为测试+构建+实机 Retina 复拍通过、Windows 1203/1203 单测 & Release AOT 构建 0 错误；**三轨正式 SIGN-OFF** |

## 4. 提交清单（`feat/ui-design-overhaul`，基于 `main` @ `68ca3b6`）

| 提交 | 内容 |
| :--- | :--- |
| `111d72e` | Phase 1–2：全量双端设计评审、三方辩论共识、`DESIGN-SYSTEM-SPEC.md`、`IMPLEMENTATION-PLAN.md` 与 `docs/design-tokens.json` |
| `8da4f97` `b187c39` | Wave 1A/1B：双端 Design Tokens 2.0、9 套 WCAG AA 配色与公共可聚焦控件 |
| `b4780bb` | Wave 1C：双端录屏防丢保护、中文 IME 组词守卫与 10 层 Esc 分层 |
| `4568eed` `f813047` | Wave 2A：双端历史面板、晾衣架、菜单栏下拉 / 360 托盘与收藏夹网格重构 |
| `72e72b0` `03e7650` | Wave 2B：双端设置中心精密网格、非模态确认框、拼图、待办、同步 HUD 与文本识别弹窗改造 |
| `e4f62de` `a249c4e` | Agent 授权弹窗回车默认「允许到退出 / Allow Until Quit」及确认框勾选项键盘可达 |
| `ac85ea2` `e16fb83` | 双端二维码方格底部说明行、输入框占位对比度提升与护栏单测、文件缩略图描边 |
| `b765f1c` `14a9790` | 交接文档更新与修复文档截图脚本拼图版式 ID（`1x1-4`） |
| `766cd27` `0fa08ad` | Wave 2C：双端截图 6 组工具栏重构、录屏异常恢复、非阻塞翻译隐私确认与交接记录 |
| `8dc7a34` | Windows 精修：`UtilitiesWindow` 外部左键拖入延迟失焦保护、主题卡/配色芯片与拼图控件键盘/方向键/UIA 升级 |
| `7e3efe2` | macOS 精修：设置中心 8 处看图打磨（EN 配色芯片、像素阴影、12pt 字重、光标色同步、版本号订阅、问号对齐、700 宽精简与 `.help()`） |
| `880b06c` | Phase 4 闭环：三轨并行修复全部 2 P0 / 14 P1 / P2 验收发现，同步刷新 `windows/DESIGN.md` & `windows/HANDOFF.md` |
| *(本交付提交)* | Phase 4 终局归档：三轨验收报告与 Sign-Off 签发记录（`05a`/`05b`/`05c`）、汇总报告 `VERIFICATION-REPORT.md` 与本索引 |

## 5. 后续待办

- **Windows 真机视觉抽检**：本机为 macOS，Windows 已通过 1203/1203 单元测试与 Release AOT 编译，实机运行视觉核验请按 [`VERIFICATION-REPORT.md §4`](VERIFICATION-REPORT.md) 与 [`windows/HANDOFF.md`](../../windows/HANDOFF.md) 逐项抽检。
- **合并与发布决策**：分支 `feat/ui-design-overhaul` 尚未合并回 `main` 且未推送远程，待用户审核确认后决定合并或继续调整。
- **Phase 3.2 后续独立 Feature PR**：详见 [`IMPLEMENTATION-PLAN.md`](IMPLEMENTATION-PLAN.md) 与 [`VERIFICATION-REPORT.md §2.3`](VERIFICATION-REPORT.md)。

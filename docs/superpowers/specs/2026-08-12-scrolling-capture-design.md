# 长截图（Scrolling Capture）设计

**Date:** 2026-08-12
**Status:** Approved for implementation
**Depends on:** 区域截图 + 区域录屏（SCStream / click-through chrome）

## Summary

在截图标注工具栏增加「长截图」：隐藏冻结 overlay 后，用户在固定选区内手动滚动底层内容；App 以 SCStream 高频采帧，通过多区域平移配准只保留有可信重叠的新内容条带，成功后回到标注态（全套工具），失败/取消丢弃并恢复原冻结会话。

## Product decisions

| Item | Choice |
|---|---|
| 入口 | `annotating` 工具栏「长截图」 |
| 滚动 | 手动滚动 + 可控自动滚动（随时人工打断接管） |
| 成功后 | 标注 + 复制/下载/贴图/OCR |
| 失败/取消 | 丢弃条带，恢复原会话 + toast |
| 触顶 | 成功截断 + 提示 |
| 权限 | 屏幕录制（手动）；自动滚动在 macOS 额外需要辅助功能权限（未授权时不阻塞手动长截图） |

## Architecture

- **Core (`ScrollingCaptureModels`)**: 策略常量、RGBA 条带、对齐与拼接结果定义（与 Windows `ScrollingCapturePolicy` 等保持一致）
- **Core (`ScrollingCaptureAligner`)**: 纯整数 SIMD 纵向平移配准与逐行分块核对（与 Windows `ScrollingOverlap` 逐位一致）
- **Core (`ScrollingCaptureAccumulator`)**: 可信锚点、缺口检测与回滚恢复、动态底栏回退与条带组装状态机（与 Windows `ScrollingCaptureSession` 一致）
- **Core (`ScrollingCaptureAutoScrollPolicy`)**: 双端统一的自动滚动纯逻辑状态机与策略常量（与 Windows `ScrollingAutoScrollPolicy` / `ScrollingAutoScrollStateMachine` 一致）：脉冲间隔（280 ms）、触底判定阈值（连续 5 次无推进约 1.4 s）、用户位移防抖阈值（7 pt/DIP）、安全单步预算与避开 HUD 的目标点计算
- **App (`ScrollingCaptureSession`)**: SCStream 区域采帧、原地提取行亮度特征、按需解码完整 RGBA
- **App (`ScrollingCaptureAutoScroller` / Windows `ScrollInjector`)**:
  - macOS：启动前检查 `AXIsProcessTrusted()`，未授权时引导授权且不阻塞手动长截图；通过带私有 magic `eventSourceUserData` 标记的 `.pixel` `CGEvent` 向选区内部注入受控向下滚动，配合 `.listenOnly` `CGEventTap`（含 `NSEvent` 回退）检测用户移动鼠标、点击、手动滚轮与按键并立即暂停
  - Windows：100% Native AOT 封装 `SendInput(MOUSEEVENTF_WHEEL)`（带独特 `dwExtraInfo` 标记）与专用线程低级钩子守卫，开始时按需将光标移入选区中心，点击 HUD 自身按钮不抢占暂停，停止/关闭时确定性卸载钩子与计时器
- **App (`ScreenshotCaptureController` / Windows `ScrollingCaptureWindow`)**: phase `scrollingCapture`、HUD「自动滚动 / 暂停」按钮、chrome、完成/失败/换图
- **App (`ScreenshotOverlayView`)**: 工具栏按钮、长截 HUD；长图会话 fit 居中展示（禁用改选区）

## Capture policy

- 目标 30 fps（macOS SCStream 队列深度 6 / Windows DXGI 桌面复制），`showsCursor = false`，排除本 app
- 每帧先原地缩减为最多 192 格宽、保留全部纵向像素的行亮度特征（`ScrollingCaptureFrameFeatures`）；仅实际接纳的帧才转换完整分辨率像素
- 小位移（< 1% 视窗高度）不推进锚点，让滚动量相对上一个可信帧累计；无重叠、反向滚动也绝不推进锚点
- 检测到缺口时禁止完成；用户回滚至可信重叠后自动恢复
- 最大 512 条带 / 合成高度 16384 px → 触顶截断并停止继续拼接

## Stitch

- 两端共用同一套纯整数验证型配准算法，不再使用未经像素核对的 Vision 整帧高置信回退：
  1. 自动识别并排除静止侧栏列、窄滚动条滑块列、上下固定栏（含半透明毛玻璃栏）以及静止非底色悬浮控件（如右下角悬浮按钮）
  2. 以最多 8 组行亮度抽样找全局与中间区域的局部极小候选位移（位移上限 84% 视窗高度），按分块不一致率重排后对前 32 个候选逐行、逐 16 列分块核对
  3. 允许相邻 ±1 行范围吸收亚像素滚动，对不一致行邻域（±8 行）抑制伪吻合，防止仅差个别数字的重复表格错位凑够吻合度；允许从重叠区首尾切掉中途才出现或变矮的吸顶顶栏 / 底栏
  4. 候选位移必须达到随位移递增的吻合内容行门槛、各内容分块无大范围零散冲突（除非边缘分块符合独立的侧栏次级位移），且在共同覆盖行上显著优于其它候选；重复行表格、整屏空白或超 84% 跳变一律判为 `unmatched` 并提示内容缺口
- 仅成功的向下延伸更新可信锚点；每帧只保存新出现的底部正文像素条带，因此固定顶栏只在首帧顶部保留一次（中途出现或变矮的吸顶顶栏不会拼入正文）
- 底部未随正文移动的固定底栏通过 `holdBack` 动态暂存，每步按最新两帧重新判定高度（中途出现、消失或变高均可回退修正），完成时仅在长图末尾追加一次
- 向上回滚时记录最近可识别的回看帧（`rewound`），继续向上翻动多屏也不会误报缺口，且绝不改动已拼内容
- 完成时一次性原样连接可信条带，不再次估算 overlap，不羽化相邻正文行
- 连接时每拷完一段就释放这一段，条带和成品不同时占两份内存；条带放在用完即还给系统的内存里（macOS `PagedBytes`，Windows 托管堆外），所以每次采集只能拼一次

## Long-image annotate

- `isLongImageSession`：源图换成长图，选区在屏幕上 **aspect-fit 居中** 展示整图
- 标注仍用归一化坐标；导出时按整幅长图 crop（不依赖屏幕 fit 矩形映射到错误像素）

## Controlled auto-scroll

- 长截图 HUD 提供「自动滚动 / 暂停」切换按钮；开启后每 280 ms 向选区中心（自动避开 HUD 重叠区域）注入一次在 30 fps 重叠安全预算内的受控向下滚动脉冲
- **随时人工接管**：运行期间检测到用户鼠标移动达到防抖阈值（7 pt / 7 DIP）、鼠标点击（点击 HUD 按钮除外）、手动滚轮或按任意键盘键，立即暂停自动滚动并提示用户可手动滚动、回滚补缺口或再次点击恢复
- **缺口自动暂停**：一旦拼接器报告 `coverageGap`，立即暂停自动滚动并拒绝在缺口修复前盲目重启；用户回滚对齐恢复重叠后回到手动就绪态
- **触底自动收尾 & 首段保护**：连续 5 次向下脉冲（约 1.4 s）无新增条带且无缺口时，若已捕获多段（`strips > 1`）则自动触发完成拼接；若仍在首段（`strips <= 1`）则暂停为 `pausedNotScrollable` 并提示检查滚动区域或手动滚动，不报错退出也不误导出
- **上限收尾**：触达最大条带数（512）或最大高度（16384 px）时立即停止自动滚动并按现有上限流程收尾

## Non-goals (v1)

横向拼接、跨屏、复杂侧边/局部 sticky 去除、独立热键、滚动过程中标注。

## Verification

- Core stitch behavior tests（快速 84% 位移、固定头尾、精确条带组装、无接缝改写）
- Core auto-scroll state machine tests（双端对齐：启停切换、用户中断暂停与接管恢复、缺口暂停与修复前禁重启、触底自动收尾、首段不可滚暂停不误导出、触达上限停止）
- `swift build --product PastePlus`、`swift run PastePlusCoreBehaviorTests`、`bash windows/scripts/check-on-mac.sh`
- Manual: 慢滚成功、快滚触发缺口且禁止完成、回滚恢复、固定底栏只出现一次、自动滚动触底收尾、鼠标/按键立即打断暂停、macOS 未授辅助功能权限提示且不阻塞手动长截图、取消恢复、成功后标注导出

## Algorithm references

- [Apple Vision `VNTranslationalImageRegistrationRequest`](https://developer.apple.com/documentation/vision/vntranslationalimageregistrationrequest) / `VNImageTranslationAlignmentObservation`
- [Apple ScreenCaptureKit `SCStreamConfiguration`](https://developer.apple.com/documentation/screencapturekit/scstreamconfiguration) 的 `minimumFrameInterval` / `queueDepth`
- [OpenCV motion analysis](https://docs.opencv.org/4.x/d7/df3/group__imgproc__motion.html) 的 `phaseCorrelate` 和 normalized template matching（平移、峰值响应与置信度思路）
- [ScrollSnap `VisionOffsetEstimator`](https://github.com/Brkgng/ScrollSnap/blob/main/ScrollSnap/Managers/StitchingManager.swift)（macOS / Swift 同类实现的区域一致性与可靠参考帧策略）

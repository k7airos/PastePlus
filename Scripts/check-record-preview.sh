#!/bin/bash
set -euo pipefail

# 用应用里的真实界面检查历史面板的预览窗、收藏夹网格和设备栏：按键、位置、各种内容、点击范围和内存。
# 窗口不激活也不显示在桌面上。设 PREVIEW_SHOTS=<目录> 会把各形态和主题的画面存成图片，
# 设 PREVIEW_PART=keys|sizes|typing|mouse|folder|themes|devices|memory 只跑其中一部分。
task_root="$(cd "$(dirname "$0")/.." && pwd)"
cd "$task_root"
swift build --product PastePlus -Xswiftc -DPASTEPLUS_DEBUG_TOOLS
task_bin="$(swift build --show-bin-path)"
task_objects_dir="$task_bin/../../Intermediates.noindex/PastePlus.build/Debug/PastePlus-p.build/Objects-normal/$(uname -m)"
if [[ ! -d "$task_objects_dir" ]]; then
    echo "找不到编译好的目标文件：$task_objects_dir" >&2
    exit 1
fi
task_dir="$(mktemp -d /tmp/pasteplus-preview.XXXXXX)"
trap 'rm -rf "$task_dir"' EXIT
task_objects=()
for object in "$task_objects_dir"/*.o; do
    case "$object" in */main.o) continue ;; esac
    task_objects+=("$object")
done
for module in PastePlusScrollingCapture PastePlusCore PastePlusSync PastePlusAgentWire; do task_objects+=("$task_bin/$module.o"); done
cp -R "$task_bin/PastePlus_PastePlus.bundle" "$task_dir/"
swiftc -swift-version 6 -parse-as-library -D PASTEPLUS_DEBUG_TOOLS -target "$(uname -m)-apple-macosx14.0" \
    -I "$task_bin" -I "$task_objects_dir" -F "$task_bin" Scripts/check-record-preview.swift "${task_objects[@]}" \
    -framework Sparkle -lsqlite3 -Xlinker -rpath -Xlinker "$task_bin" -o "$task_dir/check"
if [[ -n "${PREVIEW_KEEP:-}" ]]; then cp -R "$task_dir/." "$PREVIEW_KEEP/"; fi
"$task_dir/check" "$task_dir/data"

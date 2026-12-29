#!/bin/bash
# 检查中继服务器，再让 macOS 版的同步核心经过一台真实的中继互相同步；装了 .NET 时连 Windows 版一起。
# 需要 Go。只走本机回环，不碰剪贴板、钥匙串和真实网卡。
# 用法：Scripts/test-relay.sh [只跑哪几组…]，组名见 SyncRelayTests.swift。
set -euo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")/.."
folder=$(mktemp -d)
trap 'rm -rf "$folder"' EXIT
(cd relay && go build -o "$folder/pasteplus-relay" . && go vet ./...)
# 和下面的编译同时跑，省一半时间。
(cd relay && go test -race .) & tests=$!
windows=()
if command -v dotnet >/dev/null; then
  dotnet build windows/tools/PastePlus.SyncPeer --nologo -v q
  windows=(--with-windows "$PWD/windows/tools/PastePlus.SyncPeer/bin/Debug/net10.0/PastePlus.SyncPeer.dll")
fi
swift build --product PastePlusCoreBehaviorTests
"$(swift build --show-bin-path)/PastePlusCoreBehaviorTests" --sync-relay "$folder/pasteplus-relay" \
  ${windows[@]+"${windows[@]}"} ${1:+--only "$@"}
wait "$tests"

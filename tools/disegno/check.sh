#!/bin/sh
# 檢查 disegno 這個平台的程式跑得起來：開對話時交得出指路（裡面列著 rules/ 底下的規則）。
# 用法：sh tools/disegno/check.sh <外掛資料夾> <平台名>；Windows 直接啟動 disegno.exe，其他經過 bin/disegno 這支腳本挑平台，跟 Claude Code 啟動的方式一樣
plugin=$1
platform=$2
program="$plugin/bin/disegno"
[ "$platform" = windows-x64 ] && program="$plugin/bin/disegno.exe"
data=$(mktemp -d)
answer=$(printf '{"hook_event_name":"SessionStart","session_id":"check","source":"startup"}' | CLAUDE_PLUGIN_ROOT="$plugin" CLAUDE_PLUGIN_DATA="$data" "$program")
rm -rf "$data"
case "$answer" in
  *additionalContext*ai-look.md*) echo "$platform：disegno 交得出指路" ;;
  *) echo "::error::$platform：disegno 沒有交出指路（印出：$answer）"; exit 1 ;;
esac

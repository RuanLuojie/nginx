#!/bin/sh
# 影片轉文字：打這一個指令，把 designmotionhq.com/patterns 還沒轉過的影片轉成英文逐字稿，放在專案的 private/research/designmotionhq/。
# 用法：sh tools/video-transcript/run.sh [篇名…]
#   例：sh tools/video-transcript/run.sh visual-hierarchy    只轉這一篇
#       sh tools/video-transcript/run.sh                     轉全部還沒轉過的
# 下載那一步連網；轉文字那一步容器不接網路。影片放在系統暫存資料夾，跑完就刪。
set -e
here=$(cd "$(dirname "$0")" && (pwd -W 2>/dev/null || pwd))
repo=$(cd "$(dirname "$0")/../.." && (pwd -W 2>/dev/null || pwd))
out="$repo/../private/research/designmotionhq"
work=$(mktemp -d)
work_mount=$(cd "$work" && (pwd -W 2>/dev/null || pwd))
trap 'rm -rf "$work"' EXIT
mkdir -p "$out"
export MSYS_NO_PATHCONV=1
docker build -t video-transcript "$here" >"$work/build.log" 2>&1 || { cat "$work/build.log"; exit 1; }
status=0
docker run --rm -v video-transcript-models:/models -v "$work_mount:/work" -v "$out:/out" video-transcript fetch "$@" || status=1
docker run --rm --network none -e HF_HUB_OFFLINE=1 -v video-transcript-models:/models -v "$work_mount:/work" -v "$out:/out" video-transcript transcribe || status=1
exit $status

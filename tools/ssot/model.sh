#!/usr/bin/env bash
# 把 ssot 用的向量模型（bge-small-zh-v1.5 的權重，約 96 MB）放進外掛資料夾的 model/：照 tools/ssot/model.json 下載、比對 SHA-256，對不上就失敗。
# 用法：bash tools/ssot/model.sh <外掛資料夾>（發布時對挑出來的那一份 plugins/ssot 跑；測試前對 plugins/ssot 跑）
set -euo pipefail
cd "$(dirname "$0")/../.."
plugin=${1:?要指定外掛資料夾}
url=$(node -p "require('./tools/ssot/model.json').url")
sha=$(node -p "require('./tools/ssot/model.json').sha256")
target="$plugin/model/model.safetensors"
if [ -f "$target" ] && echo "$sha  $target" | sha256sum -c --quiet 2>/dev/null; then
  exit 0
fi
mkdir -p "$plugin/model"
curl -fsSL --retry 3 -o "$target" "$url"
echo "$sha  $target" | sha256sum -c --quiet

#!/usr/bin/env bash
# 把組好的那一份寫成 GitHub 的 release 分支：只放這一版，不留歷史；裡面每個外掛的這一版還沒有標籤（<外掛>-v<版本>）就標上，退版從標籤拿。
# 發布（ci.yml）和退版（rollback.yml）都用這一支。用法：bash tools/publish.sh <組好的資料夾> <說明> <repo 的網址>
set -euo pipefail
cd "$1"
rm -rf .git
git init -q -b release
git config user.name "github-actions[bot]"
git config user.email "41898282+github-actions[bot]@users.noreply.github.com"
git add -A
git commit -q -m "$2"
# 整包有幾百 MB：一次送完，因為預設會分段送，GitHub 中途會斷線
git config http.postBuffer 1048576000
git push -q --force "$3" release
echo "發布：$(git rev-parse HEAD)"
tags=$(git ls-remote --tags "$3")
node -p "require('./.claude-plugin/marketplace.json').plugins.map(({ name, source }) => name + '-v' + require(source + '/.claude-plugin/plugin.json').version).join('\n')" | while read -r tag; do
  if ! grep -q "refs/tags/$tag$" <<< "$tags"; then git tag "$tag" && git push -q "$3" "refs/tags/$tag" && echo "留一份：$tag"; fi
done

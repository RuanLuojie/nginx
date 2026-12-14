#!/usr/bin/env bash
# 交給使用者的那一份：把市集和每個外掛裡使用者用得到的檔挑出來，放到指定的資料夾（發布再把它寫成 release 分支）。
# 放進去的：.claude-plugin/（市集清單）、README.md、LICENSE，和 marketplace.json 列的每個外掛資料夾；
# 外掛資料夾裡的 tests/、src/（程式的原始碼，發布時另外放編好的程式）、PLAN.md 不放。只挑 git 收的檔，沒 commit 的東西不會跟著出去。
# 用法：bash tools/release.sh <放到哪個資料夾>
set -euo pipefail
cd "$(dirname "$0")/.."
dest=${1:?要指定放到哪個資料夾}

sources=$(node -p "require('./.claude-plugin/marketplace.json').plugins.map(plugin => plugin.source).join('\n')")
mkdir -p "$dest"
git ls-files -z -- .claude-plugin README.md LICENSE $sources \
  | grep -zEv '^plugins/[^/]+/(tests/|src/|PLAN\.md$)' \
  | tar --null -T - -cf - \
  | tar -xf - -C "$dest"

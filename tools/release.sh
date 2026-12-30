#!/usr/bin/env bash
# 要發布的檔：市集清單、README.md、LICENSE，和 marketplace.json 列的每個外掛資料夾（裡面的 src/ 是原始碼，不放）。
# 只挑 git 收的檔，還沒提交的新檔也算；編好的程式另外由 tools/program.sh、tools/wei/service.sh 放進去。
# 用法：
#   bash tools/release.sh <放到哪個資料夾>   把挑出來的檔放過去，原本在那裡的先清掉
#   bash tools/release.sh --list             只列出是哪些檔，一行一個
set -euo pipefail
cd "$(dirname "$0")/.."
dest=${1:?要指定放到哪個資料夾}

sources=$(node -p "require('./.claude-plugin/marketplace.json').plugins.map(plugin => plugin.source).join('\n')")
picked() { git -c core.quotePath=false ls-files --cached --others --exclude-standard -- .claude-plugin README.md LICENSE $sources \
  | grep -Ev '^src/[^/]+/src/' | while IFS= read -r file; do [ ! -e "$file" ] || printf '%s\n' "$file"; done; }

if [ "$dest" = --list ]; then picked; exit; fi
rm -rf "$dest" && mkdir -p "$dest"
picked | tar -T - -cf - | tar -xf - -C "$dest"

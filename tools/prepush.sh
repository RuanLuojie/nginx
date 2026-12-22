#!/bin/sh
# 推之前跑（git 要推的時候自己叫：tools/hooks/pre-push）。有一樣沒過就結束碼 1，git 就不推。
# 跑什麼：自動建置「測試」那個工作在 Linux 上跑的每一組測試，在這台電腦的 Linux 容器裡跑；同樣的測試在 Windows 再跑一次；
# 兩支程式照發布時的編法編成 Windows 直接能跑的一支，跑 disegno 的檢查。
# 不下載東西：容器只用這台已經有的映像（--pull=never）、不接網路、專案掛成唯讀。
# 這台電腦的事寫在這個 repo 的 git 設定裡（不進 repo），clone 之後設一次：
#   git config core.hooksPath tools/hooks
#   git config prepush.image   <有 .NET 10 執行環境的 Linux 映像>
#   git config prepush.runtime <一份 wei 的 runtime 資料夾：裡面有 python.exe 和 linux-glibc-x64/bin/python3.12>
#   git config prepush.stdlib  <Python 3.12 標準函式庫的資料夾（Lib）；wei 自帶的 Python 拿掉了 unittest，測試要用>
# 跟自動建置不一樣的地方：Linux 上 disegno 測的是同一份程式用 .NET 執行環境跑，不是編成直接能跑的那一支；
# wei 的測試用 wei 自帶的 Python 3.12（自動建置用 python:3.12-alpine：同一版，C 函式庫不同）。
set -u
cd "$(git rev-parse --show-toplevel)" || exit 1
setting() { git config "prepush.$1" || { echo "[推之前] 還沒設定：git config prepush.$1 <值>（說明在 tools/prepush.sh 開頭）" >&2; return 1; }; }
image=$(setting image) || exit 1
runtime=$(setting runtime) || exit 1
stdlib=$(setting stdlib) || exit 1
out=$(mktemp -d)
: > "$out/failed"
# 跑一樣檢查：過了印一行；沒過印紀錄的最後 30 行，記進沒過的清單
step() {
  name=$1; shift
  log=$(mktemp "$out/log.XXXXXX")
  "$@" > "$log" 2>&1 && { echo "[推之前] 過　　$name"; return 0; }
  echo "[推之前] 沒過　$name（紀錄的最後 30 行，整份在 $log）"
  tail -30 "$log"
  echo "$name" >> "$out/failed"
}
# 在 Linux 容器裡跑一段指令。Git Bash 會把 /repo 這種路徑改成 Windows 路徑，交給 docker 的時候關掉；掛載用 Windows 寫法的路徑
repo=$(pwd -W 2>/dev/null || pwd)
linux() {
  MSYS_NO_PATHCONV=1 docker run --rm --pull=never --network none --entrypoint sh -e HOME=/tmp/home -e PYTHONPATH=/std \
    -v "$repo:/repo:ro" -v "$runtime/linux-glibc-x64:/py:ro" -v "$stdlib:/std:ro" -w /repo "$image" -c "$1"
}
# 在 Windows 用 wei 自帶的 Python 跑一個外掛的測試
windows() { PYTHONPATH="$stdlib;$stdlib/../DLLs" "$runtime/python.exe" -B -m unittest discover -s "plugins/$1/tests" -p 'test_*.py'; }
picked() { d=$(mktemp -d) && bash tools/release.sh "$d/release" && ! find "$d/release" \( -name tests -o -name PLAN.md -o -path '*/plugins/*/src' \) | grep -q .; r=$?; rm -rf "$d"; return $r; }
# Linux 上 disegno 的測試啟動 bin/linux-glibc-x64/disegno：放一支轉到剛編好的那一份，測完拿掉（git 不收這個位置）
# 編成一支的程式從自己的位置找外掛資料夾；這一支替它把位置交出去（測試會把 bin/ 複製到別處再跑）
shim=plugins/disegno/bin/linux-glibc-x64
disegno_linux() {
  mkdir -p "$shim" && printf '#!/bin/sh\nhere=$(CDPATH= cd -- "$(dirname -- "$0")/../.." && pwd)\nCLAUDE_PLUGIN_ROOT="${CLAUDE_PLUGIN_ROOT:-$here}" exec dotnet /repo/plugins/disegno/src/Disegno/bin/Release/net10.0/disegno.dll "$@"\n' > "$shim/disegno" \
    && linux '/py/bin/python3.12 -B -m unittest discover -s plugins/disegno/tests -p "test_*.py"'; r=$?
  rm -f "$shim/disegno"; rmdir "$shim" 2>/dev/null
  return $r
}

step "宣告檔" node tools/manifests.js
step "發布的檔挑得出來" picked
step "編 ssot 的測試" dotnet build -c Release plugins/ssot/tests
step "編 disegno" dotnet build -c Release plugins/disegno/src/Disegno
PATH="$PATH:/c/Program Files (x86)/Microsoft Visual Studio/Installer"
step "Windows｜編 disegno 的程式" dotnet publish plugins/disegno/src/Disegno -c Release -r win-x64 -o "$out/disegno"
step "Windows｜編 ssot 的程式" dotnet publish plugins/ssot/src/Ssot -c Release -r win-x64 -o "$out/ssot"
cp "$out/disegno/disegno.exe" plugins/disegno/bin/disegno.exe 2>/dev/null

# 測試：Linux、Windows 各三組，同時跑
step "Linux｜ssot 的測試" linux 'dotnet plugins/ssot/tests/bin/Release/net10.0/Tests.dll' &
step "Linux｜wei 的測試" linux '/py/bin/python3.12 -B -m unittest discover -s plugins/wei/tests -p "test_*.py"' &
step "Linux｜disegno 的測試" disegno_linux &
step "Windows｜ssot 的測試" dotnet run --project plugins/ssot/tests -c Release --no-build &
step "Windows｜wei 的測試" windows wei &
step "Windows｜disegno 的測試" windows disegno &
wait
step "Windows｜disegno 交得出指路" sh tools/disegno/check.sh plugins/disegno windows-x64

[ -s "$out/failed" ] && { echo "[推之前] 沒過：$(tr '\n' ' ' < "$out/failed")。沒有推；紀錄在 $out"; exit 1; }
rm -rf "$out"
echo "[推之前] 全部過，可以推"

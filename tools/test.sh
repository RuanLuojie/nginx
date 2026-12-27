#!/bin/sh
# 自動建置的「測試」工作和本機推之前的檢查（tools/prepush.sh）跑的同一支，都在 tools/ci/Dockerfile 那份映像裡、不接網路：
# 把 wei、ssot、disegno 照發布的編法編成 Linux 直接能跑的一支，跑這個平台的檢查、每個外掛的測試、宣告檔的檢查。
# 每一樣都跑完才結束；有一樣沒過就結束碼 1。
# 用法：在 repo 根目錄 sh tools/test.sh（plugins/wei/model/、plugins/ssot/model/ 裡的 model.safetensors 要先放好：tools/wei/model.sh）
set -u
cd "$(dirname "$0")/.." || exit 1
platform=linux-glibc-x64
out=$(mktemp -d)
: > "$out/failed"
# 跑一樣：過了印一行；沒過印紀錄的最後 40 行，記進沒過的清單
step() {
  name=$1; shift
  log=$(mktemp "$out/log.XXXXXX")
  "$@" > "$log" 2>&1 && { echo "[測試] 過　　$name"; return 0; }
  echo "[測試] 沒過　$name（紀錄的最後 40 行）"
  tail -40 "$log"
  echo "$name" >> "$out/failed"
}
# 編成直接能跑的一支，放到外掛裡這個平台的位置（bin/<平台>/<外掛>，bin/<外掛> 那支腳本會選到它）
build() { dotnet publish "plugins/$1/src/$2" -c Release -r linux-x64 -o "$out/$1" && mkdir -p "plugins/$1/bin/$platform" && cp "$out/$1/$1" "plugins/$1/bin/$platform/"; }

step "宣告檔" node tools/manifests.js
step "編 wei" build wei Wei &
step "編 ssot" build ssot Ssot &
step "編 disegno" build disegno Disegno &
wait
step "wei 這個平台的檢查" node tools/wei/check.js plugins/wei "$platform" &
step "ssot 這個平台的檢查" node tools/ssot/check.js plugins/ssot "$platform" &
step "disegno 這個平台的檢查" sh tools/disegno/check.sh plugins/disegno "$platform" &
step "wei 的測試" dotnet run --project plugins/wei/tests -c Release &
step "disegno 的測試" python3 -B -m unittest discover -s plugins/disegno/tests -p 'test_*.py' &
step "ssot 的測試" dotnet run --project plugins/ssot/tests -c Release &
wait

[ -s "$out/failed" ] && { echo "[測試] 沒過：$(tr '\n' ' ' < "$out/failed")"; exit 1; }
echo "[測試] 全部過"

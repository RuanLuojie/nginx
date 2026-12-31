#!/bin/sh
# 自動建置的「測試」工作和本機推之前的檢查（tools/prepush.sh）跑的同一支，都在 tools/ci/Dockerfile 那份映像裡、不接網路：
# 把 wei、disegno 照發布的編法組成一份（out/release/nginx），跑宣告檔的檢查、這個平台的檢查；旁邊有 private/（測試放在那裡）就再跑每個外掛的測試。
# 每一樣都跑完才結束；有一樣沒過就結束碼 1。
# 用法：sh tools/test.sh；要先放好 out/postgres/ 裡這個平台的 Postgres（tools/wei/service.sh 下載的）
set -u
cd "$(dirname "$0")/.." || exit 1
platform=linux-glibc-x64
release=out/release/nginx
tests=../private/research/regression
out=$(mktemp -d)
: > "$out/failed"
# 容器裡的帳號跟檔案的主人不同，git 要先說這個資料夾可以用
export GIT_CONFIG_COUNT=1 GIT_CONFIG_KEY_0=safe.directory GIT_CONFIG_VALUE_0='*'
# 跑一樣：過了印一行；沒過印紀錄的最後 40 行，記進沒過的清單
step() {
  name=$1; shift
  log=$(mktemp "$out/log.XXXXXX")
  "$@" > "$log" 2>&1 && { echo "[測試] 過　　$name"; return 0; }
  echo "[測試] 沒過　$name（紀錄的最後 40 行）"
  tail -40 "$log"
  echo "$name" >> "$out/failed"
}

step "宣告檔" node tools/manifests.js
step "挑出要發布的檔" bash tools/release.sh $release
step "編 wei" sh tools/program.sh wei $platform linux-x64 $release/src/wei &
step "放 wei 的 Postgres" bash tools/wei/service.sh $release/src/wei linux-x64 &
step "編 disegno" sh tools/program.sh disegno $platform linux-x64 $release/src/disegno &
wait
step "wei 這個平台的檢查" node tools/wei/check.js $release/src/wei $platform &
step "disegno 這個平台的檢查" sh tools/disegno/check.sh $release/src/disegno $platform &
wait
if [ -d $tests ]; then
  # wei 的測試用的 Postgres：跟交出去的同一份
  python3 -m zipfile -e $release/src/wei/service/postgres-linux-x64.zip "$out/postgres" && chmod -R a+rx "$out/postgres"
  export WEI_POSTGRES="$out/postgres"
  step "wei 的測試" dotnet run --project $tests/wei -c Release &
  step "disegno 的測試" python3 -B -m unittest discover -s $tests/disegno -p 'test_*.py' &
  wait
fi

[ -s "$out/failed" ] && { echo "[測試] 沒過：$(tr '\n' ' ' < "$out/failed")"; exit 1; }
echo "[測試] 全部過"

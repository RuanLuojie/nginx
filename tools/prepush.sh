#!/bin/sh
# 推之前跑（git 要推的時候自己叫：tools/hooks/pre-push）。有一樣沒過就結束碼 1，git 就不推。
# Linux：跟自動建置的「測試」工作同一份映像（tools/ci/Dockerfile）、同一支指令（tools/test.sh）、不接網路；
#        送進去的是這次會 commit 的內容（換行跟自動建置拿到的一樣），加上旁邊 private/ 裡的測試。
# Windows：wei、disegno 照發布的編法組成一份（out/release/nginx），跑這個平台的檢查、每個外掛的測試。
# 不下載東西（--pull=never）。映像要先建好；tools/ci/Dockerfile、編譯工具的版本（tools/ci/dotnet.json）或專案檔（.csproj）改了，映像的名字跟著變，沒重建就不過。
# 這台電腦的事寫在這個 repo 的 git 設定裡（不進 repo），clone 之後設一次：
#   git config core.hooksPath tools/hooks
#   git config prepush.runtime <一份 Python 3.12 的資料夾，裡面有 python.exe>（Windows 跑 disegno 的測試用，那是 Python 寫的）
#   git config prepush.stdlib  <Python 3.12 標準函式庫的資料夾（Lib），要有 unittest>
# 推上去就是發布：有外掛的版本號跟發布的那一版不一樣時，這台要裝著這次要推的這一份，而且開著的對話逐段確認過（node tools/conversations.js release），沒過不推。
# 這裡跑不到、要等自動建置的：
#   - Alpine（musl）兩個平台、ARM64 兩個平台的檢查（這台是 x64，映像是 Ubuntu）
#   - 打包：把每個平台的程式放在一起
#   - Windows 那一支是用這台裝的 .NET 編的，不一定是 tools/ci/dotnet.json 寫的那一版；發布的那一支由自動建置用那一版編
set -u
cd "$(git rev-parse --show-toplevel)" || exit 1
setting() { git config "prepush.$1" || { echo "[推之前] 還沒設定：git config prepush.$1 <值>（說明在 tools/prepush.sh 開頭）" >&2; return 1; }; }
runtime=$(setting runtime) || exit 1
stdlib=$(setting stdlib) || exit 1
# 映像的名字帶著內容算出來的編號（tools/ci/image.sh）：內容一改就是另一個名字，不會拿舊的映像跑
image=$(sh tools/ci/image.sh name) || exit 1
docker image inspect "$image" > /dev/null 2>&1 || {
  echo "[推之前] 沒有這一版的測試映像。先建（會下載，要接網路）：sh tools/ci/image.sh build"
  exit 1
}
release=out/release/nginx
tests=../private/research/regression
out=$(mktemp -d)
: > "$out/failed"
# 跑一樣檢查：過了印一行（映像裡跑的那一支印的每一行也列出來）；沒過印紀錄的最後 60 行，記進沒過的清單
step() {
  name=$1; shift
  log=$(mktemp "$out/log.XXXXXX")
  "$@" > "$log" 2>&1 && { echo "[推之前] 過　　$name"; grep '^\[測試\]' "$log" | sed 's/^/           /'; return 0; }
  echo "[推之前] 沒過　$name（紀錄的最後 60 行，整份在 $log）"
  tail -60 "$log"
  echo "$name" >> "$out/failed"
}
# 這次會 commit 的內容（git add . 之後的樣子），不動真的暫存區；只拿一次，下面每一樣檢查看的都是同一份
snapshot() { ( cp "$(git rev-parse --git-path index)" "$out/index" && GIT_INDEX_FILE="$out/index" && export GIT_INDEX_FILE && git add -A 2> /dev/null && git write-tree ); }
tree=$(snapshot) || { echo "[推之前] 拿不到這次會 commit 的內容"; exit 1; }
# 把那份內容送進映像，在裡面跑 tools/test.sh；tools/release.sh 靠 git 挑檔，所以在裡面開一個空的 repo。Git Bash 會把 /nginx 這種路徑改成 Windows 路徑，交給 docker 的時候關掉
repo=$(pwd -W 2>/dev/null || pwd)
linux() {
  git -c core.autocrlf=false archive "$tree" | MSYS_NO_PATHCONV=1 docker run --rm -i --init --pull=never --network none --memory 6g --memory-swap 6g --pids-limit 1000 \
    -v "$repo/../private/Directory.Build.props:/nginx/private/Directory.Build.props:ro" -v "$repo/$tests:/nginx/private/research/regression:ro" -v "$repo/out/postgres:/postgres:ro" "$image" \
    sh -c 'mkdir -p /nginx/public/out && cd /nginx/public && tar -xf - && git init -q && cp -r /postgres out/ && sh tools/test.sh'
}
# 有上限地跑：測試和它開出來的每一支程式合起來最多 4 GB、200 支、15 分鐘；一結束全部一起關，不會留下來越開越多
capped() { out/compile/capped/Release/capped.exe 4096 200 900 "$@"; }
# 在 Windows 用指定的 Python 跑 disegno 的測試
disegno() { PYTHONPATH="$stdlib;$stdlib/../DLLs" capped "$runtime/python.exe" -B -m unittest discover -s "$tests/disegno" -p 'test_*.py'; }
# 面板的測試：Claude Code 只跑外掛資料夾裡的測試，所以複製一份外掛、把測試放進去，用隔開的設定跑
pane() { mkdir -p "$out/pane/tests" "$out/home" && cp -r "$release/src/wei/.claude-plugin" "$release/src/wei/hooks" "$release/src/wei/types" "$out/pane/" && cp "$tests/wei/pane.test.tsx" "$out/pane/tests/" && CLAUDE_CONFIG_DIR=$(cygpath -m "$out/home") claude plugin test "$(cygpath -m "$out/pane")"; }

# 這次推的是發布：有外掛的版本號跟 origin/release 上的不一樣；外掛放在哪裡，兩邊各照自己的市集清單找
publishing() { git fetch -q --depth=1 origin release && ! node -e '
  const { execFileSync } = require("child_process");
  const read = (from, file) => JSON.parse(execFileSync("git", ["show", from + ":" + file], { encoding: "utf8" }));
  const versions = from => JSON.stringify(read(from, ".claude-plugin/marketplace.json").plugins.map(({ name, source }) => [name, read(from, source.slice(2) + "/.claude-plugin/plugin.json").version]).sort());
  process.exit(versions(process.argv[1]) === versions("FETCH_HEAD") ? 0 : 1);' "$tree"; }

step "Linux｜映像裡跑 tools/test.sh" linux &
publishing && step "發布｜這台實際用過要發布的那一份" node tools/conversations.js release
step "Windows｜宣告檔" node tools/manifests.js
step "Windows｜編有上限地跑的那一支" dotnet build -c Release tools/capped
step "Windows｜編 wei 的測試" dotnet build -c Release "$tests/wei"
step "Windows｜挑出要發布的檔" bash tools/release.sh $release
step "Windows｜編 wei" sh tools/program.sh wei windows-x64 win-x64 $release/src/wei
step "Windows｜編 disegno" sh tools/program.sh disegno windows-x64 win-x64 $release/src/disegno
step "Windows｜放 wei 的 Postgres" bash tools/wei/service.sh $release/src/wei win-x64
mkdir -p "$out/postgres" && /c/Windows/System32/tar.exe -xf $release/src/wei/service/postgres-win-x64.zip -C "$(cygpath -w "$out/postgres")"
WEI_POSTGRES=$(cygpath -m "$out/postgres") && export WEI_POSTGRES
step "Windows｜wei 這個平台的檢查" capped node tools/wei/check.js $release/src/wei windows-x64 &
step "Windows｜disegno 這個平台的檢查" capped sh tools/disegno/check.sh $release/src/disegno windows-x64 &
step "Windows｜wei 的測試" capped dotnet run --project "$tests/wei" -c Release --no-build &
step "Windows｜wei 面板的測試" pane &
step "Windows｜disegno 的測試" disegno &
wait

[ -s "$out/failed" ] && { echo "[推之前] 沒過：$(tr '\n' ' ' < "$out/failed")。沒有推；紀錄在 $out"; exit 1; }
rm -rf "$out"
echo "[推之前] 全部過，可以推"

#!/bin/sh
# 推之前跑（git 要推的時候自己叫：tools/hooks/pre-push）。有一樣沒過就結束碼 1，git 就不推。
# Linux：跟自動建置的「測試」工作同一份映像（tools/ci/Dockerfile）、同一支指令（tools/test.sh）、不接網路；
#        送進去的是這次會 commit 的內容（換行跟自動建置拿到的一樣），不是工作資料夾。
# Windows：每個外掛的測試再跑一次；wei、ssot、disegno 照發布的編法編成直接能跑的一支，跑這個平台的檢查。
# 不下載東西（--pull=never）。映像要先建好；tools/ci/Dockerfile、編譯工具的版本（tools/ci/dotnet.json）或專案檔（.csproj）改了，映像的名字跟著變，沒重建就不過。
# 這台電腦的事寫在這個 repo 的 git 設定裡（不進 repo），clone 之後設一次：
#   git config core.hooksPath tools/hooks
#   git config prepush.runtime <一份 Python 3.12 的資料夾，裡面有 python.exe>（Windows 跑 disegno 的測試用，那是 Python 寫的）
#   git config prepush.stdlib  <Python 3.12 標準函式庫的資料夾（Lib），要有 unittest>
# 發布：把這台裝著、逐段確認過的那一份候選的提交寫進 tools/published.json 再推；這裡會自己跑 node tools/conversations.js <那個提交>，沒過不推。
# 這裡跑不到、要等自動建置的：
#   - Alpine（musl）兩個平台、ARM64 兩個平台的編譯和檢查（這台是 x64，映像是 Ubuntu）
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
# 把那份內容送進映像，在裡面跑 tools/test.sh；自動建置是 clone 下來的，所以一樣要有 .git（認專案時會看）。Git Bash 會把 /repo 這種路徑改成 Windows 路徑，交給 docker 的時候關掉
repo=$(pwd -W 2>/dev/null || pwd)
linux() {
  git -c core.autocrlf=false archive "$tree" | MSYS_NO_PATHCONV=1 docker run --rm -i --pull=never --network none \
    -v "$repo/plugins/wei/model/model.safetensors:/model.safetensors:ro" "$image" \
    sh -c 'mkdir -p /repo/.git && tar -xf - -C /repo && cp /model.safetensors /repo/plugins/wei/model/ && cp /model.safetensors /repo/plugins/ssot/model/ && cd /repo && sh tools/test.sh'
}
# 在 Windows 用指定的 Python 跑一個外掛的測試
windows() { PYTHONPATH="$stdlib;$stdlib/../DLLs" "$runtime/python.exe" -B -m unittest discover -s "plugins/$1/tests" -p 'test_*.py'; }
picked() { d=$(mktemp -d) && bash tools/release.sh "$d/release" && ! find "$d/release" \( -name tests -o -name PLAN.md -o -path '*/plugins/*/src' \) | grep -q .; r=$?; rm -rf "$d"; return $r; }
# 照發布的編法編成 Windows 直接能跑的一支，放到外掛裡（bin/<外掛>.exe，git 不收）。
# 編的時候 Visual Studio 的腳本會叫 vswhere.exe，只靠「目前的資料夾」找它；環境設了不從目前的資料夾找程式（NoDefaultCurrentDirectoryInExePath，例：Claude Code 裡）就找不到、編不成，
# 所以編的時候把它所在的資料夾（Visual Studio Installer，位置是固定的）放進 PATH
installer="$(cygpath -u "$(printenv 'ProgramFiles(x86)')")/Microsoft Visual Studio/Installer"
publish() { PATH="$PATH:$installer" dotnet publish "plugins/$1/src/$2" -c Release -r win-x64 -o "$out/$1" && cp "$out/$1/$1.exe" "plugins/$1/bin/$1.exe"; }

# 這次推的是發布（tools/published.json 寫的那一份候選跟 origin/dev 上的不一樣）：那一份要是這台裝著的，而且這台開著的對話逐段確認過
publishing() { ! git diff --quiet origin/dev "$tree" -- tools/published.json; }
confirmed() { node tools/conversations.js "$(node -p "require('./tools/published.json').candidate")"; }

step "Linux｜映像裡跑 tools/test.sh" linux &
publishing && step "發布｜這台實際用過要發布的那一份" confirmed
step "發布的檔挑得出來" picked
step "Windows｜宣告檔" node tools/manifests.js
step "Windows｜編 wei 的測試" dotnet build -c Release plugins/wei/tests
step "Windows｜編 ssot 的測試" dotnet build -c Release plugins/ssot/tests
PATH="$PATH:/c/Program Files (x86)/Microsoft Visual Studio/Installer"
step "Windows｜編 wei" publish wei Wei
step "Windows｜編 ssot" publish ssot Ssot
step "Windows｜編 disegno" publish disegno Disegno
step "Windows｜wei 這個平台的檢查" node tools/wei/check.js plugins/wei windows-x64 &
step "Windows｜ssot 這個平台的檢查" node tools/ssot/check.js plugins/ssot windows-x64 &
step "Windows｜disegno 這個平台的檢查" sh tools/disegno/check.sh plugins/disegno windows-x64 &
step "Windows｜ssot 的測試" dotnet run --project plugins/ssot/tests -c Release --no-build &
step "Windows｜wei 的測試" dotnet run --project plugins/wei/tests -c Release --no-build &
step "Windows｜disegno 的測試" windows disegno &
wait

[ -s "$out/failed" ] && { echo "[推之前] 沒過：$(tr '\n' ' ' < "$out/failed")。沒有推；紀錄在 $out"; exit 1; }
rm -rf "$out"
echo "[推之前] 全部過，可以推"

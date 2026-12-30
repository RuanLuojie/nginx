#!/usr/bin/env bash
# 把 wei 的微服務放進外掛資料夾的 service/，一個平台兩包，裝到那個平台的電腦上由 wei 解開：
#   app-<平台>.zip       微服務（src/wei/src/Service），連同 .NET 和建資料庫的 SQL（database/Postgres），不用另外裝
#   postgres-<平台>.zip  Postgres：照 tools/wei/postgres.json 下載、比對 SHA-256，對不上就失敗；下載過的留在 out/postgres/，不再下載；
#                        再放進 pgvector（tools/wei/pgvector/ 裡這個平台的）；Windows 的再放進 Postgres 要用的 VC++ 執行檔
#                        （tools/wei/vcruntime/，從 Visual Studio 的 VC/Redist 拿的），因為沒裝過東西的 Windows 沒有它
# 用法（平台是 .NET 的寫法，例：win-x64、linux-musl-arm64；在哪個系統都能做每個平台的）：
#   bash tools/wei/service.sh <外掛資料夾> <平台...>
#   bash tools/wei/service.sh --download <平台...>   只先下載 Postgres（測試的容器不接網路）
set -euo pipefail
cd "$(dirname "$0")/../.."
dest=${1:?要指定外掛資料夾}; shift
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT

# Windows 內建的 tar 會解 jar（就是 zip）、會做 zip；Linux 用 Python，執行權限會留著
if [ -x /c/Windows/System32/tar.exe ]; then
  tar=/c/Windows/System32/tar.exe
  open() { (cd "$2" && "$tar" -xf "$(cygpath -w "$1")"); }
  pack() { (cd "$1" && "$tar" -a -cf "$(cygpath -w "$2")" *); }
else
  open() { case "$1" in *.jar) python3 -m zipfile -e "$1" "$2" ;; *) python3 -m tarfile -e "$1" "$2" ;; esac; }
  pack() { (cd "$1" && rm -f "$2" && python3 -m zipfile -c "$2" *); }
fi

for rid in "$@"; do
  read -r version url sha < <(node -p "const {version, files} = require('./tools/wei/postgres.json'); [version, files['$rid'].url, files['$rid'].sha256].join(' ')")
  jar="$PWD/out/postgres/$version-$rid.jar"
  if ! echo "$sha  $jar" | sha256sum -c --quiet 2>/dev/null; then
    mkdir -p out/postgres
    curl -fsSL --retry 3 -o "$jar" "$url"
    echo "$sha  $jar" | sha256sum -c --quiet
  fi
  [ "$dest" = --download ] && continue

  mkdir -p "$dest/service" "$work/$rid/jar" "$work/$rid/postgres"
  service=$(cd "$dest/service" && pwd)
  dotnet publish src/wei/src/Service -c Release -r "$rid" --self-contained -o "$work/$rid/app"
  pack "$work/$rid/app" "$service/app-$rid.zip"
  open "$jar" "$work/$rid/jar"
  open "$(ls "$work/$rid"/jar/*.txz)" "$work/$rid/postgres"
  cp tools/wei/pgvector/"$rid"/vector.* "$(dirname "$(find "$work/$rid/postgres" -name "plpgsql.so" -o -name "plpgsql.dll")")/"
  cp tools/wei/pgvector/vector.control tools/wei/pgvector/vector--*.sql "$(dirname "$(find "$work/$rid/postgres" -name plpgsql.control)")/"
  [ "$rid" != win-x64 ] || cp tools/wei/vcruntime/"$rid"/*.dll "$(dirname "$(find "$work/$rid/postgres" -name postgres.exe)")/"
  pack "$work/$rid/postgres" "$service/postgres-$rid.zip"
  echo "$rid：$(du -ch "$service/app-$rid.zip" "$service/postgres-$rid.zip" | tail -1 | cut -f1)"
done

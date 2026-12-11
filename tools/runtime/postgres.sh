#!/bin/sh
# 從原始碼編 wei 要用的 PostgreSQL 加 pgvector（macOS、Linux 用；Windows 用 postgres.ps1），只留 wei 用得到的檔。
# 現成的 Linux、macOS 版要用系統另外裝的函式庫（Kerberos、readline、libxml2、ICU），一般電腦不一定有，所以自己編，
# 只開 wei 用得到的功能，編出來只靠系統一定有的 C 函式庫。版本、網址、sha256、要留的程式和模組都在 postgres.json。
# 用法：sh tools/runtime/postgres.sh <放成品的資料夾>（Alpine 容器裡用 root 跑，其他用一般使用者；會自己裝編譯工具）
set -eu
here=$(cd "$(dirname "$0")" && pwd)
mkdir -p "$1"
out=$(cd "$1" && pwd)
spec="$here/postgres.json"
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT

# 從 postgres.json 拿一段裡的一個值（"區段": { ... "鍵": "值" }）
value() {
  sed -n "/\"$1\"/,/}/p" "$spec" | sed -n "s/.*\"$2\": *\"\([^\"]*\)\".*/\1/p" | head -n 1
}
# postgres.json 裡一個清單（"鍵": ["a", "b"]）的每一個值，一行一個
items() {
  sed -n "s/.*\"$1\": *\[\(.*\)\].*/\1/p" "$spec" | tr -d '" ' | tr ',' '\n'
}
sha() {
  { sha256sum "$1" 2>/dev/null || shasum -a 256 "$1"; } | cut -d' ' -f1
}
fetch() {
  curl -fsSL -o "$2" "$1"
  [ "$(sha "$2")" = "$3" ] || { echo "sha256 對不上：$1" >&2; exit 1; }
}

# 編譯工具：Alpine 用 apk、Ubuntu 用 apt；macOS 用系統的 Xcode 工具
sudo=$(command -v sudo || true)
if [ -f /etc/alpine-release ]; then
  $sudo apk add -q build-base perl linux-headers bison flex curl patchelf
elif [ -f /etc/debian_version ]; then
  $sudo apt-get update -qq
  DEBIAN_FRONTEND=noninteractive $sudo apt-get install -y -qq --no-install-recommends build-essential perl bison flex curl ca-certificates patchelf > /dev/null
fi

fetch "$(value postgres url)" "$work/postgres.tar.bz2" "$(value postgres sha256)"
fetch "$(value pgvector url)" "$work/pgvector.tar.gz" "$(value pgvector sha256)"
tar -xjf "$work/postgres.tar.bz2" -C "$work"
tar -xzf "$work/pgvector.tar.gz" -C "$work"

# 安裝位置的路徑不能有 postgres、pgsql，PG 才會照固定的 lib/postgresql、share/postgresql 放
prefix="$work/inst"
jobs=$(getconf _NPROCESSORS_ONLN)
(
  cd "$work"/postgresql-*
  ./configure -q --prefix="$prefix" --disable-rpath --disable-nls --without-icu --without-readline --without-zlib \
    --without-openssl --without-gssapi --without-libxml --without-lz4 --without-zstd
  make -s -j"$jobs" > /dev/null
  make -s install > /dev/null
)
# pgvector 預設用 -march=native（只適合編的這台 CPU），OPTFLAGS 清空才能在別台跑
# musl 的 float.h 沒有 FLT16_MAX，pgvector 在 arm64 用 _Float16 時會編不過；照編譯器自己的 __FLT16_MAX__ 補上（glibc、macOS 的 float.h 也是這樣定義，不衝突）
(
  cd "$work"/pgvector-*
  make -s OPTFLAGS="" PG_CPPFLAGS="-DFLT16_MAX=__FLT16_MAX__" PG_CONFIG="$prefix/bin/pg_config" > /dev/null
  make -s OPTFLAGS="" PG_CPPFLAGS="-DFLT16_MAX=__FLT16_MAX__" PG_CONFIG="$prefix/bin/pg_config" install > /dev/null
)

# 只留 wei 用得到的：幾支程式、libpq、幾個模組、share 裡 initdb 和執行時要讀的檔
# 只清空成品資料夾裡面，不刪資料夾本身：它可能是掛進容器的資料夾，刪不掉
find "$out" -mindepth 1 -delete
mkdir -p "$out/bin" "$out/lib/postgresql" "$out/share/postgresql/extension"
for program in $(items programs); do cp "$prefix/bin/$program" "$out/bin/"; done
find "$prefix/lib" -maxdepth 1 -name 'libpq.*' ! -name '*.a' -exec cp -P {} "$out/lib/" \;
for module in $(items modules); do cp "$prefix"/lib/postgresql/"$module".* "$out/lib/postgresql/"; done
(
  cd "$prefix/share/postgresql"
  cp -R timezone timezonesets tsearch_data ./*.bki ./*.sql ./*.sample ./*.txt "$out/share/postgresql/"
  cp extension/plpgsql* extension/vector* "$out/share/postgresql/extension/"
)
# 程式照自己的位置找旁邊 lib/ 的 libpq（Linux 的 $ORIGIN、macOS 的 @executable_path），不靠環境變數，搬到哪都開得起來
strip -x "$out"/bin/* 2> /dev/null || true
if [ "$(uname)" = Darwin ]; then
  for program in "$out"/bin/*; do
    install_name_tool -change "$prefix/lib/libpq.5.dylib" @executable_path/../lib/libpq.5.dylib "$program"
    # 改過的程式要重新簽（Apple 晶片不跑簽章對不上的程式）
    codesign -f -s - "$program" 2> /dev/null
  done
else
  for program in "$out"/bin/*; do patchelf --set-rpath '$ORIGIN/../lib' "$program"; done
fi
cp "$work"/postgresql-*/COPYRIGHT "$out/LICENSE-postgresql.txt"
cp "$work"/pgvector-*/LICENSE "$out/LICENSE-pgvector.txt"

# 自我檢查：開一個資料庫、裝向量功能、算一次距離（root 不能開 PG，用 root 跑時交給之後的檢查）
if [ "$(id -u)" != 0 ]; then
  "$out/bin/initdb" -D "$work/data" -U wei -A trust -E UTF8 --no-locale > /dev/null
  "$out/bin/pg_ctl" -D "$work/data" -l "$work/log" -o "-p 39283 -k $work -c listen_addresses=" -w start > /dev/null
  distance=$("$out/bin/psql" -X -A -t -v ON_ERROR_STOP=1 -h "$work" -p 39283 -U wei -d postgres \
    -c 'CREATE EXTENSION vector' -c "SELECT '[1,2,3]'::vector <-> '[1,2,4]'" | tail -n 1)
  "$out/bin/pg_ctl" -D "$work/data" -m fast -w stop > /dev/null
  [ "$distance" = 1 ] || { echo "向量功能不對：$distance" >&2; exit 1; }
fi
echo "PostgreSQL $(value postgres version)、pgvector $(value pgvector version)：$(du -sh "$out" | cut -f1)"

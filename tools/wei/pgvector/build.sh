#!/usr/bin/env bash
# 做 pgvector（在資料庫裡算意思有多像）每個平台的那一支，放在這個資料夾的 <平台>/，跟著 repo 走；tools/wei/service.sh 把它放進 Postgres。
# 換 Postgres 的大版本、換 pgvector 的版本才要重做：改下面的版本、網址、SHA-256，再在裝了 Visual Studio 和 Docker 的 Windows 用 Git Bash 跑一次。
#   Ubuntu：PostgreSQL 官方編好的 deb；Windows、Alpine：官方原始碼自己編
# 用法：bash tools/wei/pgvector/build.sh
set -euo pipefail
cd "$(dirname "$0")/../../.."
here=tools/wei/pgvector
work=out/pgvector
tar=/c/Windows/System32/tar.exe
rm -rf "$work" && mkdir -p "$work"/{source,headers,deb-x64,deb-arm64}

# 下載、比對 SHA-256，對不上就失敗
get() { curl -fsSL --retry 3 -o "$work/$1" "$2" && echo "$3  $work/$1" | sha256sum -c --quiet; }
get source.tar.gz https://github.com/pgvector/pgvector/archive/refs/tags/v1.0.0.tar.gz 4c51677b5620bce4544f06b34e354805ce05662be58927ae6119ce54c4d15952
get headers.zip https://github.com/theseus-rs/postgresql-binaries/releases/download/18.7.0/postgresql-18.7.0-x86_64-pc-windows-msvc.zip 64948bd862b2f9c253067d3476e971b8b31291376fb004c5c7d5d016509401f7
deb=https://apt.postgresql.org/pub/repos/apt/pool/main/p/pgvector/postgresql-18-pgvector_1.0.0-1.pgdg22.04+1
get x64.deb "${deb}_amd64.deb" 0239667053452a401498d9f3021d3ae6b88fa6ccc02a4b77852ecc6c2f751ac3
get arm64.deb "${deb}_arm64.deb" 93175bea115611a2c8211f8d85ebfba2c8f36441f7a3caaa1ff72525c3b605e1

for arch in x64 arm64; do
  (cd "$work/deb-$arch" && "$tar" -xf "../$arch.deb" && "$tar" -xf data.tar.xz)
  cp "$work/deb-$arch/usr/lib/postgresql/18/lib/vector.so" "$here/linux-$arch/"
done

image=$(sh tools/ci/image.sh sdk alpine)
for platform in "linux-musl-x64 x86_64" "linux-musl-arm64 aarch64"; do
  MSYS_NO_PATHCONV=1 docker run --rm -v "$(pwd -W):/repo" "$image" sh "/repo/$here/alpine.sh" $platform "/repo/$work/source.tar.gz" "/repo/$here"
done

tar -xzf "$work/source.tar.gz" -C "$work/source" --strip-components=1
"$tar" -xf "$work/headers.zip" -C "$work/headers" --strip-components=1
studio=$("/c/Program Files (x86)/Microsoft Visual Studio/Installer/vswhere.exe" -latest -property installationPath)
printf '@call "%s\\VC\\Auxiliary\\Build\\vcvars64.bat" >nul\r\n@set "PGROOT=%s"\r\n@cd /d "%s"\r\n@nmake /nologo /F Makefile.win OPTFLAGS=""\r\n' \
  "$studio" "$(cygpath -w "$PWD/$work/headers")" "$(cygpath -w "$PWD/$work/source")" > "$work/build.cmd"
PATH="$PATH:/c/Program Files (x86)/Microsoft Visual Studio/Installer" cmd.exe //c "$(cygpath -w "$PWD/$work/build.cmd")" > "$work/build.log"
cp "$work/source/vector.dll" "$here/win-x64/"
cp "$work"/source/{vector.control,LICENSE,sql/vector--1.0.0.sql} "$here/"
sha256sum "$here"/*/vector.*

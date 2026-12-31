#!/bin/sh
# 把一個外掛在一個平台的程式編成直接能跑的一支（怎麼編寫在它的專案檔），放進指定的外掛資料夾：
# windows-x64 放 bin/<外掛>.exe，因為 Claude Code 在 Windows 會自己找到它；其他放 bin/<平台>/<外掛>，由 bin/<外掛> 那支腳本挑。
# 要在那個平台自己的系統上編。用法：sh tools/program.sh <外掛> <平台> <平台在 .NET 的寫法> <外掛資料夾>
#   例：sh tools/program.sh wei linux-musl-x64 linux-musl-x64 out/release/nginx/src/wei
set -eu
cd "$(dirname "$0")/.."
name=$1; platform=$2; rid=$3; dest=$4
project=$(find "src/$name/src" -iname "$name.csproj")
file=$name; folder=$dest/bin/$platform
if [ "$platform" = windows-x64 ]; then
  file=$name.exe; folder=$dest/bin
  # 連結器靠 vswhere.exe 找，它在 Visual Studio Installer 的資料夾，不在 PATH 裡
  PATH="$PATH:/c/Program Files (x86)/Microsoft Visual Studio/Installer"
fi
built=$(mktemp -d)
dotnet publish "$project" -c Release -r "$rid" -o "$built"
mkdir -p "$folder"
cp "$built/$file" "$folder/"
rm -rf "$built"

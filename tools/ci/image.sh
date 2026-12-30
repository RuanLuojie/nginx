#!/bin/sh
# 編譯工具（.NET SDK）的版本只寫在 tools/ci/dotnet.json：version 是版本，ubuntu、alpine 是微軟那一版映像的系統名和內容（sha256）。
# 用到這個版本的地方都從這一支拿：測試用的映像（tools/ci/Dockerfile）、自動建置編每個平台的程式（setup-dotnet、Alpine 的容器）、編好的程式的快取。
# 換版本：改 dotnet.json 的 version 和兩個 sha256（對不上時建映像、編譯都會直接失敗），再重建測試用的映像。
# 用法（在哪個資料夾跑都可以）：
#   sh tools/ci/image.sh version              印 .NET SDK 的版本
#   sh tools/ci/image.sh sdk <ubuntu|alpine>  印微軟那一份映像的完整名字
#   sh tools/ci/image.sh name                 印測試用的映像的名字（後面的編號是 Dockerfile、dotnet.json、專案檔的內容算的，內容一改就是另一個名字）
#   sh tools/ci/image.sh build                建測試用的映像（要接網路，會下載）
#   sh tools/ci/image.sh pin                  在 repo 根目錄寫一份 global.json：之後在這裡跑的 dotnet 只用這一版，沒裝這一版就直接失敗（自動建置用，git 不收）
set -eu
cd "$(dirname "$0")/../.."
spec=tools/ci/dotnet.json
version() { node -p "require('./$spec').version"; }
sdk() { echo "mcr.microsoft.com/dotnet/sdk:$(version)-$(node -p "require('./$spec')['$1']")"; }
name() { echo "nginx-test:$(cat tools/ci/Dockerfile "$spec" Directory.Build.props src/wei/src/Wei/Wei.csproj src/wei/src/Service/Service.csproj src/disegno/src/Disegno/Disegno.csproj | tr -d '\r' | sha256sum | cut -c1-12)"; }
build() { docker build -t "$(name)" --build-arg "SDK_IMAGE=$(sdk ubuntu)" --build-arg "DOTNET_VERSION=$(version)" -f tools/ci/Dockerfile .; }
pin() { printf '{"sdk": {"version": "%s", "rollForward": "disable"}}\n' "$(version)" > global.json; }
case "${1:-}" in
  version) version ;;
  sdk) sdk "${2:?要指定 ubuntu 或 alpine}" ;;
  name) name ;;
  build) build ;;
  pin) pin ;;
  *) echo "用法寫在 tools/ci/image.sh 開頭" >&2; exit 1 ;;
esac

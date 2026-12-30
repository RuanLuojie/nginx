# 跑測試用的 Linux 映像：自動建置的「測試」工作和本機推之前的檢查（tools/prepush.sh）都用這一份，在裡面跑 tools/test.sh。
# .NET SDK 的版本不寫在這裡，只寫在 tools/ci/dotnet.json（釘到映像的內容 @sha256），建的時候由 tools/ci/image.sh 帶進來；
# clang、zlib、python3、nodejs 用 Ubuntu 24.04 套件庫的（只會有修補版，python3 是 3.12）。
# 把程式編成 Linux 直接能跑的一支（NativeAOT）要的套件在這裡先下載好：用同一份專案檔編一支空的程式，編得出來才算建好；
# 專案檔要的命名空間（Shared）、別的專案的檔（Earlier.cs）也放空的；
# 之後跑 tools/test.sh 不接網路。專案檔（.csproj）改了要重建這個映像。
# 建：sh tools/ci/image.sh build（要接網路）
ARG SDK_IMAGE
FROM ${SDK_IMAGE}

ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1

RUN apt-get update -qq \
 && apt-get install -y -qq clang zlib1g-dev python3 nodejs \
 && rm -rf /var/lib/apt/lists/*

COPY Directory.Build.props /warm/
COPY src/wei/src/Wei/Wei.csproj /warm/src/wei/src/Wei/
COPY src/wei/src/Service/Service.csproj /warm/src/wei/src/Service/
COPY src/disegno/src/Disegno/Disegno.csproj /warm/src/disegno/src/Disegno/

RUN : > /warm/src/wei/src/Wei/Earlier.cs \
 && for project in wei/src/Wei wei/src/Service disegno/src/Disegno; do \
      echo 'System.Console.WriteLine(1); namespace Shared { class Warm; }' > "/warm/src/$project/Program.cs" || exit 1; \
    done \
 && dotnet publish /warm/src/wei/src/Wei -c Release -r linux-x64 -o /tmp/warm/wei \
 && dotnet publish /warm/src/wei/src/Service -c Release -r linux-x64 --self-contained -o /tmp/warm/service \
 && dotnet publish /warm/src/disegno/src/Disegno -c Release -r linux-x64 -o /tmp/warm/disegno \
 && dotnet build /warm/src/wei/src/Wei -c Release \
 && dotnet build /warm/src/wei/src/Service -c Release \
 && /tmp/warm/wei/wei && /tmp/warm/disegno/disegno \
 && rm -rf /warm /tmp/warm

# 映像裡的 .NET 要是 dotnet.json 寫的那一版：version 和 sha256 對不上，在這裡就失敗
ARG DOTNET_VERSION
RUN test "$(dotnet --version)" = "$DOTNET_VERSION"

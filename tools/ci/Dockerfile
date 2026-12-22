# 跑測試用的 Linux 映像：自動建置的「測試」工作和本機推之前的檢查（tools/prepush.sh）都用這一份，在裡面跑 tools/test.sh。
# .NET SDK 的版本不寫在這裡，只寫在 tools/ci/dotnet.json（釘到映像的內容 @sha256），建的時候由 tools/ci/image.sh 帶進來；
# clang、zlib、python3、nodejs 用 Ubuntu 24.04 套件庫的（只會有修補版，python3 是 3.12）。
# 把程式編成 Linux 直接能跑的一支（NativeAOT）要的套件在這裡先下載好：用同一份專案檔編一支空的程式，編得出來才算建好；
# 之後跑 tools/test.sh 不接網路。專案檔（.csproj）改了要重建這個映像。
# 建：sh tools/ci/image.sh build（要接網路）
ARG SDK_IMAGE
FROM ${SDK_IMAGE}

ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1

RUN apt-get update -qq \
 && apt-get install -y -qq clang zlib1g-dev python3 nodejs \
 && rm -rf /var/lib/apt/lists/*

COPY plugins/ssot/src/Ssot/Ssot.csproj /warm/plugins/ssot/src/Ssot/
COPY plugins/ssot/tests/Tests.csproj /warm/plugins/ssot/tests/
COPY plugins/disegno/src/Disegno/Disegno.csproj /warm/plugins/disegno/src/Disegno/

RUN for project in plugins/ssot/src/Ssot plugins/disegno/src/Disegno plugins/ssot/tests; do \
      echo 'System.Console.WriteLine(1);' > "/warm/$project/Program.cs" || exit 1; \
    done \
 && dotnet publish /warm/plugins/ssot/src/Ssot -c Release -r linux-x64 -o /tmp/warm/ssot \
 && dotnet publish /warm/plugins/disegno/src/Disegno -c Release -r linux-x64 -o /tmp/warm/disegno \
 && dotnet build /warm/plugins/ssot/tests -c Release \
 && /tmp/warm/ssot/ssot && /tmp/warm/disegno/disegno \
 && rm -rf /warm /tmp/warm

# 映像裡的 .NET 要是 dotnet.json 寫的那一版：version 和 sha256 對不上，在這裡就失敗
ARG DOTNET_VERSION
RUN test "$(dotnet --version)" = "$DOTNET_VERSION"

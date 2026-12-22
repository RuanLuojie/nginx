# 跑測試用的 Linux 映像：自動建置的「測試」工作和本機推之前的檢查（tools/prepush.sh）都用這一份，在裡面跑 tools/test.sh。
# 版本釘在這個檔：.NET SDK 釘到映像的內容（@sha256）；clang、zlib、python3、nodejs 用 Ubuntu 24.04 套件庫的（只會有修補版，python3 是 3.12）。
# 把程式編成 Linux 直接能跑的一支（NativeAOT）要的套件在這裡先下載好：用同一份專案檔編一支空的程式，編得出來才算建好；
# 之後跑 tools/test.sh 不接網路。專案檔（.csproj）改了要重建這個映像。
# 建（在 repo 根目錄）：tools/prepush.sh 沒過時會印出確切的指令（映像的名字帶著這個檔和專案檔的內容算出來的編號）
FROM mcr.microsoft.com/dotnet/sdk:10.0.405-noble@sha256:75e4e163eab3277548a21815b44d3ac4aef3ecfd86150ab7543ba9074555dc2e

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

# 放 wei 在 Windows 要用的 PostgreSQL 加 pgvector：PG 用 theseus-rs 編好的（裡面已經帶齊它要的 DLL），pgvector 用 Visual Studio 編，只留 wei 用得到的檔。
# 版本、網址、sha256、要留的程式和模組都在 postgres.json；Visual C++ 執行檔從這台的 System32 拿，沒裝過的電腦也開得起來。
# 用法：powershell -File tools/runtime/postgres.ps1 <放成品的資料夾>（要有 Visual Studio 的 C++ 工具，GitHub 的 Windows 機器有）
param([Parameter(Mandatory = $true)][string]$Out)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$spec = Get-Content (Join-Path $PSScriptRoot 'postgres.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$work = Join-Path ([IO.Path]::GetTempPath()) ('wei-pg-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force $work | Out-Null

function Get-Checked([string]$url, [string]$file, [string]$sha256) {
    Invoke-WebRequest $url -OutFile $file -UseBasicParsing
    $got = (Get-FileHash $file -Algorithm SHA256).Hash.ToLower()
    if ($got -ne $sha256) { throw "sha256 對不上：$url" }
}

# 開一個程式、不讓它繼承這裡的輸出（PG 開起來後一直在跑，繼承了輸出，叫它的人會一直等）；等那個程式本身結束
function Invoke-Detached([string]$exe, [string]$arguments) {
    $info = New-Object Diagnostics.ProcessStartInfo $exe, $arguments
    $info.UseShellExecute = $true
    $info.WindowStyle = 'Hidden'
    $process = [Diagnostics.Process]::Start($info)
    $process.WaitForExit()
    if ($process.ExitCode -ne 0) { throw "$exe 結束碼 $($process.ExitCode)" }
}

try {
    Get-Checked $spec.windows.url "$work\pg.zip" $spec.windows.sha256
    Get-Checked $spec.pgvector.url "$work\pgvector.tar.gz" $spec.pgvector.sha256
    Expand-Archive "$work\pg.zip" "$work\pg"
    $root = (Get-ChildItem "$work\pg" -Directory | Select-Object -First 1).FullName
    tar -xzf "$work\pgvector.tar.gz" -C $work
    $vector = (Get-ChildItem $work -Directory -Filter 'pgvector-*' | Select-Object -First 1).FullName

    # pgvector：用 Visual Studio 的 nmake 編，裝進解開的 PG（PGROOT）
    $vs = & "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
    $build = "call `"$vs\VC\Auxiliary\Build\vcvars64.bat`" >nul && set `"PGROOT=$root`" && cd /d `"$vector`" && nmake /nologo /F Makefile.win && nmake /nologo /F Makefile.win install > `"$work\pgvector.log`" 2>&1"
    # 輸出寫進檔，不經過 PowerShell：vcvars 會印「找不到 vswhere」到錯誤輸出，PowerShell 會當成失敗
    cmd /c $build
    if ($LASTEXITCODE -ne 0) { Get-Content "$work\pgvector.log" -Tail 30; throw 'pgvector 編不起來' }

    # 只留要的：幾支程式和它們（含模組）真的會載入的 DLL、幾個模組、share 裡 initdb 和執行時要讀的檔
    if (Test-Path $Out) { Remove-Item -Recurse -Force $Out }
    New-Item -ItemType Directory -Force "$Out\bin", "$Out\lib", "$Out\share\extension" | Out-Null
    $spec.programs | ForEach-Object { Copy-Item "$root\bin\$_.exe" "$Out\bin\" }
    $spec.modules | ForEach-Object { Copy-Item "$root\lib\$_.dll" "$Out\lib\" }
    $dumpbin = (Get-ChildItem "$vs\VC\Tools\MSVC" -Directory | Sort-Object Name -Descending | Select-Object -First 1).FullName + '\bin\Hostx64\x64\dumpbin.exe'
    $have = @{}
    Get-ChildItem "$root\bin\*.dll" | ForEach-Object { $have[$_.Name.ToLower()] = $_.FullName }
    $queue = New-Object Collections.Queue
    Get-ChildItem "$Out\bin\*.exe", "$Out\lib\*.dll" | ForEach-Object { $queue.Enqueue($_.FullName) }
    while ($queue.Count) {
        $deps = & $dumpbin /nologo /dependents $queue.Dequeue() | Where-Object { $_ -match '^\s+\S+\.dll\s*$' } | ForEach-Object { $_.Trim().ToLower() }
        foreach ($dll in $deps) {
            $target = Join-Path "$Out\bin" $dll
            if ($have.ContainsKey($dll) -and -not (Test-Path $target)) { Copy-Item $have[$dll] $target; $queue.Enqueue($target) }
        }
    }
    'msvcp140.dll', 'vcruntime140.dll', 'vcruntime140_1.dll' | ForEach-Object { Copy-Item "$env:SystemRoot\System32\$_" "$Out\bin\" }
    Get-ChildItem "$root\share" | Where-Object { $_.Name -notin 'doc', 'locale', 'extension' } | Copy-Item -Destination "$Out\share\" -Recurse
    Get-ChildItem "$root\share\extension" | Where-Object { $_.Name -match '^(plpgsql|vector)' } | Copy-Item -Destination "$Out\share\extension\"
    Copy-Item "$root\LICENSE" "$Out\LICENSE-postgresql.txt"
    Copy-Item "$vector\LICENSE" "$Out\LICENSE-pgvector.txt"

    # 自我檢查：開一個資料庫、裝向量功能、算一次距離
    Invoke-Detached "$Out\bin\initdb.exe" "-D `"$work\data`" -U wei -A trust -E UTF8 --no-locale"
    Invoke-Detached "$Out\bin\pg_ctl.exe" "-D `"$work\data`" -l `"$work\pg.log`" -o `"-p 39283 -c listen_addresses=127.0.0.1`" -w start"
    try {
        $distance = & "$Out\bin\psql.exe" -X -A -t -v ON_ERROR_STOP=1 -h 127.0.0.1 -p 39283 -U wei -d postgres -c 'CREATE EXTENSION vector' -c "SELECT '[1,2,3]'::vector <-> '[1,2,4]'" | Select-Object -Last 1
    } finally {
        Invoke-Detached "$Out\bin\pg_ctl.exe" "-D `"$work\data`" -m fast -w stop"
    }
    if ("$distance".Trim() -ne '1') { throw "向量功能不對：$distance" }
    $size = (Get-ChildItem $Out -Recurse -File | Measure-Object Length -Sum).Sum / 1MB
    "PostgreSQL $($spec.postgres.version)、pgvector $($spec.pgvector.version)：{0:N1} MB" -f $size
} finally {
    Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
}

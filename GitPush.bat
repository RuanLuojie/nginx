@echo off
chcp 65001 >nul
setlocal

set "self=%~f0"
powershell -NoProfile -ExecutionPolicy Bypass -Command "$s=[IO.File]::ReadAllText($env:self,[Text.Encoding]::UTF8); & ([scriptblock]::Create($s.Substring($s.LastIndexOf('#SCRIPT_BEGIN')+13)))" && exit /b 0 || exit /b 1

#SCRIPT_BEGIN
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$utf8 = New-Object Text.UTF8Encoding $false
$project = Split-Path $env:self
$name = Split-Path $project -Leaf
$own = "$project\.backupignore"
$skip = '.git', 'node_modules', '.vs', 'bin', 'obj', 'packages', '.project-backup'
Set-Location -LiteralPath $project

# 設定存在這個專案的 git 設定裡（這台電腦自己的，不會推上去），換一份新的 GitPush.bat 也還在
function Get-Setting($key, $default) {
    $value = git config --local --get "gitpush.$key"
    if ($value) { $value } else { $default }
}

function Get-Skipped { if (Test-Path -LiteralPath $own) { @([IO.File]::ReadAllLines($own) | Where-Object { $_.Trim() -and $_ -notmatch '^\s*#' }) } }

function Show-Largest {
    Write-Host '[備份] 最佔空間的資料夾：'
    foreach ($one in [Backup]::Largest($files.ToArray(), $sizes.ToArray(), 5)) { Write-Host ('  {0,9:N1} MB  {1}' -f ($one.Value / 1MB), $one.Key) }
}

Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.InteropServices;
public static class Backup
{
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    struct Info { public uint Attributes; public long Created, Accessed, Written; public uint SizeHigh, SizeLow; }
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool GetFileAttributesExW(string path, int level, out Info info);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CreateDirectoryW(string path, IntPtr security);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CopyFileW(string from, string to, bool failIfExists);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool GetDiskFreeSpaceExW(string path, out long free, out long total, out long all);

    // 超過 260 個字的路徑也能用
    static string Long(string path) { return path.StartsWith(@"\\") ? @"\\?\UNC\" + path.Substring(2) : @"\\?\" + path; }

    // 檔案大小；-1 是資料夾，-2 是已經不在了
    public static long Size(string path)
    {
        Info info;
        if (!GetFileAttributesExW(Long(path), 0, out info)) return -2;
        return (info.Attributes & 16) != 0 ? -1 : ((long)info.SizeHigh << 32) + info.SizeLow;
    }

    public static long Free(string path)
    {
        long free, total, all;
        if (!GetDiskFreeSpaceExW(path, out free, out total, out all)) throw new Win32Exception();
        return free;
    }

    // 最佔空間的資料夾：裡面大部分都在同一個子資料夾時，列那個子資料夾
    public static List<KeyValuePair<string, long>> Largest(string[] files, long[] sizes, int count)
    {
        var all = new Dictionary<string, long>();
        var child = new Dictionary<string, long>();
        for (int i = 0; i < files.Length; i++)
            for (int at = files[i].LastIndexOf('/'); at > 0; at = files[i].LastIndexOf('/', at - 1))
            {
                string folder = files[i].Substring(0, at);
                long sum; all.TryGetValue(folder, out sum); all[folder] = sum + sizes[i];
            }
        foreach (var one in all)
        {
            int at = one.Key.LastIndexOf('/');
            if (at < 0) continue;
            string parent = one.Key.Substring(0, at);
            long most; child.TryGetValue(parent, out most); child[parent] = Math.Max(most, one.Value);
        }
        var found = new List<KeyValuePair<string, long>>();
        foreach (var one in all.OrderByDescending(x => x.Value))
        {
            long most; child.TryGetValue(one.Key, out most);
            if (most > one.Value * 0.8 || found.Any(x => one.Key.StartsWith(x.Key + "/"))) continue;
            found.Add(one);
            if (found.Count == count) break;
        }
        return found;
    }

    static void Folder(string path, HashSet<string> made)
    {
        if (!made.Add(path)) return;
        if (CreateDirectoryW(Long(path), IntPtr.Zero) || Marshal.GetLastWin32Error() == 183) return;
        Folder(path.Substring(0, path.LastIndexOf('\\')), made);
        CreateDirectoryW(Long(path), IntPtr.Zero);
    }

    // 抄不成的檔和原因
    public static List<string> Copy(string from, string to, string[] files)
    {
        var failed = new List<string>();
        var made = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string file in files)
        {
            string target = to + "\\" + file.Replace('/', '\\');
            Folder(target.Substring(0, target.LastIndexOf('\\')), made);
            if (!CopyFileW(Long(from + "\\" + file.Replace('/', '\\')), Long(target), true))
                failed.Add(file + "：" + new Win32Exception(Marshal.GetLastWin32Error()).Message);
        }
        return failed;
    }
}
'@

# git 列出要備份的檔：git 有收的全部，加上沒收、也沒寫在不備份清單裡的
function Get-List($folder, $ignore) {
    $info = New-Object Diagnostics.ProcessStartInfo 'git', "-c core.longpaths=true ls-files -c -o -z --exclude-from=`"$ignore`""
    $info.WorkingDirectory = $folder
    $info.UseShellExecute = $false
    $info.RedirectStandardOutput = $true
    $info.StandardOutputEncoding = $utf8
    $git = [Diagnostics.Process]::Start($info)
    $text = $git.StandardOutput.ReadToEnd()
    $git.WaitForExit()
    if ($git.ExitCode) { throw "git 列不出 $folder 的檔" }
    [Linq.Enumerable]::Distinct($text.Split([char[]]@([char]0), [StringSplitOptions]::RemoveEmptyEntries))
}

# 專案裡面還有別的 git 專案時，git 只列出它的資料夾，要再進去列一次；裡面只照固定跳過的那幾種跳過
function Get-All($prefix, $ignore) {
    foreach ($file in Get-List "$project\$($prefix.Replace('/', '\'))" $ignore) {
        $one = $prefix + $file.TrimEnd('/')
        $full = "$project\$($one.Replace('/', '\'))"
        if ("$full\".StartsWith("$store\", 'OrdinalIgnoreCase')) { continue }
        $size = [Backup]::Size($full)
        if ($size -ge 0) { $files.Add($one); $sizes.Add($size) }
        if ($size -eq -1 -and (Test-Path -LiteralPath "$full\.git")) { Get-All "$one/" $basic }
    }
}

# 備份資料夾旁邊有同名的 .part 檔，就是沒抄完：先刪資料夾，再刪記號
function Remove-Partial($mark) {
    cmd /c rd /s /q "\\?\$($mark -replace '\.part$')"
    Remove-Item -LiteralPath $mark
}

function Backup-Project {
    $store = [IO.Path]::GetFullPath((Join-Path (Get-Setting 'folder' (Split-Path $project)) '.project-backup'))
    $path = Join-Path $store ('{0}_backup_{1:yyyyMMddHHmmss}_{2}' -f $name, [DateTime]::Now, (Get-Random -Maximum 32768))
    $part = "$path.part"
    $mine = '^' + [regex]::Escape($name) + '_backup_\d{14}_\d+'
    $files = New-Object Collections.Generic.List[string]
    $sizes = New-Object Collections.Generic.List[long]
    $basic = [IO.Path]::GetTempFileName()
    $chosen = [IO.Path]::GetTempFileName()
    try {
        $always = $skip | ForEach-Object { "$_/" }
        [IO.File]::WriteAllLines($basic, [string[]]$always, $utf8)
        [IO.File]::WriteAllLines($chosen, [string[]](@($always) + @(Get-Skipped)), $utf8)
        Write-Host '[備份] 列出要備份的檔...'
        Get-All '' $chosen
        $total = ($sizes | Measure-Object -Sum).Sum
        Write-Host ('[備份] 共 {0} 個檔，{1:N1} MB，放到 {2}' -f $files.Count, ($total / 1MB), $path)
        New-Item -ItemType Directory -Force $store | Out-Null
        # 上次抄到一半被關掉留下的
        Get-ChildItem -LiteralPath $store -File | Where-Object Name -match ($mine + '\.part$') | ForEach-Object { Remove-Partial $_.FullName }
        $free = [Backup]::Free($store)
        if ($total -ge $free) {
            Show-Largest
            throw ('硬碟放不下：要 {0:N1} GB，只剩 {1:N1} GB。在「備份設定」把不用備份的加進排除項目，或刪掉舊的備份。' -f ($total / 1GB), ($free / 1GB))
        }
        # 備份放在專案裡時，git 不會收到它
        if ("$store\".StartsWith("$project\", 'OrdinalIgnoreCase')) { [IO.File]::WriteAllText("$store\.gitignore", "*`n") }

        [IO.File]::WriteAllText($part, '')
        New-Item -ItemType Directory $path | Out-Null
        $failed = [Backup]::Copy($project, $path, $files.ToArray())
        if ($failed.Count) { throw ("有 $($failed.Count) 個檔備份不了，先關掉正在用它的程式；不用備份的在「備份設定」加進排除項目：`n  " + (($failed | Select-Object -First 10) -join "`n  ")) }
        [IO.File]::Delete($part)
        Write-Host "[成功] 備份完成：$path"
        Show-Largest
    }
    finally {
        Remove-Item -LiteralPath $basic, $chosen -Force
        # 沒抄完的那一份不留
        if (Test-Path -LiteralPath $part) { Remove-Partial $part }
    }
    $old = Get-ChildItem -LiteralPath $store -Directory | Where-Object Name -match ($mine + '$') | Sort-Object Name -Descending | Select-Object -Skip ([int](Get-Setting 'keep' 15))
    foreach ($one in $old) {
        Write-Host "[清理] 刪除舊備份 $($one.Name)"
        cmd /c rd /s /q "\\?\$($one.FullName)"
    }
    $script:saved = $path
}

# 空資料夾 git 不收，放一個 .gitkeep；git 本來就不收的資料夾不放
function Add-Gitkeep($folder) {
    foreach ($one in Get-ChildItem -LiteralPath $folder -Directory -Force -ErrorAction SilentlyContinue) {
        if ($skip -contains $one.Name -or $one.Attributes -band [IO.FileAttributes]::ReparsePoint -or (Test-Path -LiteralPath "$($one.FullName)\.git")) { continue }
        git check-ignore -q -- $one.FullName
        if ($LASTEXITCODE -eq 0) { continue }
        if (@(Get-ChildItem -LiteralPath $one.FullName -Force -ErrorAction SilentlyContinue | Select-Object -First 1).Count) { Add-Gitkeep $one.FullName; continue }
        [IO.File]::WriteAllText("$($one.FullName)\.gitkeep", '')
        Write-Host "[GitKeep] 已補上 $($one.FullName)\.gitkeep"
    }
}

function Save-Commit {
    git add .
    if ($LASTEXITCODE) { throw 'git add 失敗，原因在上面。' }
    git diff --cached --quiet
    if ($LASTEXITCODE -eq 0) { Write-Host '[Git] 沒有新的改動要提交'; return }
    $now = '{0:yyyy-MM-dd_HH-mm-ss}' -f [DateTime]::Now
    $text = Read-Host "請輸入 commit 訊息（直接按 Enter 使用預設時間戳記 $now）"
    if (-not $text) { $text = $now }
    $file = [IO.Path]::GetTempFileName()
    [IO.File]::WriteAllText($file, $text, $utf8)
    git commit -q -F $file
    $code = $LASTEXITCODE
    Remove-Item -LiteralPath $file
    if ($code) { throw 'git commit 失敗，原因在上面。' }
    Write-Host "[Git] 有變更已提交（訊息：$text）"
}

# 拉或推失敗：用 GitHub 上同一個分支的版本蓋掉本機；git 不收的檔不動
function Restore-Remote($reason) {
    Write-Host "`n[錯誤] $reason"
    Write-Host '[Git] 改用 GitHub 上的版本...'
    git fetch origin $branch
    if ($LASTEXITCODE) { throw "拿不到 GitHub 上的 $branch，原因在上面。" }
    git checkout -q -f -B $branch FETCH_HEAD
    if ($LASTEXITCODE) { $script:replaced = $true; throw "換不成 GitHub 上的版本，原因在上面。你的檔在備份裡：$saved" }
    $script:replaced = $true
    throw "沒有推上去。本機已經換成 GitHub 上 $branch 的版本，你原本的檔在備份裡：$saved"
}

function Push-Project {
    $branch = git symbolic-ref -q --short HEAD
    if ($LASTEXITCODE) { throw '這個專案現在不在任何一個分支上，先切到要推的分支。' }
    Write-Host "[Init] 目前分支 = $branch"
    Backup-Project
    git rev-parse -q --verify MERGE_HEAD | Out-Null
    if ($LASTEXITCODE -eq 0) { Restore-Remote '上次的合併還沒做完。' }
    Add-Gitkeep $project
    Save-Commit
    Write-Host '[Git] 拿 GitHub 上的新版本來合併...'
    git pull --no-rebase --no-edit origin $branch
    if ($LASTEXITCODE) {
        $both = @(git -c core.quotepath=false diff --name-only --diff-filter=U)
        if ($both.Count) { Restore-Remote ("這些檔你和 GitHub 上改到同一個地方：`n  " + ($both -join "`n  ")) }
        Restore-Remote 'git pull 失敗，原因在上面。'
    }
    git push origin $branch
    if ($LASTEXITCODE) { Restore-Remote 'git push 失敗，原因在上面。' }
    Write-Host "`n[成功] 推上去了。"
}

function Set-Skipped {
    while ($true) {
        $items = @(Get-Skipped)
        Write-Host "`n排除項目（備份時跳過）"
        for ($i = 0; $i -lt $items.Count; $i++) { Write-Host "  $($i + 1). $($items[$i])" }
        $text = Read-Host '加一項：打資料夾或檔名（例：/out/）；拿掉一項：打它的編號；直接按 Enter 回上一頁'
        if (-not $text) { return }
        $lines = @(if (Test-Path -LiteralPath $own) { [IO.File]::ReadAllLines($own) } else { '# 備份時跳過的東西，寫法跟 .gitignore 一樣' })
        if ($text -match '^\d+$') {
            if ([int]$text -lt 1 -or [int]$text -gt $items.Count) { Write-Host "沒有第 $text 項。"; continue }
            $lines = @($lines | Where-Object { $_ -cne $items[[int]$text - 1] })
        }
        else {
            $text = $text.Trim().Trim('"')
            if ("$text\".StartsWith("$project\", 'OrdinalIgnoreCase')) { $text = $text.Substring($project.Length) }
            $lines += $text.Replace('\', '/')
        }
        [IO.File]::WriteAllLines($own, [string[]]$lines, $utf8)
    }
}

function Set-Backup {
    while ($true) {
        $keep = Get-Setting 'keep' 15
        $folder = Get-Setting 'folder' (Split-Path $project)
        Write-Host "`n備份設定"
        Write-Host "  1. 保留份數：$keep"
        Write-Host "  2. 備份位置：$folder"
        Write-Host "  3. 排除項目：$(@(Get-Skipped).Count) 項"
        switch (Read-Host '打編號；直接按 Enter 回上一頁') {
            '1' {
                $text = Read-Host "要留幾份（現在 $keep 份；直接按 Enter 不改）"
                if ($text -match '^[1-9]\d{0,3}$') { git config --local gitpush.keep $text } elseif ($text) { Write-Host '要打 1 到 9999 的數字，沒有改。' }
            }
            '2' {
                $text = (Read-Host "備份要放在哪個資料夾裡（例：D:\Private_project）；會在裡面開 .project-backup（現在 $folder；直接按 Enter 不改）").Trim().Trim('"')
                if ($text -and [IO.Path]::IsPathRooted($text) -and (Test-Path -LiteralPath $text -PathType Container)) { git config --local gitpush.folder $text } elseif ($text) { Write-Host "找不到 $text 這個資料夾，沒有改。" }
            }
            '3' { Set-Skipped }
            '' { return }
        }
    }
}

$code = 1
$script:replaced = $false
try {
    git config --global --fixed-value --replace-all safe.directory $project $project
    while ($true) {
        Write-Host "`n$name"
        Write-Host '  1. 推送'
        Write-Host "  2. 備份設定（保留份數：$(Get-Setting 'keep' 15)）"
        $choice = Read-Host '打編號；直接按 Enter 離開'
        if ($choice -eq '2') { Set-Backup }
        if ($choice -eq '1') { Push-Project; $code = 0; cmd /c pause }
        if ($choice -eq '1' -or -not $choice) { break }
    }
}
catch {
    Write-Host "`n[停止] $($_.Exception.Message)"
    if (-not $replaced) { Write-Host '沒有推上去，本機的檔都還在，沒有被蓋掉。' }
    cmd /c pause
}
exit $code

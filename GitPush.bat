@echo off
chcp 65001 >nul
setlocal

:: ===================== 使用者可調整 =====================
:: 留幾份備份
set "MAX_BACKUPS=15"
:: 備份放哪裡（例：E:\backup）；空白就放在專案外面那一層的 .project-backup
set "BACKUP_ROOT="
:: 哪些不備份：寫在專案根目錄的 .backupignore，寫法跟 .gitignore 一樣；沒有這個檔就全部備份
:: =======================================================

set "self=%~f0"
powershell -NoProfile -ExecutionPolicy Bypass -Command "$s=[IO.File]::ReadAllText($env:self,[Text.Encoding]::UTF8); & ([scriptblock]::Create($s.Substring($s.LastIndexOf('#SCRIPT_BEGIN')+13)))" && exit /b 0 || exit /b 1

#SCRIPT_BEGIN
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$utf8 = New-Object Text.UTF8Encoding $false
$project = Split-Path $env:self
$name = Split-Path $project -Leaf
$store = if ($env:BACKUP_ROOT) { $env:BACKUP_ROOT } else { Join-Path (Split-Path $project) '.project-backup' }
$store = [IO.Path]::GetFullPath($store).TrimEnd('\')
$path = Join-Path $store ('{0}_backup_{1:yyyyMMddHHmmss}_{2}' -f $name, [DateTime]::Now, (Get-Random -Maximum 32768))
$part = "$path.part"
$skip = '.git', 'node_modules', '.vs', 'bin', 'obj', 'packages', '.project-backup'
Set-Location -LiteralPath $project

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

function Backup-Project {
    $mine = '^' + [regex]::Escape($name) + '_backup_\d{14}_\d+'
    $files = New-Object Collections.Generic.List[string]
    $sizes = New-Object Collections.Generic.List[long]
    $basic = [IO.Path]::GetTempFileName()
    $chosen = [IO.Path]::GetTempFileName()
    try {
        $own = "$project\.backupignore"
        $always = $skip | ForEach-Object { "$_/" }
        $lines = if (Test-Path -LiteralPath $own) { [IO.File]::ReadAllLines($own) } else { @() }
        [IO.File]::WriteAllLines($basic, [string[]]$always, $utf8)
        [IO.File]::WriteAllLines($chosen, [string[]](@($always) + $lines), $utf8)
        Write-Host '[備份] 列出要備份的檔...'
        Get-All '' $chosen
        $total = ($sizes | Measure-Object -Sum).Sum
        Write-Host ('[備份] 共 {0} 個檔，{1:N1} MB，放到 {2}' -f $files.Count, ($total / 1MB), $path)
        Write-Host '[備份] 最佔空間的資料夾：'
        foreach ($one in [Backup]::Largest($files.ToArray(), $sizes.ToArray(), 5)) { Write-Host ('  {0,9:N1} MB  {1}' -f ($one.Value / 1MB), $one.Key) }

        New-Item -ItemType Directory -Force $store | Out-Null
        # 上次抄到一半被關掉留下的
        Get-ChildItem -LiteralPath $store -Directory | Where-Object Name -match ($mine + '\.part$') | ForEach-Object { cmd /c rd /s /q "\\?\$($_.FullName)" }
        $free = [Backup]::Free($store)
        if ($total -ge $free) { throw ('硬碟放不下：要 {0:N1} GB，只剩 {1:N1} GB。把不用備份的寫進 .backupignore，或刪掉舊的備份。' -f ($total / 1GB), ($free / 1GB)) }
        # 備份放在專案裡時，git 不會收到它
        if ("$store\".StartsWith("$project\", 'OrdinalIgnoreCase')) { [IO.File]::WriteAllText("$store\.gitignore", "*`n") }

        New-Item -ItemType Directory $part | Out-Null
        $failed = [Backup]::Copy($project, $part, $files.ToArray())
        if ($failed.Count) { throw ("有 $($failed.Count) 個檔備份不了，先關掉正在用它的程式；不用備份的寫進 .backupignore：`n  " + (($failed | Select-Object -First 10) -join "`n  ")) }
        [IO.Directory]::Move($part, $path)
        Write-Host "[成功] 備份完成：$path"
    }
    finally {
        Remove-Item -LiteralPath $basic, $chosen -Force
        # 沒抄完的那一份不留
        if (Test-Path -LiteralPath $part) { cmd /c rd /s /q "\\?\$part" }
    }
    $old = Get-ChildItem -LiteralPath $store -Directory | Where-Object Name -match ($mine + '$') | Sort-Object Name -Descending | Select-Object -Skip ([int]$env:MAX_BACKUPS)
    foreach ($one in $old) {
        Write-Host "[清理] 刪除舊備份 $($one.Name)"
        cmd /c rd /s /q "\\?\$($one.FullName)"
    }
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

function Sync-Remote($branch) {
    Write-Host '[Git] 拿 GitHub 上的新版本來合併...'
    git config --global --fixed-value --replace-all safe.directory $project $project
    git pull --no-rebase --no-edit origin $branch
    if ($LASTEXITCODE) {
        $both = @(git -c core.quotepath=false diff --name-only --diff-filter=U)
        if (-not $both.Count) { throw 'git pull 失敗，原因在上面。' }
        git merge --abort
        throw ("這些檔你和 GitHub 上改到同一個地方，要先決定留哪一邊：`n  " + ($both -join "`n  "))
    }
    git push origin $branch
    if ($LASTEXITCODE) { throw 'git push 失敗，原因在上面。' }
}

$code = 0
try {
    $branch = git rev-parse --abbrev-ref HEAD
    if ($LASTEXITCODE) { throw '讀不到目前的分支，原因在上面。' }
    Write-Host "[Init] 目前分支 = $branch"
    git rev-parse -q --verify MERGE_HEAD | Out-Null
    if ($LASTEXITCODE -eq 0) { throw '上次的合併還沒做完，先處理完再推。' }
    Backup-Project
    Add-Gitkeep $project
    Save-Commit
    Sync-Remote $branch
    Write-Host "`n[成功] 所有流程完成！"
}
catch {
    Write-Host "`n[錯誤] $($_.Exception.Message)"
    Write-Host '[停止] 沒有推上去。電腦上的檔都還在，沒有被蓋掉。'
    $code = 1
}
cmd /c pause
exit $code

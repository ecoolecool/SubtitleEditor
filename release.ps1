# release.ps1 —— 更新版本号、重新编译、自动提交并推送到 GitHub
# 用法: .\release.ps1 -Version 1.0.1          （指定新版本号）
#       .\release.ps1                          （自动递增修订号 patch）
param(
    [string]$Version = "",
    [string]$Note = ""   # 可选的发布说明，会写进 GitHub Release 的标题/描述
)

$ErrorActionPreference = "Stop"
$dir = Split-Path -Parent $MyInvocation.MyCommand.Path
$csFile = Join-Path $dir "SubtitleEditor.cs"
$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$exe = Join-Path $dir "SubtitleEditor.exe"

# 1. 读取当前版本号
$content = Get-Content $csFile -Raw -Encoding UTF8
if ($content -notmatch 'public const string Version = "([^"]+)"') {
    Write-Host "错误：源码中找不到 Version 常量" -ForegroundColor Red
    exit 1
}
$old = $Matches[1]

# 2. 计算新版本号
if ($Version -eq "") {
    $parts = $old.Split('.')
    if ($parts.Length -ne 3) { Write-Host "错误：版本号格式应为 x.y.z，当前为 $old" -ForegroundColor Red; exit 1 }
    $Version = "$($parts[0]).$($parts[1]).$([int]$parts[2] + 1)"
}
if ($Version -notmatch '^\d+\.\d+\.\d+$') {
    Write-Host "错误：版本号格式应为 x.y.z（如 1.2.3）" -ForegroundColor Red
    exit 1
}
if ($Version -eq $old) {
    Write-Host "版本号未变化（仍为 $old），无需发布" -ForegroundColor Yellow
    exit 0
}
Write-Host "版本号: $old -> $Version"

# 3. 更新源码中的版本号
$newContent = $content -replace 'public const string Version = "[^"]+"', "public const string Version = `"$Version`""
[System.IO.File]::WriteAllText($csFile, $newContent, (New-Object System.Text.UTF8Encoding($false)))

# 4. 重新编译
& $csc /nologo /target:winexe /out:$exe /reference:System.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll $csFile
if ($LASTEXITCODE -ne 0) {
    Write-Host "编译失败，已回滚版本号" -ForegroundColor Red
    [System.IO.File]::WriteAllText($csFile, $content, (New-Object System.Text.UTF8Encoding($false)))
    exit 1
}
Write-Host "编译成功" -ForegroundColor Green

# 4.5 生成绿色便携压缩包（exe + README，解压即用）
$dist = Join-Path $dir "dist"
New-Item -ItemType Directory -Force -Path $dist | Out-Null
$zip = Join-Path $dist "SubtitleEditor-v$Version-portable.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
$stage = Join-Path $env:TEMP ("SubtitleEditor-v$Version-pkg")
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory -Force -Path $stage | Out-Null
Copy-Item $exe $stage
Copy-Item (Join-Path $dir "README.md") $stage
Compress-Archive -Path (Join-Path $stage "*") -DestinationPath $zip
Remove-Item $stage -Recurse -Force
Write-Host "便携包已生成: $zip" -ForegroundColor Green

# 5. 提交并推送
Set-Location $dir
$ErrorActionPreference = "Continue"  # git 的进度信息走 stderr，避免被当成异常中断
git add -A
git commit -m "release: v$Version" | Out-Null
git tag "v$Version" 2>$null
git push origin main 2>$null
if ($LASTEXITCODE -ne 0) {
    Write-Host "推送失败，请检查网络或凭据" -ForegroundColor Red
    exit 1
}
git push origin "v$Version" 2>$null | Out-Null

# 6. 创建 GitHub Release 并上传便携 zip 附件（UTF-8 发送避免中文乱码；失败仅提示，不影响 tag）
try {
    $credLines = "protocol=https`nhost=github.com`n" | git credential fill 2>$null
    $tok = ($credLines | Where-Object { $_ -like "password=*" }) -replace "password=", ""
    if (-not $tok) {
        Write-Host "未取得 GitHub 凭据，跳过 Release 创建（tag 已推送）" -ForegroundColor Yellow
    }
    else {
        $h = @{ Authorization = "Bearer $tok"; Accept = "application/vnd.github+json"; "User-Agent" = "subtitle-editor-release" }
        $title = "v$Version"
        if ($Note -ne "") { $title += " " + $Note }
        $body = "绿色便携包见附件（exe + README），解压即用。"
        if ($Note -ne "") { $body = $Note + "`r`n`r`n" + $body }
        $payload = @{ tag_name = "v$Version"; name = $title; body = $body } | ConvertTo-Json
        $pf = Join-Path $env:TEMP "ghrel-$Version.json"
        [System.IO.File]::WriteAllText($pf, $payload, (New-Object System.Text.UTF8Encoding($false)))
        $rel = Invoke-RestMethod -Uri "https://api.github.com/repos/ecoolecool/SubtitleEditor/releases" -Method Post -Headers $h -InFile $pf -ContentType "application/json; charset=utf-8"
        Remove-Item $pf -Force
        if (Test-Path $zip) {
            $ha = @{ Authorization = "Bearer $tok"; "User-Agent" = "subtitle-editor-release" }
            Invoke-RestMethod -Uri "https://uploads.github.com/repos/ecoolecool/SubtitleEditor/releases/$($rel.id)/assets?name=SubtitleEditor-v$Version-portable.zip" -Method Post -Headers $ha -InFile $zip -ContentType "application/octet-stream" | Out-Null
        }
        Write-Host "GitHub Release 已创建: $title" -ForegroundColor Green
    }
}
catch {
    Write-Host "GitHub Release 创建失败（不影响 tag/推送）: $_" -ForegroundColor Yellow
}
Write-Host "已发布 v$Version 并同步到 GitHub: https://github.com/ecoolecool/SubtitleEditor" -ForegroundColor Green
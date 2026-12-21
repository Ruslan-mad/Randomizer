# Соберите кандидата, проверьте его отдельную копию, затем упакуйте без пересборки.
# .\scripts\Portable.ps1 -Step Build
# .\scripts\Portable.ps1 -Step Archive
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('Build', 'Archive', 'Verify')][string]$Step,
    [string]$OutputRoot = 'release',
    [string]$GitHubRepository = '',
    [string]$Tag
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'src/App/Randomizer.csproj'
$version = ([xml](Get-Content -LiteralPath $project -Raw -Encoding UTF8)).SelectSingleNode('/Project/PropertyGroup/Version').InnerText
if ($version -cnotmatch '\A(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\z') {
    throw 'В Randomizer.csproj укажите стабильную версию X.Y.Z.'
}
if ($PSBoundParameters.ContainsKey('Tag') -and $Tag -cne "v$version") {
    throw "Тег должен совпадать с версией проекта v$version."
}
if ($GitHubRepository -and $GitHubRepository -notmatch '\A[a-z0-9-]+/[a-z0-9_.-]+\z') {
    throw 'Укажите репозиторий в формате owner/repo.'
}
$name = "Randomizer-$version-win-x64"
if (-not [IO.Path]::IsPathRooted($OutputRoot)) { $OutputRoot = Join-Path $root $OutputRoot }
$OutputRoot = [IO.Path]::GetFullPath($OutputRoot)
$folder = Join-Path $OutputRoot $name
$archive = "$folder.zip"
$checks = Join-Path $root "artifacts/$name.checks.json"
$files = @('Randomizer.exe', 'Инструкция.txt', 'Лицензии.txt')
$utf8 = [Text.UTF8Encoding]::new($true)

function Test-PortableVersion([string]$Path) {
    $info = [Diagnostics.FileVersionInfo]::GetVersionInfo($Path)
    if (($info.ProductVersion -split '\+', 2)[0] -cne $version -or
        "$($info.FileMajorPart).$($info.FileMinorPart).$($info.FileBuildPart)" -cne $version) {
        throw "Версия EXE должна быть $version."
    }
}

function Get-PortableChecks {
    $items = @(Get-ChildItem -LiteralPath $folder -Force)
    if ($items.Count -ne $files.Count) { throw 'Проверяемая папка должна содержать только EXE, инструкцию и лицензии. Упаковка отменена.' }
    $result = [ordered]@{}
    foreach ($item in $items) {
        if ($item.PSIsContainer -or $item.Name -cnotin $files -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "В папке обнаружен посторонний файл или ссылка $($item.Name)."
        }
        $result[$item.Name] = (Get-FileHash -LiteralPath $item.FullName -Algorithm SHA256).Hash
    }
    return $result
}

function Get-PortableNotices {
    $assetsFile = Join-Path $root 'src/App/obj/project.assets.json'
    $assets = Get-Content -LiteralPath $assetsFile -Encoding UTF8 -Raw | ConvertFrom-Json
    $depsFile = Join-Path $root 'src/App/bin/Release/net10.0-windows/win-x64/Randomizer.deps.json'
    $deps = Get-Content -LiteralPath $depsFile -Encoding UTF8 -Raw | ConvertFrom-Json
    $packages = @{}
    $index = @()
    foreach ($entry in $deps.libraries.PSObject.Properties) {
        if ($entry.Value.type -notin 'runtimepack', 'package') { continue }
        $id, $number = ($entry.Name -replace '^runtimepack\.', '') -split '/'
        $relative = "$id/$number".ToLowerInvariant()
        $location = $null
        foreach ($cache in $assets.packageFolders.PSObject.Properties.Name) {
            $candidate = Join-Path $cache $relative
            if (Test-Path -LiteralPath $candidate -PathType Container) { $location = $candidate; break }
        }
        if (!$location) { throw "Отсутствует пакет $relative." }
        $packages[$id] = $location
        $metaFile = Get-ChildItem -LiteralPath $location -Filter '*.nuspec' | Select-Object -First 1
        $meta = ([xml](Get-Content -LiteralPath $metaFile.FullName -Encoding UTF8 -Raw)).package.metadata
        $copyright = $meta.SelectSingleNode('*[local-name()="copyright"]')
        $line = "$id $number"
        if ($copyright) { $line += "   $($copyright.InnerText)" }
        $index += $line
    }
    $runtime = $packages['Microsoft.NETCore.App.Runtime.win-x64']
    $desktop = $packages['Microsoft.WindowsDesktop.App.Runtime.win-x64']
    $mit = [IO.File]::ReadAllText((Join-Path $runtime 'LICENSE.TXT'))
    $provider = $mit.Replace('Copyright (c) .NET Foundation and Contributors', 'Copyright (c) Microsoft Corporation')
    return @(
        "Рандомайзер $version. Сторонние компоненты"
        ($index -join [Environment]::NewLine)
        'Microsoft.NETCore.App'
        $mit
        'Microsoft.WindowsDesktop.App'
        [IO.File]::ReadAllText((Join-Path $desktop 'LICENSE'))
        'Microsoft.Data.Sqlite.Core'
        $provider
        'SQLite'
        [IO.File]::ReadAllText((Join-Path $packages['SQLite'] 'LICENSE.txt'))
        'SQLitePCLRaw (core, bundle_e_sqlite3, config.e_sqlite3, provider.e_sqlite3)'
        [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'Apache-2.0.txt'))
        '.NET Third Party Notices'
        [IO.File]::ReadAllText((Join-Path $runtime 'THIRD-PARTY-NOTICES.TXT'))
    ) -join ([Environment]::NewLine * 2)
}

if ($Step -eq 'Build') {
    foreach ($path in @($folder, $archive, "$archive.sha256")) {
        if (Test-Path -LiteralPath $path) { throw "Путь уже занят. Выберите новую папку или версию. $path" }
    }
    [IO.Directory]::CreateDirectory((Split-Path -Parent $checks)) | Out-Null
    [IO.Directory]::CreateDirectory($OutputRoot) | Out-Null
    $stage = Join-Path $root "artifacts/publish-$([guid]::NewGuid().ToString('N'))"
    [IO.Directory]::CreateDirectory($stage) | Out-Null
    $metadata = @()
    if ($PSBoundParameters.ContainsKey('GitHubRepository')) { $metadata += "-p:GitHubRepository=$GitHubRepository" }
    # Формируем ведомость зависимостей Release даже при сборке из чистой копии.
    & dotnet build $project -c Release -r win-x64 --self-contained true @metadata
    if ($LASTEXITCODE -ne 0) { throw "Сборка завершилась с кодом $LASTEXITCODE." }
    & dotnet publish $project -c Release -r win-x64 --self-contained true -o $stage `
        @metadata -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:EnableCompressionInSingleFile=true -p:DebugType=None -p:DebugSymbols=false
    if ($LASTEXITCODE -ne 0) { throw "Сборка завершилась с кодом $LASTEXITCODE." }
    $exe = Get-Item -LiteralPath (Join-Path $stage 'Randomizer.exe')
    if (@(Get-ChildItem -LiteralPath $stage -Force).Count -ne 1) {
        throw 'Ожидался один EXE с номером версии проекта.'
    }
    Test-PortableVersion $exe.FullName
    $notices = Get-PortableNotices
    New-Item -Path $folder -ItemType Directory | Out-Null
    Copy-Item -LiteralPath $exe.FullName -Destination $folder
    [IO.File]::WriteAllText((Join-Path $folder $files[1]), [IO.File]::ReadAllText((Join-Path $PSScriptRoot $files[1])), $utf8)
    [IO.File]::WriteAllText((Join-Path $folder $files[2]), $notices, $utf8)
    $snapshot = [ordered]@{ folder = $folder; hashes = Get-PortableChecks }
    [IO.File]::WriteAllText($checks, ($snapshot | ConvertTo-Json), $utf8)
    Write-Output "Собран кандидат $folder"
    Write-Output "Проверьте отдельную копию папки. Для упаковки запустите этот скрипт с параметром -Step Archive."
    return
}

Add-Type -AssemblyName System.IO.Compression.FileSystem
if ($Step -eq 'Verify') {
    $checksum = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash.ToLowerInvariant()
    if ((Get-Item -LiteralPath "$archive.sha256").Length -gt 512 -or
        [IO.File]::ReadAllText("$archive.sha256").TrimEnd("`r", "`n") -cne "$checksum  $name.zip") {
        throw 'Неверная контрольная сумма или имя архива.'
    }
    $zip = [IO.Compression.ZipFile]::OpenRead($archive)
    try {
        if ($zip.Entries.Count -ne $files.Count) { throw 'Неожиданный состав ZIP.' }
        foreach ($file in $files) {
            $entry = $zip.GetEntry("$name/$file")
            $limit = if ($file -eq 'Randomizer.exe') { 256MB } else { 8MB }
            if (!$entry -or $entry.Length -le 0 -or $entry.Length -gt $limit -or
                ($entry.ExternalAttributes -band 0x410) -or (($entry.ExternalAttributes -shr 16) -band 0xF000) -notin 0, 0x8000) {
                throw "Недопустимая запись в ZIP. $file"
            }
        }
        $temp = Join-Path ([IO.Path]::GetTempPath()) "randomizer-$([guid]::NewGuid().ToString('N')).exe"
        try {
            [IO.Compression.ZipFileExtensions]::ExtractToFile($zip.GetEntry("$name/Randomizer.exe"), $temp)
            Test-PortableVersion $temp
        }
        finally { [IO.File]::Delete($temp) }
    }
    finally { $zip.Dispose() }
    Write-Output "Состав, версия и SHA-256 подтверждены. $name.zip"
    return
}

if ((Test-Path -LiteralPath $archive) -or (Test-Path -LiteralPath "$archive.sha256")) {
    throw 'Архив с такой версией уже существует.'
}
$snapshot = Get-Content -LiteralPath $checks -Encoding UTF8 -Raw | ConvertFrom-Json
if ($snapshot.folder -ne $folder) { throw 'Не найдена ведомость сборки для указанной папки.' }
$hashes = Get-PortableChecks
foreach ($file in $files) {
    if ($hashes[$file] -ne $snapshot.hashes.$file) { throw "Файл изменился после сборки. $file" }
}

$stream = [IO.File]::Open($archive, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write)
try {
    $zip = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Create, $true, [Text.Encoding]::UTF8)
    try {
        foreach ($file in $files) {
            [IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
                $zip, (Join-Path $folder $file), "$name/$file", [IO.Compression.CompressionLevel]::Fastest) | Out-Null
        }
    }
    finally { $zip.Dispose() }
}
finally { $stream.Dispose() }

$zip = [IO.Compression.ZipFile]::OpenRead($archive)
try {
    if ($zip.Entries.Count -ne $files.Count) { throw 'Неожиданный состав ZIP.' }
    foreach ($file in $files) {
        $entry = $zip.GetEntry("$name/$file")
        if (!$entry) { throw "В архиве отсутствует $file." }
        $inputStream = $entry.Open()
        try {
            if ((Get-FileHash -InputStream $inputStream -Algorithm SHA256).Hash -ne $hashes[$file]) {
                throw "Контрольная сумма $file в ZIP не совпадает с проверенной сборкой."
            }
        }
        finally { $inputStream.Dispose() }
    }
}
finally { $zip.Dispose() }
$checksum = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash.ToLowerInvariant()
[IO.File]::WriteAllText("$archive.sha256", "$checksum  $name.zip" + [Environment]::NewLine, [Text.Encoding]::ASCII)
Write-Output "Проверен архив $archive"
Write-Output "SHA-256  $checksum"

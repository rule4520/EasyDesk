param([string]$ConfigFile)
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot
if (!(Test-Path -LiteralPath '.tools\instance\host.id')) {
    $setup = @('restore','admin/EasyDesk.Provision.csproj')
    if ($ConfigFile) { $setup += @('--configfile',$ConfigFile) }
    & dotnet @setup
    if ($LASTEXITCODE -ne 0) { throw 'Host setup restore failed.' }
    & dotnet run --project admin/EasyDesk.Provision.csproj --no-restore -c Release
    if ($LASTEXITCODE -ne 0) { throw 'Host identity setup failed.' }
}
$destination = Join-Path $PSScriptRoot 'dist\windows'
$restore = @('restore','src/EasyDesk.csproj','-r','win-x64','-p:PublishSingleFile=true','-p:SelfContained=true')
if ($ConfigFile) { $restore += @('--configfile', $ConfigFile) }
& dotnet @restore
if ($LASTEXITCODE -ne 0) { throw 'NuGet restore failed.' }
$notices = Join-Path $destination '许可声明'
New-Item -Path $notices -ItemType Directory -Force | Out-Null
$assets = Get-Content -Raw src/obj/project.assets.json | ConvertFrom-Json
$cache = ($assets.packageFolders.PSObject.Properties.Name | Select-Object -First 1)
$packages = @($assets.libraries.PSObject.Properties.Name | Where-Object { $_ -match '^Microsoft\.Web\.WebView2/' })
foreach ($framework in $assets.project.frameworks.PSObject.Properties.Value) {
    foreach ($runtime in $framework.downloadDependencies) {
        if ($runtime.name -match '\.App\.Runtime\.win-x64$') {
            $version = $runtime.version.TrimStart('[').Split(',')[0]
            $packages += "$($runtime.name)/$version"
        }
    }
}
foreach ($package in $packages) {
    $path = Join-Path $cache $package.ToLowerInvariant()
    $prefix = $package.Replace('/','-')
    Get-ChildItem -LiteralPath $path -File | Where-Object { $_.Name -match '^(LICENSE(\.txt)?|NOTICE\.txt|THIRD-PARTY-NOTICES\.txt)$' } | ForEach-Object {
        $target = "$prefix-$($_.BaseName).txt"
        Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $notices $target)
    }
}
Copy-Item -LiteralPath 'src\linked\peerjs-license.txt' -Destination $notices
dotnet publish src/EasyDesk.csproj -c Release --no-restore -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:CopyDocumentationFilesFromPackages=false -o $destination
if ($LASTEXITCODE -ne 0) { throw 'Publishing failed.' }
$pair = Join-Path $PSScriptRoot 'dist\双端版'
New-Item -Path $pair -ItemType Directory -Force | Out-Null
Copy-Item -LiteralPath 'LICENSE','THIRD_PARTY_NOTICES.md' -Destination $destination
Copy-Item -LiteralPath 'LICENSE','THIRD_PARTY_NOTICES.md','src\linked\peerjs-license.txt' -Destination $pair
Copy-Item -LiteralPath (Join-Path $destination 'EasyDesk.exe') -Destination (Join-Path $pair '轻连远程.exe')
if (Test-Path -LiteralPath '使用说明.html') {
    Copy-Item -LiteralPath '使用说明.html' -Destination $destination
    Copy-Item -LiteralPath '使用说明.html' -Destination $pair
}
Get-FileHash -LiteralPath (Join-Path $destination 'EasyDesk.exe') -Algorithm SHA256 | Format-List

param([string]$Lab,[string]$Platform,[string]$BuildTools,[string]$JavaHome=$env:JAVA_HOME)
$ErrorActionPreference='Stop'
$base=(Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
Set-Location -LiteralPath $PSScriptRoot
$sdk=if ($env:ANDROID_HOME) { $env:ANDROID_HOME } else { $env:ANDROID_SDK_ROOT }
if (!$Platform) { $Platform="$sdk\platforms\android-36" }
if (!$BuildTools) { $BuildTools="$sdk\build-tools\36.0.0" }
if (!$JavaHome) { throw 'Set JAVA_HOME or use -JavaHome.' }
foreach($required in @("$JavaHome\bin\javac.exe","$Platform\android.jar","$BuildTools\aapt2.exe","$BuildTools\lib\d8.jar")) {
    if (!(Test-Path -LiteralPath $required)) {throw "Missing Android build dependency: $required"}
}
$android="$Platform\android.jar"
$java="$JavaHome\bin\java.exe"
$deviceFile="$base\.tools\instance\host.id"
if (!$Lab -and !(Test-Path -LiteralPath $deviceFile)) { throw "Host verification key not provisioned" }
$dest="$base\dist\轻连远程-安卓版.apk"
$build="$base\.tools\android\out-$([guid]::NewGuid().ToString('N'))"
$assets="$build\assets"
$keys="$base\.tools\android-signing"
New-Item -ItemType Directory -Force -Path "$build\classes","$build\dex",$assets,$keys,"$base\dist" | Out-Null
function Invoke-AndroidTool {
    param([string]$CommandPath,[string[]]$Arguments)
    & $CommandPath @Arguments
    if ($LASTEXITCODE -ne 0){throw "Tool failed: $CommandPath"}
}
Copy-Item "$base\src\web\*" -Destination $assets
Copy-Item -LiteralPath "$base\LICENSE","$base\THIRD_PARTY_NOTICES.md" -Destination $assets
Copy-Item "$PSScriptRoot\controls\*" -Destination $assets
Copy-Item "$base\src\linked\*" -Destination $assets -Exclude 'host.*'
if($Lab){
    $info=Get-Content -Raw (Join-Path $Lab 'device.json') | ConvertFrom-Json
    if ($info.pin -notmatch '^[a-zA-Z0-9_-]{43}$') {throw "Invalid test host"}
    [IO.File]::WriteAllText("$assets\host.id",$info.pin)
    $dest=Join-Path $Lab "test.apk"
} else {
    Copy-Item -LiteralPath $deviceFile -Destination "$assets\host.id"
}
$html=(Get-Content "$assets\index.html" -Raw).Replace('<script defer src="/client.js"></script>', '<link rel="stylesheet" href="/link.css"><link rel="stylesheet" href="/touch.css"><script defer src="/peerjs.min.js"></script><script defer src="/rtc.js"></script><script defer src="/link.js"></script><script defer src="/client.js"></script><script defer src="/touch.js"></script>')
[IO.File]::WriteAllText("$assets\index.html",$html,[Text.UTF8Encoding]::new($false))
Invoke-AndroidTool "$BuildTools\aapt2.exe" @("compile","--dir","res","-o","$build\resources.zip")
Invoke-AndroidTool "$BuildTools\aapt2.exe" @("link","-I",$android,"--manifest","AndroidManifest.xml","-A",$assets,"-o","$build\unsigned.apk","$build\resources.zip")
Invoke-AndroidTool "$JavaHome\bin\javac.exe" @("-encoding","UTF-8","--release","11","-cp",$android,"-d","$build\classes","src\MainActivity.java","src\DeviceLogin.java")
Invoke-AndroidTool "$JavaHome\bin\jar.exe" @("--create","--file","$build\app.jar","-C","$build\classes",".")
Invoke-AndroidTool $java @("-cp","$BuildTools\lib\d8.jar","com.android.tools.r8.D8","--release","--lib",$android,"--min-api","26","--output","$build\dex","$build\app.jar")
$archive=[IO.Compression.ZipFile]::Open("$build\unsigned.apk",[IO.Compression.ZipArchiveMode]::Update)
try { [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive,"$build\dex\classes.dex","classes.dex")|Out-Null } finally {$archive.Dispose()}
Invoke-AndroidTool "$BuildTools\zipalign.exe" @("-p","-f","4","$build\unsigned.apk","$build\aligned.apk")
$keyfile="$keys\qinglian.p12"
$sealed="$keys\password.dpapi"
Add-Type -AssemblyName System.Security.Cryptography.ProtectedData
if (!(Test-Path -LiteralPath $sealed) -and !(Test-Path -LiteralPath $keyfile)){
    $random=[Security.Cryptography.RandomNumberGenerator]::GetBytes(32)
    [IO.File]::WriteAllBytes($sealed,[Security.Cryptography.ProtectedData]::Protect($random,$null,[Security.Cryptography.DataProtectionScope]::CurrentUser))
}
try {
    $env:QINGLIAN_ANDROID_KEY=[Convert]::ToHexString([Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes($sealed),$null,[Security.Cryptography.DataProtectionScope]::CurrentUser))
    if (!(Test-Path -LiteralPath $keyfile)) {
        Invoke-AndroidTool "$JavaHome\bin\keytool.exe" @("-genkeypair","-noprompt","-alias","qinglian","-keystore",$keyfile,"-storepass:env","QINGLIAN_ANDROID_KEY","-storetype","PKCS12","-keyalg","RSA","-keysize","3072","-sigalg","SHA256withRSA","-validity","10000","-dname","CN=QingLian EasyDesk")
    }
    Invoke-AndroidTool $java @("-jar","$BuildTools\lib\apksigner.jar","sign","--ks",$keyfile,"--ks-key-alias","qinglian","--ks-pass","env:QINGLIAN_ANDROID_KEY","--v4-signing-enabled","false","--out",$dest,"$build\aligned.apk")
} finally { $env:QINGLIAN_ANDROID_KEY=$null }
Invoke-AndroidTool $java @("-jar","$BuildTools\lib\apksigner.jar","verify","--verbose","--print-certs",$dest)
Invoke-AndroidTool "$BuildTools\zipalign.exe" @("-c","4",$dest)
New-Item -ItemType Directory -Force -Path "$base\dist\双端版" | Out-Null
if (!$Lab) { Copy-Item -LiteralPath $dest -Destination "$base\dist\双端版\轻连远程.apk" }
Get-Item -LiteralPath $dest | Format-List Name,Length
Set-Location -LiteralPath $base

param(
    [Parameter(Mandatory=$true)][string]$BuildDirectory,
    [Parameter(Mandatory=$true)][string]$KeyDirectory,
    [string]$Sdk = $env:ANDROID_HOME,
    [string]$Jdk = $env:JAVA_HOME,
    [string]$BuildTools = "36.1.0"
)
$ErrorActionPreference = 'Stop'
if (!$Sdk -or !$Jdk) { throw 'Set ANDROID_HOME and JAVA_HOME or supply Sdk and Jdk.' }
$tools = Join-Path $Sdk "build-tools/$BuildTools"
$platform = Join-Path $Sdk 'platforms/android-36/android.jar'
$java = Join-Path $Jdk 'bin/java.exe'
function Invoke-CheckedProgram([string]$CommandPath, [string[]]$Arguments) {
    & $CommandPath @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$CommandPath failed with exit code $LASTEXITCODE" }
}
$build = (New-Item -ItemType Directory -Force -Path $BuildDirectory).FullName
$keyDir = (New-Item -ItemType Directory -Force -Path $KeyDirectory).FullName
$stage = (New-Item -ItemType Directory -Path (Join-Path $build ([Guid]::NewGuid().ToString('N')))).FullName
$classes = (New-Item -ItemType Directory -Path "$stage/classes").FullName
$dex = (New-Item -ItemType Directory -Path "$stage/dex").FullName
$generated = (New-Item -ItemType Directory -Path "$stage/generated").FullName
$key = Join-Path $keyDir 'PhoneGallery.p12'
$secret = Join-Path $keyDir 'PhoneGallery.dpapi'
$apk = Join-Path $build 'PhoneGallery.apk'
Invoke-CheckedProgram "$tools/aapt2.exe" @('compile','--dir',"$PSScriptRoot/res",'-o',"$stage/res.zip")
Invoke-CheckedProgram "$tools/aapt2.exe" @('link','-o',"$stage/package.apk",'-I',$platform,'--manifest',"$PSScriptRoot/AndroidManifest.xml",'--java',$generated,'-R',"$stage/res.zip",'--auto-add-overlay')
$sources = @(Get-ChildItem -LiteralPath "$PSScriptRoot/src",$generated -Filter '*.java' -Recurse | ForEach-Object { $_.FullName })
Invoke-CheckedProgram "$Jdk/bin/javac.exe" (@('-encoding','UTF-8','-source','8','-target','8','-Xlint:-options','-bootclasspath',"$platform;$tools/core-lambda-stubs.jar",'-d',$classes) + $sources)
Invoke-CheckedProgram "$Jdk/bin/jar.exe" @("-J-Djava.io.tmpdir=$stage",'cf',"$stage/code.jar",'-C',$classes,'.')
Invoke-CheckedProgram $java @('-cp',"$tools/lib/d8.jar",'com.android.tools.r8.D8','--release','--min-api','29','--lib',$platform,'--output',$dex,"$stage/code.jar")
Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = [System.IO.Compression.ZipFile]::Open("$stage/package.apk", [System.IO.Compression.ZipArchiveMode]::Update)
try {
    [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive,"$dex/classes.dex",'classes.dex',[System.IO.Compression.CompressionLevel]::NoCompression) | Out-Null
} finally { $archive.Dispose() }
Invoke-CheckedProgram "$tools/zipalign.exe" @('4',"$stage/package.apk","$stage/aligned.apk")
if (!(Test-Path -LiteralPath $key) -and !(Test-Path -LiteralPath $secret)) {
    $random = [byte[]]::new(32)
    $generator = [Security.Cryptography.RandomNumberGenerator]::Create()
    try { $generator.GetBytes($random) } finally { $generator.Dispose() }
    ConvertTo-SecureString ([Convert]::ToBase64String($random)) -AsPlainText -Force | ConvertFrom-SecureString | Set-Content -Encoding ascii -LiteralPath $secret
}
$secure = Get-Content -LiteralPath $secret | ConvertTo-SecureString
$env:PHONE_GALLERY_STORE_PASS = [System.Net.NetworkCredential]::new('',$secure).Password
try {
    if (!(Test-Path -LiteralPath $key)) {
        Invoke-CheckedProgram "$Jdk/bin/keytool.exe" @('-genkeypair','-noprompt','-keystore',$key,'-storetype','PKCS12','-alias','phonegallery','-keyalg','RSA','-keysize','3072','-validity','10000','-dname','CN=Phone Gallery Local','-storepass:env','PHONE_GALLERY_STORE_PASS')
    }
    Invoke-CheckedProgram $java @('-jar',"$tools/lib/apksigner.jar",'sign','--ks',$key,'--ks-pass','env:PHONE_GALLERY_STORE_PASS','--v4-signing-enabled','false','--out',$apk,"$stage/aligned.apk")
    Invoke-CheckedProgram $java @('-jar',"$tools/lib/apksigner.jar",'verify','--verbose','--print-certs',$apk)
} finally { $env:PHONE_GALLERY_STORE_PASS=$null }
Write-Output "APK: $apk"

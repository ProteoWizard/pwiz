<#
.SYNOPSIS
    Builds SkylineAlgorithms.jar: the Java binding for SkylineAlgorithmsNative together with the
    Windows and Linux native libraries.

.DESCRIPTION
    Native AOT builds each library on its own operating system, so publish the .dll on Windows
    and the .so on Linux with Publish-SkylineAlgorithmsNative.ps1 first, then run this with both.

    The jar holds org.proteowizard.skyline.algorithms.SkylineAlgorithms (java/src) and the
    libraries at the paths JNA loads them from on the class path:
        win32-x86-64/SkylineAlgorithmsNative.dll
        linux-x86-64/libSkylineAlgorithmsNative.so
    Callers need JNA 5 on the class path. This needs a JDK (javac, jar) on PATH; it downloads
    the JNA jar it compiles against from Maven Central unless given -JnaJar.

.PARAMETER WindowsLibrary
    SkylineAlgorithmsNative.dll published for win-x64.

.PARAMETER LinuxLibrary
    SkylineAlgorithmsNative.so published for linux-x64.

.PARAMETER OutputPath
    The jar to write. Defaults to bin/java/SkylineAlgorithms.jar next to this script.

.PARAMETER JnaJar
    The JNA jar to compile against, instead of downloading it.

.EXAMPLE
    pwsh -File Publish-SkylineAlgorithmsJar.ps1 -WindowsLibrary win/SkylineAlgorithmsNative.dll -LinuxLibrary linux/SkylineAlgorithmsNative.so
#>
param(
    [Parameter(Mandatory)]
    [string]$WindowsLibrary,
    [Parameter(Mandatory)]
    [string]$LinuxLibrary,
    [string]$OutputPath,
    [string]$JnaJar
)

$ErrorActionPreference = 'Stop'

# The JNA version compiled against: the API the binding uses is in every JNA 5
$jnaVersion = '5.18.1'
$jnaSha256 = '260C4B1E22B1DB9E110EE441C4F13CE115F841FA48C41D78750986214B395557'
# The oldest Java the classes run on
$javaRelease = '17'

foreach ($library in $WindowsLibrary, $LinuxLibrary) {
    if (-not (Test-Path $library -PathType Leaf)) {
        throw "Native library not found: $library"
    }
}
if (-not $OutputPath) {
    $OutputPath = Join-Path $PSScriptRoot 'bin/java/SkylineAlgorithms.jar'
}
$OutputPath = [System.IO.Path]::GetFullPath($OutputPath)

$work = Join-Path $PSScriptRoot 'obj/java'
if (-not $JnaJar) {
    $JnaJar = Join-Path $work "jna-$jnaVersion.jar"
    if (-not (Test-Path $JnaJar)) {
        New-Item -ItemType Directory -Force $work | Out-Null
        $url = "https://repo1.maven.org/maven2/net/java/dev/jna/jna/$jnaVersion/jna-$jnaVersion.jar"
        Invoke-WebRequest $url -OutFile "$JnaJar.download"
        $hash = (Get-FileHash "$JnaJar.download" -Algorithm SHA256).Hash
        if ($hash -ne $jnaSha256) {
            Remove-Item "$JnaJar.download"
            throw "Unexpected SHA-256 $hash for $url"
        }
        Move-Item "$JnaJar.download" $JnaJar
    }
}

$staging = Join-Path $work 'jar'
if (Test-Path $staging) {
    Remove-Item -Recurse -Force $staging
}
New-Item -ItemType Directory -Force $staging | Out-Null

$sources = @(Get-ChildItem (Join-Path $PSScriptRoot 'java/src') -Recurse -Filter *.java | ForEach-Object FullName)
& javac --release $javaRelease '-Xlint:all' -Werror -encoding UTF-8 -cp $JnaJar -d $staging $sources
if ($LASTEXITCODE -ne 0) {
    throw "javac failed with exit code $LASTEXITCODE"
}

New-Item -ItemType Directory -Force (Join-Path $staging 'win32-x86-64'), (Join-Path $staging 'linux-x86-64') | Out-Null
Copy-Item $WindowsLibrary (Join-Path $staging 'win32-x86-64/SkylineAlgorithmsNative.dll')
Copy-Item $LinuxLibrary (Join-Path $staging 'linux-x86-64/libSkylineAlgorithmsNative.so')

New-Item -ItemType Directory -Force (Split-Path $OutputPath) | Out-Null
if (Test-Path $OutputPath) {
    Remove-Item $OutputPath
}
& jar --create --file $OutputPath -C $staging .
if ($LASTEXITCODE -ne 0) {
    throw "jar failed with exit code $LASTEXITCODE"
}
'{0,12:N0}  {1}' -f (Get-Item $OutputPath).Length, $OutputPath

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

.PARAMETER RepositoryDirectory
    Also adds the jar to a Maven repository in this directory, as org.proteowizard:SkylineAlgorithms:<Version>
    with its POM, checksums and maven-metadata.xml, for copying to a web server as it is. A version
    already in the repository is not replaced: Maven tools cache a version forever.

.PARAMETER Version
    The version to publish to the repository.

.EXAMPLE
    pwsh -File Publish-SkylineAlgorithmsJar.ps1 -WindowsLibrary win/SkylineAlgorithmsNative.dll -LinuxLibrary linux/SkylineAlgorithmsNative.so

.EXAMPLE
    pwsh -File Publish-SkylineAlgorithmsJar.ps1 -WindowsLibrary win/SkylineAlgorithmsNative.dll -LinuxLibrary linux/SkylineAlgorithmsNative.so -RepositoryDirectory maven -Version 0.1.0
#>
param(
    [Parameter(Mandatory)]
    [string]$WindowsLibrary,
    [Parameter(Mandatory)]
    [string]$LinuxLibrary,
    [string]$OutputPath,
    [string]$JnaJar,
    [string]$RepositoryDirectory,
    [string]$Version
)

$ErrorActionPreference = 'Stop'

# java/pom.xml (the IDE project) says which JNA to compile against and the oldest Java the classes run on
$pomProperties = ([xml](Get-Content (Join-Path $PSScriptRoot 'java/pom.xml') -Raw)).project.properties
$jnaVersion = $pomProperties.'jna.version'
$javaRelease = $pomProperties.'maven.compiler.release'
# Checked when the JNA jar is downloaded; change it with jna.version
$jnaSha256 = @{ '5.18.1' = '260C4B1E22B1DB9E110EE441C4F13CE115F841FA48C41D78750986214B395557' }[$jnaVersion]
if (-not $jnaSha256) {
    throw "No SHA-256 recorded for JNA $jnaVersion"
}

$groupId = 'org.proteowizard'
$artifactId = 'SkylineAlgorithms'
if ($RepositoryDirectory) {
    if ($Version -notmatch '^\d+(\.\d+)*(-[A-Za-z0-9.]+)?$') {
        throw "A repository needs -Version, such as 0.1.0"
    }
    $versionDirectory = Join-Path $RepositoryDirectory "$($groupId.Replace('.', '/'))/$artifactId/$Version"
    if (Test-Path $versionDirectory) {
        throw "Version $Version is already in $RepositoryDirectory; publish a new version"
    }
}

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

# Check the jar on this machine's platform, with .skyd files from Skyline's test data
$testClasses = Join-Path $work 'test-classes'
if (Test-Path $testClasses) {
    Remove-Item -Recurse -Force $testClasses
}
$testSources = @(Get-ChildItem (Join-Path $PSScriptRoot 'java/test') -Recurse -Filter *.java | ForEach-Object FullName)
$classPath = @($JnaJar, $OutputPath) -join [System.IO.Path]::PathSeparator
& javac --release $javaRelease '-Xlint:all' -Werror -encoding UTF-8 -cp $classPath -d $testClasses $testSources
if ($LASTEXITCODE -ne 0) {
    throw "javac failed on the tests with exit code $LASTEXITCODE"
}
$testTemp = Join-Path $work 'test-temp'
New-Item -ItemType Directory -Force $testTemp | Out-Null
$skylineDirectory = Join-Path $PSScriptRoot '../../Skyline'
& java --enable-native-access=ALL-UNNAMED -cp (@($classPath, $testClasses) -join [System.IO.Path]::PathSeparator) `
    org.proteowizard.skyline.algorithms.SkylineAlgorithmsTest $skylineDirectory $testTemp
if ($LASTEXITCODE -ne 0) {
    throw "SkylineAlgorithmsTest failed"
}

if (-not $RepositoryDirectory) {
    return
}

# Writes a file with the .md5, .sha1 and .sha256 files Maven tools check downloads against
function Write-WithChecksums([string]$path) {
    foreach ($algorithm in 'MD5', 'SHA1', 'SHA256') {
        $hash = (Get-FileHash $path -Algorithm $algorithm).Hash.ToLowerInvariant()
        [System.IO.File]::WriteAllText("$path.$($algorithm.ToLowerInvariant())", $hash)
    }
}

New-Item -ItemType Directory -Force $versionDirectory | Out-Null
$baseName = Join-Path $versionDirectory "$artifactId-$Version"
Copy-Item $OutputPath "$baseName.jar"
Write-WithChecksums "$baseName.jar"

$pom = @"
<?xml version="1.0" encoding="UTF-8"?>
<project xmlns="http://maven.apache.org/POM/4.0.0" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance"
         xsi:schemaLocation="http://maven.apache.org/POM/4.0.0 https://maven.apache.org/xsd/maven-4.0.0.xsd">
  <modelVersion>4.0.0</modelVersion>
  <groupId>$groupId</groupId>
  <artifactId>$artifactId</artifactId>
  <version>$Version</version>
  <packaging>jar</packaging>
  <name>SkylineAlgorithms</name>
  <description>Skyline's calibration curves, limits of detection and .skyd file reading, called through JNA. Includes the Windows and Linux x64 native libraries.</description>
  <url>https://github.com/ProteoWizard/pwiz/tree/master/pwiz_tools/Shared/SkylineAlgorithmsNative</url>
  <licenses>
    <license>
      <name>The Apache License, Version 2.0</name>
      <url>https://www.apache.org/licenses/LICENSE-2.0.txt</url>
    </license>
  </licenses>
  <scm>
    <url>https://github.com/ProteoWizard/pwiz</url>
  </scm>
  <dependencies>
    <dependency>
      <groupId>net.java.dev.jna</groupId>
      <artifactId>jna</artifactId>
      <version>$jnaVersion</version>
    </dependency>
  </dependencies>
</project>
"@
[System.IO.File]::WriteAllText("$baseName.pom", $pom.Replace("`r`n", "`n"))
Write-WithChecksums "$baseName.pom"

# maven-metadata.xml lists every version in the repository
$artifactDirectory = Split-Path $versionDirectory
$versions = @(Get-ChildItem $artifactDirectory -Directory | ForEach-Object Name |
    Sort-Object { [version](($_ -replace '-.*$', '') + '.0') }, { $_ })
$versionElements = ($versions | ForEach-Object { "      <version>$_</version>" }) -join "`n"
$metadata = @"
<?xml version="1.0" encoding="UTF-8"?>
<metadata>
  <groupId>$groupId</groupId>
  <artifactId>$artifactId</artifactId>
  <versioning>
    <latest>$($versions[-1])</latest>
    <release>$($versions[-1])</release>
    <versions>
$versionElements
    </versions>
    <lastUpdated>$([DateTime]::UtcNow.ToString('yyyyMMddHHmmss'))</lastUpdated>
  </versioning>
</metadata>
"@
$metadataPath = Join-Path $artifactDirectory 'maven-metadata.xml'
[System.IO.File]::WriteAllText($metadataPath, $metadata.Replace("`r`n", "`n"))
Write-WithChecksums $metadataPath
Get-ChildItem $RepositoryDirectory -Recurse -File | ForEach-Object { $_.FullName }

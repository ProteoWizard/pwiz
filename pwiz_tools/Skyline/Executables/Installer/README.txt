Skyline installers
==================

.NET build (Skyline.csproj net10.0-windows): Inno Setup, Setup.iss
-------------------------------------------------------------------
One Setup.exe per channel replaces both the ClickOnce publish (per-user) and the
WiX admin .msi (per-machine) of the .NET Framework build:

  * "for me" (per-user, no admin, %LocalAppData%\Programs\<Skyline|Skyline-daily>,
    no license or directory page) or "for everyone" (admin, license and directory
    page, defaults to %ProgramFiles%\<Skyline|Skyline-daily>), asked at the start
    of every run
  * Skyline and Skyline-daily are distinct products that install side by side;
    a newer version of a channel replaces the previous one in place
  * Start Menu shortcut under "MacCoss Lab, UW", optional Desktop shortcut,
    .sky/.skyd/.skyp associations, Programs and Features entry, and
    HKCU|HKLM\Software\MacCossLabUW\<channel>\InstallDir for tools that need
    to find the install
  * Two variants: <channel>-Setup-<version>.exe carries a pinned .NET runtime
    from Microsoft's zips in <install>\dotnet, and its .NET executables are
    rewritten to look there, so it needs no runtime on the machine and never
    needs administrator rights. <channel>-NoNetRuntime-Setup-<version>.exe
    ships no runtime and refuses to install unless the .NET 10 Desktop Runtime
    is installed. An update downloads the same kind as the installation: the
    NoNetRuntime one when Skyline runs on the machine's runtime
  * The command line under a name of the product's own, alone in
    <install>\cmd: SkylineCmd.exe for Skyline, SkylineDailyCmd.exe for
    Skyline-daily. It runs the SkylineCmd in <install>, with the same
    settings. The installer offers to put that folder on the PATH (off by
    default), so the two products can both be there, and msconvert, BlibBuild
    and the rest of <install> are not. <install>\SkylineCmd.exe stays as it was
  * Portable zips beside them, the installed tree under a <channel>\ folder:
    extract one and run <channel>.exe without installing (as the ClickOnce
    "unplugged" zip allowed). <channel>-<version>.zip has the private runtime;
    <channel>-NoNetRuntime-<version>.zip needs the .NET 10 Desktop Runtime
    installed. No shortcuts, associations or InstallDir record, and no update
    check. Downloaded zips should be unblocked (Properties > Unblock) before
    extracting.
  * A download page <channel>.html beside them (a copy of DownloadPage.html),
    for unofficial builds: it reads the version from the manifest in its own
    folder and links to that version's two installers and two zips. The product is the
    page's own name, or the folder's name when it is uploaded as index.html.

Build:
  1. Build Skyline Release x64 once (pwiz_tools\Skyline\build.bat --build-only
     --i-agree-to-the-vendor-licenses). build.ps1 always builds with the vendor
     readers, so the same flag here keeps it from recompiling everything that
     depends on them.
  2. pwsh -File pwiz_tools\Skyline\Executables\Installer\build.ps1
     It builds Skyline.csproj again into an emptied bin\installer-build\Release,
     which Skyline is never run from, and packages that. The channel comes from
     the exe it produced (Skyline-daily.exe by default; MSBuildAssemblyName=Skyline
     for the release channel) and the version from its FileVersion.
     Inno Setup 6 is fetched by scripts\installer\Ensure-InnoSetup.ps1 if the
     machine lacks it; the private runtime's zips from Microsoft are cached
     under scripts\installer\cache. The private runtime's version and
     hashes are pinned in build.ps1; raise them for a .NET security release.
     Pass -Official for a release build (after build.bat --official), and
     -SignKeyAlias <alias> -SignCertFile <crt> to sign it with KeyLocker.
  3. Installers land in pwiz_tools\Skyline\bin\installer\, with the update
     manifest <product>.json beside them. Skyline's startup check reads the
     manifest to learn the published version. The InstallUrl application
     setting (app.config) is a folder, and in it <product>.json is the
     manifest and <product>-Setup-<version>.exe is that version's installer,
     which is the name the build gives it. To publish, upload the manifest and
     both installers as they are into that folder (an installation without
     a private runtime downloads the NoNetRuntime one); the build prints the
     URLs.
     Both values are Skyline application settings (Properties\Settings.settings
     and app.config), so they reach every build of the branch, and the
     installer build reads them from the staged <channel>.dll.config. An empty
     ProductName means the channel; another name is what Programs and
     Features, the Start Menu, the install folder, the installer and the
     manifest are called, so a private build such as SkylineNet10Preview
     installs beside the channels as a product of its own. Anything that can
     be in a file name can be in the product name, spaces included.
     -TestName <name> makes a test build to hand to someone: the product is
     <product>-<name> and its InstallUrl is the test subfolder of the real
     one, so it installs beside the real Skyline, never replaces it, and is
     never offered a release as an update.
     The build also writes release-info.json (the version, the commit, each
     file's SHA-256 and signature, and the InstallUrl), which a release is
     checked against.
  4. pwsh -File pwiz_tools\Skyline\Executables\Installer\Test-Installer.ps1
     installs the newest one silently, checks the deployment, runs
     SkylineCmd --version, uninstalls, and checks the cleanup (-AllUsers from
     an elevated shell for the per-machine path), and that SkylineCmd ran on
     the runtime in the install folder. -SetupPath tests another installer.

Releases and test builds on TeamCity are two on-click configs:
  "Skyline - Build installers" runs steps 1 to 4 on the chosen commit. By
     default it makes a test build (-TestName test), signed on request. With "Release
     candidate" checked it makes an official, signed build under the real
     product name. Its artifacts are kept 30 days.
  "Skyline - Release", given the id of a release candidate built from master
     or a release branch, checks its files against release-info.json and
     their signatures again, uploads them to the build's InstallUrl folder
     on skyline.ms, replaces the update manifest there (which is when
     installed copies see the new version; the download page is not
     uploaded, since skyline.ms takes no .html file over WebDAV), tags the
     commit <product>-<version> on GitHub, and keeps the files as its own
     artifacts for good. The manifest it publishes is not the build's copy:
     it is the published one with this release added, so it also lists
     every release in the folder with each file's size and SHA-256, for the
     download page and the command-line update. "version" stays the current
     release, which is all an installed copy reads. With "Test release" checked it publishes any build,
     test builds included, to the folder's test subfolder, with no tag.
  Both steps are scripts\misc\Publish-InstallerRelease.ps1, shared with
  Osprey. A product released this way has a name of letters, digits and
  hyphens.

The shared pieces (.NET runtime prerequisite, ISCC bootstrap) live under
scripts\installer\; see scripts\installer\NOTES.md.

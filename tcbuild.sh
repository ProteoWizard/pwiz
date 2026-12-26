#!/usr/bin/env bash
# ------------------------------------------------------------------------
# tcbuild.sh — single TeamCity entry point for pwiz-sharp on Linux
# (Core Linux x86_64, bt17). Analogue of tcbuild.bat.
#
# Sequence (mirrors tcbuild.bat, minus the Windows-only steps):
#   1. dotnet --version (logs which SDK got picked, after global.json pinning).
#   2. clean.sh: wipe what the build produces so a stale artifact from a prior
#      commit can't leak into this one, while keeping the content-addressed
#      caches (.NET runtime download, extracted vendor SDK DLLs).
#   3. build.sh: dotnet restore + build + test. Args forwarded verbatim.
#   4. git ls-files --deleted: catches builds that delete tracked files.
#   5. git status --porcelain: catches builds that leave stray files not
#      covered by .gitignore.
#
# Usage:
#   ./tcbuild.sh [Debug|Release] [--i-agree-to-the-vendor-licenses]
#                [--require-vendor-support] [--automated]
#
# Args are forwarded verbatim to build.sh; see that script for flag semantics
# and for which vendors/tests are in scope on Linux.
#
# Deliberately NOT here (all Windows-only, unlike tcbuild.bat):
#   - Ensure-InnoSetup.ps1 / the installer build / Installer.Tests
#   - the MsData.NativeAot + cpp-aot-reader CTest leg, which needs VsDevCmd,
#     link.exe and a win-x64 Native AOT publish
#   - dotCover coverage
# ------------------------------------------------------------------------
set -uo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
cd "$SCRIPT_DIR"

fail() {
    echo "##teamcity[message text='$1' status='ERROR']"
    exit "${2:-1}"
}

# dotnet resolution + SDK provisioning, shared with the other Linux entry point.
# resolve_dotnet finds an installed dotnet that is off PATH; ensure_dotnet_sdk
# installs the SDK global.json pins when the agent image does not have it.
. "$SCRIPT_DIR/scripts/ensure-dotnet.sh"

# Self-check the guard before relying on it. Sub-second, no network, no SDK - a
# stub dotnet stands in for the agent image. Worth running every build because
# the failure it catches is silent: a guard that probes the wrong directory
# reports "satisfied" and the build dies later on an error that looks like an
# agent problem. Optional-if-absent, like clean.sh below, so a checkout without
# it still builds.
if [ -f "$SCRIPT_DIR/scripts/test-ensure-dotnet.sh" ]; then
    bash "$SCRIPT_DIR/scripts/test-ensure-dotnet.sh" || fail "ensure-dotnet.sh self-check failed"
fi

resolve_dotnet || fail "dotnet not found on PATH or at /usr/bin, /usr/local/bin, /usr/share/dotnet, /usr/lib/dotnet, \$DOTNET_ROOT, ~/.dotnet"

# Probe from the directory the build actually runs in, which is the one whose
# global.json governs the dotnet call below. Passing the repo root here made the
# guard resolve a different global.json than the command it guards.
ensure_dotnet_sdk "$SCRIPT_DIR" || fail "no .NET SDK satisfying global.json, and installing one failed"

echo "##teamcity[progressMessage 'dotnet --version (resolves via global.json)']"
dotnet --version || fail "dotnet --version failed"

# clean.sh is optional: keep the build working on a checkout that only has the
# Windows clean.bat, rather than failing the whole run over hygiene.
if [ -x "$SCRIPT_DIR/clean.sh" ] || [ -f "$SCRIPT_DIR/clean.sh" ]; then
    echo "##teamcity[progressMessage 'clean.sh']"
    bash "$SCRIPT_DIR/clean.sh" || fail "clean.sh failed"
else
    echo "##teamcity[message text='clean.sh not found; skipping pre-build clean' status='WARNING']"
fi

# Directories the tree used to have tracked files in (pwiz-sharp/ before the C++ retirement,
# installer/ and pwiz/src|test before the relayout, the removed BullseyeSharp submodule). A
# persistent agent checkout that built those revisions still carries their gitignored outputs
# or the submodule's working tree, which the current .gitignore no longer covers, and the
# hygiene check at the end would report them as files the build left behind. Only a directory
# with no tracked files is swept.
for d in pwiz-sharp installer pwiz/src pwiz/test pwiz_tools/Skyline/Executables/BullseyeSharp; do
    if [ -d "$SCRIPT_DIR/$d" ] && ! git -C "$SCRIPT_DIR" ls-files --error-unmatch "$d" >/dev/null 2>&1; then
        echo "##teamcity[message text='Removing stale untracked directory $d left by an earlier layout']"
        rm -rf "$SCRIPT_DIR/$d"
    fi
done

echo "##teamcity[progressMessage 'build.sh $*']"
bash "$SCRIPT_DIR/build.sh" "$@" || fail "build.sh failed"

# Every Linux package, on every branch: build.sh only warns when packaging fails, but a vendor
# build here is the one Core Linux x86_64 publishes to the download page, where a partial set
# would replace a working download list. See the matching installer check in tcbuild.bat.
for arg in "$@"; do
    if [ "$arg" = "--i-agree-to-the-vendor-licenses" ]; then
        PKG_DIR="$SCRIPT_DIR/scripts/installer/build"
        [ -f "$PKG_DIR/installer-version.txt" ] \
            || fail "No Linux packages were built: scripts/installer/build/installer-version.txt is missing"
        PKG_VERSION="$(cat "$PKG_DIR/installer-version.txt")"
        for name in "ProteoWizard-linux-x64-$PKG_VERSION.tar.gz" "ProteoWizard-NoNetRuntime-linux-x64-$PKG_VERSION.tar.gz"; do
            [ -f "$PKG_DIR/$name" ] || fail "Linux package $name was not built"
        done
        # The SkylineCmd package for Linux, which "Skyline - Build installers" takes from this
        # build of its commit and releases with the Windows installers. After build.sh, so
        # only a commit whose tests passed here has one.
        echo "##teamcity[progressMessage 'Skyline package-linux.sh']"
        SKYLINE_PKG_ARGS=(--teamcity --i-agree-to-the-vendor-licenses --output-dir "$SCRIPT_DIR/pwiz_tools/Skyline/bin/installer")
        for automated in "$@"; do
            [ "$automated" = "--automated" ] && SKYLINE_PKG_ARGS+=(--automated)
        done
        bash "$SCRIPT_DIR/pwiz_tools/Skyline/Executables/Installer/package-linux.sh" "${SKYLINE_PKG_ARGS[@]}" \
            || fail "Skyline package-linux.sh failed"
        break
    fi
done

# Post-build hygiene checks, from the repo root (this script's directory) so git sees the
# whole working tree. A git error fails the build: outside a repository git prints nothing
# to stdout, which would read as a clean tree and pass both checks.
cd "$SCRIPT_DIR"

echo "##teamcity[progressMessage 'git ls-files --deleted (build should not delete tracked files)']"
DELETED="$(git ls-files --deleted)" || fail "git ls-files failed"
if [ -n "$DELETED" ]; then
    echo "$DELETED"
    fail "Build deleted tracked files"
fi

echo "##teamcity[progressMessage 'git status --porcelain (build should not leave untracked files)']"
DIRTY="$(git status --porcelain)" || fail "git status failed"
if [ -n "$DIRTY" ]; then
    echo "$DIRTY"
    fail "Build produced files not in .gitignore"
fi

exit 0

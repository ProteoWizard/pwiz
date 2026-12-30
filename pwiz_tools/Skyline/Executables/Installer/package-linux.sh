#!/bin/bash
# Package SkylineCmd for Linux: <Product>-<version>-linux-x64.zip, one folder of that name
# holding a self-contained SkylineCmd, so it runs on a machine with no .NET installed.
#
# Linux counterpart of build.ps1 for the one program of Skyline that runs there. SkylineCmd
# is plain net10.0 and runs Skyline's commands through SkylineCore with no UI, so nothing of
# the Windows application is in the package. It is built here, on Linux, and not cross-built
# on Windows with the installers: BlibBuild and BlibFilter build for the machine that builds
# them, the vendor readers stage the native libraries of the machine's platform, and the
# Linux build is the one whose tests ran on Linux (build.sh).
#
# The zip file is named the way the release script (scripts/misc/Publish-InstallerRelease.ps1)
# reads names, which gives it the platform linux-x64 in the release manifest. <Product> is
# Skyline for a release (YY.N.0.DDD) and Skyline-daily for anything else, as on Windows.
#
# Usage:
#   package-linux.sh [--teamcity] [--i-agree-to-the-vendor-licenses] [--automated]
#                    [--output-dir <dir>]
#   --teamcity   publish the zip file as an artifact of the build
#   --automated  stamp the build as an automated build (AutomatedBuild=true), as build.sh does
#   --i-agree-to-the-vendor-licenses
#                build with the vendor readers that exist on Linux (Thermo, Bruker, Waters)
set -uo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "$SCRIPT_DIR/../../../.." && pwd)"
PROJ="$REPO_ROOT/pwiz_tools/Skyline/SkylineCmd/SkylineCmd.csproj"
RID=linux-x64
OUT_DIR="$SCRIPT_DIR/build"
TEAMCITY=0
PROPS=()

fail() {
    if [ "$TEAMCITY" = 1 ]; then
        echo "##teamcity[message text='package-linux.sh: $1' status='ERROR']"
    else
        echo "package-linux.sh: $1" >&2
    fi
    exit 1
}

while [ $# -gt 0 ]; do
    case "$1" in
        --teamcity)                       TEAMCITY=1 ;;
        --automated)                      PROPS+=(-p:AutomatedBuild=true) ;;
        --i-agree-to-the-vendor-licenses) PROPS+=(-p:IAgreeToVendorLicenses=true) ;;
        --output-dir)                     shift; OUT_DIR="${1:-}"; [ -n "$OUT_DIR" ] || fail "--output-dir needs a folder" ;;
        *) fail "unknown argument $1" ;;
    esac
    shift
done

# shellcheck source=../../../../scripts/ensure-dotnet.sh
. "$REPO_ROOT/scripts/ensure-dotnet.sh"
resolve_dotnet || fail "dotnet not found"
ensure_dotnet_sdk "$REPO_ROOT" || fail "no .NET SDK satisfying global.json, and installing one failed"
command -v python3 >/dev/null 2>&1 || fail "python3 not found; it writes the zip file with its Unix permissions"

mkdir -p "$OUT_DIR"
STAGE_ROOT="$OUT_DIR/_staging"
PUBLISH_DIR="$STAGE_ROOT/publish"
rm -rf "$STAGE_ROOT"

# PwizTargetIsWindows follows the build machine, so on Linux it is already false; it is given
# anyway because RuntimeIdentifier does not reach the project references, and this property,
# being global, does (scripts/installer/build-linux.sh has the history).
# BlibBuild and BlibFilter, which SkylineCmd runs as programs of their own, are published into
# the same folder after it: as references of SkylineCmd they arrive needing a .NET runtime
# installed on the machine, and published self-contained they start on the one in the folder.
# SkylineCmd goes first so that theirs are the files that stay (on the TeamCity agent, where
# the tree is already built, its publish wrote its own copies over theirs).
# ErrorOnDuplicatePublishOutputFiles: the vendor libraries reach each publish once from their
# own project and once from each of BlibBuild and BlibFilter, which carry the same files.
BIBLIOSPEC="$REPO_ROOT/pwiz_tools/BiblioSpec/src"
for proj in "$PROJ" "$BIBLIOSPEC/BlibBuild/BlibBuild.csproj" "$BIBLIOSPEC/BlibFilter/BlibFilter.csproj"; do
    name="$(basename "$proj" .csproj)"
    echo "==> Publishing $name ($RID, self-contained)"
    dotnet publish "$proj" -c Release -r "$RID" --self-contained true -nologo \
        -p:PwizTargetIsWindows=false -p:ErrorOnDuplicatePublishOutputFiles=false \
        ${PROPS[@]+"${PROPS[@]}"} -o "$PUBLISH_DIR" \
        || fail "dotnet publish of $name failed"
done
# Checked once all three are published, since a later publish writes over an earlier one's files
for name in BlibBuild BlibFilter SkylineCmd; do
    [ -x "$PUBLISH_DIR/$name" ] || fail "the publish has no executable $name"
    # A program that carries its runtime lists the frameworks it includes; one that needs a
    # runtime installed names a framework instead
    grep -q '"includedFrameworks"' "$PUBLISH_DIR/$name.runtimeconfig.json" \
        || fail "$name would need a .NET runtime installed on the machine"
done

# The native libraries of every other platform, which the packages SkylineCore uses bring along
if [ -d "$PUBLISH_DIR/runtimes" ]; then
    find "$PUBLISH_DIR/runtimes" -mindepth 1 -maxdepth 1 -type d ! -name "$RID" ! -name unix ! -name linux -exec rm -rf {} +
fi

[ -f "$PUBLISH_DIR/libcoreclr.so" ] || fail "the publish has no .NET runtime (libcoreclr.so)"
# What a Windows build would have left behind, and what cannot run here
WINDOWS_FILES="$(find "$PUBLISH_DIR" -type f \( -iname '*.exe' -o -iname 'timsdata.dll' -o -iname 'baf2sql_c.dll' -o -iname 'MassLynxRaw.dll' \) -printf '%P\n')"
[ -z "$WINDOWS_FILES" ] || fail "the publish has Windows files: $(echo "$WINDOWS_FILES" | tr '\n' ' ')"

# The version is the one the program states, so the name cannot disagree with it
VERSION_TEXT="$("$PUBLISH_DIR/SkylineCmd" --version 2>&1)" || fail "SkylineCmd --version failed: $VERSION_TEXT"
VERSION="$(echo "$VERSION_TEXT" | grep -oE '[0-9]+\.[0-9]+\.[0-9]+\.[0-9]+' | head -1)"
[ -n "$VERSION" ] || fail "no version in the output of SkylineCmd --version: $VERSION_TEXT"
if [ "$(echo "$VERSION" | cut -d. -f3)" = 0 ]; then PRODUCT=Skyline; else PRODUCT=Skyline-daily; fi
NAME="$PRODUCT-$VERSION-$RID"
echo "==> $NAME ($VERSION_TEXT)"

mv "$PUBLISH_DIR" "$STAGE_ROOT/$NAME"
ZIP="$OUT_DIR/$NAME.zip"
rm -f "$ZIP"
# python3 and not zip, which a build agent may not have: zipfile keeps the Unix permissions,
# so SkylineCmd is still executable when the file is unpacked
python3 - "$STAGE_ROOT" "$NAME" "$ZIP" <<'PY' || fail "writing the zip file failed"
import os, sys, zipfile
root, name, zip_path = sys.argv[1:4]
with zipfile.ZipFile(zip_path, 'w', zipfile.ZIP_DEFLATED, compresslevel=9) as z:
    for folder, dirs, files in os.walk(os.path.join(root, name)):
        dirs.sort()
        for f in sorted(files):
            path = os.path.join(folder, f)
            z.write(path, os.path.relpath(path, root))
PY
rm -rf "$STAGE_ROOT"

SIZE="$(stat -c %s "$ZIP")"
SHA256="$(sha256sum "$ZIP" | cut -d' ' -f1)"
echo "==> $ZIP"
echo "    $SIZE bytes, SHA-256 $SHA256"
[ "$TEAMCITY" = 1 ] && echo "##teamcity[publishArtifacts '$ZIP']"
exit 0

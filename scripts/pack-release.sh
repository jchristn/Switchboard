#!/bin/bash
# Build and check the SwitchboardApplicationProxy and SwitchboardApplicationProxy.Scripting NuGet packages from a clean
# Release build.
#
# Never pack with --no-build and never upload from src/Switchboard.Core/bin/Release: the 7.2.0 package carried the
# 7.1.0 assembly that way. This script deletes the Release output, packs (which builds) into
# artifacts/nuget/<version>/, checks the packages and their symbols with scripts/check-package.py, and prints the push
# commands. It pushes nothing.
#
# Usage: scripts/pack-release.sh [--ci]
#   --ci  skip the clean-working-tree checks (for CI and for packing uncommitted work; never for a release)
set -euo pipefail

CI_MODE=0
if [ "${1:-}" = "--ci" ]; then CI_MODE=1; elif [ -n "${1:-}" ]; then echo "Usage: scripts/pack-release.sh [--ci]"; exit 2; fi

REPO="$(cd "$(dirname "$0")/.." && pwd)"
cd "$REPO"
CSPROJ="src/Switchboard.Core/Switchboard.Core.csproj"
SCRIPTING="src/Switchboard.Scripting/Switchboard.Scripting.csproj"
CONSTANTS="src/Switchboard.Core/Constants.cs"

# Tracked changes other than the generated XML documentation files (every build rewrites them).
dirty() {
    git status --porcelain --untracked-files=no | grep -Ev '^ ?M src/[^/]+/[^/]+\.xml$' || true
}

if [ "$CI_MODE" = "0" ]; then
    if [ -n "$(dirty)" ]; then
        echo "error: the working tree has uncommitted changes; commit them first:"; dirty; exit 1
    fi
fi

VERSION="$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$CSPROJ" | head -1)"
SOFTWARE_VERSION="$(sed -n 's:.*SoftwareVersion = "\(.*\)";.*:\1:p' "$CONSTANTS" | head -1)"
if [ -z "$VERSION" ] || [ "$VERSION" != "$SOFTWARE_VERSION" ]; then
    echo "error: $CSPROJ Version ($VERSION) and Constants.SoftwareVersion ($SOFTWARE_VERSION) differ"; exit 1
fi
SCRIPTING_VERSION="$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$SCRIPTING" | head -1)"
if [ "$VERSION" != "$SCRIPTING_VERSION" ]; then
    echo "error: $CSPROJ Version ($VERSION) and $SCRIPTING Version ($SCRIPTING_VERSION) differ"; exit 1
fi
COMMIT="$(git rev-parse HEAD)"
echo "Packing SwitchboardApplicationProxy $VERSION from $COMMIT"

rm -rf src/Switchboard.Core/bin/Release src/Switchboard.Core/obj/Release
rm -rf src/Switchboard.Scripting/bin/Release src/Switchboard.Scripting/obj/Release
OUT="artifacts/nuget/$VERSION"
rm -rf "$OUT"
mkdir -p "$OUT"
dotnet pack "$CSPROJ" -c Release -p:ContinuousIntegrationBuild=true -p:GeneratePackageOnBuild=false -o "$OUT"
dotnet pack "$SCRIPTING" -c Release -p:ContinuousIntegrationBuild=true -p:GeneratePackageOnBuild=false -o "$OUT"

NUPKG="$OUT/SwitchboardApplicationProxy.$VERSION.nupkg"
SNUPKG="$OUT/SwitchboardApplicationProxy.$VERSION.snupkg"
python3 -I scripts/check-package.py "$NUPKG" --snupkg "$SNUPKG" --expect-version "$VERSION" --expect-commit "$COMMIT"
NUPKG_S="$OUT/SwitchboardApplicationProxy.Scripting.$VERSION.nupkg"
SNUPKG_S="$OUT/SwitchboardApplicationProxy.Scripting.$VERSION.snupkg"
python3 -I scripts/check-package.py "$NUPKG_S" --snupkg "$SNUPKG_S" --assembly Switchboard.Scripting --expect-version "$VERSION" --expect-commit "$COMMIT"

if [ "$CI_MODE" = "0" ] && [ -n "$(dirty)" ]; then
    echo "error: the build changed tracked files:"; dirty; exit 1
fi

echo
echo "SHA-256:"
shasum -a 256 "$NUPKG" "$SNUPKG" "$NUPKG_S" "$SNUPKG_S"
echo
echo "To publish (after approval), push both packages; nuget.org takes the .snupkg next to each:"
echo "  dotnet nuget push \"$NUPKG\" --source https://api.nuget.org/v3/index.json --api-key <key>"
echo "  dotnet nuget push \"$NUPKG_S\" --source https://api.nuget.org/v3/index.json --api-key <key>"

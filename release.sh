#!/usr/bin/env bash
# Builds the launcher and the launcher.json that its updater reads.
# Usage: ./release.sh <server address> <certificate pin> [old addresses, separated by commas]
set -euo pipefail
cd "$(dirname "$0")"
host="${1:?Usage: ./release.sh <server address> <certificate pin>}"
pin="${2:?Usage: ./release.sh <server address> <certificate pin>}"
old="${3:-}"; old="${old//,/%2C}" # MSBuild splits properties at commas
[[ "$pin" =~ ^[0-9A-Fa-f]{64}$ ]] || { echo "The pin is 64 hex characters, from the voice relay's log." >&2; exit 1; }
version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' Client/Client.csproj)
rm -rf dist && mkdir dist
dotnet publish Client -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true \
  -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none -p:DefaultServerHost="$host" -p:DefaultServerPin="$pin" -p:OldServerHosts="$old" -o dist/publish
mv "dist/publish/Morrowind Together Launcher.exe" dist/Morrowind.Together.Launcher.exe
rm -r dist/publish
sha=$(sha256sum dist/Morrowind.Together.Launcher.exe | cut -d' ' -f1)
printf '{"version": "%s", "sha256": "%s"}\n' "$version" "$sha" > dist/launcher.json
echo "dist/ is ready for release v$version"

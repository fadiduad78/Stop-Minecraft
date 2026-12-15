#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")/.."
root="$PWD"
sdk="${DOTNET:-dotnet}"
product=MinecraftTimeGuardian-win-x64

"$sdk" build MinecraftGuardian.sln -c Release -p:UseSharedCompilation=false
"$sdk" run --project tests/Tests.csproj -c Release --no-build

staging="$(mktemp -d)"
trap 'rm -rf -- "$staging"' EXIT
bundle="$staging/$product"
mkdir -p "$bundle" "release/$product"

for project in Service Admin Notifications; do
    cp "src/$project/bin/Release/net48/MinecraftGuardian.$project.exe" "$bundle/"
done
cp src/Core/bin/Release/net48/MinecraftGuardian.Core.dll README.md "$bundle/"
for script in Install.cmd Uninstall.cmd; do
    sed 's/\r$//;s/$/\r/' "$script" > "$bundle/$script"
done

(
    cd "$staging"
    zip -q -X "$product.zip" "$product"/*
    zip -T "$product.zip"
)
cp "$bundle/"* "$root/release/$product/"
cp "$staging/$product.zip" "$root/release/"
(
    cd "$root/release"
    sha256sum "$product.zip" > "$product.zip.sha256"
)

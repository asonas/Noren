#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
version="${1:-}"
[[ $# -eq 1 && "$version" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] || { echo '使い方: mise run bump <x.y.z>' >&2; exit 1; }
file=apps/macos/Version.xcconfig
build="$(sed -n 's/^CURRENT_PROJECT_VERSION = \([0-9]*\)$/\1/p' "$file")"
[[ "$build" =~ ^[0-9]+$ ]] || { echo 'Version.xcconfig の build 番号を確認してください。' >&2; exit 1; }
printf 'MARKETING_VERSION = %s\nCURRENT_PROJECT_VERSION = %s\n' "$version" "$((10#$build + 1))" > "$file"
echo "Sansaku $version (build $((10#$build + 1)))"

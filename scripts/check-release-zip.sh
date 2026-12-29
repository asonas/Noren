#!/usr/bin/env bash
set -euo pipefail
export DEVELOPER_DIR=/Applications/Xcode.app/Contents/Developer

if [[ "$#" -ne 1 || ! -f "$1" ]]; then
  echo '使い方: scripts/check-release-zip.sh <ZIP ファイル>' >&2
  exit 1
fi

temp="$(mktemp -d)"
trap 'command rm -rf "$temp"' EXIT
if ! unzip -q "$1" -d "$temp"; then
  echo 'ZIP の展開に失敗しました。' >&2
  exit 1
fi
app="$temp/Noren.app"
if [[ ! -d "$app" ]]; then
  echo 'ZIP に Noren.app がありません。' >&2
  exit 1
fi
"$(dirname "$0")/check-release-app.sh" "$app"
echo 'ZIP の検証に成功しました。'

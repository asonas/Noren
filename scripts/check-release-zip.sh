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
count="$(find "$app" -type f -name '._*' -print | wc -l | tr -d ' ')"
if [[ "$count" -ne 0 ]]; then
  echo "Noren.app に ._ で始まるファイルが $count 個あります。" >&2
  exit 1
fi
if ! codesign --verify --deep --strict "$app"; then
  echo 'Noren.app の署名検証に失敗しました。' >&2
  exit 1
fi
if ! spctl --assess --type execute "$app"; then
  echo 'Noren.app の実行許可の検証に失敗しました。' >&2
  exit 1
fi
if ! xcrun stapler validate "$app"; then
  echo 'Noren.app の公証チケットの検証に失敗しました。' >&2
  exit 1
fi
echo 'ZIP の検証に成功しました。'

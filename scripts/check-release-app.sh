#!/usr/bin/env bash
set -euo pipefail
export DEVELOPER_DIR=/Applications/Xcode.app/Contents/Developer
if [[ "$#" -ne 1 || ! -d "$1" ]]; then
  echo '使い方: scripts/check-release-app.sh <Noren.app>' >&2
  exit 1
fi
app="$1"
# This marks the app as quarantined; callers must pass a temporary copy.
if ! xattr -w com.apple.quarantine "0083;$(printf '%x' "$(date +%s)");Safari;$(uuidgen)" "$app"; then
  echo 'Noren.app の隔離属性を設定できません。' >&2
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
if ! xcrun stapler validate "$app" >&2; then
  echo 'Noren.app の公証チケットの検証に失敗しました。' >&2
  exit 1
fi

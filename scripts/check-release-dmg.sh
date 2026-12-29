#!/usr/bin/env bash
set -euo pipefail
export DEVELOPER_DIR=/Applications/Xcode.app/Contents/Developer
fail() { echo "$*" >&2; exit 1; }
[[ "$#" -eq 1 && -f "$1" ]] || fail '使い方: scripts/check-release-dmg.sh <DMG>'
temp="$(mktemp -d)"
mount_dir="$temp/mount"
mounted=false
cleanup() {
  if [[ "$mounted" == true ]]; then
    hdiutil detach "$mount_dir" >&2 || hdiutil detach "$mount_dir" -force >&2 || true
  fi
  command rm -rf "$temp"
}
trap cleanup EXIT
cp -p "$1" "$temp/Noren.dmg" || fail 'DMG のコピーに失敗しました。'
dmg="$temp/Noren.dmg"
xattr -w com.apple.quarantine "0083;$(printf '%x' "$(date +%s)");Safari;$(uuidgen)" "$dmg" || fail 'DMG の隔離属性を設定できません。'
hdiutil verify "$dmg" >&2 || fail 'DMG の整合性検証に失敗しました。'
mkdir "$mount_dir" || fail 'マウント先を作成できません。'
mounted=true
hdiutil attach "$dmg" -readonly -nobrowse -noautoopen -mountpoint "$mount_dir" >&2 || fail 'DMG のマウントに失敗しました。'
[[ -L "$mount_dir/Applications" && "$(readlink "$mount_dir/Applications")" == /Applications ]] || fail 'Applications が /Applications へのリンクではありません。'
[[ -d "$mount_dir/Noren.app" ]] || fail 'DMG に Noren.app がありません。'
cp -Rp "$mount_dir/Noren.app" "$temp/Noren.app" || fail 'Noren.app のコピーに失敗しました。'
"$(dirname "$0")/check-release-app.sh" "$temp/Noren.app" || fail 'DMG 内の Noren.app の検証に失敗しました。'
codesign --verify --strict "$dmg" >&2 || fail 'DMG の署名検証に失敗しました。'
xcrun stapler validate "$dmg" >&2 || fail 'DMG の公証チケットの検証に失敗しました。'
spctl --assess --type open --context context:primary-signature "$dmg" >&2 || fail 'DMG の実行許可の検証に失敗しました。'
echo 'DMG の検証に成功しました。'

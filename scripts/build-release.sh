#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
export DEVELOPER_DIR=/Applications/Xcode.app/Contents/Developer
[[ $# -ge 1 && -n "$1" ]] || { echo '使い方: scripts/build-release.sh <出力フォルダ> [設定...]' >&2; exit 1; }
mkdir -p "$1"
output="$(cd "$1" && pwd)"
shift
xcodegen generate >&2
xcodebuild archive -project Sansaku.xcodeproj -scheme Sansaku -configuration Release \
  -destination 'generic/platform=macOS' -derivedDataPath build/release.noindex/derived \
  -archivePath "$output/Sansaku.xcarchive" ARCHS=arm64 "$@" >&2
xcodebuild -exportArchive -archivePath "$output/Sansaku.xcarchive" \
  -exportOptionsPlist scripts/ExportOptions.plist -exportPath "$output/export" >&2
app="$output/export/Sansaku.app"
fail() { echo "$1: $2" >&2; exit 1; }
verify_signature() {
  local file="$1" signature
  codesign --verify --deep --strict "$file" || fail "$file" '署名の検証に失敗しました。'
  signature="$(codesign -dvv "$file" 2>&1)" || fail "$file" '署名情報を取得できません。'
  grep -q '^Authority=Developer ID Application:' <<< "$signature" || fail "$file" 'Developer ID Application の署名ではありません。'
  grep -qx 'TeamIdentifier=QYP65434UW' <<< "$signature" || fail "$file" 'team が QYP65434UW ではありません。'
  grep -Eq 'flags=.*\(.*runtime.*\)' <<< "$signature" || fail "$file" 'hardened runtime がありません。'
}
verify_signature "$app"
codesign -d --entitlements - --xml "$app" > "$output/entitlements.plist" || fail "$app" 'entitlements を取得できません。'
if /usr/libexec/PlistBuddy -c 'Print :com.apple.security.get-task-allow' "$output/entitlements.plist" >/dev/null 2>&1; then
  echo "$app: get-task-allow を含むアプリは配布できません。" >&2
  exit 1
fi
for helper in "$app/Contents/Frameworks/Sparkle.framework/Versions/B/Autoupdate" \
  "$app/Contents/Frameworks/Sparkle.framework/Versions/B/Updater.app"; do
  verify_signature "$helper"
done
echo "$app"

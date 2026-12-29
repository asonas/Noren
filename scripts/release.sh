#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
export DEVELOPER_DIR=/Applications/Xcode.app/Contents/Developer
[[ -z "$(git status --porcelain)" ]] || { echo '変更を commit してから mise run release を実行してください。' >&2; exit 1; }
version="$(sed -n 's/^MARKETING_VERSION = //p' apps/macos/Version.xcconfig)"
build="$(sed -n 's/^CURRENT_PROJECT_VERSION = //p' apps/macos/Version.xcconfig)"
[[ "$version" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ && "$build" =~ ^[0-9]+$ ]] || { echo 'Version.xcconfig の版と build 番号を確認してください。' >&2; exit 1; }
commit="$(git rev-parse HEAD)"
output="$PWD/build/release.noindex/$version"
command rm -rf "$output"
mkdir -p "$output"
app="$(scripts/build-release.sh "$output")"
bin="$PWD/build/release.noindex/derived/SourcePackages/artifacts/sparkle/Sparkle/bin"
public_key="$(/usr/libexec/PlistBuddy -c 'Print :SUPublicEDKey' "$app/Contents/Info.plist")"
[[ -n "$public_key" && "$public_key" == "$("$bin/generate_keys" --account as.ason.Sansaku -p)" ]] || {
  echo 'UPDATE_PUBLIC_KEY を keychain の as.ason.Sansaku の公開鍵に合わせてください。' >&2; exit 1;
}
# Extended attributes would be stored as inline ._ files, which break the
# code signature when the ZIP is extracted by a tool such as unzip.
ditto -c -k --norsrc --noextattr --keepParent "$app" "$output/notary.zip"
profile="${NOTARY_PROFILE:-YoruMimizukuNotary}"
notarize() {
  local artifact="$1" result="$2"
  if ! xcrun notarytool submit "$artifact" --keychain-profile "$profile" --wait --output-format json > "$result"; then
    echo "公証に失敗しました。xcrun notarytool log <submission-id: $result を参照> --keychain-profile '$profile'" >&2
    exit 1
  fi
  if [[ "$(plutil -extract status raw "$result")" != Accepted ]]; then
    echo "xcrun notarytool log $(plutil -extract id raw "$result") --keychain-profile '$profile'" >&2
    exit 1
  fi
}
notarize "$output/notary.zip" "$output/notary.json"
xcrun stapler staple "$app"
xcrun stapler validate "$app"
spctl --assess --type execute "$app"
command rm "$output/notary.zip"
scripts/make-dmg.sh "$app" "$output/Noren.dmg"
notarize "$output/Noren.dmg" "$output/notary-dmg.json"
xcrun stapler staple "$output/Noren.dmg"
scripts/check-release-dmg.sh "$output/Noren.dmg"
mkdir -p "$output/feed"
zip="Noren-$version.zip"
ditto -c -k --norsrc --noextattr --keepParent "$app" "$output/feed/$zip"
scripts/check-release-zip.sh "$output/feed/$zip"
prefix="https://github.com/asonas/Noren/releases/download/v$version/"
"$bin/generate_appcast" --account as.ason.Sansaku --maximum-deltas 0 --download-url-prefix "$prefix" "$output/feed"
feed="$output/feed/appcast.xml"
url="$(xmllint --xpath 'string(/rss/channel/item/enclosure/@url)' "$feed")"
actual_build="$(xmllint --xpath 'string(/rss/channel/item/*[local-name()="version"])' "$feed")"
signature="$(xmllint --xpath 'string(/rss/channel/item/enclosure/@*[local-name()="edSignature"])' "$feed")"
[[ "$url" == "$prefix$zip" ]] || { echo "appcast URL が不一致: $url (期待値: $prefix$zip)" >&2; exit 1; }
[[ "$actual_build" == "$build" ]] || { echo "appcast build が不一致: $actual_build (期待値: $build)" >&2; exit 1; }
[[ -n "$signature" ]] || { echo 'appcast に edSignature がありません。アプリの公開鍵と署名の鍵を確認してください。' >&2; exit 1; }
"$bin/sign_update" --account as.ason.Sansaku --verify "$output/feed/$zip" "$signature"
command mv "$output/feed/$zip" "$output/$zip"
command mv "$feed" "$output/appcast.xml"
printf '%s\n' "$commit" > "$output/commit"
echo "build/release-notes-$version.md を用意し、署名付き tag を origin に push して mise run publish を実行してください。"

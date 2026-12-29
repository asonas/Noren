#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
fail() { echo "$*" >&2; exit 1; }
version="$(sed -n 's/^MARKETING_VERSION = //p' apps/macos/Version.xcconfig)"
[[ "$version" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] || fail 'Version.xcconfig の版を確認してください。'
output="build/release.noindex/$version"
zip="$output/Noren-$version.zip"
notes="build/release-notes-$version.md"
[[ -f "$output/Noren.dmg" && -f "$zip" && -f "$output/appcast.xml" && -f "$output/commit" ]] || fail 'mise run release で配布物を作ってください。'
[[ -f "$notes" ]] || fail "$notes を書いてください。"
visibility="$(gh repo view asonas/Noren --json visibility --jq .visibility)" || fail 'gh の認証と asonas/Noren へのアクセスを確認してください。'
[[ "$visibility" == PUBLIC ]] || fail 'リポジトリ asonas/Noren を PUBLIC にしてください。'
refs="$(git ls-remote --tags origin "refs/tags/v$version" "refs/tags/v$version^{}")" || fail 'origin に接続できることを確認してください。'
remote_commit="$(awk '$2 ~ /\^\{\}$/ {print $1; found=1} END {if (!found) print first} NR==1 {first=$1}' <<< "$refs")"
[[ -n "$remote_commit" && "$remote_commit" == "$(cat "$output/commit")" ]] || fail "ビルドした commit に署名付き tag v$version を付け、origin に push してください。"
gh release create "v$version" "$zip" "$output/Noren.dmg" "$output/appcast.xml" --repo asonas/Noren \
  --verify-tag --latest --title "Noren $version" --notes-file "$notes"
for ((attempt=0; attempt<=12; attempt++)); do
  if ax https://github.com/asonas/Noren/releases/latest/download/appcast.xml -f -o "$output/public-appcast.xml" \
    && cmp -s "$output/appcast.xml" "$output/public-appcast.xml"; then
    echo "Noren $version の公開 appcast を確認しました。"
    exit 0
  fi
  if (( attempt < 12 )); then sleep 5; fi
done
fail '公開 appcast が一致しません。Release の appcast.xml と latest の指定を確認してください。'

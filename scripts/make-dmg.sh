#!/usr/bin/env bash
set -euo pipefail
exec 1>&2
if [[ "$#" -ne 2 || ! -d "$1" ]]; then
  echo '使い方: scripts/make-dmg.sh <Noren.app> <出力.dmg>' >&2
  exit 1
fi
mount_dir=/Volumes/Noren
[[ ! -e "$mount_dir" && ! -L "$mount_dir" ]] || { echo '/Volumes/Noren を取り出してから実行してください。' >&2; exit 1; }
temp="$(mktemp -d)"
mounted=false
cleanup() {
  if [[ "$mounted" == true ]]; then
    hdiutil detach "$mount_dir" || hdiutil detach "$mount_dir" -force || true
  fi
  command rm -rf "$temp"
}
trap cleanup EXIT
mkdir "$temp/staging"
ditto "$1" "$temp/staging/Noren.app"
ln -s /Applications "$temp/staging/Applications"
hdiutil create -volname Noren -srcfolder "$temp/staging" -fs HFS+ -format UDRW -ov "$temp/read-write.dmg"
# Finder only addresses disks mounted under /Volumes.
mounted=true
hdiutil attach "$temp/read-write.dmg" -mountpoint "$mount_dir" -nobrowse -noautoopen
# Layout is optional when Finder scripting is unavailable.
osascript "$(dirname "$0")/dmg-layout.applescript" Noren Noren.app || true
sync
hdiutil detach "$mount_dir" || hdiutil detach "$mount_dir" -force
mounted=false
hdiutil convert "$temp/read-write.dmg" -format UDZO -imagekey zlib-level=9 -ov -o "$2"
codesign --force --timestamp --sign 'Developer ID Application: Yuya Fujiwara (QYP65434UW)' "$2"

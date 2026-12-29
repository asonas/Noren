# Noren の版を公開する

版と build 番号は `apps/macos/Version.xcconfig` だけで管理する。署名付き tag と、その commit から作った DMG、ZIP、appcast を同じ GitHub Release に置く。
アプリは `https://github.com/asonas/Noren/releases/latest/download/appcast.xml` を読み、そこに書かれた ZIP で更新する。リポジトリは公開が必要。
旧名の Sansaku から更新できるように、Bundle ID と Sparkle の署名鍵のアカウントは `as.ason.Sansaku` のまま使う。0.2.0 と 0.3.0 は、リポジトリの旧名 `asonas/Sansaku` の住所を読み、GitHub の転送で更新が届く。転送が切れるので、この名前のリポジトリを新しく作らない。

## 配布するファイル

| ファイル | 用途 | 作るコマンド |
|---|---|---|
| `build/release.noindex/<版>/Noren.dmg` | 初回インストール | `mise run release` |
| `build/release.noindex/<版>/Noren-<版>.zip` | Sparkle の更新 | `mise run release` |
| `build/release.noindex/<版>/appcast.xml` | 版、ダウンロード先、更新署名の通知 | `mise run release` |
| `build/release.noindex/<版>/commit` | ビルドした commit と origin の tag の照合 | `mise run release` |

ZIP には Developer ID で署名し、公証して staple した arm64 の `Noren.app` が入る。初回は DMG を開き、Noren.app を Applications に入れる。DMG も Developer ID で署名し、公証して staple する。

旧名の `Sansaku.app` から Sparkle で更新すると、表示名と実行ファイル名は `Noren` に変わり、インストール先のファイル名は `Sansaku.app` のまま残る。

## 1 台に 1 回すること

- login keychain に `Developer ID Application: Yuya Fujiwara (QYP65434UW)` の証明書と秘密鍵を入れる。
- `xcrun notarytool store-credentials YoruMimizukuNotary --team-id QYP65434UW` で Apple ID とアプリ用パスワードを保存する。同じチームの既存 profile も使える。別名なら `NOTARY_PROFILE` を指定する。
- Xcode と XcodeGen を用意する。配布は `DEVELOPER_DIR=/Applications/Xcode.app/Contents/Developer` を使う。公開には認証済みの `gh` と `ax` が必要。
- Sparkle の道具は `build/release.noindex/derived/SourcePackages/artifacts/sparkle/Sparkle/bin` を使う。最初は `scripts/build-release.sh build/release.noindex/setup` で取得する。
- 更新に署名する鍵を login keychain に入れる。鍵は 1 つだけで、入れてあるアプリが信頼している。別の Mac では作り直さず、控えを `generate_keys --account as.ason.Sansaku -f <file>` で読み込む。公開鍵は `project.yml` の `UPDATE_PUBLIC_KEY`。
- 控えは `generate_keys --account as.ason.Sansaku -x <file>` で作り、リポジトリの外の安全な場所に置く。
- `generate_appcast` と `sign_update` が初めて鍵を読む時に、macOS が Keychain の許可を 1 回ずつ聞く。「常に許可」を選ぶ。Sparkle の版を上げた後にも聞かれる。

DMG の Finder での並べ替えには GUI のログインが必要で、初回は macOS が Finder の操作の許可を聞くが、GUI や許可がなくても DMG は作れる。

## 毎回の手順

1. `mise run bump <x.y.z>` で版を変える。build 番号も 1 増える。`Version.xcconfig` を含む変更を commit する。
2. ビルドする commit に署名付き tag を付けて origin に送る。

   ```bash
   git tag -s v<x.y.z> -m "Noren <x.y.z>"
   git push origin main v<x.y.z>
   ```

3. 作業ツリーが空の状態で `mise run release` を実行する。署名検証と公開鍵の照合、アプリの公証と staple、DMG の作成・署名・公証・staple と検証、ZIP の作成と unzip での検証、appcast の作成と署名検証が走る。同じ版の出力フォルダは作り直される。
4. `build/release-notes-<x.y.z>.md` に利用者向けの変更を書く。
5. `mise run publish` を実行する。origin の tag がビルドした commit を指すことと公開リポジトリであることを確認し、DMG、ZIP と appcast を添付した最新 Release を公開する。ログインなしで appcast を取り直し、手元と一致するまで最大 1 分待つ。
6. インストール済みの旧版で「アップデートを確認…」から新版を選び、置換と再起動を確認する。

## 失敗したとき

- 開こうとすると「壊れているため開けません」と出る場合は、ZIP に `._` で始まるファイルが入っていないかを見る。unzip などで展開するとアプリの中に残り、署名が合わなくなる。ZIP は `ditto` に `--norsrc --noextattr` を付けて作り、`scripts/check-release-zip.sh <ZIP>` で確かめる。0.2.0 と 0.3.0 の ZIP には入っている。
- 開こうとすると「Appleは、…検証できませんでした」と出る場合は、`spctl -a -vv <Noren.app>` と `find <Noren.app> -type l` を見る。公開したアプリにはシンボリックリンクが 6 個ある。リンクを写さない方法で展開や固め直しをすると失われ、macOS 27.2.1 ではこの表示になる。公証していないビルドでも同じ表示になる。
- 署名検証で止まる場合は Developer ID、team `QYP65434UW`、hardened runtime、Release の entitlements と Sparkle helper の署名を確認する。
- 公開鍵が違う場合は、keychain の鍵が別の物になっている。控えを読み込み直す。鍵を失った時だけ、新しい鍵を作って `UPDATE_PUBLIC_KEY` を替える。Sparkle は Developer ID の署名が前の版と同じなら、鍵の交代を受け入れる。Developer ID と鍵を同じ版で替えると、更新できなくなる。
- 公証で 403 と契約更新の案内が出る場合は Apple Developer の Account Holder が https://developer.apple.com/account で契約に同意する。
- 公証の不受理は出力フォルダの、アプリなら `notary.json`、DMG なら `notary-dmg.json` を読み、`xcrun notarytool log <submission-id> --keychain-profile "${NOTARY_PROFILE:-YoruMimizukuNotary}"` で調べる。
- 公開の事前確認で止まる場合は、表示された不足ファイル、visibility、origin の tag を直す。
- Release 作成後に appcast の一致確認だけが失敗した場合は、公開 URL と Release の添付、latest の指定を確認する。同じ tag の Release をもう一度作らない。

## 覚えておくこと

- 開発用ビルド (`build:noren`、Apple Development 署名) で保存した konpeito のトークンを、配布版 (Developer ID 署名) が初めて読む時は、macOS が Keychain の許可を 1 回聞く。「常に許可」を選ぶと、その後の更新では聞かれない。
- アプリは更新を知らせ、利用者が選ぶとインストールする。通常のアプリ設定には `SUAutomaticallyUpdate` を置かない。
- Sparkle は build 番号で比較し、古い版へ戻さない。悪い版を出したら、修正版を大きい build 番号で出す。
- Sparkle、署名、書き出し方を変えたら `mise run check:update` を実行する。`build/update-check.noindex/` に 0.0.1 と 0.0.2 を作り、localhost と一時 Ed25519 鍵で実際の置換と起動を確認する。公開、公証、Sparkle の keychain 鍵は使わない。アプリの書き出しには設定済みの Developer ID 署名環境が必要。
- 更新確認には GUI のログインセッションが必要。専用 bundle ID `as.ason.SansakuUpdateCheck` を使い、本物の保存先に触れない。終了時に専用の defaults と Library 内の保存先だけを消す。失敗時は段階と server の要求一覧を読む。
- Sparkle は `project.yml` の exactVersion で固定する。配布スクリプトの道具も同じ derived data 内の Sparkle を使う。

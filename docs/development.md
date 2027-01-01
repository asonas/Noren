# Noren を開発する

macOS 15 以上、Xcode、mise、XcodeGen 2.46 以上、Node.js が必要。

## アプリ

- `Noren` は konpeito の記事を選んで元のページを読むアプリ。記事を選ぶと、内蔵したブラウザ (WKWebView) に元のページが出る。フィードの取得、未読、星は [konpeito](https://github.com/shikakun/konpeito) に任せる。konpeito 側は変更しない。
- `NorenLoginCheck` は、内蔵ブラウザのログインが終了後も残るかを手で確認する段階 0 のアプリ。

両アプリのサイトログインの保存先は別々。

## コマンド

- `mise run generate`: Xcode プロジェクトを生成する。
- `mise run bump <x.y.z>`: 版を書き換え、build 番号を 1 増やす。
- `mise run release`: 署名と公証を行い、配布用 DMG、ZIP と appcast を作る。
- `mise run publish`: DMG、ZIP と appcast を GitHub Releases に公開する。
- `mise run check:update`: localhost で旧版から新版への置換と起動を確かめる。
- `mise run build:noren`: アイコンを組み込んだ `build/derived.noindex/Build/Products/Release/Noren.app` を作る。旧コマンドの `mise run build:sansaku` も使える。
- `mise run run:local`: 使い捨ての konpeito と、localhost にだけつながる確認用の NorenLocal を起動する。本物の Noren の接続とログインには触れない。
- `mise run build:login-check`: Release を `build/` に作る。
- `mise run test:shared`: URL 入力とサイトデータ削除、接続先を変えた時のトークンの扱い、キー操作と既定のブラウザに渡す URL のテストを実行する。ウィンドウが要るテストは、`apps/sharedTests/PageTestHelpers.swift` の `pageTestWindow` で作る。作業中の画面には出ない。ボタンを本当にクリックするテストだけは `takesClicks: true` を付け、透明なウィンドウを一番奥に出す。
- `mise run test:core`: API と一覧モデル、Keychain のテストを実行する。
- `mise run test:konpeito`: 手元の konpeito のコピーを起動して core をテストする。既定の参照元は `~/ghq/github.com/shikakun/konpeito`。依存関係をインストール済みのコピーを用意し、別の場所なら `KONPEITO_SOURCE` で指定する。DB は `build/local-konpeito` 内に作り直す。
- `mise run check:login-persistence`: localhost だけで、通常終了と強制終了を各 3 回確認する。試行ごとに一時ホームを使い、終了時に片付ける。

版の公開に必要な準備と手順は [release.md](release.md) を参照する。

## ログインが残るかを手で確認する

`build/derived.noindex/Build/Products/Release/NorenLoginCheck.app` を開き、自分で note.com にログインして、通常終了、強制終了、Mac の再起動の後にログインが残るかを確認する。自動確認は Mac の再起動や note.com のログインそのものを検証しない。開始 URL は実行ファイルへの `-startURL <url>` でも指定できる。

## フォルダ

`apps/macos` は本体の画面、`apps/shared` は共通のブラウザとキー判定、`apps/adblock` は広告ブロックの拡張の取得と実行、`apps/login-check` は確認用の画面、`apps/sharedTests` は共通部品のテスト。`apps/windows` は Windows 版で、開発の仕方は [apps/windows/README.md](../apps/windows/README.md) にある。`rules` は、既読の決まりと入力欄の見分け方を macOS 版と Windows 版の両方のテストが読むためのデータ。`core` は KonpeitoAPI と ReaderCore の local package。`scripts` は手元の konpeito、永続化と更新の確認、版の公開に使う。アイコンは `apps/macos/Noren.icon` で、Icon Composer で開ける。`project.yml` から `Sansaku.xcodeproj` と Info.plist を生成し、Info.plist は管理対象にする。

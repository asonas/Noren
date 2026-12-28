# Sansaku

元のページをそのまま開いて読む、macOS の RSS リーダー。自分用に作っている。Sansaku は仮の名前。

- 記事を選ぶと、内蔵したブラウザ (WKWebView) に元のページが出る。
- フィードの取得、未読、星は [konpeito](https://github.com/shikakun/konpeito) に任せる。konpeito 側は変更しない。

## 決まり

- サイトへのログインは、このアプリ専用の保存先に置き、端末の外に出さない。
- cookie の値を読む機能、ほかのブラウザから cookie を移す機能は作らない。
- User-Agent を偽らない。
- 人が開いたページを 1 つずつ表示する。有料記事の保存、まとめての取得、AI への送信はしない。
- konpeito のトークンは Keychain に置き、konpeito のホストにだけ送る。

## 作り方

段階 0 の `SansakuLoginCheck` は、内蔵ブラウザのログインが終了後も残るかを手で確認するアプリ。macOS 15 以上、Xcode、mise、XcodeGen 2.46 以上、Node.js が必要。

- `mise run generate`: Xcode プロジェクトを生成する。
- `mise run build:login-check`: Release を `build/` に作る。
- `mise run test:shared`: URL 入力とサイトデータ削除のテストを実行する。
- `mise run check:login-persistence`: localhost だけで、通常終了と強制終了を各 3 回確認する。試行ごとに一時ホームを使い、終了時に片付ける。

`build/derived.noindex/Build/Products/Release/SansakuLoginCheck.app` を開き、自分で note.com にログインして、通常終了、強制終了、Mac の再起動の後にログインが残るかを確認する。自動確認は Mac の再起動や note.com のログインそのものを検証しない。開始 URL は実行ファイルへの `-startURL <url>` でも指定できる。

`apps/shared` は本体でも使うブラウザと URL 変換、`apps/login-check` は確認用の画面、`apps/sharedTests` は共通部品のテスト、`scripts` はローカルの永続化確認を置く。`project.yml` からプロジェクトと Info.plist を生成し、Info.plist は管理対象にする。

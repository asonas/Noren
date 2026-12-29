# Noren

元のページをそのまま開いて読む、macOS の RSS リーダー。自分用に作っている。

- 記事を選ぶと、内蔵したブラウザ (WKWebView) に元のページが出る。
- フィードの取得、未読、星は [konpeito](https://github.com/shikakun/konpeito) に任せる。konpeito 側は変更しない。

## 入れ方

macOS 15 以降の Apple シリコンの Mac と、自分の konpeito が必要。
[Noren.dmg](https://github.com/asonas/Noren/releases/latest/download/Noren.dmg) をダウンロードして開き、Noren.app を「アプリケーション」に入れる。
その後の更新は Noren メニューの「アップデートを確認…」からできる。

## 決まり

- サイトへのログインは、このアプリ専用の保存先に置き、端末の外に出さない。
- cookie の値を読む機能、ほかのブラウザから cookie を移す機能は作らない。
- User-Agent を偽らない。
- 表示するのは人が開いたページだけ。先に読み込むのは一覧の次の 2 件までで、設定で切れる。有料記事の保存、まとめての取得、AI への送信はしない。
- konpeito のトークンは Keychain に置き、konpeito のホストにだけ送る。
- 広告と追跡のブロックは、設定でオンにした時だけ動く。使う [uBlock Origin Lite](https://github.com/uBlockOrigin/uBOL-home) は Noren に同梱せず、公式の GitHub Releases から HTTPS で取り、そこに示された SHA-256 と一致した物だけを動かす。

## 作り方

macOS 15 以上、Xcode、mise、XcodeGen 2.46 以上、Node.js が必要。
`Noren` は konpeito の記事を選んで元のページを読むアプリ。左の列には、すべて、未読、ブックマーク、おすすめと、タグごとのフィードが並ぶ。konpeito の設定「未読の記事があるフィードだけ表示する」にも従う。既読は konpeito に書く。星と閲覧記録は書かない。
`NorenLoginCheck` は、内蔵ブラウザのログインが終了後も残るかを手で確認する段階 0 のアプリ。

- `mise run generate`: Xcode プロジェクトを生成する。
- `mise run bump <x.y.z>`: 版を書き換え、build 番号を 1 増やす。
- `mise run release`: 署名と公証を行い、配布用 DMG、ZIP と appcast を作る。
- `mise run publish`: DMG、ZIP と appcast を GitHub Releases に公開する。
- `mise run check:update`: localhost で旧版から新版への置換と起動を確かめる。
- `mise run build:noren`: アイコンを組み込んだ `build/derived.noindex/Build/Products/Release/Noren.app` を作る。旧コマンドの `mise run build:sansaku` も使える。
- `mise run run:local`: 使い捨ての konpeito と、localhost にだけつながる確認用の NorenLocal を起動する。本物の Noren の接続とログインには触れない。
- `mise run build:login-check`: Release を `build/` に作る。
- `mise run test:shared`: URL 入力とサイトデータ削除のテストを実行する。
- `mise run test:core`: API と一覧モデル、Keychain のテストを実行する。
- `mise run test:konpeito`: 手元の konpeito のコピーを起動して core をテストする。既定の参照元は `~/ghq/github.com/shikakun/konpeito`。依存関係をインストール済みのコピーを用意し、別の場所なら `KONPEITO_SOURCE` で指定する。DB は `build/local-konpeito` 内に作り直す。
- `mise run check:login-persistence`: localhost だけで、通常終了と強制終了を各 3 回確認する。試行ごとに一時ホームを使い、終了時に片付ける。

版の公開に必要な準備と手順は [docs/release.md](docs/release.md) を参照する。

`build/derived.noindex/Build/Products/Release/NorenLoginCheck.app` を開き、自分で note.com にログインして、通常終了、強制終了、Mac の再起動の後にログインが残るかを確認する。自動確認は Mac の再起動や note.com のログインそのものを検証しない。開始 URL は実行ファイルへの `-startURL <url>` でも指定できる。

`apps/macos` は本体の画面、`apps/shared` は共通のブラウザとキー判定、`apps/adblock` は広告ブロックの拡張の取得と実行、`apps/login-check` は確認用の画面、`apps/sharedTests` は共通部品のテスト。`core` は KonpeitoAPI と ReaderCore の local package。`scripts` は手元の konpeito、永続化と更新の確認、版の公開に使う。アイコンは `apps/macos/Noren.icon` で、Icon Composer で開ける。`project.yml` から `Sansaku.xcodeproj` と Info.plist を生成し、Info.plist は管理対象にする。

Noren は最初に接続先とアクセストークンを設定する。あとから Command+, で変更できる。`j` と `k` で記事を選び、`r` または Command+R で一覧を読み直す。両アプリのサイトログインの保存先は別々。戻る、進む、再読み込みとサイト名は、ページの下の帯にある。表示メニューの「サイドバーを表示/非表示」(Control+Command+S) か、信号ボタンの近くのボタンで左の列を開け閉めできる。

設定 (Command+,) の「次の 2 件を先に読み込む」で、一覧の次の 2 件までを近い順に 1 件ずつ先に読み込む機能を切り替えられる。読める本数に限りがあるサイトでは、先に読んだ分も読んだ本数に数えられる事がある。

設定の「広告と追跡をブロックする」をオンにすると、uBlock Origin Lite を取って準備し、元のページの広告と追跡を止める。macOS 15.6 以降で使え、それより前では設定に出ない。

- 準備が終わるまで記事は待たせず、ブロックなしで表示する。準備が終わると、先に読み込んだページは開き直す。表示中のページは勝手に読み直さず、再読み込みした時から変わる。
- ページの下の帯にある盾のボタンで、表示中のサイトだけブロックを外せる。
- 新しい版は 7 日ごとに調べ、次に起動した時から使う。取れない時や動かない時は、前の版を使い続ける。
- オフにすると止まり、「取った物を消す」で取ったファイルと変換した規則を消せる。

`m` で既読と未読を切り替える。konpeito の設定「記事を開いたら既読にする」が入っていれば、元のページが表示されて 1 秒たった記事を既読にする。サーバーの一時的な失敗 (500 番台) のページと、何も表示できなかった記事は未読のまま残る。書けなかった既読は、次に書けた時か一覧を読み直した時に送り直す。

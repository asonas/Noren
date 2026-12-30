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

## くわしい説明

キー操作と設定は [docs/usage.md](docs/usage.md)、作り方と確認用のコマンドは [docs/development.md](docs/development.md)、版の公開に必要な準備と手順は [docs/release.md](docs/release.md) を参照する。

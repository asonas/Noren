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

<p align="center">
  <img src="docs/images/icon.png" width="128" height="128" alt="藍から朱に染めたのれんに、開いた本の印を付けたNorenのアイコン">
</p>

<h1 align="center">Noren</h1>

<p align="center">書いた人が作ったページのまま記事を読む、macOSのRSSリーダー</p>

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/images/reader-dark.png">
    <img src="docs/images/reader-light.png" alt="Norenの画面。左からフィード、記事の一覧、選んだ記事の元のページが3列に並び、ページの下に戻る、進む、再読み込みのボタンがある">
  </picture>
</p>

一覧から記事を選ぶと、その記事の元のページがNorenの中に開きます。本文だけを抜き出さないので、書体も、色も、写真の置き方も、書いた人が決めたまま読めます。

- `j`を押すと次の記事、`k`を押すと前の記事が開きます。
- 読んでいる間に次の2件を読み込んでおくので、記事を移った時の待ち時間が短くなります。
- 記事のページでサイトにログインすると、Norenを開き直した後もログインしたまま読めます。
- ページの広告と追跡をブロックできます。設定でオンにすると動き、macOS 15.6以降で使えます。

## 必要な物

- macOS 15以降を入れた、AppleシリコンのMac
- 自分の[konpeito](https://github.com/shikakun/konpeito)

konpeitoは、自分のCloudflareアカウントで動かす、1人用のフィードリーダーです。Norenはフィードの取得と未読の管理をkonpeitoに任せているので、konpeitoが無いと使えません。konpeitoを動かすには、Cloudflare Workersの有料プランが要ります。

## 入れ方

1. [Noren.dmg](https://github.com/asonas/Noren/releases/latest/download/Noren.dmg)をダウンロードして開き、Noren.appを「アプリケーション」に入れます。
2. Norenを開き、konpeitoのURLとアクセストークンを入れて「つなぐ」を押します。アクセストークンは、konpeitoの設定画面で発行できます。
3. 未読の記事が並んだら、`j`を押すと最初の記事が開きます。

その後の更新は、Norenメニューの「アップデートを確認…」からできます。

ほかのキー操作と設定は、[Norenの使い方](docs/usage.md)にあります。

## Norenが守る事

- サイトへのログインは、Noren専用の保存先に置き、Macの外に出しません。cookieの値を読む機能と、ほかのブラウザからcookieを移す機能は作りません。
- konpeitoのアクセストークンはKeychainに置き、自分のkonpeitoにだけ送ります。
- 表示するのは、自分で開いたページだけです。先に読み込むのは一覧の次の2件までで、設定で切れます。有料記事の保存、まとめての取得、AIへの送信はしません。
- サイトに対して、User-Agentを偽りません。
- 広告と追跡のブロックは、設定でオンにした時だけ動きます。使う[uBlock Origin Lite](https://github.com/uBlockOrigin/uBOL-home)はNorenに同梱せず、公式のGitHub ReleasesからHTTPSで取り、そこに示されたSHA-256と一致した物だけを動かします。

## 開発

Norenは、作者が自分用に作っているアプリです。作り方と確認用のコマンドは[docs/development.md](docs/development.md)、版の公開の手順は[docs/release.md](docs/release.md)にあります。

## ライセンス

Norenは[MIT License](LICENSE)で公開しています。同梱しているSparkleなどのライセンスは、[apps/macos/ThirdPartyNotices.txt](apps/macos/ThirdPartyNotices.txt)にあります。デザイン用の写真`design/assets/kyoto.jpg`はMIT Licenseの対象外で、撮影者と使用条件は[design/assets/README.md](design/assets/README.md)にあります。

# Windows 版の Noren を開発する

konpeito の記事を選んで元のページを読む、WinUI 3 と C# のアプリ。まだ配っていない。

できる事は、接続、左の列での範囲の選択 (すべて、未読、ブックマーク、おすすめ、タグ、フィード)、記事の一覧、元のページの表示、j / k / m / r、次の記事の先読み、1 秒表示した記事の既読、サイトのログインの保存。ブックマークを付ける事、検索、設定、広告ブロック、更新の確認、インストーラーはまだ無い。

画面の文言と並びは `design/screens` の `reader.elyx`、`reader-states.elyx` (A ミニマル)、`connection.elyx` に合わせる。色、行の高さ、部品は Windows の標準を使う。

## 必要な物

- Windows 10 2004 以上 (x64) と WebView2 Runtime
- .NET SDK 10

Visual Studio、開発者モード、パッケージの登録は要らない。

## コマンド

`apps/windows` で動かす。

- `dotnet run --project tests -c Release`: 通信、一覧、既読、ページの切り替え、接続のテストを実行する。窓は出ない。
- `dotnet publish app -c Release -o out/noren`: `out/noren/Noren.exe` を作る。
- `dotnet publish app -c Release -o out/noren-local -p:NorenLocal=true`: 開発用の `NorenLocal.exe` を作る。localhost にだけつながり、トークンは記憶の中だけに置く。

`NorenLocal.exe` は、環境変数 `KONPEITO_URL` と `KONPEITO_TOKEN` があれば、その konpeito に自動でつながる。`KonpeitoContractTests` も同じ 2 つがある時だけ動く。どちらも、`scripts/local-konpeito.mjs` が起動する使い捨ての konpeito で使う。

アプリのアイコンは macOS 版の `Noren.icon` から作る。元を変えたら、Mac でリポジトリの一番上から `node scripts/windows-icon.mjs` を動かし、`app/Assets` を作り直す。Icon Composer が要る。

## 窓を出して確かめる

`NorenLocal.exe --check <名前>` は、作り物の konpeito と記事を自分の中で用意して確かめ、自分で閉じる。`hand` のほかは窓が一番奥に出て、手前の作業を取らない。通れば終了コードは 0。

| 名前 | 確かめる事 |
| --- | --- |
| `keys` | 一覧、ページ、入力欄での j / k / m / r |
| `inputs` | `rules/input-focus.json` の入力欄の見分け方 |
| `responses` | `rules/reading.json` の応答と、既読になる時と、ならない時 |
| `credentials` | 資格情報マネージャーへの保存と削除 (試験用の名前だけを使う) |
| `connection` | 接続に失敗した後、別の接続先に変えると入力したトークンが消え、同じ接続先なら残る事 |
| `login-set`、`login-show` | cookie が次の起動でも残る事。この順に、同じ `NOREN_DATA` で動かす |
| `switch` | 記事を切り替えた時刻の記録。画面のコマは外の道具で数える。`NOREN_SWITCH_PAGES=late` で、中身が 300 ミリ秒遅れるページになる |
| `browser` | 新しい窓、ダウンロード、外のアプリ、ダイアログ、ページが落ちた時など 14 件。`NOREN_ONLY` に名前をコンマで並べると、その分だけ動かす |
| `sidebar` | 左の列の並び、未読の数、範囲の切り替え、アイコン、開け閉め、接続に失敗した時に元の記事へ戻れる事 |
| `titlebar` | 題の帯の位置、OS が帯と見なす事、ダブルクリックでの最大化、最大化した時に切れない事。明るい色と暗い色で場面を出す |
| `no-runtime` | WebView2 を用意できない時に、原因がページの下の帯に出る事 |
| `look` | 画面の見た目。明るい色と暗い色で場面を順に出し、名前を記録に書くので、外の道具で窓を撮る |
| `hand` | 日本語入力と、右上の帯をつかんで窓を動かせる事を人が確かめる窓。手前に出て、閉じるまで残る |
| `hand-rehearsal` | `hand` の道筋。変換とキーを模して最後まで通す |

使う環境変数は、結果を書く `NOREN_LOG`、保存先を変える `NOREN_DATA`、`rules` の場所を渡す `NOREN_RULES`。

## フォルダ

- `core`: 通信、一覧と既読、ページの切り替えの順番、接続。WinUI に頼らない。
- `app`: 画面。`app/Scripts` はページに入れるスクリプト、`app/Local` は `NorenLocal` だけに入る確認。
- `tests`: `core` のテスト。
- リポジトリの `rules`: macOS 版と同じ動きになる事を、両方のテストで確かめるデータ。

## 変える前に知っておく事

- 題の帯は、`SetTitleBar` に渡した `TitleStrip` の四角だけ。読む画面ではページの上だけに置き、接続画面では窓の幅いっぱいに置く。
- ページは、描き終わるまで前のページの下に置く。WebView2 の部品は、最初のコマが出るまでテーマの無地を見せるので、先に上へ出すとちらつく。前のページを閉じるのは、「ページを開きます」の覆いが画面に出てから。WebView2 の部品は外すとすぐ消えるが、XAML の描いた物は遅れて画面に出る。`CompositionTarget.Rendered` は画面に変化が無いと来ないので、待つ時は `Rendering` を使う。
- j などのキーは、自分のスレッドの `WH_GETMESSAGE` フックで受ける。日本語入力が入っている間、キーは `VK_PROCESSKEY` に変わって届くので、走査コードから元のキーに戻す。`NOREN_KEYS=script` にすると、ページのスクリプトで受ける方法に替わる。
- トークンは資格情報マネージャーの `Noren:<konpeito の URL>` に入れる。ファイルと記録には書かない。

Windows と macOS で、読む操作の決まりを揃えるための共通データです。
reading.json は先読み数、表示待ち、HTTP 応答、既読操作の期待値を持ちます。
core の ReadingRulesTests と Windows の ReadingRulesTests が scenarios を読みます。
apps/sharedTests の ReadingRulesTests が先読み数、表示待ち、HTTP 応答を確認します。
input-focus.json は HTML とフォーカス操作、編集中かどうかの期待値を持ちます。
apps/sharedTests の InputFocusRulesTests が WKWebView と WebInputFocus で確認します。
各試験は自身のソースファイルからリポジトリの根をたどって読みます。
reload の pending は、書き込み待ちの途中で期待値を確認する指定です。
finishWrite は未完了の書き込みを送信順に一つ完了させます。

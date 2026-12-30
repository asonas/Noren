// Contract: feeds 1...4 have 55, 7, 3, 0 unread items (65 total).
// Tags are returned as 2, 1; tag 1 has 62 unread, tag 2 has 55.
// Settings enable unread_only_feeds.
// Unread IDs are 1...65; ID 65 has no URL. IDs 66...69 are read.
// Starred IDs are 3, 60, 66. Recommendations are 10, 57, 64; read ID 66 is excluded.
// Feeds 1 and 2 have SVG and PNG icons; feeds 3 and 4 have none.
// Every pair shares published_at, exercising the cursor's ID tie breaker.
// Keep an unread page boundary inside a timestamp pair to catch cursor omissions.
export const feedNames = ['雨粒の手帖', '灯台の台所', '余白の散歩道', '小窓の植物園'];

const titles = [
  ['雨音を待つ午後の窓', '手帖にはさんだ落ち葉', '冬の窓辺で雨音を聞きながら手帖を開く静かな午後', '雨上がりの窓を開ける',
    '冬の光を手帖に残す', '水たまりに映る枝先', '小雨の日の机まわり', '窓辺で季節を数える',
    '夜の雨と読み返す手帖', '風の向きが変わる朝', '薄い雲の下の洗濯物', '雨粒がほどける夕方',
    '冷たい窓と温かな部屋', '余白に書いた天気のこと', '軒先から聞こえる雨音', '日暮れが早くなるころ',
    '傘を干した日の覚え書き', '窓ガラスを伝う小さな川', '季節の境目の曇り空', '朝露の残る窓の外',
    '雨待ちの空を眺める', '手帖を閉じる前のひと息', '遠い雨雲と夕方の光', '木の葉が揺れる窓辺',
    '雨の日に整える引き出し', '静かな午後の空模様', '曇り空と白いカーテン', '小さな晴れ間の記録'],
  ['窓辺の湯気と朝ごはん', '海風の朝に焼くパン', '豆の煮込みを温める', '台所に並ぶ保存びん',
    '干した野菜の甘い香り', '小鍋で煮る冬の果物', '夕方のスープを仕込む'],
  ['路地の先にある石の階段', '坂の途中で見上げる窓', '古い建物の影をたどる'],
  ['小さな鉢で迎える朝', '新しい葉が開くまで', '種まきの土をならす', '窓に向けて鉢を回す'],
];
const pairOrder = [28, 1, 31, 2, 32, 3, 29, 4, 30,
  ...Array.from({ length: 23 }, (_, index) => index + 5), 0, 33, 34];
const feedForID = id => id <= 55 ? 1 : id <= 62 ? 2 : id <= 65 ? 3 : id - 65;
const publishedAt = id => 1798000000 - pairOrder.indexOf(Math.floor(id / 2)) * 12 * 3600;
const chronologicalIDs = Array.from({ length: 69 }, (_, index) => index + 1)
  .sort((a, b) => publishedAt(b) - publishedAt(a) || b - a);
function articleTitle(feed, id) {
  const index = chronologicalIDs.filter(item => feedForID(item) === feed).indexOf(id);
  return titles[feed - 1][Math.max(0, index) % titles[feed - 1].length];
}

const rainIcon = '<svg xmlns="http://www.w3.org/2000/svg" width="32" height="32" viewBox="0 0 32 32"><rect width="32" height="32" rx="7" fill="#dfedf1"/><path d="M16 4C13 10 7 15 7 21a9 9 0 0 0 18 0c0-6-6-11-9-17Z" fill="#39758c"/><path d="M11 21a5 5 0 0 0 5 5" fill="none" stroke="#bce0e9" stroke-width="2" stroke-linecap="round"/></svg>';
const kitchenIcon = 'iVBORw0KGgoAAAANSUhEUgAAACAAAAAgCAYAAABzenr0AAAAkUlEQVR4nGN48Prp/4HEDKMOIFfjllRPFExXB6BbTokjSHIALospcQjRDiDWclIdQXIUOCbl4sU0TwMwi75caEDBow6guwMGLA2A8K/Pt7BicswadQDJDsBlObmOGFoOGNC6YNQBg8IBA54ICVlOjiOGrgPQKyGyHVA0b/l/YjGxDiDFzFEHkOQAWuBRBwy4AwAxeF1MLBPcqQAAAABJRU5ErkJggg==';

export function seedSQL(tokenHash, articlePort) {
  const quote = value => value === null ? 'NULL' : `'${String(value).replaceAll("'", "''")}'`;
  const statements = [
    `INSERT INTO settings (key,value) VALUES ('user_handle','"11111111-1111-4111-8111-111111111111"'),('default_sort','"desc"'),('unread_only_feeds','true');`,
    `INSERT INTO api_tokens (name,secret_hash,created_at) VALUES ('Sansaku local',${quote(tokenHash)},1798000000);`,
    `INSERT INTO tags (id,name,sort_index,created_at) VALUES (1,'暮らし',20,1798000000),(2,'風景',10,1798000000);`,
  ];
  for (let id = 1; id <= 4; id++) {
    statements.push(`INSERT INTO feeds (id,feed_url,site_url,title,custom_title,next_fetch_at,created_at) VALUES (${id},'http://127.0.0.1:${articlePort}/feed/${id}','http://127.0.0.1:${articlePort}/blog/${id}',${quote(feedNames[id - 1])},${quote(id === 1 ? '雨の日の手帖' : null)},4102444800,1798000000);`);
  }
  statements.push('INSERT INTO feed_tags (feed_id,tag_id) VALUES (1,1),(1,2),(2,1),(4,2);');
  for (let id = 1; id <= 69; id++) {
    const feed = feedForID(id);
    const title = articleTitle(feed, id);
    statements.push(`INSERT INTO items (id,feed_id,guid_hash,url,title,published_at,crawled_at,content_hash,is_read) VALUES (${id},${feed},'local-${id}',${quote(id === 65 ? null : `http://127.0.0.1:${articlePort}/articles/${feed}/${id}`)},${quote(title)},${publishedAt(id)},1798000000,'content-${id}',${id > 65 ? 1 : 0});`);
  }
  statements.push('UPDATE items SET is_starred=1 WHERE id IN (3,60,66);');
  statements.push("INSERT INTO preference_versions (id,body,source,status,created_at,activated_at) VALUES (1,'Local preferences','manual','active',1798000000,1798000000);");
  statements.push('INSERT INTO item_scores (item_id,version_id,score,scored_at) VALUES (10,1,0.9,1798000000),(57,1,0.8,1798000000),(64,1,0.1,1798000000),(66,1,0.95,1798000000);');
  const svg = Buffer.from(rainIcon).toString('hex');
  const png = Buffer.from(kitchenIcon, 'base64').toString('hex');
  statements.push(`UPDATE feeds SET icon=X'${svg}',icon_mime='image/svg+xml' WHERE id=1;`);
  statements.push(`UPDATE feeds SET icon=X'${png}',icon_mime='image/png' WHERE id=2;`);
  return statements.join('\n');
}

const blogs = [
  {
    description: '窓の外と、手帖の余白から。', accent: '#38657a', darkAccent: '#a1c8d6',
    background: '#f1f4f3', darkBackground: '#202b30',
    sections: [
      ['窓のそばで', [
        '窓辺の椅子を少し引き、外の明るさを眺める。部屋にいると見過ごしてしまう空の色も、こうして腰を落ち着けると、いくつもの淡い層になっている。',
        'ガラスには拭いた跡が細く残っていた。その向こうで枝が揺れるたび、部屋の静けさにも小さな動きが生まれる。天気をひと言で書くのは、案外むずかしい。',
        '手帖の端に、目に留まったものを短く書いた。文章にするほどでもないことだけれど、あとで読み返すと、その日の空気を思い出す手がかりになる。',
      ]],
      ['余白に残すもの', [
        '去年の同じ季節のページを開くと、薄い鉛筆の線があった。何を待ちながら引いた線だったのかは忘れたのに、紙をなでた指の感触は覚えている。',
        '季節は大きな出来事より、窓を閉める時刻や、机に差し込む光の長さに表れるらしい。毎日同じ場所にいるからこそ気づける変化もある。',
        '書き足すことがなくなったところで、今日はおしまいにした。残った余白は埋めずにおく。次にこのページを開くとき、今とは違う景色が見えるかもしれない。',
      ]],
    ],
  },
  {
    description: '海風の届く台所で、日々のごはんを。', accent: '#80513b', darkAccent: '#e0b398',
    background: '#f8f3e9', darkBackground: '#2c2925',
    sections: [
      ['窓辺に朝の支度', [
        '鍋のふたを取ると、白い湯気が窓のほうへ流れていった。海の見える小さな食卓に、温めた豆のスープとパンを並べる。今日はここで、ゆっくり朝ごはんを食べることにした。',
        '昨夜のうちに煮ておいた豆は、ひと晩たつと煮汁になじんでいる。小鍋に移して弱火にかけ、水を少し足す。木べらで底をなぞると、台所にやわらかな香りが広がった。',
        'パンは厚めに切って、表面が軽く色づくまで焼いた。端をひとかけ折ってスープに浸すと、かりっとしたところと、汁を含んだところが一緒に口に入る。朝はこのくらいの支度がちょうどいい。',
      ]],
      ['湯気の向こうの海', [
        '窓の向こうには、淡い色の海と灯台が見える。風の強い日は波の音がここまで届くけれど、今朝聞こえるのは、匙が器に触れる小さな音ばかりだった。',
        '湯気は光の中でほどけて、すぐに見えなくなる。食べる手を止めて眺めていると、スープが少し冷めた。もうひと口すくったら、豆の甘みがさっきよりよく分かった。',
        '食器を流しに運び、残りのスープは昼のために取り分けた。窓を細く開けると、冷たい海風が入ってくる。布巾を干してから、空になった食卓をもう一度眺めた。',
      ]],
    ],
  },
  {
    description: '歩く速さで見つけた、町の余白。', accent: '#686048', darkAccent: '#cec19d',
    background: '#f4f1e8', darkBackground: '#2b2b26',
    sections: [
      ['曲がり角の向こう', [
        'いつもの道から一本それるだけで、歩く速さが変わった。路地の奥にはやわらかな影がたまり、表通りの音も少し遠くに聞こえる。行き先は決めず、そのまま先へ進んだ。',
        '坂に沿って並ぶ建物は、窓の高さが一軒ずつ違う。立ち止まって見上げると、古い木枠の継ぎ目や、壁を塗り直した跡が目に入った。',
        '足もとの石には浅いくぼみがあった。長い間ここを通った人のことを考えながら、段差を確かめて歩く。急いでいる日には、きっと気づかなかったと思う。',
      ]],
      ['振り返って見える道', [
        '道の途中で振り返ると、さっき通った角が思ったより近くに見えた。建物の影が重なり、進んでくるときとは違った形の景色になっている。',
        '写真を撮ろうとしたものの、しばらくそのまま眺めることにした。壁の色や風の冷たさを、ひとつずつ覚えて帰りたい日もある。',
        '広い道に戻るころには、歩き始めたときより肩が軽くなっていた。次は逆向きから来てみよう。小さな遠回りが、またひとつ増えた。',
      ]],
    ],
  },
  {
    description: '小さな鉢と、育つ時間の記録。', accent: '#4c6950', darkAccent: '#adcaaa',
    background: '#eff3e9', darkBackground: '#242e27',
    sections: [
      ['土に触れる朝', [
        '朝の支度を終えてから、窓辺の鉢をひとつずつ見て回った。同じ場所に並んでいても、土の乾き方は少しずつ違う。指先で表面を確かめるところから始める。',
        '葉に積もった細かなほこりを、湿らせた布でそっと拭いた。光を受ける角度が変わると、緑の中に薄い色の筋が見える。小さな葉にもずいぶん表情がある。',
        '道具を置く場所が狭くなってきたので、受け皿の間を少し空けた。鉢を動かしたあとの丸い跡を拭き取ると、窓辺全体が明るくなったように感じる。',
      ]],
      ['待つ時間も手入れ', [
        'すぐに変化が見えない日もある。それでも前の記録と見比べると、葉の向きや土の色に違いがある。毎日見ているつもりでも、気づくのは少しあとだ。',
        '水を足したくなるところで一度手を止めた。乾くまで待つことも、ここでは大切な手入れになる。鉢の重さを確かめて、今日はそのままにしておいた。',
        '使った道具を洗い、布を窓のそばに干す。椅子に戻って眺めると、さっき整えた鉢の間から光が差していた。明日の朝も、まずここを見に来ようと思う。',
      ]],
    ],
  },
];

const illustrations = [
  `<rect width="800" height="450" fill="#ccdfe1"/>
   <path d="M0 310Q180 250 360 310T800 280V450H0Z" fill="#8ca5a4"/>
   <path d="M80 0V360M400 0V360M720 0V360M80 180H720" stroke="#edf0e8" stroke-width="16"/>
   <g stroke="#7299aa" stroke-width="3" stroke-linecap="round"><path d="M145 48l-9 24m110 33-9 24m290-74-9 24m109 20-9 24m-430 77-9 24m290 24-9 24m89-58-9 24"/></g>
   <path d="M0 360H800V450H0Z" fill="#b8aa92"/>
   <path d="M230 384l176-15 129 46-185 21Z" fill="#f7f1df"/>
   <path d="M406 369l-7 58m-123-34 91-9m-67 23 67-8" stroke="#9bafa9" stroke-width="3"/>
   <path d="M590 332h72v53h-72Z" fill="#e9ebe1"/><path d="M662 342c35-5 35 32 0 29" fill="none" stroke="#e9ebe1" stroke-width="9"/>`,
  `<rect width="800" height="450" fill="#e7dcc5"/>
   <rect x="55" y="0" width="690" height="322" fill="#c6dde0"/>
   <path d="M55 151Q230 135 410 157T745 146V322H55Z" fill="#89afb5"/>
   <path d="M55 219Q210 205 355 226T745 211V322H55Z" fill="#759da5"/>
   <path d="M55 289Q220 243 363 289L455 322H55Z" fill="#839888"/>
   <path d="M539 235l13-119h36l13 119Z" fill="#f7f0db"/>
   <path d="M549 145h42l3 24h-48Z" fill="#b76f53"/>
   <path d="M548 99h44v22h-44Z" fill="#4b6c74"/>
   <path d="M541 99l29-19 29 19Z" fill="#b76f53"/>
   <path d="M558 104h24v12h-24Z" fill="#f2d18b"/>
   <path d="M564 209h12v26h-12Z" fill="#4b6c74"/>
   <g fill="none" stroke="#bdd1ce" stroke-width="3"><path d="M399 202h77m171-17h57m-276 69h60m143 18h64"/></g>
   <path d="M55 0v322h690V0M340 0v322" fill="none" stroke="#f6eedc" stroke-width="17"/>
   <path d="M0 325H800V450H0Z" fill="#bb9975"/>
   <path d="M0 341H800" stroke="#d5b994" stroke-width="5"/>
   <path d="M116 355l474-5 55 100H65Z" fill="#e8dac0"/>
   <ellipse cx="290" cy="399" rx="121" ry="30" fill="#c7b69a"/>
   <path d="M195 371q7 68 95 66t95-66Z" fill="#e5eee5"/>
   <ellipse cx="290" cy="371" rx="95" ry="24" fill="#f4f3df"/>
   <ellipse cx="290" cy="372" rx="80" ry="17" fill="#b8884e"/>
   <g fill="#e0c18a"><ellipse cx="257" cy="368" rx="9" ry="5"/><ellipse cx="294" cy="378" rx="9" ry="5"/><ellipse cx="320" cy="367" rx="9" ry="5"/></g>
   <g stroke="#71876a" stroke-width="3"><path d="m276 367 10 4m24 3 8-3"/></g>
   <ellipse cx="491" cy="399" rx="81" ry="24" fill="#f0eddb"/>
   <path d="M433 382q-2-30 30-34l64 10q32 9 21 37l-81 13Z" fill="#ab7146"/>
   <path d="M441 379q0-22 24-24l58 10q19 4 17 23l-73 13Z" fill="#dcba7e"/>
   <path d="m473 359-6 27m31-22-6 28m31-22-6 24" stroke="#f1d49c" stroke-width="5"/>
   <path d="M624 345h51v48q-26 19-51 0Z" fill="#527c80"/>
   <path d="M675 351c35-7 35 35 0 30" fill="none" stroke="#527c80" stroke-width="9"/>
   <g fill="none" stroke="#fbf4df" stroke-width="5" stroke-linecap="round"><path d="M261 337c-28-26 26-33 2-65m34 62c-23-24 24-36 5-66m345 63c-19-22 18-31 2-53"/></g>`,
  `<rect width="800" height="450" fill="#ded9c7"/>
   <path d="M300 0h210v450H300Z" fill="#c0c8bf"/>
   <path d="M0 0h290v450H0Z" fill="#b5a58c"/><path d="M510 0h290v450H510Z" fill="#d4bfa0"/>
   <path d="M0 0h290v45H0Zm510 0h290v60H510Z" fill="#7b8173"/>
   <g fill="#5e736d"><path d="M72 80h125v148H72Zm502 15h112v132H574Z"/></g>
   <path d="M134 80v148M72 154h125m433-59v132m-56-66h112" stroke="#e4d9bd" stroke-width="9"/>
   <path d="M300 450V266l210 41v143Z" fill="#a59e8c"/>
   <path d="m300 293 210 40m-210-6 210 40m-210-6 210 40m-210-6 210 40" stroke="#d7d1bb" stroke-width="9"/>
   <path d="M17 293h146v157H17Z" fill="#7b7968"/><path d="M723 264h77v186h-77Z" fill="#a68e72"/>`,
  `<rect width="800" height="450" fill="#dce6d2"/>
   <rect x="62" width="676" height="334" fill="#c6d5c4"/>
   <path d="M400 0v334M62 0v334h676V0" fill="none" stroke="#f0eddb" stroke-width="17"/>
   <path d="M0 343H800V450H0Z" fill="#b6a68a"/>
   <g stroke="#597958" stroke-width="7" fill="none"><path d="M245 338V156m159 182V209m165 129V136"/></g>
   <g fill="#779869"><path d="M243 249q-105 4-90-80 89-8 90 80m5-51q-3-89 87-76 4 79-87 76m155 91q-72-6-69-66 72-4 69 66m4-35q2-67 68-58 0 63-68 58m160-8q-96 1-84-74 88-1 84 74m5-61q0-83 80-73 2 72-80 73"/></g>
   <g fill="#c28d6c"><path d="M178 321h134l-19 105h-96Zm171 10h113l-16 85h-81Z"/></g>
   <path d="M506 320h132l-18 106H524Z" fill="#e9e5d3"/>
   <path d="M174 322h142m28 9h122m36-11h140" stroke="#8d7962" stroke-width="9"/>`,
];

const pageCSS = `
  :root { color-scheme: light dark; }
  * { box-sizing: border-box; }
  body { --accent: var(--day-accent); margin: 0; background: var(--paper); color: #343c3b;
    font-family: ui-serif, serif; line-height: 1.85; overflow-wrap: anywhere; }
  .column { width: 100%; max-width: 760px; margin: auto; padding: 20px 24px 40px; }
  .masthead { display: flex; flex-wrap: wrap; justify-content: space-between;
    align-items: baseline; gap: 4px 16px; padding-bottom: 12px; border-bottom: 1px solid #87918955; }
  .blog-name { font-size: 20px; font-weight: 600; letter-spacing: .09em; }
  a { color: var(--accent); text-underline-offset: .25em; }
  .blog-name a { text-decoration: none; }
  nav, .description, time, figcaption { font-size: 12px; }
  nav { display: flex; flex-wrap: wrap; gap: 16px; }
  .description { margin: 6px 0 18px; }
  h1 { font-size: clamp(22px, 4.5vw, 29px); line-height: 1.5; margin: 0 0 4px; font-weight: 500; }
  time { color: #626b66; }
  figure { margin: 18px 0 20px; }
  figure svg { display: block; width: 100%; height: auto; border-radius: 3px; }
  figcaption { margin-top: 4px; color: #626b66; }
  h2 { font-size: 18px; font-weight: 500; margin: 28px 0 12px; color: var(--accent); }
  p { margin: 0 0 18px; font-size: 15px; }
  .article-body section:first-child h2 { margin-top: 0; }
  .comment, .neighbors, .about { margin-top: 28px; border-top: 1px solid #87918955; padding-top: 16px; }
  label { display: block; font-size: 14px; }
  input { display: block; width: 100%; min-width: 0; margin-top: 8px; padding: 10px;
    border: 1px solid #879189; border-radius: 4px; background: #fffaf0; color: inherit; font: inherit; }
  a:focus-visible, input:focus-visible { outline: 2px solid var(--accent); outline-offset: 4px; }
  .neighbors { display: flex; flex-wrap: wrap; justify-content: space-between; gap: 12px; font-size: 13px; }
  .about p { font-size: 13px; }
  @media (prefers-color-scheme: dark) {
    body { background: var(--night); color: #e5e4da; --accent: var(--night-accent); }
    time, figcaption { color: #b9c0b7; }
    input { background: #333c37; }
  }
  @media (max-width: 500px) { .column { padding: 16px 20px 32px; } }
`;

function articleBody(blog) {
  return blog.sections.map(([heading, paragraphs]) =>
    `<section><h2>${heading}</h2>${paragraphs.map(text => `<p>${text}</p>`).join('\n')}</section>`).join('\n');
}

export function articleHTML(path) {
  const match = /^\/articles\/([1-4])\/([0-9]+)$/.exec(path);
  const feed = match ? Number(match[1]) : 1;
  const requestedID = match ? Number(match[2]) : 1;
  const id = requestedID >= 1 && requestedID <= 69 && feedForID(requestedID) === feed
    ? requestedID : chronologicalIDs.find(item => feedForID(item) === feed);
  const blog = blogs[feed - 1];
  const title = articleTitle(feed, id);
  const date = new Date((publishedAt(id) + 9 * 3600) * 1000).toISOString().slice(0, 10);
  const dateLabel = date.replace(/^(\d+)-(\d+)-(\d+)$/, '$1年$2月$3日');
  return `<!doctype html>
<html lang="ja"><head>
  <meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
  <title>${title} | ${feedNames[feed - 1]}</title>
  <style>${pageCSS}</style>
</head><body style="--paper:${blog.background};--night:${blog.darkBackground};--day-accent:${blog.accent};--night-accent:${blog.darkAccent}">
<div class="column" id="top">
  <header class="masthead"><div class="blog-name"><a href="#top">${feedNames[feed - 1]}</a></div>
    <nav aria-label="ブログの案内"><a href="#articles">記事一覧</a><a href="#about">このブログについて</a></nav>
  </header>
  <p class="description">${blog.description}</p>
  <main><article>
    <h1>${title}</h1><time datetime="${date}">${dateLabel}</time>
    <figure><svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 800 450" width="800" height="450" role="img" aria-label="${['雨の窓辺に開いた手帖', '海辺の灯台を望む窓と、湯気の立つ朝ごはん', '古い建物の間を上る路地の階段', '窓の光を受ける三つの鉢植え'][feed - 1]}">${illustrations[feed - 1]}</svg>
      <figcaption>${['窓のそばで過ごす時間。', '朝の食卓から、海を眺めて。', '立ち止まって見つけた景色。', '今日の窓辺の様子。'][feed - 1]}</figcaption></figure>
    <div class="article-body">${articleBody(blog)}</div>
    ${feed === 2 ? '<div class="comment"><label for="comment">ひとこと残す<input id="comment" name="comment" type="text" placeholder="朝ごはんのことなど、ご自由に"></label></div>' : ''}
    <nav class="neighbors" id="articles" aria-label="前後の記事"><a href="#top">前の記事へ</a><a href="#top">次の記事へ</a></nav>
  </article></main>
  <footer class="about" id="about"><p>${feedNames[feed - 1]}は、${blog.description}気づいたことを少しずつ綴っています。</p><a href="#top">ページのはじめへ</a></footer>
</div></body></html>`;
}

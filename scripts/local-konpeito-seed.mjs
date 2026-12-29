// Contract: feeds 1...4 have 55, 7, 3, 0 unread items (65 total).
// Tags are returned as 2, 1; tag 1 has 62 unread, tag 2 has 55.
// Settings enable unread_only_feeds.
// Unread IDs are 1...65; ID 65 has no URL. IDs 66...69 are read.
// Starred IDs are 3, 60, 66. Recommendations are 10, 57, 64; read ID 66 is excluded.
// Feeds 1 and 2 have SVG and PNG icons; feeds 3 and 4 have none.
// Every pair shares published_at, exercising the cursor's ID tie breaker.
export const feedNames = ['雨粒の手帖', '灯台の台所', '余白の散歩道', '小窓の植物園'];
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
    const feed = id <= 55 ? 1 : id <= 62 ? 2 : id <= 65 ? 3 : id - 65;
    const title = `${['窓辺で見つけた小さな季節', '湯気の向こうの朝ごはん', '知らない路地を歩く', '新しい葉が開いた'][feed - 1]} ${id}`;
    statements.push(`INSERT INTO items (id,feed_id,guid_hash,url,title,published_at,crawled_at,content_hash,is_read) VALUES (${id},${feed},'local-${id}',${quote(id === 65 ? null : `http://127.0.0.1:${articlePort}/articles/${feed}/${id}`)},${quote(title)},${1798000000 + Math.floor(id / 2)},1798000000,'content-${id}',${id > 65 ? 1 : 0});`);
  }
  statements.push('UPDATE items SET is_starred=1 WHERE id IN (3,60,66);');
  statements.push("INSERT INTO preference_versions (id,body,source,status,created_at,activated_at) VALUES (1,'Local preferences','manual','active',1798000000,1798000000);");
  statements.push('INSERT INTO item_scores (item_id,version_id,score,scored_at) VALUES (10,1,0.9,1798000000),(57,1,0.8,1798000000),(64,1,0.1,1798000000),(66,1,0.95,1798000000);');
  const svg = Buffer.from('<svg xmlns="http://www.w3.org/2000/svg" width="16" height="16"><circle cx="8" cy="8" r="7" fill="gray"/></svg>').toString('hex');
  const png = Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=', 'base64').toString('hex');
  statements.push(`UPDATE feeds SET icon=X'${svg}',icon_mime='image/svg+xml' WHERE id=1;`);
  statements.push(`UPDATE feeds SET icon=X'${png}',icon_mime='image/png' WHERE id=2;`);
  return statements.join('\n');
}

export function articleHTML(path) {
  const match = /^\/articles\/([1-4])\/([0-9]+)$/.exec(path);
  const feed = match ? Number(match[1]) : 1;
  const colors = ['#355c72', '#925635', '#586644', '#716084'];
  const paragraphs = Array.from({ length: 24 }, (_, i) => `<p>朝の光が机の上に届くころ、いつもの景色にも少し違った表情が見えてきます。今日は急がず、足もとの小さな変化を記しておくことにしました。${i + 1} 枚目の手帖を開き、窓から入る風の音に耳を澄ませます。</p>`).join('');
  return `<!doctype html><html lang="ja"><meta charset="utf-8"><meta name="viewport" content="width=device-width"><title>${feedNames[feed - 1]}</title><style>body{max-width:42rem;margin:4rem auto;padding:0 2rem;line-height:2.2;color:${colors[feed - 1]};background:#faf8f2;font-family:${feed % 2 ? 'serif' : 'sans-serif'}}h1{border-bottom:2px solid;padding-bottom:1rem}input{font:inherit;width:90%;padding:.6rem}</style><h1>${feedNames[feed - 1]}</h1><h2>いつもの景色を、ゆっくり読む</h2>${feed === 2 ? '<label>今日のひとこと<input placeholder="ここに自由に書いてください"></label>' : ''}${paragraphs}</html>`;
}

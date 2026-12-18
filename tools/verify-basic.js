const fs = require('fs');
const path = require('path');

const file = path.join(__dirname, '..', 'android', 'app', 'src', 'main', 'assets', 'www', 'widgets', 'basic.js');
const content = fs.readFileSync(file, 'utf8');

const checks = [
  ['editionOf helper', 'const editionOf = (s) =>'],
  ['filterEdition state', 'let filterEdition = '],
  ['filterBar element', 'const filterBar = h('],
  ['filterTab function', 'const filterTab = (key) =>'],
  ['edition badge in row', 'wb-ed-'],
  ['edition badge in histRow', 'wb-ed wb-ed-'],
  ['history filter workbuddy-ai:', "startsWith('workbuddy-ai:')"],
  ['usage sid regex', 'replace(/^workbuddy(-ai)?:/'],
  ['details panel edition', "editionOf(s) === 'ai'"],
  ['filtered variable', "filterEdition === 'all'"],
  ['filterBar.hidden reset', 'filterBar.hidden = !hasWb'],
  ['update as local var', 'let update = null;'],
  ['return { update }', 'return { update }'],
  ['filter on sessions', 'filtered.forEach'],
  ['edCounts', 'edCounts.cn + edCounts.ai'],
];

let allOk = true;
for (const [name, pattern] of checks) {
  const ok = content.includes(pattern);
  if (!ok) allOk = false;
  console.log((ok ? 'OK' : 'MISSING') + '  ' + name);
}

console.log(allOk ? '\nAll checks passed!' : '\nSome checks failed!');

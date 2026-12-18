const fs = require('fs');
const path = require('path');

const file = path.join(__dirname, '..', 'android', 'app', 'src', 'main', 'assets', 'www', 'locale-workbuddy.js');
let content = fs.readFileSync(file, 'utf8');

const editions = {
  es: ['Todas las ediciones', 'China', 'Internacional'],
  it: ['Tutte le edizioni', 'Cina', 'Internazionale'],
  pt: ['Todas as edições', 'China', 'Internacional'],
  'pt-BR': ['Todas as edições', 'China', 'Internacional'],
  ro: ['Toate edițiile', 'China', 'Internațională'],
  nl: ['Alle edities', 'China', 'Internationaal'],
  pl: ['Wszystkie edycje', 'Chiny', 'Międzynarodowa'],
  ru: ['Все издания', 'Китай', 'Международная'],
  el: ['Όλες οι εκδόσεις', 'Κίνα', 'Διεθνής'],
  vi: ['Tất cả phiên bản', 'Trung Quốc', 'Quốc tế'],
  zh: ['全部版本', '国内版', '国际版'],
  ja: ['すべてのエディション', '中国版', '国際版'],
  ko: ['모든 에디션', '중국', '국제'],
  id: ['Semua edisi', 'China', 'Internasional'],
  th: ['ทุกรุ่น', 'จีน', 'นานาชาติ'],
  uk: ['Всі видання', 'Китай', 'Міжнародна'],
  hi: ['सभी संस्करण', 'चीन', 'अंतर्राष्ट्रीय'],
  cs: ['Všechny edice', 'Čína', 'Mezinárodní'],
  ar: ['جميع الإصدارات', 'الصين', 'الدولية'],
  fa: ['همه نسخه‌ها', 'چین', 'بین‌المللی'],
  'zh-Hant': ['全部版本', '國內版', '國際版'],
};

for (const [lang, [all, cn, ai]] of Object.entries(editions)) {
  const panelStart = content.indexOf('"' + lang + '": {\n    "panel": {');
  if (panelStart === -1) { console.log('SKIP (no panel): ' + lang); continue; }
  const panelEnd = content.indexOf('    },\n    "strings"', panelStart);
  if (panelEnd === -1) { console.log('SKIP (no strings after): ' + lang); continue; }
  
  // Check only within this language's panel section
  const panelSection = content.slice(panelStart, panelEnd);
  if (panelSection.includes('"All editions"')) { console.log('SKIP (already has): ' + lang); continue; }
  
  const before = content.slice(0, panelEnd);
  const after = content.slice(panelEnd);
  const insert = '      "All editions": "' + all + '",\n' +
                 '      "China edition": "' + cn + '",\n' +
                 '      "International edition": "' + ai + '"\n';
  content = before + insert + after;
  console.log('ADDED: ' + lang);
}

fs.writeFileSync(file, content);
console.log('Done.');

const fs = require('fs');
const path = require('path');

const file = path.join(__dirname, '..', 'android', 'app', 'src', 'main', 'assets', 'www', 'locale-workbuddy.js');
let content = fs.readFileSync(file, 'utf8');

const strings = {
  en: ['Detected editions', 'China edition', 'International edition'],
  tr: ['Algılanan sürümler', 'Çin sürümü', 'Uluslararası sürüm'],
  de: ['Erkannte Editionen', 'China-Edition', 'Internationale Edition'],
  fr: ['Éditions détectées', 'Édition Chine', 'Édition Internationale'],
  es: ['Ediciones detectadas', 'Edición China', 'Edición Internacional'],
  it: ['Edizioni rilevate', 'Edizione Cina', 'Edizione Internazionale'],
  pt: ['Edições detetadas', 'Edição China', 'Edição Internacional'],
  'pt-BR': ['Edições detectadas', 'Edição China', 'Edição Internacional'],
  ro: ['Ediții detectate', 'Ediția China', 'Ediția Internațională'],
  nl: ['Gedetecteerde edities', 'China-editie', 'Internationale editie'],
  pl: ['Wykryte edycje', 'Edycja chińska', 'Edycja międzynarodowa'],
  ru: ['Обнаруженные издания', 'Китайское издание', 'Международное издание'],
  el: ['Εντοπισμένες εκδόσεις', 'Έκδοση Κίνας', 'Διεθνής έκδοση'],
  vi: ['Phiên bản được phát hiện', 'Phiên bản Trung Quốc', 'Phiên bản Quốc tế'],
  zh: ['检测到的版本', '国内版', '国际版'],
  ja: ['検出されたエディション', '中国版', '国際版'],
  ko: ['감지된 에디션', '중국 에디션', '국제 에디션'],
  id: ['Edisi terdeteksi', 'Edisi China', 'Edisi Internasional'],
  th: ['รุ่นที่ตรวจพบ', 'รุ่นจีน', 'รุ่นนานาชาติ'],
  uk: ['Виявлені видання', 'Китайське видання', 'Міжнародне видання'],
  hi: ['पाई गई संस्करण', 'चीन संस्करण', 'अंतर्राष्ट्रीय संस्करण'],
  cs: ['Detekované edice', 'Čínská edice', 'Mezinárodní edice'],
  ar: ['الإصدارات المكتشفة', 'إصدار الصين', 'الإصدار الدولي'],
  fa: ['نسخه‌های شناسایی‌شده', 'نسخه چین', 'نسخه بین‌المللی'],
  'zh-Hant': ['偵測到的版本', '國內版', '國際版'],
};

for (const [lang, [detected, china, international]] of Object.entries(strings)) {
  // Find the strings section for this language
  const langStart = content.indexOf('"' + lang + '": {');
  if (langStart === -1) { console.log('SKIP (not found): ' + lang); continue; }
  
  // Find the "strings" block within this language
  const stringsStart = content.indexOf('"strings": {', langStart);
  if (stringsStart === -1) { console.log('SKIP (no strings): ' + lang); continue; }
  
  // Find the end of the strings block (closing } followed by , or )
  // Look for the last "}" before the next language or the end
  const afterStrings = content.indexOf('    }', stringsStart + 10);
  if (afterStrings === -1) { console.log('SKIP (bad end): ' + lang); continue; }
  
  // Check if already has the keys
  const section = content.slice(stringsStart, afterStrings);
  if (section.includes('"s.workbuddy.detectedEditions"')) { console.log('SKIP (already has): ' + lang); continue; }
  
  const insert = ',\n      "s.workbuddy.detectedEditions": "' + detected + '",\n' +
                 '      "s.workbuddy.chinaEdition": "' + china + '",\n' +
                 '      "s.workbuddy.internationalEdition": "' + international + '"';
  
  // Insert before the closing of strings block
  const before = content.slice(0, afterStrings);
  const after = content.slice(afterStrings);
  content = before + insert + after;
  console.log('ADDED: ' + lang);
}

fs.writeFileSync(file, content);
console.log('Done.');

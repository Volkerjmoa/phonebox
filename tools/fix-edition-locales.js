const fs = require('fs');
const path = require('path');

const file = path.join(__dirname, '..', 'android', 'app', 'src', 'main', 'assets', 'www', 'locale-workbuddy.js');
let content = fs.readFileSync(file, 'utf8');

// The bug: my earlier script inserted "All editions" lines right after the last panel string,
// which lacked a trailing comma. Fix: find each `"All editions"` occurrence and ensure the
// line before it ends with a comma.
const lines = content.split('\n');
for (let i = 0; i < lines.length; i++) {
  if (lines[i].includes('"All editions"')) {
    // Walk backwards to find the previous non-empty line in the panel
    let j = i - 1;
    while (j >= 0 && lines[j].trim() === '') j--;
    if (j >= 0 && !lines[j].trim().endsWith(',')) {
      // Add comma to the previous line (it's a string value line)
      lines[j] = lines[j].replace(/"\s*$/, '",');
      console.log('FIXED comma before line ' + (i + 1) + ' (prev line ' + (j + 1) + ')');
    }
  }
}
content = lines.join('\n');
fs.writeFileSync(file, content);
console.log('Done.');

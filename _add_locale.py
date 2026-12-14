import re

with open('android/app/src/main/assets/www/locale-workbuddy.js', 'r', encoding='utf-8') as f:
    content = f.read()

translations = {
    'tr': {'Not marked ended': 'Sonlandırılmamış', 'Retry': 'Yeniden dene'},
    'de': {'Not marked ended': 'Nicht beendet', 'Retry': 'Wiederholen'},
    'fr': {'Not marked ended': 'Non terminé', 'Retry': 'Réessayer'},
    'es': {'Not marked ended': 'No finalizado', 'Retry': 'Reintentar'},
    'it': {'Not marked ended': 'Non terminato', 'Retry': 'Riprova'},
    'pt': {'Not marked ended': 'Não terminado', 'Retry': 'Tentar novamente'},
    'pt-BR': {'Not marked ended': 'Não finalizado', 'Retry': 'Tentar novamente'},
    'ro': {'Not marked ended': 'Neîncheiat', 'Retry': 'Reîncearcă'},
    'nl': {'Not marked ended': 'Niet beëindigd', 'Retry': 'Opnieuw'},
    'pl': {'Not marked ended': 'Nie zakończono', 'Retry': 'Ponów'},
    'ru': {'Not marked ended': 'Не завершено', 'Retry': 'Повторить'},
    'el': {'Not marked ended': 'Δεν ολοκληρώθηκε', 'Retry': 'Επανάληψη'},
    'vi': {'Not marked ended': 'Chưa kết thúc', 'Retry': 'Thử lại'},
    'zh': {'Not marked ended': '未标记结束', 'Retry': '重试'},
    'ja': {'Not marked ended': '未終了', 'Retry': '再試行'},
    'ko': {'Not marked ended': '종료되지 않음', 'Retry': '재시도'},
    'id': {'Not marked ended': 'Belum diakhiri', 'Retry': 'Coba lagi'},
    'th': {'Not marked ended': 'ยังไม่สิ้นสุด', 'Retry': 'ลองอีกครั้ง'},
    'uk': {'Not marked ended': 'Не завершено', 'Retry': 'Повторити'},
    'hi': {'Not marked ended': 'समाप्त नहीं किया गया', 'Retry': 'पुनः प्रयास करें'},
    'cs': {'Not marked ended': 'Nedokončeno', 'Retry': 'Znovu'},
    'ar': {'Not marked ended': 'لم ينته', 'Retry': 'إعادة المحاولة'},
    'zh-Hant': {'Not marked ended': '未標記結束', 'Retry': '重試'},
    'fa': {'Not marked ended': 'پایان نیافته', 'Retry': 'تلاش دوباره'},
}

# Process in reverse order of language appearance to preserve positions
# First, find all language blocks and their Load more positions
lang_blocks = []
for lang in translations:
    lang_start = content.find(f'"{lang}": {{')
    if lang_start < 0:
        continue
    panel_start = content.find('"panel": {', lang_start)
    if panel_start < 0:
        continue
    panel_section = content[panel_start:]
    match = re.search(r'"Load more": "[^"]+"', panel_section)
    if not match:
        continue
    load_more_end = panel_start + match.end()
    # Find end of the Load more line
    line_end = content.find('\n', load_more_end)
    insert_pos = line_end + 1
    lang_blocks.append((insert_pos, lang))

# Sort by position descending so we insert from bottom up
lang_blocks.sort(key=lambda x: x[0], reverse=True)

for insert_pos, lang in lang_blocks:
    trans = translations[lang]
    new_entries = f'      "Not marked ended": "{trans["Not marked ended"]}",\n      "Retry": "{trans["Retry"]}",\n'
    content = content[:insert_pos] + new_entries + content[insert_pos:]

with open('android/app/src/main/assets/www/locale-workbuddy.js', 'w', encoding='utf-8') as f:
    f.write(content)

print("Done - added translations for", len(lang_blocks), "languages")

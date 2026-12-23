"""One-off: insert the Synology-specific version key after each w.truenas.err.version line."""
import json

path = 'android/app/src/main/assets/www/locale-zz-truenas.js'
text = open(path, encoding='utf-8', newline='').read()

# Neutral wording, one per language block, in the file's order: nothing names a
# TrueNAS version to a DSM user.
copy = {
 'en': "The agent is not compatible with this NAS's DSM version. Press Test in Settings.",
 'tr': "Ajan bu NAS'ın DSM sürümüyle uyumlu değil. Ayarlar'da Test et'e basın.",
 'de': "Der Agent ist mit der DSM-Version dieses NAS nicht kompatibel. Drücke Testen in den Einstellungen.",
 'fr': "L'agent n'est pas compatible avec la version DSM de ce NAS. Appuyez sur Tester dans les Paramètres.",
 'es': "El agente no es compatible con la versión de DSM de este NAS. Pulsa Probar en Ajustes.",
 'it': "L'agente non è compatibile con la versione DSM di questo NAS. Premi Test nelle Impostazioni.",
 'pt': "O agente não é compatível com a versão de DSM deste NAS. Prima Testar nas Definições.",
 'pt-BR': "O agente não é compatível com a versão de DSM deste NAS. Toque em Testar nas Configurações.",
 'ro': "Agentul nu este compatibil cu versiunea DSM a acestui NAS. Apăsați Testează în Setări.",
 'nl': "De agent is niet compatibel met de DSM-versie van deze NAS. Druk op Testen in Instellingen.",
 'pl': "Agent nie jest zgodny z wersją DSM tego serwera NAS. Naciśnij Testuj w Ustawieniach.",
 'ru': "Агент несовместим с версией DSM этого NAS. Нажмите Проверить в настройках.",
 'el': "Ο πράκτορας δεν είναι συμβατός με την έκδοση DSM αυτού του NAS. Πατήστε Δοκιμή στις Ρυθμίσεις.",
 'vi': "Trình tác nhân không tương thích với phiên bản DSM của máy chủ NAS này. Nhấn Kiểm tra trong Cài đặt.",
 'zh': "代理与此 NAS 的 DSM 版本不兼容。请在设置中点按“测试”。",
 'ja': "エージェントはこの NAS の DSM バージョンに対応していません。設定でテストを押してください。",
 'ko': "에이전트가 이 NAS의 DSM 버전과 호환되지 않습니다. 설정에서 테스트를 누르세요.",
 'id': "Agen tidak kompatibel dengan versi DSM NAS ini. Tekan Tes di Pengaturan.",
 'th': "เอเจนต์เข้ากันไม่ได้กับเวอร์ชัน DSM ของ NAS นี้ กด ทดสอบ ในการตั้งค่า",
 'uk': "Агент несумісний із версією DSM цього NAS. Натисніть Перевірка в налаштуваннях.",
 'hi': "एजेंट इस NAS के DSM संस्करण के अनुकूल नहीं है। सेटिंग्स में जाँच दबाएँ।",
 'cs': "Agent není kompatibilní s verzí DSM tohoto serveru NAS. Stiskněte Test v Nastavení.",
 'ar': "الوكيل غير متوافق مع إصدار DSM هذا من NAS. اضغط اختبار في الإعدادات.",
 'zh-Hant': "代理與此 NAS 的 DSM 版本不相容。請在設定中按「測試」。",
 'fa': "ایجنت با نسخه DSM این NAS سازگار نیست. در تنظیمات آزمایش را بزنید.",
}

start = text.index('{', text.index('{', text.index('Object.assign')) + 1)
data = json.loads(text[start:text.rindex('}') + 1])
langs = list(data.keys())
assert set(copy) == set(langs), (set(copy) ^ set(langs))

lines = text.split('\n')
# map each w.truenas.err.version line to its language block by position
lang_starts = {'en': 7, 'tr': 93, 'de': 195, 'fr': 297, 'es': 399, 'it': 501, 'pt': 603, 'pt-BR': 705,
               'ro': 807, 'nl': 908, 'pl': 1010, 'ru': 1112, 'el': 1214, 'vi': 1316, 'zh': 1418,
               'ja': 1520, 'ko': 1621, 'id': 1723, 'th': 1824, 'uk': 1926, 'hi': 2028, 'cs': 2129,
               'ar': 2231, 'zh-Hant': 2333, 'fa': 2435}
# recompute line starts after our own insertions: use the JSON structure instead —
# find language block starts by locating the line of each language key itself.
starts = {}
for code in langs:
    needle = '  "%s": {' % code
    starts[code] = text.find(needle)
assert all(v >= 0 for v in starts.values()), starts

offset = 0
lines = text.split('\n')
acc = 0
for code in langs:
    starts[code] = None
pos_starts = []
line_at = 0
# compute which line each language block starts on (1-based), matching file order
cur = None
count = 0
inserts = []
for idx, l in enumerate(lines):
    m = None
    for code in langs:
        if l.startswith('  "%s": {' % code):
            m = code
            break
    if m:
        pos_starts.append((idx, m))
    if '"w.truenas.err.version"' in l:
        blk = None
        for i, (li, code) in enumerate(pos_starts):
            if idx >= li:
                blk = code
        assert blk, idx
        inserts.append((idx, '      ' + json.dumps("w.truenas.err.blockedSynVersion", ensure_ascii=False) + ": " + json.dumps(copy[blk], ensure_ascii=False) + ","))
        count += 1
assert count == 25, count

for idx, newline in reversed(inserts):
    lines.insert(idx + 1, newline)
open(path, 'w', encoding='utf-8', newline='').write('\n'.join(lines))
print('inserted', count)

'use strict';
// PhoneBox interface translations for the settings page's card about config.json: values of the wrong type the agent left
// out, and an earlier file kept as config.json.unreadable (ConfigLoad, ConfigStore). See docs/DEVELOPMENT.md for the locale checks.
// Loads after locale-zz-night.js and uses its deep merge (check-release.py parses the literal below).
window.PhoneBoxLocaleData = Object.assign(pbNightMerge(window.PhoneBoxLocaleData || {}, {
  "en": {
    "strings": {
      "s.file.ignored": "Some values in config.json have the wrong type. They are left out, and their settings keep the default:",
      "s.file.line": "line {line}",
      "s.file.kind.bool": "needs true or false",
      "s.file.kind.number": "needs a number",
      "s.file.kind.text": "needs text",
      "s.file.kind.list": "needs a list",
      "s.file.kind.object": "needs an object",
      "s.file.kind.entry": "the entry has the wrong shape",
      "s.file.kind.value": "a value has the wrong type",
      "s.file.entry": "(the whole entry {entry} is left out)",
      "s.file.more": "and {n} more",
      "s.file.keepNext": "The next save keeps the file as it is now as {file}, next to config.json.",
      "s.file.kept": "An earlier settings file that could not be read in full is kept as {file}, next to config.json."
    }
  },
  "tr": {
    "strings": {
      "s.file.ignored": "config.json içindeki bazı değerlerin türü yanlış. Bunlar atlandı ve ayarları varsayılanda kaldı:",
      "s.file.line": "satır {line}",
      "s.file.kind.bool": "true veya false olmalı",
      "s.file.kind.number": "sayı olmalı",
      "s.file.kind.text": "metin olmalı",
      "s.file.kind.list": "liste olmalı",
      "s.file.kind.object": "nesne olmalı",
      "s.file.kind.entry": "girdinin biçimi yanlış",
      "s.file.kind.value": "bir değerin türü yanlış",
      "s.file.entry": "({entry} girdisinin tamamı atlandı)",
      "s.file.more": "ve {n} tane daha",
      "s.file.keepNext": "Bir sonraki kayıt, dosyanın şimdiki hâlini config.json'ın yanında {file} olarak saklar.",
      "s.file.kept": "Tamamı okunamayan önceki bir ayar dosyası config.json'ın yanında {file} olarak saklanıyor."
    }
  },
  "de": {
    "strings": {
      "s.file.ignored": "Einige Werte in config.json haben den falschen Typ. Sie werden ausgelassen, und ihre Einstellungen behalten den Standard:",
      "s.file.line": "Zeile {line}",
      "s.file.kind.bool": "erwartet true oder false",
      "s.file.kind.number": "erwartet eine Zahl",
      "s.file.kind.text": "erwartet Text",
      "s.file.kind.list": "erwartet eine Liste",
      "s.file.kind.object": "erwartet ein Objekt",
      "s.file.kind.entry": "der Eintrag hat die falsche Form",
      "s.file.kind.value": "ein Wert hat den falschen Typ",
      "s.file.entry": "(der ganze Eintrag {entry} wird ausgelassen)",
      "s.file.more": "und {n} weitere",
      "s.file.keepNext": "Das nächste Speichern bewahrt die Datei, wie sie jetzt ist, als {file} neben config.json auf.",
      "s.file.kept": "Eine frühere Einstellungsdatei, die nicht ganz gelesen werden konnte, liegt als {file} neben config.json."
    }
  },
  "fr": {
    "strings": {
      "s.file.ignored": "Certaines valeurs de config.json ont le mauvais type. Elles sont ignorées et leurs réglages gardent la valeur par défaut :",
      "s.file.line": "ligne {line}",
      "s.file.kind.bool": "attend true ou false",
      "s.file.kind.number": "attend un nombre",
      "s.file.kind.text": "attend du texte",
      "s.file.kind.list": "attend une liste",
      "s.file.kind.object": "attend un objet",
      "s.file.kind.entry": "l'entrée n'a pas la bonne forme",
      "s.file.kind.value": "une valeur a le mauvais type",
      "s.file.entry": "(l'entrée {entry} est ignorée en entier)",
      "s.file.more": "et {n} de plus",
      "s.file.keepNext": "Le prochain enregistrement conserve le fichier tel qu'il est maintenant sous le nom {file}, à côté de config.json.",
      "s.file.kept": "Un ancien fichier de réglages qui n'a pas pu être lu en entier est conservé sous le nom {file}, à côté de config.json."
    }
  },
  "es": {
    "strings": {
      "s.file.ignored": "Algunos valores de config.json tienen el tipo incorrecto. Se omiten y sus ajustes conservan el valor predeterminado:",
      "s.file.line": "línea {line}",
      "s.file.kind.bool": "espera true o false",
      "s.file.kind.number": "espera un número",
      "s.file.kind.text": "espera texto",
      "s.file.kind.list": "espera una lista",
      "s.file.kind.object": "espera un objeto",
      "s.file.kind.entry": "la entrada no tiene la forma correcta",
      "s.file.kind.value": "un valor tiene el tipo incorrecto",
      "s.file.entry": "(se omite la entrada {entry} entera)",
      "s.file.more": "y {n} más",
      "s.file.keepNext": "Al guardar la próxima vez, el archivo tal como está ahora se conserva como {file}, junto a config.json.",
      "s.file.kept": "Un archivo de ajustes anterior que no se pudo leer entero se conserva como {file}, junto a config.json."
    }
  },
  "it": {
    "strings": {
      "s.file.ignored": "Alcuni valori in config.json hanno il tipo sbagliato. Vengono ignorati e le loro impostazioni restano predefinite:",
      "s.file.line": "riga {line}",
      "s.file.kind.bool": "richiede true o false",
      "s.file.kind.number": "richiede un numero",
      "s.file.kind.text": "richiede del testo",
      "s.file.kind.list": "richiede un elenco",
      "s.file.kind.object": "richiede un oggetto",
      "s.file.kind.entry": "la voce non ha la forma giusta",
      "s.file.kind.value": "un valore ha il tipo sbagliato",
      "s.file.entry": "(la voce {entry} è ignorata per intero)",
      "s.file.more": "e altri {n}",
      "s.file.keepNext": "Il prossimo salvataggio conserva il file com'è ora come {file}, accanto a config.json.",
      "s.file.kept": "Un file di impostazioni precedente che non è stato possibile leggere per intero è conservato come {file}, accanto a config.json."
    }
  },
  "pt": {
    "strings": {
      "s.file.ignored": "Alguns valores em config.json têm o tipo errado. São ignorados e as respetivas definições mantêm o valor predefinido:",
      "s.file.line": "linha {line}",
      "s.file.kind.bool": "espera true ou false",
      "s.file.kind.number": "espera um número",
      "s.file.kind.text": "espera texto",
      "s.file.kind.list": "espera uma lista",
      "s.file.kind.object": "espera um objeto",
      "s.file.kind.entry": "a entrada não tem a forma certa",
      "s.file.kind.value": "um valor tem o tipo errado",
      "s.file.entry": "(a entrada {entry} é ignorada por inteiro)",
      "s.file.more": "e mais {n}",
      "s.file.keepNext": "A próxima gravação guarda o ficheiro tal como está agora como {file}, ao lado de config.json.",
      "s.file.kept": "Um ficheiro de definições anterior que não pôde ser lido por inteiro está guardado como {file}, ao lado de config.json."
    }
  },
  "pt-BR": {
    "strings": {
      "s.file.ignored": "Alguns valores em config.json têm o tipo errado. Eles são ignorados e suas configurações mantêm o padrão:",
      "s.file.line": "linha {line}",
      "s.file.kind.bool": "espera true ou false",
      "s.file.kind.number": "espera um número",
      "s.file.kind.text": "espera texto",
      "s.file.kind.list": "espera uma lista",
      "s.file.kind.object": "espera um objeto",
      "s.file.kind.entry": "a entrada não tem o formato certo",
      "s.file.kind.value": "um valor tem o tipo errado",
      "s.file.entry": "(a entrada {entry} é ignorada inteira)",
      "s.file.more": "e mais {n}",
      "s.file.keepNext": "O próximo salvamento guarda o arquivo como está agora como {file}, ao lado de config.json.",
      "s.file.kept": "Um arquivo de configurações anterior que não pôde ser lido por inteiro está guardado como {file}, ao lado de config.json."
    }
  },
  "ro": {
    "strings": {
      "s.file.ignored": "Unele valori din config.json au tipul greșit. Sunt omise, iar setările lor păstrează valoarea implicită:",
      "s.file.line": "linia {line}",
      "s.file.kind.bool": "așteaptă true sau false",
      "s.file.kind.number": "așteaptă un număr",
      "s.file.kind.text": "așteaptă text",
      "s.file.kind.list": "așteaptă o listă",
      "s.file.kind.object": "așteaptă un obiect",
      "s.file.kind.entry": "intrarea nu are forma corectă",
      "s.file.kind.value": "o valoare are tipul greșit",
      "s.file.entry": "(intrarea {entry} este omisă în întregime)",
      "s.file.more": "și încă {n}",
      "s.file.keepNext": "Următoarea salvare păstrează fișierul așa cum este acum ca {file}, lângă config.json.",
      "s.file.kept": "Un fișier de setări anterior, care nu a putut fi citit în întregime, este păstrat ca {file}, lângă config.json."
    }
  },
  "nl": {
    "strings": {
      "s.file.ignored": "Sommige waarden in config.json hebben het verkeerde type. Ze worden overgeslagen en hun instellingen houden de standaardwaarde:",
      "s.file.line": "regel {line}",
      "s.file.kind.bool": "verwacht true of false",
      "s.file.kind.number": "verwacht een getal",
      "s.file.kind.text": "verwacht tekst",
      "s.file.kind.list": "verwacht een lijst",
      "s.file.kind.object": "verwacht een object",
      "s.file.kind.entry": "het item heeft de verkeerde vorm",
      "s.file.kind.value": "een waarde heeft het verkeerde type",
      "s.file.entry": "(het hele item {entry} wordt overgeslagen)",
      "s.file.more": "en nog {n}",
      "s.file.keepNext": "De volgende keer opslaan bewaart het bestand zoals het nu is als {file}, naast config.json.",
      "s.file.kept": "Een eerder instellingenbestand dat niet helemaal gelezen kon worden, staat als {file} naast config.json."
    }
  },
  "pl": {
    "strings": {
      "s.file.ignored": "Niektóre wartości w config.json mają zły typ. Są pomijane, a ich ustawienia zachowują wartość domyślną:",
      "s.file.line": "wiersz {line}",
      "s.file.kind.bool": "oczekuje true lub false",
      "s.file.kind.number": "oczekuje liczby",
      "s.file.kind.text": "oczekuje tekstu",
      "s.file.kind.list": "oczekuje listy",
      "s.file.kind.object": "oczekuje obiektu",
      "s.file.kind.entry": "wpis ma zły kształt",
      "s.file.kind.value": "wartość ma zły typ",
      "s.file.entry": "(cały wpis {entry} jest pomijany)",
      "s.file.more": "i jeszcze {n}",
      "s.file.keepNext": "Następny zapis zachowa plik w obecnej postaci jako {file}, obok config.json.",
      "s.file.kept": "Wcześniejszy plik ustawień, którego nie dało się odczytać w całości, jest zachowany jako {file}, obok config.json."
    }
  },
  "ru": {
    "strings": {
      "s.file.ignored": "У некоторых значений в config.json неверный тип. Они пропущены, а их настройки остаются по умолчанию:",
      "s.file.line": "строка {line}",
      "s.file.kind.bool": "нужно true или false",
      "s.file.kind.number": "нужно число",
      "s.file.kind.text": "нужен текст",
      "s.file.kind.list": "нужен список",
      "s.file.kind.object": "нужен объект",
      "s.file.kind.entry": "у записи неверная форма",
      "s.file.kind.value": "у значения неверный тип",
      "s.file.entry": "(запись {entry} пропущена целиком)",
      "s.file.more": "и ещё {n}",
      "s.file.keepNext": "При следующем сохранении файл в нынешнем виде сохранится как {file} рядом с config.json.",
      "s.file.kept": "Прежний файл настроек, который не удалось прочитать целиком, сохранён как {file} рядом с config.json."
    }
  },
  "el": {
    "strings": {
      "s.file.ignored": "Ορισμένες τιμές στο config.json έχουν λάθος τύπο. Παραλείπονται και οι ρυθμίσεις τους κρατούν την προεπιλογή:",
      "s.file.line": "γραμμή {line}",
      "s.file.kind.bool": "θέλει true ή false",
      "s.file.kind.number": "θέλει αριθμό",
      "s.file.kind.text": "θέλει κείμενο",
      "s.file.kind.list": "θέλει λίστα",
      "s.file.kind.object": "θέλει αντικείμενο",
      "s.file.kind.entry": "η καταχώριση έχει λάθος μορφή",
      "s.file.kind.value": "μια τιμή έχει λάθος τύπο",
      "s.file.entry": "(παραλείπεται ολόκληρη η καταχώριση {entry})",
      "s.file.more": "και {n} ακόμη",
      "s.file.keepNext": "Η επόμενη αποθήκευση κρατά το αρχείο όπως είναι τώρα ως {file}, δίπλα στο config.json.",
      "s.file.kept": "Ένα παλαιότερο αρχείο ρυθμίσεων που δεν διαβάστηκε ολόκληρο φυλάσσεται ως {file}, δίπλα στο config.json."
    }
  },
  "vi": {
    "strings": {
      "s.file.ignored": "Một số giá trị trong config.json sai kiểu. Chúng bị bỏ qua và các thiết lập của chúng giữ mặc định:",
      "s.file.line": "dòng {line}",
      "s.file.kind.bool": "cần true hoặc false",
      "s.file.kind.number": "cần một số",
      "s.file.kind.text": "cần văn bản",
      "s.file.kind.list": "cần một danh sách",
      "s.file.kind.object": "cần một đối tượng",
      "s.file.kind.entry": "mục có dạng sai",
      "s.file.kind.value": "một giá trị sai kiểu",
      "s.file.entry": "(cả mục {entry} bị bỏ qua)",
      "s.file.more": "và {n} mục nữa",
      "s.file.keepNext": "Lần lưu tới sẽ giữ tệp như hiện tại thành {file}, cạnh config.json.",
      "s.file.kept": "Một tệp thiết lập trước đó không đọc được trọn vẹn đang được giữ là {file}, cạnh config.json."
    }
  },
  "zh": {
    "strings": {
      "s.file.ignored": "config.json 中有些值的类型不对。它们被略过，相应设置保持默认值：",
      "s.file.line": "第 {line} 行",
      "s.file.kind.bool": "需要 true 或 false",
      "s.file.kind.number": "需要数字",
      "s.file.kind.text": "需要文本",
      "s.file.kind.list": "需要列表",
      "s.file.kind.object": "需要对象",
      "s.file.kind.entry": "该条目的结构不对",
      "s.file.kind.value": "其中一个值的类型不对",
      "s.file.entry": "（整个条目 {entry} 被略过）",
      "s.file.more": "还有 {n} 项",
      "s.file.keepNext": "下次保存时，文件当前的内容会以 {file} 保存在 config.json 旁边。",
      "s.file.kept": "之前一个未能完整读取的设置文件以 {file} 保存在 config.json 旁边。"
    }
  },
  "ja": {
    "strings": {
      "s.file.ignored": "config.json の一部の値の型が正しくありません。それらは無視され、その設定は既定値のままです：",
      "s.file.line": "{line} 行目",
      "s.file.kind.bool": "true か false が必要",
      "s.file.kind.number": "数値が必要",
      "s.file.kind.text": "テキストが必要",
      "s.file.kind.list": "リストが必要",
      "s.file.kind.object": "オブジェクトが必要",
      "s.file.kind.entry": "項目の形が正しくありません",
      "s.file.kind.value": "値の型が正しくありません",
      "s.file.entry": "（項目 {entry} 全体が無視されます）",
      "s.file.more": "ほか {n} 件",
      "s.file.keepNext": "次に保存するとき、今のファイルを {file} として config.json の隣に残します。",
      "s.file.kept": "全体を読めなかった以前の設定ファイルが {file} として config.json の隣に残っています。"
    }
  },
  "ko": {
    "strings": {
      "s.file.ignored": "config.json의 일부 값은 형식이 잘못되었습니다. 이 값들은 건너뛰고 해당 설정은 기본값을 유지합니다:",
      "s.file.line": "{line}행",
      "s.file.kind.bool": "true 또는 false 필요",
      "s.file.kind.number": "숫자 필요",
      "s.file.kind.text": "텍스트 필요",
      "s.file.kind.list": "목록 필요",
      "s.file.kind.object": "객체 필요",
      "s.file.kind.entry": "항목의 형태가 잘못됨",
      "s.file.kind.value": "값의 형식이 잘못됨",
      "s.file.entry": "(항목 {entry} 전체를 건너뜀)",
      "s.file.more": "외 {n}개",
      "s.file.keepNext": "다음에 저장할 때 지금 파일을 config.json 옆에 {file}(으)로 보관합니다.",
      "s.file.kept": "전부 읽지 못한 이전 설정 파일이 config.json 옆에 {file}(으)로 보관되어 있습니다."
    }
  },
  "id": {
    "strings": {
      "s.file.ignored": "Beberapa nilai di config.json bertipe salah. Nilai itu dilewati, dan pengaturannya tetap default:",
      "s.file.line": "baris {line}",
      "s.file.kind.bool": "perlu true atau false",
      "s.file.kind.number": "perlu angka",
      "s.file.kind.text": "perlu teks",
      "s.file.kind.list": "perlu daftar",
      "s.file.kind.object": "perlu objek",
      "s.file.kind.entry": "bentuk entri salah",
      "s.file.kind.value": "sebuah nilai bertipe salah",
      "s.file.entry": "(seluruh entri {entry} dilewati)",
      "s.file.more": "dan {n} lagi",
      "s.file.keepNext": "Penyimpanan berikutnya menyimpan berkas seperti sekarang sebagai {file}, di samping config.json.",
      "s.file.kept": "Berkas pengaturan sebelumnya yang tidak dapat dibaca utuh disimpan sebagai {file}, di samping config.json."
    }
  },
  "th": {
    "strings": {
      "s.file.ignored": "บางค่าใน config.json มีชนิดไม่ถูกต้อง ค่าเหล่านั้นถูกข้ามไป และการตั้งค่าของค่านั้นใช้ค่าเริ่มต้น:",
      "s.file.line": "บรรทัด {line}",
      "s.file.kind.bool": "ต้องเป็น true หรือ false",
      "s.file.kind.number": "ต้องเป็นตัวเลข",
      "s.file.kind.text": "ต้องเป็นข้อความ",
      "s.file.kind.list": "ต้องเป็นรายการ",
      "s.file.kind.object": "ต้องเป็นออบเจ็กต์",
      "s.file.kind.entry": "รายการมีรูปแบบไม่ถูกต้อง",
      "s.file.kind.value": "มีค่าที่ชนิดไม่ถูกต้อง",
      "s.file.entry": "(ข้ามรายการ {entry} ทั้งหมด)",
      "s.file.more": "และอีก {n} รายการ",
      "s.file.keepNext": "การบันทึกครั้งถัดไปจะเก็บไฟล์ตามที่เป็นอยู่ตอนนี้เป็น {file} ไว้ข้าง config.json",
      "s.file.kept": "ไฟล์การตั้งค่าก่อนหน้าที่อ่านได้ไม่ครบถูกเก็บไว้เป็น {file} ข้าง config.json"
    }
  },
  "uk": {
    "strings": {
      "s.file.ignored": "Деякі значення в config.json мають неправильний тип. Їх пропущено, а їхні налаштування мають типове значення:",
      "s.file.line": "рядок {line}",
      "s.file.kind.bool": "потрібно true або false",
      "s.file.kind.number": "потрібне число",
      "s.file.kind.text": "потрібен текст",
      "s.file.kind.list": "потрібен список",
      "s.file.kind.object": "потрібен об'єкт",
      "s.file.kind.entry": "запис має неправильну форму",
      "s.file.kind.value": "значення має неправильний тип",
      "s.file.entry": "(запис {entry} пропущено повністю)",
      "s.file.more": "і ще {n}",
      "s.file.keepNext": "Під час наступного збереження файл у теперішньому вигляді збережеться як {file} поруч із config.json.",
      "s.file.kept": "Попередній файл налаштувань, який не вдалося прочитати повністю, збережено як {file} поруч із config.json."
    }
  },
  "hi": {
    "strings": {
      "s.file.ignored": "config.json में कुछ मानों का प्रकार गलत है। उन्हें छोड़ दिया गया है और उनकी सेटिंग डिफ़ॉल्ट पर रहती है:",
      "s.file.line": "पंक्ति {line}",
      "s.file.kind.bool": "true या false चाहिए",
      "s.file.kind.number": "संख्या चाहिए",
      "s.file.kind.text": "टेक्स्ट चाहिए",
      "s.file.kind.list": "सूची चाहिए",
      "s.file.kind.object": "ऑब्जेक्ट चाहिए",
      "s.file.kind.entry": "प्रविष्टि का आकार गलत है",
      "s.file.kind.value": "एक मान का प्रकार गलत है",
      "s.file.entry": "(पूरी प्रविष्टि {entry} छोड़ दी गई)",
      "s.file.more": "और {n} और",
      "s.file.keepNext": "अगली बार सहेजने पर फ़ाइल जैसी अभी है वैसी {file} के रूप में config.json के पास रखी जाएगी।",
      "s.file.kept": "पहले की एक सेटिंग फ़ाइल, जो पूरी नहीं पढ़ी जा सकी, {file} के रूप में config.json के पास रखी है।"
    }
  },
  "cs": {
    "strings": {
      "s.file.ignored": "Některé hodnoty v config.json mají špatný typ. Jsou vynechány a jejich nastavení zůstává výchozí:",
      "s.file.line": "řádek {line}",
      "s.file.kind.bool": "čeká true nebo false",
      "s.file.kind.number": "čeká číslo",
      "s.file.kind.text": "čeká text",
      "s.file.kind.list": "čeká seznam",
      "s.file.kind.object": "čeká objekt",
      "s.file.kind.entry": "položka má špatný tvar",
      "s.file.kind.value": "hodnota má špatný typ",
      "s.file.entry": "(celá položka {entry} je vynechána)",
      "s.file.more": "a dalších {n}",
      "s.file.keepNext": "Příští uložení ponechá soubor v současné podobě jako {file} vedle config.json.",
      "s.file.kept": "Dřívější soubor nastavení, který nešlo celý přečíst, je uložen jako {file} vedle config.json."
    }
  },
  "ar": {
    "strings": {
      "s.file.ignored": "بعض القيم في config.json من النوع الخطأ. تم تجاوزها، وتبقى إعداداتها على القيمة الافتراضية:",
      "s.file.line": "السطر {line}",
      "s.file.kind.bool": "يحتاج true أو false",
      "s.file.kind.number": "يحتاج رقمًا",
      "s.file.kind.text": "يحتاج نصًا",
      "s.file.kind.list": "يحتاج قائمة",
      "s.file.kind.object": "يحتاج كائنًا",
      "s.file.kind.entry": "شكل الإدخال خطأ",
      "s.file.kind.value": "نوع إحدى القيم خطأ",
      "s.file.entry": "(تم تجاوز الإدخال {entry} كاملًا)",
      "s.file.more": "و{n} أخرى",
      "s.file.keepNext": "عند الحفظ التالي يُحفظ الملف كما هو الآن باسم {file} بجوار config.json.",
      "s.file.kept": "ملف إعدادات سابق تعذّرت قراءته كاملًا محفوظ باسم {file} بجوار config.json."
    }
  },
  "zh-Hant": {
    "strings": {
      "s.file.ignored": "config.json 中有些值的類型不對。它們被略過，相應設定保持預設值：",
      "s.file.line": "第 {line} 行",
      "s.file.kind.bool": "需要 true 或 false",
      "s.file.kind.number": "需要數字",
      "s.file.kind.text": "需要文字",
      "s.file.kind.list": "需要清單",
      "s.file.kind.object": "需要物件",
      "s.file.kind.entry": "該項目的結構不對",
      "s.file.kind.value": "其中一個值的類型不對",
      "s.file.entry": "（整個項目 {entry} 被略過）",
      "s.file.more": "還有 {n} 項",
      "s.file.keepNext": "下次儲存時，檔案目前的內容會以 {file} 保存在 config.json 旁邊。",
      "s.file.kept": "先前一個未能完整讀取的設定檔以 {file} 保存在 config.json 旁邊。"
    }
  },
  "fa": {
    "strings": {
      "s.file.ignored": "برخی مقدارها در config.json نوع نادرست دارند. از آن‌ها صرف‌نظر شد و تنظیم‌هایشان پیش‌فرض می‌ماند:",
      "s.file.line": "خط {line}",
      "s.file.kind.bool": "باید true یا false باشد",
      "s.file.kind.number": "باید عدد باشد",
      "s.file.kind.text": "باید متن باشد",
      "s.file.kind.list": "باید فهرست باشد",
      "s.file.kind.object": "باید شیء باشد",
      "s.file.kind.entry": "شکل این مورد نادرست است",
      "s.file.kind.value": "نوع یک مقدار نادرست است",
      "s.file.entry": "(از کل مورد {entry} صرف‌نظر شد)",
      "s.file.more": "و {n} مورد دیگر",
      "s.file.keepNext": "ذخیرهٔ بعدی فایل را همان‌طور که اکنون هست با نام {file} کنار config.json نگه می‌دارد.",
      "s.file.kept": "یک فایل تنظیمات قبلی که کامل خوانده نشد با نام {file} کنار config.json نگه داشته شده است."
    }
  }
}));

// PhoneBox interface translations for battery care without a switch (the settings menu and the battery card). See docs/DEVELOPMENT.md for the locale checks.
// Loads after locale-zz-night.js and uses its deep merge, like the other late packs (check-release.py parses the literal below).
window.PhoneBoxLocaleData = Object.assign(pbNightMerge(window.PhoneBoxLocaleData || {}, {
  "en": {
    "strings": {
      "s.idx.setup": "Needs setup",
      "s.battery.needsSetup": "Battery care cannot work yet: nothing can switch the power. Connect Home Assistant and enter the switch entity, or choose both shortcuts."
    }
  },
  "tr": {
    "strings": {
      "s.idx.setup": "Kurulum gerekli",
      "s.battery.needsSetup": "Pil bakımı henüz çalışamaz: gücü açıp kapatacak bir şey yok. Home Assistant’ı bağlayıp anahtar varlığını girin ya da iki kısayolu da seçin."
    }
  },
  "de": {
    "strings": {
      "s.idx.setup": "Einrichtung nötig",
      "s.battery.needsSetup": "Der Akkuschutz kann noch nicht arbeiten: Nichts kann den Strom schalten. Verbinden Sie Home Assistant und geben Sie die Switch-Entität ein, oder wählen Sie beide Verknüpfungen."
    }
  },
  "fr": {
    "strings": {
      "s.idx.setup": "À configurer",
      "s.battery.needsSetup": "Le soin de la batterie ne peut pas encore fonctionner : rien ne peut couper l'alimentation. Connectez Home Assistant et indiquez l'entité de l'interrupteur, ou choisissez les deux raccourcis."
    }
  },
  "es": {
    "strings": {
      "s.idx.setup": "Por configurar",
      "s.battery.needsSetup": "El cuidado de la batería aún no puede funcionar: nada puede cortar la corriente. Conecta Home Assistant e indica la entidad del interruptor, o elige los dos atajos."
    }
  },
  "it": {
    "strings": {
      "s.idx.setup": "Da configurare",
      "s.battery.needsSetup": "La cura della batteria non può ancora funzionare: niente può staccare la corrente. Collega Home Assistant e indica l'entità dell'interruttore, oppure scegli entrambe le scorciatoie."
    }
  },
  "pt": {
    "strings": {
      "s.idx.setup": "Por configurar",
      "s.battery.needsSetup": "O cuidado da bateria ainda não pode funcionar: nada consegue cortar a energia. Ligue o Home Assistant e indique a entidade do interruptor, ou escolha os dois atalhos."
    }
  },
  "pt-BR": {
    "strings": {
      "s.idx.setup": "Falta configurar",
      "s.battery.needsSetup": "O cuidado da bateria ainda não pode funcionar: nada consegue cortar a energia. Conecte o Home Assistant e informe a entidade do interruptor, ou escolha os dois atalhos."
    }
  },
  "ro": {
    "strings": {
      "s.idx.setup": "De configurat",
      "s.battery.needsSetup": "Îngrijirea bateriei nu poate funcționa încă: nimic nu poate întrerupe alimentarea. Conectează Home Assistant și introdu entitatea comutatorului sau alege ambele scurtături."
    }
  },
  "nl": {
    "strings": {
      "s.idx.setup": "Nog instellen",
      "s.battery.needsSetup": "Batterijbescherming kan nog niet werken: niets kan de stroom schakelen. Verbind Home Assistant en vul de entiteit van de schakelaar in, of kies beide snelkoppelingen."
    }
  },
  "pl": {
    "strings": {
      "s.idx.setup": "Do skonfigurowania",
      "s.battery.needsSetup": "Ochrona baterii jeszcze nie może działać: nic nie może przełączać zasilania. Połącz Home Assistant i podaj encję przełącznika albo wybierz oba skróty."
    }
  },
  "ru": {
    "strings": {
      "s.idx.setup": "Нужна настройка",
      "s.battery.needsSetup": "Бережная зарядка пока не может работать: питание нечем переключать. Подключите Home Assistant и укажите сущность-выключатель или выберите оба ярлыка."
    }
  },
  "el": {
    "strings": {
      "s.idx.setup": "Θέλει ρύθμιση",
      "s.battery.needsSetup": "Η φροντίδα μπαταρίας δεν μπορεί να λειτουργήσει ακόμη: τίποτα δεν μπορεί να κόψει το ρεύμα. Σύνδεσε το Home Assistant και γράψε την οντότητα του διακόπτη ή διάλεξε και τις δύο συντομεύσεις."
    }
  },
  "vi": {
    "strings": {
      "s.idx.setup": "Cần thiết lập",
      "s.battery.needsSetup": "Chăm sóc pin chưa thể hoạt động: chưa có gì để bật tắt nguồn. Hãy kết nối Home Assistant và nhập thực thể của công tắc, hoặc chọn cả hai phím tắt."
    }
  },
  "zh": {
    "strings": {
      "s.idx.setup": "需要设置",
      "s.battery.needsSetup": "电池养护还无法工作：没有可以切换电源的方式。请连接 Home Assistant 并填写开关实体，或选择两个快捷键。"
    }
  },
  "ja": {
    "strings": {
      "s.idx.setup": "設定が必要",
      "s.battery.needsSetup": "バッテリーケアはまだ動作できません。電源を切り替える手段がありません。Home Assistant に接続してスイッチのエンティティを入力するか、ショートカットを両方選んでください。"
    }
  },
  "ko": {
    "strings": {
      "s.idx.setup": "설정 필요",
      "s.battery.needsSetup": "배터리 관리가 아직 작동할 수 없습니다. 전원을 켜고 끌 방법이 없습니다. Home Assistant를 연결하고 스위치 엔티티를 입력하거나 단축키 두 개를 모두 선택하세요."
    }
  },
  "id": {
    "strings": {
      "s.idx.setup": "Perlu disiapkan",
      "s.battery.needsSetup": "Perawatan baterai belum bisa bekerja: belum ada yang bisa memutus daya. Hubungkan Home Assistant dan isi entitas sakelar, atau pilih kedua pintasan."
    }
  },
  "th": {
    "strings": {
      "s.idx.setup": "ต้องตั้งค่า",
      "s.battery.needsSetup": "การรักษาแบตเตอรี่ยังทำงานไม่ได้ เพราะยังไม่มีสิ่งที่ใช้เปิดปิดไฟ เชื่อมต่อ Home Assistant แล้วใส่เอนทิตีของสวิตช์ หรือเลือกทางลัดทั้งสองรายการ"
    }
  },
  "uk": {
    "strings": {
      "s.idx.setup": "Потрібне налаштування",
      "s.battery.needsSetup": "Догляд за батареєю ще не може працювати: живлення нічим перемикати. Підключіть Home Assistant і вкажіть сутність вимикача або виберіть обидва скорочення."
    }
  },
  "hi": {
    "strings": {
      "s.idx.setup": "सेटअप बाकी",
      "s.battery.needsSetup": "बैटरी देखभाल अभी काम नहीं कर सकती: बिजली को चालू-बंद करने वाला कुछ नहीं है। Home Assistant कनेक्ट करें और स्विच की एंटिटी डालें, या दोनों शॉर्टकट चुनें।"
    }
  },
  "cs": {
    "strings": {
      "s.idx.setup": "Nutné nastavit",
      "s.battery.needsSetup": "Péče o baterii zatím nemůže fungovat: nic nemůže přepínat napájení. Připojte Home Assistant a zadejte entitu přepínače, nebo vyberte obě zkratky."
    }
  },
  "ar": {
    "strings": {
      "s.idx.setup": "يحتاج إلى إعداد",
      "s.battery.needsSetup": "لا يمكن للعناية بالبطارية أن تعمل بعد: لا يوجد ما يمكنه تشغيل الطاقة وقطعها. اربط Home Assistant وأدخل كيان المفتاح، أو اختر الاختصارين معًا."
    }
  },
  "fa": {
    "strings": {
      "s.idx.setup": "نیاز به راه‌اندازی",
      "s.battery.needsSetup": "مراقبت از باتری هنوز نمی‌تواند کار کند: چیزی برای قطع و وصل برق وجود ندارد. Home Assistant را متصل کنید و موجودیت کلید را وارد کنید، یا هر دو میانبر را انتخاب کنید."
    }
  },
  "zh-Hant": {
    "strings": {
      "s.idx.setup": "需要設定",
      "s.battery.needsSetup": "電池養護還無法運作：沒有可以切換電源的方式。請連接 Home Assistant 並填寫開關實體，或選擇兩個快捷鍵。"
    }
  }
}));

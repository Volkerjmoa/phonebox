'use strict';
// Settings and catalog strings; other languages fall back to English.
window.PhoneBoxLocaleData = Object.assign(pbNightMerge(window.PhoneBoxLocaleData || {}, {
  "en": {
    "strings": {
      "s.copilot.title": "GitHub Copilot",
      "s.copilot.hint": "Copilot sessions appear in the AI sessions widget. Select Copilot in a quota widget to show plan usage. Prompts and replies are not displayed.",
      "s.copilot.watchWsl": "Also watch Copilot sessions in running WSL distributions (stopped distributions are never started)",
      "s.copilot.shareSessionTitles": "Show Copilot session titles on the phone"
    },
    "catalog": { "Copilot": "Copilot" }
  },
  "fr": {
    "strings": {
      "s.copilot.title": "GitHub Copilot",
      "s.copilot.hint": "Les sessions Copilot apparaissent dans le widget des sessions IA. Sélectionnez Copilot dans un widget de quotas pour afficher l'utilisation du forfait. Les instructions et les réponses ne sont pas affichées.",
      "s.copilot.watchWsl": "Surveiller aussi les sessions Copilot des distributions WSL en cours d'exécution (les distributions arrêtées ne sont jamais démarrées)",
      "s.copilot.shareSessionTitles": "Afficher les titres des sessions Copilot sur le téléphone"
    },
    "catalog": { "Copilot": "Copilot" }
  }
}));
Object.keys(window.PhoneBoxLocaleData)
  .filter(lang => lang !== 'en' && lang !== 'fr')
  .forEach(lang => Object.assign(window.PhoneBoxLocaleData[lang].strings,
    Object.fromEntries(Object.entries(window.PhoneBoxLocaleData.en.strings).filter(([key]) => key.startsWith('s.copilot.')))));

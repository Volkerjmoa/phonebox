# NaN Builders AI quota provider

Feature: add NaN Builders as a keyed AI-quota provider (checkbox in Ajustes › widget Cuotas de AI › Proveedores, key field in settings, card in the panel) reading remaining credits from `GET https://api.nan.builders/v1/usage`.
Template: commit `43e18f69` (Add StepFun Step Plan quota provider, 26 files) plus `43e18f69`'s `StepFunQuota.cs` / `QuotaMonitor.StepFun.cs`.

## Specs

- **S1** — "Me gustaria añadir la funcion de que al igual que puede mostrar en uno de los paneles el temas de las "cuotas" de diferentes providers de AI, añadir: NaN Builders"
- **S2** — "Te dejo la URL donde puedes consultar la documentacion y adaptarlo para que pueda leer la cuota restante y mostrarla: https://nan.builders/es/docs/api#description/introduction"
- **S3** — "Seria crear lo necesario para que aparezca aqui al igual que los otros providers." (Ajustes › Páginas › widget "Cuotas de AI" › Proveedores: misma lista de checkboxes que Claude, Codex, Antigravity, Grok, Ollama, OpenCode, OpenCode Go, Zai, MiniMax, Command Code, Cline, Mistral Vibe, Kiro, Kimi, Copilot, Kilo.)
- **S4** — "https://nan.builders/es/docs/api#tag/usage/GET/usage"
- **S5** (API contract, `https://nan.builders/openapi.json`, operation `getUsage`) — `GET https://api.nan.builders/v1/usage`, Bearer personal key, 200 body `UsageReport`; fields quoted from the spec: `"credits":{"period_start":"...","period_end":"...","allowance":14000,"used":24.3,"remaining":13975.7,"pack_credits":0,"pack_expires_at":null,"frozen":false}`. `credits` reports the current billing period whatever window is asked. Rate limit 30 req/min; window ≤ 90 days; `401` invalid key, `402` `insufficient_balance`.

## Tasks

- T1 | S2, S4, S5 | agent: `NanQuota.cs` (UsageUrl, `NAN_API_KEY`, `PickKey`/`ReadKey`, `Parse`) + `NanQuotaTests.cs` | commit: TBD
- T2 | S1, S3, S5 | agent wiring: `QuotaMonitor.Nan.cs`, `QuotaMonitor.cs`, `QuotaMonitor.Accounts.cs`, `CodexBar.cs`, `Config.cs`, `config.default*.json`, `Program.cs`, `widgets.json` | commit: TBD
- T3 | S3 | settings/panel: `settings.html` (key card, `ALL_PROVIDERS`, `QUOTA_ACCOUNT_PROVIDERS`), `main.js` (`Q_STYLE`), `quota-accounts-settings.spec.js` | commit: TBD
- T4 | S3 | i18n: `locale-zz-nan.js` (all dictionaries), `index.html` / `settings.html` script tag, `locale-zz-more-accounts.js`, `i18n-coverage.spec.js` | commit: TBD
- T5 | S1, S3 | UI tests: `tools/ui-tests/nan-quota.spec.js`, `quota-keys-apply-json.spec.js` | commit: TBD
- T6 | S2, S4 | docs: `PRIVACY.md` row, `docs/GUIDE.md` section | commit: TBD
- T7 | S1..S5 | verify: `dotnet test agent/PhoneBox.Agent.Tests`, focused Playwright (`nan-quota`, `quota-accounts-settings`, `quota-keys-apply-json`, `i18n`, `i18n-coverage`), full UI suite; commit slices | commit: TBD

## Log

- **L1** — user: "Me gustaria añadir la funcion de que al igual que puede mostrar en uno de los paneles el temas de las "cuotas" de diferentes providers de AI, añadir: NaN Builders"
- **L2** — user: "Te dejo la URL donde puedes consultar la documentacion y adaptarlo para que pueda leer la cuota restante y mostrarla: https://nan.builders/es/docs/api#description/introduction"
- **L3** — user: "[Image #1] [Image #2] Seria crear lo necesario para que aparezca aqui al igual que los otros providers."
- **L4** — user: "https://nan.builders/es/docs/api#tag/usage/GET/usage"
- **L5** — evidence: docs page is a SPA; spec at `https://nan.builders/openapi.json` (200, 392 KB). `/usage` returns `credits` = allowance / used / remaining / pack_credits / pack_expires_at / period_start / period_end / frozen. Card plan: percent = used / allowance, footer names remaining credits and the period end.
- **L6** — explorer handoff: provider id appears in ≥12 literal lists (`QuotaMonitor.cs:351/:378`, `Config.cs:1869/:1882/:2437`, `settings.html:2577/:6898`, `CodexBar.cs:40`, `widgets.json` ×4, `quota-accounts-settings.spec.js:91`); i18n catalogs treat same-as-English labels as untranslated (`i18n.spec.js:168,295`) — NaN Builders needs an exemption or translated form; `KeyedQuotaReader` needs no edit.
- **L7** — template commit `43e18f69` (StepFun): 26 files, +959 lines; its diff is the checklist for this feature.
- **L8** — issue opened upstream per CONTRIBUTING.md ("New widgets, integrations, providers…: open an issue first") and `.github/ISSUE_TEMPLATE/feature_request.yml`: https://github.com/ersinkoc/phonebox/issues/2268 (label `enhancement`); no duplicate for NaN Builders existed.

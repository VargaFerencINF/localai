# Terv: cserélhető AI-szolgáltató (claude_cli / claude_api / local)

Állapot: **jóváhagyva** (2026-12-23), az 1. lépés kész · ág: `feature/ai-providers`

## 1. A jelenlegi lánc

```
Thunderbird bővítmény → POST /api/jobs → JobQueue (SQLite, message_id UNIQUE)
  → JobWorker (egyszerre 1) → JobProcessor.ExtractAsync
      PromptBuilder (system.md + prompt.md + skillek + mezőlista; levél <email> között)
      RuleSchemaBuilder (séma a rule.yaml oszlopaiból: { rows: [...] })
      ILlmClient.CompleteAsync → Ollama | OpenAI-kompatibilis | mock
      ResponseValidator + ResponseNormalizer → 1 javító hívás
  → CsvWriter: MINDEN sort kiír, a bizonytalanokat is („ellenorzendo”)
```

Ami már megvan, és marad: tartós sor, újraindulás utáni helyreállítás, Message-ID szerinti egyediség beküldéskor,
típusos hibák (`LlmErrorKind`), szüneteltetés kiesésnél, menet közben cserélhető kliens (`ReloadableLlmClient`).

Ami hiányzik: törzsadat és cikkpárosítás (ma a modell tölti a kódokat), jóváhagyási lista, költségkövetés, titkosított
kulcs, exportálás elleni duplázásvédelem (ma az „Újrapróbálás” még egyszer kiírja a sorokat).

## 2. A claude_cli próbahívás eredménye

Környezet: Claude Code 2.1.357, Linux homokozó, `claude-haiku-5-5`, kitalált levél. **Windowson még nem próbáltuk.**

| Vizsgálat | Eredmény |
|---|---|
| A kért kapcsolók | Mind létezik és együtt működik |
| Sikeres hívás | 6,2 mp, `is_error: false`, `structured_output` kitöltve, ékezetek épek |
| Tartalom | 3/3 tétel; a hiányzó mennyiség `null` és `bizonytalan: true`; cikkszám helyes |
| Listaár szerinti költség | 0,0011 USD (2 373 bemeneti, 1 306 kimeneti token) |
| Nem létező modell | kilépési kód 1, `is_error: true`, `api_error_status: 404`, de `subtype: "success"` |
| Üres bemenet | kilépési kód 1, **nem JSON**, csak hibaszöveg a stderr-en |
| Rossz belépés | `api_error_status: 401`, miközben a `claude auth status` `loggedIn: true` értéket adott |

Ebből következő eltérések a kiinduló parancstól:

1. **`--output-format stream-json --verbose` a `json` helyett.** A keret visszaállásának ideje (`rate_limit_event` →
   `resetsAt`) csak ebben a formában jön géppel olvashatóan. A `json` csak szöveget ad („resets 3:45pm”).
2. **Több változót kell kivenni a környezetből**, mert ezek is felülírják az előfizetéses belépést:
   `ANTHROPIC_API_KEY`, `ANTHROPIC_AUTH_TOKEN`, `ANTHROPIC_PROFILE`, `ANTHROPIC_BASE_URL`,
   `ANTHROPIC_FEDERATION_RULE_ID`, `CLAUDE_CODE_OAUTH_TOKEN`, `CLAUDE_CODE_USE_BEDROCK/VERTEX/FOUNDRY`.
3. **Minden hívásnál ellenőrizzük az `init` esemény `apiKeySource` mezőjét.** Ha nem `none`, API-kulcs van
   használatban: leállítjuk a hívást és hibát jelzünk.
4. **Az `auth status` nem elég bizonyíték.** A „Kapcsolat tesztelése” ezért mindig valódi hívást is végez.
5. **Az `isUsingOverage` jelzést figyeljük.** Ha a fiókban be van kapcsolva a külön fizetős használat, a keret után az
   előfizetés is pénzbe kerülhet. Alapból ilyenkor is megállunk.
6. Legalább **2.1.318-as** verzió kell (`loginExpiresAt`), és a **natív `claude.exe`**. Az npm-es `claude.cmd` shell
   nélkül nem indítható biztonságosan.

## 3. Felépítés

A szolgáltatók az `ILlmClient` mögé kerülnek; a sor, az ellenőrzés, a párosítás és a CSV nem tudja, melyik fut.

| Terület | Új | Módosul |
|---|---|---|
| Szolgáltatók | `Llm/Claude/ClaudeCliClient`, `ClaudeCliProcess` (+ `IProcessRunner`), `ClaudeAuthMonitor`, `ClaudeApiClient`, `LlmPricing` | `LlmModels` (új hibafajták), `LlmClientFactory`, `ReloadableLlmClient` |
| Titok | `Security/ISecretStore`, `DpapiSecretStore` | – |
| Kinyerés | `Orders/OrderSchema`, `OrderExtraction` | `JobProcessor`, `RuleLoader` (`output.kind: order`) |
| Törzsadat | `MasterData/MasterDataStore`, `ItemMatcher`, `PartnerMatcher` | – |
| Tételek és export | `Orders/OrderLineStore` | `CsvWriter`, `AdminEndpoints`, `app.js` |
| Promptcsomag | `Rules/PromptPackage` | `RuleFileService`, `AdminEndpoints`, `app.js`, `CliApp` |
| Mérés | `Cli/CompareCommand`, `scripts/generate-samples` | `CliApp` |
| Beállítás | – | `AppSettings`, `SettingsService`, `SettingsValidator`, `ServiceRegistration` |

Új csomagok: `Anthropic` (hivatalos C# SDK), `System.Security.Cryptography.ProtectedData` (DPAPI).

**Hibafajták és teendő**

| Hiba | Teendő |
|---|---|
| `UsageLimit` (visszaállási idővel) | A levél a sorban marad, a feldolgozás a megadott időig áll, az ok látszik |
| `AuthRequired`, `Billing`, `BudgetReached` | A feldolgozás áll, nincs újrapróbálás, jelzés a felületen |
| `RateLimited`, `ServerError`, `Network` | Növekvő várakozás, `retry-after` figyelembevételével |
| `Timeout` | A teljes folyamatfa leállítása, majd a meglévő újrapróbálási rend |
| `Refused`, `InvalidOutput` | Egy javító hívás, utána `failed`, a nyers válasz megmarad |

**Adatmodell (4. migráció)**

- `jobs`: `provider`, `cost_usd`, `exported_at` (ha ki van töltve, nem exportálható újra).
- `order_lines`: eredeti szöveg, leírás, levélbeli cikkszám, mennyiség, egység, párosított cikkszám, jelöltek, állapot
  (`ok` / `ellenorzendo`), indok.
- `llm_calls`: szolgáltató, modell, tokenek, költség, idő, hibafajta (ebből jön a havi plafon).
- `provider_state`: szünet oka és vége, hogy újraindítás után se próbálkozzon feleslegesen.

**Párosítás:** (1) a levélbeli cikkszám pontos keresése, majd összevetés a leírással; (2) névhasonlóság méret, szám és
szín szerinti szűréssel; (3) csak egyértelmű első helyezett fogadható el, különben a sor `ellenorzendo`, és a jelöltek is
bekerülnek a CSV-be. Törzsadat nélkül a párosítás kimarad, és a levélbeli cikkszám megy tovább. A „tucat”
és a „2x10” átváltását a kód végzi, nem az AI.

**Promptcsomag:** egyetlen `.zip`, benne minden, amit a levél mellett a modellnek küldünk: `system.md`, a szabályok
(`rule.yaml`, `prompt.md`, skillek) és a kimeneti mezők leírása. A felületről és parancssorból is menthető és
visszatölthető, új kiadás nélkül. Visszatöltés előtt ellenőrizzük, a régi állapotról mentés készül, és egy gombbal
visszaállítható. A séma szerkezete nem a csomag része, mert a program többi része épül rá.

**Thunderbird-bővítmény:** nem kell hozzányúlni.

## 4. Lépések

Minden lépés végén zöld tesztek és commit.

1. **Mintaadat – kész:** 152 cikk, 25 partner, 40 `.eml` + elvárt JSON, ellenőrző tesztek, üres `samples/real/`.
2. **Közös mag:** `order` séma, új hibafajták, `order_lines`, `exported_at` védelem; a helyi mód ezen is fut.
3. **Promptcsomag** mentése és visszatöltése.
4. **claude_cli:** folyamatkezelés, belépésfigyelés, kerethiány, hamis `claude` folyamattal tesztelve.
5. **claude_api:** SDK, DPAPI-kulcs, költség és havi plafon, hamis API-válaszokkal tesztelve.
6. **Beállítások felület:** választó, kapcsolatteszt, állapotjelző, tartalék (alapból ki), váltásnapló.
7. **Törzsadat és párosítás:** CSV a mintaadathoz; a Parquet olvasó akkor készül, ha megvan a valódi fájl.
8. **Összehasonlító parancs és riport.**
9. **`TELEPITES.md`, dokumentáció, Windows CI, kiadás.**

## 5. Kockázatok

| Kockázat | Kezelés |
|---|---|
| **Felhasználási feltételek.** A Pro/Max keretek „szokásos, egyéni használatra” szólnak; szolgáltatásokhoz az Anthropic API-kulcsot javasol, és a korlátozást előzetes értesítés nélkül érvényesítheti | Éles, felügyelet nélküli üzemre a `claude_api` az ajánlott; a `claude_cli` egy fiókkal, a saját belépéseddel fut |
| **A levelek elhagyják a szervert** mindkét Claude módnál (név, telefonszám, rendelés) | Adatkezelési döntés kell; a `local` marad alapértelmezett; a felület kiírja, ha felhős mód aktív |
| **A szolgáltatás ma LocalSystem alatt fut**, az nem látja a te belépésedet | `claude_cli` esetén a szolgáltatást a belépett felhasználóval kell futtatni; a program ellenőrzi és jelzi |
| **A `--bare` később a `-p` alapértelmezése lesz**, és az nem olvassa az előfizetést | Verzió- és kapcsolatellenőrzés, érthető hibaüzenet |
| A belépés lejár, és csak böngészőben újítható | Óránkénti ellenőrzés, 7 napos figyelmeztetés |
| A homokozóban nincs helyi modell, Windows és API-kulcs | A riport `local` és `claude_api` része a te gépeden futtatandó |

## 6. Döntések (2026-12-23)

1. Egységár, pénznem és szállítási dátum bekerül a sémába, nem kötelező (`null` lehet).
2. A helyi mód is az új sémát használja az előrendelésnél.
3. **Nincs jóváhagyási lista a programban.** Minden sor azonnal a CSV-be kerül, a bizonytalan `ellenorzendo`
   jelöléssel; a jóváhagyás a külső webes felületen történik. Ez felülírja az eredeti „CSV-be csak ellenőrzött sor
   mehet” előírást.
4. A cikk- és partnerlista később érkezik, várhatóan Parquet formátumban.
5. Pro előfizetés; mindkét Claude mód elkészül.
6. Új igény: a teljes prompt menthető és visszatölthető legyen kiadás nélkül.

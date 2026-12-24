# Telepítés, biztonság, útmutatók: hibák (1.8.1)

**11 hiba: 0 súlyos, 6 közepes, 5 kicsi.** Mindet Linuxon, a lefordított programmal ismételtem meg. A Windowson futó részeket (telepítő, szolgáltatás) csak olvasni tudtam; ahol ez számít, odaírtam.

## Súlyos

Nem találtam.

## Közepes

### I-1 Ha a CSV-mappa nem érhető el, a program el sem indul, és a hibát sem lehet a paranccsal kijavítani

- **Mi történik:** Ha a kimeneti mappa hálózati megosztás, és a szerver indulásakor épp nem elérhető, az EfMailAgent nem indul el. A hibaüzenet ráadásul az adatmappát hibáztatja, nem a CSV-mappát. Ilyenkor minden parancs megáll, a javítására való is. Ugyanez történik, ha a csendes telepítésnél nem létező meghajtót adsz meg: az útmutató példájában `/OUTPUT=D:\csv` áll, és nem minden szerveren van D: meghajtó. A rossz mappa ekkor is elmentődik.
- **Előidézés:** 1. `configure --output /proc/nincs/csv`: angol hibaszöveggel leáll, de a mappa már bekerült a beállításokba. 2. Ezután a `print-token`, a `validate-rules`, a `configure --output <jó mappa>` és a sima indítás is ezt írja: „Az adatmappa nem hozható létre vagy nem írható”. 3. Futó, jól beállított programnál is: leállítás, a CSV-mappa elérhetetlenné tétele, indítás. Eredmény: leáll, kilépési kód 2. Elvárt: elindul, fogadja a leveleket, és jelzi, hogy a CSV-mappára vár.
- **Hol:** `src/EfMailAgent/Configuration/SettingsBootstrapper.cs:54-55`, `src/EfMailAgent/Cli/ServiceCommands.cs:36-52`, `installer/EfMailAgent.iss` (`configure` hívása)
- **Javítás:** A kimeneti mappa létrehozásának hibája induláskor csak figyelmeztetés legyen, a mappa valódi nevével. A feldolgozó írás előtt próbálja újra. A `configure` előbb hozza létre és próbálja ki a mappát, és csak utána mentsen. Hibánál magyar üzenet kell.

### I-2 Egy nagybetűvel beírt modellnév után a program a következő indításkor nem indul el

- **Mi történik:** A fizetős szolgáltatóknál a modell neve szabadon beírható. Ha a Z.AI-nál `GLM-5.3-Flash` formában írod be, és megadod az árát, a mentés sikeres. A fájlban viszont kétszer szerepel ugyanaz a modell, kis- és nagybetűvel, és ezt a program induláskor hibásnak tekinti. A szolgáltatás csak később, például egy újraindításnál áll meg, ezért nehéz rájönni az okára. Kettőspontot tartalmazó névnél (saját, finomhangolt modell) az ár vész el, és havi költségplafon mellett ez is megállítja az indulást.
- **Előidézés:** Beállítások, Z.AI: modell `GLM-5.3-Flash`, ár 0,15 és 0,5, mentés: „saved: true”. Újraindítás után: „Az appsettings.json nem érvényes JSON”. Másik eset: Mistral választva, modell `ft:mistral-5-nano:abc`, ár és 5 dolláros plafon, mentés sikeres; újraindítás után: „A havi költségplafonhoz egységár kell ehhez a modellhez”. Elvárt: amit a program elmentett, azzal el is indul.
- **Hol:** `src/EfMailAgent/Admin/SettingsService.cs:141` és `:147` (mentés), `src/EfMailAgent/Configuration/SettingsBootstrapper.cs:70` (betöltés)
- **Javítás:** Az árlista kulcsait kis- és nagybetűtől függetlenül kezeld, mentéskor cseréld a meglévő kulcsot. A betöltés közvetlenül JSON-ból történjen, mert a mostani módszer a kettőspontot elválasztónak veszi. A felületi mentés is próbálja vissza a fájlt, mielőtt élesíti; a `SettingsEditor.Update` ezt már megteszi.

### I-3 A parancssorból vagy kézzel módosított beállítást a felület következő mentése szó nélkül visszaírja

- **Mi történik:** Ha a program fut, és közben a `configure` paranccsal modellt váltasz, a parancs sikert jelez, de a futó program nem veszi észre. Ha ezután valaki a Beállítások oldalon bármit ment, a régi modell kerül vissza a fájlba. Az útmutató nem írja, hogy újraindítás kell.
- **Előidézés:** Futó program mellett `configure --llm-model uj-modell`. A fájlban `uj-modell` áll. A Beállítások oldal adatainak változatlan mentése után a fájlban újra a régi, üres érték van, figyelmeztetés nélkül. Elvárt: az új érték marad, vagy a program szól az eltérésről.
- **Hol:** `src/EfMailAgent/Admin/SettingsService.cs:147-157`, `src/EfMailAgent/Cli/ServiceCommands.cs` (`configure`), `docs/USER_GUIDE_HU.md:475`
- **Javítás:** Mentéskor csak azokat a kulcsokat írd, amelyek a betöltött állapothoz képest változtak, vagy jelezd, ha a fájl közben módosult. A `configure` írja ki, ha a program fut, és újra kell indítani. Ez kerüljön az útmutatóba is.

### I-4 A szabályokról készült automatikus mentés nem állítható vissza, ha a mappában szóközös nevű fájl van

- **Mi történik:** A „Gyári szabály betöltése” előtt mentés készül, és az útmutató szerint a „Korábbi állapotok” gombbal vissza lehet térni rá. Ha viszont a szabály mappájában van például egy `prompt - Másolat.md` (a Windows így nevezi el a másolatot), a mentés elkészül, a visszaállítást mégis megtagadja a program. A saját szabályod ekkor csak a zip fájlból, kézzel szedhető elő. Az exportált promptcsomag olvasása ugyanezt az ellenőrzést használja.
- **Előidézés:** Másold le a `prompt.md` fájlt `prompt - Másolat.md` néven, írj valamit a `prompt.md` végére, majd „Gyári szabály betöltése”. A másolat törlődik, a `prompt.md` lecserélődik. „Korábbi állapotok”, visszaállítás. Kapott: „Nem megengedett fájlnév a csomagban: rules/eloreendeles/prompt - Másolat.md”. Elvárt: a korábbi állapot visszaáll.
- **Hol:** `src/EfMailAgent/Admin/PromptPackageService.cs:295` (mentés minden fájlról) és `:390` (olvasáskor szigorúbb szabály)
- **Javítás:** A fájlnévben legyen megengedett a szóköz és a zárójel; a mappából kivezető és a Windowson tiltott nevek maradjanak tiltva. A mentést rögtön készítés után olvasd vissza, és ha nem olvasható, a csere ne induljon el.

### I-5 Sérült beállításfájl mellett az eltávolítás bent hagyja a kötelező bővítményt a Thunderbirdben

- **Mi történik:** Az eltávolító a bővítmény kivételéhez is beolvassa a beállításokat. Ha azok hibásak, a lépés megáll, és a Thunderbird szabályzatában marad a bővítmény kötelező telepítése. Ezt a felhasználó a Thunderbirdben nem tudja kikapcsolni. Az eltávolító nem figyeli a parancs hibakódját, így nem is szól. Elérhetetlen CSV-mappánál (I-1) ugyanez történik.
- **Előidézés:** `install-addon`, majd ürítsd ki az `appsettings.json` fájlt, és futtasd az `uninstall-addon` parancsot. Kapott: „Hibás beállítások”, kilépési kód 2, a `policies.json` változatlan. Elvárt: a bejegyzés eltűnik. A telepítő részét csak olvasással ellenőriztem.
- **Hol:** `src/EfMailAgent/Cli/AddonCommands.cs:50-52`, `installer/EfMailAgent.iss` (`[UninstallRun]`)
- **Javítás:** Az eltávolításhoz nem kellenek a beállítások, csak az adatmappa és a Thunderbird helye. Hibás beállításnál is fusson le, alapértékekkel.

### I-6 Máshová telepített Thunderbirdnél az eltávolítás „sikeres”, de a bővítmény kötelező marad

- **Mi történik:** Ha a Thunderbird nem a szokásos helyen van, a bővítményt a `--thunderbird-dir` kapcsolóval telepíted. A program ezt a helyet megjegyzi, de az `addon-status`, az újabb `install-addon` és az `uninstall-addon` nem használja. Az állapot ezért „nem található”, az eltávolítás pedig sikert jelez úgy, hogy semmit nem vett ki, és közben törli a megjegyzett helyet. A telepítő is kapcsoló nélkül hívja ezeket a parancsokat, ezért frissítéskor tévesen azt írja majd, hogy nincs Thunderbird.
- **Előidézés:** `install-addon --thunderbird-dir <mappa>`: siker. `addon-status`: „Thunderbird: nem található”, „JAVÍTANDÓ”. `install-addon`: hibakód 6. `uninstall-addon`: hibakód 0, a `policies.json` fájlban mégis ott a kötelező telepítés és a token. Elvárt: mindhárom megtalálja a megjegyzett mappát.
- **Hol:** `src/EfMailAgent/Cli/AddonCommands.cs:76`, `src/EfMailAgent/Addon/AddonInstaller.cs:173`
- **Javítás:** A parancsok is az `AddonSelfHealService.CreateInstaller` keresőjét használják, amely a megjegyzett mappákat is nézi. Ha az eltávolítás egyetlen Thunderbirdöt sem talált, írja ki.

## Kicsi

### I-7 Az útmutató kidolgozott példája nem menthető el

- **Mi történik:** A 4. fejezet a reklamációs szabályon mutatja be, hogyan vehetsz fel új levéltípust. A bemásolandó szöveg egy olyan kiegészítő fájlra hivatkozik, amely új szabálynál nem létezik.
- **Előidézés:** Új szabály `reklamacio` azonosítóval, majd a 4.1 pont szövege a `rule.yaml` helyére, Mentés. Kapott: „A skill fájl nem található: 'skills/partnerek.md'.” Elvárt: elmentődik.
- **Hol:** `docs/USER_GUIDE_HU.md:193-194`
- **Javítás:** A példában `skills: []` álljon, és a szöveg mondja meg, hogy a kiegészítő fájlt később a **+ Skill fájl** gomb veszi fel.

### I-8 Elgépelt beállításfájlnál a program nem mondja meg, hol a hiba

- **Mi történik:** Ha az `appsettings.json` fájlból kimarad egy vessző, az üzenet csak annyi, hogy a fájl nem tölthető be. A sor száma kimarad, és az sem derül ki, hogy mellette lehet egy jó `appsettings.json.bak` mentés. Három rokon eset: kétszer szereplő résznél angol programhiba jelenik meg; a kisbetűs `server` rész mellé a program egy második `Server` részt ír; futás közben elrontott fájlnál a felület mentése üres 500-as hibát ad.
- **Előidézés:** `{ "Server": { "Port": 47864 "Token":"x" } }`, majd `print-token`: „Failed to load configuration from file …”. A `{"Server":{"Port":1},"Server":{"Port":2}}` tartalomnál „Unhandled exception: System.ArgumentException”. Elvárt: magyar üzenet a sor számával és a mentés nevével.
- **Hol:** `src/EfMailAgent/Configuration/SettingsBootstrapper.cs:73` (a belső hiba elveszik) és `:131-142`, `src/EfMailAgent/Admin/SettingsService.cs:147`
- **Javítás:** Az üzenetbe kerüljön be a belső hiba helye és a `.bak` fájl neve. A kétszer szereplő kulcs is hibás beállításnak számítson. A `Server` és a `Token` keresése ne függjön a kis- és nagybetűtől. A mentés adjon magyar hibaszöveget.

### I-9 LM Studióval telepített gépen a módok összehasonlítása Ollamát keres

- **Mi történik:** Ha a telepítőben LM Studiót választasz, a program ezt használja, de „a helyi szerver fajtája” Ollama marad. Az összehasonlítás `local` módja ezért Ollamaként szólítja meg az LM Studiót, és kihagyja. A felületen egy mentés rendbe teszi.
- **Előidézés:** `configure --llm-provider openai_compatible --llm-base-url http://127.0.0.1:47865/v1 --llm-model m`. A fájlban `Provider` = `openai_compatible`, `LocalProvider` = `ollama`. A `compare --modes local --only 14,35` válasza: „Kimarad: Helyi modell (Ollama)”. Elvárt: LM Studio. A próbacímen nem futott szerver, a téves szolgáltató a kiírásból látszik.
- **Hol:** `src/EfMailAgent/Cli/ServiceCommands.cs:36`, `src/EfMailAgent/Cli/CompareCommand.cs:102`
- **Javítás:** A `configure` a helyi szolgáltatónál a `LocalProvider` értékét is állítsa be, ahogy a felület teszi.

### I-10 Két egyszerre végzett legelső indítás különböző tokent kaphat

- **Mi történik:** Ha a legelső indításkor két példány fut egyszerre, mindkettő új tokent készít, és az egyik felülírja a másikét. A nyertes példány olyan tokennel futhat, amely már nincs a fájlban, így a bővítmény és a belépés „hibás token” választ kapna. Csak a legelső indításnál, ritkán fordulhat elő; újraindítás megoldja.
- **Előidézés:** Hat egyszerre indított `print-token` egy új adatmappán három különböző tokent írt ki, és csak az egyik egyezett a fájllal. Elvárt: mind ugyanazt írja ki.
- **Hol:** `src/EfMailAgent/Configuration/SettingsBootstrapper.cs:39-42`
- **Javítás:** Az első fájlt úgy hozd létre, hogy meglévő fájlt ne írjon felül. Ha közben más elkészítette, azt olvasd be.

### I-11 Az útmutató más feliratokat ír, mint ami a képernyőn van

- **Mi történik:** A CSV módjánál az útmutató „Egy gyűjtő fájl” és „Levelenként külön fájl” választást említ. A felületen „Egy közös fájl” és „Levelenként egy fájl” áll.
- **Előidézés:** Vesd össze az útmutató 7.0 pontját a Beállítások oldal Kimenet részével.
- **Hol:** `docs/USER_GUIDE_HU.md:292`, `src/EfMailAgent/Admin/wwwroot/app.js:1716`
- **Javítás:** Az útmutató a képernyőn látható feliratokat használja.

## Valószínű, de nem igazolt

Ezeket csak a kódból olvastam ki, Windowson kell kipróbálni.

- **A telepítő előtt elindított, máshol lévő `EfMailAgent.exe` útban marad.** A telepítő csak akkor állítja le a futó programot, ha a telepítési mappában már van példány. Aki előbb dupla kattintással próbálta ki, annál a háttérben futó program foglalja a portot, és a szolgáltatás nem tud elindulni. A telepítő ráadásul frissítésnek veszi az ilyen gépet, és semmit nem kérdez. `installer/EfMailAgent.iss:191-196`. Javaslat: a leállítás ne függjön a telepítési mappától.
- **A záró oldal mindig azt írja, hogy a szolgáltatás fut,** akkor is, ha alatta a „Figyelem” rész szerint nem indult el. A cím mindig a 47811-es portot mutatja, frissítésnél is, ha átállítottad. `installer/EfMailAgent.iss:243-244`.
- **Csendes telepítésnél a részleges hiba láthatatlan.** Ha a beállítás vagy a szolgáltatás indítása nem sikerül, az csak a telepítő naplójában jelenik meg, a telepítő sikeres kódot adhat vissza. `installer/EfMailAgent.iss` (`CurStepChanged`).
- **`install-service --account` jelszó nélkül** üres jelszót állít be, és leállítja a működő szolgáltatást. `src/EfMailAgent/Service/ServiceManager.cs` (`Install`). Javaslat: jelszó nélkül álljon meg, mielőtt bármit módosít.
- **Helyi fiók jogai:** a program a `.\felhasznalo` alakot adja át az `icacls` parancsnak, amely ezt lehet, hogy nem ismeri fel. Ekkor a szolgáltatás fiókja nem kap jogot az adatmappára.
- **A token többet ér, mint amit a D-507 döntés feltételez.** A token birtokában a Beállításokban bármilyen program megadható Claude Code helyett, és a szolgáltatás elindítja. Ezt Linuxon kipróbáltam, működik. LocalSystem fióknál így a gép bármelyik felhasználója rendszergazdai joghoz juthat, ha a `policies.json` olvasható neki; ezt a részt nem próbáltam. Javaslat: a program elérési útját csak rendszergazda módosíthassa, vagy csak aláírt `claude.exe` induljon el.

## Átnézve, rendben

- Belépés: a bejelentkező link egyszer használható, és nem kerül a naplóba. Idegen oldalról érkező kérés 403-at, belépés nélküli 401-et kap.
- Szabályfájlok: a mappából kivezető útvonalat minden próbált formában elutasítja. A promptcsomagnál a kivezető név és a kicsomagolva túl nagy fájl is hibát ad.
- A megadott API-kulcs csak a saját fájljában van, naplóban és beállításfájlban nincs. A token a próbák után csak a beállításfájlban és a mentésében volt.
- `policies.json`: a mentés elkészül, a bejegyzések eltűnnek eltávolításkor. A mentésben (`policies.json.bak-…`) a token benne marad.
- Kipróbált parancsok: `export-prompts`, `import-prompts`, `test-rule`, `benchmark`, `open-admin`, `print-token`, `validate-rules`, `configure`. A szolgáltatás parancsai Linuxon érthető üzenetet adnak.
- A `compare` leírt parancsa elindul, de helyi AI nélkül csak a kihagyásig jutott.
- Az útmutatókban említett fontosabb gombok az I-11 kivételével megvannak a felületen (szövegkereséssel nézve).
- Az 1.8.1 telepítő- és `policies.json`-javításaiban olvasva nem találtam visszalépést. A `build.ps1` és a GitHub-folyamat olvasva rendben.

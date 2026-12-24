# Thunderbird-bővítmény és kapcsolata a programmal: hibák (1.8.1)

**12 hiba: 3 súlyos, 3 közepes, 6 kicsi.** A T-2 új, az 1.8.1 hozta. A T-4 és a T-8 egy korábbi javítás (C-2, C-11) hiánya.

Valódi Thunderbird nem volt kéznél. Az utánzat mellett a Thunderbird 128 és 140 nyilvános forrásából vett levélbontó kódot
futtattam. A T-3 a valódi programmal is megismételhető volt.

## Súlyos

### T-1 A Thunderbird 140-ben egyes levelek szövegét a bővítmény üresnek látja

- **Mi történik:** egyes levelezőrendszerek a levél szövegéhez külön azonosítót (`Content-ID` fejlécet) tesznek. Tudomásom
  szerint a Microsoft 365 is ilyen. A Thunderbird 140 az ilyen szöveget név nélküli mellékletnek veszi, ezért a bővítmény
  nem kapja meg. A levél „AI: hiba” címkét kap, és a kézi beküldés sem segít. Rosszabb, ha csak az egyik szövegrész ilyen:
  ekkor a többi rész bemegy, a rendelés pedig jelzés nélkül kimarad.
- **Előidézés:** HTML-levél ezzel a fejléccel: `Content-Type: text/html; charset="utf-8"`, alatta `Content-ID: <2@example.com>`,
  a szöveg „10 db horog”.
  - Elvárt: a „10 db horog” megérkezik a programba.
  - Tényleges: a Thunderbird 140 kódja nem ad vissza szövegrészt. A beküldés üres, a program 400-as választ ad.
  - Két résznél (rendelés azonosítóval, utána „Ez a levél vírusmentes.” azonosító nélkül) csak a „vírusmentes” mondat ment be,
    „AI: sorban” címkével.
  - A Thunderbird 128-ban ez csak akkor fordul elő, ha a résznél `Content-Disposition: inline` is van. A 153-as kiadás már jó.
- **Hol:** `addon/src/core/agent.js` `extractBodies`; `addon/src/core/payload.js:68` (`isInlineText`). A Thunderbird oldalán:
  `ExtensionMessages.sys.mjs`, `getAttachmentName` (esr140: a `content-id` ág név nélkül is mellékletnek veszi).
- **Javítás:** a `getFull` fájában a `text/plain` és `text/html` rész, amelynél a `name` üres szöveg (`''`), és nincs
  `Content-Disposition: attachment`, számítson levélszövegnek. A tartalmát a `messages.getAttachmentFile(id, partName)` adja; a
  bájtokat a rész `content-type` fejlécében lévő karakterkészlettel kell visszafejteni. Ha ez nem sikerül, a levél ne menjen be
  jelzés nélkül. Kerüljön be teszt ilyen fával, és próbáld ki valódi Thunderbird 140-nel is.

### T-2 Ha a levél egyszerű szöveges változata hiányos, a rendelés többi tétele elvész (az 1.8.1 hozta)

- **Mi történik:** sok levél két változatban érkezik: egyszerű szövegként és formázva. Az 1.8.1 csak az egyiket küldi be. Az
  egyszerű szöveget választja, ha az legalább harmadakkora, mint a formázott, és nem nézi meg, hogy ugyanaz van-e bennük.
  A kimaradt tételekre semmi nem figyelmeztet. Az 1.8.0 ilyenkor a formázott szöveget is hozzátette.
- **Előidézés:** egy levél két változattal.
  - Egyszerű: „Kedves Címzett! Új rendelés érkezett. 10 db feeder bot. További tételek a HTML változatban.”
  - Formázott: táblázat három tétellel: 10 db feeder bot, 20 db method horog 12, 5 db etetőkosár 30 g.
  - Elvárt: mindhárom tétel bemegy. Tényleges: csak a 10 db feeder bot.
  - Ugyanez rövid rendelésnél: az egyszerű változat „Ez a levél HTML formátumú. Kérjük, HTML-képes levelezővel nyisd meg.”,
    a formázott két tétel. A programba csak ez a mondat jut el, rendelés nélkül.
- **Hol:** `addon/src/core/payload.js:59` (`size(plain) * 3 >= size(rich)`).
- **Javítás:** méret helyett tartalom döntsön, a meglévő `covers` függvénnyel, a szöveggé alakított HTML-lel:
  1. Ha az egyszerű szövegben minden szó és szám megvan a formázottból, az egyszerű menjen.
  2. Ha a formázottban van meg minden az egyszerűből (például fejlécsáv miatt), a formázott menjen.
  3. Ha egyik sem teljes, menjen mindkettő, és a feladat legyen „ellenőrzendő”.

  A számokat hiánytalanul kell összevetni: a 90%-os szóegyezés egy kimaradt tételt is elfogad.

### T-3 Ha a szabály épp hibás vagy ki van kapcsolva, a közben érkező rendelések nyom nélkül kimaradnak

- **Mi történik:** hibás `rule.yaml` esetén a szabály kikerül a listából. A közben érkező leveleket a bővítmény nem küldi be, és a
  szabály javítása után sem nézi meg újra. A kimenő sorban várakozó levelet pedig törli, mert a program azt feleli: „nincs
  illeszkedő szabály”. Nincs címke, nincs bejegyzés az előzményekben, a naplóban sincs róla sor. A levél csak akkor kerül elő, ha
  a Thunderbird néhány napon belül újraindul, vagy te indítasz visszamenőleges keresést.
- **Előidézés:** a valódi programmal, a bővítmény felől megszakított kapcsolattal.
  1. A program nem elérhető, érkezik egy „Előrendelés” tárgyú levél. A kimenő sorba kerül.
  2. A `rule.yaml` fájlban a `priority` helyére `priorty` kerül. A kapcsolat helyreáll.
  3. Egy perc múlva a kimenő sor üres. A levélen nincs címke, az előzményekben nincs bejegyzés.
  4. Érkezik egy második „Előrendelés” levél: az eredmény `no-match`.
  5. A `rule.yaml` kijavítva, a bővítmény letölti a szabályt. Elvárt: mindkét levél bemegy. Tényleges: egyik sem.
- **Hol:** `addon/src/core/agent.js` `flushOutbox` (a 422-es válasz ágán csak `continue` van), `handleCandidate` és
  `refreshMatchers`.
- **Javítás:** két lépés kell.
  - 422-nél a kimenő sorban lévő levél maradjon a sorban, például 3 napig, majd kapjon „AI: hiba” címkét és előzménybejegyzést.
  - Ha a `rulesVersion` változott, a `refreshMatchers` után fusson le a visszamenőleges keresés. Elég attól az időponttól
    keresni, amikor utoljára jó volt a szabálylista, így egy új kulcsszó nem indít el sok régi levelet.

## Közepes

### T-4 Ha a levélnek harmadik szöveges változata is van, a rendelés kétszer megy be

- **Mi történik:** egyes küldők a két szokásos változat mellé egy harmadikat is tesznek (például `text/x-amp-html`; a naptármeghívó
  is ilyen). Ekkor a C-2 javítása nem lép életbe, és a régi, kétszerező út fut.
- **Előidézés:** egyszerű változat „10 db feeder bot, 20 db horog”. A formázott ugyanez, fölötte „KÜLSŐ LEVÉL! Ismeretlen
  feladótól érkezett.” A harmadik változat `text/x-amp-html`. Elvárt: a tételek egyszer. Tényleges: a beküldött szövegben kétszer
  szerepelnek.
- **Hol:** `addon/src/core/payload.js:62-63`. A Thunderbird `listInlineTextParts` hívása minden `text/*` részt felsorol, a
  `chooseParts` viszont csak a `text/plain` és `text/html` részeket számolja, ezért eltérést lát, és `null` az eredménye.
- **Javítás:** a `chooseParts` elején a `contents` listából maradjon ki minden, ami nem `text/plain` vagy `text/html`. Az utánzat
  `listInlineTextParts` hívása adjon vissza minden `text/*` részt, ahogy a valódi.

### T-5 A kézi beküldés elutasításáról nem kapsz visszajelzést

- **Mi történik:** jobb gomb > „Küldés AI feldolgozásra”. Ha a program a szabályt már nem ismeri vagy kikapcsolták, a levéllel
  semmi nem történik. Nem kap címkét, és az előzményekben sem látszik. Azt hiheted, hogy bement.
- **Előidézés:** kapcsold ki a szabályt, majd egy percen belül, a menü frissülése előtt küldj be kézzel egy levelet. Elvárt: „AI:
  hiba” címke és ok az előzményekben. Tényleges: az eredmény `no-match`, címke és bejegyzés nincs. Utánzattal, 422-es válasszal
  kipróbálva.
- **Hol:** `addon/src/core/agent.js` `submitPayload`, a `error.status === 422` ág.
- **Javítás:** ha a `payload.source` értéke `manual`, a 422 is a `notSubmitted` függvényre menjen, a program üzenetével.

### T-6 Ha a bővítmény első indulásakor nem érhető el a program, a korábbi levelek kimaradnak

- **Mi történik:** a bővítmény induláskor átnézi az elmúlt 3 nap leveleit. Ha ekkor még nincs szabálylistája, mert a program nem
  fut vagy nincs beírva a token, a keresés elmarad. A kapcsolat létrejötte után sem pótolja, csak a Thunderbird következő
  indulásakor.
- **Előidézés:** a postaládában van egy tegnapi „Előrendelés” levél. A bővítmény először indul, a program áll. A program ezután
  elindul, a bővítmény letölti a szabályokat. Elvárt: a tegnapi levél bemegy. Tényleges: 0 beküldés, nincs címke.
- **Hol:** `addon/src/core/agent.js` `backfill` (`if (!matchers) return …`) és `onStartup`.
- **Javítás:** az elmaradt keresést jegyezze fel a `storage.local` tárolóban (például `backfillDue: true`), és a következő sikeres
  `refreshMatchers` után fusson le. Ugyanez kell, ha a bővítményt a beállításaiban ki-, majd visszakapcsolod: a közben érkezett
  levél most is kimarad (kipróbálva).

## Kicsi

### T-7 Ha ugyanaz a levél két helyen is megvan, az egyik példányon örökre „AI: sorban” marad

- **Mi történik:** a rendelés egyszer kerül be, ez jó. A végső címkét viszont csak az utoljára beküldött példány kapja meg.
- **Előidézés:** ugyanaz a levél két fiók beérkezett mappájába érkezik. A feldolgozás után az egyik „AI: ellenőrzendő”, a másik „AI:
  sorban”. Újrafuttatás és a Thunderbird újraindítása után is az marad.
- **Hol:** `addon/src/core/agent.js` `accepted` (az `openJobs[jobId]` egyetlen `tbMessageId` értéket tárol, a második felülírja),
  `findLetter` (az első találatnál megáll).
- **Javítás:** a feladathoz `tbMessageIds` lista tartozzon, és a `setStatusTag` mindegyiket címkézze.

### T-8 Ha a program nem ismeri a feladatot, a levél örökre „AI: sorban” marad (a C-11 javítása hiányos)

- **Mi történik:** 404-es válaszra a bővítmény elfelejti a feladatot, de a címkéhez nem nyúl. Ez akkor fordul elő, ha a program
  adatait törölték, vagy ha átmenetileg más program válaszol a porton. A levelet a visszamenőleges keresés is kihagyja, mert
  már van rajta címke. Törölt adatoknál a még fel nem dolgozott rendelés így bent marad.
- **Előidézés:** egy levél sorban áll, a feladat lekérdezésére egyszer 404 jön, majd a program újra jól válaszol, „kész”
  állapottal. Elvárt: „AI: kész”. Tényleges: „AI: sorban”, újraindítás után is.
- **Hol:** `addon/src/core/agent.js` `pollJobs` (`job === null`), `checkReruns` (`!job`).
- **Javítás:** 404 után a bővítmény kérdezze le az `/api/health` címet. Ha nem a mi programunk válaszol, ne töröljön semmit. Ha igen,
  vegye le a „sorban” címkét, és küldje be újra a levelet; a Message-ID miatt nem lesz dupla.

### T-9 A kézzel választott szabály elvész, ha a levél már a kimenő sorban van

- **Mi történik:** a program nem elérhető, a levél a kimenő sorban vár. Hiába küldöd be kézzel egy másik szabállyal, később a tárgy
  szerinti szabállyal megy be.
- **Előidézés:** „Előrendelés” tárgyú levél a kimenő sorban, kézi beküldés az `arajanlat` szabállyal, majd a program elindul.
  Elvárt: `arajanlat`. Tényleges: `eloreendeles`.
- **Hol:** `addon/src/core/agent.js` `enqueueOutbox` (ha a Message-ID már a sorban van, azonnal visszatér).
- **Javítás:** ha az új beküldés `manual`, cserélje le a sorban lévő bejegyzés `payload` értékét.

### T-10 A visszamenőleges keresés akkor is „beküldve” üzenetet ír, ha semmi nem ment be

- **Mi történik:** ha a program áll, a levelek csak a kimenő sorba kerülnek, mégis ez jelenik meg zölden: „beküldve: 1”. Ha még
  nincs szabálylista vagy a bővítmény ki van kapcsolva, az üzenet „Átnézve: 0 levél, beküldve: 0”, szintén zölden, ok nélkül.
- **Előidézés:** a program áll, egy illeszkedő levél vár, „Visszamenőleges keresés most”. Az eredmény `submitted: 1`, a kimenő
  sorban 1 levél. Az oldal szövegét a kódból olvastam ki.
- **Hol:** `addon/src/core/agent.js` `backfill` (`submitted += 1` minden eredménynél); `addon/options/options.js` `rescan`.
- **Javítás:** a `submitMessage` eredménye szerint külön számolja a `accepted`, `queued` és `rejected` leveleket. Ha a keresés nem
  futott le, a `backfill` adjon okot is, és az oldal ezt írja ki.

### T-11 A Thunderbird 128-ban egy hibás karakterkód olvashatatlanná teszi az egész levelet

- **Mi történik:** a 140 előtti Thunderbirdnél a bővítmény saját HTML-átalakítója fut. Egy érvénytelen karakterkódnál hibával
  leáll, és a levél „AI: hiba” címkét kap. Több ismert jelölés pedig átalakítatlanul marad a szövegben.
- **Előidézés:** `<p>10 db &#9999999999; horog</p>`. Elvárt: „10 db horog”. Tényleges: „Invalid code point” hiba. A `10&frac34;`
  szövegből `10&frac34;` marad, az „5&#150;10” gondolatjele pedig láthatatlan jel lesz.
- **Hol:** `addon/src/core/htmlToText.js` `decodeEntities`.
- **Javítás:** a háttéroldalon van `DOMParser`; az entitásokat azzal kell feloldani. Ha marad a saját táblázat: a 0x10FFFF fölötti és
  a 0xD800–0xDFFF közötti kód legyen U+FFFD (a párban álló kódokat előbb össze kell vonni), a 128–159 közöttit pedig
  Windows-1252 szerint kell olvasni.

### T-12 Ha átnevezel egy figyelt mappát, a bővítmény szó nélkül abbahagyja a figyelését

- **Mi történik:** a mappa azonosítója az útvonalából áll, ezért átnevezéskor megváltozik. A bővítmény a régi mappát keresi, nem
  találja, és nem szól.
- **Előidézés:** a beállításban `INBOX/Regi` szerepel, a mappa új neve `INBOX/Uj`. Ide érkezik egy „Előrendelés” levél. Elvárt:
  beküldés vagy figyelmeztetés. Tényleges: 0 beküldés, a naplóban sincs figyelmeztetés, a visszamenőleges keresés is kihagyja.
- **Hol:** `addon/src/core/agent.js` `isWatched` és `watchedFolders`; `addon/options/options.js` `renderFolders`.
- **Javítás:** a beállítások oldala pirossal sorolja fel a nem létező figyelt mappákat. A `folders.onRenamed` és a
  `folders.onMoved` eseményre az azonosító frissüljön.

## Valószínű, de nem igazolt

- **Lassú levélkeresés nagy postaládában.** Ha egy levelet töröltek vagy másik fiókba tettek, a bővítmény az összes fiók összes
  mappájában keresi (`messages.query` csak `headerMessageId` értékkel). A Thunderbird kódja ilyenkor minden levelet egyenként
  megnéz. Több százezer levélnél ez hosszabb ideig is tarthat, és közben a bővítmény mást nem csinál. Mérni kell. Segíthet, ha
  előbb a levél eredeti mappájában és a figyelt mappákban keres.
- **Hosszabb IMAP-kimaradás.** Az olvashatatlan levelet a bővítmény egyszer, legkésőbb 15 perc múlva próbálja újra, utána „AI: hiba”
  lesz. Ha a levélkiszolgáló ennél tovább nem elérhető, ezeket kézzel kell beküldened. A kódból látszik, valódi kieséssel nem próbáltam.

## Átnézve, rendben

- **A részek egyezése:** a `getFull` és a `listInlineTextParts` ugyanazt a sorrendet adja a 128-ban és a 140-ben. A külső
  `message/rfc822` burok, a nagybetűs típusnevek, a hiányzó `Content-Type`, a csatolt `.txt` és a csatolt levél sem okoz eltérést.
- **HTML szöveggé alakítása a 140-ben:** a Thunderbird forrása szerint a táblázatcellák közé tabulátor, a sorok végére sortörés kerül.
- **Kapcsolat:** a Thunderbird 128 és 140 kódja a `127.0.0.1` címet nem írja át `https`-re. A token minden `/api` híváshoz kell. Az
  időtúllépés utáni ismételt beküldés nem okoz dupla feladatot.
- **API-ellenőrzések:** rossz `limit` és `status`, ismeretlen feladat, hibás karakter, 400 000 karakteres ékezetes szöveg HTML-lel:
  mind értelmes választ kapott, 500-as hiba nem volt.
- **Címkézés:** Thunderbird-újraindítás után a jó levél kapja a címkét. Az újrafuttatás figyelésében (14 nap,
  200 levél) sem találtam mást, mint a T-7 és a T-8. Ez a kód és a meglévő tesztek átnézésén alapul.
- **Ébresztők és egyszerre futó kezelők:** a kezelők sorban futnak, a hiányzó ébresztők pótlódnak.
- **Tárgy-egyeztetés:** a C# és a JavaScript szabályait soronként összevetettem, eltérést nem láttam. Nagy, véletlen
  tesztet nem futtattam.

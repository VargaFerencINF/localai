# Kezelőfelület: hibák (1.8.1)

**16 hiba: 0 súlyos, 4 közepes, 12 kicsi.** Mindet előidéztük valódi böngészőben (Chromium), szimulált AI-val. Ahol lassú válasz kellett hozzá, azt a böngészőben lassítottuk, és ezt jelezzük.

A rövid nevek: `app.js`, `app.css` = `src/EfMailAgent/Admin/wwwroot/`.

## Súlyos

Nincs.

## Közepes

### F-1 Lassú válasznál a szabály kapcsolója és a megnyitott szövege még mindig eltérhet
- **Mi történik:** Kikapcsolsz egy szabályt, de az mégis bekapcsolva marad, vagy a következő mentés csendben visszakapcsolja. Így olyan levelek is feldolgozásra kerülhetnek, amelyeket épp le akartál állítani. Az 1.8.1 B-3 javítása ezt a két esetet nem fedi le.
- **Előidézés:** (lassított válasszal, 0,8-0,9 mp; gyors helyi gépen kevéssé valószínű)
  - Szabályok, `rule.yaml` nyitva, írj bele valamit, Ctrl+S, és még a mentés alatt kapcsold ki a szabályt a listában. Várt: kikapcsolva. Tényleges: a fájlban `enabled: true`, a szabály fut, a szerkesztőben viszont `enabled: false` áll.
  - Nyisd meg a szabályt, és kapcsold ki, mielőtt a szöveg megjelenik. A szerkesztőben `enabled: true` látszik, a fájlban `enabled: false` van. Ha ezt a szöveget mented, a szabály visszakapcsol.
- **Hol:** `app.js:636-646` (`followSwitch` kilép, ha az `openYaml` még üres), `app.js:740`, `app.js:756-762` (a mentés a régi szöveget küldi).
- **Javítás:** a mentés és a kapcsolás egymás után fusson, ne egyszerre. Ha a kapcsoláskor a `rule.yaml` éppen töltődik, a betöltés induljon újra (`drawEditor()`).

### F-2 Hosszabb szabálynévnél a név rálóg a kapcsolóra és a szerkesztőre
- **Mi történik:** A bal oldali listában a szabály neve nem törik új sorba. Átfut a kapcsolón, még hosszabb névnél a szerkesztő alá is. A program saját ajánlata, a „… (másolat)” végű név is ilyen, a szokásos asztali szélességen.
- **Előidézés:** 1440 képpont széles ablak, Új szabály, név: „Reklamáció feldolgozás (másolat)”. Várt: a név két sorba törik. Tényleges: a név a 354. képpontig ér, a kapcsoló a 303.-nál kezdődik. 1100 képpontnál és telefonon egy hosszabb név ugyanígy kilóg.
- **Hol:** `app.css:219`; az ok az `app.css:132` (minden gombra `white-space: nowrap`), ezért az `overflow-wrap` nem érvényesül.
- **Javítás:** a `.rule-item .title .open-rule` kapjon `white-space: normal` értéket is.

### F-3 A Teljesítmény táblázatában egy átlagos hosszú tárgy kitolja a számokat
- **Mi történik:** Az „Idő”, „Token/mp” és „Tokenek” oszlop részben vagy egészen kicsúszik a képből, pedig az oldal éppen ezekről szól. A leghosszabb tárgy szabja meg a táblázat szélességét, a tárgy nem rövidül „…”-ra.
- **Előidézés:** dolgozz fel egy levelet ezzel a tárggyal: „Fwd: Előrendelés: Horgász Centrum Kft., tavaszi szezon, második szállítás és pótlás”, majd nyisd meg a Teljesítmény oldalt. Mért érték 1440 és 1920 képpontnál is: a táblázat 1058 képpont széles, a helye 816.
- **Hol:** `app.js:1852-1856`, `app.css:167` (az `.ellipsis` 100%-os szélessége rögzítetlen oszlopnál nem korlátoz).
- **Javítás:** a táblázat kapjon rögzített elrendezést és oszlopszélességeket, mint az Áttekintés levéllistája (`table.jobs` és `colgroup`).

### F-4 Telefonon a megnyitott rendelésből nem látszik a mennyiség
- **Mi történik:** A levélpanelen csak a „Cikkszám” és a „Cikk” oszlop fér ki. A mennyiség, az ár és az állapot oldalra görgetve érhető el, de erre semmi nem utal. A sorok teljesnek látszanak, így az „ellenőrzendő” tétel oka is rejtve marad.
- **Előidézés:** 390 képpont széles ablak, nyiss meg egy kész rendelést. A „Mennyiség” oszlop a 393. képpontnál kezdődik, a táblázat 785 képpont széles a 354 képpontos helyen. A Tesztkonzol eredményénél ugyanez.
- **Hol:** `app.js:182` (`rowsTable`), `app.css` (nincs keskeny képernyőre szóló szabály a `.order` táblázatra).
- **Javítás:** keskeny képernyőn a tételek egymás alatt, kártyaként jelenjenek meg, mint a levéllista, vagy a mennyiség és az állapot kerüljön a cikk neve alá.

## Kicsi

### F-5 Lejárt belépés után megáll a modellfrissítés kijelzése, és elmarad az átállás
- **Mi történik:** Ha a belépés modell-letöltés közben jár le, akkor belépés után a letöltési sáv örökre a régi értéken áll. A letöltés a háttérben elkészül, de az ígért átállás és a régi modell törlésének kérdése csak akkor jön, ha újra megnyitod a Beállításokat. Az 1.8.1 B-19 javítása csak a megszakadt kapcsolatot kezeli.
- **Előidézés:** (ál-Ollamával) Beállítások, „Frissítés: qwen3.5:4b”, közben a belépési süti törlése, majd újra belépés. 10 másodperccel a letöltés vége után is ez áll ott: „0,1 GB / 1,0 GB”, a beállított modell a régi.
- **Hol:** `app.js:1620` (minden 401-es válasznál kilép a figyelésből).
- **Javítás:** 401-nél várja meg az `efm:login` eseményt, és folytassa a figyelést.

### F-6 A Tesztkonzol visszatéréskor másik szabályra áll
- **Mi történik:** A beírt levél megmarad, ha átnézel egy másik oldalra, de a kiválasztott szabály visszaáll az elsőre. Könnyen rossz szabállyal futtatod a tesztet.
- **Előidézés:** Tesztkonzol, válaszd a második szabályt, írj be szöveget, Napló, majd vissza a menüből. A szöveg ott van, a szabály viszont újra az első.
- **Hol:** `app.js:922-929` és a mezők megőrzése alatta (a `testLetter` csak a tárgyat, a feladót és a szöveget őrzi).
- **Javítás:** a szabály azonosítóját is őrizze meg; a címben kapott szabály maradjon az erősebb.

### F-7 Futó teszt eredménye szó nélkül elvész, ha másik oldalra lépsz
- **Mi történik:** A Tesztkonzol futása és a „Kapcsolat tesztelése” percekig is tarthat. Ha közben átnézel egy másik oldalra, az eredmény sehol nem jelenik meg, és nincs figyelmeztetés. Fizetős szolgáltatónál az újabb futtatás újra pénzbe kerül.
- **Előidézés:** Tesztkonzol, Futtatás, azonnal Szabályok, 2,5 mp múlva vissza: az üres kezdőszöveg látszik. A Beállításokban ugyanígy eltűnik a futó teszt, és a gomb azonnal újra nyomható.
- **Hol:** `app.js:966-984`, `app.js:1200-1240`.
- **Javítás:** az utolsó eredmény maradjon meg a memóriában, és visszatéréskor jelenjen meg; legalább kérdezzen rá, mielőtt futó teszt közben elhagyod az oldalt.

### F-8 A Vissza gomb elrontja az előzményeket, ha a „nincsenek mentve” kérdésre a Mégse gombot nyomod
- **Mi történik:** Maradsz az oldalon, ez jó. A böngésző viszont elfelejti az előző oldalt: a következő Vissza eggyel korábbra ugrik.
- **Előidézés:** Áttekintés, Napló, Beállítások, írj át egy mezőt, Vissza, Mégse. Aztán megint Vissza, és most OK. Várt: Napló. Tényleges: Áttekintés.
- **Hol:** `app.js:328` (`replaceState` a már visszaléptetett előzményt írja felül).
- **Javítás:** a program tartsa számon a helyét az előzményekben (`history.state`), és Mégse esetén `history.go()` hívással lépjen vissza oda, ahol volt.

### F-9 Az Áttekintésen és a levélpanelen a frissítés megszakítja, amit csinálsz
- **Mi történik:** Az Áttekintésen 10 másodpercenként eltűnik a szövegkijelölés, így egy hosszabb hibaüzenetet nehéz kimásolni. A levélpanelen a kinyitott „A levél szövege” rész becsukódik, amikor a levél állapota változik.
- **Előidézés:** jelöld ki az egyik állomás szövegét, várj 11 másodpercet: a kijelölés üres. Illetve nyiss meg egy sorban álló levelet, nyisd ki a szövegét, és várd meg, amíg elkészül.
- **Hol:** `app.js:458` és a `draw` (minden elemet újraépít, akkor is, ha semmi nem változott); `app.js:560` (`drawJob` mindent újrarajzol).
- **Javítás:** ha a válasz ugyanaz, mint az előző, ne rajzoljon újra (a Teljesítmény oldalon már így van). A panel a kinyitott részeket címük szerint nyissa ki újra.

### F-10 A „Kapcsolat tesztelése” belső nevet ír ki hibás számnál
- **Mi történik:** A nagy Mentés már a mező nevét mondja, a teszt viszont nem, ezért nem derül ki, mit kell kijavítani.
- **Előidézés:** Beállítások, töröld ki az Időkorlátot, Kapcsolat tesztelése. Megjelenik: „Llm.TimeoutSeconds érvénytelen: 0 (1 és 3600 közötti szám kell).”, pedig nullát nem is írtál be.
- **Hol:** `app.js:1226` (a szöveg nem megy át a `settingsError` függvényen, és a `numberErrors` sem fut le előtte).
- **Javítás:** a teszt előtt is fusson le a számok ellenőrzése, a hibaszöveg pedig menjen át a `settingsError` függvényen.

### F-11 A kikapcsolás után „Bekapcsolva” üzenet jelenhet meg
- **Mi történik:** Ha gyorsan oda-vissza kapcsolsz egy szabályt, mindkét üzenet az utolsó állást mondja. A végállapot helyes.
- **Előidézés:** (0,6 mp-es válasszal) bekapcsolt szabálynál kattints kétszer a kapcsolóra. Tényleges: két „Bekapcsolva” üzenet. Várt: egy „Kikapcsolva”, majd egy „Bekapcsolva”.
- **Hol:** `app.js:670-672` (a válasz után olvassa ki a kapcsoló állását).
- **Javítás:** a kért állást a hívás előtt tegye el, és a válasz után azt használja.

### F-12 Az egyéb modell mezőjét kiürítve egy betű letöltését ajánlja
- **Mi történik:** Ha beírsz egy modellnevet, majd kitörlöd, a gomb az utolsó betűt kínálja letöltésre, a táblázatban pedig egyik modell sincs kijelölve.
- **Előidézés:** (ál-Ollamával) „ab” beírása az egyéb modell mezőbe, majd két visszatörlés. A gomb felirata „a letöltése”, és megnyomható.
- **Hol:** `app.js:1474-1477` (üres értéknél a `selected` a régi marad).
- **Javítás:** üres mezőnél álljon vissza az előzőleg kijelölt modell, vagy legyen tiltva a gomb.

### F-13 Negatív számnál félrevezető a magyarázat
- **Mi történik:** A −1-re azt írja: „legalább 0, és nem lehet ilyen nagy”.
- **Előidézés:** Beállítások, Claude API-kulccsal, Havi költségplafon: -1, Mentés. (A „nem lehet ilyen nagy” csak egymilliárd fölött lenne igaz.)
- **Hol:** `app.js:1249`.
- **Javítás:** külön mondat a túl kicsi és a túl nagy számra: „legalább 0 legyen”, illetve „ez túl nagy szám”.

### F-14 Belső nevek és parancssori tanács a hibaüzenetekben
- **Mi történik:** Három üzenet olyasmit említ, ami a képernyőn nincs, vagy hibás a nyelvtana.
- **Előidézés:**
  - CSV-fájlnév `a/b?.csv`, Mentés: „Az 'output.file' nem tartalmazhat mappát…”. A mező neve itt „Fájlnév”.
  - „Telepítés a Thunderbirdbe”, ha nincs Thunderbird: „(registry, Program Files). Add meg a mappáját: --thunderbird-dir …”. Ezt a felületen sehol nem tudod megadni.
  - Elválasztó és Tizedesjel is vessző: „„Tizedesjel” nem egyezhet meg a „Elválasztó” értékével.” Helyesen: „A „Tizedesjel” nem egyezhet meg az „Elválasztó” értékével.”
- **Hol:** `src/EfMailAgent/Rules/RuleLoader.cs:296` (és `278`, `287`, `301`, `305`), `src/EfMailAgent/Addon/AddonInstaller.cs:266`, `src/EfMailAgent/Configuration/SettingsValidator.cs:65`.
- **Javítás:** a felületen az `'output.file'` helyett „a CSV-fájl neve” álljon; a bővítménynél a felület ezt írja: „Telepítsd a Thunderbirdöt, majd próbáld újra.”; a harmadik mondat kapjon névelőt.

### F-15 Tizedespont a magyar számokban a Teljesítmény oldalon
- **Mi történik:** A betöltött modell mérete „2.6 GB”, a Beállításokban ugyanez „2,6 GB”.
- **Előidézés:** (ál-Ollamával) Ollama szolgáltató betöltött modellel, Teljesítmény, „AI modell” kártya: „2.6 GB, processzoron fut”.
- **Hol:** `app.js:1821`; ugyanez a minta a videókártya memóriájánál: `app.js:1508`, `1818`, `1864` (ezt a gépen, videókártya nélkül, nem láttuk).
- **Javítás:** ezek is a magyar számformázást használják (`toLocaleString('hu-HU')`).

### F-16 Telefonon a terhelés grafikonjának feliratai olvashatatlanok
- **Mi történik:** A grafikon a szélességgel együtt zsugorodik, a „100%” és a „-15 perc” feliratok körülbelül 5 képpont magasak lesznek.
- **Előidézés:** 390 képpont széles ablak, Teljesítmény.
- **Hol:** `app.js`, `lineChart` (rögzített 720 egység szélesség), `app.css:319-321`.
- **Javítás:** a rajz a tényleges szélességhez igazodjon, így a betűméret nem zsugorodik.

## Valószínű, de nem igazolt

- Ha a Beállítások oldal betöltése közben jár le a belépés, belépés után „A munkamenet lejárt” felirat marad az AI, a törzsek és a bővítmény részénél, amíg újra nem töltöd az oldalt. Mesterségesen előidéztük, de a valóságban csak ezredmásodperces egybeesésnél jöhet elő, ezért nem számoltuk hibának.
- Üres `prompt.md` figyelmeztetés nélkül menthető. Lehet szándékos (minden az alap rendszerpromptban), de elütésnél nem derül ki.

## Átnézve, rendben

- **Szélességek:** 320, 390, 700, 1100, 1440, 1920 képpont, mind a hat oldal és a levélpanel. Az oldal egyiknél sem görög vízszintesen (a fenti kivételekkel).
- **Színek:** az öt stílus világos és sötét módban. Nem találtunk nehezen olvasható szöveget; az Ollama-varázsló letöltött modellekkel nem volt benne.
- **Furcsa szövegek:** HTML, idézőjel, emoji a tárgyban, a feladóban és a szabály nevében: szövegként jelennek meg, semmi nem fut le.
- **Billentyűzet:** minden oldalon végig lehet menni, a kijelölés látszik, a mentősáv nem takar. A szerkesztőből ki lehet lépni, a panel bezárása visszaadja a kijelölést a sorra.
- **Lejárt belépés:** a szerkesztett szöveg megmarad, és egy másik lapon történt belépés után is folytatódik.
- **Megszakadt kapcsolat:** sáv jelzi, a panel és az oldal „Újra” gombot ad, a mentés megismételhető, a sáv magától eltűnik.
- **Beállítások:** rossz API-kulcs, rejtett csempén maradt kulcs, ismeretlen modell ára, dupla mentés, hibás és túl nagy törzsfájl, CSV-fájlnevek a nagy Mentéssel.
- **Szabályok:** új szabály hibás vagy foglalt azonosítóval, hibás YAML, dupla mentés (a `.bak` ép marad), hibás és túl nagy promptcsomag, gyári szabály előnézete.
- **Egyéb:** gyors váltás két levél között, a Vissza gomb nyitott panelnél, Napló görgetése, Kilépés.
- **Nem néztük:** valódi Windows, valódi Ollama, valódi fizetős szolgáltató, képernyőolvasó program (csak a neveket ellenőriztük).

# Hibák a kezelőfelületen (1.7.0)

> **Állapot (1.8.0): mind a 37 hiba javítva.** A gyanúk közül a világidő szerinti „Ma” érték és a mentés közbeni gépelés is javítva.

Átnézve: 2026. 12. 24., a szimulált (mock) AI-szolgáltatóval, valódi böngészőben.

**Összesen 37 hiba: 4 súlyos, 19 közepes, 14 kicsi.** Mindegyiket előidéztük. Ahol a hibához lassú vagy megszakadt kapcsolat kellett, azt a böngészőben szimuláltuk; ezt külön jelezzük.

A legfontosabb: a felület több helyen kérdés nélkül eldobja a nem mentett munkát, leállt program mellett is nyugodt képet mutat, és a kikapcsolt tartalék szolgáltatót vissza tudja kapcsolni.

A fájlok rövid neve: `app.js`, `app.css`, `index.html` = `src/EfMailAgent/Admin/wwwroot/`; `options.*` = `addon/options/`.

## Súlyos

### F-1 A kikapcsolt tartalék szolgáltató magától visszakapcsol
Ha kikapcsolod a tartalékot, majd rákattintasz egy másik szolgáltató csempéjére, a program csendben visszaírja a korábban mentett tartalékot. Ha így mentesz, a levelek később olyan helyre (például az Anthropichoz) is elmehetnek, amit épp letiltottál.
- **Előidézés:** a mentett tartalék „Claude előfizetéssel”. Beállítások, Tartalék szolgáltató: Kikapcsolva, majd kattints a Mistral csempére. A mezőben újra „Claude előfizetéssel” áll.
- **Hol:** `app.js:928` (`fallback.value || s.llm.fallback`: az üres érték a „Kikapcsolva”, de a kód hiányzónak veszi).
- **Javítás:** a mentett értéket csak az első kirajzoláskor használja, utána a felhasználó választását őrizze meg, az üreset is.

### F-2 Ha a program leáll, a felület nem szól
Ha az EfMailAgent leáll vagy nem érhető el, a nyitva hagyott Áttekintés tovább mutatja az utolsó állapotot, mintha minden működne. A „Frissítés” gombra sem történik semmi látható.
- **Előidézés:** nyisd meg az Áttekintést, szakítsd meg a kapcsolatot (szimulálva), várj 10 másodpercet vagy kattints a Frissítésre. A főcím változatlan, nincs üzenet. Másik oldalra lépve csak ennyi látszik: „Failed to fetch”.
- **Hol:** `app.js:270` (a gomb hibája kezeletlen), `app.js:362` (az automatikus frissítés elnyeli a hibát), `app.js:55` (a hálózati hiba nincs magyarítva).
- **Javítás:** sikertelen frissítéskor jelenjen meg sáv: „A program nem érhető el, az adatok ekkoriak: …”, és tűnjön el, ha a kapcsolat helyreáll.

### F-3 A nem mentett munka kérdés nélkül elvész
A Beállítások oldalon és a szabályszerkesztő több gombjánál a beírt, de nem mentett módosítás figyelmeztetés nélkül eltűnik.
- **Előidézés:**
  - Beállítások: írj át egy mezőt, lépj a Naplóra, majd vissza. Az átírt érték elveszett, kérdés nem volt.
  - Beállítások: írj át egy mezőt, majd az Ollama-résznél „Használat ezzel a modellel”. Az oldal újratöltődik, a többi módosítás elvész.
  - Szabályok: írj a `prompt.md`-be, majd „+ Skill fájl” vagy „Másolat készítése”. A beírt szöveg elvész.
  - A „+ Skill fájl” és a „Skill törlése” után a program akkor is „nincs mentve” kérdést tesz fel, amikor már nincs mit menteni.
- **Hol:** `app.js:816` (a Beállítások nem állítja be a `hasUnsavedChanges` jelzést), `app.js:1197` és `1303` (újrarajzolás kérdés nélkül), `app.js:617-645` (skill, új szabály, másolat), `app.js:596-607` (skill törlése).
- **Javítás:** a Beállítások is figyelje a módosításokat, és minden olyan művelet előtt, amely újrarajzolja a szerkesztőt vagy az oldalt, legyen meg a szokásos kérdés. A művelet után a jelzés törlődjön.

### F-4 Lejárt belépésnél elvész a szerkesztett szöveg
A belépés 12 óra után lejár. Ha ilyenkor mentesz, magyarázat nélkül a bejelentkező oldal jelenik meg, és belépés után a szerkesztett szöveg már nincs meg.
- **Előidézés:** Szabályok, `prompt.md` átírása, a belépési süti törlése (ez felel meg a lejáratnak), Mentés, majd újra belépés. A régi szöveg látszik.
- **Hol:** `app.js:64-67` és `154-161` (`showLogin` eldobja a jelzést, és nem ír ki okot), `app.js:166` (belépés után újrarajzol).
- **Javítás:** a bejelentkező oldal írja ki, hogy lejárt a belépés, és belépés után a félbehagyott oldal maradjon meg úgy, ahogy volt.

## Közepes

### F-5 A főcím megnyugtat, amikor baj van
Az oldal legnagyobb mondata azt írja, hogy „Minden levél rendben van.” vagy „Készen áll, várja az első levelet.”, miközben az AI nem érhető el, nincs modell kiválasztva, vagy minden szabály ki van kapcsolva.
- **Előidézés:** elérhetetlen AI üres várósorral (szimulált állapotadattal), vagy kapcsold ki az összes szabályt. Az utóbbinál a Szabályok úszója is egyenesen áll „0 bekapcsolva” felirattal.
- **Hol:** `app.js:366-372` (csak a szünetet és a levelek számát nézi), `app.js:320` (a 0 bekapcsolt szabály „ok”).
- **Javítás:** a főcím vegye figyelembe az elérhetetlen AI-t, a hiányzó modellt és a nulla bekapcsolt szabályt; az utóbbinál az úszó is dőljön.

### F-6 Tartalék szolgáltatónál egymásnak ellentmondó üzenetek
Amikor a tartalék dolgozik, az Áttekintés egyszerre írja, hogy „a beérkező levelek a sorban várnak” és „most a tartalék dolgozik”. A Beállítások „Most ez dolgozik” sora közben a kieső szolgáltatót nevezi meg.
- **Előidézés:** Claude API-kulccsal kulcs nélkül, tartalék: Helyi modell, mentés, majd egy levél beküldése.
- **Hol:** `app.js:289-301` (a két sáv független egymástól), `app.js:941` (nem nézi a tartalékot).
- **Javítás:** működő tartaléknál csak a tartalék sávja látszódjon, és a Beállítások a ténylegesen dolgozó szolgáltatót írja ki.

### F-7 Csak az utolsó 50 levél látszik, és ezt semmi nem jelzi
Ha 50-nél több levél van, a régebbiek nem érhetők el a felületen, pedig a szűrő a teljes számot mutatja.
- **Előidézés:** 70 levélnél „Mind (70)” felirat, de a lista 50 sor. „Ellenőrzendő (68)” szűrőnél ugyanígy.
- **Hol:** `app.js:286` (`limit=50`).
- **Javítás:** „50 / 70 levél látszik” felirat és „Továbbiak betöltése” gomb a lista alján.

### F-8 A levélpanelen más levél jelenhet meg, mint amire kattintottál
Ha az első levél lassan töltődik be, és közben megnyitsz egy másikat, a panel végül az elsőt mutatja.
- **Előidézés:** (szimulált lassú válasszal) nyiss meg egy levelet, Escape, nyiss meg egy másikat. Az első tartalma és tárgya jelenik meg; az Újrafuttatás is arra vonatkozna.
- **Hol:** `app.js:441-452` (a válasz megérkezésekor nem ellenőrzi, hogy még ez a levél kell-e).
- **Javítás:** a válasz után, ha `drawerJobId !== id`, ne rajzoljon.

### F-9 Hiba esetén a levélpanel örökké töltődik, az Újrafuttatás pedig hallgat
Ha a levél adatait nem sikerül lekérni, a panel végig „Betöltés…” feliratot mutat, a tetején az előző levél tárgyával. Ha az Újrafuttatás nem sikerül, semmilyen üzenet nincs.
- **Előidézés:** a kapcsolat megszakításával (szimulálva) nyiss meg egy levelet, illetve kattints az Újrafuttatásra.
- **Hol:** `app.js:450` és `458-462` (nincs hibakezelés).
- **Javítás:** mindkét helyen jelenjen meg magyar hibaüzenet, a panelen „Újra” gombbal, és nyitáskor ürüljön ki a régi cím.

### F-10 A levélpanel nem követi a feldolgozást
Újrafuttatás után a panel „feldolgozás alatt” állapotban marad, pedig a levél rég elkészült. A még sorban álló levélnél pedig azt írja: „Ebből a levélből nem lett tétel.”, holott még nem is dolgozta fel.
- **Előidézés:** Újrafuttatás, várj 4 másodpercet: a panel nem változik, bezárás után a listában már a kész állapot látszik. A második: nyiss meg egy „sorban” állapotú levelet.
- **Hol:** `app.js:461` (egyszeri újratöltés), `app.js:464` (nem nézi az állapotot).
- **Javítás:** amíg a levél sorban van vagy fut, a panel néhány másodpercenként frissüljön, és ezt írja: „A levél feldolgozásra vár.”

### F-11 Gyors kattintásnál összekeverednek az oldalak és a szűrők
Ha egy oldal még tölt, amikor másikra lépsz, a két oldal egymás alatt jelenik meg. Szűrőváltásnál a kiválasztott szűrő alatt más levelek maradhatnak.
- **Előidézés:** (szimulált 0,3-0,9 másodperces válaszidővel; helyi gépen, gyors válasznál nem jött elő)
  - Szabályok, majd azonnal Napló: mindkét oldal látszik.
  - „Mind”, majd „Hiba (1)” szűrő: a Hiba aktív, de 50 levél látszik.
  - Szabályok: gyors fájl- és szabályváltás után két szerkesztő van egymás alatt.
  - Az elhagyott Áttekintés időzítője tovább fut a háttérben.
- **Hol:** `app.js:235-248` (közös tároló), `app.js:285` és `361-362`, `app.js:542-614`.
- **Javítás:** minden oldal saját tárolót kapjon, és az elavult válaszokat (oldal, szűrő, fájl) a program dobja el.

### F-12 A panelen más szám látszik, mint a CSV-ben
A felület három tizedesre kerekíti a számokat, ezért az 1,23456 EUR egységár 1,235 EUR lesz. A rendelésszám ezres tagolást kap (20 261 234), az igen/nem oszlop pedig angolul „true / false”.
- **Előidézés:** olyan levél, amelyben 3 tizedesnél pontosabb ár van, illetve egyedi szabály egész szám és igen/nem típusú oszloppal.
- **Hol:** `app.js:113` (`shown`).
- **Javítás:** ne kerekítsen, az egész típusú azonosítót ne tagolja, és „igen / nem” legyen a kiírás.

### F-13 A „Kapcsolat tesztelése” kétszer is elindul, és rossz csempénél is megjelenik
A gomb a teszt alatt nyomható marad: két kattintás két próbalevelet küld, fizetős szolgáltatónál kétszer fizetsz. Ha közben csempét váltasz, az előző szolgáltató sikeres eredménye az új alatt jelenik meg, mintha az működne.
- **Előidézés:** (kissé lassított válasszal) kétszer kattints a gombra: két kérés megy el. Helyi modell tesztje közben válts Mistralra: „A próbalevél feldolgozva” a Mistral alatt.
- **Hol:** `app.js:982-1011`, `app.js:977`.
- **Javítás:** a gomb legyen tiltva a teszt végéig, és csempeváltás után az eredmény ne jelenjen meg.

### F-14 A nagy „Mentés” gomb nem menti a CSV-fájlneveket
A Beállítások alján lévő Mentés „Mentve” választ ad, de a „CSV fájlok szabályonként” táblában átírt fájlnév nem mentődik; ahhoz a sor saját gombja kell.
- **Előidézés:** írj át egy fájlnevet, kattints az alsó Mentésre, töltsd újra az oldalt. A régi név áll ott.
- **Hol:** `app.js:1013-1021` és `1414-1422`.
- **Javítás:** az alsó Mentés mentse a módosított sorokat is, vagy figyelmeztessen a nem mentett sorra.

### F-15 Billentyűzettel használva a 10 másodperces frissítés elveszi a kijelölést
Ha a Tab billentyűvel egy szűrőn vagy az „Ellenőrzendők megnyitása” linken állsz, a frissítés a lap elejére dob vissza. Szűrő kiválasztása (Enter) után azonnal ez történik.
- **Előidézés:** Tabbal egy szűrőre, Enter; vagy állj rajta 10 másodpercig.
- **Hol:** `app.js:276-283` és `288-331` (mindent újraépít, a fókuszt csak a lista soraira állítja vissza). A szabályok kapcsolójánál ugyanez: `app.js:505`.
- **Javítás:** a meglévő elemeket frissítse, vagy minden vezérlőre állítsa vissza a fókuszt.

### F-16 A levélpanel mögött tovább lehet dolgozni, és a Vissza gomb nem zárja be
A megnyitott panelből a Tab a mögötte lévő, letakart oldalra visz, az a háttérben görgethető is. A böngésző Vissza gombja a mögöttes oldalt váltja le, a panel nyitva marad.
- **Előidézés:** nyiss meg egy levelet és nyomd a Tabot körülbelül nyolcszor; illetve Napló, Áttekintés, levél megnyitása, Vissza.
- **Hol:** `index.html:49` (sima `aside`), `app.js:427-449`, `app.js:235` (oldalváltáskor nem zár).
- **Javítás:** a panel legyen valódi párbeszédablak (`dialog`, `showModal`), és oldalváltáskor záródjon be.

### F-17 A szabályszerkesztőből billentyűzettel nem lehet kijutni
A szövegmezőben a Tab és a Shift+Tab is szóközt ír be, így egér nélkül nem érhető el a Mentés gomb (a Ctrl+S működik, de sehol nincs kiírva).
- **Előidézés:** kattints a szerkesztőbe, majd Tab, Shift+Tab, Escape, Tab. A kurzor végig bent marad.
- **Hol:** `app.js:569-574`.
- **Javítás:** a Shift+Tab lépjen ki, Escape után a Tab is; a gombsor mellett álljon rövid magyarázat.

### F-18 Az alsó mentősáv eltakarja, amin éppen állsz
A Beállításokban Tabbal haladva egyes gombok teljesen a mentősáv alá kerülnek, különösen, ha a sávban hibaüzenet is van.
- **Előidézés:** 1440 × 900-as ablak, időkorlát 0, Mentés (hibaüzenet), majd Tab végig: a „Kapcsolat tesztelése” és a „Gyors próba” takarásban van.
- **Hol:** `app.css:82`.
- **Javítás:** az oldal kapjon a sáv magasságának megfelelő `scroll-padding-bottom` értéket.

### F-19 A kijavított szabály továbbra is hibásnak látszik
Hibás szabály javítása és mentése után egymás alatt áll a „hibás” jelzés a régi hibaüzenettel és a „Mentve.” felirat. A be- és kikapcsolás sem frissíti a szerkesztő jelzését.
- **Előidézés:** hibás `rule.yaml` javítása, Mentés; illetve egy megnyitott, kikapcsolt szabály bekapcsolása.
- **Hol:** `app.js:583-584` és `517` (csak a bal oldali lista rajzolódik újra).
- **Javítás:** mentés és kapcsolás után a szerkesztő fejléce és hibalistája is frissüljön, a szöveg érintése nélkül.

### F-20 A Tesztkonzol felülírja a beírt levelet
Ha a mintalevelek listáját visszaállítod az első, üres sorra, a program betölti az első mintát, és felülírja a saját szövegedet.
- **Előidézés:** válassz egy mintát, írj be saját szöveget, majd válaszd a „– minta e-mail betöltése –” sort.
- **Hol:** `app.js:745` (az üres érték számként 0, vagyis az első minta).
- **Javítás:** üres választásnál ne történjen semmi.

### F-21 Angol és belső nevek a hibaüzenetekben
Több hibaüzenet félig angol, vagy olyan nevet használ, ami a képernyőn nem szerepel, ezért nem derül ki, mit kell javítani.
- **Előidézés és példák:**
  - Hibás AI-válasznál: „Required properties […] are not present (required)”, a levelek listájában is.
  - Hibás `rule.yaml`: „While scanning a plain scalar value, found invalid mapping.”
  - Leállt programnál: „Failed to fetch” (a bejelentkező oldalon is).
  - Beállítások: „Server.Port”, „Llm.TimeoutSeconds”, „Llm.NumCtx”, miközben a mezők neve Port, Időkorlát, Kontextus.
- **Hol:** `app.js:463`, `586`, `177`, `1027`; a szövegek a kiszolgálótól jönnek (például `Configuration/SettingsValidator.cs`).
- **Javítás:** a leggyakoribb hibák kapjanak magyar mondatot a mező képernyőn látható nevével, az eredeti szöveg menjen a technikai adatok közé.

### F-22 A Teljesítmény oldal legfeljebb 30 mai levelet számol
A „Ma 30 levél” felirat hamis, ha aznap több levél volt; az átlag és a „leglassabb” is csak az utolsó 30-ból készül.
- **Előidézés:** 70 levél feldolgozása egy napon: „Ma 30 levél”.
- **Hol:** `app.js:1515`; az adat: `Admin/AdminEndpoints.cs:252` (`RecentLlmUsage(30)`) és `Admin/PerfReport.cs:16`.
- **Javítás:** a napi darabszám és átlag külön lekérdezésből jöjjön.

### F-23 Bővítmény: a visszamenőleges keresés eredménye nem látszik
A „Visszamenőleges keresés most” gomb után az eredményt („Átnézve: 12 levél, beküldve: 0”) a program azonnal felülírja, ezért úgy tűnik, nem történt semmi. A sikertelen keresés üzenete is így tűnik el.
- **Előidézés:** a bővítmény beállításai, „Visszamenőleges keresés most” (szimulált Thunderbirddel).
- **Hol:** `options.js:125-126` (a `renderHistory` ugyanabba a sorba ír: `options.js:85`).
- **Javítás:** az eredmény külön sorba kerüljön, vagy a lista frissítése után íródjon ki.

## Kicsi

### F-24 Az „Ellenőrzendők megnyitása” link másodszorra nem szűr azonnal
- **Előidézés:** link, majd „Mind”, majd újra a link: a lista csak a következő automatikus frissítéskor vált. „Mind” után F5-re az Ellenőrzendő szűrő jön vissza.
- **Hol:** `app.js:281` és `326` (a szűrő nem kerül a címsorba).
- **Javítás:** a szűrőgombok a címsort is módosítsák, a link pedig mindig frissítsen.

### F-25 Telefonon a CSV „Mód” választója olvashatatlan
A választó 29 képpontra zsugorodik, csak a nyíl látszik. (1440-es szélességnél is levágódik a felirat vége.)
- **Előidézés:** Beállítások 390 képpont szélesen.
- **Hol:** `app.css:280-282`.
- **Javítás:** kis kijelzőn a sor elemei egymás alá kerüljenek.

### F-26 A felső sávban egymásra csúszik két felirat
- **Előidézés:** 1081-1090 képpont széles ablakban a „Napló” és a „Megjelenés” összeér, 1081-nél átfedik egymást.
- **Hol:** `app.css:48` (a kétsoros elrendezés csak 1080-tól lép be).
- **Javítás:** a váltás nagyobb szélességnél (körülbelül 1140) történjen.

### F-27 A Napló legújabb sorai a képernyő alja alatt vannak
- **Előidézés:** Napló 1440 × 900-as ablakban: az utolsó sor 40 képponttal lejjebb van, telefonon közel 200-zal. Az egész oldalt is görgetni kell.
- **Hol:** `app.css:231` (rögzített 230 képpontos levonás).
- **Javítás:** a napló a fejléc utáni tényleges maradék magasságot töltse ki.

### F-28 Telefonon a hosszú tárgy kitölti a levélpanelt
Nagyon hosszú tárgynál a rögzített fejléc szinte az egész képernyőt elfoglalja, a tételeknek alig marad hely.
- **Előidézés:** 330 karakteres tárgyú levél megnyitása 390 × 844-es kijelzőn.
- **Hol:** `app.css:241-242`.
- **Javítás:** a tárgy legfeljebb 2-3 soros legyen, a teljes szöveg a görgethető részben álljon.

### F-29 „Minden levél egyértelmű volt.” akkor is, ha nem volt levél, vagy hibás volt
- **Előidézés:** üres rendszer; illetve 0 ellenőrzendő és 2 hibás levél (szimulált adattal).
- **Hol:** `app.js:326`.
- **Javítás:** levél nélkül „Még nem volt levél.”, hibás leveleknél a hibák száma és egy link rájuk.

### F-30 Képernyőolvasóval több elem nem értelmezhető
- **Előidézés és példák:** a szabályok kapcsolójának nincs neve (csak „jelölőnégyzet”); a levelek sorai kattinthatók, de nem gombként jelennek meg, és a szóköz nem nyitja meg őket; az aktív menüpont, szűrő és fájlfül csak színnel és vastagsággal jelölt; a Beállítások mentésének eredménye nem hangzik el.
- **Hol:** `app.js:507-508`, `344`, `281`, `240`, `551`, `844`.
- **Javítás:** név a kapcsolónak, link vagy gomb a sorban, `aria-current` és `aria-pressed`, `role="status"` a mentés üzenetének.

### F-31 A kiürített költségplafon csendben „nincs plafon” lesz
- **Előidézés:** Claude API, plafon 25, mentés, majd a mező kiürítése és mentés: „nincs plafon”, figyelmeztetés nélkül.
- **Hol:** `app.js:900` (`Number('')` értéke 0).
- **Javítás:** üres mezőnél kérjen értéket; plafon csak a beírt 0-val legyen kikapcsolható.

### F-32 Vegyes mértékegység, tizedesjel és nevek
Az idő hol „0,1 mp”, hol „0.1 s”, hol „0,1 s”, a szimuláció neve hol „Szimuláció (mock)”, hol „mock”.
- **Előidézés:** Tesztkonzol futtatása, a levélpanel technikai adatai, Teljesítmény.
- **Hol:** `app.js:474`, `771-774`, `789-801`, `1495-1497`, `1529`.
- **Javítás:** egy közös időformázó („0,1 mp”), és mindenhol a szolgáltató magyar neve.

### F-33 Bővítmény: a hibás értéket is „Mentve” üzenettel fogadja
- **Előidézés:** Szerver címe: „valami”, Mentés: „Mentve.”. A 500 napos visszakeresésből 60 lesz, de a mezőben 500 marad.
- **Hol:** `options.js:107-118`.
- **Javítás:** ellenőrizze a címet, és mentés után a ténylegesen tárolt érték jelenjen meg.

### F-34 Ugyanannak a dolognak két neve van
- **Előidézés:** a bővítmény oldalán „címe és jelszava”, alatta a mező neve „Token”; „bővítmény” és „add-on” felváltva, a port mentése utáni üzenetben pedig „install-addon”.
- **Hol:** `options.html:26`, `35`, `43`, `52`; a portüzenet a kiszolgálótól jön (`app.js:1024` írja ki).
- **Javítás:** mindenhol „bővítmény” és „token”; a portüzenet a „Telepítés a Thunderbirdbe” gombra hivatkozzon.

### F-35 Mentés után régi adatok és üzenetek maradnak a Beállításokban
- **Előidézés:** kimeneti mappa átírása és mentése: a „Jelenleg:” sor és a példa útvonalak a régi mappát mutatják. A hibaüzenet a mező kijavítása után is ott marad a következő mentésig.
- **Hol:** `app.js:1048`, `1410`, `1013-1029`.
- **Javítás:** mentés után frissüljenek ezek a sorok, és módosításkor tűnjön el a régi üzenet.

### F-36 Sötét módban alig látszik, melyik szolgáltató van kiválasztva
A kiválasztott csempe háttere szinte azonos a lapéval, és a kerete is eltűnik, így a többi csempe feltűnőbb. A „Kavics” stílusnál a leggyengébb; csak a kis kör jelzi a választást.
- **Előidézés:** Megjelenés: Kavics, Sötét, majd Beállítások.
- **Hol:** `app.css:276`.
- **Javítás:** a kiválasztott csempe sötét módban kapjon jól látható keretet.

### F-37 A Teljesítmény táblázata 2 másodpercenként visszaugrik
- **Előidézés:** 390 képpont szélesen görgesd oldalra a táblázatot: a következő frissítéskor a bal szélére ugrik, így a jobb oldali oszlopok nem olvashatók el nyugodtan.
- **Hol:** `app.js:1520-1531` (minden frissítéskor újraépül).
- **Javítás:** a táblázat csak új levélnél rajzolódjon újra, a görgetés megtartásával.

## Valószínű, de nem igazolt

- A Teljesítmény oldal „Ma” értéke világidő szerint számol (`Admin/PerfReport.cs:15`), ezért magyar idő szerint éjfél után 1-2 órán át még az előző nap leveleit mutathatja. Csak a kódból látszik.
- Ha mentés közben tovább gépelsz a szabályszerkesztőben, a program mentettnek veheti a közben írt részt is (`app.js:581-582`). Nem próbáltuk ki.
- Az elérhetetlen Ollamánál látott „Connection refused” a rendszer üzenete; magyar Windowson lehet, hogy magyarul jelenik meg.

## Amit nem lehetett ellenőrizni

- Valódi Windows, Thunderbird és telepített szolgáltatás; a bővítmény oldala szimulált Thunderbirddel futott.
- Valódi AI-szolgáltatók, API-kulcs tárolása és a működő Claude-előfizetés; a keret miatti szünet sávját csak szimulált adattal néztük meg.
- Modell letöltése és frissítése, a bővítmény telepítése, a promptcsomag betöltése és visszaállítása.
- Valódi képernyőolvasó; csak az elemek nevét és szerepét ellenőriztük.

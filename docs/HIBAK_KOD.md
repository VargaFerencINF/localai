# Hibalista: program, bővítmény, telepítő (1.7.0)

> **Állapot (1.8.0): mind a 25 hiba javítva.** A gyanúk közül javítva: az időtúllépett fizetős hívás becsült költsége, a levelet idéző szolgáltatói
> hibaüzenet, a futó program leállítása telepítéskor, a csak kis- és nagybetűben eltérő szabálymappa. Nyitva maradt: a
> `ProgramData` mappa jogosultságait a telepítő nem szűkíti.

Készült: 2026-12-24. A felület kinézetét és működését ez a lista nem nézi, azt külön vizsgálat végzi.

**Összesen 25 igazolt hiba: 9 súlyos, 9 közepes, 7 kicsi** (a K-25 három apróságot fog össze). A végén külön lista a valószínű, de nem igazolt gyanúkról.

- A legtöbb súlyos hiba ugyanolyan: a program rossz vagy hiányos adatot „ok” jelöléssel ír ki, ezért senki nem nézi meg.
- A bajok fő helye a cikk- és partnerpárosítás, a levél beolvasása a Thunderbirdben, és a betelt lemez.
- A 720 C# teszt hibátlanul lefut, ezeket az eseteket egyik sem fedi. Minden hibát külön kis próbával idéztem elő, a mellékelt
  törzslistával (`samples/generated/torzs`), kivéve, ahol más áll. Valódi AI-hívás nem történt, Windowson semmi nem futott.

## Súlyos

### K-1. Ismeretlen vevő rendelését egy másik vevő kódjával írja ki, „ok” jelöléssel
- **Mi történik:** elég, ha a levélben lévő név minden szava hasonlít egy ismert partner nevének egy részére. A partner nevének
  többi szavát a program nem veszi figyelembe, és három betű egyezése is „hasonló”. Az ismeretlen feladó címe sem állítja meg.
- **Előidézés:** a partnertörzsben nem szereplő nevekkel:

  | Név a levélben | Kapott partner |
  |---|---|
  | Nagy Kft. (saját, ismeretlen e-mail-címmel) | P-015, Nagyhalas Nagyker Zrt. |
  | Tisza Horgászbolt | P-009, Vén Tiszavirág Horgászbolt |
  | Arany Kft. | P-011, Arany Pikkely Kft. |
  | Zsinór Bt. | P-005, Zsinór és Horog Kft. |

  A teljes feldolgozáson átvezetve az első eset `done` állapotú levél és `ok` sor lett.
  Ugyanez levélbeli kóddal: „Teljesen Más Bolt Kft.” névvel és `P-005` kóddal is `ok`, bár a név és a cím sem egyezik.
- **Hol:** `src/EfMailAgent/MasterData/OrderMatcher.cs:109-121`, `NameIndex.cs:64-78`, `MasterText.cs:154-155`.
- **Javítás:** partnernél a törzsbeli név megkülönböztető szavainak is szerepelniük kell a levélben, és a szó eleji egyezés ne
  számítson teljes találatnak. Részleges névnél csak az e-mail-cím egyezése erősítse meg a kódot, különben legyen ellenőrzendő.

### K-2. Ha a levélben a cikkszám mást jelent, mint a leírás, a program szó nélkül elfogadja a cikkszámot
- **Mi történik:** egy elírt cikkszámnál a vevő mást kap, mint amit leírt. A program csak a méretet és azt nézi, hogy van-e
  legalább egy közös szó. Az útmutató szerint „ellentmondó cikkszám sosem számít egyértelműnek”.
- **Előidézés:** mind `ok` sort ad:

  | Leírás | Cikkszám | A cikkszám valódi terméke |
  |---|---|---|
  | fonott zsinór 0,10 mm sárga | VF-010-Z | 0,10 mm **zöld** |
  | bojli ananász 20 mm | BJ-TIN-20 | **tintahal** 20 mm |
  | horgászszék karfa nélküli zöld | SZ-K-Z | **karfás** zöld |
  | feeder horog 10-es | HP-10 | **pontyozó** horog 10-es |

- **Hol:** `NameIndex.cs:84-90` (`Contradicts`), hívása `OrderMatcher.cs:86`.
- **Javítás:** ha a leírás valamelyik szava nincs meg a kód szerinti cikkben, de megvan más cikkben (pl. szín, íz), vagy a leírásra
  egy másik cikk jobban illik, legyen ellentmondás és ellenőrzendő.

### K-3. A méretet összekeveri a csomag darabszámával, ezért rossz méretű cikket választ
- **Mi történik:** a mértékegység nélküli szám bármelyik számra illik a cikk nevében, a „10 db/csomag” tízesére is.
- **Előidézés:** saját próbalistával (`X1;Horog 10-es 10 db/csomag`, `X2;Horog 8-as 6 db/csomag`): „horog 6-os” → **X2**, vagyis
  8-as horog, `ok`. `Horog méret 1/0` cikknél a „horog 1-es” is ezt kapja, pedig az 1-es és az 1/0 két külön méret.
  A mellékelt próbalistában nincs ilyen név, a valódi cikktörzsben valószínűleg van.
- **Hol:** `MasterText.cs:11-13` (`Fits`), `MasterText.cs:80-98` és a kihagyott „db” szó a `48.` sorban, `NameIndex.cs:92-93`.
- **Javítás:** a „db”, „darab” előtti szám külön mérték legyen (kiszerelés), az „1/0” alak pedig egyetlen méret. Mértékegység
  nélküli szám csak akkor illjen, ha a cikk nevében pontosan egy szóba jöhető szám van.

### K-4. Rövid szónál egészen más terméket ad: a „bot” botzsák lesz
- **Mi történik:** ha egy szó legalább három betűje megegyezik egy másik szó elejével, a program azonosnak veszi őket.
- **Előidézés:** „bot 130 cm zöld” → `BZ-130-Z` (Botzsák 130 cm zöld), `ok`. Saját próbalistával: „orsó” → „Orsótartó táska”, `ok`.
- **Hol:** `MasterText.cs:154-157` (0,92 és 0,85 hasonlóság), elfogadás: `OrderMatcher.cs:93`.
- **Javítás:** az összetett szó eleji vagy végi egyezés csak jelölt legyen, automatikus elfogadásra ne legyen elég; a rövidítések
  és szinonimák külön, kézzel bővíthető listából jöjjenek.

### K-5. Hosszú levélből a végén lévő tételek kimaradnak, a levél mégis „kész”
- **Mi történik:** 20 000 karakter fölött a program levágja a levél végét. Ezt csak az AI-nak írja meg, a kezelőnek nem.
  Hosszú rendelésnél vagy sok idézett előzménynél fordulhat elő.
- **Előidézés:** 900 soros, 33 983 karakteres levél, az AI válasza hibátlan formájú: a levél `done`, a sor `ok`, megjegyzés nincs.
- **Hol:** `src/EfMailAgent/Processing/PromptBuilder.cs:73-75` jelzi (`BodyTruncated`), de `JobProcessor.cs:128-131` nem használja.
- **Javítás:** levágott levélnél a levél legyen `needs_review`, a sorok ellenőrzendők, az okban a kimaradt karakterek számával.

### K-6. Az „1.000 db” rendelésből 1 darab lesz, „ok” jelöléssel
- **Mi történik:** ha az AI szám helyett szöveget ad vissza, a program rosszul alakítja át: a magyar ezres pontot tizedespontnak
  veszi, a felsorolt számokat pedig egybeírja. Csak szövegként adott mennyiségnél (és árnál) történik; ez gyengébb helyi
  modellnél és azoknál a szolgáltatóknál várható, ahol a forma nincs kikényszerítve (Z.AI).
- **Előidézés:** `"mennyiseg": "1.000 db"` → 1, `"12.000 csomag"` → 12, `"5, 10"` → 5,1, `"10 20"` → 1020. Az első és a harmadik
  a teljes ellenőrzésen is `ok` sorként ment át.
- **Hol:** `src/EfMailAgent/Processing/ResponseNormalizer.cs:160-179`; az ezres pontot csak egész típusnál kezeli, a rendelés
  mennyisége viszont `Number` (`Rules/OrderSchema.cs`, `Items`).
- **Javítás:** pont vagy vessző után pontosan három számjegynél, illetve szóközzel vagy vesszővel elválasztott, nem ezres
  tagolású számoknál ne döntsön: legyen üres és ellenőrzendő.

### K-7. Ha betelik a lemez, a rendelés sorainak egy része végleg elvész, a program mégis késznek mutatja
- **Mi történik:** az írás félbeszakad, a fájlban csak a sorok eleje marad. Újrafuttatáskor a program megtalálja a feladat
  azonosítóját a fájlban, és azt hiszi, minden sor ki van írva.
- **Előidézés:** 60 soros levél 8 KB-os lemezre: első futás `failed`, a CSV-ben legfeljebb 24 sor. Újrafuttatás: `done`, „A levél sorai már
  korábban a CSV-be kerültek”, a hiányzó legalább 36 sor sehová nem íródik ki.
- **Hol:** `src/EfMailAgent/Output/CsvWriter.cs:232-254` (nincs visszaállítás), `CsvWriter.cs:115-140` és `JobProcessor.cs:133-144`.
- **Javítás:** hibás írásnál a fájl kapja vissza az eredeti hosszát, a keresés pedig számolja meg a feladat sorait, és csak a teljes
  darabszámot fogadja el.

### K-8. A csak mellékletet tartalmazó vagy túl nagy rendelés nyomtalanul kimarad
- **Mi történik:** ha az „Előrendelés” tárgyú levélnek nincs szövege, csak pl. Excel-melléklete, a program visszautasítja. A levél
  nem kap címkét, nem kerül a listába, egy fejlesztői naplósoron kívül semmi nem jelzi. Ugyanez a sorsa a 2 MB-nál nagyobb
  levélszövegnek (pl. beágyazott képek).
- **Előidézés:** üres szöveg `rendeles.xlsx` melléklettel: az API 400-at ad, a bővítmény eredménye `rejected`, címke nincs, kimenő
  sor üres, előzmény üres. 413-as válasszal ugyanez.
- **Hol:** `src/EfMailAgent/Api/ApiEndpoints.cs:115-116`, `addon/src/core/agent.js:199-207` és `291-294`.
- **Javítás:** visszautasításkor a levél kapjon „AI: hiba” címkét és kerüljön az előzményekbe. Üres szövegű levélből legyen
  ellenőrzendő feladat „a rendelés a mellékletben lehet” okkal; a HTML-t a méretkorlát fölött ne küldje el.

### K-9. Több szövegrészből álló levélnek csak az első részét olvassa el
- **Mi történik:** egyes levelezők (pl. ha kép van a szöveg közepén) több darabban küldik a szöveget. A bővítmény csak az elsőt
  küldi el, a többi tétel hiányzik, és ezt semmi nem jelzi.
- **Előidézés:** két `text/plain` rész („Szia, lásd lent.” és „10 db feeder bot”): a beküldött szöveg csak „Szia, lásd lent.”
  A Thunderbird utánzatával kipróbálva, valódi Thunderbirddel nem.
- **Hol:** `addon/src/core/payload.js:10-16` (`pickBodies`).
- **Javítás:** az összes szöveges részt fűzze össze sorrendben (azonos tartalmú sima és HTML változatból csak az egyiket).

## Közepes

### K-10. A telepítő naplójába olvashatóan bekerül a Windows-fiók jelszava
- **Mi történik:** ha a telepítőben külön szolgáltatásfiókot adsz meg, a jelszó a telepítési naplóba íródik, és ott is marad
  a telepítő felhasználó ideiglenes mappájában (`Setup Log ....txt`).
- **Előidézés:** kódolvasással igazolva: `SetupLogging=yes`, a parancssorban `--password "..."`, és a `RunTool` a teljes
  parancssort naplózza. Windowson nem futtattam.
- **Hol:** `installer/EfMailAgent.iss:40`, `113-118`, `213-216`.
- **Javítás:** a naplóba a jelszó helyére `***` kerüljön. Aki már telepített így, törölje a naplót, és cserélje le a jelszót.

### K-11. Egyetlen olvashatatlan levél megakasztja az utána érkezőket
- **Mi történik:** ha egy levelet a Thunderbird nem tud beolvasni (pl. közben áthelyezték), a vele együtt érkezett többi rendelés
  sem kerül beküldésre. Induláskor a pótlás is ugyanennél a levélnél áll meg, amíg az ki nem csúszik a 3 napból.
- **Előidézés:** három levél egyszerre, az első olvasása hibát dob: 0 beküldve a 3-ból, kimenő sor üres. Újraindítás után is 0.
- **Hol:** `addon/src/core/agent.js:271` (`onNewMail`), `243-251` (`processPendingMatch`), `366-385` (`backfill`).
- **Javítás:** levelenként külön hibakezelés: a hibás levél kapjon jelzést, a többi menjen tovább.

### K-12. A cikkszám mögött álló mennyiséget a cikkszám részének veheti
- **Mi történik:** „KM-025 150 tekercs” 150 tekercset jelent, a program viszont a KM-025-150 (150 méteres) cikket választja.
  Csak akkor fordul elő, ha az AI nem jelzi külön a levélbeli cikkszámot.
- **Előidézés:** leírás „monofil zsinór 0,25”, eredeti sor „KM-025 150 tekercs …”, levélbeli cikkszám üres → `KM-025-150`, `ok`.
  „NF-360, 80 db” → `NF-360-80`, `ok`.
- **Hol:** `OrderMatcher.cs:139-155` (`CodeInside`).
- **Javítás:** a szóközzel összerakott kód utolsó tagja ne lehessen olyan szám, amely a sor mennyisége vagy után mennyiségi
  egység áll; ilyenkor legyen ellenőrzendő.

### K-13. Hét vagy hónap megadásából kitalált nap lesz
- **Mi történik:** „2027. 45. hét” helyett 2027-04-05 kerül a szállítási dátumba, a sor `ok` marad. Csak akkor, ha az AI nem
  szabályos dátumot ad vissza.
- **Előidézés:** „2027. 45. hét” → 2027-04-05, „2027.12.” → 2027-01-02, „20.02.2027. 12 óráig” → 2027-01-02.
- **Hol:** `ResponseNormalizer.cs:24-25` (a hónap és a nap közti elválasztó elhagyható), `182-196`.
- **Javítás:** a két szám között kötelező legyen az elválasztó, és ha a dátum mellett más szöveg is áll, a sor legyen ellenőrzendő.

### K-14. Nem veszi észre, ha a vevő más egységben rendel, mint ahogy a cikk szerepel
- **Mi történik:** „5 karton” egy dobozonként nyilvántartott cikkből `ok` sor lesz 5-ös mennyiséggel. Ha a betöltés az egységet nem
  nézi, 5 doboz megy ki 5 karton helyett.
- **Előidézés:** „wafter 8 mm sárga”, 5 karton (a törzsben: doboz) → `WP-08-S`, `ok`.
- **Hol:** a törzs `egyseg` oszlopa beolvasódik (`MasterDataStore.cs:5`, `138`), de sehol nincs használva.
- **Javítás:** eltérő egységnél (az ismert rövidítések egyeztetése után) a sor legyen ellenőrzendő.

### K-15. Levelenkénti fájlnál a betelt lemezen végtelen sok fájlt hoz létre
- **Mi történik:** a „Levelenként külön fájl” módban a program minden sikertelen írás után új fájlnévvel próbálkozik, megállás
  nélkül. A feldolgozás örökre ott ragad.
- **Előidézés:** 8 KB-os lemezen 5 másodperc alatt 182 471 fájl keletkezett, a feladat nem ért véget.
- **Hol:** `CsvWriter.cs:201-214`: a `catch` minden írási hibát „létezik már ilyen fájl”-nak vesz.
- **Javítás:** csak a fájl létrehozásának „már létezik” hibájánál lépjen tovább; írási hibánál törölje a félkész fájlt és jelezzen.

### K-16. Ha az adatbázis rövid időre nem írható, a feldolgozó leáll
- **Mi történik:** betelt lemeznél a program a hibát is az adatbázisba akarná írni, ez újabb hiba, és a teljes program leáll.
  Szolgáltatásként a Windows egy perc múlva újraindítja, asztali alkalmazásként nem indul újra.
- **Előidézés:** „database or disk is full” hiba az írásnál: a feldolgozó `Faulted` állapotba kerül, a levél `processing` marad.
- **Hol:** `src/EfMailAgent/Processing/JobWorker.cs:79-84`; ugyanígy védtelen a `68.` sor.
- **Javítás:** a hibakezelésben lévő adatbázisírás is kapjon védelmet: naplózzon, várjon, és próbálja újra.

### K-17. Túl hosszú válasznál négyszer fizeted ki ugyanazt a levelet
- **Mi történik:** ha a válasz nem fér bele a beállított hosszba, a program változtatás nélkül még háromszor elküldi a levelet.
  Az eredmény várhatóan ugyanaz, a teljes hosszúságú választ mindig kiszámlázzák.
- **Előidézés:** Mistral-beállítás, levágott válasz: 4 kérés, mind a 4 költsége elkönyvelve (0,023 USD), a végén `failed`.
- **Hol:** `Llm/CloudApiClient.cs:72-73`, `Llm/Claude/ClaudeApiClient.cs` (57. sor), `Processing/JobProcessor.cs:356-368`.
- **Javítás:** ennél a hibánál ne legyen újrapróbálás: a feladat azonnal álljon hibára a teendővel.

### K-18. Az útmutató szerint újrafuttatás előtt törölheted a régi sorokat, de az újak nem íródnak ki
- **Mi történik:** aki az útmutatót követve kitörli a sorokat a CSV-ből és újrafuttatja a levelet, elveszíti a rendelést a CSV-ből.
  A program szándékosan csak egyszer ír ki egy levelet (D-1206), az útmutató a régi működést írja le.
- **Előidézés:** `docs/USER_GUIDE_HU.md` 7.3: „Újrafuttatáskor az új sorok ismét a CSV végére kerülnek”; a kód ezzel szemben
  „ezért most nem íródtak ki újra”.
- **Hol:** `docs/USER_GUIDE_HU.md` 7.3. fejezet, `JobProcessor.cs:132-144`.
- **Javítás:** az útmutató javítása, és egy külön, megerősítést kérő „Sorok újbóli kiírása” lehetőség.

## Kicsi

### K-19. Frissítés után a megnyitott régi CSV az új fájlba írást is feltartja
- **Mi történik:** új oszlopoknál a sorok a `_v2` fájlba mennek. Ha a régi fájl nyitva van Excelben, minden levél 10 percet vár, és a
  sorok külön `_pending_` fájlba kerülnek, bár a `_v2` szabad.
- **Előidézés:** eltérő fejlécű, zárolt régi fájl és szabad `_v2` fájl: a sor a `_pending_` fájlba került.
- **Hol:** `CsvWriter.cs:175-178`.
- **Javítás:** ha a régi fájl zárolt, de van egyező fejlécű `_vN` fájl, írjon abba.

### K-20. Áramszünet után, megnyitott CSV mellett kétszer íródhatnak ki egy levél sorai
- **Mi történik:** ha a gép pont a kiírás után áll le, és újrainduláskor a fájl még zárolt, a program nem tudja megnézni, hogy a sorok
  benne vannak-e, ezért a zárolás megszűnésekor újra kiírja őket.
- **Előidézés:** az állapotot kézzel előállítva a CSV-ben ugyanaz a sor kétszer szerepelt, mindkettő `ok`.
- **Hol:** `CsvWriter.cs:133-138`, `JobProcessor.cs:134-151`.
- **Javítás:** ha `ExportStartedAt` be van állítva, a keresés várja ki a zárolást, vagy írás előtt, a megnyitott fájlban ellenőrizzen.

### K-21. 2 MB-nál nagyobb cikktörzs nem tölthető be, és nincs mellé magyarázat
- **Előidézés:** 45 000 soros, 3 MB-os `cikkek.csv` → üres 413-as válasz. 20 000 sor (1,3 MB) rendben betöltődik.
- **Hol:** `Api/ApiHost.cs:40` (2 MB a teljes kiszolgálóra), miközben `Admin/AdminAuth.cs:70` 4 MB-ot engedne.
- **Javítás:** a feltöltő címeken nagyobb korlát (pl. 20 MB) és magyar hibaüzenet. Addig a fájl kézzel is bemásolható a `torzs` mappába.

### K-22. A megváltoztatott port a következő mentéskor visszaáll a régire
- **Előidézés:** port 50123, mentés, majd újraindítás nélkül az oldal újratöltése és bármi más mentése: a fájlban ismét 47811.
- **Hol:** `Admin/SettingsService.cs:50`, `85-86`: az oldal a futó portot kapja vissza, nem az elmentettet.
- **Javítás:** a beállítások oldala az elmentett portot mutassa, „újraindítás után érvényes” jelzéssel.

### K-23. Ha a levél címkézése nem sikerül, a bővítmény óránként örökké újraküldi
- **Mi történik:** kettős feldolgozás nem lesz, de a levél a kimenő sorban ragad, és „nem érhető el az EfMailAgent” hibát ír.
- **Előidézés:** beküldés közben áthelyezett levél: 20 óra alatt 21 beküldés, a kimenő sorban maradt, állapota nem követett.
- **Hol:** `addon/src/core/agent.js:193-209` és `287-300`: a beküldés és a címkézés közös hibakezelésben van.
- **Javítás:** sikeres beküldés után a címkézési hiba csak naplózódjon, és a feladat kerüljön a követettek közé.

### K-24. Két, csak írásjelben eltérő cikkszám miatt az egész cikktörzset elutasítja
- **Előidézés:** `A-1/12` és `A-11/2` együtt: „A(z) 3. sor kódja már szerepel a(z) 2. sorban”. Ha csak `A-112` van a listában, a levélbeli
  `A-1/12` ezt kapja, `ok` jelöléssel.
- **Hol:** `MasterText.cs:69`, `MasterDataStore.cs:12`, `136`.
- **Javítás:** előbb pontos egyezés; az írásjelek elhagyása csak akkor, ha az eredmény egyértelmű.

### K-25. Apróbb eltérések
- Ha az AI válaszában egy mező kétszer szerepel, a feladat „Váratlan hiba” üzenettel, javító hívás és eltárolt nyers válasz nélkül
  elbukik (`ResponseNormalizer.cs:50`, `ArgumentException`). Javítás: érvénytelen JSON-ként kezelje.
- Az útmutató 4.2. pontja szerint a logikai érték `true` / `false` a CSV-ben, a program `igen` / `nem` értéket ír
  (`Output/CsvFormatter.cs`). Javítás: az útmutató átírása.
- Egysoros `output: { ... }` alakú szabályt tartalmazó promptcsomag betöltése kezeletlen hibával áll meg
  (`Admin/PromptPackageService.cs:234`, `RuleYamlEditor.cs`, `FormatException`). Javítás: érthető hibaüzenet.

## Valószínű, de nem igazolt

- **Időtúllépés költsége:** fizetős szolgáltatónál az időtúllépett hívás 0 költséggel kerül a nyilvántartásba, és a program négyszer
  próbálja. Hogy a szolgáltató kiszámlázza-e, valódi kulcs nélkül nem derült ki. Ha igen, a havi költségplafon ennyivel átléphető.
- **Levélrészlet a naplóban:** az Alibaba és a Z.AI hibaüzenetének első 300 karaktere a naplóba és a feladat hibájába kerül. Ha a
  szolgáltató idézi a levelet az üzenetben, az is. A Mistralnál erre van védelem, bár ott is csak a listás hibaformánál.
- **Frissítés futó asztali alkalmazásnál:** a telepítő csak a szolgáltatást állítja le, az asztali példány valószínűleg fogja az
  `EfMailAgent.exe` fájlt, és a másolás elakad.
- **Adatmappa jogosultsága:** a telepítő nem szűkíti a `C:\ProgramData\EfMailAgent` jogait, ezért a gép többi felhasználója
  valószínűleg olvashatja a levelek szövegét (`queue.db`) és a tokent. A token olvashatósága ismert döntés (D-507), a leveleké nem
  szerepel benne.
- **Promptcsomag eltérő kis- és nagybetűvel:** ha a csomagban a mappa `Eloreendeles`, a gépen `eloreendeles`, Windowson a meglévő
  kapcsoló- és fájlnév-beállítás nem marad meg.

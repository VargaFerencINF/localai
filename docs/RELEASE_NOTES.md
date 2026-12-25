# EfMailAgent kiadási megjegyzések

## 1.9.0 (2026-12-25)

**Hibajavító kiadás, frissíteni ajánlott.** Öt külön átvizsgálás 69 hibát talált, ez a kiadás mindet javítja. A lista:
`docs/hibak-1.8.1/README.md`. Az API és a CSV oszlopai nem változtak.

**Rendelések kiolvasása:**

- Cikket csak akkor fogad el a program, ha a leírás tényleg arra a cikkre illik. A „merítő” nem lesz merítőnyél, a „zöld”
  nem lesz „Gold”, a „10-es horog” nem kap 4-es horgot.
- Ha a sorban két cikkszám áll („MK-30 helyett MK-40”), te döntesz, a program mindkettőt felsorolja.
- Az „5,10,15” nem lesz 51 015 darab. A „feb.” és „márc.” is érthető dátum.
- Több hétköznapi méretet ért: „360-as bot”, „25-ös zsinór”, „fél kilós”, „30 l”, „1 000 m”.

**Nem marad ki rendelés:**

- A Thunderbird 140 egyes levelek szövegét mellékletnek hitte, ezeket a bővítmény most beolvassa.
- Ha egy szabály épp hibás vagy ki van kapcsolva, a közben érkező leveleket a bővítmény később pótolja.
- Ha egy levél két változata eltér, mindkettő bekerül, és a levél „ellenőrzendő” lesz.

**Kimeneti mappa és költség:**

- Ha a CSV mappája nem érhető el, a program elindul, a levelek várnak, és nem indul fizetős AI-hívás.
- CSV-hiba után az újrafuttatás a már kiolvasott sorokat írja ki, új AI-hívás nélkül. A „Sorok újbóli kiírása” is így működik.
- Megszakadt és leállított fizetős hívás is beleszámít a havi plafonba, és a „Kapcsolat tesztelése” is figyeli a plafont.
- Az Excelben nyitva hagyott fájlra csak az első levél vár, a többi azonnal a tartalék fájlba kerül.

**Beállítások és felület:**

- A `http://` nélkül beírt AI-cím nem állítja le a programot; aki ebbe már beleesett, annál a frissítés megoldja.
- Hibás beállításfájlnál a program megmondja a sort és a jó mentés helyét. A kézzel átírt értéket a felület nem írja vissza.
- Telefonon a rendelés tételei egymás alatt látszanak, mennyiséggel és állapottal. A futó teszt eredménye megmarad.

**Szolgáltatásként futó programnál** a claude.exe helyét biztonsági okból csak az `appsettings.json` fájlban lehet átírni.

## 1.8.1 (2026-12-24)

**Hibajavító kiadás, frissíteni ajánlott.** Újabb átvizsgálás 43 hibát talált, köztük néhányat, amit az 1.8.0 hozott.
A teljes lista: `docs/HIBAK_1.8.1.md`.

**Rendelések:**

- Hasonló nevű partner („Balin Kft.” és „Bálint Kft.”) már nem kapja meg a másik kódját. Ismeretlen címről csak a betűre
  azonos név fogadható el.
- A „harcsahorog” nem lesz „pontyozó horog”, és az „1.000 db” akkor is ellenőrzendő, ha az AI 1-nek olvasta.
- **Kevesebb fölösleges ellenőrzés:** a szokásos írásmódokat is érti („80 g-os”, „gömb ólom”, „epres”, „2 részes”,
  „horgászbot”), és jó cikkszám mellett nem akad fenn egy laza leíráson („feeder orsó 4000”).
- Ha a vevő a mi levelünkre válaszol, nem minket vesz eredeti feladónak.

**Thunderbird-bővítmény:**

- Újraindítás után a címke a jó levélre kerül. Eddig más levél is megkaphatta, és emiatt új rendelés maradhatott ki.
- A levél két változatából egyet küld el, így a tételek nem duplázódnak. Az egymás utáni részek mind bekerülnek.
- Újrafuttatás után a címke követi az új eredményt (legfeljebb 15 perc múlva).

**Felület és működés:**

- A nyitott szabály mentése nem kapcsolja vissza a listában átkapcsolt szabályt, és be nem tölthető fájl nem menthető üresen.
- A nagy Mentés gomb a beírt API-kulcsot is tárolja. Modellfrissítés után nem jön vissza a régi modell.
- Megszakadt kapcsolatnál a fizetős AI-t nem hívja végtelenül, és a becsült költséget is elszámolja.
- A Start menü ikonja akkor is megnyitja a felületet, ha az AI nem válaszol.

## 1.8.0 (2026-12-24)

**Hibajavító kiadás.** Az átvizsgálás 62 hibát talált, mindet javítottuk. A részletes listák: `docs/HIBAK_KOD.md` és
`docs/HIBAK_FELULET.md`. **Ajánlott frissíteni:** az 1.4.0–1.7.0 verziók több esetben rossz adatot is „ok” jelöléssel
írtak ki. Ezért ott az „ok” sorokat is érdemes átnézni.

**Mostantól több sor lesz „ellenőrzendő”,** mert a program kétes esetben nem dönt helyetted:

- a partner neve csak részben egyezik a törzzsel, vagy a kód és a név mást mond,
- a leírás (szín, íz, méret, fajta) nem illik a megadott cikkszámhoz,
- más egységben rendelték, mint ahogy a cikk a törzsben szerepel,
- a szám kétféleképpen olvasható („1.000 db”), vagy a dátum mellett más is áll („12 óráig”),
- a levél túl hosszú volt, és a vége kimaradt.

**Nem vesznek el rendelések:**

- A csak mellékletet tartalmazó levél „ellenőrzendő” lesz; eddig nyomtalanul kimaradt.
- A több részből álló levél minden része bekerül. Egy olvashatatlan levél nem akasztja meg a többit.
- Betelt lemeznél vagy áramszünetnél a CSV-be vagy minden sor bekerül, vagy egy sem.
- Új gomb a megnyitott levélnél: **Sorok újbóli kiírása**, ha a sorokat kitörölted a CSV-ből.

**Felület:**

- Nem mentett módosításnál mindenhol kérdez, és lejárt belépés után is megmarad a félbehagyott szöveg.
- Ha a program leáll, a felület piros sávban jelzi. A kikapcsolt tartalék szolgáltató kikapcsolva marad.
- 50 levél fölött a régebbiek is betölthetők. A panel követi a feldolgozást, és nem kerekíti az árakat.
- Magyar hibaüzenetek, jobb billentyűzetes és telefonos használat.

**Ha a telepítőben külön Windows-fiókot adtál meg:** a jelszó az 1.7.0-ig olvashatóan bekerült a telepítési naplóba.
Töröld a `Setup Log*.txt` fájlokat a `%TEMP%` mappából, és cseréld le a jelszót.

## 1.7.0 (2026-12-24)

- **Teljesen új kinézet**, a programban és a Thunderbird-bővítmény beállításainál is. Az oldalsáv helyett egyszerű felső
  menü van, a dobozok, ikonok és színes címkék eltűntek, nagyobbak és olvashatóbbak a betűk.
- **Áttekintés:** egy mondat mondja meg, van-e teendőd („3 levél vár rád.”). Alatta öt úszó mutatja a levelek útját:
  ha egy úszó megdől, oda rá kell nézni, ha elfekszik, ott elakadt a feldolgozás.
- **A megnyitott levél rendelésként olvasható:** felül a partner, alatta a tételek cikkszámmal és mennyiséggel, a nem
  egyértelműeknél az okkal és a lehetséges cikkekkel. A technikai adatok külön, lenyitható részbe kerültek.
- **AI-választó csempék:** mindegyiken látszik, hova kerül a levél, és kb. mennyibe kerül 1000 levél.
- A Beállításokban a **Mentés** gomb görgetés közben is látható.
- Az öt színstílus és a sötét mód megmaradt.

## 1.6.0 (2026-12-24)

- **Új AI-szolgáltató: Mistral (EU).** Saját API-kulccsal, havi költségplafonnal. A program kizárólag az uniós végpontot
  használja, a cím nem írható át. Az árakban benne van az uniós feldolgozás 10%-os felára.
- **Minden szolgáltató külön csempét kapott** a Beállításokban: helyi modell, Claude előfizetéssel, Claude API, Mistral,
  Alibaba, Z.AI. A „Más felhős AI” gyűjtőcsempe megszűnt.

**Még nincs kipróbálva:** a Mistral, az Alibaba és a Z.AI érvényes kulccsal, valódi levéllel. Valódi levelek előtt
kapcsold ki a Mistral-fiókban, hogy az adataidon taníthassanak.

## 1.5.0 (2026-12-24)

- **Új AI-mód: „Más felhős AI”.** Az **Alibaba (Qwen)** és a **Z.AI (GLM)** API-ja saját kulccsal beköthető, és bármikor
  át lehet váltani köztük. A kulcsok külön, titkosítva tárolódnak, és mindkettőnek saját havi költségplafonja van.
- Az ismert modellek ára magától kitöltődik; a program a gondolkodást kikapcsolja vagy a legkisebbre veszi, hogy ne
  növelje a költséget.
- A fizetős API-k egyike sem választható tartaléknak, a program magától nem vált rájuk.

**Még nincs kipróbálva:** a két új szolgáltató érvényes kulccsal, valódi levéllel. A levelek hozzájuk kerülnek, az EU-n
kívülre is; használat előtt nézd meg az adatkezelési feltételeiket.

## 1.4.0 (2026-12-24)

**Frissítés után:** az új előrendelés szabályt neked kell betölteni: **Szabályok** › **Gyári szabály betöltése** (előtte
mentés készül). Az oszlopai mások, ezért a sorok új, `_v2` végű CSV fájlba kerülnek. Részletek: `TELEPITES.md`.

### Újdonságok

- **Választható AI-szolgáltató:** helyi modell, Claude előfizetéssel (Claude Code) vagy Claude API-kulccsal. A két
  Claude-módnál a levelek az Anthropichoz kerülnek. Az API-kulcs titkosítva tárolódik, havi költségplafon állítható.
- **Kapcsolat tesztelése** beépített próbalevéllel, eredménnyel és válaszidővel.
- **Tartalék szolgáltató**, alapból kikapcsolva. A fizetős API tartaléknak nem választható.
- **Cikktörzs és partnertörzs:** a program kikeresi a cikkszámot és a partnerkódot; a nem egyértelmű tétel ellenőrzendő,
  a lehetséges cikkekkel és az okkal.
- **Promptcsomag** mentése, betöltése és visszaállítása, új kiadás nélkül.
- **Összehasonlító parancs** (`compare`): pontosság, idő és költség módonként.
- **Új kinézet**, öt választható színstílussal a programban és a Thunderbird-bővítményben.

### Mi nincs még kipróbálva

- A Claude API mód érvényes kulccsal, és az új prompt helyi modellel.
- Az előfizetéses mód Windows-szolgáltatásként, valódi belépéssel.
- Az új kinézet valódi Thunderbirdben.

## 1.3.0 (2026-11-26)

### Újdonságok

- **Gépre szabott modellajánló** (Beállítások › AI telepítése és modellválasztás): a program felméri a gépet (memória,
  processzor, videókártya, szabad hely), és minden modellnél megmutatja, hogy **elfér-e**, **mennyi idő alatt dolgoz
  fel egy levelet** ezen a gépen, és mennyire jó magyarul. Jelölések: *ajánlott ehhez a géphez*, *gyorsabb*,
  *pontosabb*. A **Gyors próba** gomb valós sebességet mér, a becslés ezután „mért” lesz; a valódi feldolgozások
  sebessége is beszámít.
- **Letöltött modellek kezelése:** bármelyik modell **törölhető, frissítés nélkül is**, egyesével vagy többet
  kijelölve. A program által használt modellt csak úgy törli, hogy előbb átáll egy másikra. A régi modellek
  **„elavult”** jelölést kapnak (pl. Qwen3 → Qwen3.5); a **Frissítés** letölti az újat, átállítja rá a programot, és
  felajánlja a régi törlését. Kiírja, mennyi hely szabadul fel.
- **Teljesítmény oldal** (új menüpont): élő grafikon a processzor, a memória és (ahol mérhető) a videókártya
  terheléséről az elmúlt 15 percben; a betöltött AI-modell, és hogy processzoron vagy videókártyán fut; levelenként a
  feldolgozási idő és a token/mp sebesség; figyelmeztetés, ha a gép túlterhelt vagy a modell nem fér el.
- A feladat részleteinél látszik a modell, a sebesség és a felhasznált tokenek száma.

## 1.2.1 (2026-11-26)

- Az AI telepítő varázsló modell-listája frissítve a jelenlegi Ollama modellekre: **Qwen3.5 9B** (ajánlott, kb. 6,6 GB),
  **Qwen3.5 4B** (gyors, kb. 3,3 GB), Gemma 4 E4B, Qwen3.5 2B és 27B. Az ajánlás a gép memóriája alapján: 14 GB-tól a
  Qwen3.5 9B. (Az 1.2.0 még a régi Qwen3 neveket kínálta; bármelyik név kézzel is beírható volt.)

## 1.2.0 (2026-11-26)

### Újdonságok

- **Asztali alkalmazás**: az EfMailAgent saját ablakban nyílik meg (Microsoft Edge / Chrome alkalmazásmód, címsor
  és fülek nélkül, saját tálcaikonnal), fekete konzolablak nélkül. Indítási hiba esetén felugró ablak írja meg az okát.
  Az ablak bezárása után a program a háttérben tovább dolgozik; **Kilépés a programból** gomb a bal oldali sávban.
- **AI telepítő varázsló (Ollama)** a Beállításokban: az Ollama felismerése, letöltése és telepítése egy gombbal
  (aláírás-ellenőrzéssel), modellajánlás a gép memóriája alapján, modell letöltése folyamatjelzővel, majd a program
  átállítása az új modellre.
- **Thunderbird bővítmény telepítése egy gombbal** a Beállításokban, állapotkijelzéssel (rendszergazdai jóváhagyást kér,
  ha kell).

### Ellenőrizve a kiadás előtt

- 323 C# és 85 add-on teszt, végponttól végpontig szimuláció.
- Kezelőfelület használati teszt (49 lépés, böngészőben, hamis Ollamával a varázslóhoz): Linuxon és a telepített
  Windows szolgáltatáson, ahol a Thunderbird bővítmény egy gombos telepítése egy regisztrált Thunderbirdbe is lefut.
- Telepítő Windowson: telepítés, ikonok, frissítés, eltávolítás.

## 1.1.0 (2026-11-26)

### Újdonságok

- **Indításkor mindig megnyílik a kezelőfelület**, bejelentkezve (token beírása nélkül, egyszer használható,
  2 percig érvényes indítási linkkel). Első indításkor, vagy ha az AI nem érhető el, a Beállítások oldal nyílik meg.
- Ha a program már fut (például szolgáltatásként), az újabb indítás csak megnyitja a kezelőfelületet, és nem indít
  egy második példányt.
- **Start menü és asztali ikon: „EfMailAgent kezelőfelület”** (a telepítő hozza létre).
- **Beállítások > Kimenet**: a kimeneti mappa mellett szabályonként beállítható a CSV fájl neve és módja (egy gyűjtő
  fájl vagy levelenként külön fájl), előnézettel arról, hogy milyen nevű fájl keletkezik.
- Az Áttekintés oldalon sárga sáv jelzi, ha az AI nincs beállítva vagy nem érhető el, egy gombbal a Beállításokhoz.

### Javítások

- Az önállóan (telepítő nélkül) indított `EfMailAgent.exe` nem kapta meg a mintaszabályokat („0 érvényes szabály”,
  „Hiányzik a közös rendszerprompt”). A mintaszabályok és a mintalevelek most a programba vannak építve. Aki az
  1.0.0-t már így indította: az 1.1.0 első indításakor az üres szabálymappa automatikusan feltöltődik.
- Ha a program futása közben valaki elindított egy második példányt, annak feldolgozója a portfoglalás észlelése
  előtt elindulhatott, és hozzányúlhatott a sorhoz. A második példány most semmit nem indít el.
- Dupla kattintásos indításkor hiba esetén a konzolablak nyitva marad, így a hiba oka elolvasható.

### Ellenőrizve a kiadás előtt

- 305 C# és 85 add-on teszt, végponttól végpontig szimuláció.
- Kezelőfelület használati teszt (43 lépés, böngészőben): Linuxon és a telepített Windows szolgáltatáson is.
- Windowson: az önálló exe egy üres mappából is megkapja a mintaszabályokat; a telepítő létrehozza a Start menü és az
  asztali ikont (eltávolításkor törli), az `open-admin` működik; telepítés, frissítés, eltávolítás.

## 1.0.0 (2026-11-26)

Az első teljes kiadás.

### Letölthető fájlok

| Fájl | Mire való |
|---|---|
| `EfMailAgent-Setup.exe` | Telepítő a Windows szerverre (szolgáltatás + Thunderbird bővítmény). Ezt kell futtatni. |
| `EfMailAgent.exe` | Önálló program (telepítő nélküli, kézi használatra) |
| `efmailagent.xpi` | A Thunderbird bővítmény külön (a telepítő ezt magától felteszi) |
| `SHA256SUMS.txt` | Ellenőrző összegek |

### Mit tud

- A továbbított, szabad szöveges előrendelő e-mailekből helyi AI-val (Ollama / LM Studio) CSV sorokat készít; a levelek
  nem hagyják el a szervert.
- Thunderbird bővítmény: a tárgy kulcsszavai alapján beküldi a leveleket, címkével jelzi az állapotukat
  (AI: sorban / kész / ellenőrzendő / hiba), pótolja a kimaradt leveleket, kézi beküldés jobb gombbal.
- Szabályok YAML + Markdown fájlokban, újraindítás nélkül szerkeszthetők; új levéltípus felvehető kód nélkül.
- Admin felület a böngészőben (`http://127.0.0.1:47811/admin`): áttekintés, szabályszerkesztő, Tesztkonzol, beállítások,
  napló.
- Megbízható sorkezelés: egyszerre egy levél, újraindítás és AI-kiesés után folytatja, zárolt CSV esetén nem veszít sort.
- Magyar kezelési útmutató: `USER_GUIDE_HU.md` (a programmappában).

### Ellenőrizve a kiadás előtt

- 292 C# és 85 add-on teszt, végponttól végpontig szimuláció.
- Admin felület használati teszt (39 lépés, böngészőben): Linuxon és a telepített Windows szolgáltatáson is.
- Telepítő Windowson: telepítés paraméterekkel, a Thunderbird bővítmény automatikus telepítése, frissítés (beállítások,
  szabályok, CSV megmaradnak), eltávolítás (az adatok megmaradnak).

### Ismert korlátok

- A Thunderbirdnek egy bejelentkezett munkamenetben futnia kell.
- A valódi AI modellel, Thunderbirddel és hálózati megosztással való próba a szerveren végzendő
  (`docs/WINDOWS_ACCEPTANCE.md`).
- A program és a bővítmény nincs digitálisan aláírva (a SmartScreen figyelmeztethet).

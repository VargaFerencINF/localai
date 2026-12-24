# Párosítás és olvasás: hibák (1.8.1)

**15 hiba: 6 súlyos, 6 közepes, 3 kicsi.** Mindet előidéztem. Ahol „mintalista” áll, ott a `samples/generated/torzs` listával,
máshol kis saját listával. Valódi AI-hívás nem volt; az AI válaszát utánzat adta.

## Súlyos

### P-1 Hosszabb szavaknál a program továbbra is más terméket ad: a „merítő”-ből merítőnyél lesz
- **Mi történik:** ha a levélben lévő szó legalább öt betűs, és egy cikk neve ugyanígy kezdődik, a program azonosnak veszi őket.
  Fordítva is: a hosszabb szó megkapja a rövidebb nevű cikket. A sor „ok” marad. A korábbi javítás (K-4, A-2) csak a rövid
  szavakra („bot”) és az összetett szavak végére jó.
- **Előidézés:** „merítő 2 m, 5 db” a mintalistával, a teljes feldolgozáson átvezetve: `MN-20` (Merítőnyél 2,0 m), `ok`.
  Várt: ellenőrzendő. Saját listával:

  | A levélben | A listában | Eredmény |
  |---|---|---|
  | Merítőnyél 4 m | Merítőnyél 2 m, Merítőnyél 3 m, Merítő 4 m | Merítő 4 m, `ok` |
  | bojli 20 mm | Bojlifúró 20 mm, Bojli 16 mm | Bojlifúró 20 mm, `ok` |
  | feederszék | Feeder orsó 4000, Horog 8 | Feeder orsó 4000, `ok` |
  | zsinórvágó | Zsinór 0,20 mm, Horog 8 | Zsinór 0,20 mm, `ok` |
  | wobblerdoboz | Wobbler 7 cm | Wobbler 7 cm, `ok` |

- **Hol:** `src/EfMailAgent/MasterData/MasterText.cs:235` (`rest.Length <= 4`, illetve `<= 6` esetén 0,92).
- **Javítás:** a szó eleji egyezés csak valódi ragnál (`Ending`) számítson teljes egyezésnek, különben 0,6 legyen (csak jelölt). A
  rövidítések („monof”, „gyorskap”) akkor maradjanak, ha a maradék nem önálló szó. Legbiztosabb egy rövid, kézzel írt rövidítéslista.

### P-2 A levélben betűre pontosan leírt cikk helyett egy másikat ad, ha a listában egybe is írják a szót
- **Mi történik:** a program a külön írt szavakat egybeírja, ha az egybeírt alakot bármelyik cikkben megtalálja. Utána a külön
  írt nevű, pontosan egyező cikket már nem ismeri fel, és az egybeírtat választja.
- **Előidézés:** a mintalista két új sorral: `FB-360;Tavi feeder rúd 3,6 m` és `FT-360;Tavi feederrúd állvány 3,6 m`.
  A levélben „3 db Tavi feeder rúd 3,6 m”. Teljes feldolgozáson átvezetve: `FT-360`, vagyis az állvány, `ok`. Várt: `FB-360`.
  - Ugyanígy: „Feeder bot 3,6 m” → „Feederbot táska 3,6 m”.
  - Enyhébb alak: „Fonott előke zsinór 0,16” pontosan ezen a néven van a listában, mellette egy „Előkezsinór 0,20”: fölöslegesen
    ellenőrzendő lesz.
  - A mintalistán magán nem jön elő, mert abban nincs kétféle írásmód.
- **Hol:** `src/EfMailAgent/MasterData/NameIndex.cs:99-103` (`Respell`, 1.8.1-ben került be), használja a `Find` és a `Contradicts`.
- **Javítás:** a keresés fusson le az eredeti szavakkal is, és minden cikk a két eredmény közül a jobbat kapja. Jobb megoldás: a
  listát és a levelet is ugyanarra az alakra hozni (mindenhol szétbontva).

### P-3 A „zöld”-ből „Gold” lesz, mert a program elírásnak nézi
- **Mi történik:** ha a levélben lévő szó sehol nem szerepel a cikklistában, a program egybetűs eltérésnél egy másik szó
  elírásának veszi. Rövid szavaknál ez gyakran egy egészen más szín vagy típus. A sor „ok”.
- **Előidézés:** lista: „Wobbler 7 cm Gold”, „Wobbler 7 cm piros”. A levélben „wobbler 7 cm zöld” → Gold, `ok`. Ugyanígy
  „sátor barna” → „Sátor Barra”, `ok`. Várt: ellenőrzendő. Ha a „zöld” bármely más cikkben szerepel, a hiba nem jön elő, ezért
  nagy listánál inkább ritkább szavaknál várható.
- **Hol:** `src/EfMailAgent/MasterData/MasterText.cs:246-248`.
- **Javítás:** hét betűnél rövidebb szónál az elírás csak jelölt legyen (0,6). Hosszabbnál is legyen ellenőrzendő, ha az első betű
  eltér. A színek kapjanak saját szólistát, amelyben nincs hasonlóság.

### P-4 A „10-es horog” megkapja a 4-es horgot, ha annak a nevében 10 cm áll
- **Mi történik:** a mértékegység nélküli számot a program a cikk nevének bármelyik számával azonosnak veszi, centiméterrel,
  grammal is. A darabszámos esetet (K-3) már kijavítottuk, ezt nem.
- **Előidézés:** lista: „Előkötött horog 4-es 10 cm”, „Előkötött horog 8-as 15 cm”. A levélben „előkötött horog 10-es” → a 4-es
  horog, `ok`. Várt: nincs ilyen cikk.
- **Hol:** `src/EfMailAgent/MasterData/MasterText.cs:11-14` (`Measure.Fits`).
- **Javítás:** ha a szám „-es, -as, -os” végű méret, és a cikk nevében is van mértékegység nélküli szám, csak azzal hasonlítsa össze.
  Mértékegységgel írt szám csak akkor illjen rá, ha a cikkben nincs másik szóba jöhető szám.

### P-5 „WB-071 helyett WB-072” esetén azt a cikket írja be, amelyiket a vevő nem kéri
- **Mi történik:** ha az AI nem adja vissza külön a cikkszámot, a program maga keresi meg a szövegben. Több cikkszámnál szó nélkül
  az elsőt veszi. Ez csak akkor baj, ha az AI kihagyta a cikkszámot, de ez a keresés éppen erre az esetre készült.
- **Előidézés:** a mintalistával, teljes feldolgozáson: a tétel szövege „MK-30 helyett MK-40 Method kosár, 2 db”, a leírás „Method
  kosár”, külön cikkszám nincs. Eredmény: `MK-30`, `ok`. Várt: ellenőrzendő, mindkét cikk jelöltként.
- **Hol:** `src/EfMailAgent/MasterData/OrderMatcher.cs:149-171` (`CodeInside`, az első találatnál visszatér).
- **Javítás:** gyűjtse össze az összes különböző cikkszámot. Egynél többnél a cikkszám maradjon üres, a jelöltek között legyen mind.

### P-6 Az „5,10,15” mennyiségből 51015 darab lesz
- **Mi történik:** ha az AI szövegként adja vissza a számot, és abban több vessző vagy pont van, a program törli őket, és
  egybeírja a számjegyeket. A sor „ok”. A K-6 javítása csak a szóközös alakokat („5, 10”) kezeli. Olyan szolgáltatónál várható,
  amely nem kényszeríti ki a számot (például Z.AI).
- **Előidézés:** `"mennyiseg": "5,10,15"` → a CSV-ben 51015 db, `ok`. A „10.12.14” → 101214, a „2026.03.01” → 20260301.
  Várt: üres mennyiség, ellenőrzendő.
- **Hol:** `src/EfMailAgent/Processing/ResponseNormalizer.cs:183-185`.
- **Javítás:** több elválasztó csak akkor legyen ezres tagolás, ha utánuk mindig pontosan három számjegy áll
  (`^-?\d{1,3}([.,]\d{3})+$`, egyforma jellel). Minden más esetben az eredmény legyen `null`.

## Közepes

### P-7 Az üresen hagyott dátum vagy ár miatt minden sor ellenőrzendő lesz
- **Mi történik:** ha az AI „nincs adat” helyett üres szöveget ír, a program hibás értéknek veszi. A sor ellenőrzendő, az ok:
  „értéke nem volt értelmezhető („”)”. Egy ilyen szokású modellnél a teljes rendelés ellenőrzésre kerül. A dátumnál ezt a
  kikényszerített forma sem akadályozza meg, mert ott az üres szöveg szabályos.
- **Előidézés:** `"szallitasi_datum": ""` egy különben hibátlan tételnél → ellenőrzendő, a megjegyzésbe bekerül:
  „szallitasi_datum: „””. Ugyanez az `"egysegar": ""`, a `"null"` szöveg, és saját szabálynál a nem kötelező felsorolás. Várt: `ok`.
- **Hol:** `src/EfMailAgent/Processing/ResponseNormalizer.cs:86-140`.
- **Javítás:** nem kötelező mezőnél az üres szöveg, a „null”, a „-” és a „nincs” számítson `null` értéknek, ok és megjegyzés nélkül.

### P-8 Jó cikkszám is ellenőrzendő, ha a vevő többet ír a termékről, mint a cikklista
- **Mi történik:** ha a leírásban olyan szám vagy méret van, amely a cikk nevében nem szerepel (például szakítószilárdság), a program
  ellentmondást jelez. A döntések szerint ez csak akkor lenne ellentmondás, ha másik cikkben megvan az az adat.
- **Előidézés:** mintalista, `KM-025-300`, leírás: „monofil zsinór 0,25 300 m 6,5 kg” → „A cikkszám és a leírás nem ugyanarra a
  cikkre illik.” Ugyanígy `WP-08-F` „wafter 8 mm fehér 15 g” leírással. Várt: `ok`.
- **Hol:** `src/EfMailAgent/MasterData/NameIndex.cs:147` (eltér a D-1221 és D-1226 szövegétől).
- **Javítás:** egy eltérő szám akkor legyen ellentmondás, ha a cikk nevében van ugyanolyan mértékegységű, de más értékű szám, vagy
  ha egy másik cikk az egész leírásra illik. Különben a cikkszám döntsön.

### P-9 A „zöld karfás horgászszéket” ellenőrzendő, pedig csak egy cikk illik rá
- **Mi történik:** a tárgyrag vagy a rövidebb név („karfás szék”) miatt az egyezés nem teljes. Ilyenkor a program a „karfa nélküli”
  széket is egyenrangúnak veszi, noha azt magától sosem fogadná el.
- **Előidézés:** mintalista: „zöld karfás horgászszék” → `SZ-K-Z`, `ok`. A „zöld karfás horgászszéket” és a „karfás szék zöld” → „Több
  cikkre is illik.” Várt: mindkettő `SZ-K-Z`.
- **Hol:** `src/EfMailAgent/MasterData/OrderMatcher.cs:100` és `138-146` (`Best`).
- **Javítás:** ha a legjobb találat minden szót lefed (`Complete`), a hozzá közeli, nem teljes találat ne akadályozza az elfogadást, csak
  másik teljes. Előbb a P-1 legyen kész, mert ez a lazítás arra épít.

### P-10 Hétköznapi méretírásokra nem talál cikket
- **Mi történik:** a program néhány szokásos magyar alakot nem ért, ezért a sor „Nincs megfelelő cikk” okkal ellenőrzendő, jelölt nélkül.
- **Előidézés:** mindegyiknél volt a listában pontosan illő cikk:

  | A levélben | A listában |
  |---|---|
  | 360-as feeder bot 80 g | Feeder bot 3,6 m 80 g (mintalistával is) |
  | monofil zsinór 25-ös | Monofil zsinór 0,25 mm |
  | fonott zsinór 1 000 m vagy 1.000 m | 1000 m |
  | zsinór 300/0,25 | 0,25 mm 300 m |
  | hűtőtáska 30 l | 30 literes |
  | etetőanyag 25 dekás, fél kilós, egy kilós | 250 g, 500 g, 1 kg |
  | horog hármas, tizennégyes | 3, 14 |

- **Hol:** `src/EfMailAgent/MasterData/MasterText.cs:38-52` (egységek, számnevek), `60` (számok felismerése), `174`.
- **Javítás:** vedd fel a litert („l” szám után egység, nem L-es méret), a dekát, a „fél” szót és a hiányzó számneveket. Az ezres tagolást
  („1 000”, „1.000” méter előtt) a szétbontás előtt vond össze. A „360-as” és „25-ös” alaknál a századrészt csak jelöltként add,
  vagy akkor fogadd el, ha a bot métere, illetve a zsinór millimétere egyértelmű.

### P-11 Továbbított levélnél a kollégát tekinti vevőnek, ha a neve mellett nincs e-mail-cím
- **Mi történik:** az Outlook a cégen belüli feladót gyakran csak névvel írja ki. Ha a levelet két kolléga adta tovább egymásnak, a
  program a cím nélküli kollégát külsősnek hiszi. Az „eredeti küldő” oszlopba ő kerül, és a vevő címe nem segít a partner
  megtalálásában. Az AI is a kollégát kapja meg eredeti feladóként.
- **Előidézés:** feladó: `iroda@sajat.example.com`, a levélben előbb „From: Kiss Péter / Sent: ...”, alatta „From: Fogas
  <info@fogas-example.example.com> / Sent: ...”. Eredmény: „Kiss Péter”. Várt: „Fogas <info@fogas-example.example.com>”.
- **Hol:** `src/EfMailAgent/Processing/OriginalSenderDetector.cs:63`.
- **Javítás:** először az első olyan feladót válaszd, akinek van címe és az külső. Cím nélküli feladó csak akkor jöjjön szóba, ha
  nincs ilyen.

### P-12 Egyetlen apró formai hiba miatt az egész rendelés elbukik
- **Mi történik:** a program sok formai hibát kijavít a tételeknél, a partner adatainál és néhány saját mezőnél viszont nem. Ilyenkor
  kifizet egy javító hívást, és ha az AI ugyanúgy válaszol, a levél „hibás”, sor nem készül. Főleg olyan szolgáltatónál várható,
  amely nem kényszeríti ki a formát.
- **Előidézés:** hibátlan rendelés, de a partnerkód számként jön (`"azonosito_a_levelbol": 10234`): két hívás után `failed`, nulla
  sor. Az ellenőrzésen ugyanígy elbukik a partner mellé írt fölösleges mező, a `"bizonytalan": "false"` a partnernél, a
  `"bizonytalan": 0` a tételnél. Saját szabálynál nem kötelező mezőben: 2.5 az egész számnál, 1 az igen/nem mezőnél, 1 az
  `["1","2"]` felsorolásnál.
- **Hol:** `src/EfMailAgent/Processing/OrderExtraction.cs:50-54`; `ResponseNormalizer.cs:86-140` (csak a szövegként adott értéket javítja).
- **Javítás:** a partner is menjen át a `ResponseNormalizer` javításán. A számként adott igen/nem és felsorolás értékét alakítsa át,
  a nem kötelező mező javíthatatlan értékét pedig ürítse ki és jelölje a sort, ahogy a szövegnél már teszi.

## Kicsi

### P-13 Egyes válaszleveleknél megint a saját címünk lesz az eredeti feladó
- **Mi történik:** az A-7 javítása csak akkor működik, ha a tárgy „Re:” vagy „Vá:” kezdetű. Ha a levelező elé jelölést tesz, vagy a
  vevő átírja a tárgyat, az idézett saját levelünk címe kerül a CSV-be. Ha a vevő címe benne van a partnerlistában, a kódja jó lesz.
- **Előidézés:** a vevő válaszol, alul idézve a mi levelünk („From: Iroda <iroda@sajat.example.com> / Sent: ...”). Tárgy: „[EXT] Re:
  Előrendelés” vagy „Előrendelés március”. Eredmény: „Iroda <iroda@sajat.example.com>”. Várt: üres.
- **Hol:** `src/EfMailAgent/Processing/OriginalSenderDetector.cs:31` és `40`.
- **Javítás:** a „[EXT]” jelölést előbb vágd le, ahogy a tárgyillesztés teszi. Ha az idézett feladó a levél címzettje vagy a figyelt
  postafiók, ne számítson eredeti feladónak.

### P-14 A „2,5 kosár” nem ellenőrzendő, ha nincs mellette, hogy darab
- **Mi történik:** a tört mennyiséget a program csak akkor jelzi, ha a levélben ott az egység. Ha hiányzik, nem nézi meg, hogy a cikk a
  listában darabra megy.
- **Előidézés:** mintalista, „Method kosár 30 g”, mennyiség 2,5, egység nincs → `MK-30`, a törtre nincs figyelmeztetés. „db” egységgel van.
- **Hol:** `src/EfMailAgent/Processing/OrderExtraction.cs:79`, `src/EfMailAgent/MasterData/OrderMatcher.cs:68-71`.
- **Javítás:** a cikk megtalálása után hiányzó egységnél a cikk saját egységével is fusson le a vizsgálat.

### P-15 A „feb.” és „márc.” rövidítésű dátumot nem érti
- **Mi történik:** ha az AI a levélből szó szerint másolja a dátumot rövidített hónappal, a dátum üres marad, a sor ellenőrzendő. A
  teljes hónapnév működik.
- **Előidézés:** „2027. feb. 20.” és „2027. márc. 5.” → nem értelmezett. „2027. február 20.” → 2027-02-20.
- **Hol:** `src/EfMailAgent/Processing/ResponseNormalizer.cs:200`.
- **Javítás:** vedd fel a rövidítéseket (jan, febr, feb, márc, ápr, máj, jún, júl, aug, szept, okt, nov, dec).

## Valószínű, de nem igazolt

- „1 000 db” (szóközzel): ha az AI ebből 1-et olvas, a sor `ok` marad, mert a kétértelmű számot csak pontnál és vesszőnél figyeli a
  program (`OrderExtraction.cs`, `ThousandsOrDecimal`). Az ellenőrzés hiányát igazoltam, azt nem, hogy egy valódi modell így téved-e.
- Az „1.000 db” figyelése csak a gyári rendelési szabályban működik. Saját oszlopos szabálynál a program nem ismeri a sor eredeti
  szövegét, ezért ott az 1 szó nélkül átmegy.
- Ha a partnerlista egy cellájában két e-mail-cím áll, a program egyiket sem ismeri fel. Az útmutató nem ígéri, de valódi listában
  előfordulhat.

## Átnézve, rendben

- A mintalista mind a 152 cikke a saját nevével és saját kódjával is önmagát adja vissza.
- Partner: ismeretlen, hasonló név nem kap kódot. Eltérő cégforma, ellentmondó kód és ellentmondó cím ellenőrzendő.
- Sebesség 20 000 cikkel: betöltés 0,6 mp. Száz tétel név szerint 0,16 mp, cikkszámmal együtt 1,4 mp. Partnerkeresés 0,1 mp.
- Az utasítás összeállítása: a levél nem tudja lezárni a saját keretét, a levágott levél minden sora ellenőrzendő.
- A tárgy illesztését, a szabályok betöltését és a HTML szöveggé alakítását csak olvastam, hibát nem találtam.

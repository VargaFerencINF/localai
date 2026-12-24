# Sor, CSV-írás és AI-hívások: hibák (1.8.1)

**15 hiba: 4 súlyos, 5 közepes, 6 kicsi.** Mindegyiket előidéztem kitalált adatokkal, a program másolatán. Valódi AI-hívás nem történt, Windowson semmi nem futott.

## Súlyos

### S-1 Ha a helyi AI címét „http://” nélkül írod be, a program leáll, és többé nem indul el
- **Mi történik:** a Beállítások elfogadja a `localhost:11434` címet, és azt írja, hogy mentette. Néhány másodperc múlva az egész program leáll. Újraindítás után is azonnal leáll, ezért a kezelőfelületen sem tudod kijavítani a címet. Közben egyetlen levél sem készül el. A Windows-szolgáltatás a telepítő beállítása szerint percenként újraindul, és várhatóan ugyanígy leáll (ezt csak a kódból látom).
- **Előidézés:** Beállítások, helyi AI (Ollama), a szerver címe `localhost:11434`, Mentés. Várt: hibaüzenet, vagy a program kiegészíti a címet. Kapott: „saved: true”, 5 másodperc múlva a naplóban `BackgroundService failed: The 'localhost' scheme is not supported`, majd leállás. A következő indítás 1-es kóddal kilép.
- **Hol:** `Configuration/SettingsValidator.cs:17-19` (bármilyen kezdetű címet elfogad); `Hosting/PerformanceMonitor.cs:72` (csak négyféle hibát kezel, a többi az egész programot leállítja)
- **Javítás:** az ellenőrzés csak `http` és `https` kezdetű címet fogadjon el; a `localhost:11434` alakot a mentés egészítse ki `http://`-vel. A `PerformanceMonitor` minden hibát kapjon el (a leállítás kivételével), és a mintavétel is kerüljön a védett részbe. Aki már beleesett, az `appsettings.json` `Llm.BaseUrl` sorát kézzel javíthatja.

### S-2 Ha a kimeneti mappa nem érhető el, minden levél kifizetett AI-hívás után hibára fut
- **Mi történik:** ha a CSV-k hálózati mappája átmenetileg eltűnik, a program nem vár, hanem sorra veszi a leveleket. Mindegyikért kifizeti az AI-hívást, aztán hibára teszi. Az AI válaszát és a kész sorokat sem menti el, ezért az újrafuttatás ismét fizetős. A levél adatlapján a költség sem látszik.
- **Előidézés:** 5 levél a sorban, a kimeneti mappa nem hozható létre. Várt: a sor megáll, amíg a mappa vissza nem jön. Kapott: 5 hibás levél, 5 fizetős hívás, „Váratlan hiba: Could not find a part of the path”, a nyers válasz és a sorok üresek. Egy levél újrafuttatása még egy hívás.
- **Hol:** `Output/CsvWriter.cs:74` (a mappa létrehozása kívül esik a hibakezelésen), `Processing/JobProcessor.cs:176-196`, `Processing/JobWorker.cs` („Váratlan hiba” ág)
- **Javítás:** a mappa hibája is `CsvWriteException` legyen, hogy a sorok és a költség megmaradjanak. A program az AI-hívás előtt nézze meg, hogy a mappa írható-e; ha nem, szüneteltesse a sort. Csak CSV-hiba miatt elakadt levélnél az újrafuttatás a mentett sorokat írja ki, új AI-hívás nélkül.

### S-3 Áramszünet után kétszer is a CSV-be kerülhetnek ugyanannak a levélnek a sorai
- **Mi történik:** megszakadt írás után a program megkeresi, hogy a sorok bekerültek-e már. Csak a jelenlegi kimeneti mappában és csak a `.csv` végű fájlokban keres. Ha a szabály más végű fájlba ír (például `.txt`; ezt a program csak figyelmeztetéssel engedi), vagy közben másik mappát állítottál be, a sorokat újra kiírja, jelzés nélkül.
- **Előidézés:** a szabály fájlja `elo.txt`, egy levél sora kiíródik, de a program leáll, mielőtt ezt feljegyezné. Várt: 1 sor. Kapott: 2 egyforma sor. `elo.csv` névvel helyesen 1. Mappacserénél a régi és az új mappában is ott van a sor.
- **Hol:** `Output/CsvWriter.cs:115-127` (`FindExportedAsync`)
- **Javítás:** a program az írás előtt tegye el az adatbázisba a célfájl teljes helyét is, és azt nézze meg először. A keresés a szabály saját fájlvégződését használja.

### S-4 Megszakadó kapcsolatnál a Claude API háromszor kap kérést, de csak egy számít bele a havi plafonba
- **Mi történik:** ha a kapcsolat válasz előtt szakad meg, a program Claude-kezelő része magától még kétszer elküldi a levelet. A szolgáltató mindhárom kérést kiszámlázhatja, a program egyet könyvel el. A sor saját újrapróbáival ez számítás szerint levelenként 12 kérés, ebből 4 elkönyvelve. Így a havi költségplafon a beállított érték fölé mehet. Ez az A-4 javításának hiányzó része.
- **Előidézés:** helyi próbaszerver, amely minden kérés után bontja a kapcsolatot, gyári beállításokkal. Várt: ahány kérés, annyi elkönyvelt becslés. Kapott: a szerver 3 kérést látott, a naplózott hívás 1, a becsült költség egyetlen hívásé.
- **Hol:** `Llm/Claude/ClaudeApiClient.cs:108` (`MaxRetries = settings.QuickRetries`), `Processing/JobProcessor.cs:313-324`
- **Javítás:** a megszakadt kapcsolatot ne a csomag próbálja újra, csak a sor. Vagy a kérések számát a meglévő `RetryAfterReader` számolja, és a becsült költség ennyiszeres legyen.

## Közepes

### S-5 A „Kapcsolat tesztelése” a havi plafon fölött is fizetős hívást indít
- **Mi történik:** a tesztgomb nem nézi a havi költségplafont. Ha a teszt időtúllépéssel végződik, a program nulla költséget könyvel el, pedig a szolgáltató kiszámlázhatja.
- **Előidézés:** plafon 0,01 USD, eddigi költség 5 USD, teszt az Alibaba-beállítással egy helyi próbaszerverre. Várt: figyelmeztetés, hívás nélkül. Kapott: 1 elküldött hívás. Időtúllépésnél a naplózott költség üres.
- **Hol:** `Admin/ProviderTestService.cs:55` és `:71`
- **Javítás:** a teszt is a `JobProcessor` közös hívását használja, amely nézi a plafont és becsli az időtúllépett hívás árát. Elért plafonnál az oldal kérdezzen rá, vagy tiltsa a tesztet.

### S-6 A Claude Code mód végleg leállhat, ha egyszer nem sikerül egy ideiglenes fájlt törölni
- **Mi történik:** egyszerre csak egy Claude Code-hívás futhat. Ha a hívás végén az ideiglenes fájl törlése hibát ad, a program nem engedi el ezt a zárat. A következő levél „feldolgozás alatt” marad, utána semmi nem megy tovább, és hibaüzenet sincs. Csak a program újraindítása segít.
- **Előidézés:** a Claude Code munkamappája egyszer nem hozható létre, utána kijavítva. Várt: a második hívás lefut. Kapott: a második hívás az 5 másodperces időkorláton túl is vár, 8 másodperc után én állítottam le. Windowson ugyanezt okozhatja egy vírusirtó, amely éppen fogja a fájlt; ezt csak a kódból látom.
- **Hol:** `Llm/Claude/ClaudeCliClient.cs:46-50` (`File.Delete` a zár elengedése előtt)
- **Javítás:** a zár elengedése kerüljön külön, belső `finally` ágba, a törlés hibáját pedig a program csak naplózza. A bennmaradt `prompt-*.txt` fájlokat induláskor törölje.

### S-7 A Claude Code-hívás időkorlátja nem mindig működik, és egy kész válasz is elveszhet
- **Mi történik:** ha a Claude Code maga után hagy egy háttérben futó programot, az EfMailAgent annak a végére vár. Ilyenkor sem az időkorlát, sem a program leállítása nem szakítja meg a várakozást, a sor pedig addig áll. Az egyik esetben a már megérkezett jó választ is eldobja, és időtúllépést jelez, így a levél még egyszer fogyaszt a keretből.
- **Előidézés:** próbaprogram a Claude helyén, amely kiírja a jó választ, kilép, de hátrahagy egy 25 másodpercig futó programot; időkorlát 3 másodperc. Várt: azonnal jó válasz. Kapott: 25 másodperc várakozás, és ha a hátrahagyott program a kimenetet is fogja, „nem válaszolt 3 másodpercen belül”. Linuxon igazolva. Hogy az igazi Claude Code hagy-e ilyen programot maga után, azt nem tudom.
- **Hol:** `Llm/Claude/ProcessRunner.cs:61-70` (`await errors` időkorlát nélkül), `Llm/Claude/ClaudeCliClient.cs` `ToResponse` (előbb nézi az időtúllépést, mint a kész választ)
- **Javítás:** a hibakimenetre a program leállása után legfeljebb 1-2 másodpercig várjon. Az eredménysor megérkezése után ne várjon tovább, és ha van kész válasz, azt használja időtúllépésnél is.

### S-8 Nyitva hagyott Excelnél minden egyes levél külön 10 percet vár
- **Mi történik:** ha a CSV nyitva van az Excelben, a program levelenként újra végigvárja a 10 percet, mielőtt tartalék fájlba ír. Közben más szabály levelei is állnak. Tíz levélnél ez 100 perc, egy éjszakán át nyitva hagyott fájlnál óránként csak 6 levél készül el.
- **Előidézés:** zárolt CSV, 4 levél, a várakozás próbához 0,3 másodpercre állítva. Várt: csak az első vár. Kapott: mind a 4 levél végigvárta a teljes időt, és 4 külön `_pending_` fájl lett.
- **Hol:** `Output/CsvWriter.cs:86-110`
- **Javítás:** ha egy fájl miatt már egyszer lejárt a várakozás, a következő levelek csak egyszer próbálkozzanak, és azonnal a tartalék fájlba írjanak, amíg a fájl fel nem szabadul.

### S-9 Sikertelen újrafuttatás után eltűnik, melyik fájlban vannak a levél sorai
- **Mi történik:** ha egy ellenőrzendő levelet újrafuttatsz, és az AI hibát ad, a program törli a levél adatlapjáról a CSV nevét, a sorokat és az előző jó választ. A levél „hiba” állapotú, mintha semmi nem került volna ki, pedig a sorai a CSV-ben vannak. Egy későbbi sikeres futás után is „ismeretlen fájl” marad.
- **Előidézés:** ellenőrzendő levél, 1 sor a CSV-ben; újrafuttatás, az AI túl hosszú választ ad; még egy újrafuttatás. Várt: a fájlnév végig megmarad. Kapott: a második futás után üres fájlnév és sorok, a harmadik után „A levél sorai már korábban a CSV-be kerültek (ismeretlen fájl)”.
- **Hol:** `Jobs/JobQueue.cs:195-203` (`output_file = $output` üresre is felülírja)
- **Javítás:** már kiírt levélnél (`exported_at` ki van töltve) a hibás befejezés hagyja meg az `output_file`, `row_count` és `parsed_rows` értékét. Az üzenet mondja ki, hogy a korábbi sorok a CSV-ben vannak.

## Kicsi

### S-10 A túl hosszú vagy visszautasított válasz költsége nem látszik a levélnél
- **Mi történik:** az A-12 javítása csak a hibás formájú válaszra vonatkozik. Ha a válasz nem fér a megengedett hosszba, vagy az AI visszautasítja a levelet, a fizetős hívás ára a havi összegben benne van, a levél adatlapján nincs. A szolgáltató neve sem látszik.
- **Előidézés:** kiszámlázott, de levágott válasz (0,01 USD). Várt: 0,01 USD a levélnél. Kapott: a költség és a szolgáltató üres, a havi összeg 0,01.
- **Hol:** `Processing/JobProcessor.cs:392-397` és `:420-423`
- **Javítás:** a befejezés kapja meg az `ex.Billed` adatait és az `ex.Provider` értékét.

### S-11 A program leállításakor futó fizetős hívás költsége kimarad
- **Mi történik:** ha a szolgáltatást egy hívás közben állítod le vagy frissíted, a szolgáltató azt a hívást kiszámlázhatja, a program viszont nem könyveli el. Indulás után a levél újra elmegy.
- **Előidézés:** fizetős hívás közben leállítás. Várt: becsült költség, mint időtúllépésnél. Kapott: a levél visszakerült a sorba, a havi költség 0.
- **Hol:** `Processing/JobProcessor.cs:301-326` (a megszakítást nem kezeli)
- **Javítás:** megszakításkor is kerüljön be egy becsült költségű sor a hívások közé, „megszakítva” jelzéssel.

### S-12 Az AI-szolgáltató hibaüzenetével a levél adatai a naplóba kerülhetnek a javító hívásnál
- **Mi történik:** a program elrejti az olyan hibaüzenetet, amely a levelet idézi. Javító hívásnál azonban az AI előző válasza is elmegy, benne a vevő nevével és telefonszámával. Ha a szolgáltató ezt idézi, az üzenet olvashatóan a naplóba és a levél adatlapjára kerül.
- **Előidézés:** az első válasz hibás formájú, a javító hívásra a próbaszerver 400-as hibával visszaidézi. Várt: „A szolgáltató üzenete a levelet idézi, ezért nem jelenik meg.” Kapott: „… Kitalalt Horgaszbolt Kft., Minta Mihaly +36 30 000 0000”. Magánál a levélnél a védelem jól működik.
- **Hol:** `Llm/CloudApiClient.cs:221-232` (csak az első felhasználói üzenetet nézi)
- **Javítás:** a rendszerüzenet kivételével minden elküldött üzenetet hasonlítson össze.

### S-13 Kézzel átírt havi plafon után a sor a következő hónapig állhat
- **Mi történik:** ha a plafon elérése után az `appsettings.json` fájlban emeled meg az értéket, és újraindítod a programot, a feldolgozás tovább szünetel a hónap végéig. A felületen végzett mentés vagy a folytatás gombja megoldja.
- **Előidézés:** plafon elérve, a fájlban 0,005 helyett 50 USD, újraindítás. Várt: a sor folytatódik. Kapott: a második levél a sorban maradt, a szünet vége a következő hónap eleje.
- **Hol:** `Processing/JobWorker.cs:29`, `Processing/JobProcessor.cs` (`ActivePause`)
- **Javítás:** a plafon miatti szünetet a program induláskor számolja újra a mostani beállítással.

### S-14 Az LM Studio levágott vagy üres válasza érthetetlen hibát ad
- **Mi történik:** ha a válasz nem fér el a modell kontextusában, a program fölöslegesen indít egy javító hívást, aztán azt írja, hogy a válasz „nem érvényes JSON”. A valódi okot nem mondja meg. Az Ollamánál ezt az 1.8.1 már javította. Üres válasznál pedig „Index was out of range” áll a levélnél, és a program nem próbálja újra.
- **Előidézés:** `finish_reason: "length"` és félbevágott válasz: 2 hívás, félrevezető hiba. `"choices": []`: azonnali „Váratlan hiba: Index was out of range”. Várt: az elsőnél a hosszra utaló üzenet egy hívás után, a másodiknál rendes újrapróbálás.
- **Hol:** `Llm/OpenAiCompatibleClient.cs:37-38`
- **Javítás:** `length` esetén `TooLong` hiba, mint az Ollamánál. Az üres listát a program hiányos válaszként kezelje.

### S-15 Az őszi óraátállítás napján két napi összesítő kerül a naplóba
- **Mi történik:** október utolsó vasárnapján a program 23:01-kor ír egy hiányos összesítőt, majd éjfél után ugyanarról a napról a jót.
- **Előidézés:** az összesítő 2026-10-25-én, gyorsított órával futtatva. Várt: egy sor, 10-26 00:01-kor. Kapott: két sor, 10-25 23:01-kor és 10-26 00:01-kor, mindkettő a 10-25-i napról.
- **Hol:** `Processing/DailySummaryService.cs:34`
- **Javítás:** a következő éjfél időeltolását a program a következő napra kérje le (`timeZone.GetUtcOffset(...)`), ahogy a `Build` már teszi.

## Valószínű, de nem igazolt
- **Kis kontextusnál az Ollama levághatja a levelet.** `num_ctx = 4096` mellett egy 22 000 karakteres kérés figyelmeztetés nélkül elment, és a levél „kész” lett. Az Ollama a hosszú kérést a kód megjegyzése szerint is csendben levágja, így tételek maradhatnak ki. Valódi Ollamával nem próbáltam. A gyári 16384 mellett ez kevésbé fenyeget. Javaslat: ha a kérés becsült hossza vagy a visszakapott `prompt_eval_count` eléri a kontextust, a levél legyen ellenőrzendő.
- **1.3-as vagy régebbi változatról frissítve** egy éppen újrafuttatásra váró, korábban már kiírt levél sorai még egyszer kiíródhatnak, mert az átalakítás csak a kész és az ellenőrzendő levelet jelöli kiírtnak. Az átalakítás ezt a jelölést valóban kihagyja, a teljes futást nem próbáltam végig. Hely: `Jobs/JobDatabase.cs`, 4. lépés.
- **Az adatbázis soha nem fogy.** A levelek teljes szövege és a kérések örökre benne maradnak. 1500 próbalevél 37 MB volt. Évekig nem okoz gondot, de a vevők adatai miatt érdemes megőrzési időt adni.

## Átnézve, rendben
- `_vN` és `_pending_` fájlok, zárolt fájl, egy fájlba írás kizárólagos megnyitással, a félbemaradt írás visszavonása (a tele lemezt most nem próbáltam újra).
- Az adatbázis átalakítása a 3. változatról az 5.-re lefut, a kész levelek nem íródnak ki újra. Az 1.4.0 már tartalmazza a kétszeres kiírás elleni védelmet (kódolvasás).
- Megszakadt feladatok visszavétele, újrapróbálási idők, szünetek tárolása, váltás a tartalékra és vissza, fizetős szolgáltató nem lehet tartalék: csak a kódot olvastam át.
- API-kulcsok: a hibaüzenetekből kikerülnek; a Claude Code nem kapja meg az eltérő fizetésre vezető változókat, a levél nem kerül a parancssorba (kódolvasás).
- A naplók mérete korlátos: naponta és 50 MB-onként új fájl, legfeljebb 30 marad.
- A Windows teljesítménymérőit és a Windows alatti folyamatleállítást csak olvasni tudtam.

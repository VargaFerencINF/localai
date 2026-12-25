# Az 1.8.1 hibái: összesítő

Készült: 2026-12-24, öt külön átvizsgálásból. **Az 1.9.0 mind a 69 hibát javítja.** A részletek (előidézés, hely a kódban,
javaslat) a táblázatból megnyitható fájlokban vannak.

| Terület | Súlyos | Közepes | Kicsi | Összesen |
|---|---|---|---|---|
| [Párosítás és olvasás](1-parositas-es-olvasas.md) | 6 | 6 | 3 | 15 |
| [Várósor, CSV-írás, AI-hívások](2-sor-csv-ai.md) | 4 | 5 | 6 | 15 |
| [Kezelőfelület](3-kezelofelulet.md) | 0 | 4 | 12 | 16 |
| [Thunderbird-bővítmény](4-thunderbird-bovitmeny.md) | 3 | 3 | 6 | 12 |
| [Telepítés, biztonság, útmutatók](5-telepites-biztonsag-utmutatok.md) | 0 | 6 | 5 | 11 |
| **Összesen** | **13** | **24** | **32** | **69** |

**Súlyos:** rossz vagy elveszett rendelési adat, fölösleges költség, vagy a program nem használható.

Valódi AI-hívás nem történt, és Windowson, valódi Thunderbirddel semmi nem futott. Amit csak a kód olvasásával lehetett nézni,
azt a fájlok jelzik. A fájlok végén külön lista van a nem igazolt gyanúkról.

## Súlyos hibák

- [P-1](1-parositas-es-olvasas.md): Hosszabb szavaknál a program továbbra is más terméket ad: a „merítő”-ből merítőnyél lesz
- [P-2](1-parositas-es-olvasas.md): A levélben betűre pontosan leírt cikk helyett egy másikat ad, ha a listában egybe is írják a szót
- [P-3](1-parositas-es-olvasas.md): A „zöld”-ből „Gold” lesz, mert a program elírásnak nézi
- [P-4](1-parositas-es-olvasas.md): A „10-es horog” megkapja a 4-es horgot, ha annak a nevében 10 cm áll
- [P-5](1-parositas-es-olvasas.md): „WB-071 helyett WB-072” esetén azt a cikket írja be, amelyiket a vevő nem kéri
- [P-6](1-parositas-es-olvasas.md): Az „5,10,15” mennyiségből 51015 darab lesz
- [S-1](2-sor-csv-ai.md): Ha a helyi AI címét „http://” nélkül írod be, a program leáll, és többé nem indul el
- [S-2](2-sor-csv-ai.md): Ha a kimeneti mappa nem érhető el, minden levél kifizetett AI-hívás után hibára fut
- [S-3](2-sor-csv-ai.md): Áramszünet után kétszer is a CSV-be kerülhetnek ugyanannak a levélnek a sorai
- [S-4](2-sor-csv-ai.md): Megszakadó kapcsolatnál a Claude API háromszor kap kérést, de csak egy számít bele a havi plafonba
- [T-1](4-thunderbird-bovitmeny.md): A Thunderbird 140-ben egyes levelek szövegét a bővítmény üresnek látja
- [T-2](4-thunderbird-bovitmeny.md): Ha a levél egyszerű szöveges változata hiányos, a rendelés többi tétele elvész (az 1.8.1 hozta)
- [T-3](4-thunderbird-bovitmeny.md): Ha a szabály épp hibás vagy ki van kapcsolva, a közben érkező rendelések nyom nélkül kimaradnak

## Közepes hibák

- [P-7](1-parositas-es-olvasas.md): Az üresen hagyott dátum vagy ár miatt minden sor ellenőrzendő lesz
- [P-8](1-parositas-es-olvasas.md): Jó cikkszám is ellenőrzendő, ha a vevő többet ír a termékről, mint a cikklista
- [P-9](1-parositas-es-olvasas.md): A „zöld karfás horgászszéket” ellenőrzendő, pedig csak egy cikk illik rá
- [P-10](1-parositas-es-olvasas.md): Hétköznapi méretírásokra nem talál cikket
- [P-11](1-parositas-es-olvasas.md): Továbbított levélnél a kollégát tekinti vevőnek, ha a neve mellett nincs e-mail-cím
- [P-12](1-parositas-es-olvasas.md): Egyetlen apró formai hiba miatt az egész rendelés elbukik
- [S-5](2-sor-csv-ai.md): A „Kapcsolat tesztelése” a havi plafon fölött is fizetős hívást indít
- [S-6](2-sor-csv-ai.md): A Claude Code mód végleg leállhat, ha egyszer nem sikerül egy ideiglenes fájlt törölni
- [S-7](2-sor-csv-ai.md): A Claude Code-hívás időkorlátja nem mindig működik, és egy kész válasz is elveszhet
- [S-8](2-sor-csv-ai.md): Nyitva hagyott Excelnél minden egyes levél külön 10 percet vár
- [S-9](2-sor-csv-ai.md): Sikertelen újrafuttatás után eltűnik, melyik fájlban vannak a levél sorai
- [F-1](3-kezelofelulet.md): Lassú válasznál a szabály kapcsolója és a megnyitott szövege még mindig eltérhet
- [F-2](3-kezelofelulet.md): Hosszabb szabálynévnél a név rálóg a kapcsolóra és a szerkesztőre
- [F-3](3-kezelofelulet.md): A Teljesítmény táblázatában egy átlagos hosszú tárgy kitolja a számokat
- [F-4](3-kezelofelulet.md): Telefonon a megnyitott rendelésből nem látszik a mennyiség
- [T-4](4-thunderbird-bovitmeny.md): Ha a levélnek harmadik szöveges változata is van, a rendelés kétszer megy be
- [T-5](4-thunderbird-bovitmeny.md): A kézi beküldés elutasításáról nem kapsz visszajelzést
- [T-6](4-thunderbird-bovitmeny.md): Ha a bővítmény első indulásakor nem érhető el a program, a korábbi levelek kimaradnak
- [I-1](5-telepites-biztonsag-utmutatok.md): Ha a CSV-mappa nem érhető el, a program el sem indul, és a hibát sem lehet a paranccsal kijavítani
- [I-2](5-telepites-biztonsag-utmutatok.md): Egy nagybetűvel beírt modellnév után a program a következő indításkor nem indul el
- [I-3](5-telepites-biztonsag-utmutatok.md): A parancssorból vagy kézzel módosított beállítást a felület következő mentése szó nélkül visszaírja
- [I-4](5-telepites-biztonsag-utmutatok.md): A szabályokról készült automatikus mentés nem állítható vissza, ha a mappában szóközös nevű fájl van
- [I-5](5-telepites-biztonsag-utmutatok.md): Sérült beállításfájl mellett az eltávolítás bent hagyja a kötelező bővítményt a Thunderbirdben
- [I-6](5-telepites-biztonsag-utmutatok.md): Máshová telepített Thunderbirdnél az eltávolítás „sikeres”, de a bővítmény kötelező marad

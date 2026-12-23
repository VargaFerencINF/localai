## Feladat: előrendelés kiolvasása

Az e-mail egy vevői előrendelés. Lehet, hogy egy kolléga továbbította: ilyenkor a megrendelő a továbbított részben található (feladó, aláírás, cégnév). Csak azt olvasd ki, ami a levélben szerepel. A cikkek és a partner kódját egy másik program keresi ki, te ne következtess rájuk.

Partner:
- nev: a megrendelő cég neve, ahogy a levélben áll. Ha csak személynév van, azt írd be. Ha nem derül ki, null és bizonytalan = true.
- azonosito_a_levelbol: csak ha a levélben szó szerint ott a partnerkód.

Tételek:
- Minden rendelt tétel külön elem. Ha egy sor több méretet vagy színt kér, mindegyik külön elem.
- eredeti_szoveg: a tétel szövege szó szerint, ahogy a levélben áll.
- cikk_leiras: a termék leírása minden megkülönböztető adattal (méret, súly, hossz, szín, típus), mennyiség, ár és cikkszám nélkül. Az elírást hagyd úgy, ahogy van.
- cikkszam_a_levelbol: a cikkszámnak látszó kód, akár a tétel elején, akár zárójelben áll (pl. "AB-1234", "xk77"), betűre pontosan. Ha nincs ilyen, null.
- mennyiseg: a rendelt mennyiség számként. "Két tucat" = 24, "fél tucat" = 6, "2x10" = 20, "ugyanannyi" = a hivatkozott tétel mennyisége. Ne kerekíts.
- Ha a mennyiség hiányzik vagy nem pontos ("pár", "a szokásos mennyiség"), a mennyiseg null és bizonytalan = true. Soha ne becsüld meg.
- egysegar és penznem: csak ha az ár konkrétan szerepel. "Szokásos áron" esetén null.
- szallitasi_datum: ha a levél konkrét napot ad meg, minden érintett tételhez írd be. Pontatlan határidőt ("március eleje") a megjegyzésbe írj.
- megjegyzes: feltétel ("ha van"), kiszerelés, egyéb fontos tudnivaló a tételről. Feltételes tételnél bizonytalan = true.
- bizonytalan = true akkor is, ha a leírásból nem derül ki, pontosan melyik termékről van szó.

Módosítás a levélen belül:
- Mindig a végleges állapot számít. Módosított mennyiségnél az új számot írd be, a változást a megjegyzésbe.
- Törölt, lemondott tétel ("ezt húzd ki", "mégse kell") ne kerüljön be, 0 mennyiséggel sem.
- Idézett korábbi levelek tételei nem részei a rendelésnek, kivéve, ha a friss levél megerősíti őket.

nem_ertelmezett_sorok:
- Csak olyan sor kerüljön ide, amely rendelésnek látszik, de nem tudtad tételként kiolvasni.
- Köszönés, aláírás, elérhetőség, jogi szöveg, tárgy és általános kérdés ne kerüljön ide.

Ha a levél nem rendelés, csak érdeklődés, a tetelek tömb legyen üres.

# Az 1.8.0-ban talált hibák

Három külön átvizsgálás: feldolgozás (A), kezelőfelület (B), bővítmény, API és telepítő (C).
**43 hiba: 7 súlyos, 20 közepes, 16 kicsi. Az 1.8.1 mindet javítja.**
A C-7 és a C-8 csak a kód olvasásával igazolt, Windowson még ki kell próbálni.

| Jel | Súly | Mi volt a baj |
|---|---|---|
| A-1 | súlyos | Hasonló nevű, ismeretlen vevő másik partner kódját kapta |
| A-2 | súlyos | Összetett szó rossz cikket adott („harcsahorog” → pontyozó horog) |
| A-3 | közepes | „1.000 db” 1 lett, ha az AI számként írta |
| A-4 | közepes | Megszakadt kapcsolatnál végtelen fizetős hívás, költség nélkül |
| A-5 | közepes | Jó cikkszám laza leírással fölöslegesen ellenőrzendő lett (1.8.0 hozta) |
| A-6 | közepes | Gyakori írásmódokra nem talált cikket („80 g-os”, „gömb ólom”) |
| A-7 | közepes | Válaszlevélnél a saját címünk lett az eredeti feladó |
| A-8 | kicsi | Áramszünet után elveszhettek sorok, ha a következő futás is hibás volt |
| A-9 | kicsi | „10 db” tekercses cikknél más egységnek számított |
| A-10 | kicsi | Szóközzel írt cikkszámot nem ismert fel, ha a vége megegyezett a mennyiséggel |
| A-11 | kicsi | Múltbeli vagy két napot tartalmazó szállítási dátum „ok” maradt |
| A-12 | kicsi | Hibás levélnél nem látszott a hívás költsége |
| B-1 | súlyos | Modellfrissítés után a Mentés visszaállította a törölt modellt |
| B-2 | súlyos | Be nem tölthető szabályfájl üresen menthető volt |
| B-3 | súlyos | A listában átkapcsolt szabályt a rule.yaml mentése visszakapcsolta |
| B-4 | közepes | Minden mentési hibánál a szabályt hibáztatta |
| B-5 | közepes | A beírt API-kulcsot a nagy Mentés nem tárolta |
| B-6 | közepes | A bezárt levélpanel magától újra megnyílt |
| B-7 | közepes | Dupla kattintás az Újrafuttatásra zavaró hibát adott |
| B-8 | közepes | A levélpanel üres részére kattintva bezárult (1.8.0 hozta) |
| B-9 | közepes | Tartaléknál a helyi szerver típusa nem mentődött |
| B-10 | közepes | Oldalváltáskor elmaradt az ígért modellváltás |
| B-11 | közepes | Rejtett csempe hibás mezője minden mentést megállított, hely nélkül |
| B-12 | közepes | Egy sorba írt „output:” mellett HTTP 500 |
| B-13 | kicsi | Téves „nincs mentve” kérdés a CSV-táblázat után |
| B-14 | kicsi | Üres vagy furcsa számok csendben 0-ként mentődtek |
| B-15 | kicsi | Kétszer kattintva megkettőződött az Ollama-varázsló |
| B-16 | kicsi | A promptcsomag mentése angol hibát írt |
| B-17 | kicsi | Átnevezett szabálynál üres volt a Tesztkonzol választója |
| B-18 | kicsi | Lejárt oldal nem folytatódott a Start menüs belépés után |
| B-19 | kicsi | Megállt a letöltés kijelzése, és visszajött a régi modellár |
| C-1 | súlyos | Thunderbird-újraindítás után más levél kapta a címkét, új rendelés maradhatott ki |
| C-2 | súlyos | Kétszer elküldött vagy kihagyott tételek több részből álló levélnél (részben 1.8.0 hozta) |
| C-3 | közepes | Kézi beküldés megállt az első olvashatatlan levélnél |
| C-4 | közepes | Újrafuttatás után a címke nem változott |
| C-5 | közepes | A Thunderbirdben nem futó reguláris kifejezés csendben kikapcsolta a szabályt |
| C-6 | közepes | Nem válaszoló AI mellett a Start menü ikonja „port foglalt” hibát adott |
| C-7 | közepes | Csendes telepítés `/ACCOUNT=` kapcsolóval elakadt; a kapcsoló megszűnt |
| C-8 | közepes | Fiókváltás után a szolgáltatás a régi fiókkal futott tovább |
| C-9 | kicsi | Régebbi Thunderbirdben olvashatatlan ékezetek HTML-levélnél |
| C-10 | kicsi | Szokatlan `policies.json` mellett a telepítés hibával leállt |
| C-11 | kicsi | Más program 404-es válasza törölte a kimenő sor leveleit |
| C-12 | kicsi | Három hiba az útmutatóban |

## Nyitva maradt

- A telepítőben megadott külön Windows-fióknak valószínűleg kézzel kell megadni a „Bejelentkezés szolgáltatásként” jogot
  (a `services.msc` ezt magától megteszi). Windowson kell ellenőrizni.
- Ha a rendelés egy része a levélben, másik része a mellékletben van, a program ezt nem jelzi. A mellékletek neve a
  megnyitott levélnél látszik.
- Megtartott adatokkal végzett újratelepítéskor a telepítő nem kérdez, a szolgáltatás LocalSystem-fiókkal indul.

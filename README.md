<h1><img src="docs/kepek/borito.png" alt="EfMailAgent: a szabadon megírt rendelésből ellenőrizhető táblázat lesz"></h1>

A vevők e-mailben, a saját szavaikkal rendelnek. Az EfMailAgent kiolvassa a levelekből a tételeket, kikeresi hozzájuk a
cikkszámot, és Excelben megnyitható táblázatba írja őket. Begépelni nem kell, csak a kérdéses sorokat átnézni.

<a href="https://github.com/VargaFerencINF/localai/releases/latest"><img src="docs/kepek/gomb.png" alt="Letöltés Windowsra" width="240"></a>

[Telepítési útmutató](TELEPITES.md) &nbsp;&nbsp; [Kezelési útmutató](docs/USER_GUIDE_HU.md) &nbsp;&nbsp; [Újdonságok](docs/RELEASE_NOTES.md) &nbsp;&nbsp; [Bemutató ábra](docs/bemutato/EfMailAgent-folyamat.png)

<br>

## Így lesz a levélből táblázat

<img src="docs/kepek/utvonal.png" alt="Négy lépés. Megjön a levél: a Thunderbird-bővítmény a tárgy alapján ismeri fel a rendelést. Az AI kiolvassa a partnert, a cikket, a mennyiséget, az árat és a határidőt. A program kikeresi a cikkszámot és a partnerkódot a saját listáidból. Kész a táblázat, a kérdéses sor jelölve, a lehetséges cikkekkel együtt.">

<br>

## Egy pillantás, és látod, van-e teendőd

Az úszók a levelek útját mutatják. Ha egy megdől, oda rá kell nézni. Ha elfekszik, ott elakadt a feldolgozás.

<img src="docs/kepek/attekintes.png" alt="Az Áttekintés oldal: „1 levél vár rád”, alatta öt úszó a vízvonalon és a beérkezett levelek listája">

<br>

## Ami kérdéses, azt megkérdezi

Cikkszámot csak akkor ír be, ha egyértelmű. Ha a „12-es horog” két cikkre is illik, a sor ellenőrzendő lesz, és ott a két
lehetséges cikk.

<img src="docs/kepek/rendeles.png" alt="Egy megnyitott rendelés: a partner, alatta a tételek cikkszámmal és mennyiséggel, az ellenőrzendő soroknál az okkal és a lehetséges cikkekkel" width="820">

<br>

## Te választod ki, melyik AI dolgozzon

| | Hova kerül a levél | 1000 levél ára |
|---|---|---|
| **Helyi modell** (Ollama, LM Studio) | marad a gépen | ingyenes |
| **Claude előfizetéssel** (Claude Code) | az Anthropichoz | az előfizetés kerete |
| **Claude API** | az Anthropichoz | kb. 1,35 USD |
| **Mistral** | a Mistral uniós végpontjára | kb. 1,20 USD |
| **Alibaba** (Qwen) | akár az EU-n kívülre | kb. 0,35 USD |
| **Z.AI** (GLM) | akár az EU-n kívülre | kb. 1,65 USD |

Becsült árak az alapmodellekkel, 2026. december. A program magától soha nem vált fizetős szolgáltatóra.

<br>

## Telepítés

1. [Töltsd le](https://github.com/VargaFerencINF/localai/releases/latest) az `EfMailAgent-Setup.exe` fájlt, és futtasd rendszergazdaként.
2. Zárd be teljesen, majd indítsd újra a Thunderbirdöt.
3. A **Beállítások** oldalon válaszd ki az AI-t, töltsd be a cikk- és partnerlistát, és próbáld ki a **Kapcsolat tesztelése** gombbal.

Windows 10, 11 vagy Windows Server kell hozzá, és egy folyamatosan futó Thunderbird. Részletesen: [TELEPITES.md](TELEPITES.md).

<br>

Fejlesztőknek: [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md)

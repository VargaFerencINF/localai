# EfMailAgent: telepítés és az AI beállítása

A napi használat leírása: `USER_GUIDE_HU.md`.

## 1. Telepítés vagy frissítés

1. Töltsd le az `EfMailAgent-Setup.exe` fájlt a kiadások oldaláról, és futtasd rendszergazdaként.
2. Frissítésnél a beállítások, a szabályok, a várólista és a CSV fájlok megmaradnak.
3. Zárd be teljesen, majd indítsd újra a Thunderbirdöt.

**Frissítés 1.3.0-ról vagy régebbiről:** a program nem írja felül a szabályaidat, ezért az új előrendelés szabályt
neked kell betölteni: **Szabályok** oldal, **Gyári szabály betöltése**, majd **Betöltés most**. Előtte mentés készül, a
**Korábbi állapotok** gombbal visszaállítható. Enélkül minden a régi módon működik, de a program nem keresi ki a
cikkszámot és a partnerkódot. Az új szabály oszlopai mások, ezért a sorok új, `_v2` végű CSV fájlba kerülnek. Ha a
CSV-t más program is beolvassa, azt is igazítsd hozzá.

## 2. Melyik AI-t válasszam?

A **Beállítások** oldal **AI-szolgáltató** részében választható, és bármikor átváltható.

| Mód | Mi kell hozzá | Költség | A levél elhagyja a gépet? |
|---|---|---|---|
| Helyi modell | Ollama és egy letöltött modell, lehetőleg videókártyával | nincs | nem |
| Claude előfizetéssel | Claude Code és Claude-előfizetés (pl. Pro) | az előfizetés kerete | igen, az Anthropichoz |
| Claude API-kulccsal | API-kulcs a Claude Console oldaláról | levelenként | igen, az Anthropichoz |
| Mistral (EU) | API-kulcs a Mistral oldaláról | levelenként | igen, a Mistralhoz, uniós végpontra |
| Alibaba (Qwen) | API-kulcs az Alibaba Cloud oldaláról | levelenként | igen, az EU-n kívülre is |
| Z.AI (GLM) | API-kulcs a z.ai oldaláról | levelenként | igen, az EU-n kívülre is |

A Pro és Max csomag kerete egyéni használatra szól. Folyamatos, felügyelet nélküli munkához az Anthropic az
API-kulcsot javasolja.

## 3. Claude előfizetéssel

A Claude-belépés ahhoz a Windows-felhasználóhoz tartozik, amelyik bejelentkezett. **Az EfMailAgent szolgáltatásnak
ugyanezzel a felhasználóval kell futnia.** A telepítő alapból a beépített LocalSystem fiókot állítja be, azzal ez a mód
nem működik.

### 3.1 Claude Code telepítése és belépés

Lépj be a Windowsba azzal a felhasználóval, amelyik a szolgáltatást futtatja majd. PowerShellben, rendszergazdai jog
nélkül:

```powershell
irm https://claude.ai/install.ps1 | iex
```

Nyiss új PowerShell-ablakot, és lépj be:

```powershell
claude auth login
```

Ellenőrzés:

```powershell
claude auth status --text
```

A belépést a Claude Code kezeli. Az EfMailAgent nem kéri be, nem olvassa ki és nem tárolja.

### 3.2 A szolgáltatás felhasználójának átállítása

1. Adj jogot a felhasználónak az adatmappához. Rendszergazdai PowerShellben, a nevet átírva:

   ```powershell
   icacls "C:\ProgramData\EfMailAgent" /grant "GEPNEV\felhasznalo:(OI)(CI)M" /T
   ```

   Ha a CSV fájlok más mappába kerülnek, arra is kell írási jog.
2. Nyisd meg a **Szolgáltatások** ablakot (`services.msc`), és kattints duplán az **EfMailAgent** sorra.
3. A **Bejelentkezés** lapon válaszd **Az alábbi fiók** lehetőséget, és add meg a felhasználót és a Windows-jelszavát.
   A Windows ilyenkor megadja a szolgáltatáskénti bejelentkezés jogát is.
4. Indítsd újra a szolgáltatást.

### 3.3 Bekapcsolás

**Beállítások**, **AI-szolgáltató**, **Claude előfizetéssel**, majd **Kapcsolat tesztelése**. Ha a próbalevél két tétele
megjelenik, kattints a **Mentés** gombra.

Ha elfogy az előfizetés kerete, a levelek a sorban maradnak, és a feldolgozás magától folytatódik, amikor a keret
megújul.

## 4. Claude API-kulccsal

1. A Claude Console oldalán (platform.claude.com) hozz létre egy API-kulcsot, és tölts fel egyenleget.
2. **Beállítások**, **AI-szolgáltató**, **Claude API-kulccsal**: illeszd be a kulcsot, majd **Kulcs tárolása**.
3. Adj meg **havi költségplafont**. Ha a becsült költség eléri, a feldolgozás a következő hónapig megáll.
4. **Kapcsolat tesztelése**, majd **Mentés**.

Ez a mód LocalSystem fiókkal is működik. A kulcsot a Windows a szolgáltatást futtató felhasználóhoz titkosítja, ezért ha
később átállítod a szolgáltatás felhasználóját, a kulcsot újra meg kell adni.

### Mistral, Alibaba (Qwen) és Z.AI (GLM)

Mindegyiknek külön csempéje van a **Beállítások** oldal **AI-szolgáltató** részében. A modell és az ár ki van töltve,
neked a kulcsot kell beilleszteni. A kulcsok külön tárolódnak, ezért bármikor átválthatsz.

- **Mistral:** a kulcs a Mistral konzolján (console.mistral.ai) hozható létre. A program csak az uniós végpontot
  (`api.eu.mistral.ai`) használja, a cím nem írható át. Valódi levelek előtt a Mistral-fiókban kapcsold ki, hogy az
  adataidon taníthassanak: a szerződésük alapból megengedi.
- **Alibaba:** a kulcs az Alibaba Cloud Model Studio oldalán hozható létre. A program a szingapúri régió címét ismeri.
  Más régióban nyitott fióknál (pl. Frankfurt) az ottani, saját címedet írd be; a kulcs csak a saját régiójában jó.
- **Z.AI:** a kulcs a z.ai fejlesztői oldalán hozható létre. Normál API-egyenleg kell, a Coding Plan előfizetés nem jó.

### Mielőtt valódi leveleket küldesz felhős AI-nak

A rendelésekben személyes adat is van: a kapcsolattartó neve, e-mail-címe, telefonszáma. Európai szolgáltatónál is kell
adatfeldolgozói szerződés, az adatkezelési tájékoztató és a nyilvántartás kiegészítése, EU-n kívüli szolgáltatónál pedig
a továbbítás jogalapja is. Nézesd át az adatvédelmi felelősötökkel vagy egy jogásszal.

## 5. Helyi modell

**Beállítások**, **Helyi modell**. Az Ollama telepítését és a modell letöltését az oldalon lévő varázsló végzi.

## 6. Cikktörzs és partnertörzs

A **Beállítások** oldal **Cikktörzs és partnertörzs** részében tölthető be két CSV fájl. Az első soruk:

- cikkek: `cikkszam;megnevezes;egyseg`
- partnerek: `partnerkod;nev;email`

Ezekből tölti ki a program a cikkszámot és a partnerkódot. A nem egyértelmű tétel cikkszáma üres marad, a sor
ellenőrzendő lesz, és a `jeloltek` oszlop felsorolja a lehetséges cikkeket.

## 7. Módok összehasonlítása (nem kötelező)

Ismert eredményű próbalevelekkel megméri a pontosságot, az időt és a költséget. Rendszergazdai PowerShellben, a telepített
kitalált levelekből kettővel:

```powershell
& "C:\Program Files\EfMailAgent\EfMailAgent.exe" compare --dir "C:\Program Files\EfMailAgent\samples\generated" --modes local --only 14,35
```

A `--modes` értéke `local`, `claude_cli`, `claude_api`, `mistral_api`, `alibaba_api` vagy `zai_api`, vesszővel több is megadható. Hívás előtt kiírja a darabszámot, és csak a beírt
„igen” után indul. A riport helyét a végén kiírja. Az API-kulcsos módok méréséhez a parancsot a szolgáltatás felhasználójával
kell futtatni, mert csak az tudja megnyitni a tárolt kulcsot.

## 8. Hibaelhárítás

| Üzenet vagy tünet | Teendő |
|---|---|
| A Claude Code nincs telepítve a(z) … felhasználónál | Az üzenetben szereplő név a szolgáltatás felhasználója. Ha `SYSTEM` vagy a gép neve, állítsd át a szolgáltatást (3.2). Máskülönben telepítsd a Claude Code-ot ezzel a felhasználóval (3.1). |
| A Claude Code nincs bejelentkezve | Az üzenetben szereplő felhasználóval futtasd: `claude auth login`. A feldolgozás néhány percen belül folytatódik. |
| A megtalált Claude Code nem az önálló claude.exe | Az npm-es változat van fent. Telepítsd a 3.1 szerint, vagy add meg a `claude.exe` helyét a Beállításokban. |
| Az előfizetés kerete elfogyott | Várj a megújulásig, vagy válts másik módra. A levelek nem vesznek el. |
| Hibás vagy hiányzó API-kulcs | Add meg újra a kulcsot. A szolgáltatás felhasználójának átállítása után is ez a teendő. |
| Alibaba: hibás API-kulcs, pedig jól másoltad be | A kulcs másik régióhoz tartozik. Írd át a szolgáltató címét a saját régiódéra (4). |
| Üres a cikkszám minden sorban | Nincs betöltve a cikktörzs (6), vagy még a régi szabály fut (1). |
| A szolgáltatás a felhasználó átállítása után nem indul | Ellenőrizd a jelszót a Bejelentkezés lapon, és a mappa jogosultságát (3.2). Windows-jelszó cseréje után itt is át kell írni. |

Részletek: a felület **Napló** oldala, vagy a `C:\ProgramData\EfMailAgent\logs\` mappa.

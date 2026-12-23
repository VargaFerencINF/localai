# Valódi levelek helye

Ebbe a mappába kerülnek a valódi levelek a szolgáltatók összehasonlításához. **A git figyelmen kívül hagyja a
tartalmát**, csak ez a leírás kerül fel.

A szerkezet ugyanaz, mint a `samples/generated/` mappában:

- `torzs/cikkek.csv`: `cikkszam;megnevezes;egyseg`
- `torzs/partnerek.csv`: `partnerkod;nev;varos;email`
- `<név>.eml`: a levél
- `<név>.json`: az elvárt eredmény, azonos néven (minta: `samples/generated/01-lista-kodokkal.json`)

Az elvárt eredményt ember írja meg vagy ellenőrzi, soha ne a vizsgált szolgáltató kimenetéből készüljön.

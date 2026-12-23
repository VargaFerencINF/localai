// Invented master data for the sample letters. No real company, person or product.
const items = [];
const add = (code, name, unit) => items.push({ code, name, unit });
const m = (cm) => (cm / 100).toFixed(1).replace('.', ',');
const mm = (h) => (h / 100).toFixed(2).replace('.', ',');
const p2 = (n) => String(n).padStart(2, '0');
const p3 = (n) => String(n).padStart(3, '0');

for (const l of [300, 330, 360, 390]) for (const g of [80, 120]) add(`NF-${l}-${g}`, `Nádas Feeder bot ${m(l)} m ${g} g`, 'db');
for (const l of [300, 330, 360]) for (const g of [60, 90]) add(`HM-${l}-${g}`, `Hullám Method Feeder bot ${m(l)} m ${g} g`, 'db');
for (const l of [300, 400, 500, 600]) add(`TB-${l}`, `Tavi teleszkópos bot ${m(l)} m`, 'db');
for (const l of [210, 240, 270]) for (const [g, t] of [[25, '5-25'], [40, '10-40']]) add(`VP-${l}-${g}`, `Vadvíz pergető bot ${m(l)} m ${t} g`, 'db');
for (const l of [360, 390]) for (const lb of [30, 35]) add(`BB-${l}-${lb}`, `Bodri bojlis bot ${m(l)} m ${m(lb * 10)} lb`, 'db');

for (const s of [4000, 5000, 6000, 8000]) add(`NO-${s}`, `Nádas nyeletőfékes orsó ${s}`, 'db');
for (const s of [1000, 2000, 2500, 3000, 4000]) add(`VO-${s}`, `Vadvíz elsőfékes orsó ${s}`, 'db');
for (const s of [3000, 4000, 5000]) add(`TO-${s}`, `Tavi hátsófékes orsó ${s}`, 'db');

for (const d of [16, 18, 20, 22, 25, 30]) for (const l of [150, 300]) add(`KM-${p3(d)}-${l}`, `Kárász monofil zsinór ${mm(d)} mm ${l} m`, 'tekercs');
for (const d of [8, 10, 12, 16]) for (const [c, n] of [['Z', 'zöld'], ['S', 'sárga']]) add(`VF-${p3(d)}-${c}`, `Vadvíz fonott zsinór ${mm(d)} mm 135 m ${n}`, 'tekercs');
for (const d of [14, 18, 22, 28]) add(`FE-${p3(d)}`, `Fluorocarbon előkezsinór ${mm(d)} mm 50 m`, 'tekercs');

for (const s of [4, 6, 8, 10]) add(`HP-${p2(s)}`, `Nádas pontyozó horog ${s}-es méret`, 'csomag');
for (const s of [8, 10, 12, 14, 16]) add(`HF-${p2(s)}`, `Nádas feeder horog ${s}-es méret`, 'csomag');
for (const s of [10, 12, 14, 16]) add(`HS-${p2(s)}`, `Nádas szakáll nélküli horog ${s}-es méret`, 'csomag');

for (const [c, n] of [['VAN', 'ponty-vanília'], ['EPR', 'ponty-eper'], ['FAH', 'keszeg-fahéj'], ['KUK', 'amur-kukorica'], ['HAL', 'fekete halas'], ['MIX', 'method mix']])
  for (const kg of [1, 3]) add(`EA-${c}-${kg}`, `Csalogató etetőanyag ${n} ${kg} kg`, 'csomag');
for (const [c, n] of [['EPR', 'eper-hal'], ['ANA', 'ananász'], ['TIN', 'tintahal']]) for (const s of [16, 20]) add(`BJ-${c}-${s}`, `Csalogató bojli ${n} ${s} mm 1 kg`, 'csomag');
for (const s of [2, 4, 6]) add(`PL-${s}`, `Csalogató halas pellet ${s} mm 800 g`, 'csomag');
for (const s of [8, 10]) for (const [c, n] of [['F', 'fehér'], ['S', 'sárga'], ['R', 'rózsaszín']]) add(`WP-${p2(s)}-${c}`, `Csalogató wafter ${s} mm ${n}`, 'doboz');

for (const g of [20, 30, 40, 60]) add(`KO-${g}`, `Rácsos feeder kosár ${g} g`, 'db');
for (const g of [20, 30, 40]) add(`MK-${g}`, `Method kosár ${g} g`, 'db');
for (const g of [10, 20, 30]) add(`OG-${g}`, `Gömbólom ${g} g`, 'csomag');
for (const g of [20, 40, 60]) add(`OK-${g}`, `Körteólom ${g} g`, 'csomag');
for (const g of [2, 4, 6]) add(`UW-${g}`, `Tavi waggler úszó ${g} g`, 'db');
for (const g of [10, 15, 20]) add(`UB-${g}`, `Tavi keszegező úszó ${m(g * 10)} g`, 'db');
for (const s of [6, 8, 10]) add(`FK-${p2(s)}`, `Forgókapocs ${s}-as méret`.replace('10-as', '10-es').replace('6-as', '6-os'), 'csomag');
for (const s of ['S', 'M', 'L']) add(`GK-${s}`, `Gyorskapocs ${s} méret`, 'csomag');
for (const s of ['S', 'M']) add(`GU-${s}`, `Gumiütköző ${s} méret`, 'csomag');

add('SZ-K-Z', 'Tavi horgászszék karfás zöld', 'db');
add('SZ-K-T', 'Tavi horgászszék karfás terepmintás', 'db');
add('SZ-N-Z', 'Tavi horgászszék karfa nélküli zöld', 'db');
for (const s of [50, 60]) add(`ME-${s}`, `Merítőfej ${s} cm`, 'db');
for (const s of [20, 30]) add(`MN-${s}`, `Merítőnyél ${m(s * 10)} m`, 'db');
for (const s of [20, 30, 40]) add(`HT-${s}`, `Haltartó szák ${m(s * 10)} m`, 'db');
for (const s of [130, 150]) for (const [c, n] of [['F', 'fekete'], ['Z', 'zöld']]) add(`BZ-${s}-${c}`, `Botzsák ${s} cm ${n}`, 'db');
for (const s of [200, 400]) add(`FL-${s}`, `Fejlámpa ${s} lumen`, 'db');
for (const s of ['M', 'L', 'XL']) add(`ML-${s}`, `Horgászmellény ${s} méret`, 'db');
for (const s of [22, 25]) add(`ER-${s}`, `Horgászernyő ${m(s * 10)} m`, 'db');

const partners = [
  ['Három Kárász Horgászbolt Kft.', 'Kisrétalja'], ['Pontyvölgy Horgászcentrum Kft.', 'Pontyvölgy'], ['Pontyvölgy Pecabolt Bt.', 'Pontyvölgy'],
  ['Bíbor Busa Bt.', 'Nádasszeg'], ['Zsinór és Horog Kft.', 'Felsőtarján'], ['Lomha Harcsa Horgászáruház Kft.', 'Vízköz'],
  ['Kapásjelző Kereskedés Kft.', 'Alsóörvény'], ['Csukafogó Csaba e.v.', 'Sásdomb'], ['Vén Tiszavirág Horgászbolt', 'Tiszamező'],
  ['Ezüst Pikkely Kft.', 'Kővágótelek'], ['Arany Pikkely Kft.', 'Kővágótelek'], ['Sügérzugoly Bt.', 'Rétköz'],
  ['Pecások Boltja Ürgehát Kft.', 'Ürgehát'], ['Úszó-Ker Horgászcikk Kft.', 'Újörs'], ['Nagyhalas Nagyker Zrt.', 'Halasdomb'],
  ['Őszi Dévér Kft.', 'Őrdomb'], ['Tóparti Kisbolt és Horgászat', 'Tópart'], ['Morcos Márna Horgászbolt Kft.', 'Kavicsos'],
  ['Szákos Horgásztanya Kft.', 'Szákosd'], ['Kétágú Villa Kft.', 'Ágasvár'], ['Damil Udvar Bt.', 'Damilháza'],
  ['Zöld Nád Horgászszaküzlet Kft.', 'Nádkert'], ['Csendes Part Bt.', 'Csendespart'], ['Feederes Fater Kft.', 'Fűzfaliget'], ['Rablóhalas Raktár Kft.', 'Balinhát'],
].map(([name, city], i) => ({ code: `P-${p3(i + 1)}`, name, city, email: `partner${p2(i + 1)}@example.com` }));

export { items, partners };

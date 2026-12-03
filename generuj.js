// Generuje słownik zamian: wersja bez (części) polskich znaków -> poprawne słowo.
// Uruchom: node generuj.js   (wynik: zamiany.txt)
const fs = require('fs');
const path = require('path');
const D = path.join(__dirname, 'dane');

const MAP = { 'ą': 'a', 'ć': 'c', 'ę': 'e', 'ł': 'l', 'ń': 'n', 'ó': 'o', 'ś': 's', 'ź': 'z', 'ż': 'z' };
const DIA = /[ąćęłńóśźż]/;
const MIN_FREQ = 3;      // minimalna liczba wystąpień w korpusie
const DOMINACJA = 8;     // ile razy częstsze musi być najlepsze słowo od drugiego
const RZADKIE = 30;      // patrz niżej: kiedy nadpisać słowo, które istnieje także bez ogonków

// 1. Wszystkie poprawne formy ze SJP
const valid = new Set();
for (const line of fs.readFileSync(path.join(D, 'sjp', 'odm.txt'), 'utf8').split(/\r?\n/)) {
  for (const f of line.split(', ')) {
    const w = f.trim().toLowerCase();
    if (w && !w.includes(' ') && /^[a-ząćęłńóśźż]+$/.test(w)) valid.add(w);
  }
}

// 2. Częstości z korpusu napisów
const freq = new Map();
for (const line of fs.readFileSync(path.join(D, 'pl_full.txt'), 'utf8').split(/\r?\n/)) {
  const i = line.lastIndexOf(' ');
  if (i > 0) freq.set(line.slice(0, i).toLowerCase(), (freq.get(line.slice(0, i).toLowerCase()) || 0) + +line.slice(i + 1));
}

// 3. Warianty z usuniętymi polskimi znakami (wszystkie kombinacje, max 5 znaków)
function warianty(w) {
  const pos = [];
  for (let i = 0; i < w.length; i++) if (MAP[w[i]]) pos.push(i);
  if (pos.length > 5) return [];
  const out = [];
  for (let m = 1; m < (1 << pos.length); m++) {
    const a = [...w];
    pos.forEach((p, k) => { if (m & (1 << k)) a[p] = MAP[a[p]]; });
    out.push(a.join(''));
  }
  return out;
}

const ANG = new Set(fs.readFileSync(path.join(D, 'en_50k.txt'), 'utf8').split(/\r?\n/).map(l => l.split(' ')[0].toLowerCase()).filter(Boolean));
const kandydaci = new Map(); // zly -> [{w, f}]
for (const w of valid) {
  if (!DIA.test(w)) continue;
  const f = freq.get(w) || 0;
  if (f < MIN_FREQ) continue;
  for (const s of warianty(w)) {
    // Słowo bez ogonków też istnieje w SJP („ze”, „las”, „laska”): zamieniamy tylko,
    // gdy wersja z ogonkami jest w korpusie co najmniej 30x częstsza („juz” → „już”, „sa” → „są”).
    if (valid.has(s) && !(f >= 200 && f >= RZADKIE * (freq.get(s) || 0))) continue;
    // Spoza SJP, ale częste w korpusie (angielskie „make”, „all”, imiona „Luke”) – też nie ruszamy.
    if (f < 10 * (freq.get(s) || 0)) continue;
    if (valid.has(s) && DIA.test(s)) continue;   // „zając”, „pól”, „szkolę”: ktoś celowo dał ogonek, to poprawne słowo
    if (ANG.has(s) && f < 100000) continue;      // „minute”, „scene”, „male”: angielskie, chyba że cel bardzo częsty („cos” → „coś”)
    if (!kandydaci.has(s)) kandydaci.set(s, []);
    kandydaci.get(s).push({ w, f });
  }
}

const wynik = [];
let niejedn = 0;
for (const [s, lista] of kandydaci) {
  lista.sort((a, b) => b.f - a.f);
  if (lista.length > 1 && lista[0].f < DOMINACJA * lista[1].f) { niejedn++; continue; }
  wynik.push(s + '\t' + lista[0].w);
}
wynik.sort();
fs.writeFileSync(path.join(__dirname, 'zamiany.txt'), wynik.join('\n') + '\n', 'utf8');
console.log(`formy SJP: ${valid.size}, zamian: ${wynik.length}, pominięte niejednoznaczne: ${niejedn}`);
for (const t of ['zona','laska','las','zal','tez','wiec','bede','mowie','jakas','sa','juz','cos','dziekuje', 'wlasnie', 'jakis', 'jakas', 'sa', 'ze', 'zle', 'byc', 'moze', 'juz', 'prosze', 'ktory', 'dzieki', 'cos', 'gdzies', 'zrobic', 'mowie'])
  console.log(t.padEnd(10), '->', (wynik.find(x => x.startsWith(t + '\t')) || '(brak)').split('\t')[1] || '(brak)');


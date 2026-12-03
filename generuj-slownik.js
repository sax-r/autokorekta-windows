// Słownik do poprawiania literówek.
//  slownik.txt – częste poprawne słowa (SJP + korpus) z częstością: kandydaci na poprawkę
//  znane.bin   – skróty (hash) wszystkich form SJP + angielskich słów: tych nigdy nie poprawiamy
// Uruchom: node generuj-slownik.js
const fs = require('fs');
const path = require('path');
const D = path.join(__dirname, 'dane');
const LITERY = /^[a-ząćęłńóśźż]+$/;
const MIN_FREQ = 3;

function hash(w) {           // musi być identyczny jak Hash() w Autokorekta.cs
  let h1 = 2166136261, h2 = 5381;
  for (let i = 0; i < w.length; i++) {
    const c = w.charCodeAt(i);
    h1 = Math.imul(h1 ^ c, 16777619) >>> 0;
    h2 = (Math.imul(h2, 33) + c) >>> 0;
  }
  return [h1, h2];
}

const znane = new Set();
for (const line of fs.readFileSync(path.join(D, 'sjp', 'odm.txt'), 'utf8').split(/\r?\n/))
  for (const f of line.split(', ')) { const w = f.trim().toLowerCase(); if (LITERY.test(w)) znane.add(w); }
const sjp = znane.size;
const spoza = new Set();   // dodane spoza SJP: chronią przed poprawianiem, ale nie są celem poprawki („wziąść”, „codzień”)
for (const line of fs.readFileSync(path.join(D, 'en_50k.txt'), 'utf8').split(/\r?\n/)) {
  const w = line.split(' ')[0].toLowerCase(); if (/^[a-z]+$/.test(w) && !znane.has(w)) { znane.add(w); spoza.add(w); }
}

const freq = new Map();
for (const line of fs.readFileSync(path.join(D, 'pl_full.txt'), 'utf8').split(/\r?\n/)) {
  const i = line.lastIndexOf(' ');
  if (i > 0) { const w = line.slice(0, i).toLowerCase(); freq.set(w, (freq.get(w) || 0) + +line.slice(i + 1)); }
}

// Słowa częste w korpusie, ale spoza SJP („prostu” z „po prostu”, imiona, angielskie): też poprawne.
// Poza tymi, które są znanymi błędami z wlasne.txt („poprostu”, „napewno”).
const bledy = new Set(fs.readFileSync(path.join(__dirname, 'wlasne.txt'), 'utf8').split(/\r?\n/).filter(l => l && !l.startsWith('#')).map(l => l.split('\t')[0]));
const zamiany = new Set(fs.readFileSync(path.join(__dirname, 'zamiany.txt'), 'utf8').split(/\r?\n/).map(l => l.split('\t')[0]));
let dodane = 0;
for (const [w, f] of freq) if (f >= 300 && LITERY.test(w) && !znane.has(w) && !bledy.has(w) && !zamiany.has(w)) { znane.add(w); spoza.add(w); dodane++; }
console.log('dodane częste spoza SJP:', dodane);

const slownik = [];
for (const [w, f] of freq) if (f >= MIN_FREQ && LITERY.test(w) && w.length >= 2 && znane.has(w) && !spoza.has(w) && !zamiany.has(w) && !bledy.has(w) && w.length <= 30) slownik.push(w + '\t' + f);
fs.writeFileSync(path.join(__dirname, 'slownik.txt'), slownik.join('\n') + '\n', 'utf8');

const buf = Buffer.alloc(znane.size * 8); let o = 0;
for (const w of znane) { const [h1, h2] = hash(w); buf.writeUInt32LE(h2, o); buf.writeUInt32LE(h1, o + 4); o += 8; }
fs.writeFileSync(path.join(__dirname, 'znane.bin'), buf);
// angielskie.txt: 20 tys. najczęstszych angielskich słów od 4 liter – do polskiej odmiany („usera”, „commitów”)
const ang = fs.readFileSync(path.join(D, 'en_50k.txt'), 'utf8').split(/\r?\n/).slice(0, 20000)
  .map(l => l.split(' ')[0]).filter(w => w.length >= 4 && /^[a-z]+$/.test(w));
fs.writeFileSync(path.join(__dirname, 'angielskie.txt'), ang.join('\n') + '\n', 'utf8');
console.log(`znane: ${znane.size} (SJP ${sjp}), słownik kandydatów: ${slownik.length}`);

# Autokorekta PL

Autokorekta po polsku dla Windows, działająca jak w telefonie: we wszystkich programach, w tle, bez wysyłania czegokolwiek do internetu.

Wbudowana autokorekta Windows nie obsługuje polskiego na zwykłej klawiaturze, więc ten mały program robi to sam.

## Co poprawia

- **Brakujące polskie znaki**: `dziekuje` → `dziękuję`, `juz` → `już`, `zle` → `źle` (ok. 300 tys. form słów).
- **Literówki**: `czasme` → `czasem`, `zawsz` → `zawsze`, `porpawnei` → `poprawnie`.
- **Typowe błędy**: `poprostu` → `po prostu`, `napewno` → `na pewno`, `wogóle` → `w ogóle`, `kturzy` → `którzy` (lista w `wlasne.txt`, możesz dopisywać swoje).

- **Wielka litera na początku zdania**: po kropce, `!`, `?`, w nowej linii i na początku pustego pola (`no to` → `No to`).
- **Interpunkcja**: dwie spacje zamieniają się w `. `, spacja przed `,` `!` `?` znika.
- **Przecinki przed spójnikami** (`że`, `który`, `bo`…): domyślnie wyłączone, włączysz w menu ikony.

Poprawka pojawia się po spacji, Enterze albo znaku interpunkcyjnym. Poprawione słowo na chwilę się rozmywa, żebyś zauważył zmianę.

## Czego nie rusza

- Słów angielskich (`minute`, `make`, `user`) i ich polskiej odmiany (`usera`, `commitów`).
- Haseł: pól hasła w ogóle nie poprawia, a po wpisaniu `@` (np. maila przy logowaniu) wyłącza się do Entera.
- Adresów i plików (`zolty.pl`, `zdjecie.jpg`), słów z cyframi, `_`, `@`, `-`, skrótów pisanych wielkimi literami (`SA`, `PKO`).
- Paska adresu przeglądarki.
- Programów z listy `wyjatki.txt`: domyślnie terminale, VS Code, menedżery haseł, Notatnik (ma własną autokorektę).

## Cofanie i uczenie się

- **Backspace zaraz po poprawce** przywraca to, co napisałeś.
- Jeśli cofniesz poprawkę tego samego słowa i zostawisz je bez zmian **dwa razy**, program zapamięta je w `nauczone.txt` i więcej go nie ruszy.
- Słowo, którego program ma nigdy nie zmieniać, dopisz do `wlasne.txt` jako `słowo<TAB>słowo`.

## Instalacja

1. Pobierz `AutokorektaPL.zip` z zakładki [Releases](../../releases) i rozpakuj do dowolnego folderu.
2. Uruchom `Autokorekta.exe`. Przy zegarze pojawi się niebieska ikona „ą”.
   Windows może ostrzec, że program jest nieznany (nie jest podpisany certyfikatem): kliknij „Więcej informacji” → „Uruchom mimo to”.
3. Żeby startował z Windows: naciśnij `Win+R`, wpisz `shell:startup` i wrzuć tam skrót do `Autokorekta.exe`.

Kliknięcie ikony włącza i wyłącza autokorektę. Prawy przycisk otwiera menu: animacja, wielkie litery, interpunkcja, przecinki, wyjątki, nauczone słowa, ponowne wczytanie list.

Wymagania: Windows 10 lub 11 z .NET Framework 4.x (jest w systemie). Zakłada polski układ klawiatury „Polski (programisty)”.

## Prywatność

Program nie łączy się z internetem i nie zapisuje tego, co piszesz. Jedyne, co trafia na dysk, to słowa, których poprawkę cofnąłeś (`cofniete.txt`, `nauczone.txt`), żeby się ich nauczyć. Oba pliki leżą obok programu i możesz je w każdej chwili skasować.

## Budowanie ze źródeł

Potrzebne: Node.js (do wygenerowania słowników) i Windows (kompilator `csc` z .NET Framework jest w systemie).

1. Pobierz dane do folderu `dane/`:
   - słownik odmian SJP.PL: <https://sjp.pl/sl/odmiany/> → rozpakuj do `dane/sjp/` (plik `odm.txt`),
   - listy częstości słów: [`pl_full.txt`](https://github.com/hermitdave/FrequencyWords/blob/master/content/2018/pl/pl_full.txt) i [`en_50k.txt`](https://github.com/hermitdave/FrequencyWords/blob/master/content/2018/en/en_50k.txt) → do `dane/`.
2. `node generuj.js` tworzy `zamiany.txt` (brakujące polskie znaki).
3. `node generuj-slownik.js` tworzy `slownik.txt`, `znane.bin` i `angielskie.txt` (literówki, znane słowa, angielskie słowa do odmiany).
4. `kompiluj.cmd` tworzy `Autokorekta.exe`.

## Licencje

- Kod programu: [MIT](LICENSE).
- Słowniki (`zamiany.txt`, `slownik.txt`, `znane.bin`, `angielskie.txt`) są wygenerowane z danych:
  - [Słownik SJP.PL](https://sjp.pl), wersja „odmiany słów” (CC BY 4.0, a także GPL 2, LGPL 2.1, Apache 2.0),
  - [FrequencyWords](https://github.com/hermitdave/FrequencyWords) autorstwa Hermit Dave, na podstawie napisów z OpenSubtitles (CC BY-SA 4.0),

  dlatego są udostępniane na licencji [CC BY-SA 4.0](LICENSE-DANE.md).

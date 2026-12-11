// Autokorekta polskich znaków dla Windows (jak w telefonie).
// Po spacji/Enterze/interpunkcji zamienia np. „dziekuje” na „dziękuję” według zamiany.txt.
// Backspace zaraz po poprawce cofa ją (i tego słowa nie poprawia, dopóki nie wpiszesz innego).
// Kompilacja: kompiluj.cmd   (csc z .NET Framework 4, C# 5)
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

static class Autokorekta
{
    // ---------- WinAPI ----------
    const int WH_KEYBOARD_LL = 13, WH_MOUSE_LL = 14;
    const int WM_KEYDOWN = 0x100, WM_SYSKEYDOWN = 0x104;
    const int WM_LBUTTONDOWN = 0x201, WM_RBUTTONDOWN = 0x204, WM_MBUTTONDOWN = 0x207;
    const uint LLKHF_INJECTED = 0x10;
    const uint INPUT_KEYBOARD = 1, KEYEVENTF_KEYUP = 2, KEYEVENTF_UNICODE = 4;

    [StructLayout(LayoutKind.Sequential)]
    struct KBDLLHOOKSTRUCT { public uint vkCode, scanCode, flags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Sequential)]
    struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Sequential)]
    struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Explicit)]
    struct InputUnion { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }
    [StructLayout(LayoutKind.Sequential)]
    struct INPUT { public uint type; public InputUnion u; }

    delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] static extern IntPtr SetWindowsHookEx(int id, HookProc fn, IntPtr mod, uint thread);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr h, int code, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr h);
    [DllImport("user32.dll")] static extern short GetKeyState(int vk);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
    [DllImport("user32.dll")] static extern uint SendInput(uint n, INPUT[] inputs, int size);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("kernel32.dll")] static extern IntPtr GetModuleHandle(string name);
    [StructLayout(LayoutKind.Sequential)] struct LASTINPUTINFO { public uint cbSize, dwTime; }
    [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LASTINPUTINFO li);
    static volatile int ostatniHak;

    // ---------- stan ----------
    static Dictionary<string, string> zamiany = new Dictionary<string, string>();
    static HashSet<string> wyjatki = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    static HashSet<string> nauczone = new HashSet<string>();   // słowa, których poprawkę cofnięto: nie poprawiamy ich więcej
    static string plikNauczone;
    static StringBuilder slowo = new StringBuilder();
    static bool wlaczone = true;
    static string ostatniOryginal, ostatniaPoprawka; // do cofania
    static string pominJednorazowo;                                                  // słowo cofnięte backspace'em
    static HookProc kbProc, mouseProc; static IntPtr kbHook, mouseHook;
    static NotifyIcon ikona;
    static readonly IntPtr ZNACZNIK = (IntPtr)0x41C0;   // dwExtraInfo naszych zdarzeń
    static bool trybTestu;                              // --test: obsługuj też obce zdarzenia wstrzyknięte

    // Układ „polski (programisty)”: AltGr + litera
    static readonly Dictionary<char, char> ALTGR = new Dictionary<char, char> {
        {'a','ą'},{'c','ć'},{'e','ę'},{'l','ł'},{'n','ń'},{'o','ó'},{'s','ś'},{'x','ź'},{'z','ż'} };

    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr v);
    [STAThread]
    static void Main(string[] args)
    {
        // współrzędne kursora i zdjęcia w prawdziwych pikselach, także przy monitorach o różnym skalowaniu
        try { if (!SetProcessDpiAwarenessContext((IntPtr)(-4))) SetProcessDPIAware(); } catch { try { SetProcessDPIAware(); } catch { } }
        Application.ThreadException += delegate (object s, System.Threading.ThreadExceptionEventArgs e) { Log("wyjatek: " + e.Exception.Message); };
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        // sprzątanie pamięci bez długich przestojów (długa pauza = Windows odłącza hak klawiatury)
        try { System.Runtime.GCSettings.LatencyMode = System.Runtime.GCLatencyMode.SustainedLowLatency; } catch { }
        bool nowy; var mutex = new System.Threading.Mutex(true, "AutokorektaPL", out nowy);
        if (!nowy) { MessageBox.Show("Autokorekta już działa (ikona przy zegarze).", "Autokorekta"); return; }

        trybTestu = Array.IndexOf(args, "--test") >= 0;
        string dir = AppDomain.CurrentDomain.BaseDirectory;
        katalog = dir;
        plikNauczone = Path.Combine(dir, "nauczone.txt");
        WczytajListy();
        string pang = Path.Combine(dir, "angielskie.txt");
        if (File.Exists(pang)) foreach (var l in File.ReadLines(pang, Encoding.UTF8)) { var s = l.Trim(); if (s.Length >= 4) ANGIELSKIE.Add(s); }
        var bajty = File.ReadAllBytes(Path.Combine(dir, "znane.bin"));
        znane = new ulong[bajty.Length / 8]; Buffer.BlockCopy(bajty, 0, znane, 0, bajty.Length); Array.Sort(znane);
        foreach (var line in File.ReadLines(Path.Combine(dir, "slownik.txt"), Encoding.UTF8))
        {
            int t = line.IndexOf('\t');
            if (t > 0) slownik[line.Substring(0, t)] = int.Parse(line.Substring(t + 1));
        }
        string wyj = Path.Combine(dir, "wyjatki.txt");

        var menu = new ContextMenuStrip();
        var pozycjaWl = new ToolStripMenuItem("Włączona") { Checked = true, CheckOnClick = true };
        pozycjaWl.CheckedChanged += delegate { wlaczone = pozycjaWl.Checked; slowo.Clear(); UstawIkone(); };
        menu.Items.Add(pozycjaWl);
        WczytajUstawienia();
        var pozycjaAnim = new ToolStripMenuItem("Animacja przy poprawce") { Checked = animacja, CheckOnClick = true };
        pozycjaAnim.CheckedChanged += delegate { animacja = pozycjaAnim.Checked; ZapiszUstawienia(); };
        menu.Items.Add(pozycjaAnim);
        var pozycjaWielkie = new ToolStripMenuItem("Wielka litera na początku zdania") { Checked = wielkieLitery, CheckOnClick = true };
        pozycjaWielkie.CheckedChanged += delegate { wielkieLitery = pozycjaWielkie.Checked; ZapiszUstawienia(); };
        menu.Items.Add(pozycjaWielkie);
        var pozycjaInter = new ToolStripMenuItem("Podwójna spacja = kropka, spacje przed , ! ?") { Checked = interpunkcja, CheckOnClick = true };
        pozycjaInter.CheckedChanged += delegate { interpunkcja = pozycjaInter.Checked; ZapiszUstawienia(); };
        menu.Items.Add(pozycjaInter);
        var pozycjaPrzec = new ToolStripMenuItem("Przecinki przed „że”, „który”, „bo”…") { Checked = przecinki, CheckOnClick = true };
        pozycjaPrzec.CheckedChanged += delegate { przecinki = pozycjaPrzec.Checked; ZapiszUstawienia(); };
        menu.Items.Add(pozycjaPrzec);
        menu.Items.Add("Edytuj wyjątki (programy)", null, delegate {
            if (!File.Exists(wyj)) File.WriteAllText(wyj, "# Nazwy programów, w których autokorekta ma nie działać, po jednej w linii\r\n", Encoding.UTF8);
            Process.Start("notepad.exe", "\"" + wyj + "\"");
        });
        menu.Items.Add("Nauczone słowa (cofnięte poprawki)", null, delegate {
            if (!File.Exists(plikNauczone)) File.WriteAllText(plikNauczone, "", Encoding.UTF8);
            Process.Start("notepad.exe", "\"" + plikNauczone + "\"");
        });
        menu.Items.Add("Wczytaj listy ponownie", null, delegate { WczytajListy(); UstawIkone(); });
        menu.Items.Add("Zamknij", null, delegate { Application.Exit(); });

        ikona = new NotifyIcon { ContextMenuStrip = menu, Visible = true };
        ikona.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) pozycjaWl.Checked = !pozycjaWl.Checked; };
        UstawIkone();

        watek = new Control(); watek.CreateControl(); var _h = watek.Handle;
        dymek = new Dymek(); var _d = dymek.Handle;
        nakladka = new Nakladka(); var _n = nakladka.Handle;
        kbProc = KeyboardHook; mouseProc = MouseHook;
        IntPtr mod = GetModuleHandle(null);
        kbHook = SetWindowsHookEx(WH_KEYBOARD_LL, kbProc, mod, 0);
        mouseHook = SetWindowsHookEx(WH_MOUSE_LL, mouseProc, mod, 0);
        ostatniHak = Environment.TickCount;
        // Strażnik: Windows po cichu odłącza hak, gdy program raz odpowie za wolno (np. sprzątanie pamięci).
        // Co 2 s: jeśli było wejście z klawiatury/myszy, którego hak nie widział – zakładamy go od nowa.
        var straznik = new System.Windows.Forms.Timer { Interval = 2000 };
        straznik.Tick += delegate {
            var li = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf(typeof(LASTINPUTINFO)) };
            if (!GetLastInputInfo(ref li)) return;
            if (unchecked((int)li.dwTime - ostatniHak) > 1500)
            {
                UnhookWindowsHookEx(kbHook); UnhookWindowsHookEx(mouseHook);
                kbHook = SetWindowsHookEx(WH_KEYBOARD_LL, kbProc, mod, 0);
                mouseHook = SetWindowsHookEx(WH_MOUSE_LL, mouseProc, mod, 0);
                ostatniHak = Environment.TickCount; Reset();
                try { File.AppendAllText(Path.Combine(katalog, "hak.log"), DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " hak podlaczony ponownie\r\n"); } catch { }
            }
        };
        straznik.Start();

        int isp = Array.IndexOf(args, "--sprawdz");   // diagnostyka: co program zrobi z podanymi słowami (wynik w sprawdz.txt)
        if (isp >= 0)
        {
            var sb = new StringBuilder();
            for (int i = isp + 1; i < args.Length; i++)
            {
                string w = args[i], lw = w.ToLowerInvariant(), z;
                bool og = zamiany.TryGetValue(lw, out z);
                sb.AppendLine(w + ": zamiana=" + (og ? z : "-") + " znane=" + Znane(lw) + " literowka=" + (Literowka(w) ?? "-"));
            }
            File.WriteAllText(Path.Combine(dir, "sprawdz.txt"), sb.ToString(), new UTF8Encoding(false));
            return;
        }
        int ip = Array.IndexOf(args, "--podglad");
        if (ip >= 0 && ip + 1 < args.Length) { Dymek.Podglad(args[ip + 1]); return; }
        if (Array.IndexOf(args, "--demo") >= 0)   // podgląd dymka do zrzutów: stoi 5 s w punkcie (300,300)
        {
            Dymek.TRZYMAJ = 5000;
            var tt = new System.Windows.Forms.Timer { Interval = 300 };
            tt.Tick += delegate { tt.Stop(); dymek.Pokaz("dziekuje", "dziękuję", new Point(300, 300)); };
            tt.Start();
        }
        Application.Run();
        UnhookWindowsHookEx(kbHook); UnhookWindowsHookEx(mouseHook);
        ikona.Visible = false;
        GC.KeepAlive(mutex);
    }

    static void UstawIkone()
    {
        var bmp = new Bitmap(16, 16);
        using (var g = Graphics.FromImage(bmp))
        {
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            g.Clear(Color.Transparent);
            using (var b = new SolidBrush(wlaczone ? Color.FromArgb(0, 120, 212) : Color.Gray))
                g.FillEllipse(b, 0, 0, 15, 15);
            using (var f = new Font("Segoe UI", 8f, FontStyle.Bold))
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                g.DrawString("ą", f, Brushes.White, new RectangleF(0, -1, 16, 16), sf);
        }
        var stara = ikona.Icon;
        ikona.Icon = Icon.FromHandle(bmp.GetHicon());
        ikona.Text = "Autokorekta PL: " + (wlaczone ? "włączona" : "wyłączona") + " (" + zamiany.Count.ToString("N0") + " słów)";
        if (stara != null) stara.Dispose();
    }

    static IntPtr MouseHook(int code, IntPtr wParam, IntPtr lParam)
    {
        ostatniHak = Environment.TickCount;
        int m = wParam.ToInt32();
        if (code >= 0 && (m == WM_LBUTTONDOWN || m == WM_RBUTTONDOWN || m == WM_MBUTTONDOWN)) Reset();
        return CallNextHookEx(mouseHook, code, wParam, lParam);
    }

    static void Reset() { slowo.Clear(); ostatniOryginal = null; brudne = false; kropka = null; poczatekZdania = false; poprzednie = null; spacjaPoSlowie = false; koniecCzeka = false; przedKropka = null; }

    // ---------- interpunkcja i wielkie litery ----------
    static bool wielkieLitery = true, interpunkcja = true, przecinki = false;   // przełączniki z menu (ustawienia.txt)
    static bool poczatekZdania, koniecCzeka, spacjaPoSlowie, autoDuza;
    static string przedKropka, poprzednie;
    static Stopwatch spacjaKiedy = new Stopwatch();
    // po tych skrótach z kropką zdanie się nie kończy
    static readonly HashSet<string> SKROTY = new HashSet<string> { "np", "itd", "itp", "tzn", "tj", "tzw", "ul", "al", "pl", "dr", "mgr", "inż", "inz", "prof", "hab", "godz", "min", "sek", "tel", "nr", "str", "ok", "wg", "zob", "por", "tys", "mln", "mld", "zł", "zl", "gr", "ds", "im", "św", "sw", "ks", "os", "ust", "art", "pkt", "lit", "poz", "sp", "zoo", "oo", "in", "cd", "cdn", "br", "jw", "pt", "ww", "kpt", "płk", "plk", "gen", "bm", "pw", "red", "tłum", "wyd", "woj", "pow", "gm", "mies", "tyg", "pon", "wt", "śr", "czw", "pn", "sob", "ndz", "kol", "ob", "sz", "wsp", "jr", "sr", "dot", "zw", "ang", "łac", "niem", "fr", "ros", "etc", "vs", "ps", "nt", "przyp", "rys", "tab", "ryc", "zał", "zal", "jun", "sen" };
    // przed nimi zwykle stoi przecinek (gdy łączą zdania)
    static readonly HashSet<string> SPOJNIKI = new HashSet<string> { "że", "żeby", "żebym", "żebyś", "żebyśmy", "żebyście", "aby", "abym", "abyś", "abyśmy", "abyście", "bo", "ale", "lecz", "gdy", "kiedy", "jeśli", "jeżeli", "ponieważ", "gdyż", "zanim", "gdzie", "dlatego",
        "który", "która", "które", "którego", "której", "któremu", "którym", "którą", "których", "którymi", "którzy" };
    // po tych słowach przecinka przed spójnikiem nie stawiamy („mimo że”, „chyba że”, „od kiedy”, „w którym”)
    static readonly HashSet<string> BEZ_PRZECINKA_PO = new HashSet<string> { "mimo", "chyba", "dlatego", "tak", "zwłaszcza", "szczególnie", "właśnie", "podczas", "wtedy", "teraz", "tylko", "jeszcze", "nawet", "dopiero", "zaraz", "potem", "a", "i", "oraz", "lub", "albo", "ani", "czy", "niż", "no", "to",
        "od", "do", "na", "z", "ze", "w", "we", "za", "po", "przez", "dla", "o", "u", "przy", "nad", "pod", "przed", "bez", "aż", "co", "jak", "nie" };
    // początek zdania, którego program sam nie widział (puste pole, kliknięcie za kropką): wielka litera na końcu słowa
    static bool DoDuzej(string w)
    {
        return wielkieLitery && !autoDuza && w.Length > 0 && char.IsLower(w[0]) && !wyjatekSlowa && !Logowanie() && KontekstGotowy(slowoNr) == 1;
    }
    static bool JestSpojnikiem(string lw)
    {
        string x;
        return SPOJNIKI.Contains(lw) || (zamiany.TryGetValue(lw, out x) && SPOJNIKI.Contains(x.ToLowerInvariant()));
    }

    // „Brudne” słowo: była w nim cyfra, _, @, strzałka itp. (hasła, loginy, kod, adresy) – nie poprawiamy go do końca słowa.
    static bool brudne;
    // Słowo zakończone kropką: poprawiamy je dopiero, gdy po kropce przyjdzie spacja/Enter („zolty.pl”, „zdjecie.jpg” zostają).
    static string kropka;
    static string ostatniSufiks = ""; static IntPtr ostatnieOkno; static Stopwatch ostatniaKiedy = new Stopwatch();
    // Tryb logowania: po wpisaniu „@” (mail/login) nic nie poprawiamy do Entera (najdłużej 2 min) – zwykle zaraz potem jest hasło.
    static Stopwatch logowanie = new Stopwatch();
    static bool Logowanie() { if (logowanie.IsRunning && logowanie.ElapsedMilliseconds > 45000) logowanie.Reset(); return logowanie.IsRunning; }

    static bool Wcisniety(int vk) { return (GetAsyncKeyState(vk) & 0x8000) != 0; }

    static IntPtr KeyboardHook(int code, IntPtr wParam, IntPtr lParam)
    {
        ostatniHak = Environment.TickCount;
        if (code < 0) return CallNextHookEx(kbHook, code, wParam, lParam);
        var k = (KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(KBDLLHOOKSTRUCT));
        int msg = wParam.ToInt32();
        bool wstrz = (k.flags & LLKHF_INJECTED) != 0;
        bool up = msg != WM_KEYDOWN && msg != WM_SYSKEYDOWN;
        if (wstrz && k.extra == ZNACZNIK) return CallNextHookEx(kbHook, code, wParam, lParam);   // nasze własne zdarzenia
        if (wstrz && !trybTestu)
        {
            // obce wstrzyknięte (ekspander tekstu, KDE Connect): treści nie znamy, więc bieżącego słowa nie poprawiamy
            if (!up && kolejka == null) { Reset(); brudne = true; }
            return CallNextHookEx(kbHook, code, wParam, lParam);
        }

        // Poprawka czeka na wysłanie: klawisze wpisane w tym czasie zatrzymujemy i dokładamy za nią, żeby jej nie wyprzedziły.
        if (kolejka != null)
        {
            if (kolejkaOd.ElapsedMilliseconds > 2000) { kolejka = null; Reset(); }   // bezpiecznik po stronie haka: nigdy nie blokujemy klawiatury
            else
            {
                kolejka.Add(Klawisz((ushort)k.vkCode, (ushort)k.scanCode, (up ? KEYEVENTF_KEYUP : 0) | (k.flags & 1)));
                if (!up) zaleglosci = true;
                return (IntPtr)1;
            }
        }
        if (up || !wlaczone)
            return CallNextHookEx(kbHook, code, wParam, lParam);

        try { if (Obsluz(k)) return (IntPtr)1; }
        catch { Reset(); }
        return CallNextHookEx(kbHook, code, wParam, lParam);
    }

    // true = zjedz klawisz (wysłaliśmy własne zdarzenia)
    static bool Obsluz(KBDLLHOOKSTRUCT k)
    {
        int vk = (int)k.vkCode;
        if (vk == 0x10 || vk == 0xA0 || vk == 0xA1 || vk == 0x14) return false;   // Shift, CapsLock: nic nie zmienia
        if (vk == 0x11 || vk == 0xA2 || vk == 0xA3 || vk == 0x12 || vk == 0xA4 || vk == 0xA5) return false; // Ctrl/Alt same w sobie

        bool ctrl = Wcisniety(0x11), alt = Wcisniety(0x12), altGr = Wcisniety(0xA5) || (ctrl && alt);
        bool shift = Wcisniety(0x10), caps = (GetKeyState(0x14) & 1) != 0;

        // Backspace
        if (vk == 0x08)
        {
            kropka = null;
            if (ctrl) { Reset(); return false; }
            if (ostatniOryginal != null && GetForegroundWindow() == ostatnieOkno && ostatniaKiedy.ElapsedMilliseconds < 10000)   // cofnij ostatnią poprawkę (to samo okno, do 10 s)
            {
                string orig = ostatniOryginal, popr = ostatniaPoprawka, suf = ostatniSufiks;
                ostatniOryginal = null;
                var lista = new List<INPUT>();
                Podmien(lista, popr + suf, orig + suf, 1);   // +1: spacja/znak po poprawce
                Wyslij(delegate { return lista; }, null, true, null);
                slowo.Clear();   // spacja po słowie już stoi: następne litery to nowe słowo
                Naucz(orig.ToLowerInvariant());   // cofnięcie liczy się od razu (wcześniej tylko po drugiej spacji, więc prawie nigdy)
                return true;
            }
            ostatniOryginal = null; poprzednie = null; spacjaPoSlowie = false; koniecCzeka = false; przedKropka = null;
            if (slowo.Length > 0) slowo.Length--; else { brudne = true; poczatekZdania = false; }   // kasujesz poprzednie słowo: nie znamy jego początku
            return false;
        }

        // Litery
        if (vk >= 0x41 && vk <= 0x5A && !(ctrl && !altGr) && !(alt && !altGr))
        {
            char c = (char)('a' + (vk - 0x41));
            if (altGr) { char p; if (!ALTGR.TryGetValue(c, out p)) { Reset(); brudne = true; return false; } c = p; }
            if (shift ^ caps) c = char.ToUpperInvariant(c);
            if (kropka != null) { kropka = null; brudne = true; }   // litera zaraz po kropce: adres/plik („zolty.pl”)
            przedKropka = null; koniecCzeka = false; spacjaPoSlowie = false;
            bool duza = false;
            if (slowo.Length == 0)
            {
                SprawdzHasloWTle(c);                     // pierwsza litera: w tle hasło + czy to początek zdania
                wyjatekSlowa = WyjatekAktywny();
                autoDuza = false;
                // początek zdania (po „. ”, „! ”, „? ”, Enterze): pierwsza litera wielka
                if (poczatekZdania && wielkieLitery && char.IsLower(c) && !brudne && !wyjatekSlowa && !Logowanie())
                { c = char.ToUpperInvariant(c); duza = true; autoDuza = true; }
            }
            poczatekZdania = false;
            slowo.Append(c);
            if (animacja && slowo.Length >= 2 && !brudne && !wyjatekSlowa && !Logowanie()) ZrzutWTle(slowo.Length);
            ostatniOryginal = null;
            if (slowo.Length > 40) { slowo.Clear(); brudne = true; }
            if (duza) { var l = new List<INPUT>(); DodajZnak(l, c); Wyslij(delegate { return l; }, l, true, null); return true; }
            return false;
        }

        // Koniec słowa
        if (CzyTerminator(vk, shift) && !ctrl && !alt)
        {
            ostatniOryginal = null;
            string czeka = kropka; kropka = null;
            string przedK = przedKropka; przedKropka = null;
            bool byloKoniec = koniecCzeka; koniecCzeka = false;
            bool poSpacji = spacjaPoSlowie && slowo.Length == 0;
            bool podwojna = poSpacji && vk == 0x20 && spacjaKiedy.ElapsedMilliseconds < 450;
            spacjaPoSlowie = false;
            if (Logowanie()) { if (vk == 0x0D) logowanie.Reset(); slowo.Clear(); brudne = false; poczatekZdania = false; poprzednie = null; return false; }

            // podwójna spacja po słowie → „. ” (jak w telefonie)
            if (podwojna && interpunkcja && !wyjatekSlowa)
            {
                poprzednie = null; poczatekZdania = true;
                var l = new List<INPUT>(); DodajVk(l, 0x08); DodajZnak(l, '.'); DodajZnak(l, ' ');
                Wyslij(delegate { return l; }, l, true, null);
                return true;
            }
            // spacja przed przecinkiem, ! albo ? → przyklej znak do słowa („tak ,” → „tak,”)
            char zn = (vk == 0xBC && !shift) ? ',' : (shift && vk == 0x31) ? '!' : (shift && vk == 0xBF) ? '?' : '\0';
            if (zn != '\0' && poSpacji && interpunkcja && !wyjatekSlowa)
            {
                poprzednie = null; koniecCzeka = zn != ',';
                var l = new List<INPUT>(); DodajVk(l, 0x08); DodajZnak(l, zn);
                Wyslij(delegate { return l; }, l, true, null);
                return true;
            }

            // czy po tym klawiszu zaczyna się nowe zdanie
            if (vk == 0x0D) poczatekZdania = true;
            else if (vk == 0x20 && przedK != null) poczatekZdania = przedK.Length >= 2 && !SKROTY.Contains(przedK.ToLowerInvariant());
            else if (vk == 0x20 && byloKoniec) poczatekZdania = true;
            else if (vk != 0x20) poczatekZdania = false;
            if (shift && (vk == 0x31 || vk == 0xBF)) koniecCzeka = true;   // „!” „?”: koniec zdania, jeśli dalej spacja

            if (czeka != null && (vk == 0x20 || vk == 0x0D))           // „slowo.” + spacja/Enter: dopiero teraz poprawiamy
            { poprzednie = null; return Popraw(k, vk, czeka, ".", false, autoDuza, DoDuzej(czeka)); }
            if (brudne) { brudne = false; slowo.Clear(); poprzednie = null; return false; }
            if (vk == 0xBE && !shift)                                  // kropka: czekamy, co będzie dalej
            {
                przedKropka = slowo.ToString();
                if (slowo.Length >= 2) kropka = slowo.ToString();
                slowo.Clear(); poprzednie = null;
                return false;
            }
            string w = slowo.ToString(); slowo.Clear();
            string lw = w.ToLowerInvariant();
            // przecinek przed spójnikiem: „wiem że” → „wiem, że” (tylko gdy słowa szły po sobie ze spacją)
            bool przec = przecinki && vk == 0x20 && w.Length > 0 && poprzednie != null
                         && !BEZ_PRZECINKA_PO.Contains(poprzednie) && !JestSpojnikiem(poprzednie) && JestSpojnikiem(lw) && !wyjatekSlowa;
            poprzednie = (vk == 0x20 && w.Length > 0) ? lw : null;
            if (vk == 0x20 && w.Length > 0) { spacjaPoSlowie = true; spacjaKiedy.Restart(); }
            return Popraw(k, vk, w, "", przec, autoDuza, DoDuzej(w));
        }

        poczatekZdania = false; poprzednie = null; spacjaPoSlowie = false; koniecCzeka = false; przedKropka = null;
        if (CzyTerminator(vk, shift)) { slowo.Clear(); ostatniOryginal = null; kropka = null; brudne = false; return false; }   // np. spacja z jeszcze trzymanym AltGr
        if (vk == 0x32 && shift && !ctrl && !alt) logowanie.Restart();   // „@”
        // Cyfry, _, @, -, strzałki, skróty…: słowo niepewne, nie poprawiamy go
        slowo.Clear(); ostatniOryginal = null; kropka = null; brudne = true;
        return false;
    }

    static bool CzyTerminator(int vk, bool shift)
    {
        if (vk == 0x20 || vk == 0x0D || vk == 0x09) return true;          // spacja, Enter, Tab
        if (vk == 0xBC || vk == 0xBE) return true;                         // , .  (oraz < > z Shiftem)
        if (vk == 0xBA) return true;                                       // ; :
        if (shift && (vk == 0x31 || vk == 0x39 || vk == 0x30 || vk == 0xBF)) return true;   // ! ( ) ?
        return false;                                                      // „/” i „'” NIE: ścieżki, adresy, „don't”
    }

    static bool Popraw(KBDLLHOOKSTRUCT k, int vk, string orig, string sufiks, bool przecinek = false, bool autoD = false, bool doDuzej = false)
    {
        if (orig.Length < 2) return false;
        string lower = orig.ToLowerInvariant();
        if (lower == pominJednorazowo) { pominJednorazowo = null; Naucz(lower); return false; }   // cofnięte i zostawione tak samo: to świadome słowo
        pominJednorazowo = null;
        if (nauczone.Contains(lower)) return false;
        if (orig.Length <= 3 && orig == orig.ToUpperInvariant() && orig != lower) return false;   // skróty: „SA”, „PKO”
        string pop;
        bool ogonki = zamiany.TryGetValue(lower, out pop);
        // Literówki: tylko słowa pisane małymi literami, od 4 liter, nieznane w SJP ani po angielsku
        bool cofalneTu = vk != 0x09 && vk != 0x0D;
        // 3 litery: tylko ogonki (patrz Literowka). Przy Enter/Tab żadnych literówek: tam często jest zaznaczona podpowiedź.
        // wielka litera dodana przez nas na początku zdania nie blokuje poprawiania literówek
        bool maleLitery = orig == lower || (autoD && orig.Substring(1) == lower.Substring(1));
        bool literowka = !ogonki && cofalneTu && orig.Length >= 3 && maleLitery && !Znane(lower);
        if (!ogonki && !literowka && !przecinek && !doDuzej) return false;
        if (WyjatekAktywny()) return false;

        string o = orig, z = pop, suf = sufiks;
        bool cofalne = vk != 0x09 && vk != 0x0D;   // po Tab/Enter fokus mógł przejść dalej: nie cofamy
        IntPtr okno = GetForegroundWindow();
        ushort tvk = (ushort)vk, tsc = (ushort)k.scanCode; uint ext = k.flags & 1;
        var koniec = new List<INPUT>();
        // oddaj zjedzony klawisz końca słowa (Shift nadal trzymany fizycznie, więc „!” zostanie „!”)
        koniec.Add(Klawisz(tvk, tsc, ext));
        koniec.Add(Klawisz(tvk, tsc, KEYEVENTF_KEYUP | ext));
        string[] wynik = new string[1];
        Zrzut[] zdj = new Zrzut[1];
        int idKlawisza = klawiszNr;
        int nr = slowoNr;
        Wyslij(delegate {
            if (CzyHaslo(nr)) return new List<INPUT>(koniec);   // kursor w polu hasła: nic nie zmieniamy
            string p = ogonki ? z : literowka ? Literowka(o) : null;
            var lista = new List<INPUT>();
            if (przecinek)
            {
                // „wiem ze” → „wiem, że”: kasujemy słowo i spację przed nim, wpisujemy „, ” + słowo (bez cofania)
                string fin = (p != null && p != o) ? Wielkosc(o, p) : o;
                if (SPOJNIKI.Contains(fin.ToLowerInvariant()))
                {
                    for (int i = 0; i < o.Length + 1; i++) DodajVk(lista, 0x08);
                    DodajZnak(lista, ','); DodajZnak(lista, ' ');
                    foreach (char ch in fin) DodajZnak(lista, ch);
                    lista.AddRange(koniec);
                    return lista;
                }
            }
            if (doDuzej) { string baza = (p != null && p != o) ? p : o; p = char.ToUpperInvariant(baza[0]) + baza.Substring(1); }
            if (p != null && p != o)
            {
                if (!doDuzej) p = Wielkosc(o, p);
                Podmien(lista, o + suf, p + suf, 0);
                wynik[0] = p;
                if (animacja && cofalne) zdj[0] = WezZrzut(idKlawisza);   // gotowe zdjęcie z pisania (0 ms); brak = bez animacji
                Log("zdjecie " + (zdj[0] != null));
            }
            lista.AddRange(koniec);
            return lista;
        }, koniec, false, delegate {   // zawsze w tle: sprawdzanie pola hasła rozmawia z innym programem
            // stan do cofania ustawiamy dopiero po faktycznym wysłaniu, na wątku okna
            if (wynik[0] != null && cofalne) { ostatniOryginal = o; ostatniaPoprawka = wynik[0]; ostatniSufiks = suf; ostatnieOkno = okno; ostatniaKiedy.Restart(); }
        }, delegate { if (zdj[0] != null) nakladka.Pokaz(zdj[0]); });
        return true;
    }

    static string katalog;
    static string PlikUst() { return Path.Combine(katalog, "ustawienia.txt"); }
    static void WczytajUstawienia()
    {
        try
        {
            if (!File.Exists(PlikUst())) return;
            foreach (var l in File.ReadAllLines(PlikUst()))
            {
                var p = l.Split('='); if (p.Length != 2) continue;
                bool v = p[1].Trim() == "1";
                switch (p[0].Trim()) { case "animacja": animacja = v; break; case "wielkie": wielkieLitery = v; break; case "interpunkcja": interpunkcja = v; break; case "przecinki": przecinki = v; break; }
            }
        }
        catch { }
    }
    static void ZapiszUstawienia()
    {
        try { File.WriteAllText(PlikUst(), "animacja=" + (animacja ? 1 : 0) + "\r\nwielkie=" + (wielkieLitery ? 1 : 0) + "\r\ninterpunkcja=" + (interpunkcja ? 1 : 0) + "\r\nprzecinki=" + (przecinki ? 1 : 0) + "\r\n"); } catch { }
    }
    // zamiany + wlasne + wyjątki + nauczone; wołane na starcie i z menu
    static void WczytajListy()
    {
        var zam = new Dictionary<string, string>();
        foreach (var line in File.ReadLines(Path.Combine(katalog, "zamiany.txt"), Encoding.UTF8))
        {
            int t = line.IndexOf('\t');
            if (t > 0) zam[line.Substring(0, t)] = line.Substring(t + 1);
        }
        string wl = Path.Combine(katalog, "wlasne.txt");   // własne poprawki, mają pierwszeństwo
        if (File.Exists(wl))
            foreach (var line in File.ReadLines(wl, Encoding.UTF8))
            {
                int t = line.IndexOf('\t');
                if (t > 0 && !line.StartsWith("#")) zam[line.Substring(0, t).Trim().ToLowerInvariant()] = line.Substring(t + 1).Trim();
            }
        zamiany = zam;
        string wyj = Path.Combine(katalog, "wyjatki.txt");
        if (!File.Exists(wyj))
            File.WriteAllText(wyj, "# Programy, w których autokorekta nie działa (nazwa procesu, po jednej w linii)\r\nWindowsTerminal\r\ncmd\r\npowershell\r\npwsh\r\nconhost\r\nCode\r\nmstsc\r\nputty\r\nKeePassXC\r\nBitwarden\r\n1Password\r\nvmconnect\r\nVirtualBoxVM\r\nNotepad\r\n", new UTF8Encoding(false));
        var w = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var l in File.ReadAllLines(wyj, Encoding.UTF8))
        { var s = l.Trim(); if (s.Length > 0 && !s.StartsWith("#")) w.Add(s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? s.Substring(0, s.Length - 4) : s); }
        wyjatki = w;
        nazwyProcesow = new Dictionary<uint, string>();   // PID-y wracają do obiegu: odświeżamy przy okazji
        WczytajNauczone();
    }

    static void WczytajNauczone()
    {
        var n = new HashSet<string>();
        if (File.Exists(plikNauczone))
            foreach (var l in File.ReadAllLines(plikNauczone, Encoding.UTF8)) { var s = l.Trim().ToLowerInvariant(); if (s.Length > 0 && !s.StartsWith("#")) n.Add(s); }
        nauczone = n;
        var c = new Dictionary<string, int>();
        if (File.Exists(PlikCofniec()))
            foreach (var l in File.ReadAllLines(PlikCofniec(), Encoding.UTF8)) { var s = l.Trim(); if (s.Length > 0) { int x; c.TryGetValue(s, out x); c[s] = x + 1; } }
        cofniecia = c;
    }

    // Uczymy się dopiero po PROGU cofnięć tego samego słowa (jedno może być przypadkiem).
    const int PROG = 2;
    static Dictionary<string, int> cofniecia = new Dictionary<string, int>();
    static string PlikCofniec() { return Path.Combine(Path.GetDirectoryName(plikNauczone), "cofniete.txt"); }

    static void Naucz(string slowo)
    {
        if (nauczone.Contains(slowo)) return;
        int x; cofniecia.TryGetValue(slowo, out x); cofniecia[slowo] = ++x;
        bool naucz = x >= PROG;
        if (naucz) nauczone.Add(slowo);
        string pc = PlikCofniec(), pn = plikNauczone;
        System.Threading.ThreadPool.QueueUserWorkItem(delegate {
            try { File.AppendAllText(pc, slowo + "\r\n", new UTF8Encoding(false)); } catch { }
            if (naucz) try { File.AppendAllText(pn, slowo + "\r\n", new UTF8Encoding(false)); } catch { }
        });
    }

    static string Wielkosc(string orig, string pop)
    {
        if (orig.Length > 1 && orig == orig.ToUpperInvariant()) return pop.ToUpperInvariant();
        if (char.IsUpper(orig[0])) return char.ToUpperInvariant(pop[0]) + pop.Substring(1);
        return pop;
    }

    // ---------- literówki ----------
    static ulong[] znane = new ulong[0];
    static HashSet<string> ANGIELSKIE = new HashSet<string>();   // angielskie.txt: do odmiany „usera”, „commitów”
    static Dictionary<string, int> slownik = new Dictionary<string, int>();
    const string ALFABET = "aąbcćdeęfghijklłmnńoóprsśtuwyzźżqvx";
    static readonly string[] RZEDY = { "qwertyuiop", "asdfghjkl", "zxcvbnm" };
    static readonly double[] PRZESUN = { 0, 0.25, 0.75 };

    static ulong Hash(string w)   // identyczny jak hash() w generuj-slownik.js
    {
        uint h1 = 2166136261, h2 = 5381;
        foreach (char c in w) { unchecked { h1 = (h1 ^ c) * 16777619; h2 = h2 * 33 + c; } }
        return ((ulong)h1 << 32) | h2;
    }
    static bool Znane(string w)
    {
        if (slownik.ContainsKey(w) || Array.BinarySearch(znane, Hash(w)) >= 0) return true;
        // Odmiana słów spoza słownika, głównie angielskich: „usera”, „userze”, „commitów”, „deployować”
        foreach (var k in KONCOWKI)
            if (w.Length - k.Length >= 3 && w.EndsWith(k, StringComparison.Ordinal))
            {
                string rdzen = w.Substring(0, w.Length - k.Length);
                if (rdzen.Length >= 4 && ANGIELSKIE.Contains(rdzen)) return true;   // „userze” → „user” (ale nie „raize” = „rai” + „ze”)
            }
        return false;
    }
    static readonly string[] KONCOWKI = { "a", "u", "y", "i", "e", "em", "ie", "ze", "zy", "owi", "ów", "om", "ami", "ach",
        "ka", "ki", "ek", "owy", "owa", "owe", "owych", "owym", "ować", "uje", "ujesz", "ujemy", "ujecie", "ują", "ował", "owała", "owali", "owany", "owana", "owane",
        "nąć", "nął", "nęła", "nięty", "ny", "na", "ne", "em", "ach" };

    static char Baza(char c)
    {
        switch (c) { case 'ą': return 'a'; case 'ć': return 'c'; case 'ę': return 'e'; case 'ł': return 'l'; case 'ń': return 'n';
                     case 'ó': return 'o'; case 'ś': return 's'; case 'ź': return 'z'; case 'ż': return 'z'; default: return c; }
    }
    static string BezOgonkow(string s) { var b = new StringBuilder(s.Length); foreach (char c in s) b.Append(Baza(c)); return b.ToString(); }
    static bool Sasiad(char a, char b)
    {
        a = Baza(a); b = Baza(b);
        int ra = -1, ca = 0, rb = -1, cb = 0;
        for (int r = 0; r < 3; r++) { int i = RZEDY[r].IndexOf(a); if (i >= 0) { ra = r; ca = i; } i = RZEDY[r].IndexOf(b); if (i >= 0) { rb = r; cb = i; } }
        if (ra < 0 || rb < 0 || Math.Abs(ra - rb) > 1) return false;
        return Math.Abs((ca + PRZESUN[ra]) - (cb + PRZESUN[rb])) < 1.3;
    }
    static double KosztZamiany(char a, char b)
    {
        if (Baza(a) == Baza(b)) return 0.3;      // brak/zły ogonek
        if (Sasiad(a, b)) return 0.7;            // sąsiedni klawisz
        return 1.0;
    }
    static void Dodaj(Dictionary<string, double> d, string s, double koszt)
    {
        double k; if (!d.TryGetValue(s, out k) || koszt < k) d[s] = koszt;
    }
    static void Edycje(string w, double baza, Dictionary<string, double> wynik)
    {
        for (int i = 0; i < w.Length; i++)
        {
            // usunięcie litery (podwójna litera taniej)
            Dodaj(wynik, w.Remove(i, 1), baza + (i > 0 && w[i] == w[i - 1] ? 0.5 : 0.8));
            // przestawienie sąsiednich liter
            if (i + 1 < w.Length && w[i] != w[i + 1])
                Dodaj(wynik, w.Substring(0, i) + w[i + 1] + w[i] + w.Substring(i + 2), baza + 0.6);
            // zamiana litery
            foreach (char c in ALFABET)
                if (c != w[i]) Dodaj(wynik, w.Substring(0, i) + c + w.Substring(i + 1), baza + KosztZamiany(w[i], c));
        }
        // wstawienie litery
        for (int i = 0; i <= w.Length; i++)
            foreach (char c in ALFABET)
                Dodaj(wynik, w.Insert(i, c.ToString()), baza + ((i > 0 && w[i - 1] == c) || (i < w.Length && w[i] == c) ? 0.6 : 0.8));
    }
    static double maxKoszt = 1.7;
    static void Ocen(Dictionary<string, double> kand, int minFreq, ref string best, ref double bestScore)
    {
        foreach (var kv in kand)
        {
            int f;
            if (kv.Value > maxKoszt || !slownik.TryGetValue(kv.Key, out f) || f < minFreq) continue;
            double s = Math.Log(f) - 3.0 * kv.Value;
            if (s > bestScore) { bestScore = s; best = kv.Key; }
        }
    }
    static string Literowka(string w)
    {
        w = w.ToLowerInvariant();
        var e1 = new Dictionary<string, double>();
        Edycje(w, 0, e1);
        string best = null; double bs = double.MinValue;
        // Jeśli wystarczą same ogonki („zle” → „źle”), wygrywa najczęstsza taka wersja, przed innymi literówkami.
        string baza = BezOgonkow(w); int bf = 0;
        foreach (var kv in e1)
        {
            int f;
            if (kv.Key.Length == w.Length && BezOgonkow(kv.Key) == baza && slownik.TryGetValue(kv.Key, out f) && f >= 30 && f > bf) { bf = f; best = kv.Key; }
        }
        if (best != null) return best;
        if (w.Length <= 3) return null;          // krótkie: tylko ogonki („zle” → „źle”), żadnych innych zgadywań
        // do 6 liter tylko przestawienie, podwójna litera, ogonki (koszt ≤ 0,6) – inaczej za dużo złych zgadywań („faceb” → „facet”)
        maxKoszt = w.Length <= 6 ? 0.6 : 1.7;
        Ocen(e1, w.Length >= 7 ? 3 : 30, ref best, ref bs);   // długie słowa: także rzadkie („autokoreka” → „autokorekta”)
        if (w.Length >= 5)   // drugi krok zawsze; wygrywa lepszy wynik z obu
        {
            var e2 = new Dictionary<string, double>();
            foreach (var kv in e1) if (kv.Value <= 0.6) Edycje(kv.Key, kv.Value, e2);   // drugi krok tylko z tanich: przestawienia, ogonki, podwójne litery
            Ocen(e2, 100, ref best, ref bs);
        }
        return best;
    }

    // Sprawdzanie pola hasła trwa 20–200 ms (rozmowa z innym programem), więc robimy je w tle od pierwszej litery słowa.
    static readonly object hasloLock = new object();
    static int slowoNr, hasloNr = -1, kontWynik = -1; static bool hasloWynik;
    static void SprawdzHasloWTle(char pierwsza = '\0')
    {
        int nr = ++slowoNr;
        System.Threading.ThreadPool.QueueUserWorkItem(delegate {

            int kont; bool h = AnalizaPola(pierwsza, out kont);
            lock (hasloLock) { if (nr > hasloNr) { hasloNr = nr; hasloWynik = h; kontWynik = kont; } }
        });
    }
    // 1 = słowo zaczyna zdanie (puste pole, nowa linia, po „. ” „! ” „? ”), 0 = nie, -1 = nie wiadomo / jeszcze nie gotowe
    static int KontekstGotowy(int nr) { lock (hasloLock) { return hasloNr == nr ? kontWynik : -1; } }

    static bool AnalizaPola(char pierwsza, out int kont)
    {
        kont = -1;
        try
        {
            var el = System.Windows.Automation.AutomationElement.FocusedElement;
            if (el == null) return false;
            bool h = (bool)el.GetCurrentPropertyValue(System.Windows.Automation.AutomationElement.IsPasswordProperty);
            string klasa = el.Current.ClassName ?? "";
            if (!h && klasa.IndexOf("Omnibox", StringComparison.OrdinalIgnoreCase) >= 0) h = true;
            if (!h && pierwsza != '\0')
                for (int proba = 0; proba < 5; proba++)
                {
                    kont = Kontekst(el, pierwsza);
                    if (kont != -2) break;
                    System.Threading.Thread.Sleep(15);
                }
            if (kont == -2) kont = -1;
            Log("pole: haslo=" + h + " kontekst=" + kont + " klasa=" + klasa);
            return h;
        }
        catch (Exception ex) { Log("pole blad: " + ex.GetType().Name + " " + ex.Message); return false; }
    }

    static int Kontekst(System.Windows.Automation.AutomationElement el, char c)
    {
        object pat;
        if (!el.TryGetCurrentPattern(System.Windows.Automation.TextPattern.Pattern, out pat)) return -1;
        var tp = (System.Windows.Automation.TextPattern)pat;
        var sel = tp.GetSelection();
        if (sel == null || sel.Length == 0) return -1;
        var r = sel[0].Clone();
        r.MoveEndpointByRange(System.Windows.Automation.Text.TextPatternRangeEndpoint.End, r, System.Windows.Automation.Text.TextPatternRangeEndpoint.Start);
        r.MoveEndpointByUnit(System.Windows.Automation.Text.TextPatternRangeEndpoint.Start, System.Windows.Automation.Text.TextUnit.Character, -40);
        string b = r.GetText(80) ?? "";
        // Odczyt uznajemy tylko, gdy na końcu widać zaczęte słowo, zaczynające się od wpisanej litery
        // (Chrome potrafi zwrócić pusty tekst, co wyglądałoby jak puste pole i dawało „No To Zobaczmy”).
        int kon = b.Length; while (kon > 0 && char.IsLetter(b[kon - 1])) kon--;
        if (kon == b.Length) return -2;                                              // litery jeszcze nie widać – spróbuj za chwilę
        if (char.ToLowerInvariant(b[kon]) != char.ToLowerInvariant(c)) return -1;
        b = b.Substring(0, kon);
        if (b.Length == 0) return 1;                                         // puste pole
        string t = b.TrimEnd(' ', '\t', '\u00A0');
        if (t.Length == 0) return 1;
        char ost = t[t.Length - 1];
        if (ost == '\n' || ost == '\r' || ost == '\v' || ost == '\u2029') return 1;  // nowa linia
        if (t.Length == b.Length) return 0;                                  // bez spacji przed słowem: środek czegoś
        if (ost == '!' || ost == '?') return 1;
        if (ost == '.')
        {
            int i = t.Length - 1; while (i > 0 && char.IsLetter(t[i - 1])) i--;
            string sl = t.Substring(i, t.Length - 1 - i).ToLowerInvariant();
            return (sl.Length >= 2 && !SKROTY.Contains(sl)) ? 1 : 0;
        }
        return 0;
    }
    static bool CzyHaslo(int nr)
    {
        lock (hasloLock) { if (hasloNr == nr) return hasloWynik; }
        int k; return AnalizaPola('\0', out k);
    }

    static Dymek dymek; static Nakladka nakladka; static bool animacja = true; static bool wyjatekSlowa;

    // Zdjęcie słowa robione W TRAKCIE pisania (35 ms po literze, w tle), bo samo zdjęcie ekranu trwa ~13 ms
    // i robione przy spacji opóźniałoby poprawkę. Przy spacji bierzemy gotowe – tylko jeśli jest z ostatniej litery.
    static readonly object zrzutLock = new object();
    static volatile int klawiszNr; static int zrzutId = -1; static Zrzut zrzut;
    static void ZrzutWTle(int dl)
    {
        int id = ++klawiszNr;
        System.Threading.ThreadPool.QueueUserWorkItem(delegate {
            System.Threading.Thread.Sleep(35);                    // niech program narysuje ostatnią literę
            if (klawiszNr != id || Nakladka.Trwa) return;         // przyszła kolejna litera albo trwa animacja
            Zrzut z = null;
            try { var k = Karetka.Prostokat(); if (k.HasValue) z = Nakladka.Zlap(k.Value, dl); } catch { }
            if (z == null) return;
            lock (zrzutLock) { if (zrzut != null) zrzut.B.Dispose(); zrzut = z; zrzutId = id; }
        });
    }
    static Zrzut WezZrzut(int id)
    {
        lock (zrzutLock) { if (zrzutId != id || zrzut == null) return null; var z = zrzut; zrzut = null; zrzutId = -1; return z; }
    }
    static void PokazDymek(string s, string n)
    {
        System.Threading.ThreadPool.QueueUserWorkItem(delegate {
            System.Threading.Thread.Sleep(25);              // niech program najpierw narysuje poprawiony tekst
            Point? p = Karetka.Pozycja();
            try { watek.BeginInvoke((MethodInvoker)delegate { try { Log("dymek przy " + (p.HasValue ? p.Value.ToString() : "myszce")); dymek.Pokaz(s, n, p ?? Cursor.Position); } catch (Exception ex) { Log("dymek blad: " + ex); } }); } catch { }
        });
    }

    static Dictionary<uint, string> nazwyProcesow = new Dictionary<uint, string>();
    static Stopwatch nazwyOd = Stopwatch.StartNew();
    static bool WyjatekAktywny()
    {
        if (wyjatki.Count == 0 || trybTestu) return false;
        if (nazwyOd.ElapsedMilliseconds > 300000) { nazwyProcesow = new Dictionary<uint, string>(); nazwyOd.Restart(); }   // PID-y wracają do obiegu
        try
        {
            uint pid; GetWindowThreadProcessId(GetForegroundWindow(), out pid);
            string n;
            if (!nazwyProcesow.TryGetValue(pid, out n)) { n = Process.GetProcessById((int)pid).ProcessName; nazwyProcesow[pid] = n; }
            return wyjatki.Contains(n);
        }
        catch { return false; }
    }

    static INPUT Klawisz(ushort vk, ushort scan, uint flags)
    {
        var i = new INPUT { type = INPUT_KEYBOARD };
        i.u.ki = new KEYBDINPUT { wVk = vk, wScan = scan, dwFlags = flags, extra = ZNACZNIK };
        return i;
    }
    [DllImport("user32.dll")] static extern uint MapVirtualKey(uint code, uint type);
    // Z prawdziwym kodem klawisza (scan code): nowy Notatnik i część programów gubią Backspace bez niego.
    static void DodajVk(List<INPUT> l, ushort vk) { ushort sc = (ushort)MapVirtualKey(vk, 0); l.Add(Klawisz(vk, sc, 0)); l.Add(Klawisz(vk, sc, KEYEVENTF_KEYUP)); }
    static void DodajZnak(List<INPUT> l, char c) { l.Add(Klawisz(0, c, KEYEVENTF_UNICODE)); l.Add(Klawisz(0, c, KEYEVENTF_UNICODE | KEYEVENTF_KEYUP)); }
    // Wysyłamy POZA procedurą haka: SendInput wewnątrz niego blokuje Windows (hak czeka sam na siebie) i gubi klawisze.
    static List<INPUT> kolejka; static bool zaleglosci; static Control watek;
    // build liczy listę zdarzeń już poza hakiem (literówki mogą chwilę trwać); awaryjnie = co wysłać, gdy build się wywali
    // Kasuje i wpisuje tylko końcówkę, która się różni („dziekuje” → „dziękuję”: 5 znaków zamiast 8), więc poprawka jest szybsza.
    static void Podmien(List<INPUT> l, string jest, string ma, int dodatkoweBs)
    {
        int wsp = 0;
        while (wsp < jest.Length && wsp < ma.Length && jest[wsp] == ma[wsp]) wsp++;
        for (int i = 0; i < jest.Length - wsp + dodatkoweBs; i++) DodajVk(l, 0x08);
        for (int i = wsp; i < ma.Length; i++) DodajZnak(l, ma[i]);
    }

    static Stopwatch kolejkaOd = new Stopwatch();
    static void Wyslij(Func<List<INPUT>> build, List<INPUT> awaryjnie, bool odRazu, Action poWyslaniu, Action przedWyslaniem = null)
    {
        var moja = new List<INPUT>();
        kolejka = moja; zaleglosci = false; kolejkaOd.Restart();
        Func<List<INPUT>> awaria = delegate { return awaryjnie != null ? new List<INPUT>(awaryjnie) : new List<INPUT>(); };
        // Bezpiecznik: gdyby cokolwiek utknęło, po 1,5 s i tak wypuszczamy zatrzymane klawisze.
        var bezp = new System.Windows.Forms.Timer { Interval = 1500 };
        bezp.Tick += delegate { bezp.Stop(); bezp.Dispose(); if (kolejka == moja) { Log("BEZPIECZNIK"); Wypusc(moja, awaria(), -1, null); } };
        bezp.Start();
        try
        {
            if (odRazu)
            {
                List<INPUT> l;
                try { l = build(); } catch { l = awaria(); }
                watek.BeginInvoke((MethodInvoker)delegate { Wypusc(moja, l, 0, poWyslaniu, przedWyslaniem); });
                return;
            }
            var stoper = Stopwatch.StartNew();
            // Liczymy w osobnym wątku, żeby wątek haka zawsze odpowiadał od razu (inaczej Windows gubi klawisze).
            System.Threading.ThreadPool.QueueUserWorkItem(delegate {
                List<INPUT> gotowa;
                try { gotowa = build(); } catch (Exception ex) { Log("build: " + ex.Message); gotowa = awaria(); }
                long ms = stoper.ElapsedMilliseconds;
                try { watek.BeginInvoke((MethodInvoker)delegate { Wypusc(moja, gotowa, ms, poWyslaniu, przedWyslaniem); }); } catch { }
            });
        }
        catch { kolejka = null; }
    }

    // Klawisze zatrzymane w czasie poprawki przechodzą obok haka – odtwarzamy z nich bufor bieżącego słowa.
    static void Odtworz(List<INPUT> zd)
    {
        // bufor zostaje (np. wielka litera dodana na początku zdania), dopisujemy do niego zatrzymane litery
        ostatniOryginal = null; kropka = null;
        bool sh = Wcisniety(0x10), ct = Wcisniety(0x11), al = Wcisniety(0x12), ag = Wcisniety(0xA5), caps = (GetKeyState(0x14) & 1) != 0;
        foreach (var i in zd)
        {
            int vk = i.u.ki.wVk; bool up = (i.u.ki.dwFlags & KEYEVENTF_KEYUP) != 0;
            if (vk == 0x10 || vk == 0xA0 || vk == 0xA1) { sh = !up; continue; }
            if (vk == 0x11 || vk == 0xA2 || vk == 0xA3) { ct = !up; continue; }
            if (vk == 0x12 || vk == 0xA4) { al = !up; continue; }
            if (vk == 0xA5) { ag = !up; continue; }
            if (vk == 0x14) { if (!up) caps = !caps; continue; }
            if (up) continue;
            bool altGr = ag || (ct && al);
            if (vk >= 0x41 && vk <= 0x5A && (!ct && !al || altGr))
            {
                char c = (char)('a' + (vk - 0x41));
                if (altGr) { char p; if (!ALTGR.TryGetValue(c, out p)) { slowo.Clear(); brudne = true; continue; } c = p; }
                if (sh ^ caps) c = char.ToUpperInvariant(c);
                slowo.Append(c); brudne = false;
            }
            else if (vk == 0x08) { if (slowo.Length > 0) slowo.Length--; else brudne = true; }
            else { slowo.Clear(); brudne = !CzyTerminator(vk, sh); }   // całe słowo w kolejce: bez poprawki, ale nic nie psujemy
        }
        if (slowo.Length > 0) { SprawdzHasloWTle(); ++klawiszNr; wyjatekSlowa = WyjatekAktywny(); }
    }

    static void Wypusc(List<INPUT> moja, List<INPUT> lista, long ms, Action poWyslaniu, Action przedWyslaniem = null)
    {
        if (kolejka != moja) return;          // już wypuszczone (bezpiecznik)

        try
        {
            if (przedWyslaniem != null) { try { przedWyslaniem(); } catch { } }   // nakładka ze starym słowem, zanim tekst się zmieni
            int wyslane = moja.Count;
            lista.AddRange(moja);
            if (lista.Count > 0) SendInput((uint)lista.Count, lista.ToArray(), Marshal.SizeOf(typeof(INPUT)));
            while (moja.Count > wyslane)   // coś wpadło do kolejki w trakcie wysyłania: dosyłamy, nic nie ginie
            {
                var r = moja.GetRange(wyslane, moja.Count - wyslane); wyslane = moja.Count;
                SendInput((uint)r.Count, r.ToArray(), Marshal.SizeOf(typeof(INPUT)));
            }
            if (zaleglosci) Odtworz(moja);   // litery wpisane w trakcie dopisujemy do bufora, żeby następne słowo też było poprawiane
            else if (poWyslaniu != null) poWyslaniu();
            Log("wyslano " + lista.Count + " zdarzen, w tym zatrzymanych " + moja.Count + ", liczenie " + ms + " ms");
        }
        finally { kolejka = null; }
    }

    // Diagnostyka tylko w trybie --test; bez treści klawiszy.
    public static void Log(string s)
    {
        if (!trybTestu) return;
        try { File.AppendAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "test.log"), DateTime.Now.ToString("HH:mm:ss.fff ") + s + "\r\n"); } catch { }
    }
}

// Dymek po poprawce, w stylu Apple: jasna „pigułka” z miękkim cieniem, poprawione litery na niebiesko.
// Okno warstwowe z przezroczystością per piksel (UpdateLayeredWindow), więc krawędzie i cień są gładkie.
// Pokazywany PO wysłaniu poprawki (nie spowalnia jej), nie kradnie fokusu i przepuszcza kliknięcia.
class Dymek : Form
{
    [StructLayout(LayoutKind.Sequential)] struct PT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct SZ { public int W, H; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)] struct BLEND { public byte Op, Flags, Alpha, Format; }
    [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(IntPtr h, IntPtr hdcDst, ref PT dst, ref SZ size, IntPtr hdcSrc, ref PT src, int key, ref BLEND b, int flags);
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);

    const int M = 14;                       // margines na cień
    const int WEJSCIE = 140, WYJSCIE = 260; public static int TRZYMAJ = 750;
    readonly System.Windows.Forms.Timer zegar = new System.Windows.Forms.Timer { Interval = 10 };
    readonly Stopwatch czas = new Stopwatch();
    string tekst = ""; bool[] zmienione = new bool[0];
    Point kotwica; int szer, wys = 28;
    bool ciemny;
    Bitmap gotowa;                          // wyrenderowana pigułka w skali 1 (dla trzymania i wyjścia)

    static readonly Font font = Czcionka();
    static Font Czcionka()
    {
        foreach (var n in new[] { "Segoe UI Variable Text", "Segoe UI" })
            using (var f = new Font(n, 10f)) if (f.Name == n) return new Font(n, 10.5f, FontStyle.Regular);
        return new Font("Segoe UI", 10f);
    }

    public Dymek()
    {
        FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual;
        zegar.Tick += delegate { Klatka(); };
    }
    protected override bool ShowWithoutActivation { get { return true; } }
    protected override CreateParams CreateParams
    {
        // layered, noactivate, toolwindow, transparent (klik przechodzi), topmost
        get { var cp = base.CreateParams; cp.ExStyle |= 0x80000 | 0x08000000 | 0x80 | 0x20 | 0x8; return cp; }
    }

    public void Pokaz(string stare, string nowe, Point caret)
    {
        tekst = nowe;
        // które litery się zmieniły: wspólny początek i koniec zostają czarne, środek na niebiesko
        int a = 0; while (a < stare.Length && a < nowe.Length && stare[a] == nowe[a]) a++;
        int b = 0; while (b < stare.Length - a && b < nowe.Length - a && stare[stare.Length - 1 - b] == nowe[nowe.Length - 1 - b]) b++;
        zmienione = new bool[nowe.Length];
        for (int i = a; i < nowe.Length - b; i++) zmienione[i] = true;
        // ten sam rozmiar słowa: zaznacz tylko różniące się litery („dziekuje” → „dziękuję”)
        if (stare.Length == nowe.Length) for (int i = 0; i < nowe.Length; i++) zmienione[i] = stare[i] != nowe[i];

        ciemny = TrybCiemny();
        using (var bmp = new Bitmap(1, 1)) using (var g = Graphics.FromImage(bmp))
            szer = (int)Math.Ceiling(g.MeasureString(nowe, font, 1000, StringFormat.GenericTypographic).Width) + 26;
        szer = Math.Max(szer, 44);

        var ekran = Screen.FromPoint(caret).WorkingArea;
        int x = caret.X - szer / 2 - 10, y = caret.Y + 5;
        x = Math.Max(ekran.Left + 4, Math.Min(x, ekran.Right - szer - 4));
        if (y + wys + 8 > ekran.Bottom) y = caret.Y - wys - 28;
        kotwica = new Point(x, y);

        if (gotowa != null) gotowa.Dispose();
        gotowa = Renderuj(1f);
        czas.Restart();
        if (!Visible) Show();
        Klatka(); zegar.Start();
    }

    static bool TrybCiemny()
    {
        try
        {
            using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                return k != null && Convert.ToInt32(k.GetValue("AppsUseLightTheme", 1)) == 0;
        }
        catch { return false; }
    }

    static double EaseOut(double t) { t = Math.Max(0, Math.Min(1, t)); return 1 - Math.Pow(1 - t, 3); }
    static double EaseIn(double t) { t = Math.Max(0, Math.Min(1, t)); return t * t; }

    void Klatka()
    {
        long ms = czas.ElapsedMilliseconds;
        double alfa, dy, skala = 1;
        if (ms < WEJSCIE)
        {
            double e = EaseOut(ms / (double)WEJSCIE);
            alfa = e; dy = 5 * (1 - e); skala = 0.94 + 0.06 * e;
        }
        else if (ms < WEJSCIE + TRZYMAJ) { alfa = 1; dy = 0; }
        else if (ms < WEJSCIE + TRZYMAJ + WYJSCIE)
        {
            double e = EaseIn((ms - WEJSCIE - TRZYMAJ) / (double)WYJSCIE);
            alfa = 1 - e; dy = -2 * e;
        }
        else { zegar.Stop(); Hide(); return; }

        if (skala < 0.999) using (var b = Renderuj((float)skala)) Wyswietl(b, alfa, dy);
        else Wyswietl(gotowa, alfa, dy);
    }

    public static void Podglad(string plik)
    {
        var d = new Dymek();
        var wyj = new Bitmap(520, 150);
        using (var g = Graphics.FromImage(wyj))
        {
            g.Clear(Color.FromArgb(245, 245, 247)); g.FillRectangle(new SolidBrush(Color.FromArgb(28, 28, 30)), 260, 0, 260, 150);
            foreach (var ciemny in new[] { false, true })
            {
                d.ciemny = ciemny; d.tekst = "dziękuję"; d.zmienione = new[] { false, false, false, true, false, false, false, true };
                using (var b0 = new Bitmap(1, 1)) using (var gg = Graphics.FromImage(b0)) d.szer = (int)Math.Ceiling(gg.MeasureString(d.tekst, font, 1000, StringFormat.GenericTypographic).Width) + 26;
                using (var b = d.Renderuj(1f)) { g.ScaleTransform(1, 1); g.DrawImage(b, (ciemny ? 260 : 0) + 130 - b.Width / 2, 75 - b.Height / 2); }
            }
        }
        wyj.Save(plik);
    }

    Bitmap Renderuj(float skala)
    {
        int W = szer + 2 * M, H = wys + 2 * M;
        var bmp = new Bitmap(W, H, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
            g.Clear(Color.Transparent);
            g.TranslateTransform(W / 2f, H / 2f); g.ScaleTransform(skala, skala); g.TranslateTransform(-W / 2f, -H / 2f);

            var r = new RectangleF(M, M, szer, wys);
            // miękki cień: kilka coraz większych, coraz bledszych warstw
            for (int i = 6; i >= 1; i--)
            {
                var rc = new RectangleF(r.X - i, r.Y - i + 3, r.Width + 2 * i, r.Height + 2 * i);
                using (var p = Pigulka(rc)) using (var br = new SolidBrush(Color.FromArgb(ciemny ? 10 : 6, 0, 0, 0))) g.FillPath(br, p);
            }
            using (var p = Pigulka(r))
            {
                var tlo = ciemny ? Color.FromArgb(246, 44, 44, 46) : Color.FromArgb(250, 255, 255, 255);
                using (var br = new SolidBrush(tlo)) g.FillPath(br, p);
                using (var pen = new Pen(ciemny ? Color.FromArgb(40, 255, 255, 255) : Color.FromArgb(22, 0, 0, 0), 1f)) g.DrawPath(pen, p);
            }

            // tekst: litera po literze, zmienione w kolorze systemowego niebieskiego
            var zwykly = ciemny ? Color.FromArgb(235, 235, 240) : Color.FromArgb(29, 29, 31);
            var akcent = ciemny ? Color.FromArgb(10, 132, 255) : Color.FromArgb(0, 113, 227);
            var sf = StringFormat.GenericTypographic;
            float x0 = r.X + 13, y = r.Y + (wys - font.GetHeight(g)) / 2f;
            int i0 = 0;
            while (i0 < tekst.Length)
            {
                int i1 = i0; bool z = zmienione[i0];
                while (i1 < tekst.Length && zmienione[i1] == z) i1++;
                string kawalek = tekst.Substring(i0, i1 - i0);
                // pozycja = szerokość całego początku słowa (z kerningiem), a nie suma kawałków: równe odstępy liter
                float x = x0 + (i0 == 0 ? 0 : g.MeasureString(tekst.Substring(0, i0), font, 1000, sf).Width);
                using (var br = new SolidBrush(z ? akcent : zwykly)) g.DrawString(kawalek, font, br, x, y, sf);
                i0 = i1;
            }
        }
        return bmp;
    }

    static System.Drawing.Drawing2D.GraphicsPath Pigulka(RectangleF r)
    {
        var p = new System.Drawing.Drawing2D.GraphicsPath(); float d = r.Height;
        p.AddArc(r.X, r.Y, d, d, 90, 180); p.AddArc(r.Right - d, r.Y, d, d, 270, 180); p.CloseFigure(); return p;
    }

    void Wyswietl(Bitmap bmp, double alfa, double dy)
    {
        IntPtr ekranDc = GetDC(IntPtr.Zero), memDc = CreateCompatibleDC(ekranDc), hb = IntPtr.Zero, stary = IntPtr.Zero;
        try
        {
            hb = bmp.GetHbitmap(Color.FromArgb(0)); stary = SelectObject(memDc, hb);
            var size = new SZ { W = bmp.Width, H = bmp.Height };
            var src = new PT();
            var dst = new PT { X = kotwica.X - M, Y = kotwica.Y - M + (int)Math.Round(dy) };
            var bl = new BLEND { Op = 0, Flags = 0, Alpha = (byte)Math.Round(255 * Math.Max(0, Math.Min(1, alfa))), Format = 1 };
            if (!UpdateLayeredWindow(Handle, ekranDc, ref dst, ref size, memDc, ref src, 0, ref bl, 2)) Autokorekta.Log("ULW blad " + Marshal.GetLastWin32Error());
        }
        finally
        {
            if (stary != IntPtr.Zero) SelectObject(memDc, stary);
            if (hb != IntPtr.Zero) DeleteObject(hb);
            DeleteDC(memDc); ReleaseDC(IntPtr.Zero, ekranDc);
        }
    }
}

// Gdzie jest kursor tekstowy: najpierw zwykły kursor Win32, potem MSAA (Chrome, Edge, Electron), na końcu myszka.
static class Karetka
{
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential)]
    struct GUITHREADINFO { public int cbSize, flags; public IntPtr hwndActive, hwndFocus, hwndCapture, hwndMenuOwner, hwndMoveSize, hwndCaret; public RECT rcCaret; }
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [DllImport("user32.dll")] static extern bool GetGUIThreadInfo(uint tid, ref GUITHREADINFO gti);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, IntPtr pid);
    [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr h, ref POINT p);
    [DllImport("oleacc.dll")] static extern int AccessibleObjectFromWindow(IntPtr h, uint id, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out object o);

    public static Point? Pozycja() { var r = Prostokat(); return r.HasValue ? new Point(r.Value.X, r.Value.Bottom) : (Point?)null; }

    public static Rectangle? Prostokat()
    {
        try
        {
            var gti = new GUITHREADINFO { cbSize = Marshal.SizeOf(typeof(GUITHREADINFO)) };
            IntPtr fg = GetForegroundWindow();
            if (GetGUIThreadInfo(GetWindowThreadProcessId(fg, IntPtr.Zero), ref gti))
            {
                if (gti.hwndCaret != IntPtr.Zero && (gti.rcCaret.B - gti.rcCaret.T) > 0)
                {
                    var p = new POINT { X = gti.rcCaret.L, Y = gti.rcCaret.T };
                    if (ClientToScreen(gti.hwndCaret, ref p)) return new Rectangle(p.X, p.Y, 1, gti.rcCaret.B - gti.rcCaret.T);
                }
                IntPtr h = gti.hwndFocus != IntPtr.Zero ? gti.hwndFocus : fg;
                var iid = new Guid("618736E0-3C3D-11CF-810C-00AA00389B71");
                object o;
                if (AccessibleObjectFromWindow(h, 0xFFFFFFF8, ref iid, out o) == 0 && o != null)   // OBJID_CARET
                {
                    var acc = (Accessibility.IAccessible)o;
                    int l, t, w, hh; acc.accLocation(out l, out t, out w, out hh, 0);
                    if (hh > 0 && (l != 0 || t != 0)) return new Rectangle(l, t, Math.Max(1, w), hh);
                }
            }
        }
        catch { }
        return null;
    }
}

// Animacja „A”: zdjęcie starego słowa leży dokładnie na tekście i rozmywa się w ~0,2 s, odsłaniając poprawione pod spodem.
// Zdjęcie robione w tle (zanim poprawka pójdzie), nakładka pokazana tuż przed SendInput – poprawka nie czeka na animację.
class Zrzut { public Bitmap B; public Point P; }

class Nakladka : Form
{
    [StructLayout(LayoutKind.Sequential)] struct PT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct SZ { public int W, H; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)] struct BLEND { public byte Op, Flags, Alpha, Format; }
    [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(IntPtr h, IntPtr hdcDst, ref PT dst, ref SZ size, IntPtr hdcSrc, ref PT src, int key, ref BLEND b, int flags);
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);

    const int CZEKAJ = 25, TRWA = 200;            // chwila na przerysowanie tekstu pod spodem, potem rozmycie
    public static volatile bool Trwa;            // w trakcie: kolejne zdjęcie złapałoby samą nakładkę
    readonly System.Windows.Forms.Timer zegar = new System.Windows.Forms.Timer { Interval = 10 };
    readonly Stopwatch czas = new Stopwatch();
    Zrzut z;

    public Nakladka()
    {
        FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual;
        zegar.Tick += delegate { Klatka(); };
    }
    protected override bool ShowWithoutActivation { get { return true; } }
    protected override CreateParams CreateParams
    {
        get { var cp = base.CreateParams; cp.ExStyle |= 0x80000 | 0x08000000 | 0x80 | 0x20 | 0x8; return cp; }
    }

    // Wywoływane w wątku tła: prostokąt od początku słowa (szacowany z wysokości kursora) do kilku znaków za kursorem.
    public static Zrzut Zlap(Rectangle kursor, int dlugosc)
    {
        int h = Math.Max(10, kursor.Height);
        double zn = h * 0.55;                          // przybliżona szerokość znaku
        int lewo = kursor.X - (int)(dlugosc * zn * 1.15) - 4, prawo = kursor.X + (int)(3 * zn);
        var r = Rectangle.FromLTRB(lewo, kursor.Y - 2, prawo, kursor.Bottom + 2);
        r.Intersect(Screen.FromPoint(kursor.Location).Bounds);
        if (r.Width < 4 || r.Height < 4) return null;
        var b = new Bitmap(r.Width, r.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(b)) g.CopyFromScreen(r.Location, Point.Empty, r.Size);
        // okna chronione przed zrzutem dają jednolity (czarny) obraz – wtedy bez animacji
        Color c0 = b.GetPixel(0, 0); bool jednolity = true;
        for (int y = 0; y < b.Height && jednolity; y += 3) for (int x = 0; x < b.Width; x += 3) if (b.GetPixel(x, y) != c0) { jednolity = false; break; }
        if (jednolity) { b.Dispose(); return null; }
        return new Zrzut { B = b, P = r.Location };
    }

    public void Pokaz(Zrzut zz)
    {
        if (z != null && z.B != null) z.B.Dispose();
        z = zz; Trwa = true;
        try
        {
            Rysuj(z.B, 255);
            ShowWindow(Handle, 8);                     // SW_SHOWNA: bez aktywacji
            czas.Restart(); zegar.Start();
        }
        catch { Trwa = false; zegar.Stop(); ShowWindow(Handle, 0); }
    }

    void Klatka()
    {
        long ms = czas.ElapsedMilliseconds;
        if (ms < CZEKAJ) return;
        double t = (ms - CZEKAJ) / (double)TRWA;
        if (t >= 1) { zegar.Stop(); ShowWindow(Handle, 0); Trwa = false; return; }
        double e = 1 - Math.Pow(1 - t, 3);            // ease-out
        try { using (var b = Rozmyj(z.B, 4.5 * e)) Rysuj(b, (byte)Math.Round(255 * (1 - e))); }
        catch { zegar.Stop(); ShowWindow(Handle, 0); Trwa = false; }
    }

    // Tanie rozmycie: zmniejsz i powiększ z interpolacją.
    static Bitmap Rozmyj(Bitmap src, double r)
    {
        if (r < 0.3) return (Bitmap)src.Clone();
        double s = 1.0 / (1 + r);
        int w = Math.Max(1, (int)(src.Width * s)), h = Math.Max(1, (int)(src.Height * s));
        using (var maly = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
        {
            using (var g = Graphics.FromImage(maly)) { g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBilinear; g.DrawImage(src, 0, 0, w, h); }
            var wyn = new Bitmap(src.Width, src.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(wyn))
            {
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBilinear;
                g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
                g.DrawImage(maly, new Rectangle(0, 0, src.Width, src.Height));
            }
            return wyn;
        }
    }

    void Rysuj(Bitmap bmp, byte alfa)
    {
        IntPtr ekranDc = GetDC(IntPtr.Zero), memDc = CreateCompatibleDC(ekranDc), hb = IntPtr.Zero, stary = IntPtr.Zero;
        try
        {
            hb = bmp.GetHbitmap(Color.FromArgb(0)); stary = SelectObject(memDc, hb);
            var size = new SZ { W = bmp.Width, H = bmp.Height };
            var src = new PT(); var dst = new PT { X = z.P.X, Y = z.P.Y };
            var bl = new BLEND { Op = 0, Flags = 0, Alpha = alfa, Format = 1 };
            UpdateLayeredWindow(Handle, ekranDc, ref dst, ref size, memDc, ref src, 0, ref bl, 2);
        }
        finally
        {
            if (stary != IntPtr.Zero) SelectObject(memDc, stary);
            if (hb != IntPtr.Zero) DeleteObject(hb);
            DeleteDC(memDc); ReleaseDC(IntPtr.Zero, ekranDc);
        }
    }
}

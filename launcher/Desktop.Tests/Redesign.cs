// The launcher redesign, direction A (DECISIONS 2026-12-17), on a real headless window per tab: the shot behind the page (from the tab's
// set, another one on every switch to the tab), the Settings page (its four cards on every tab, no Mods row for HP3) and the
// Russian UI (Tr) on each tab; the UI language choice written to launcher-language.txt; the six more UI languages (DECISIONS
// 2026-12-18) on each tab, the system language's code.
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using HPEngine.Launcher;

static partial class T
{
    static void Redesign()
    {
        var tmp = Path.Combine(Path.GetTempPath(), "hp1-redesign-" + Guid.NewGuid().ToString("N"));
        bool hp3Default = Hp3Release.Available; Hp3Release.Available = true;
        try
        {
            var g = Path.Combine(tmp, "game"); Directory.CreateDirectory(Path.Combine(g, "HPEngineData"));
            File.WriteAllText(Path.Combine(g, ".hp1-installed"), "data=x\nedition=US 1.53: exact\n");
            var h2 = Path.Combine(tmp, "hp2"); Directory.CreateDirectory(Path.Combine(h2, "System"));
            File.WriteAllText(Path.Combine(h2, "System", "Engine.dll"), "x");
            File.WriteAllText(Path.Combine(h2, "System", "hgame.u"), "x"); Directory.CreateDirectory(Path.Combine(h2, "Maps"));
            File.WriteAllText(Path.Combine(h2, "System", "Startup.int"), "[IDDIALOG_FrontEndPageMainMenu]\nIDC_NewGame=New Game\nIDC_LoadGame=Load Game\n");
            File.WriteAllText(Path.Combine(tmp, "hp2-root.txt"), h2);
            var h3 = Path.Combine(tmp, "hp3"); foreach (var d in new[] { "system", "maps" }) Directory.CreateDirectory(Path.Combine(h3, d));
            File.WriteAllText(Path.Combine(h3, "system", "kwGame.u"), "x"); File.WriteAllText(Hp3Scope.RootFile(g), h3);
            // HP2 / HP3 installs with a kept disc language each (setup's Languages/<code>, DECISIONS 2026-12-17 option (a))
            void Lang(string root, string sys, string top, string other)
            {
                File.WriteAllText(Path.Combine(root, sys, "Default.ini"), "[Engine.Engine]\r\nLanguage=" + top + "\r\n");
                Directory.CreateDirectory(Path.Combine(root, "Languages", other.ToLowerInvariant(), "System"));
                File.WriteAllText(Path.Combine(root, "Languages", other.ToLowerInvariant(), "System", "Default.ini"), "[Engine.Engine]\r\nLanguage=" + other + "\r\n");
            }
            Lang(h2, "System", "usa", "fre"); Lang(h3, "system", "int", "Dan");

            var w = new MainWindow(g, tmp, "1.4.0", false); w.Show(); Dispatcher.UIThread.RunJobs();
            void Click(string n) { Find<Button>(w, n)?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Dispatcher.UIThread.RunJobs(); }
            string[] tabs = { "TabHp1", "TabHp2", "TabHp3" };

            // the shown picture: its light (the dim layer over it), and whether it is the colour picture (this headless platform
            // has no pixels: the grey itself is checked on bytes below)
            bool Lit(MainWindow of, double light, bool grey)
            {
                var img = Find<Image>(of, "ShotImage"); double at = 1 - Find<Border>(of, "ShotDim").Opacity;
                bool g1 = !ReferenceEquals(img.Source, MainWindow.ShotImage((string)img.Tag, false));
                Console.WriteLine($"branch shot-light: {at:0.00} grey={g1}");
                return Find<Panel>(of, "ShotStage").IsVisible && Math.Abs(at - light) < 1e-9 && g1 == grey;
            }
            var px = new byte[] { 0, 0, 255, 9, 0, 255, 0, 9, 255, 0, 0, 9, 200, 200, 200, 9 }; MainWindow.GreyRow(px);   // B G R A: red, green, blue, grey
            Check("shot: the grey is .2126 R + .7152 G + .0722 B", px.SequenceEqual(new byte[] { 54, 54, 54, 9, 182, 182, 182, 9, 18, 18, 18, 9, 200, 200, 200, 9 }), string.Join(",", px));
            // the shot: one of the tab's set, its picture loaded; a switch to the tab shows another one
            bool loaded = true, inSet = true, changed = true;
            for (int round = 0; round < 3; round++)
                for (int t = 0; t < 3; t++)
                {
                    var before = w.TabShots[t];
                    Click(tabs[t]);
                    var now = w.TabShots[t];
                    inSet &= Shots.Sets[t].Contains(now);
                    loaded &= Find<Image>(w, "ShotImage").Source != null && Find<Panel>(w, "ShotStage").IsVisible && ReferenceEquals(Find<Image>(w, "ShotImage").Source, MainWindow.ShotImage(now, false));
                    if (round > 0 || t > 0) changed &= now != before;   // the first click on HP1 does not switch (HP1 is selected)
                    Console.WriteLine($"branch shot:{t + 1} {before} -> {now}");
                }
            Check("shot: each tab's shot is from its set, its bundled picture shown", inSet && loaded);
            Check("shot: every switch to a tab shows another of its shots", changed);
            Click("TabHp1"); Click("ModsRow");
            Check("shot: a sub-page (Mods) lies over the shot at 0.45 (as the phones' pages)", Find<StackPanel>(w, "ModsPage").IsVisible && Lit(w, 0.45, false));
            Click("ModsBack");
            // no frame (author 2026-12-30): the stage is the whole window, behind the page and under no control of its own; the
            // picture covers it from where the left fade is solid at the latest, to the right edge, top to bottom
            {
                bool covers = true; var stage = Find<Panel>(w, "ShotStage"); var img = Find<Image>(w, "ShotImage");
                for (int t = 0; t < 3; t++)
                {
                    Click(tabs[t]);
                    foreach (var n in Shots.Sets[t])
                        foreach (var (sw, sh) in new[] { (960d, 600d), (1280d, 800d) })
                        {
                            var p = Shots.Place(n, sw, sh, 3840, 1620);
                            covers &= p.X <= Shots.SideSolid && p.X + p.W >= sw - 0.01 && p.Y <= 0 && p.Y + p.H >= sh - 0.01;
                        }
                    var b = img.Bounds;
                    covers &= b.X <= Shots.SideSolid + 1 && b.Right >= stage.Bounds.Width - 1 && b.Y <= 0 && b.Bottom >= stage.Bounds.Height - 1;
                    Console.WriteLine($"branch stage:{t + 1} {stage.Bounds} picture {b}");
                }
                Check("shot: no frame, the stage fills the window and the picture covers it", covers && stage.Bounds.Width == 960 && stage.Bounds.Height == 600 && !stage.IsHitTestVisible);
                Click("TabHp1");
            }
            fired.Add("redesign:shots");

            // the slideshow (author 2026-12-18): on the game page every Shots.Interval the next shot of the set, in order, cycling
            // from the random pick; nothing on a sub-page (Settings), and the interval starts again after it; a switch restarts it
            {
                var t0 = DateTime.UtcNow.AddSeconds(10); var shown = Find<Image>(w, "ShotImage");
                bool first = w.ShotTick(t0); var start = w.TabShots[0];
                bool early = !w.ShotTick(t0.AddSeconds(1)) && w.TabShots[0] == start;
                var seq = new List<string> { start };
                for (int i = 1; i <= 4; i++) { w.ShotTick(t0.AddSeconds(3.6 * i)); seq.Add(w.TabShots[0]); }
                var set = Shots.Sets[0]; int k = Array.IndexOf(set, start);
                bool inOrder = Enumerable.Range(0, 5).All(i => seq[i] == set[(k + i) % set.Length]) && ReferenceEquals(shown.Source, MainWindow.ShotImage(seq[4], false));
                Console.WriteLine("branch slideshow: " + string.Join(" -> ", seq));
                Check("slideshow: the first due tick advances, an early one does not", first && early);
                Check("slideshow: the set in order, cycling, the picture follows", inOrder, string.Join(",", seq));
                var t1 = t0.AddSeconds(100); w.ShotTick(t1); var held = w.TabShots[0];
                Click("SettingsButton");
                bool paused = !w.ShotTick(t1.AddSeconds(4)) && !w.ShotTick(t1.AddSeconds(8)) && w.TabShots[0] == held;
                Click("SettingsBack");
                bool restarted = !w.ShotTick(t1.AddSeconds(9)) && w.ShotTick(t1.AddSeconds(11.6)) && w.TabShots[0] == Shots.Next(0, held);
                Check("slideshow: paused on Settings, the interval starts again after it", paused && restarted);
                fired.Add("redesign:slideshow");
            }

            // Language on HP2 / HP3: the same chooser as HP1's (Game default, the installed language, the kept one), the choice in
            // the tab's data overlay (HP2Data / HP3Data HPEngineData), the install untouched
            foreach (var (tab, root, data, code, label) in new[] {
                ("TabHp2", h2, Path.Combine(Path.GetDirectoryName(GameScope.DataDir(g, true)), "HPEngineData"), "fre", "French"),
                ("TabHp3", h3, Path.Combine(Hp3Scope.Data(g), "HPEngineData"), "dan", "Danish") })
            {
                Click(tab);
                var box = Find<ComboBox>(w, "GameLanguage");
                var items = box.ItemsSource.Cast<string>().ToList();
                Console.WriteLine($"branch language:{tab} items={string.Join(",", items)} enabled={box.IsEnabled}");
                Check($"language {tab}: chooser enabled with Game default, the installed and the kept language", box.IsEnabled && items.Count == 3 && items[0] == "Game default" && items.Contains(label));
                box.SelectedIndex = items.IndexOf(label); Dispatcher.UIThread.RunJobs();
                Check($"language {tab}: the choice written to the tab's data overlay", HPEngine.Packaging.GameLanguage.Selected(root, data) == code && !Directory.Exists(Path.Combine(root, "HPEngineData")));
                Click("TabHp1"); Click(tab);
                Check($"language {tab}: the choice shown after a tab switch", Find<ComboBox>(w, "GameLanguage").SelectedItem as string == label);
                Find<ComboBox>(w, "GameLanguage").SelectedIndex = 0; Dispatcher.UIThread.RunJobs();
                Check($"language {tab}: Game default clears it", HPEngine.Packaging.GameLanguage.Selected(root, data) == null);
            }
            fired.Add("redesign:language-hp2-hp3");

            // Settings on every tab: Game (+ its rows), Launcher, Files, Reset and remove; HP3 without the Mods row; the Language
            // row only with a choice (HP1 here has one language, HP2 and HP3 two)
            foreach (var (t, mods, lang) in new[] { ("TabHp1", true, false), ("TabHp2", true, true), ("TabHp3", false, true) })
            {
                Click(t);
                Click("SettingsButton");
                bool cards = Find<Border>(w, "SettingsGame").IsEffectivelyVisible && Find<Button>(w, "CheckUpdates").IsEffectivelyVisible
                    && Find<Button>(w, "OpenSaves").IsEffectivelyVisible && Find<Button>(w, "ResetSettings") is { IsEffectivelyVisible: true, IsEnabled: true }
                    && Find<Button>(w, "ResetPad") is { IsEffectivelyVisible: true, IsEnabled: true } && Find<Button>(w, "RemoveGame").IsEffectivelyVisible;
                bool rows = Find<Grid>(w, "GameLanguageRow").IsEffectivelyVisible == lang && Find<Button>(w, "ModsRow").IsEffectivelyVisible == mods;
                Console.WriteLine($"branch settings:{t} cards={cards} rows={rows}");
                Check($"settings {t}: the four cards (Game, Launcher, Files, Reset and remove), Reset rows enabled", cards && Lit(w, 0.45, false));
                Check($"settings {t}: the Game card's rows ({(lang ? "Language" : "no Language without a choice")}{(mods ? ", Mods" : ", no Mods")})", rows);
                Click("SettingsBack");
                Check($"settings {t}: Back gives the page back with the game card under the primary", !w.SettingsOpen && Find<StackPanel>(w, "ReadyPanel").IsVisible && Find<Grid>(w, "GameLanguageRow").IsEffectivelyVisible == lang && Find<StackPanel>(w, "GameRows").IsEffectivelyVisible);
            }
            // Settings stays open across a tab switch; Mods closes it
            Click("TabHp1"); Click("SettingsButton"); Click("TabHp2");
            Check("settings: stays open on a tab switch", w.SettingsOpen && Find<Border>(w, "SettingsGame").IsEffectivelyVisible);
            Click("ModsRow");
            Check("settings: the Mods row opens Mods and closes Settings", !w.SettingsOpen && Find<StackPanel>(w, "ModsPage").IsVisible);
            Click("ModsBack");
            fired.Add("redesign:settings");
            w.Close();

            // no game on any tab: grey, 0.70 on the game page and 0.35 under Settings (as the phones)
            {
                var none = Path.Combine(tmp, "none"); Directory.CreateDirectory(none);
                var e = new MainWindow(Path.Combine(none, "game"), none, "1.4.0", false); e.Show(); Dispatcher.UIThread.RunJobs();
                foreach (var t in tabs)
                {
                    Find<Button>(e, t).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Dispatcher.UIThread.RunJobs();
                    bool main = Lit(e, 0.70, true);
                    Find<Button>(e, "SettingsButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Dispatcher.UIThread.RunJobs();
                    bool page = Lit(e, 0.35, true);
                    Find<Button>(e, "SettingsBack").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Dispatcher.UIThread.RunJobs();
                    Check($"shot {t}: a game that is not installed has a grey, dimmed picture", main && page);
                }
                e.Close(); fired.Add("redesign:shot-missing");
            }

            // Russian (Tr): every tab's own words
            Tr.Fixed = "ru";
            w = new MainWindow(g, tmp, "1.4.0", false); w.Show(); Dispatcher.UIThread.RunJobs();
            string Text(string name) => Find<TextBlock>(w, name)?.Text;
            string TabText(string n) => ((Grid)Find<Button>(w, n).Content).Children.OfType<TextBlock>().First().Text;
            string ButtonText(string n) => Find<Button>(w, n).GetLogicalDescendants().OfType<TextBlock>().FirstOrDefault(x => x.IsVisible)?.Text;
            var want = new (string Tab, string Title, string Primary, string Meta)[]
            {
                ("TabHp1", "Гарри Поттер и философский камень", "Играть", null),
                ("TabHp2", "Гарри Поттер и Тайная комната", null, "0 сохранённых игр"),
                ("TabHp3", "Гарри Поттер и узник Азкабана", "Играть", null),
            };
            foreach (var x in want)
            {
                Click(x.Tab);
                var primary = x.Tab == "TabHp1" ? ButtonText("PlayButton") : x.Tab == "TabHp3" ? ButtonText("Hp3Play") : x.Primary;
                bool ok = TabText("TabHp1") == "Гарри Поттер 1" && TabText("TabHp2") == "Гарри Поттер 2" && TabText("TabHp3") == "Гарри Поттер 3"
                    && Text("Title") == x.Title && Text("Status") == "Готово к игре" && primary == x.Primary && (x.Meta == null || Text("MetaExtra") == x.Meta)
                    && ButtonText("SettingsButton") == "Настройки" && Find<Grid>(w, "GameLanguageRow").Children.OfType<TextBlock>().First().Text == "Язык игры";
                Console.WriteLine($"branch ru:{x.Tab} title={Text("Title")} status={Text("Status")} primary={primary} meta={Text("MetaExtra")}");
                Check($"ru {x.Tab}: tabs, title, status, primary, Settings and the card in Russian", ok);
                Click("SettingsButton");
                Check($"ru {x.Tab}: Settings rows in Russian", ButtonText("OpenLogs") == "Открыть папку журналов" && ButtonText("ResetPad") == "Сбросить привязки геймпада…"
                    && ButtonText("SettingsBack") == "Назад", ButtonText("OpenLogs"));
                Click("SettingsBack");
            }
            // HP2's tab is in the launcher's language over an English HP2 (buttons author 2026-12-19, pages 2026-12-20)
            Click("TabHp2");
            Check("ru TabHp2: New Game / Load Game buttons in the launcher's language", ButtonText("Hp2NewGame") == "Новая игра" && ButtonText("Hp2LoadGame") == "Загрузить игру",
                ButtonText("Hp2NewGame") + "|" + ButtonText("Hp2LoadGame"));
            Click("Hp2NewGame");
            Check("ru TabHp2: the New Game page in the launcher's language (author 2026-12-20)", w.GetLogicalDescendants().OfType<TextBlock>().Any(t => t.Text == "Новая игра")
                && w.GetLogicalDescendants().OfType<TextBlock>().Any(t => t.Text == "Чтобы начать НОВУЮ игру, выберите ячейку для сохранения.")
                && !w.GetLogicalDescendants().OfType<TextBlock>().Any(t => t.Text is "New Game" or "Empty" || (t.Text ?? "").EndsWith("- Empty")) && Find<Button>(w, "Hp2Back") != null,
                string.Join("|", w.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text).Where(t => !string.IsNullOrEmpty(t)).Take(40)));
            Click("Hp2Back");
            fired.Add("redesign:ru");
            w.Close();

            // the UI language choice: written to launcher-language.txt beside the game data, the texts follow
            Tr.Fixed = null;
            w = new MainWindow(g, tmp, "1.4.0", false); w.Show(); Dispatcher.UIThread.RunJobs();
            Click("SettingsButton");
            Find<ComboBox>(w, "UiLanguage").SelectedIndex = 2; Dispatcher.UIThread.RunJobs();
            Check("ui language: Русский chosen -> saved, the window in Russian", File.ReadAllText(Path.Combine(tmp, Tr.FileName)).Trim() == "ru" && Tr.Lang == "ru"
                && ButtonText("SettingsButton") == "Настройки" && ButtonText("OpenLogs") == "Открыть папку журналов");
            Find<ComboBox>(w, "UiLanguage").SelectedIndex = 1; Dispatcher.UIThread.RunJobs();
            Check("ui language: English chosen -> saved, the window in English", File.ReadAllText(Path.Combine(tmp, Tr.FileName)).Trim() == "en" && Tr.Lang == "en"
                && ButtonText("SettingsButton") == "Settings" && ButtonText("OpenLogs") == "Open Logs Folder");
            Find<ComboBox>(w, "UiLanguage").SelectedIndex = 0; Dispatcher.UIThread.RunJobs();
            Check("ui language: System -> the choice file removed", !File.Exists(Path.Combine(tmp, Tr.FileName)));
            fired.Add("redesign:uilanguage");
            // the Settings list: System, then each language in its own name (DECISIONS 2026-12-18); Deutsch chosen -> "de" saved
            var labels = Find<ComboBox>(w, "UiLanguage").ItemsSource.Cast<string>().ToArray();
            Seq("ui language: the list in each language's own name", new[] { "System", "English", "Русский", "Deutsch", "Español", "Français", "Italiano", "Polski", "Português" }, labels);
            Find<ComboBox>(w, "UiLanguage").SelectedIndex = 3; Dispatcher.UIThread.RunJobs();
            Check("ui language: Deutsch chosen -> \"de\" saved, the window in German", File.ReadAllText(Path.Combine(tmp, Tr.FileName)).Trim() == "de" && Tr.Lang == "de"
                && ButtonText("SettingsButton") == "Einstellungen" && ButtonText("OpenLogs") == "Protokollordner öffnen" && Find<ComboBox>(w, "UiLanguage").ItemsSource.Cast<string>().First() == "Systemsprache");
            w.Close();
            // a saved code reopens in that language; a file this launcher does not know (another version's) is the system's
            Tr.Apply(Tr.Saved(tmp)); Check("ui language: the saved \"de\" read back", Tr.Lang == "de");
            File.WriteAllText(Path.Combine(tmp, Tr.FileName), "xx"); Check("ui language: an unknown saved code -> the system's", Tr.Saved(tmp) == null);
            File.Delete(Path.Combine(tmp, Tr.FileName));
            // the system's language: the primary code among the UI languages, else English (Tr.Primary: LANG / LANGUAGE forms)
            foreach (var (env, code) in new[] { ("pt_BR.UTF-8", "pt"), ("de_DE", "de"), ("pl", "pl"), ("fr:en", "fr"), ("es-MX", "es"), ("it_IT@euro", "it"),
                         ("ru_RU.UTF-8", "ru"), ("nl_NL.UTF-8", "en"), ("C.UTF-8", "en"), ("POSIX", "en"), ("EN_us", "en") })
                Eq("ui language: system " + env, code, Tr.Primary(env));

            // each new UI language on each tab: the tabs, the game's official title, the status, the primary button, Settings
            foreach (var (code, title1, title2, title3, ready, play, settings, saved0, openLogs) in new[]
            {
                ("fr", "Harry Potter à l'école des sorciers", "Harry Potter et la Chambre des Secrets", "Harry Potter et le Prisonnier d'Azkaban", "Prêt à jouer", "Jouer", "Paramètres", "0 partie sauvegardée", "Ouvrir le dossier des journaux"),
                ("de", "Harry Potter und der Stein der Weisen", "Harry Potter und die Kammer des Schreckens", "Harry Potter und der Gefangene von Askaban", "Spielbereit", "Spielen", "Einstellungen", "0 gespeicherte Spiele", "Protokollordner öffnen"),
                ("it", "Harry Potter e la Pietra Filosofale", "Harry Potter e la Camera dei Segreti", "Harry Potter e il Prigioniero di Azkaban", "Pronto per giocare", "Gioca", "Impostazioni", "0 partite salvate", "Apri cartella dei registri"),
                ("es", "Harry Potter y la Piedra Filosofal", "Harry Potter y la Cámara Secreta", "Harry Potter y el Prisionero de Azkaban", "Listo para jugar", "Jugar", "Ajustes", "0 partidas guardadas", "Abrir carpeta de registros"),
                ("pt", "Harry Potter e a Pedra Filosofal", "Harry Potter e a Câmara Secreta", "Harry Potter e o Prisioneiro de Azkaban", "Pronto para jogar", "Jogar", "Configurações", "0 jogo salvo", "Abrir pasta de registros"),
                ("pl", "Harry Potter i Kamień Filozoficzny", "Harry Potter i Komnata Tajemnic", "Harry Potter i więzień Azkabanu", "Gotowe do gry", "Graj", "Ustawienia", "0 zapisanych gier", "Otwórz folder dzienników"),
            })
            {
                Tr.Fixed = code;
                w = new MainWindow(g, tmp, "1.4.0", false); w.Show(); Dispatcher.UIThread.RunJobs();
                foreach (var (tab, title) in new[] { ("TabHp1", title1), ("TabHp2", title2), ("TabHp3", title3) })
                {
                    Click(tab);
                    var primary = tab == "TabHp1" ? ButtonText("PlayButton") : tab == "TabHp3" ? ButtonText("Hp3Play") : null;
                    bool ok = TabText("TabHp1") == "Harry Potter 1" && TabText("TabHp3") == "Harry Potter 3" && Text("Title") == title && Text("Status") == ready
                        && (tab == "TabHp2" ? Text("MetaExtra") == saved0 : primary == play) && ButtonText("SettingsButton") == settings;
                    Console.WriteLine($"branch {code}:{tab} title={Text("Title")} status={Text("Status")} primary={primary} meta={Text("MetaExtra")}");
                    Check($"{code} {tab}: title, status, primary or saved games, Settings", ok);
                    Click("SettingsButton");
                    Check($"{code} {tab}: Settings rows", ButtonText("OpenLogs") == openLogs, ButtonText("OpenLogs"));
                    Click("SettingsBack");
                }
                w.Close();
            }
            fired.Add("redesign:languages");
        }
        finally { Tr.Fixed = "en"; Tr.Apply(null); Hp3Release.Available = hp3Default; Directory.Delete(tmp, true); }
    }
}

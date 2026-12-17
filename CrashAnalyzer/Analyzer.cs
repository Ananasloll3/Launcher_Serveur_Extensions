using System.Text.RegularExpressions;

namespace Lsx.CrashAnalyzer
{
    /// <summary>Une cause trouvée, expliquée simplement.</summary>
    public class Diagnosis
    {
        /// <summary>Identifiant de la règle (erreurs reconnues pendant que le serveur tourne).</summary>
        public string Id { get; set; }
        /// <summary>Phrase courte : ce qui s'est passé.</summary>
        public string Title { get; set; }
        /// <summary>Explication en une ou deux phrases.</summary>
        public string Explanation { get; set; }
        /// <summary>Ce qu'il faut faire, étape par étape.</summary>
        public List<string> Fix { get; set; } = new List<string>();
        /// <summary>La ligne de la console qui l'a révélé.</summary>
        public string Evidence { get; set; }
        /// <summary>Plus petit = plus sûr / plus important.</summary>
        public int Priority { get; set; } = 50;
    }

    /// <summary>
    /// Règles de diagnostic : console du serveur (et rapport de crash Minecraft s'il y en a un).
    /// Chaque règle cherche une signature connue et donne l'explication et la solution.
    /// </summary>
    public static class Analyzer
    {
        public static List<Diagnosis> Analyze(IReadOnlyList<string> lines, string crashReport, int exitCode, bool isMinecraft)
        {
            var all = new List<string>(lines ?? new List<string>());
            if (!string.IsNullOrEmpty(crashReport)) all.AddRange(crashReport.Replace("\r", "").Split('\n'));
            var found = new List<Diagnosis>();
            void Add(Diagnosis d) { if (d != null && !found.Any(f => f.Title == d.Title)) found.Add(d); }

            Add(JavaVersion(all));
            Add(OutOfMemory(all));
            Add(PortInUse(all));
            Add(WorldLocked(all));
            Add(Eula(all));
            Add(FabricDependencies(all));
            Add(ForgeDependencies(all));
            Add(ClientOnlyMod(all));
            Add(DuplicateMods(all));
            Add(MixinFailure(all));
            Add(PluginDependency(all));
            Add(PluginApiVersion(all));
            Add(CorruptedWorld(all));
            Add(Watchdog(all));
            Add(MissingLibrary(all));
            Add(WineProblem(all));
            Add(WindowsCode(exitCode));
            Add(LinuxSignal(exitCode, found.Count == 0));
            if (found.Count == 0) Add(GenericException(all, crashReport));
            return found.OrderBy(d => d.Priority).ToList();
        }

        private static string Find(List<string> lines, Regex r, out Match match)
        {
            foreach (var l in lines)
            {
                var m = r.Match(l);
                if (m.Success) { match = m; return l.Trim(); }
            }
            match = null;
            return null;
        }

        private static string Short(string line) { return line == null ? null : line.Length > 300 ? line.Substring(0, 300) + "…" : line; }

        // ───────── Java ─────────

        private static readonly Regex ClassVersion = new Regex(@"class file version (\d+)(?:\.\d+)?\)?.*?(?:up to|versions up to) (\d+)", RegexOptions.Compiled);
        private static readonly Regex RequiresJava = new Regex(@"(?:requires|needs|built for|compiled for) (?:running the server with |at least )?Java (\d+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static Diagnosis JavaVersion(List<string> lines)
        {
            Match m;
            string line = Find(lines, ClassVersion, out m);
            int needed = 0, current = 0;
            if (line != null)
            {
                needed = int.Parse(m.Groups[1].Value) - 44;
                current = int.Parse(m.Groups[2].Value) - 44;
            }
            else
            {
                line = Find(lines, RequiresJava, out m);
                if (line == null || !(line.Contains("Java") && (line.Contains("UnsupportedClassVersion") || line.Contains("Minecraft") || line.Contains("server") || line.Contains("Unsupported Java"))))
                    return null;
                needed = int.Parse(m.Groups[1].Value);
            }
            return new Diagnosis
            {
                Priority = 1,
                Title = "Mauvaise version de Java",
                Explanation = "Ce serveur (ou un de ses mods/plugins) a besoin de Java " + needed
                              + (current > 0 ? ", mais il tourne avec Java " + current : "") + ".",
                Fix =
                {
                    "Onglet Paramètres → Java : choisis Java " + needed + " (le launcher peut le télécharger tout seul au démarrage).",
                    "Puis redémarre le serveur.",
                },
                Evidence = Short(line),
            };
        }

        private static Diagnosis OutOfMemory(List<string> lines)
        {
            Match m;
            string line = Find(lines, new Regex(@"java\.lang\.OutOfMemoryError|Out of memory|There is insufficient memory|Cannot allocate memory|Could not reserve enough space", RegexOptions.IgnoreCase), out m);
            if (line == null) return null;
            bool tooBig = line.Contains("reserve enough space") || line.Contains("insufficient memory") || line.Contains("Cannot allocate");
            return new Diagnosis
            {
                Priority = 2,
                Title = tooBig ? "Pas assez de mémoire sur la machine" : "Le serveur a manqué de mémoire (RAM)",
                Explanation = tooBig
                    ? "La machine n'a pas pu donner au serveur la mémoire demandée (RAM max trop grande, ou d'autres programmes en utilisent déjà beaucoup)."
                    : "Le serveur a utilisé toute la mémoire qui lui est donnée. Ça arrive avec beaucoup de mods, de joueurs ou de zones chargées.",
                Fix = tooBig
                    ? new List<string> { "Onglet Paramètres → baisse la RAM max du serveur.", "Ferme les autres serveurs ou programmes gourmands, puis redémarre." }
                    : new List<string> { "Onglet Paramètres → augmente la RAM max (par ex. +2 Go), sans dépasser ce que la machine possède.", "Si ça revient souvent : retire les mods les plus lourds ou réduis la distance d'affichage (view-distance)." },
                Evidence = Short(line),
            };
        }

        private static Diagnosis PortInUse(List<string> lines)
        {
            Match m;
            string line = Find(lines, new Regex(@"FAILED TO BIND TO PORT|Address already in use|BindException|port .* (?:is )?already in use|Failed to bind", RegexOptions.IgnoreCase), out m);
            if (line == null) return null;
            string all = string.Join("\n", lines);
            var port = Regex.Match(all, @"(?:server on|Starting .* on) \*?:?(\d{4,5})", RegexOptions.IgnoreCase);
            if (!port.Success) port = Regex.Match(all, @"port\D{0,20}(\d{4,5})", RegexOptions.IgnoreCase);
            return new Diagnosis
            {
                Priority = 3,
                Title = "Port déjà utilisé",
                Explanation = "Le port" + (port.Success ? " " + port.Groups[1].Value : "") + " est déjà pris par un autre serveur ou programme : deux serveurs ne peuvent pas écouter sur le même port.",
                Fix =
                {
                    "Arrête l'autre serveur qui utilise ce port, ou change le port de celui-ci (onglet Paramètres).",
                    "Si un ancien serveur est resté bloqué, redémarre la machine.",
                },
                Evidence = Short(line),
            };
        }

        private static Diagnosis WorldLocked(List<string> lines)
        {
            Match m;
            string line = Find(lines, new Regex(@"DirectoryLock|session\.lock|already locked|LockException|verrouill[ée] une partie|locked a portion of the file", RegexOptions.IgnoreCase), out m);
            if (line == null) return null;
            return new Diagnosis
            {
                Priority = 3,
                Title = "Le monde est déjà ouvert par un autre programme",
                Explanation = "Un autre programme tient le monde ouvert : le plus souvent, un ancien lancement de ce même serveur resté en arrière-plan "
                    + "(le launcher a été fermé sans l'arrêter). Deux serveurs ne peuvent pas utiliser le même monde en même temps.",
                Fix =
                {
                    "Ouvre le Gestionnaire des tâches (Ctrl+Maj+Échap), onglet Détails : termine le java.exe qui reste, puis redémarre le serveur.",
                    "Sinon, redémarre simplement le PC.",
                    "Si tu as copié ce serveur, vérifie que la copie n'est pas lancée en même temps sur le même dossier.",
                },
                Evidence = Short(line),
            };
        }

        private static Diagnosis Eula(List<string> lines)
        {
            Match m;
            string line = Find(lines, new Regex(@"You need to agree to the EULA", RegexOptions.IgnoreCase), out m);
            if (line == null) return null;
            return new Diagnosis
            {
                Priority = 3,
                Title = "EULA de Minecraft pas acceptée",
                Explanation = "Minecraft demande d'accepter son contrat d'utilisation avant de lancer un serveur.",
                Fix = { "Démarre le serveur depuis le launcher : il propose d'accepter l'EULA (ou mets eula=true dans eula.txt)." },
                Evidence = Short(line),
            };
        }

        // ───────── Mods ─────────

        private static Diagnosis FabricDependencies(List<string> lines)
        {
            int start = lines.FindIndex(l => l.Contains("Incompatible mods found!") || l.Contains("Incompatible mod set!") || l.Contains("Mod resolution failed"));
            if (start < 0) return null;
            var details = new List<string>();
            for (int i = start + 1; i < lines.Count && i < start + 40 && details.Count < 6; i++)
            {
                string l = lines[i].Trim();
                var mm = Regex.Match(l, @"^-\s*(?:Mod|Install|Replace|Remove|Upgrade|Downgrade)\b.*", RegexOptions.IgnoreCase);
                if (mm.Success) details.Add(Translate(mm.Value.TrimStart('-', ' ')));
            }
            return new Diagnosis
            {
                Priority = 1,
                Title = "Mods incompatibles ou manquants (Fabric)",
                Explanation = "Fabric refuse de démarrer : un mod demande un autre mod (ou une autre version) qui n'est pas là.",
                Fix = details.Count > 0
                    ? details.Concat(new[] { "Onglet Mods : installe ou mets à jour ce qui manque (les dépendances s'installent avec)." }).ToList()
                    : new List<string> { "Regarde dans la console les lignes sous « Incompatible mods found! » : elles disent quoi installer ou remplacer.", "Onglet Mods : installe ou mets à jour ce qui manque." },
                Evidence = Short(lines[start]),
            };
        }

        /// <summary>Quelques tournures de Fabric en français, le reste est gardé tel quel.</summary>
        private static string Translate(string s)
        {
            s = Regex.Replace(s, @"^Install (.+?), version (.+?) or later\.?$", "Installe $1 (version $2 ou plus récente).");
            s = Regex.Replace(s, @"^Install (.+?), any version\.?$", "Installe $1 (n'importe quelle version).");
            s = Regex.Replace(s, @"^Replace mod '(.+?)' \((.+?)\) (\S+) with version (.+?)\.?$", "Remplace $1 ($3) par la version $4.");
            s = Regex.Replace(s, @"^Remove mod '(.+?)' \((.+?)\).*$", "Retire le mod $1.");
            s = Regex.Replace(s, @"^Mod '(.+?)' \((.+?)\) (\S+) requires version (.+?) or later of mod '(.+?)' \((.+?)\), which is missing!?$", "Le mod $1 a besoin de $5 (version $4 ou plus récente), qui n'est pas installé.");
            s = Regex.Replace(s, @"^Mod '(.+?)' \((.+?)\) (\S+) requires any version of mod '(.+?)' \((.+?)\), which is missing!?$", "Le mod $1 a besoin de $4, qui n'est pas installé.");
            s = Regex.Replace(s, @"^Mod '(.+?)' \((.+?)\) (\S+) requires (?:version )?(.+?) of (?:mod )?'(.+?)' \((.+?)\), which is missing!?$", "Le mod $1 a besoin de $5 ($4), qui n'est pas installé.");
            s = Regex.Replace(s, @"^Mod '(.+?)' \((.+?)\) (\S+) requires (?:version )?(.+?) of (.+?), but only the wrong version is present: (.+?)!?$", "Le mod $1 a besoin de $5 ($4), mais la version installée est $6.");
            return s;
        }

        private static Diagnosis ForgeDependencies(List<string> lines)
        {
            int start = lines.FindIndex(l => l.Contains("Missing or unsupported mandatory dependencies"));
            if (start < 0) return null;
            var details = new List<string>();
            for (int i = start + 1; i < lines.Count && i < start + 30 && details.Count < 6; i++)
            {
                var mm = Regex.Match(lines[i], @"Mod ID: '([^']+)', Requested by: '([^']+)', Expected range: '([^']*)', Actual version: '([^']*)'");
                if (mm.Success)
                    details.Add("Le mod " + mm.Groups[2].Value + " a besoin de " + mm.Groups[1].Value + " " + mm.Groups[3].Value
                                + (mm.Groups[4].Value == "[MISSING]" ? " (pas installé)." : " (installé : " + mm.Groups[4].Value + ")."));
            }
            return new Diagnosis
            {
                Priority = 1,
                Title = "Mods manquants ou mauvaise version (Forge / NeoForge)",
                Explanation = "Forge refuse de démarrer : des mods demandent d'autres mods (ou d'autres versions).",
                Fix = details.Concat(new[] { "Onglet Mods : installe ou mets à jour ce qui manque." }).ToList(),
                Evidence = Short(lines[start]),
            };
        }

        private static Diagnosis ClientOnlyMod(List<string> lines)
        {
            Match m;
            string line = Find(lines, new Regex(@"net[/.]minecraft[/.]client[/.]|for invalid dist DEDICATED_SERVER|Environment type CLIENT|EnvType\.CLIENT|invalid side|RuntimeDistCleaner", RegexOptions.IgnoreCase), out m);
            if (line == null) return null;
            string mod = ModNear(lines, line);
            return new Diagnosis
            {
                Priority = 4,
                Title = "Mod fait pour le jeu, pas pour un serveur" + (mod != null ? " : " + mod : ""),
                Explanation = (mod != null ? "Le mod « " + mod + " »" : "Un mod") + " ne sert qu'au jeu des joueurs (affichage, menus…) et fait planter un serveur.",
                Fix =
                {
                    "Onglet Mods : retire" + (mod != null ? " « " + mod + " »" : " le mod en cause") + " (les joueurs peuvent le garder de leur côté).",
                    "Astuce : « Plus ▾ → Exporter le modpack client » met de côté ce genre de mods pour les joueurs.",
                },
                Evidence = Short(line),
            };
        }

        /// <summary>Nom du mod cité près de la ligne (fichier .jar, config mixin, « mod 'x' »).</summary>
        private static string ModNear(List<string> lines, string line)
        {
            int i = lines.FindIndex(l => l.Trim() == line);
            for (int k = Math.Max(0, i - 15); k < Math.Min(lines.Count, i + 25); k++)
            {
                var jar = Regex.Match(lines[k], @"mods[/\\]([\w.+\-\[\] ]+?\.jar)");
                if (jar.Success) return jar.Groups[1].Value;
                var mix = Regex.Match(lines[k], @"([\w-]+)\.mixins\.json");
                if (mix.Success) return mix.Groups[1].Value;
                var mod = Regex.Match(lines[k], @"(?:mod|Mod) '([^']+)'|Mod File: .*[/\\]([^/\\]+\.jar)");
                if (mod.Success) return mod.Groups[1].Success && mod.Groups[1].Value.Length > 0 ? mod.Groups[1].Value : mod.Groups[2].Value;
            }
            return null;
        }

        private static Diagnosis DuplicateMods(List<string> lines)
        {
            Match m;
            string line = Find(lines, new Regex(@"Duplicate mods? found|found duplicate mod|Mod ID '([^']+)' from mod files: (.+)|duplicate mod ids", RegexOptions.IgnoreCase), out m);
            if (line == null) return null;
            return new Diagnosis
            {
                Priority = 2,
                Title = "Le même mod est installé deux fois",
                Explanation = "Deux fichiers contiennent le même mod (souvent deux versions différentes).",
                Fix = { "Onglet Mods : garde une seule version du mod (la plus récente) et supprime l'autre." },
                Evidence = Short(line),
            };
        }

        private static Diagnosis MixinFailure(List<string> lines)
        {
            Match m;
            string line = Find(lines, new Regex(@"Mixin apply(?: for mod (\S+))? failed|MixinApplyError|InvalidMixinException|Mixin transformation of .* failed|mixin.*\.json.*failed", RegexOptions.IgnoreCase), out m);
            if (line == null) return null;
            string mod = m.Groups[1].Success ? m.Groups[1].Value : ModNear(lines, line);
            return new Diagnosis
            {
                Priority = 5,
                Title = "Un mod n'est pas compatible" + (mod != null ? " : " + mod : ""),
                Explanation = (mod != null ? "Le mod « " + mod + " »" : "Un mod") + " n'a pas pu se brancher sur le jeu : il n'est pas fait pour cette version de Minecraft, ou il entre en conflit avec un autre mod.",
                Fix =
                {
                    "Onglet Mods : mets ce mod à jour, ou prends la version prévue pour la version de Minecraft du serveur.",
                    "Si ça continue : désactive-le pour vérifier que le serveur redémarre sans lui.",
                },
                Evidence = Short(line),
            };
        }

        // ───────── Plugins ─────────

        private static Diagnosis PluginDependency(List<string> lines)
        {
            Match m;
            string line = Find(lines, new Regex(@"Could not load '?plugins[/\\]([^']+?)'?.*|Unknown/missing dependency plugins: \[([^\]]+)\]|UnknownDependencyException.*?\[([^\]]+)\]", RegexOptions.IgnoreCase), out m);
            if (line == null) return null;
            var dep = Regex.Match(string.Join("\n", lines), @"(?:Unknown/missing dependency plugins|missing dependency plugins?): \[([^\]]+)\]", RegexOptions.IgnoreCase);
            if (!dep.Success) return null;
            var plugin = Regex.Match(string.Join("\n", lines), @"Could not load '?plugins[/\\]([^'\s]+)", RegexOptions.IgnoreCase);
            return new Diagnosis
            {
                Priority = 3,
                Title = "Plugin manquant",
                Explanation = (plugin.Success ? "Le plugin « " + plugin.Groups[1].Value + " »" : "Un plugin") + " a besoin de : " + dep.Groups[1].Value + ".",
                Fix = { "Onglet Plugins : installe " + dep.Groups[1].Value + ", puis redémarre le serveur." },
                Evidence = Short(line),
                // Le serveur continue souvent de tourner : moins prioritaire qu'une vraie cause d'arrêt
            };
        }

        private static Diagnosis PluginApiVersion(List<string> lines)
        {
            Match m;
            string line = Find(lines, new Regex(@"Unsupported API version (\S+)", RegexOptions.IgnoreCase), out m);
            if (line == null) return null;
            var plugin = Regex.Match(string.Join("\n", lines), @"Could not load '?plugins[/\\]([^'\s]+)", RegexOptions.IgnoreCase);
            return new Diagnosis
            {
                Priority = 6,
                Title = "Plugin fait pour une version plus récente de Minecraft",
                Explanation = (plugin.Success ? "Le plugin « " + plugin.Groups[1].Value + " »" : "Un plugin") + " demande Minecraft " + m.Groups[1].Value + " ou plus récent.",
                Fix = { "Onglet Plugins : prends une version plus ancienne du plugin, ou mets le serveur à jour." },
                Evidence = Short(line),
            };
        }

        // ───────── Monde, blocages ─────────

        private static Diagnosis CorruptedWorld(List<string> lines)
        {
            Match m;
            string line = Find(lines, new Regex(@"Exception reading .*region|Couldn't load chunk|Failed to load level|Unable to read level data|Corrupted chunk|level\.dat.*(?:corrupt|EOFException)|Failed to read level data", RegexOptions.IgnoreCase), out m);
            if (line == null) return null;
            return new Diagnosis
            {
                Priority = 4,
                Title = "Le monde semble abîmé",
                Explanation = "Une partie du monde (un chunk ou le fichier level.dat) n'a pas pu être lue. Ça arrive après une coupure de courant ou un arrêt forcé.",
                Fix =
                {
                    "Onglet Sauvegardes : restaure la dernière sauvegarde qui marchait.",
                    "Évite l'arrêt forcé (« kill ») : utilise « Arrêter » pour que le monde soit bien enregistré.",
                },
                Evidence = Short(line),
            };
        }

        private static Diagnosis Watchdog(List<string> lines)
        {
            Match m;
            string line = Find(lines, new Regex(@"A single server tick took|The server has stopped responding|Considering it to be crashed, server will forcibly shutdown", RegexOptions.IgnoreCase), out m);
            if (line == null) return null;
            return new Diagnosis
            {
                Priority = 7,
                Title = "Le serveur s'est figé",
                Explanation = "Le serveur a arrêté de répondre trop longtemps (« Watchdog ») : un mod, un plugin ou une grosse machine dans le monde bloque tout.",
                Fix =
                {
                    "Regarde dans la console les lignes juste après celle-ci : le nom d'un mod ou d'un plugin y apparaît souvent.",
                    "Pour trouver ce qui ralentit : le plugin/mod « spark » (commande /spark profiler).",
                },
                Evidence = Short(line),
            };
        }

        // ───────── Système ─────────

        private static Diagnosis MissingLibrary(List<string> lines)
        {
            Match m;
            string line = Find(lines, new Regex(@"error while loading shared libraries: (\S+?):|cannot open shared object file|(lib[\w.+-]+\.so[\d.]*).*not found", RegexOptions.IgnoreCase), out m);
            if (line == null) return null;
            string lib = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
            string hint = lib.StartsWith("libstdc++", StringComparison.Ordinal) || lib.StartsWith("libgcc", StringComparison.Ordinal) ? "sudo apt install lib32gcc-s1 lib32stdc++6"
                        : lib.StartsWith("libatomic", StringComparison.Ordinal) ? "sudo apt install libatomic1"
                        : lib.StartsWith("libssl", StringComparison.Ordinal) ? "sudo apt install libssl3"
                        : "sudo apt install <paquet qui contient " + lib + ">";
            return new Diagnosis
            {
                Priority = 2,
                Title = "Bibliothèque système manquante" + (lib.Length > 0 ? " : " + lib : ""),
                Explanation = "Le serveur a besoin d'un composant Linux qui n'est pas installé sur la machine.",
                Fix = { "Installe-le, par exemple : " + hint, "Puis redémarre le serveur." },
                Evidence = Short(line),
            };
        }

        private static Diagnosis WineProblem(List<string> lines)
        {
            Match m;
            string line = Find(lines, new Regex(@"^wine: |wine client error|Bad EXE format|wineserver: .*failed|could not load kernel32", RegexOptions.IgnoreCase), out m);
            if (line == null) return null;
            return new Diagnosis
            {
                Priority = 3,
                Title = "Wine n'arrive pas à lancer le serveur",
                Explanation = "Ce jeu n'a pas de serveur Linux : il tourne avec Wine, qui a rencontré un problème.",
                Fix = { "Vérifie que Wine 64 bits est installé : sudo apt install wine wine64 xvfb", "Mets Wine à jour, puis redémarre le serveur." },
                Evidence = Short(line),
            };
        }

        private static Diagnosis WindowsCode(int code)
        {
            switch (unchecked((uint)code))
            {
                case 0xC0000135:
                    return new Diagnosis
                    {
                        Priority = 8,
                        Title = "Composant Windows manquant",
                        Explanation = "Le serveur n'a pas trouvé un fichier .dll dont il a besoin (code 0xC0000135).",
                        Fix = { "Installe « Microsoft Visual C++ Redistributable » (x64, dernière version) depuis le site de Microsoft.", "Si ça ne suffit pas : vérifie les fichiers du jeu avec SteamCMD (onglet Paramètres → Mettre à jour)." },
                    };
                case 0xC0000005:
                    return new Diagnosis
                    {
                        Priority = 9,
                        Title = "Le serveur a planté (erreur mémoire)",
                        Explanation = "Le programme du serveur a fait une erreur grave (code 0xC0000005). Souvent un mod abîmé ou des fichiers du jeu incomplets.",
                        Fix = { "Vérifie les fichiers du jeu (onglet Paramètres → Mettre à jour).", "Si tu as ajouté un mod récemment, retire-le pour tester." },
                    };
            }
            return null;
        }

        private static Diagnosis LinuxSignal(int code, bool nothingElse)
        {
            if (!nothingElse) return null;
            if (code == 137)
                return new Diagnosis
                {
                    Priority = 9,
                    Title = "Le serveur a été arrêté de force par le système",
                    Explanation = "Code 137 : le système a tué le serveur, le plus souvent parce que la machine manquait de mémoire.",
                    Fix = { "Baisse la RAM max des serveurs (onglet Paramètres) pour que leur total tienne dans la mémoire de la machine.", "Tu peux vérifier avec : journalctl -k | grep -i oom" },
                };
            if (code == 139)
                return new Diagnosis
                {
                    Priority = 9,
                    Title = "Le serveur a planté (erreur mémoire)",
                    Explanation = "Code 139 : le programme du serveur a fait une erreur grave. Souvent des fichiers du jeu abîmés ou une bibliothèque incompatible.",
                    Fix = { "Vérifie les fichiers du jeu (onglet Paramètres → Mettre à jour).", "Regarde les dernières lignes de la console." },
                };
            return null;
        }

        private static Diagnosis GenericException(List<string> lines, string report)
        {
            if (!string.IsNullOrEmpty(report))
            {
                var desc = Regex.Match(report, @"Description: (.+)");
                var ex = Regex.Match(report, @"^\s*([\w.$]+(?:Exception|Error)[^\n]*)", RegexOptions.Multiline);
                if (desc.Success || ex.Success)
                    return new Diagnosis
                    {
                        Priority = 20,
                        Title = "Crash de Minecraft" + (desc.Success ? " : " + desc.Groups[1].Value.Trim() : ""),
                        Explanation = "Minecraft a écrit un rapport de crash, sans cause que je reconnais. " + (ex.Success ? "Erreur : " + Short(ex.Groups[1].Value.Trim()) : ""),
                        Fix = { "Regarde le rapport dans le dossier crash-reports (onglet Fichiers) : le nom d'un mod apparaît souvent dans les premières lignes.", "Si tu as ajouté ou mis à jour un mod récemment, retire-le pour tester." },
                        Evidence = ex.Success ? Short(ex.Groups[1].Value.Trim()) : null,
                    };
            }
            string caused = lines.LastOrDefault(l => l.TrimStart().StartsWith("Caused by:", StringComparison.Ordinal));
            string exLine = caused ?? lines.LastOrDefault(l => Regex.IsMatch(l, @"Exception in thread|[\w.]+(?:Exception|Error): "));
            if (exLine == null) return null;
            return new Diagnosis
            {
                Priority = 30,
                Title = "Erreur technique",
                Explanation = "Le serveur s'est arrêté sur une erreur que je ne reconnais pas.",
                Fix = { "Regarde les lignes autour de celle-ci dans la console : le nom d'un mod, d'un plugin ou d'un fichier y apparaît souvent.", "Si le problème vient d'arriver, pense à ce qui a changé (mod ajouté, mise à jour)." },
                Evidence = Short(exLine.Trim()),
            };
        }
    }
}

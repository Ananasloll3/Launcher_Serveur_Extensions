using System.Text.RegularExpressions;

namespace Lsx.CrashAnalyzer
{
    /// <summary>
    /// Erreurs typiques des serveurs (tous les jeux), reconnues dès qu'elles apparaissent dans la console,
    /// sans attendre un plantage. {1}, {2}… sont remplacés par ce que la ligne contient.
    /// </summary>
    public static class GameRules
    {
        private class Rule
        {
            public string Id;
            /// <summary>Jeux concernés (vide = tous).</summary>
            public string[] Profiles = new string[0];
            public Regex Pattern;
            public string Title, Advice;
            /// <summary>Déjà couvert par l'analyse des plantages (pas besoin de le répéter après un crash).</summary>
            public bool Generic;
        }

        private static Rule R(string id, string pattern, string title, string advice, params string[] profiles)
        {
            return new Rule
            {
                Id = id,
                Pattern = new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.Compiled),
                Title = title,
                Advice = advice,
                Profiles = profiles,
                Generic = id == "port" || id == "java-version" || id == "wine",
            };
        }

        private static readonly List<Rule> Rules = new List<Rule>
        {
            // ───── Tous les jeux ─────
            R("port", @"(FAILED TO BIND TO PORT|Address already in use|WSAEADDRINUSE|bind\(\) failed|Failed to bind (?:socket|to)|Perhaps a server is already running on that port)",
              "Port déjà utilisé",
              "Un autre programme (ou une autre copie de ce serveur) utilise le même port. Arrête-le, ou change le port dans Paramètres → Réseau."),
            R("disk", @"(No space left on device|There is not enough space on the disk|ERROR_DISK_FULL)",
              "Disque plein",
              "Libère de la place sur le disque du serveur (vieilles sauvegardes, journaux) puis redémarre."),
            R("vcredist", @"(VCRUNTIME1\d\d(_1)?\.dll|MSVCP1\d\d\.dll|0xc000007b|The code execution cannot proceed because)",
              "Composant Windows manquant (Visual C++)",
              "Installe « Microsoft Visual C++ Redistributable » (versions x64 et x86) depuis le site de Microsoft, puis redémarre le serveur."),
            R("steamclient", @"(steamclient\.so: cannot open shared object|dlopen failed trying to load:\s*\S*steamclient\.so|Unable to load library steamclient)",
              "steamclient.so introuvable",
              "Sous Linux, copie steamclient.so de SteamCMD vers ~/.steam/sdk64/ (mkdir -p ~/.steam/sdk64 && cp <dossier SteamCMD>/linux64/steamclient.so ~/.steam/sdk64/)."),
            R("wine", @"(wine: could not load kernel32\.dll|wine: cannot find L""|wine client error|err:module:import_dll Library)",
              "Problème avec Wine",
              "Wine n'arrive pas à lancer le jeu : mets Wine à jour (version 9 ou plus) et vérifie que le dossier du serveur est complet (onglet Automatisation → Mettre à jour maintenant)."),
            R("java-version", @"(UnsupportedClassVersionError|has been compiled by a more recent version of the Java Runtime)",
              "Java trop ancien pour cette version",
              "Choisis une version de Java plus récente dans Paramètres → Général (Java 21 pour Minecraft 1.20.5 et plus).",
              "minecraft-java", "minecraft-forge", "minecraft-modpack"),

            // ───── Mods ─────
            R("bepinex-deps", @"Could not load \[(.+?)\] because it has missing dependencies",
              "Mod « {1} » : dépendance manquante",
              "Ce mod a besoin d'un autre mod qui n'est pas installé. Réinstalle-le depuis l'onglet Mods : les dépendances sont ajoutées toutes seules."),
            R("bepinex-incompatible", @"Could not load \[(.+?)\] because it is incompatible",
              "Mod « {1} » incompatible",
              "Ce mod n'est pas fait pour cette version du jeu ou entre en conflit avec un autre. Mets-le à jour ou désactive-le dans l'onglet Mods."),
            R("oxide-compile", @"Error while compiling:?\s*(\w+)",
              "Plugin « {1} » : erreur de compilation",
              "Ce plugin n'est plus compatible avec cette version de Rust ou d'Oxide. Mets-le à jour ou retire-le dans l'onglet Plugins."),
            R("oxide-missing", @"(\w+) plugin is missing a dependency|(?:missing|requires) dependenc(?:y|ies)\s*:?\s*(\w+)",
              "Plugin : dépendance manquante",
              "Un plugin a besoin d'un autre plugin. Cherche le nom indiqué dans l'onglet Plugins et installe-le."),

            // ───── Jeux ─────
            R("sotf-port", @"\[Self-Tests\].*?(UDP|TCP)\s+(\w+)\s*\[(\d+)\]\s+is closed",
              "Port {3} ({1}) fermé",
              "Sons of the Forest refuse de démarrer si ce port n'est pas joignable depuis Internet. Ouvre-le sur ta box (Paramètres → Réseau), ou active « Ne pas tester les ports au démarrage » dans l'onglet Configuration si vous jouez en réseau local.",
              "sons-of-the-forest"),
            R("valheim-password", @"(password.*(?:at least|minimum).*5|password must be .*5 characters)",
              "Mot de passe trop court",
              "Valheim exige un mot de passe d'au moins 5 caractères, différent du nom du serveur (Paramètres → Général).",
              "valheim"),
            R("valheim-world", @"(Failed to load world|world file is corrupt|Error loading world)",
              "Monde Valheim illisible",
              "Le fichier du monde semble abîmé. Restaure une sauvegarde (onglet Sauvegardes) ou utilise le fichier .db.old du dossier des mondes.",
              "valheim"),
            R("ark-mods", @"(Failed to (?:download|mount) mod|ModManager: failed)",
              "Mod ARK non téléchargé",
              "Un mod n'a pas pu être téléchargé. Vérifie son numéro dans l'onglet Mods, puis redémarre (le téléchargement est réessayé).",
              "ark-survival-ascended", "ark-survival-evolved"),
            R("factorio-version", @"Map version (\S+) cannot be loaded because it is higher than the game version \((\S+)\)",
              "Sauvegarde d'une version plus récente ({1})",
              "Cette partie a été enregistrée avec Factorio {1}, le serveur est en {2}. Mets le serveur à jour (onglet Automatisation).",
              "factorio"),
            R("7dtd-eac", @"EOS.*(?:failed to initialize|Login failed)|\[EAC\].*(?:failed to initialize|init failed)",
              "Anti-triche ou Epic Online Services en erreur",
              "Le serveur n'arrive pas à joindre les services en ligne. Vérifie la connexion Internet du PC, ou désactive EAC dans l'onglet Configuration pour jouer entre amis.",
              "7-days-to-die"),
            R("palworld-memory", @"(Out of memory|Ran out of memory|OutOfMemory)",
              "Mémoire insuffisante",
              "Palworld consomme beaucoup de mémoire avec le temps : active le redémarrage programmé (onglet Automatisation), toutes les 6 à 12 heures.",
              "palworld"),
            R("ue-memory", @"(Out of memory|Ran out of memory|OutOfMemory)",
              "Mémoire insuffisante",
              "Le serveur a manqué de mémoire. Ferme d'autres programmes, retire des limites trop basses (Paramètres → Limites) ou active un redémarrage programmé.",
              "ark-survival-ascended", "ark-survival-evolved", "satisfactory", "enshrouded", "v-rising", "sons-of-the-forest"),
        };

        /// <summary>Problème reconnu dans cette ligne pour ce jeu, ou null.</summary>
        public static Diagnosis Match(string gameId, string line, bool onlyGameSpecific = false)
        {
            if (string.IsNullOrEmpty(line)) return null;
            foreach (var r in Rules)
            {
                if (onlyGameSpecific && r.Generic) continue;
                if (r.Profiles.Length > 0 && !r.Profiles.Any(p => string.Equals(p, gameId, StringComparison.OrdinalIgnoreCase))) continue;
                var m = r.Pattern.Match(line);
                if (!m.Success) continue;
                return new Diagnosis
                {
                    Id = r.Id,
                    Title = Fill(r.Title, m),
                    Explanation = Fill(r.Advice, m),
                    Evidence = line.Length > 300 ? line.Substring(0, 300) + "…" : line.Trim(),
                    Priority = 20,
                };
            }
            return null;
        }

        /// <summary>Règles propres au jeu, pour compléter l'analyse d'un plantage.</summary>
        public static List<Diagnosis> Analyze(IEnumerable<string> lines, string gameId)
        {
            var found = new List<Diagnosis>();
            foreach (string l in lines)
            {
                var d = Match(gameId, l, true);
                if (d != null && !found.Any(f => f.Id == d.Id)) found.Add(d);
            }
            return found;
        }

        private static string Fill(string text, Match m)
        {
            return Regex.Replace(text, @"\{(\d)\}", x =>
            {
                int i = x.Groups[1].Value[0] - '0';
                return i < m.Groups.Count && m.Groups[i].Success ? m.Groups[i].Value : "";
            });
        }
    }
}

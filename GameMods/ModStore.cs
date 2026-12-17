using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Launcher_Serveur.Sdk;

namespace Lsx.GameMods
{
    /// <summary>Comment ce jeu reçoit ses mods.</summary>
    public class GameInfo
    {
        /// <summary>thunderstore (BepInEx) ou umod (Oxide).</summary>
        public string Kind;
        public string Community;
        /// <summary>Paquet BepInEx du jeu sur Thunderstore.</summary>
        public string Pack;
        /// <summary>Sous Linux, ce serveur tourne avec Wine (jeu Windows seulement).</summary>
        public bool Wine;

        public bool IsUMod { get { return Kind == "umod"; } }

        public static readonly Dictionary<string, GameInfo> Games = new Dictionary<string, GameInfo>(StringComparer.OrdinalIgnoreCase)
        {
            ["valheim"] = new GameInfo { Kind = "thunderstore", Community = "valheim", Pack = "denikson-BepInExPack_Valheim" },
            ["v-rising"] = new GameInfo { Kind = "thunderstore", Community = "v-rising", Pack = "BepInEx-BepInExPack_V_Rising", Wine = true },
            ["rust"] = new GameInfo { Kind = "umod" },
        };

        public static GameInfo For(IServerContext s)
        {
            GameInfo g;
            return s != null && Games.TryGetValue(s.GameId ?? "", out g) ? g : null;
        }
    }

    public class InstalledMod
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Author { get; set; }
        public string Version { get; set; }
        public string Description { get; set; }
        public string Url { get; set; }
        public bool Enabled { get; set; } = true;
        /// <summary>Installé seulement parce qu'un autre mod en a besoin.</summary>
        public bool Dependency { get; set; }
        public List<string> Dependencies { get; set; } = new List<string>();
        public List<string> Tags { get; set; } = new List<string>();
        /// <summary>Oxide : nom du fichier .cs.</summary>
        public string File { get; set; }
    }

    public class InstalledMods
    {
        public string LoaderVersion { get; set; }
        /// <summary>Oxide : installé par l'extension (réinstallé après une mise à jour de Rust).</summary>
        public bool LoaderWanted { get; set; }
        public List<InstalledMod> Mods { get; set; } = new List<InstalledMod>();
    }

    public class SearchResult
    {
        public string Id, Name, Author, Description, Url;
        public long Downloads;
        public List<string> Tags = new List<string>();
    }

    public class PackageInfo
    {
        public string Name, Author, Version, Description, Url, DownloadUrl;
        public List<string> Dependencies = new List<string>();
        public List<string> Tags = new List<string>();
    }

    /// <summary>
    /// Mods des jeux Unity via BepInEx et Thunderstore (Valheim, V Rising), et plugins Oxide/uMod (Rust).
    /// Les fichiers vont dans le dossier du serveur ; la liste de ce qui est installé est dans un petit fichier à côté.
    /// </summary>
    public static class ModStore
    {
        private const string Thunderstore = "https://thunderstore.io";
        private const string UMod = "https://umod.org";
        private const long MaxDownload = 400L * 1024 * 1024;
        private static readonly SemaphoreSlim Gate = new SemaphoreSlim(1, 1);
        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions { WriteIndented = true };

        public static IExtensionHost Host;
        private static bool Windows { get { return Host == null || Host.Platform == "windows"; } }

        // ───────── Fichiers ─────────

        private static string BepInEx(IServerContext s) { return Path.Combine(s.Folder, "BepInEx"); }
        private static string OxideDir(IServerContext s) { return Path.Combine(s.Folder, "oxide"); }

        private static string RecordPath(IServerContext s, GameInfo g)
        {
            return g.IsUMod ? Path.Combine(OxideDir(s), "launcher-plugins.json") : Path.Combine(BepInEx(s), "launcher-mods.json");
        }

        public static InstalledMods Load(IServerContext s, GameInfo g)
        {
            try
            {
                string path = RecordPath(s, g);
                if (File.Exists(path)) return JsonSerializer.Deserialize<InstalledMods>(File.ReadAllText(path)) ?? new InstalledMods();
            }
            catch { }
            return new InstalledMods();
        }

        private static void Save(IServerContext s, GameInfo g, InstalledMods r)
        {
            string path = RecordPath(s, g);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, JsonSerializer.Serialize(r, JsonOptions));
        }

        public static bool LoaderInstalled(IServerContext s, GameInfo g)
        {
            if (g.IsUMod) return File.Exists(Path.Combine(s.Folder, "RustDedicated_Data", "Managed", "Oxide.Rust.dll"));
            string core = Path.Combine(BepInEx(s), "core");
            return File.Exists(Path.Combine(core, "BepInEx.Preloader.dll")) || File.Exists(Path.Combine(core, "BepInEx.Unity.IL2CPP.dll"))
                || File.Exists(Path.Combine(core, "BepInEx.dll"));
        }

        /// <summary>Mods ajoutés à la main (sans l'extension) : nom affiché, chemin relatif.</summary>
        public static List<KeyValuePair<string, string>> ManualMods(IServerContext s, GameInfo g, InstalledMods r)
        {
            var list = new List<KeyValuePair<string, string>>();
            if (g.IsUMod)
            {
                string dir = Path.Combine(OxideDir(s), "plugins");
                if (!Directory.Exists(dir)) return list;
                foreach (string f in Directory.GetFiles(dir, "*.cs"))
                {
                    string name = Path.GetFileName(f);
                    if (r.Mods.Any(m => string.Equals(m.File, name, StringComparison.OrdinalIgnoreCase))) continue;
                    list.Add(new KeyValuePair<string, string>(Path.GetFileNameWithoutExtension(f), name));
                }
                return list;
            }
            string plugins = Path.Combine(BepInEx(s), "plugins");
            if (!Directory.Exists(plugins)) return list;
            foreach (string d in Directory.GetDirectories(plugins))
            {
                string name = Path.GetFileName(d);
                if (r.Mods.Any(m => string.Equals(m.Id, name, StringComparison.OrdinalIgnoreCase))) continue;
                list.Add(new KeyValuePair<string, string>(name, name));
            }
            foreach (string f in Directory.GetFiles(plugins, "*.dll"))
                list.Add(new KeyValuePair<string, string>(Path.GetFileNameWithoutExtension(f), Path.GetFileName(f)));
            return list;
        }

        // ───────── Recherche ─────────

        public static async Task<List<SearchResult>> SearchAsync(GameInfo g, string query, int page, Action<bool> hasMore)
        {
            var list = new List<SearchResult>();
            if (g.IsUMod)
            {
                string url = UMod + "/plugins/search.json?query=" + Uri.EscapeDataString(query ?? "") + "&page=" + page +
                             "&sort=downloads&sortdir=desc&categories%5B%5D=rust&categories%5B%5D=universal";
                var d = JsonNode.Parse(await Host.Http.GetStringAsync(url));
                hasMore(d?["next_page_url"] != null && d["next_page_url"].GetValueKind() != JsonValueKind.Null);
                foreach (var p in d?["data"]?.AsArray() ?? new JsonArray())
                {
                    if (p == null) continue;
                    list.Add(new SearchResult
                    {
                        Id = Str(p["slug"]),
                        Name = Str(p["title"]),
                        Author = Str(p["author"]),
                        Description = Str(p["description"]),
                        Downloads = Long(p["downloads"]),
                        Url = Str(p["url"]),
                    });
                }
                return list;
            }

            string turl = Thunderstore + "/api/cyberstorm/listing/" + Uri.EscapeDataString(g.Community) + "/?ordering=most-downloaded&page=" + page +
                          "&q=" + Uri.EscapeDataString(query ?? "");
            var t = JsonNode.Parse(await Host.Http.GetStringAsync(turl));
            hasMore(t?["next"] != null && t["next"].GetValueKind() != JsonValueKind.Null);
            foreach (var p in t?["results"]?.AsArray() ?? new JsonArray())
            {
                if (p == null) continue;
                var cats = (p["categories"]?.AsArray() ?? new JsonArray()).Select(c => Str(c?["slug"])).ToList();
                if (cats.Contains("modpacks")) continue;
                string id = Str(p["namespace"]) + "-" + Str(p["name"]);
                if (string.Equals(id, g.Pack, StringComparison.OrdinalIgnoreCase)) continue;
                list.Add(new SearchResult
                {
                    Id = id,
                    Name = Pretty(Str(p["name"])),
                    Author = Str(p["namespace"]),
                    Description = Str(p["description"]),
                    Downloads = Long(p["download_count"]),
                    Url = Thunderstore + "/c/" + g.Community + "/p/" + Str(p["namespace"]) + "/" + Str(p["name"]) + "/",
                    Tags = Tags(cats),
                });
            }
            return list;
        }

        /// <summary>« joueurs aussi » / « serveur » d'après les catégories Thunderstore.</summary>
        public static List<string> Tags(List<string> cats)
        {
            var t = new List<string>();
            bool server = cats.Contains("server-side"), client = cats.Contains("client-side");
            if (server && client) t.Add("joueurs aussi");
            else if (server) t.Add("serveur");
            else if (client) t.Add("joueurs seulement");
            if (cats.Contains("libraries")) t.Add("bibliothèque");
            return t;
        }

        public static string Pretty(string name) { return (name ?? "").Replace('_', ' '); }

        // ───────── Actions ─────────

        public static async Task<string> RunAsync(IServerContext s, string action, string id, Action<string> log)
        {
            var g = GameInfo.For(s) ?? throw new InvalidOperationException("Ce jeu n'est pas pris en charge par cette extension.");
            await Gate.WaitAsync();
            try
            {
                switch (action)
                {
                    case "loader": return await InstallLoaderAsync(s, g, log);
                    case "install": return await InstallAsync(s, g, id, false, log);
                    case "update": return await InstallAsync(s, g, id, true, log);
                    case "remove": return Remove(s, g, id);
                    case "enable": return SetEnabled(s, g, id, true);
                    case "disable": return SetEnabled(s, g, id, false);
                    default: throw new InvalidOperationException("Action inconnue : " + action);
                }
            }
            finally { Gate.Release(); }
        }

        /// <summary>Versions plus récentes, par identifiant de mod (et « (chargeur) » pour BepInEx).</summary>
        public static async Task<Dictionary<string, string>> CheckUpdatesAsync(IServerContext s, GameInfo g)
        {
            var r = Load(s, g);
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var tasks = r.Mods.Select(async m =>
            {
                try
                {
                    var latest = g.IsUMod ? await UModInfoAsync(m.Id) : await ThunderstoreInfoAsync(m.Id);
                    if (latest?.Version != null && latest.Version != m.Version) lock (result) result[m.Id] = latest.Version;
                }
                catch { }
            }).ToList();
            if (!g.IsUMod && LoaderInstalled(s, g) && r.LoaderVersion != null)
            {
                tasks.Add(Task.Run(async () =>
                {
                    try
                    {
                        var pack = await ThunderstoreInfoAsync(g.Pack);
                        if (pack != null && pack.Version != r.LoaderVersion) lock (result) result["(chargeur)"] = pack.Version;
                    }
                    catch { }
                }));
            }
            await Task.WhenAll(tasks);
            return result;
        }

        // ───── Chargeur ─────

        public static async Task<string> InstallLoaderAsync(IServerContext s, GameInfo g, Action<string> log)
        {
            if (g.IsUMod)
            {
                string url = "https://github.com/OxideMod/Oxide.Rust/releases/latest/download/" + (Windows ? "Oxide.Rust.zip" : "Oxide.Rust-linux.zip");
                log("Téléchargement d'Oxide…");
                await DownloadAndExtractAsync(s, url, (entry, extract) => extract(Path.Combine(s.Folder, entry)));
                var r = Load(s, g);
                r.LoaderWanted = true;
                Save(s, g, r);
                Directory.CreateDirectory(Path.Combine(OxideDir(s), "plugins"));
                return "Oxide est installé. Il sera actif au prochain démarrage du serveur.";
            }

            var pack = await ThunderstoreInfoAsync(g.Pack) ?? throw new InvalidOperationException("Paquet BepInEx introuvable sur Thunderstore.");
            log("Téléchargement de BepInEx " + pack.Version + "…");
            await DownloadAndExtractAsync(s, pack.DownloadUrl, (entry, extract) =>
            {
                // Le paquet contient un dossier (ex : BepInExPack_Valheim/) à copier dans le dossier du serveur
                int slash = entry.IndexOf('/');
                if (slash <= 0) return;
                if (!entry.Substring(0, slash).StartsWith("BepInExPack", StringComparison.OrdinalIgnoreCase)) return;
                string rest = entry.Substring(slash + 1);
                if (rest.Length == 0) return;
                string target = Path.Combine(s.Folder, rest);
                // Les réglages de BepInEx déjà modifiés sont gardés
                if (rest.StartsWith("BepInEx/config/", StringComparison.OrdinalIgnoreCase) && File.Exists(target)) return;
                extract(target);
            });
            var rec = Load(s, g);
            rec.LoaderVersion = pack.Version;
            Save(s, g, rec);
            Directory.CreateDirectory(Path.Combine(BepInEx(s), "plugins"));
            return "BepInEx " + pack.Version + " est installé. Il sera actif au prochain démarrage du serveur.";
        }

        // ───── Installation ─────

        private static async Task<string> InstallAsync(IServerContext s, GameInfo g, string id, bool update, Action<string> log)
        {
            if (string.IsNullOrWhiteSpace(id)) throw new InvalidOperationException("Mod inconnu.");
            if (g.IsUMod) return await InstallUModAsync(s, g, id, log);

            if (!LoaderInstalled(s, g)) await InstallLoaderAsync(s, g, log);
            var added = new List<string>();
            await InstallThunderstoreAsync(s, g, id, update, false, added, new HashSet<string>(StringComparer.OrdinalIgnoreCase), log);
            if (added.Count == 0) return "Déjà installé et à jour.";
            return (update ? "Mis à jour : " : "Installé : ") + string.Join(", ", added) + ". Actif au prochain démarrage du serveur.";
        }

        private static async Task InstallThunderstoreAsync(IServerContext s, GameInfo g, string id, bool update, bool asDependency,
            List<string> added, HashSet<string> seen, Action<string> log)
        {
            if (!seen.Add(id)) return;
            var info = await ThunderstoreInfoAsync(id) ?? throw new InvalidOperationException("Mod introuvable sur Thunderstore : " + id);

            // Les dépendances d'abord (le paquet BepInEx est le chargeur, géré à part)
            foreach (string dep in info.Dependencies)
            {
                string depId = WithoutVersion(dep);
                if (depId.IndexOf("BepInExPack", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                var existing = Load(s, g).Mods.FirstOrDefault(m => string.Equals(m.Id, depId, StringComparison.OrdinalIgnoreCase));
                if (existing != null && !update) continue;
                await InstallThunderstoreAsync(s, g, depId, update && existing != null, true, added, seen, log);
            }

            var r = Load(s, g);
            var current = r.Mods.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase));
            if (current != null && current.Version == info.Version) return;

            log((current == null ? "Installation de " : "Mise à jour de ") + Pretty(info.Name) + " " + info.Version + "…");
            bool enabled = current == null || current.Enabled;
            string pluginDir = Path.Combine(BepInEx(s), enabled ? "plugins" : "plugins_desactives", id);
            string patcherDir = Path.Combine(BepInEx(s), "patchers", id);
            // Une mise à jour remplace les fichiers du mod (ses réglages dans BepInEx/config sont gardés)
            if (Directory.Exists(pluginDir)) Directory.Delete(pluginDir, true);
            if (Directory.Exists(patcherDir)) Directory.Delete(patcherDir, true);

            await DownloadAndExtractAsync(s, info.DownloadUrl, (entry, extract) =>
            {
                string e = entry;
                if (e.StartsWith("BepInEx/", StringComparison.OrdinalIgnoreCase)) e = e.Substring("BepInEx/".Length);
                if (e.Length == 0) return;
                string lower = e.ToLowerInvariant();
                if (!lower.Contains('/') && (lower == "manifest.json" || lower == "icon.png" || lower.StartsWith("readme") ||
                                             lower.StartsWith("changelog") || lower.StartsWith("license"))) return;
                string target;
                if (lower.StartsWith("plugins/")) target = Path.Combine(pluginDir, e.Substring(8));
                else if (lower.StartsWith("patchers/")) target = Path.Combine(patcherDir, e.Substring(9));
                else if (lower.StartsWith("config/"))
                {
                    target = Path.Combine(BepInEx(s), "config", e.Substring(7));
                    if (File.Exists(target)) return; // réglages déjà personnalisés
                }
                else if (lower.StartsWith("core/")) return; // jamais toucher au cœur de BepInEx
                else target = Path.Combine(pluginDir, e);
                extract(target);
            });

            r = Load(s, g);
            r.Mods.RemoveAll(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase));
            r.Mods.Add(new InstalledMod
            {
                Id = id,
                Name = Pretty(info.Name),
                Author = info.Author,
                Version = info.Version,
                Description = info.Description,
                Url = info.Url,
                Enabled = enabled,
                Dependency = current != null ? current.Dependency : asDependency,
                Dependencies = info.Dependencies.Select(WithoutVersion).Where(d => d.IndexOf("BepInExPack", StringComparison.OrdinalIgnoreCase) < 0).ToList(),
                Tags = info.Tags,
            });
            Save(s, g, r);
            added.Add(Pretty(info.Name) + " " + info.Version);
        }

        private static async Task<string> InstallUModAsync(IServerContext s, GameInfo g, string slug, Action<string> log)
        {
            if (!LoaderInstalled(s, g)) await InstallLoaderAsync(s, g, log);
            var info = await UModInfoAsync(slug) ?? throw new InvalidOperationException("Plugin introuvable sur uMod : " + slug);
            string file = Path.GetFileName(new Uri(info.DownloadUrl).AbsolutePath);
            if (!file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Ce plugin ne se télécharge pas directement : installe-le depuis sa page.");
            var r = Load(s, g);
            var current = r.Mods.FirstOrDefault(m => string.Equals(m.Id, slug, StringComparison.OrdinalIgnoreCase));
            if (current != null && current.Version == info.Version) return "Déjà installé et à jour.";
            bool enabled = current == null || current.Enabled;
            string dir = Path.Combine(OxideDir(s), enabled ? "plugins" : "plugins_desactives");
            Directory.CreateDirectory(dir);
            log((current == null ? "Installation de " : "Mise à jour de ") + info.Name + " " + info.Version + "…");
            string temp = Path.Combine(dir, file + ".tmp");
            await DownloadAsync(info.DownloadUrl, temp);
            string target = Path.Combine(dir, file);
            if (File.Exists(target)) File.Delete(target);
            File.Move(temp, target);
            r.Mods.RemoveAll(m => string.Equals(m.Id, slug, StringComparison.OrdinalIgnoreCase));
            r.Mods.Add(new InstalledMod
            {
                Id = slug, Name = info.Name, Author = info.Author, Version = info.Version, Description = info.Description,
                Url = info.Url, Enabled = enabled, File = file,
            });
            Save(s, g, r);
            return (current == null ? "Installé : " : "Mis à jour : ") + info.Name + " " + info.Version +
                   (s.IsRunning ? ". Oxide le charge tout de suite, sans redémarrage." : ".");
        }

        // ───── Retirer / activer ─────

        private static string Remove(IServerContext s, GameInfo g, string id)
        {
            if (id.StartsWith("file:"))
            {
                string name = id.Substring(5);
                if (name.Contains('/') || name.Contains('\\') || name.Contains("..")) throw new InvalidOperationException("Nom invalide.");
                string path = g.IsUMod ? Path.Combine(OxideDir(s), "plugins", name) : Path.Combine(BepInEx(s), "plugins", name);
                if (Directory.Exists(path)) Directory.Delete(path, true);
                else if (File.Exists(path)) File.Delete(path);
                return "Retiré : " + name + ".";
            }
            var r = Load(s, g);
            var m = r.Mods.FirstOrDefault(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase));
            if (m == null) return "Déjà retiré.";
            if (g.IsUMod)
            {
                foreach (string d in new[] { "plugins", "plugins_desactives" })
                {
                    string f = Path.Combine(OxideDir(s), d, m.File ?? "");
                    if (m.File != null && File.Exists(f)) File.Delete(f);
                }
            }
            else
            {
                foreach (string d in new[] { Path.Combine(BepInEx(s), "plugins", m.Id), Path.Combine(BepInEx(s), "plugins_desactives", m.Id), Path.Combine(BepInEx(s), "patchers", m.Id) })
                    if (Directory.Exists(d)) Directory.Delete(d, true);
            }
            r.Mods.Remove(m);
            // Dépendances qui ne servent plus : retirées aussi
            var orphans = r.Mods.Where(o => o.Dependency && !r.Mods.Any(x => x.Dependencies.Contains(o.Id))).ToList();
            Save(s, g, r);
            foreach (var o in orphans) Remove(s, g, o.Id);
            return "Retiré : " + m.Name + (orphans.Count > 0 ? " (et " + string.Join(", ", orphans.Select(o => o.Name)) + ", inutile sans lui)" : "") + ". Ses réglages sont gardés.";
        }

        private static string SetEnabled(IServerContext s, GameInfo g, string id, bool enabled)
        {
            var r = Load(s, g);
            var m = r.Mods.FirstOrDefault(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase)) ?? throw new InvalidOperationException("Mod introuvable.");
            if (m.Enabled == enabled) return null;
            string from = enabled ? "plugins_desactives" : "plugins", to = enabled ? "plugins" : "plugins_desactives";
            if (g.IsUMod)
            {
                string src = Path.Combine(OxideDir(s), from, m.File), dst = Path.Combine(OxideDir(s), to, m.File);
                Directory.CreateDirectory(Path.GetDirectoryName(dst));
                if (File.Exists(src)) { if (File.Exists(dst)) File.Delete(dst); File.Move(src, dst); }
            }
            else
            {
                string src = Path.Combine(BepInEx(s), from, m.Id), dst = Path.Combine(BepInEx(s), to, m.Id);
                Directory.CreateDirectory(Path.GetDirectoryName(dst));
                if (Directory.Exists(src)) { if (Directory.Exists(dst)) Directory.Delete(dst, true); Directory.Move(src, dst); }
            }
            m.Enabled = enabled;
            Save(s, g, r);
            return (enabled ? "Activé : " : "Désactivé : ") + m.Name + ".";
        }

        // ───────── Au démarrage ─────────

        /// <summary>
        /// Oxide effacé par une mise à jour de Rust : réinstallé. BepInEx sous Linux : variables d'environnement
        /// (script start_server_bepinex.sh du paquet) ; avec Wine, la DLL winhttp de BepInEx passe avant celle de Windows.
        /// </summary>
        public static async Task BeforeStartAsync(IServerContext s)
        {
            var g = GameInfo.For(s);
            if (g == null) return;
            if (g.IsUMod)
            {
                var r = Load(s, g);
                if (!r.LoaderWanted || LoaderInstalled(s, g)) return;
                s.Info("Oxide a été effacé par une mise à jour de Rust : réinstallation…");
                await Gate.WaitAsync();
                try { await InstallLoaderAsync(s, g, m => s.Info(m)); }
                finally { Gate.Release(); }
                return;
            }
            if (Windows || !LoaderInstalled(s, g)) return;
            if (g.Wine)
            {
                s.LaunchEnvironment["WINEDLLOVERRIDES"] = "$WINEDLLOVERRIDES;winhttp=n,b";
                return;
            }
            string script = Path.Combine(s.Folder, "start_server_bepinex.sh");
            if (!File.Exists(script)) return;
            foreach (string raw in File.ReadAllLines(script))
            {
                var m = Regex.Match(raw.Trim(), "^export\\s+([A-Za-z_][A-Za-z0-9_]*)=(.*)$");
                if (!m.Success || m.Groups[1].Value == "SteamAppId") continue;
                string key = m.Groups[1].Value, value = m.Groups[2].Value.Trim().Trim('"');
                // Variable déjà donnée plus haut dans le script (ex : LD_LIBRARY_PATH deux fois) : on enchaîne
                string before;
                if (s.LaunchEnvironment.TryGetValue(key, out before))
                    value = value.Replace("${" + key + "}", before).Replace("$" + key, before);
                // Le launcher remplace ensuite « $NOM » par la valeur déjà prévue pour le serveur
                s.LaunchEnvironment[key] = value;
            }
        }

        // ───────── API ─────────

        public static async Task<PackageInfo> ThunderstoreInfoAsync(string id)
        {
            int dash = id.IndexOf('-');
            if (dash <= 0) return null;
            string ns = id.Substring(0, dash), name = id.Substring(dash + 1);
            using (var resp = await Host.Http.GetAsync(Thunderstore + "/api/experimental/package/" + Uri.EscapeDataString(ns) + "/" + Uri.EscapeDataString(name) + "/"))
            {
                if ((int)resp.StatusCode == 404) return null;
                resp.EnsureSuccessStatusCode();
                var d = JsonNode.Parse(await resp.Content.ReadAsStringAsync());
                var latest = d?["latest"];
                if (latest == null) return null;
                var cats = new List<string>();
                foreach (var l in d["community_listings"]?.AsArray() ?? new JsonArray())
                    foreach (var c in l?["categories"]?.AsArray() ?? new JsonArray())
                        cats.Add(Str(c).ToLowerInvariant().Replace(' ', '-'));
                return new PackageInfo
                {
                    Name = Str(latest["name"]),
                    Author = Str(latest["namespace"]),
                    Version = Str(latest["version_number"]),
                    Description = Str(latest["description"]),
                    Url = Str(d["package_url"]),
                    DownloadUrl = Str(latest["download_url"]),
                    Dependencies = (latest["dependencies"]?.AsArray() ?? new JsonArray()).Select(x => Str(x)).ToList(),
                    Tags = Tags(cats),
                };
            }
        }

        public static async Task<PackageInfo> UModInfoAsync(string slug)
        {
            if (!Regex.IsMatch(slug ?? "", "^[a-z0-9-]+$")) return null;
            using (var resp = await Host.Http.GetAsync(UMod + "/plugins/" + slug + ".json"))
            {
                if ((int)resp.StatusCode == 404) return null;
                resp.EnsureSuccessStatusCode();
                var d = JsonNode.Parse(await resp.Content.ReadAsStringAsync());
                return new PackageInfo
                {
                    Name = Str(d?["title"]) ?? Str(d?["name"]),
                    Author = Str(d?["author"]),
                    Version = Str(d?["latest_release_version"]),
                    Description = Str(d?["description"]),
                    Url = Str(d?["url"]),
                    DownloadUrl = Str(d?["download_url"]),
                };
            }
        }

        private static string Str(JsonNode n)
        {
            if (n == null) return null;
            return n.GetValueKind() == JsonValueKind.String ? n.GetValue<string>() : n.ToJsonString();
        }

        private static long Long(JsonNode n)
        {
            try { return n == null ? 0 : n.GetValue<long>(); } catch { long v; return long.TryParse(Str(n), out v) ? v : 0; }
        }

        private static string WithoutVersion(string dep)
        {
            // « Namespace-Name-1.2.3 » → « Namespace-Name »
            var m = Regex.Match(dep ?? "", "^(.+)-\\d+\\.\\d+\\.\\d+$");
            return m.Success ? m.Groups[1].Value : dep;
        }

        // ───────── Téléchargements ─────────

        private static async Task DownloadAsync(string url, string path)
        {
            using (var resp = await Host.Http.GetAsync(url, System.Net.Http.HttpCompletionOption.ResponseHeadersRead))
            {
                resp.EnsureSuccessStatusCode();
                if ((resp.Content.Headers.ContentLength ?? 0) > MaxDownload) throw new InvalidOperationException("Fichier trop gros.");
                using (var input = await resp.Content.ReadAsStreamAsync())
                using (var output = File.Create(path))
                {
                    var buffer = new byte[81920];
                    long total = 0;
                    int n;
                    while ((n = await input.ReadAsync(buffer, 0, buffer.Length)) > 0)
                    {
                        total += n;
                        if (total > MaxDownload) throw new InvalidOperationException("Fichier trop gros.");
                        await output.WriteAsync(buffer, 0, n);
                    }
                }
            }
        }

        /// <summary>
        /// Télécharge une archive et confie chaque fichier à « place », qui appelle extract(chemin) pour l'écrire.
        /// Un chemin qui sortirait du dossier du serveur est refusé.
        /// </summary>
        private static async Task DownloadAndExtractAsync(IServerContext s, string url, Action<string, Action<string>> place)
        {
            string root = Path.GetFullPath(s.Folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string temp = Path.Combine(Path.GetTempPath(), "lsx-mod-" + Guid.NewGuid().ToString("N") + ".zip");
            try
            {
                await DownloadAsync(url, temp);
                using (var zip = ZipFile.OpenRead(temp))
                {
                    foreach (var entry in zip.Entries)
                    {
                        string name = entry.FullName.Replace('\\', '/');
                        if (name.EndsWith("/") || name.StartsWith("/") || name.Contains(':') || name.Split('/').Any(p => p == "..")) continue;
                        var e = entry;
                        place(name, target =>
                        {
                            string full = Path.GetFullPath(target);
                            if (!full.StartsWith(root, StringComparison.Ordinal)) return;
                            Directory.CreateDirectory(Path.GetDirectoryName(full));
                            e.ExtractToFile(full, true);
                            if (!OperatingSystem.IsWindows() && (full.EndsWith(".sh") || full.EndsWith(".so")))
                            {
                                try { File.SetUnixFileMode(full, File.GetUnixFileMode(full) | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute); } catch { }
                            }
                        });
                    }
                }
            }
            finally
            {
                try { File.Delete(temp); } catch { }
            }
        }
    }
}

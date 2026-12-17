using Launcher_Serveur.Sdk;

namespace Lsx.WorldMap
{
    public class WorldMapExtension : IExtension
    {
        public static IExtensionHost Host { get; private set; }

        public void Start(IExtensionHost host)
        {
            Host = host;
            host.BeforeStart += s => { MapManager.ApplyPending(s); MapManager.Apply(s); return Task.CompletedTask; };
            // Sous Windows, le serveur verrouille le plugin : on finit de le désactiver une fois le serveur arrêté
            host.Stopped += (s, info) => MapManager.ApplyPending(s);
            host.Ui.AddView(UiSlot.ServerTab, "Carte", ctx => MapView.RenderAsync(host, ctx), ViewFilter.MinecraftJava);
            host.Ui.AddView(UiSlot.ServerTab, "Carte", ctx => OtherGamesMap.RenderAsync(host, ctx), ViewFilter.ForGames(OtherGamesMap.Games));
            host.Commands.Add("map", "map <serveur> [on [3d] | off | port <n>]", "Carte du monde dans le navigateur", c => MapCommand.RunAsync(host, c));
        }
    }

    /// <summary>Réglages de la carte pour un serveur.</summary>
    public class MapSettings
    {
        public bool Enabled { get; set; }
        /// <summary>« squaremap » (2D) ou « bluemap » (3D).</summary>
        public string Kind { get; set; } = "squaremap";
        public int Port { get; set; }
        /// <summary>BlueMap : l'utilisateur accepte que BlueMap télécharge les textures du jeu chez Mojang.</summary>
        public bool AcceptDownload { get; set; }
        /// <summary>Fichiers à désactiver dès que le serveur ne les utilise plus (verrouillés sous Windows).</summary>
        public List<string> PendingOff { get; set; } = new List<string>();
    }

    public class MapStatus
    {
        public bool Supported { get; set; }
        public string Reason { get; set; }
        public bool Enabled { get; set; }
        public string Kind { get; set; }
        public int Port { get; set; }
        public string File { get; set; }
        public bool Is3D { get { return Kind == "bluemap"; } }
        public string Label { get { return Is3D ? "BlueMap (3D)" : "squaremap (2D)"; } }
    }

    /// <summary>
    /// Carte du monde : squaremap (2D, rapide et légère) ou BlueMap (3D). Le plugin/mod a son propre petit
    /// serveur web : le launcher l'installe, lui choisit un port libre et le règle avant chaque démarrage.
    /// </summary>
    public static class MapManager
    {
        public const int FirstPort = 8100;
        public const string DisabledSuffix = ".disabled";

        public static MapSettings Settings(IServerContext s) { return s.GetData<MapSettings>() ?? new MapSettings(); }

        public static MapStatus GetStatus(IServerContext s)
        {
            var m = s.GetData<MapSettings>();
            var st = new MapStatus { Enabled = m != null && m.Enabled, Kind = m?.Kind ?? "squaremap", Port = m?.Port ?? 0 };
            if (!s.IsMinecraftJava) { st.Reason = "La carte du monde est faite pour les serveurs Minecraft Java."; return st; }
            var a = s.Addons;
            if (a.Loader == "Vanilla")
            {
                st.Reason = "Ce serveur est en Vanilla : la carte a besoin de Paper (plugins) ou de Fabric (mods).";
                return st;
            }
            if (!a.Supported) { st.Reason = a.Reason; return st; }
            st.Supported = true;
            st.File = FindJar(a.FolderPath, st.Kind);
            return st;
        }

        private static string FindJar(string folder, string prefix)
        {
            if (folder == null || !Directory.Exists(folder)) return null;
            return Directory.GetFiles(folder, "*.jar").Select(Path.GetFileName).FirstOrDefault(f => f.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
        }

        private static string FindDisabledJar(string folder, string prefix)
        {
            if (folder == null || !Directory.Exists(folder)) return null;
            return Directory.GetFiles(folder, "*.jar" + DisabledSuffix).Select(Path.GetFileName).FirstOrDefault(f => f.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>Installe la carte (squaremap ou bluemap) et choisit un port libre.</summary>
        public static async Task EnableAsync(IExtensionHost host, IServerContext s, string kind, bool acceptDownload, Action<string> log)
        {
            var st = GetStatus(s);
            if (!st.Supported) throw new InvalidOperationException(st.Reason);
            if (kind == "bluemap" && !acceptDownload)
                throw new InvalidOperationException("BlueMap a besoin de télécharger les textures du jeu chez Mojang : coche la case pour l'accepter.");
            var m = Settings(s);
            string folder = s.Addons.FolderPath;

            // Une seule carte à la fois : l'autre est désactivée
            string other = kind == "bluemap" ? "squaremap" : "bluemap";
            string otherJar = FindJar(folder, other);
            if (otherJar != null) TurnOff(s, m, otherJar);

            string own = FindJar(folder, kind);
            if (own != null) m.PendingOff.Remove(own);
            string off = FindDisabledJar(folder, kind);
            if (off != null && FindJar(folder, kind) == null) s.Addons.SetEnabled(off, true);
            if (FindJar(folder, kind) == null) await s.Addons.InstallFromModrinthAsync(kind, log);
            else await s.Addons.UpdateAsync(kind, log);

            if (m.Port <= 0 || m.Kind != kind) m.Port = FreePort(host, s);
            m.Kind = kind;
            m.AcceptDownload = acceptDownload;
            m.Enabled = true;
            s.SetData(m);
            Apply(s);
            log("Carte prête sur le port " + m.Port + ". Redémarre le serveur pour l'activer.");
        }

        /// <summary>Désactive la carte. Renvoie true si le fichier est verrouillé et sera désactivé à l'arrêt du serveur.</summary>
        public static bool Disable(IServerContext s)
        {
            var m = Settings(s);
            string jar = FindJar(s.Addons.FolderPath, m.Kind ?? "squaremap");
            bool later = jar != null && !TurnOff(s, m, jar);
            m.Enabled = false;
            s.SetData(m);
            return later;
        }

        /// <summary>Désactive un fichier ; s'il est verrouillé par le serveur en marche, le note pour plus tard.</summary>
        private static bool TurnOff(IServerContext s, MapSettings m, string jar)
        {
            try
            {
                s.Addons.SetEnabled(jar, false);
                m.PendingOff.Remove(jar);
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                if (!m.PendingOff.Contains(jar)) m.PendingOff.Add(jar);
                return false;
            }
        }

        /// <summary>Termine les désactivations en attente (appelé à l'arrêt et avant chaque démarrage).</summary>
        public static void ApplyPending(IServerContext s)
        {
            var m = s.GetData<MapSettings>();
            if (m == null || m.PendingOff == null || m.PendingOff.Count == 0) return;
            string folder = s.Addons.FolderPath;
            foreach (string jar in m.PendingOff.ToList())
            {
                if (folder == null || !File.Exists(Path.Combine(folder, jar))) { m.PendingOff.Remove(jar); continue; }
                try { s.Addons.SetEnabled(jar, false); m.PendingOff.Remove(jar); }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
            }
            s.SetData(m);
        }

        public static void SetPort(IServerContext s, int port)
        {
            if (port < 1024 || port > 65535) throw new ArgumentException("Port invalide (1024 à 65535).");
            var m = Settings(s);
            m.Port = port;
            s.SetData(m);
            Apply(s);
        }

        /// <summary>Ports pris par les serveurs et par les autres cartes.</summary>
        public static int FreePort(IExtensionHost host, IServerContext s)
        {
            var taken = new HashSet<int>();
            foreach (var o in host.Servers)
            {
                if (o.Port.HasValue) taken.Add(o.Port.Value);
                if (o.Name == s.Name) continue;
                var om = o.GetData<MapSettings>();
                if (om != null && om.Port > 0) taken.Add(om.Port);
            }
            for (int port = FirstPort; port < FirstPort + 200; port++)
                if (!taken.Contains(port) && !host.IsPortInUse(port)) return port;
            return FirstPort;
        }

        // ───────── Réglages du plugin / mod ─────────

        /// <summary>Avant chaque démarrage (et après un changement) : port du serveur web de la carte, autorisation BlueMap.</summary>
        public static void Apply(IServerContext s)
        {
            var m = s.GetData<MapSettings>();
            if (m == null || !m.Enabled || m.Port <= 0) return;
            try
            {
                if (m.Kind == "bluemap")
                {
                    string dir = s.Addons.FolderName == "plugins" ? Path.Combine(s.Folder, "plugins", "BlueMap") : Path.Combine(s.Folder, "config", "bluemap");
                    Directory.CreateDirectory(dir);
                    ConfigFiles.SetHocon(Path.Combine(dir, "webserver.conf"), "port", m.Port.ToString());
                    ConfigFiles.SetHocon(Path.Combine(dir, "core.conf"), "accept-download", m.AcceptDownload ? "true" : "false");
                }
                else
                {
                    string dir = s.Addons.FolderName == "plugins" ? Path.Combine(s.Folder, "plugins", "squaremap") : Path.Combine(s.Folder, "config", "squaremap");
                    Directory.CreateDirectory(dir);
                    ConfigFiles.SetYaml(Path.Combine(dir, "config.yml"), new[] { "settings", "internal-webserver", "port" }, m.Port.ToString());
                    ConfigFiles.SetYaml(Path.Combine(dir, "config.yml"), new[] { "settings", "internal-webserver", "bind" }, "0.0.0.0");
                }
            }
            catch (Exception ex) { s.Warn("Carte du monde : réglages impossibles à écrire (" + ex.Message + ")."); }
        }

        /// <summary>Commande pour (re)dessiner toute la carte.</summary>
        public static string FullRenderCommand(MapStatus st)
        {
            return st.Is3D ? "bluemap force-update" : "squaremap fullrender minecraft:overworld";
        }
    }

    /// <summary>Petites modifications de fichiers YAML (squaremap) et HOCON (BlueMap), en gardant tout le reste.</summary>
    public static class ConfigFiles
    {
        /// <summary>Clé imbriquée en YAML (indentation par 2 espaces). Crée les sections qui manquent.</summary>
        public static void SetYaml(string path, string[] keys, string value)
        {
            var lines = File.Exists(path) ? File.ReadAllLines(path).ToList() : new List<string>();
            int start = 0, end = lines.Count, indent = 0;
            for (int k = 0; k < keys.Length; k++)
            {
                string prefix = new string(' ', indent) + keys[k] + ":";
                int found = -1;
                for (int i = start; i < end; i++)
                {
                    string l = lines[i];
                    if (l.Trim().Length == 0 || l.TrimStart().StartsWith("#", StringComparison.Ordinal)) continue;
                    int ind = l.Length - l.TrimStart().Length;
                    if (ind < indent) break;
                    if (ind == indent && (l.StartsWith(prefix + " ", StringComparison.Ordinal) || l.TrimEnd() == prefix)) { found = i; break; }
                }
                bool last = k == keys.Length - 1;
                if (found < 0)
                {
                    // La clé n'existe pas : on l'ajoute à la fin de la section
                    var toAdd = new List<string>();
                    for (int j = k; j < keys.Length; j++)
                        toAdd.Add(new string(' ', indent + 2 * (j - k)) + keys[j] + ":" + (j == keys.Length - 1 ? " " + value : ""));
                    int insertAt = start;
                    for (int i = start; i < end; i++)
                    {
                        string l = lines[i];
                        if (l.Trim().Length == 0) continue;
                        int ind = l.Length - l.TrimStart().Length;
                        if (ind < indent && !l.TrimStart().StartsWith("#", StringComparison.Ordinal)) break;
                        insertAt = i + 1;
                    }
                    lines.InsertRange(insertAt, toAdd);
                    File.WriteAllLines(path, lines);
                    return;
                }
                if (last)
                {
                    string wanted = new string(' ', indent) + keys[k] + ": " + value;
                    if (lines[found].TrimEnd() != wanted) { lines[found] = wanted; File.WriteAllLines(path, lines); }
                    return;
                }
                // Section suivante : ses lignes plus indentées (2 ou 4 espaces selon le fichier)
                start = found + 1;
                int next = start;
                while (next < lines.Count && (lines[next].Trim().Length == 0 || lines[next].Length - lines[next].TrimStart().Length > indent || lines[next].TrimStart().StartsWith("#", StringComparison.Ordinal))) next++;
                end = next;
                int child = -1;
                for (int i = start; i < end; i++)
                {
                    string l = lines[i];
                    if (l.Trim().Length == 0 || l.TrimStart().StartsWith("#", StringComparison.Ordinal)) continue;
                    child = l.Length - l.TrimStart().Length;
                    break;
                }
                indent = child > indent ? child : indent + 2;
            }
        }

        /// <summary>Clé de premier niveau en HOCON (« cle: valeur »). Ajoutée si absente.</summary>
        public static void SetHocon(string path, string key, string value)
        {
            var lines = File.Exists(path) ? File.ReadAllLines(path).ToList() : new List<string>();
            var re = new System.Text.RegularExpressions.Regex("^" + System.Text.RegularExpressions.Regex.Escape(key) + @"\s*[:=]");
            int i = lines.FindIndex(l => re.IsMatch(l));
            string wanted = key + ": " + value;
            if (i >= 0)
            {
                if (lines[i].TrimEnd() == wanted) return;
                lines[i] = wanted;
            }
            else lines.Add(wanted);
            File.WriteAllLines(path, lines);
        }
    }

    /// <summary>« lsrv map &lt;serveur&gt; [on [3d] | off | port &lt;n&gt;] »</summary>
    public static class MapCommand
    {
        public static async Task<int> RunAsync(IExtensionHost host, ICommandContext c)
        {
            var s = c.FindServer(c.Args.Count > 0 ? c.Args[0] : null);
            if (s == null) return 1;
            string q = s.Name.Contains(' ') ? "\"" + s.Name + "\"" : s.Name;
            string action = c.Args.Count > 1 ? c.Args[1].ToLowerInvariant() : "";
            var st = MapManager.GetStatus(s);
            switch (action)
            {
                case "":
                    if (!st.Supported) { c.Info(st.Reason); return 0; }
                    if (!st.Enabled || st.File == null)
                    {
                        c.Info("Carte du monde : pas installée sur « " + s.Name + " ».");
                        c.Info("Carte 2D légère : lsrv map " + q + " on      Carte 3D (BlueMap) : lsrv map " + q + " on 3d");
                        return 0;
                    }
                    c.Info("Carte : " + st.Label + ", port " + st.Port + (s.IsRunning ? "" : " (serveur arrêté)"));
                    foreach (var a in await host.GetAddressesAsync()) c.Info("  " + a.Key + " : http://" + a.Value + ":" + st.Port + "/");
                    c.Info("Pour dessiner toute la carte d'un coup : lsrv send " + q + " " + MapManager.FullRenderCommand(st));
                    return 0;
                case "on":
                    bool threeD = c.Args.Count > 2 && c.Args[2].ToLowerInvariant() == "3d";
                    if (threeD)
                    {
                        c.Info("BlueMap télécharge les textures du jeu chez Mojang (« accept-download »), comme le jeu lui-même.");
                        c.Info("En l'activant, tu acceptes le contrat d'utilisation de Minecraft : https://aka.ms/MinecraftEULA");
                    }
                    await MapManager.EnableAsync(host, s, threeD ? "bluemap" : "squaremap", threeD, c.Info);
                    st = MapManager.GetStatus(s);
                    c.Ok("Carte activée sur le port " + st.Port + "." + (s.IsRunning ? " Redémarre le serveur : lsrv restart " + q : ""));
                    c.Info("Pour que tes joueurs la voient depuis internet : redirige le port " + st.Port + " (TCP) sur ta box.");
                    return 0;
                case "off":
                    MapManager.Disable(s);
                    c.Ok("Carte désactivée." + (s.IsRunning ? " Elle disparaîtra au prochain redémarrage du serveur." : ""));
                    return 0;
                case "port":
                    int port;
                    if (c.Args.Count < 3 || !int.TryParse(c.Args[2], out port)) return c.Fail("Exemple : lsrv map " + q + " port 8101");
                    MapManager.SetPort(s, port);
                    c.Ok("Port de la carte : " + port + "." + (s.IsRunning ? " Redémarre le serveur pour l'appliquer." : ""));
                    return 0;
            }
            return c.Fail("Utilisation : lsrv map <serveur> [on [3d] | off | port <numéro>]");
        }
    }
}

using System.Security.Cryptography;
using System.Text.Json;
using Launcher_Serveur.Sdk;

namespace Lsx.Bedrock
{
    /// <summary>Point d'entrée : branche le pont sur le launcher (démarrage des serveurs, interface, commande lsrv).</summary>
    public class BedrockExtension : IExtension
    {
        public static IExtensionHost Host { get; private set; }

        public void Start(IExtensionHost host)
        {
            Host = host;
            host.BeforeStart += server => BedrockBridge.ApplyAsync(host, server);
            host.Ui.AddView(UiSlot.ServerAddress, null, ctx => BedrockView.RenderAsync(host, ctx), ViewFilter.MinecraftJava);
            host.Commands.Add("bedrock", "bedrock <serveur> [on|off|port <n>]",
                "Joueurs Bedrock (téléphone, console) sur un serveur Java", ctx => BedrockCommand.RunAsync(host, ctx));
        }
    }

    /// <summary>Réglages du pont pour un serveur (gardés avec les réglages du serveur).</summary>
    public class BedrockSettings
    {
        public bool Enabled { get; set; }
        /// <summary>Port des joueurs Bedrock (UDP et TCP).</summary>
        public int Port { get; set; }
        /// <summary>Met Geyser à jour avant chaque démarrage (les joueurs Bedrock ont toujours la dernière version du jeu).</summary>
        public bool AutoUpdate { get; set; } = true;
        /// <summary>Numéros de build installés (téléchargements GeyserMC, serveurs à plugins).</summary>
        public int GeyserBuild { get; set; }
        public int FloodgateBuild { get; set; }
    }

    /// <summary>État du pont pour l'affichage.</summary>
    public class BedrockStatus
    {
        public bool Supported { get; set; }
        public string Reason { get; set; }
        public bool Enabled { get; set; }
        public int Port { get; set; }
        public bool AutoUpdate { get; set; }
        public string GeyserFile { get; set; }
        public string FloodgateFile { get; set; }
        /// <summary>« plugins » ou « mods ».</summary>
        public string Kind { get; set; }
    }

    /// <summary>
    /// Pont Bedrock ↔ Java : Geyser (traduit le protocole Bedrock) + Floodgate (les joueurs Bedrock entrent
    /// sans compte Java), et ViaVersion si le serveur n'est pas sur la version que vise Geyser.
    /// Paper/Spigot/Purpur : téléchargements officiels GeyserMC. Fabric/NeoForge : Modrinth.
    /// Le port est donné à Geyser à chaque démarrage (variables d'environnement GEYSER_…), et écrit dans sa config.
    /// </summary>
    public static class BedrockBridge
    {
        public const int DefaultPort = 19132;
        public const string DisabledSuffix = ".disabled";
        public static string GeyserApi = "https://download.geysermc.org/v2/projects/";
        public static string ModrinthApi = "https://api.modrinth.com/v2";

        private static readonly string[] PluginLoaders = { "Paper", "Purpur", "Spigot" };
        private static readonly string[] ModLoaders = { "Fabric", "NeoForge" };

        public static BedrockSettings Settings(IServerContext s) { return s.GetData<BedrockSettings>() ?? new BedrockSettings(); }

        // ───────── État ─────────

        public static BedrockStatus GetStatus(IServerContext s)
        {
            var b = s.GetData<BedrockSettings>();
            var st = new BedrockStatus
            {
                Enabled = b != null && b.Enabled,
                Port = b != null && b.Port > 0 ? b.Port : 0,
                AutoUpdate = b == null || b.AutoUpdate,
            };
            if (!s.IsMinecraftJava) { st.Reason = "Le pont Bedrock est fait pour les serveurs Minecraft Java."; return st; }
            var a = s.Addons;
            if (a.Loader == "Vanilla")
            {
                st.Reason = "Ce serveur est en Vanilla : Geyser a besoin de Paper (plugins) ou de Fabric (mods). Crée un serveur Paper avec « Nouveau serveur ».";
                return st;
            }
            if (!a.Supported) { st.Reason = a.Reason; return st; }
            if (PluginLoaders.Contains(a.Loader)) st.Kind = "plugins";
            else if (ModLoaders.Contains(a.Loader)) st.Kind = "mods";
            else
            {
                st.Reason = "Geyser n'existe pas pour " + a.Loader + ". Il marche avec Paper, Spigot, Purpur, Fabric et NeoForge.";
                return st;
            }
            st.Supported = true;
            st.GeyserFile = FindJar(a.FolderPath, "geyser");
            st.FloodgateFile = FindJar(a.FolderPath, "floodgate");
            return st;
        }

        private static string FindJar(string folder, string prefix)
        {
            if (folder == null || !Directory.Exists(folder)) return null;
            return Directory.GetFiles(folder, "*.jar").Select(Path.GetFileName)
                .FirstOrDefault(f => f.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
        }

        private static string FindDisabledJar(string folder, string prefix)
        {
            if (folder == null || !Directory.Exists(folder)) return null;
            return Directory.GetFiles(folder, "*.jar" + DisabledSuffix).Select(Path.GetFileName)
                .FirstOrDefault(f => f.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
        }

        // ───────── Activer / désactiver ─────────

        /// <summary>Installe Geyser et Floodgate et règle le port. Le serveur doit être redémarré.</summary>
        public static async Task EnableAsync(IExtensionHost host, IServerContext s, Action<string> log)
        {
            var st = GetStatus(s);
            if (!st.Supported) throw new InvalidOperationException(st.Reason);
            string folder = s.Addons.FolderPath;
            Directory.CreateDirectory(folder);

            var b = Settings(s);
            if (b.Port <= 0) b.Port = FreePort(host, s);

            // Fichiers déjà là mais désactivés (pont coupé auparavant) : on les réactive
            foreach (string prefix in new[] { "geyser", "floodgate" })
            {
                string off = FindDisabledJar(folder, prefix);
                if (off != null && FindJar(folder, prefix) == null) s.Addons.SetEnabled(off, true);
            }

            if (st.Kind == "plugins")
            {
                await CheckPluginVersionAsync(host, s.Addons.GameVersion);
                b.GeyserBuild = await InstallFromGeyserMcAsync(host, folder, "geyser", b.GeyserBuild, log, true);
                b.FloodgateBuild = await InstallFromGeyserMcAsync(host, folder, "floodgate", b.FloodgateBuild, log, true);
                await EnsureViaVersionAsync(host, s, log);
            }
            else
            {
                await CheckModVersionAsync(host, s.Addons);
                if (FindJar(folder, "geyser") == null) await s.Addons.InstallFromModrinthAsync("geyser", log);
                if (FindJar(folder, "floodgate") == null) await s.Addons.InstallFromModrinthAsync("floodgate", log);
            }

            b.Enabled = true;
            s.SetData(b);
            WriteConfigPort(s, b.Port);
            log("Pont Bedrock prêt sur le port " + b.Port + ". Redémarre le serveur pour l'activer.");
        }

        /// <summary>Coupe le pont : Geyser et Floodgate sont désactivés (pas supprimés). Redémarrage nécessaire.</summary>
        public static void Disable(IServerContext s)
        {
            string folder = s.Addons.FolderPath;
            foreach (string prefix in new[] { "geyser", "floodgate" })
            {
                string f = FindJar(folder, prefix);
                if (f != null) s.Addons.SetEnabled(f, false);
            }
            var b = s.GetData<BedrockSettings>();
            if (b != null) { b.Enabled = false; s.SetData(b); }
        }

        public static void SetPort(IServerContext s, int port)
        {
            if (port < 1024 || port > 65535) throw new ArgumentException("Port invalide (1024 à 65535).");
            var b = Settings(s);
            b.Port = port;
            s.SetData(b);
            WriteConfigPort(s, port);
        }

        public static void SetAutoUpdate(IServerContext s, bool value)
        {
            var b = Settings(s);
            b.AutoUpdate = value;
            s.SetData(b);
        }

        // ───────── Avant chaque démarrage ─────────

        /// <summary>Juste avant le lancement : met Geyser à jour si besoin et donne le port Bedrock (variables d'environnement).</summary>
        public static async Task ApplyAsync(IExtensionHost host, IServerContext s)
        {
            var b = s.GetData<BedrockSettings>();
            if (b == null || !b.Enabled) return;
            var st = GetStatus(s);
            if (!st.Supported || st.GeyserFile == null) return;
            Action<string> log = s.Info;

            if (b.AutoUpdate)
            {
                try
                {
                    if (st.Kind == "plugins")
                    {
                        string folder = s.Addons.FolderPath;
                        b.GeyserBuild = await InstallFromGeyserMcAsync(host, folder, "geyser", b.GeyserBuild, log, false);
                        b.FloodgateBuild = await InstallFromGeyserMcAsync(host, folder, "floodgate", b.FloodgateBuild, log, false);
                        s.SetData(b);
                        await EnsureViaVersionAsync(host, s, log);
                    }
                    else
                    {
                        await s.Addons.UpdateAsync("geyser", log);
                        await s.Addons.UpdateAsync("floodgate", log);
                    }
                }
                catch (Exception ex) { log("Mise à jour de Geyser impossible pour l'instant (" + ex.Message + ") : le serveur démarre avec la version installée."); }
            }

            // Port et connexion par Floodgate, donnés à Geyser à chaque démarrage
            s.LaunchEnvironment["GEYSER_BEDROCK_PORT"] = b.Port.ToString();
            s.LaunchEnvironment["GEYSER_JAVA_AUTH_TYPE"] = "floodgate";
            WriteConfigPort(s, b.Port);
        }

        // ───────── Versions ─────────

        private static async Task<List<string>> LatestGameVersionsAsync(IExtensionHost host, string loaders)
        {
            string json = await host.Http.GetStringAsync(ModrinthApi + "/project/geyser/version?loaders=" + Uri.EscapeDataString(loaders));
            using (var doc = JsonDocument.Parse(json))
            {
                var latest = doc.RootElement.EnumerateArray().FirstOrDefault();
                if (latest.ValueKind != JsonValueKind.Object) return new List<string>();
                return latest.GetProperty("game_versions").EnumerateArray().Select(v => v.GetString()).ToList();
            }
        }

        private static async Task CheckPluginVersionAsync(IExtensionHost host, string gameVersion)
        {
            var games = await LatestGameVersionsAsync(host, "[\"paper\",\"spigot\"]");
            if (games.Count == 0 || games.Contains(gameVersion)) return;
            throw new InvalidOperationException("Geyser ne prend plus en charge Minecraft " + gameVersion
                + " (versions prises en charge : " + games.First() + " et après). Les joueurs Bedrock ont toujours la dernière version du jeu : "
                + "mets le serveur à jour, puis réessaie.");
        }

        private static async Task CheckModVersionAsync(IExtensionHost host, IAddonManager addons)
        {
            string loader = addons.Loader == "NeoForge" ? "neoforge" : "fabric";
            var games = await LatestGameVersionsAsync(host, "[\"" + loader + "\"]");
            if (games.Count == 0 || games.Contains(addons.GameVersion)) return;
            throw new InvalidOperationException("Avec " + addons.Loader + ", Geyser à jour ne marche qu'avec Minecraft " + string.Join(", ", games)
                + " (ce serveur est en " + addons.GameVersion + "). Les joueurs Bedrock ont toujours la dernière version du jeu : "
                + "mets le serveur à jour, ou utilise un serveur Paper qui accepte plus de versions.");
        }

        /// <summary>Version de Minecraft Java que vise le Geyser à jour (ex : 26.3).</summary>
        private static async Task<string> GeyserJavaVersionAsync(IExtensionHost host)
        {
            var games = await LatestGameVersionsAsync(host, "[\"fabric\"]");
            return games.Count == 0 ? null : games.Last();
        }

        /// <summary>Les joueurs Bedrock arrivent avec la dernière version : si le serveur est plus ancien, ViaVersion fait le lien.</summary>
        private static async Task EnsureViaVersionAsync(IExtensionHost host, IServerContext s, Action<string> log)
        {
            string target = await GeyserJavaVersionAsync(host);
            if (target == null || target == s.Addons.GameVersion) return;
            string folder = s.Addons.FolderPath;
            string via = FindJar(folder, "viaversion");
            if (via == null)
            {
                string off = FindDisabledJar(folder, "viaversion");
                if (off != null) { s.Addons.SetEnabled(off, true); via = off; }
            }
            if (via == null)
            {
                log("Ce serveur est en Minecraft " + s.Addons.GameVersion + " et les joueurs Bedrock en " + target + " : installation de ViaVersion, qui fait le lien…");
                await s.Addons.InstallFromModrinthAsync("viaversion", log);
                return;
            }
            await s.Addons.UpdateAsync("viaversion", log);
        }

        // ───────── Téléchargements GeyserMC ─────────

        /// <summary>Télécharge la dernière build GeyserMC si elle est plus récente. Retourne le numéro de build installé.</summary>
        private static async Task<int> InstallFromGeyserMcAsync(IExtensionHost host, string folder, string project, int installedBuild, Action<string> log, bool force)
        {
            const string platform = "spigot";
            string infoJson = await host.Http.GetStringAsync(GeyserApi + project + "/versions/latest/builds/latest");
            int build;
            string version, name, sha256;
            using (var doc = JsonDocument.Parse(infoJson))
            {
                var root = doc.RootElement;
                build = root.GetProperty("build").GetInt32();
                version = root.GetProperty("version").GetString();
                if (!root.GetProperty("downloads").TryGetProperty(platform, out var file))
                    throw new InvalidOperationException(project + " n'existe pas pour " + platform + ".");
                name = file.GetProperty("name").GetString();
                sha256 = file.TryGetProperty("sha256", out var h) ? h.GetString() : null;
            }
            string existing = FindJar(folder, project);
            if (existing != null && build <= installedBuild && !force) return installedBuild;
            if (existing != null && build == installedBuild) return build;

            string url = GeyserApi + project + "/versions/" + version + "/builds/" + build + "/downloads/" + platform;
            string temp = Path.Combine(folder, name + ".part");
            log((existing == null ? "Téléchargement de " : "Mise à jour de ") + (project == "geyser" ? "Geyser" : "Floodgate") + " " + version + " (build " + build + ")…");
            using (var response = await host.Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead))
            {
                response.EnsureSuccessStatusCode();
                using (var input = await response.Content.ReadAsStreamAsync())
                using (var output = File.Create(temp))
                    await input.CopyToAsync(output);
            }
            if (!string.IsNullOrEmpty(sha256))
            {
                string actual;
                using (var f = File.OpenRead(temp)) actual = Convert.ToHexString(SHA256.HashData(f)).ToLowerInvariant();
                if (actual != sha256.ToLowerInvariant())
                {
                    File.Delete(temp);
                    throw new InvalidOperationException("Le fichier téléchargé est abîmé (empreinte incorrecte). Réessaie.");
                }
            }
            if (existing != null && existing != name) File.Delete(Path.Combine(folder, existing));
            string target = Path.Combine(folder, name);
            if (File.Exists(target)) File.Delete(target);
            File.Move(temp, target);
            return build;
        }

        // ───────── Port ─────────

        /// <summary>19132, ou le suivant libre (pas pris par un autre serveur ni par un autre programme).</summary>
        public static int FreePort(IExtensionHost host, IServerContext s)
        {
            var taken = new HashSet<int>();
            foreach (var o in host.Servers)
            {
                if (o.Port.HasValue) taken.Add(o.Port.Value);
                if (o.Name == s.Name) continue;
                var ob = o.GetData<BedrockSettings>();
                if (ob != null && ob.Port > 0) taken.Add(ob.Port);
            }
            for (int port = DefaultPort; port < DefaultPort + 200; port++)
            {
                if (taken.Contains(port) || host.IsPortInUse(port)) continue;
                return port;
            }
            return DefaultPort;
        }

        /// <summary>Écrit le port dans la config de Geyser si elle existe déjà (créée au premier démarrage).</summary>
        public static void WriteConfigPort(IServerContext s, int port)
        {
            try
            {
                string[] candidates =
                {
                    Path.Combine(s.Folder, "plugins", "Geyser-Spigot", "config.yml"),
                    Path.Combine(s.Folder, "config", "Geyser-Fabric", "config.yml"),
                    Path.Combine(s.Folder, "config", "Geyser-NeoForge", "config.yml"),
                };
                foreach (string path in candidates.Where(File.Exists))
                {
                    var lines = File.ReadAllLines(path).ToList();
                    bool inBedrock = false, changed = false;
                    for (int i = 0; i < lines.Count; i++)
                    {
                        string line = lines[i];
                        if (line.Length > 0 && !char.IsWhiteSpace(line[0]) && !line.StartsWith("#"))
                            inBedrock = line.TrimEnd().StartsWith("bedrock:");
                        else if (inBedrock && line.TrimStart().StartsWith("port:") && line.Length - line.TrimStart().Length == 2)
                        {
                            string wanted = "  port: " + port;
                            if (line.TrimEnd() != wanted) { lines[i] = wanted; changed = true; }
                            inBedrock = false;
                        }
                    }
                    if (changed) File.WriteAllLines(path, lines);
                }
            }
            catch { }
        }
    }

    /// <summary>« lsrv bedrock &lt;serveur&gt; [on|off|port &lt;n&gt;] »</summary>
    public static class BedrockCommand
    {
        public static async Task<int> RunAsync(IExtensionHost host, ICommandContext c)
        {
            var s = c.FindServer(c.Args.Count > 0 ? c.Args[0] : null);
            if (s == null) return 1;
            string q = s.Name.Contains(' ') ? "\"" + s.Name + "\"" : s.Name;
            string action = c.Args.Count > 1 ? c.Args[1].ToLowerInvariant() : "";
            var st = BedrockBridge.GetStatus(s);
            switch (action)
            {
                case "":
                    if (!st.Supported) { c.Info(st.Reason); return 0; }
                    if (!st.Enabled)
                    {
                        c.Info("Pont Bedrock : désactivé pour « " + s.Name + " ».");
                        c.Info("Pour que les joueurs Bedrock (téléphone, console, Windows) puissent rejoindre : lsrv bedrock " + q + " on");
                        return 0;
                    }
                    c.Info("Pont Bedrock : activé (Geyser + Floodgate)" + (st.GeyserFile == null ? ", mais Geyser est absent : lsrv bedrock " + q + " on" : ""));
                    c.Info("Port Bedrock : " + st.Port + " (UDP et TCP)");
                    c.Info("Mise à jour de Geyser au démarrage : " + (st.AutoUpdate ? "oui" : "non"));
                    var addresses = await host.GetAddressesAsync();
                    foreach (var a in addresses) c.Info("  " + a.Key + " : " + a.Value + ", port " + st.Port);
                    return 0;
                case "on":
                    await BedrockBridge.EnableAsync(host, s, c.Info);
                    st = BedrockBridge.GetStatus(s);
                    c.Ok("Pont Bedrock activé sur le port " + st.Port + "." + (s.IsRunning ? " Redémarre le serveur : lsrv restart " + q : ""));
                    c.Info("Depuis internet : redirige le port " + st.Port + " en UDP et en TCP sur ta box.");
                    return 0;
                case "off":
                    BedrockBridge.Disable(s);
                    c.Ok("Pont Bedrock désactivé (Geyser et Floodgate sont gardés, désactivés)." + (s.IsRunning ? " Redémarre le serveur pour l'appliquer." : ""));
                    return 0;
                case "port":
                    int port;
                    if (c.Args.Count < 3 || !int.TryParse(c.Args[2], out port)) return c.Fail("Exemple : lsrv bedrock " + q + " port 19133");
                    BedrockBridge.SetPort(s, port);
                    c.Ok("Port Bedrock : " + port + "." + (s.IsRunning ? " Redémarre le serveur pour l'appliquer." : ""));
                    return 0;
            }
            return c.Fail("Utilisation : lsrv bedrock <serveur> [on | off | port <numéro>]");
        }
    }
}

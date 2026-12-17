using System.Text.RegularExpressions;
using System.Xml.Linq;
using Launcher_Serveur.Sdk;

namespace Lsx.WorldMap
{
    /// <summary>
    /// Onglet « Carte » des autres jeux : 7 Days to Die (carte du Web Dashboard intégré au jeu),
    /// Rust (aperçu de la carte générée sur RustMaps, et Rust+ pour la carte en direct), Valheim (mods WebMap).
    /// </summary>
    public static class OtherGamesMap
    {
        public static readonly string[] Games = { "7-days-to-die", "rust", "valheim" };

        public static async Task<View> RenderAsync(IExtensionHost host, ViewContext ctx)
        {
            var v = new View();
            var s = ctx.Server;
            if (s == null) return v;
            switch (s.GameId)
            {
                case "7-days-to-die": await SevenDays(host, s, v); break;
                case "rust": Rust(s, v); break;
                case "valheim": Valheim(v); break;
            }
            return v;
        }

        // ───────── 7 Days to Die ─────────

        public const int DefaultDashboardPort = 8080;

        /// <summary>serverconfig.xml (ou le fichier de config qui s'en approche le plus) du serveur.</summary>
        public static string SevenDaysConfig(IServerContext s)
        {
            string path = Path.Combine(s.Folder, "serverconfig.xml");
            if (File.Exists(path)) return path;
            try
            {
                return Directory.GetFiles(s.Folder, "*.xml").FirstOrDefault(f =>
                {
                    try { return File.ReadAllText(f).Contains("name=\"ServerPort\""); } catch { return false; }
                });
            }
            catch { return null; }
        }

        private static string GetProperty(XDocument doc, string name)
        {
            return doc.Root?.Elements("property").FirstOrDefault(e => (string)e.Attribute("name") == name)?.Attribute("value")?.Value;
        }

        private static void SetProperty(XDocument doc, string name, string value)
        {
            var e = doc.Root.Elements("property").FirstOrDefault(x => (string)x.Attribute("name") == name);
            if (e == null) doc.Root.Add(new XElement("property", new XAttribute("name", name), new XAttribute("value", value)));
            else e.SetAttributeValue("value", value);
        }

        /// <summary>Active ou coupe le Web Dashboard et le rendu de la carte. Renvoie le port.</summary>
        public static int SetSevenDaysMap(IServerContext s, bool on, int port)
        {
            string path = SevenDaysConfig(s) ?? throw new InvalidOperationException("serverconfig.xml introuvable dans le dossier du serveur.");
            var doc = XDocument.Load(path, LoadOptions.PreserveWhitespace);
            if (doc.Root == null) throw new InvalidOperationException("serverconfig.xml est vide ou abîmé.");
            if (port <= 0)
            {
                int current;
                port = int.TryParse(GetProperty(doc, "WebDashboardPort"), out current) && current > 0 ? current : DefaultDashboardPort;
            }
            SetProperty(doc, "WebDashboardEnabled", on ? "true" : "false");
            SetProperty(doc, "EnableMapRendering", on ? "true" : "false");
            if (on) SetProperty(doc, "WebDashboardPort", port.ToString());
            doc.Save(path);
            return port;
        }

        private static async Task SevenDays(IExtensionHost host, IServerContext s, View v)
        {
            string path = SevenDaysConfig(s);
            bool on = false, rendering = false;
            int port = DefaultDashboardPort;
            if (path != null)
            {
                try
                {
                    var doc = XDocument.Load(path);
                    on = string.Equals(GetProperty(doc, "WebDashboardEnabled"), "true", StringComparison.OrdinalIgnoreCase);
                    rendering = string.Equals(GetProperty(doc, "EnableMapRendering"), "true", StringComparison.OrdinalIgnoreCase);
                    int p;
                    if (int.TryParse(GetProperty(doc, "WebDashboardPort"), out p) && p > 0) port = p;
                }
                catch { }
            }

            if (path == null)
            {
                v.Card("🗺 Carte du monde", c => c.Text("serverconfig.xml est introuvable : installe ou démarre le serveur une première fois.", TextStyle.Dim));
                return;
            }

            if (!on || !rendering)
            {
                v.Card("🗺 Carte du monde", c =>
                {
                    c.Text("7 Days to Die a sa propre carte en direct dans le navigateur (le « Web Dashboard ») : le terrain exploré, les joueurs, les zombies. " +
                           "Le launcher l'active dans serverconfig.xml.", TextStyle.Help);
                    c.Row(r => r.Button("Activer la carte", a =>
                    {
                        int used = SetSevenDaysMap(a.Server, true, 0);
                        a.Success("Carte activée sur le port " + used + "." + (a.Server.IsRunning ? " Redémarre le serveur pour l'ouvrir." : ""));
                        return Task.CompletedTask;
                    }, ButtonStyle.Primary));
                    c.Text("Le dessin de la carte prend un peu de processeur et de place sur le disque pendant que les joueurs explorent.", TextStyle.Help);
                });
                return;
            }

            var addresses = await host.GetAddressesAsync();
            v.Card(null, c =>
            {
                c.Header("🗺 Carte du monde · Web Dashboard", r => r.Button("Désactiver", a =>
                {
                    SetSevenDaysMap(a.Server, false, 0);
                    a.Success("Carte désactivée." + (a.Server.IsRunning ? " Elle disparaîtra au prochain redémarrage." : ""));
                    return Task.CompletedTask;
                }, small: true, confirm: "Couper la carte et le Web Dashboard ?"));
                if (!s.IsRunning) c.Notice("Le serveur est arrêté : la carte s'ouvrira quand il tournera.");
                foreach (var a in addresses) c.CopyRow(a.Key, "http://" + a.Value + ":" + port + "/");
                c.Text("Pour que tes joueurs l'ouvrent depuis internet, redirige le port " + port + " (TCP) sur ta box.", TextStyle.Help);
                c.Row(r =>
                {
                    r.Input("port", "Port", port.ToString(), placeholder: DefaultDashboardPort.ToString());
                    r.Button("Changer", a =>
                    {
                        int p;
                        if (!int.TryParse(a.Value("port", ""), out p) || p < 1024 || p > 65535) { a.Error("Port invalide (1024 à 65535)."); return Task.CompletedTask; }
                        SetSevenDaysMap(a.Server, true, p);
                        a.Success("Port de la carte : " + p + "." + (a.Server.IsRunning ? " Redémarre le serveur pour l'appliquer." : ""));
                        return Task.CompletedTask;
                    }, small: true);
                });
            });
            v.Card("Qui peut voir la carte ?", c =>
            {
                c.Text("Par défaut, il faut se connecter au Web Dashboard avec un compte autorisé. " +
                       "Pour le créer, tape « createwebuser » dans la console du serveur depuis le jeu (F1) et suis le lien qu'il donne.", TextStyle.Help);
                c.Text("Pour ouvrir la carte à tout le monde sans compte : dans serveradmin.xml (dossier des sauvegardes du jeu), " +
                       "donne le niveau 2000 aux modules web de la carte. Sans ça, seuls les comptes autorisés la voient.", TextStyle.Help);
            });
        }

        // ───────── Rust ─────────

        /// <summary>Taille et seed de la carte procédurale, d'après le fichier .map le plus récent (proceduralmap.TAILLE.SEED.*.map).</summary>
        public static KeyValuePair<int, long>? RustMap(IServerContext s)
        {
            try
            {
                string dir = Path.Combine(s.Folder, "server");
                if (!Directory.Exists(dir)) return null;
                var newest = new DirectoryInfo(dir).GetFiles("proceduralmap.*.map", SearchOption.AllDirectories)
                    .OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault();
                if (newest == null) return null;
                var m = Regex.Match(newest.Name, @"^proceduralmap\.(\d+)\.(\d+)\.", RegexOptions.IgnoreCase);
                if (!m.Success) return null;
                return new KeyValuePair<int, long>(int.Parse(m.Groups[1].Value), long.Parse(m.Groups[2].Value));
            }
            catch { return null; }
        }

        private static void Rust(IServerContext s, View v)
        {
            var map = RustMap(s);
            v.Card("🗺 Carte du monde", c =>
            {
                if (map != null)
                {
                    c.Text("Carte procédurale : taille " + map.Value.Key + ", seed " + map.Value.Value + ".");
                    c.Link("Voir la carte sur RustMaps ↗ (monuments, routes, grottes)", "https://rustmaps.com/map/" + map.Value.Key + "_" + map.Value.Value);
                    c.Text("RustMaps dessine la carte à partir de la taille et du seed : c'est la carte du terrain, pas les constructions des joueurs.", TextStyle.Help);
                }
                else c.Text("La carte n'a pas encore été générée : démarre le serveur une première fois (ou il utilise une carte personnalisée).", TextStyle.Dim);
            });
            v.Card("Carte en direct : Rust+", c =>
            {
                c.Text("La carte en direct officielle de Rust, c'est l'appli Rust+ (téléphone) : les joueurs y voient la carte, leur équipe et les événements. " +
                       "Chaque joueur relie l'appli en jeu (Échap → Rust+).", TextStyle.Help);
                c.Text("Le serveur l'ouvre sur un port à part (app.port, par défaut port du serveur + 67) : redirige ce port (TCP) sur ta box pour que ça marche depuis internet.", TextStyle.Help);
                if (s.Port.HasValue) c.CopyRow("Port Rust+ par défaut", (s.Port.Value + 67).ToString());
            });
        }

        // ───────── Valheim ─────────

        private static void Valheim(View v)
        {
            v.Card("🗺 Carte du monde", c =>
            {
                c.Text("Valheim n'a pas de carte web officielle pour les serveurs. Il existe des mods « WebMap » sur Thunderstore, " +
                       "mais ils sont peu suivis et cassent souvent après une mise à jour du jeu.", TextStyle.Help);
                c.Text("Si tu veux essayer : onglet « Mods », cherche « WebMap ». Sinon, la carte en jeu partagée (table de cartographie) fait très bien l'affaire.", TextStyle.Help);
            });
        }
    }
}

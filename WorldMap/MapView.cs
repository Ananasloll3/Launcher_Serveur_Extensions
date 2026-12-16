using Launcher_Serveur.Sdk;

namespace Lsx.WorldMap
{
    /// <summary>Onglet « Carte » d'un serveur Minecraft Java.</summary>
    public static class MapView
    {
        /// <summary>Serveurs changés pendant qu'ils tournaient (la carte attend un redémarrage).</summary>
        private static readonly HashSet<string> pendingRestart = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private static bool Pending(string name) { lock (pendingRestart) return pendingRestart.Contains(name); }
        private static void SetPending(string name, bool on) { lock (pendingRestart) { if (on) pendingRestart.Add(name); else pendingRestart.Remove(name); } }

        public static async Task<View> RenderAsync(IExtensionHost host, ViewContext ctx)
        {
            var v = new View();
            var s = ctx.Server;
            if (s == null) return v;
            var status = MapManager.GetStatus(s);

            if (!status.Supported)
            {
                v.Card(null, c => c.Text(status.Reason, TextStyle.Dim));
                return v;
            }

            if (!status.Enabled || status.File == null)
            {
                string kind = ctx.Value("kind", "squaremap");
                bool accept = ctx.IsChecked("accept");
                v.Card("🗺 Carte du monde", c =>
                {
                    c.Text("Une carte du monde dans le navigateur, qui se met à jour pendant que les joueurs construisent. " +
                           "Toi et tes joueurs l'ouvrez avec un simple lien.", TextStyle.Help);
                    c.Choice("kind", kind, new[]
                    {
                        new ViewOption { Value = "squaremap", Label = "Carte 2D", Help = "squaremap : vue du dessus, rapide et légère. Recommandé." },
                        new ViewOption { Value = "bluemap", Label = "Carte 3D", Help = "BlueMap : très belle, mais plus lourde pour la machine." },
                    }, a => Task.CompletedTask);
                    if (kind == "bluemap")
                    {
                        c.Toggle("accept", "BlueMap peut télécharger les textures du jeu chez Mojang (j'accepte le contrat de Minecraft)", accept, a => Task.CompletedTask);
                        c.Link("Lire le contrat de Minecraft", "https://aka.ms/MinecraftEULA");
                    }
                    c.Row(r => r.Button("Installer la carte", async a =>
                    {
                        string k = a.Value("kind", "squaremap");
                        await MapManager.EnableAsync(host, a.Server, k, k == "bluemap" && a.IsChecked("accept"), a.Log);
                        SetPending(a.Server.Name, a.Server.IsRunning);
                        a.Success("Carte installée.");
                    }, ButtonStyle.Primary, disabled: kind == "bluemap" && !accept));
                });
                return v;
            }

            var addresses = await host.GetAddressesAsync();
            bool running = s.IsRunning;
            v.Card(null, c =>
            {
                c.Header("🗺 Carte du monde · " + status.Label, r => r.Button("Désactiver", a =>
                {
                    MapManager.Disable(a.Server);
                    SetPending(a.Server.Name, false);
                    a.Success(a.Server.IsRunning ? "Carte désactivée : elle disparaîtra au prochain redémarrage du serveur." : "Carte désactivée.");
                    return Task.CompletedTask;
                }, small: true, confirm: "La carte ne sera plus visible. Le plugin/mod est gardé (désactivé) avec ce qu'il a déjà dessiné."));

                if (!running) c.Notice("Démarre le serveur pour voir la carte.");
                else if (Pending(s.Name))
                {
                    c.Notice("La carte s'active au prochain démarrage du serveur.", Tone.Info, b => b.Button("Redémarrer maintenant", async a =>
                    {
                        await a.Server.RestartAsync();
                        SetPending(a.Server.Name, false);
                        a.Success("Redémarrage de « " + a.Server.Name + " »…");
                    }, small: true));
                }

                c.Row(r =>
                {
                    r.Button("Ouvrir la carte", a =>
                    {
                        // Sur le PC : localhost. Dans un navigateur à distance : la première adresse de la machine.
                        string where = ctx.IsDesktop ? "localhost" : (addresses.FirstOrDefault().Value ?? "localhost");
                        a.OpenUrl("http://" + where + ":" + status.Port + "/");
                        a.Refresh = false;
                        return Task.CompletedTask;
                    }, ButtonStyle.Primary);
                    r.Button("Dessiner toute la carte", async a =>
                    {
                        await a.Server.SendCommandAsync(MapManager.FullRenderCommand(status));
                        a.Success("C'est parti : suis l'avancement dans la console.");
                    }, disabled: !running);
                });
                c.Text("« Dessiner toute la carte » parcourt tout le monde déjà exploré : ça peut prendre du temps et ralentir le serveur pendant ce temps. " +
                       "Sinon, la carte se dessine petit à petit, là où les joueurs passent.", TextStyle.Help);
                c.Text("Liens à donner aux joueurs (clique pour copier) :", TextStyle.Help);
                foreach (var a in addresses) c.CopyRow(a.Key, "http://" + a.Value + ":" + status.Port + "/");
                c.Text("Depuis internet : redirige le port **" + status.Port + "** (TCP) sur ta box.", TextStyle.Help);
                c.Row(r =>
                {
                    r.Input("port", null, status.Port.ToString(), InputKind.Number, min: 1024, max: 65535);
                    r.Button("Changer le port", a =>
                    {
                        int? port = a.Number("port");
                        if (port == null || port == status.Port) { a.Refresh = false; return Task.CompletedTask; }
                        MapManager.SetPort(a.Server, port.Value);
                        SetPending(a.Server.Name, a.Server.IsRunning);
                        a.Success("Port de la carte : " + port + ".");
                        return Task.CompletedTask;
                    }, small: true);
                });
            });
            return v;
        }
    }
}

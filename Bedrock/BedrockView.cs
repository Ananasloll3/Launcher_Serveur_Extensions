using Launcher_Serveur.Sdk;

namespace Lsx.Bedrock
{
    /// <summary>Carte « Joueurs Bedrock » dans la fenêtre « 🔗 Adresse » d'un serveur Minecraft Java.</summary>
    public static class BedrockView
    {
        /// <summary>Serveurs dont la carte demande confirmation avant l'installation.</summary>
        private static readonly HashSet<string> asking = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        /// <summary>Serveurs changés pendant qu'ils tournaient (le changement attend un redémarrage).</summary>
        private static readonly HashSet<string> pendingRestart = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private static bool Has(HashSet<string> set, string name) { lock (set) return set.Contains(name); }
        private static void Set(HashSet<string> set, string name, bool on) { lock (set) { if (on) set.Add(name); else set.Remove(name); } }

        public static async Task<View> RenderAsync(IExtensionHost host, ViewContext ctx)
        {
            var v = new View();
            var s = ctx.Server;
            if (s == null) return v;
            var status = BedrockBridge.GetStatus(s);
            if (!status.Supported && status.Reason == null) return v;

            if (!status.Supported)
            {
                v.Card("📱 Joueurs Bedrock (téléphone, console, Windows)", c => c.Text(status.Reason, TextStyle.Help));
            }
            else if (status.Enabled && status.GeyserFile != null)
            {
                var addresses = await host.GetAddressesAsync();
                v.Card(null, c =>
                {
                    c.Header("📱 Joueurs Bedrock : activé");
                    c.Text("Geyser + Floodgate · port " + status.Port + " (UDP et TCP)", TextStyle.Help);
                    if (s.IsRunning && Has(pendingRestart, s.Name))
                    {
                        c.Notice("Le changement s'applique au prochain démarrage du serveur.", Tone.Info, b =>
                            b.Button("Redémarrer maintenant", async a =>
                            {
                                await a.Server.RestartAsync();
                                Set(pendingRestart, a.Server.Name, false);
                                a.Success("Redémarrage de « " + a.Server.Name + " »…");
                            }, small: true));
                    }
                    c.Text("À donner aux joueurs Bedrock : **Jouer → Serveurs → Ajouter un serveur**, puis l'adresse et le port :", TextStyle.Help);
                    foreach (var a in addresses) c.CopyRow(a.Key, a.Value + ":" + status.Port);
                    c.Text("Depuis internet : redirige le port **" + status.Port + "** en **UDP et TCP** sur ta box (en plus du port Java). " +
                           "Le tunnel playit ne transporte que les joueurs Java. " +
                           "Les joueurs Bedrock apparaissent avec un point devant leur pseudo (ex : .Steve). Sur console (PlayStation, Xbox, Switch), " +
                           "ajouter un serveur à la main n'est pas possible sans astuce (comme BedrockConnect).", TextStyle.Help);
                    c.Toggle("auto", "Mettre Geyser à jour avant chaque démarrage (recommandé : les joueurs Bedrock ont toujours la dernière version)", status.AutoUpdate, a =>
                    {
                        BedrockBridge.SetAutoUpdate(a.Server, a.IsChecked("auto"));
                        return Task.CompletedTask;
                    });
                    c.Row(r =>
                    {
                        r.Input("port", null, status.Port.ToString(), InputKind.Number, min: 1024, max: 65535);
                        r.Button("Changer le port", a =>
                        {
                            int? port = a.Number("port");
                            if (port == null || port == status.Port) { a.Refresh = false; return Task.CompletedTask; }
                            BedrockBridge.SetPort(a.Server, port.Value);
                            Set(pendingRestart, a.Server.Name, a.Server.IsRunning);
                            a.Success("Port Bedrock : " + port + ".");
                            return Task.CompletedTask;
                        }, small: true);
                    });
                    c.Row(r => r.Button("Désactiver le pont", a =>
                    {
                        BedrockBridge.Disable(a.Server);
                        bool running = a.Server.IsRunning;
                        Set(pendingRestart, a.Server.Name, running);
                        a.Success(running ? "Pont désactivé : redémarre le serveur pour l'appliquer." : "Pont désactivé.");
                        return Task.CompletedTask;
                    }, small: true, confirm: "Les joueurs Bedrock ne pourront plus rejoindre « " + s.Name + " ». Geyser et Floodgate sont gardés (désactivés) : tu pourras le rouvrir en un clic."));
                }, Tone.Success);
            }
            else if (!Has(asking, s.Name))
            {
                v.Card("📱 Des amis jouent sur Bedrock (téléphone, console, Windows) ?", c =>
                {
                    c.Text("Avec **Geyser** et **Floodgate**, ils rejoignent ce serveur Java, sans compte Java. Gratuit, tout s'installe en un clic.", TextStyle.Help);
                    c.Row(r => r.Button("Ouvrir le serveur aux joueurs Bedrock…", a => { Set(asking, a.Server.Name, true); return Task.CompletedTask; }, ButtonStyle.Primary, small: true));
                });
            }
            else
            {
                int proposed = BedrockBridge.FreePort(host, s);
                v.Card("Ouvrir « " + s.Name + " » aux joueurs Bedrock ?", c =>
                {
                    c.List(new[]
                    {
                        "Le launcher installe Geyser et Floodgate dans les " + status.Kind + " du serveur (et ViaVersion si la version de Minecraft le demande).",
                        "Les joueurs Bedrock se connectent sur le port " + proposed + " (UDP et TCP).",
                        "Il faut redémarrer le serveur ensuite.",
                    });
                    c.Row(r =>
                    {
                        r.Button("Oui, installer", async a =>
                        {
                            await BedrockBridge.EnableAsync(host, a.Server, a.Log);
                            Set(asking, a.Server.Name, false);
                            Set(pendingRestart, a.Server.Name, a.Server.IsRunning);
                            a.Success("Pont Bedrock installé.");
                        }, ButtonStyle.Green, small: true);
                        r.Button("Annuler", a => { Set(asking, a.Server.Name, false); return Task.CompletedTask; }, small: true);
                    });
                });
            }
            return v;
        }
    }
}

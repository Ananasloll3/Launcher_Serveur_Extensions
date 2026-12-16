using Launcher_Serveur.Sdk;

namespace Lsx.Modele
{
    /// <summary>
    /// Point d'entrée : le launcher lance l'extension dans son propre processus, crée cette classe et appelle Start une fois.
    /// Tout se branche ici : événements des serveurs, interface, commandes du terminal.
    /// </summary>
    public class MonExtension : IExtension
    {
        public void Start(IExtensionHost host)
        {
            // 1. Réagir aux serveurs (BeforeStart demande la permission « launch » dans extension.json)
            host.BeforeStart += server =>
            {
                server.Info("Bonjour depuis « Mon extension » !");
                return Task.CompletedTask;
            };
            host.Stopped += (server, info) =>
            {
                if (info.Crashed) host.Log(server.Name + " a planté (code " + info.ExitCode + ")");
            };

            // 2. Ajouter de l'interface. L'extension décrit, le launcher dessine (avec son style, dans la fenêtre et sur le web).
            //    La vue est recalculée à chaque affichage et après chaque bouton.
            host.Ui.AddView(UiSlot.Settings, null, ctx =>
            {
                var v = new View();
                v.Card("✨ Mon extension", c =>
                {
                    c.Text("Une carte dans les Paramètres du launcher.", TextStyle.Help);
                    c.Row(r => r.Button("Dire bonjour", a =>
                    {
                        a.Success("Bonjour ! " + host.Servers.Count + " serveur(s).");
                        a.Refresh = false;
                        return Task.CompletedTask;
                    }, ButtonStyle.Primary));
                });
                return v;
            });

            host.Ui.AddView(UiSlot.ServerTab, "Mon onglet", ctx =>
            {
                var s = ctx.Server;
                var v = new View();
                v.Card("Mon onglet", c =>
                {
                    c.CopyRow("Dossier", s.Folder);
                    c.Text("Port : " + (s.Port?.ToString() ?? "inconnu") + " · " + (s.IsRunning ? "en marche" : "arrêté"));
                    // Envoyer une commande demande la permission « console »
                    c.Row(r => r.Button("Envoyer « say Bonjour »", async a =>
                    {
                        await a.Server.SendCommandAsync("say Bonjour");
                        a.Success("Envoyé.");
                    }, disabled: !s.IsRunning));
                });
                return v;
            }, ViewFilter.MinecraftJava);

            // 3. Ajouter une commande au terminal : « lsrv hello »
            host.Commands.Add("hello", "hello [serveur]", "Dit bonjour", ctx =>
            {
                ctx.Ok("Bonjour ! " + host.Servers.Count + " serveur(s) sur cette machine.");
                return Task.FromResult(0);
            });
        }
    }
}

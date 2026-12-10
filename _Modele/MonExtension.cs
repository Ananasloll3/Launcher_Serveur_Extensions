using Launcher_Serveur.Sdk;

namespace Lsx.Modele
{
    /// <summary>
    /// Point d'entrée : le launcher crée cette classe et appelle Start une fois.
    /// Tout se branche ici : événements des serveurs, interface, commandes du terminal.
    /// </summary>
    public class MonExtension : IExtension
    {
        /// <summary>Gardé ici pour que les composants Razor puissent retrouver les serveurs.</summary>
        public static IExtensionHost Host { get; private set; }

        public void Start(IExtensionHost host)
        {
            Host = host;

            // 1. Réagir aux serveurs
            host.BeforeStart += server =>
            {
                server.Info("Bonjour depuis « Mon extension » !");
                return Task.CompletedTask;
            };
            host.Stopped += (server, info) =>
            {
                if (info.Crashed) host.Log(server.Name + " a planté (code " + info.ExitCode + ")");
            };

            // 2. Ajouter de l'interface : une carte dans les Paramètres, un onglet sur les serveurs Minecraft
            host.Ui.Add(UiSlot.Settings, typeof(CarteReglages));
            host.Ui.Add(UiSlot.ServerTab, typeof(OngletServeur), "Mon onglet", s => s.IsMinecraftJava);

            // 3. Ajouter une commande au terminal : « lsrv hello »
            host.Commands.Add("hello", "hello [serveur]", "Dit bonjour", ctx =>
            {
                ctx.Ok("Bonjour ! " + host.Servers.Count + " serveur(s) sur cette machine.");
                return Task.FromResult(0);
            });
        }
    }
}

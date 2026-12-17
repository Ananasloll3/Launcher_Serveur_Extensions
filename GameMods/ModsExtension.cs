using Launcher_Serveur.Sdk;

namespace Lsx.GameMods
{
    /// <summary>
    /// Onglet « Mods » (Valheim, V Rising) ou « Plugins » (Rust) : ce qui est installé, mises à jour, recherche dans le catalogue.
    /// </summary>
    public class ModsExtension : IExtension
    {
        /// <summary>Ce que l'utilisateur est en train de faire dans l'onglet (recherche, mises à jour vues), par serveur.</summary>
        private class TabState
        {
            public string Query = "";
            public int Page = 1;
            public bool HasMore;
            public List<SearchResult> Results;
            public string SearchError;
            public Dictionary<string, string> Updates;
            public DateTime? UpdatesCheckedAt;
        }

        private static readonly Dictionary<string, TabState> states = new Dictionary<string, TabState>(StringComparer.OrdinalIgnoreCase);
        private static IExtensionHost host;

        public void Start(IExtensionHost h)
        {
            host = h;
            ModStore.Host = h;
            h.BeforeStart += ModStore.BeforeStartAsync;
            h.Ui.AddView(UiSlot.ServerTab, "Mods", RenderAsync, ViewFilter.ForGames("valheim", "v-rising"));
            h.Ui.AddView(UiSlot.ServerTab, "Plugins", RenderAsync, ViewFilter.ForGames("rust"));
            h.Commands.Add("mods", "mods <serveur> [install <id> | remove <id> | update]", "Mods Valheim / V Rising / Rust", CommandAsync);
        }

        private static TabState State(IServerContext s)
        {
            lock (states)
            {
                TabState st;
                if (!states.TryGetValue(s.Name, out st)) states[s.Name] = st = new TabState();
                return st;
            }
        }

        // ───────── Interface ─────────

        private static async Task<View> RenderAsync(ViewContext ctx)
        {
            var v = new View();
            var s = ctx.Server;
            var g = GameInfo.For(s);
            if (g == null) return v;
            var st = State(s);
            var r = ModStore.Load(s, g);
            bool loader = ModStore.LoaderInstalled(s, g);
            string what = g.IsUMod ? "plugins" : "mods";

            // Les plus téléchargés, la première fois que l'onglet s'ouvre
            if (st.Results == null && st.SearchError == null) await SearchAsync(s, g, st, "", 1);

            v.Card(null, c =>
            {
                c.Header(g.IsUMod ? "🧩 Plugins — uMod" : "🧩 Mods — Thunderstore", right =>
                    right.Button("🔄 Rechercher les mises à jour", async a =>
                    {
                        st.Updates = await ModStore.CheckUpdatesAsync(a.Server, g);
                        st.UpdatesCheckedAt = DateTime.Now;
                        if (st.Updates.Count == 0) a.Success("Tout est à jour.");
                    }, small: true));
                c.Text(g.IsUMod
                    ? "Les plugins Oxide tournent seulement sur le serveur : les joueurs n'ont rien à installer."
                    : "Beaucoup de mods doivent aussi être installés par chaque joueur (ceux marqués « joueurs aussi »). Les mods « serveur » suffisent sur le serveur.", TextStyle.Help);
                if (s.IsRunning)
                    c.Notice(g.IsUMod ? "Le serveur tourne : Oxide charge et décharge les plugins tout de suite."
                                      : "Le serveur tourne : les changements seront pris en compte au prochain redémarrage.");

                string loaderName = g.IsUMod ? "Oxide (uMod)" : "BepInEx";
                c.Box(b =>
                {
                    string latest = null;
                    if (st.Updates != null) st.Updates.TryGetValue("(chargeur)", out latest);
                    b.Header(loaderName, right =>
                    {
                        if (!loader || latest != null)
                            right.Button(latest != null ? "⬆ " + latest : "Installer", async a =>
                            {
                                a.Success(await ModStore.RunAsync(a.Server, "loader", null, a.Log));
                                st.Updates?.Remove("(chargeur)");
                            }, latest != null ? ButtonStyle.Green : ButtonStyle.Primary, small: true);
                        else right.Badge("✓ Prêt", Tone.Success);
                    });
                    if (loader) b.Text("Installé" + (r.LoaderVersion != null ? " (" + r.LoaderVersion + ")" : "") + ".", TextStyle.Help);
                    else b.Text("Nécessaire pour les " + what + ". Il est installé automatiquement avec le premier.", TextStyle.Help);
                    if (g.IsUMod && r.LoaderWanted && !loader)
                        b.Notice("Une mise à jour de Rust a effacé Oxide : il sera réinstallé automatiquement au prochain démarrage.", Tone.Warning);
                }, loader);
            });

            // ── Installés ──
            var manual = ModStore.ManualMods(s, g, r);
            v.Card("Installés (" + (r.Mods.Count + manual.Count) + ")", c =>
            {
                int updates = st.Updates == null ? 0 : st.Updates.Keys.Count(k => k != "(chargeur)");
                if (updates > 0)
                    c.Row(row => row.Button("⬆ Tout mettre à jour (" + updates + ")", async a =>
                    {
                        foreach (var kv in st.Updates.Where(k => k.Key != "(chargeur)").ToList())
                        {
                            try { await ModStore.RunAsync(a.Server, "update", kv.Key, a.Log); st.Updates.Remove(kv.Key); }
                            catch (Exception ex) { a.Log("Mise à jour de " + kv.Key + " impossible : " + ex.Message); }
                        }
                        a.Success("Mises à jour installées.");
                    }, ButtonStyle.Green));
                else if (st.UpdatesCheckedAt != null && r.Mods.Count > 0)
                    c.Text("✓ Tout est à jour (vérifié à " + st.UpdatesCheckedAt.Value.ToString("HH:mm") + ").", TextStyle.Help);

                if (r.Mods.Count == 0 && manual.Count == 0)
                    c.Text("Aucun " + (g.IsUMod ? "plugin" : "mod") + " installé. Cherche-en un ci-dessous.", TextStyle.Dim);

                foreach (var m in r.Mods.OrderBy(x => x.Dependency).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase))
                {
                    var mod = m;
                    string latest = null;
                    if (st.Updates != null) st.Updates.TryGetValue(mod.Id, out latest);
                    var requiredBy = r.Mods.Where(o => o.Dependencies.Contains(mod.Id)).Select(o => o.Name).ToList();
                    c.Box(b =>
                    {
                        b.Header(mod.Name + (mod.Author != null ? "  ·  par " + mod.Author : ""), right =>
                        {
                            if (latest != null)
                                right.Button("⬆ " + latest, async a =>
                                {
                                    a.Success(await ModStore.RunAsync(a.Server, "update", mod.Id, a.Log));
                                    st.Updates.Remove(mod.Id);
                                }, ButtonStyle.Green, small: true);
                            right.Button("🗑 Retirer", async a => a.Success(await ModStore.RunAsync(a.Server, "remove", mod.Id, a.Log)),
                                ButtonStyle.Danger, small: true,
                                confirm: requiredBy.Count > 0
                                    ? mod.Name + " est utilisé par " + string.Join(", ", requiredBy) + ", qui risque de ne plus marcher. Le retirer quand même ?"
                                    : "Retirer " + mod.Name + " du serveur ? Ses réglages sont gardés.");
                        });
                        if (!string.IsNullOrEmpty(mod.Description)) b.Text(mod.Description, TextStyle.Small);
                        var details = new List<string> { mod.Version ?? "version inconnue" };
                        details.AddRange(mod.Tags);
                        if (mod.Dependency) details.Add("installé pour " + (requiredBy.Count > 0 ? string.Join(", ", requiredBy) : "un autre mod"));
                        b.Text(string.Join(" · ", details), TextStyle.Help);
                        b.Toggle("on-" + mod.Id, "Activé", mod.Enabled, async a =>
                        {
                            string msg = await ModStore.RunAsync(a.Server, a.IsChecked("on-" + mod.Id) ? "enable" : "disable", mod.Id, a.Log);
                            if (msg != null) a.Success(msg);
                        });
                        if (mod.Url != null) b.Link("Page du " + (g.IsUMod ? "plugin" : "mod") + " ↗", mod.Url);
                    }, mod.Enabled);
                }
                foreach (var kv in manual)
                {
                    var file = kv.Value;
                    c.Box(b =>
                    {
                        b.Header(kv.Key, right => right.Button("🗑 Retirer", async a => a.Success(await ModStore.RunAsync(a.Server, "remove", "file:" + file, a.Log)),
                            ButtonStyle.Danger, small: true, confirm: "Retirer « " + kv.Key + " » du serveur ?"));
                        b.Text("Ajouté à la main (pas de mises à jour).", TextStyle.Help);
                    });
                }
            });

            // ── Ajouter ──
            v.Card("Ajouter", c =>
            {
                c.Row(row =>
                {
                    row.Input("q", null, st.Query, placeholder: g.IsUMod ? "ex : Kits, Teleportation, Clans" : "ex : Plant Everything, Teleport, Equipment");
                    row.Button("Rechercher", async a =>
                    {
                        string q = a.Value("q", "");
                        await SearchAsync(a.Server, g, st, q, 1);
                        if (st.SearchError != null) a.Error(st.SearchError);
                    }, ButtonStyle.Primary);
                });
                if (st.SearchError != null) c.Notice("Le catalogue ne répond pas : " + st.SearchError, Tone.Danger);
                if (st.Results == null) return;
                c.Text(string.IsNullOrWhiteSpace(st.Query) ? "Les plus téléchargés" : "Résultats pour « " + st.Query + " »", TextStyle.Help);
                if (st.Results.Count == 0) c.Text("Aucun résultat.", TextStyle.Dim);
                foreach (var res in st.Results)
                {
                    var item = res;
                    bool installed = r.Mods.Any(m => string.Equals(m.Id, item.Id, StringComparison.OrdinalIgnoreCase));
                    c.Box(b =>
                    {
                        b.Header(item.Name + "  ·  par " + item.Author, right =>
                        {
                            if (installed) right.Badge("✓ Installé", Tone.Success);
                            else right.Button("Installer", async a => a.Success(await ModStore.RunAsync(a.Server, "install", item.Id, a.Log)), ButtonStyle.Green, small: true);
                        });
                        if (!string.IsNullOrEmpty(item.Description)) b.Text(item.Description, TextStyle.Small);
                        var details = new List<string> { "⬇ " + Downloads(item.Downloads) + " téléchargements" };
                        details.AddRange(item.Tags);
                        b.Text(string.Join(" · ", details), TextStyle.Help);
                        if (item.Url != null) b.Link("Page ↗", item.Url);
                    });
                }
                if (st.HasMore)
                    c.Row(row => row.Button("Plus de résultats", async a =>
                    {
                        bool more = false;
                        var next = await ModStore.SearchAsync(g, st.Query, st.Page + 1, x => more = x);
                        st.Page++;
                        st.Results.AddRange(next.Where(n => !st.Results.Any(x => x.Id == n.Id)));
                        st.HasMore = more;
                    }));
            });
            return v;
        }

        private static async Task SearchAsync(IServerContext s, GameInfo g, TabState st, string query, int page)
        {
            try
            {
                bool more = false;
                var results = await ModStore.SearchAsync(g, query, page, x => more = x);
                st.Query = query ?? "";
                st.Page = page;
                st.Results = results;
                st.HasMore = more;
                st.SearchError = null;
            }
            catch (Exception ex) { st.SearchError = ex.Message; }
        }

        private static string Downloads(long n)
        {
            if (n >= 1_000_000) return (n / 1_000_000.0).ToString("0.#") + " M";
            if (n >= 1_000) return (n / 1_000.0).ToString("0.#") + " k";
            return n.ToString();
        }

        // ───────── Terminal (lsrv) ─────────

        private static async Task<int> CommandAsync(ICommandContext c)
        {
            var s = c.FindServer(c.Args.Count > 0 ? c.Args[0] : null);
            if (s == null) return 1;
            var g = GameInfo.For(s);
            if (g == null) return c.Fail("Ce jeu n'a pas de mods gérés par cette extension (Valheim, V Rising, Rust).");
            string action = c.Args.Count > 1 ? c.Args[1] : "list";
            string id = c.Args.Count > 2 ? c.Args[2] : null;
            try
            {
                switch (action)
                {
                    case "list":
                    {
                        var r = ModStore.Load(s, g);
                        c.Info((g.IsUMod ? "Oxide" : "BepInEx") + " : " + (ModStore.LoaderInstalled(s, g) ? "installé" : "pas installé"));
                        foreach (var m in r.Mods) c.Info("  " + m.Id + " " + m.Version + (m.Enabled ? "" : " (désactivé)"));
                        if (r.Mods.Count == 0) c.Info("  (aucun)");
                        return 0;
                    }
                    case "install":
                    case "remove":
                        if (id == null) return c.Fail("Indique l'identifiant (ex : Advize-PlantEverything, ou rust-kits).");
                        c.Ok(await ModStore.RunAsync(s, action, id, c.Info));
                        return 0;
                    case "update":
                    {
                        var updates = await ModStore.CheckUpdatesAsync(s, g);
                        if (updates.Count == 0) { c.Ok("Tout est à jour."); return 0; }
                        foreach (var kv in updates)
                            c.Ok(kv.Key == "(chargeur)" ? await ModStore.RunAsync(s, "loader", null, c.Info) : await ModStore.RunAsync(s, "update", kv.Key, c.Info));
                        return 0;
                    }
                    default:
                        return c.Fail("Action inconnue : " + action);
                }
            }
            catch (Exception ex) { return c.Fail(ex.Message); }
        }
    }
}

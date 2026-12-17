using Launcher_Serveur.Sdk;

namespace Lsx.CrashAnalyzer
{
    /// <summary>Un plantage analysé.</summary>
    public class CrashRecord
    {
        public DateTime Time { get; set; }
        public int ExitCode { get; set; }
        public List<Diagnosis> Diagnoses { get; set; } = new List<Diagnosis>();
        /// <summary>L'utilisateur a fermé le bandeau.</summary>
        public bool Seen { get; set; }
    }

    /// <summary>Historique des plantages d'un serveur (les 10 derniers).</summary>
    public class CrashHistory
    {
        public List<CrashRecord> Records { get; set; } = new List<CrashRecord>();
    }

    /// <summary>Erreurs reconnues pendant que le serveur tourne (effacées au démarrage suivant).</summary>
    public class LiveIssues
    {
        public List<Diagnosis> Items { get; set; } = new List<Diagnosis>();
        public List<string> Dismissed { get; set; } = new List<string>();
    }

    public class CrashExtension : IExtension
    {
        public static IExtensionHost Host { get; private set; }
        /// <summary>Dernière analyse demandée avec le bouton, par serveur.</summary>
        private static readonly Dictionary<string, CrashRecord> manual = new Dictionary<string, CrashRecord>(StringComparer.OrdinalIgnoreCase);

        public void Start(IExtensionHost host)
        {
            Host = host;
            host.Stopped += OnStopped;
            host.Line += OnLine;
            host.BeforeStart += s => { lock (live) live.Remove(s.Name); s.SetData(new LiveIssues()); return Task.CompletedTask; };
            host.Ui.AddView(UiSlot.ServerTop, null, LiveBanner);
            host.Ui.AddView(UiSlot.ServerTop, null, Banner);
            host.Ui.AddView(UiSlot.ServerTab, "Diagnostic", Tab);
            host.Commands.Add("why", "why <serveur>", "Pourquoi le serveur a planté (et quoi faire)", c => WhyAsync(c));
        }

        // ───────── Erreurs reconnues en direct ─────────

        private static readonly Dictionary<string, LiveIssues> live = new Dictionary<string, LiveIssues>(StringComparer.OrdinalIgnoreCase);

        private static LiveIssues Live(IServerContext s)
        {
            lock (live)
            {
                LiveIssues l;
                if (!live.TryGetValue(s.Name, out l)) live[s.Name] = l = s.GetData<LiveIssues>() ?? new LiveIssues();
                return l;
            }
        }

        private static void OnLine(IServerContext s, ConsoleLineInfo line)
        {
            var d = GameRules.Match(s.GameId, line.Text);
            if (d == null) return;
            var l = Live(s);
            lock (l)
            {
                if (l.Items.Any(i => i.Id == d.Id)) return;
                l.Items.Add(d);
            }
            try { s.SetData(l); } catch { }
            s.Warn("Problème connu : " + d.Title + ". " + d.Explanation);
            Host.Ui.Refresh(s.Name);
        }

        /// <summary>Bandeau des erreurs connues repérées dans la console, pendant que le serveur tourne.</summary>
        private static View LiveBanner(ViewContext ctx)
        {
            var v = new View();
            var s = ctx.Server;
            if (s == null) return v;
            var l = Live(s);
            List<Diagnosis> shown;
            lock (l) shown = l.Items.Where(i => !l.Dismissed.Contains(i.Id)).ToList();
            foreach (var d in shown)
            {
                var issue = d;
                v.Card(null, c =>
                {
                    c.Header("⚠ " + issue.Title, r => r.Button("Masquer", a =>
                    {
                        var x = Live(a.Server);
                        lock (x) if (!x.Dismissed.Contains(issue.Id)) x.Dismissed.Add(issue.Id);
                        a.Server.SetData(x);
                        return Task.CompletedTask;
                    }, small: true));
                    c.Text(issue.Explanation);
                    if (issue.Evidence != null) c.Code(issue.Evidence);
                }, Tone.Warning);
            }
            return v;
        }

        // ───────── Interface ─────────

        /// <summary>Bandeau en haut de la page d'un serveur qui vient de planter.</summary>
        private static View Banner(ViewContext ctx)
        {
            var v = new View();
            var s = ctx.Server;
            var record = s?.GetData<CrashHistory>()?.Records.FirstOrDefault();
            if (record == null || record.Seen || record.Diagnoses.Count == 0) return v;
            // Le serveur a redémarré depuis : plus la peine d'afficher le bandeau
            if (s.IsRunning && DateTime.Now - record.Time > TimeSpan.FromMinutes(10)) return v;

            var d = record.Diagnoses[0];
            v.Card(null, c =>
            {
                c.Header("💥 « " + s.Name + " » a planté (" + record.Time.ToString("HH:mm") + ")", r =>
                    r.Button("J'ai compris", a => { MarkSeen(a.Server); return Task.CompletedTask; }, small: true));
                Describe(c, d);
                if (record.Diagnoses.Count > 1)
                    c.Text("Autres pistes : " + string.Join(" · ", record.Diagnoses.Skip(1).Take(3).Select(x => x.Title)) + " — voir l'onglet « Diagnostic ».", TextStyle.Help);
            }, Tone.Danger);
            return v;
        }

        /// <summary>Onglet « Diagnostic » : derniers plantages expliqués, et analyse de la console à la demande.</summary>
        private static View Tab(ViewContext ctx)
        {
            var v = new View();
            var s = ctx.Server;
            if (s == null) return v;
            CrashRecord now;
            lock (manual) manual.TryGetValue(s.Name, out now);

            v.Card(null, c =>
            {
                c.Header("🩺 Diagnostic", r => r.Button("Analyser la console maintenant", a =>
                {
                    var record = AnalyzeNow(a.Server, 0);
                    lock (manual) manual[a.Server.Name] = record;
                    return Task.CompletedTask;
                }, ButtonStyle.Primary, small: true));
                c.Text("Quand le serveur plante, le launcher cherche la cause dans la console et l'explique ici. " +
                       "Le bouton analyse la console tout de suite (utile si le serveur refuse de démarrer).", TextStyle.Help);
                if (now != null)
                {
                    if (now.Diagnoses.Count == 0)
                        c.Notice("Rien de connu trouvé dans la console. Si le serveur ne marche pas, regarde ses dernières lignes dans l'onglet Console.");
                    foreach (var d in now.Diagnoses) c.Box(b => Describe(b, d));
                }
            });

            var history = s.GetData<CrashHistory>()?.Records ?? new List<CrashRecord>();
            v.Card("Derniers plantages", c =>
            {
                if (history.Count == 0) c.Text("Aucun plantage enregistré. Tant mieux !", TextStyle.Dim);
                foreach (var r in history)
                {
                    c.Box(b =>
                    {
                        b.Text(r.Time.ToString("dd/MM/yyyy HH:mm") + " · code " + r.ExitCode, TextStyle.Help);
                        if (r.Diagnoses.Count == 0) b.Text("Cause inconnue : regarde la console autour de cette heure-là.");
                        foreach (var d in r.Diagnoses.Take(3)) Describe(b, d);
                    });
                }
            });
            return v;
        }

        /// <summary>Un diagnostic : titre, explication, quoi faire, ligne en cause.</summary>
        private static void Describe(Block b, Diagnosis d)
        {
            b.Title(d.Title);
            b.Text(d.Explanation);
            if (d.Fix.Count > 0) b.List(d.Fix);
            if (d.Evidence != null) b.Code(d.Evidence);
        }

        private static void OnStopped(IServerContext s, StopInfo info)
        {
            if (!info.Crashed) return;
            try
            {
                var record = AnalyzeNow(s, info.ExitCode);
                var history = s.GetData<CrashHistory>() ?? new CrashHistory();
                history.Records.Insert(0, record);
                if (history.Records.Count > 10) history.Records.RemoveRange(10, history.Records.Count - 10);
                s.SetData(history);

                var d = record.Diagnoses.FirstOrDefault();
                if (d != null)
                {
                    s.Warn("Diagnostic : " + d.Title + ". " + (d.Fix.Count > 0 ? d.Fix[0] : ""));
                    Host.Alert(s, "crash", "error", "« " + s.Name + " » a planté : " + d.Title, d.Explanation + (d.Fix.Count > 0 ? " " + d.Fix[0] : ""));
                }
                Host.Ui.Refresh(s.Name);
            }
            catch (Exception ex) { Host.Log("analyse impossible : " + ex.Message); }
        }

        /// <summary>Analyse la console (et le dernier rapport de crash Minecraft, s'il est récent).</summary>
        public static CrashRecord AnalyzeNow(IServerContext s, int exitCode)
        {
            var lines = s.RecentLines(800).Select(l => l.Text).ToList();
            string report = RecentCrashReport(s.Folder);
            return new CrashRecord
            {
                Time = DateTime.Now,
                ExitCode = exitCode,
                Diagnoses = Analyzer.Analyze(lines, report, exitCode, s.IsMinecraftJava)
                    .Concat(GameRules.Analyze(lines, s.GameId)).GroupBy(d => d.Title).Select(g => g.First())
                    .OrderBy(d => d.Priority).ToList(),
            };
        }

        private static string RecentCrashReport(string folder)
        {
            try
            {
                string dir = Path.Combine(folder, "crash-reports");
                if (!Directory.Exists(dir)) return null;
                var newest = new DirectoryInfo(dir).GetFiles("*.txt").OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault();
                if (newest == null || DateTime.UtcNow - newest.LastWriteTimeUtc > TimeSpan.FromMinutes(10)) return null;
                using (var r = new StreamReader(newest.FullName))
                {
                    var buffer = new char[200_000];
                    int n = r.ReadBlock(buffer, 0, buffer.Length);
                    return new string(buffer, 0, n);
                }
            }
            catch { return null; }
        }

        public static void MarkSeen(IServerContext s)
        {
            var h = s.GetData<CrashHistory>();
            if (h == null || h.Records.Count == 0 || h.Records[0].Seen) return;
            h.Records[0].Seen = true;
            s.SetData(h);
        }

        private static Task<int> WhyAsync(ICommandContext c)
        {
            var s = c.FindServer(c.Args.Count > 0 ? c.Args[0] : null);
            if (s == null) return Task.FromResult(1);
            var last = s.GetData<CrashHistory>()?.Records.FirstOrDefault();
            CrashRecord record;
            if (last != null && !s.IsRunning)
            {
                c.Info("Dernier plantage de « " + s.Name + " » : " + last.Time.ToString("dd/MM HH:mm") + " (code " + last.ExitCode + ")");
                record = last;
            }
            else
            {
                c.Info("Analyse de la console de « " + s.Name + " »…");
                record = AnalyzeNow(s, 0);
            }
            if (record.Diagnoses.Count == 0)
            {
                c.Info("Rien de connu trouvé dans la console. Regarde les dernières lignes : lsrv logs " + (s.Name.Contains(' ') ? "\"" + s.Name + "\"" : s.Name) + " -n 80");
                return Task.FromResult(0);
            }
            foreach (var d in record.Diagnoses.Take(3))
            {
                c.Info("");
                c.Warn(d.Title);
                c.Info("  " + d.Explanation);
                foreach (var f in d.Fix) c.Info("  → " + f);
                if (d.Evidence != null) c.Info("  Ligne : " + d.Evidence);
            }
            return Task.FromResult(0);
        }
    }
}

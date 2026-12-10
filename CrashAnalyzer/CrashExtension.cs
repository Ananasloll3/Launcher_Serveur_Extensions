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

    public class CrashExtension : IExtension
    {
        public static IExtensionHost Host { get; private set; }
        /// <summary>Prévient l'interface qu'un nouveau diagnostic est prêt.</summary>
        public static event Action<string> Updated;

        public void Start(IExtensionHost host)
        {
            Host = host;
            host.Stopped += OnStopped;
            host.Ui.Add(UiSlot.ServerTop, typeof(CrashBanner));
            host.Ui.Add(UiSlot.ServerTab, typeof(DiagnosticTab), "Diagnostic");
            host.Commands.Add("why", "why <serveur>", "Pourquoi le serveur a planté (et quoi faire)", c => WhyAsync(c));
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
                Updated?.Invoke(s.Name);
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
                Diagnoses = Analyzer.Analyze(lines, report, exitCode, s.IsMinecraftJava),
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
            Updated?.Invoke(s.Name);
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

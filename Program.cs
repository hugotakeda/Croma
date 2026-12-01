using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;

[assembly: AssemblyTitle("Croma")]
[assembly: AssemblyProduct("Croma")]
[assembly: AssemblyDescription("Perfis de cor para jogos e situações no Windows")]
[assembly: AssemblyVersion("0.3.1.0")]
[assembly: AssemblyFileVersion("0.3.1.0")]

namespace Croma
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            if (args.Length == 2 && (args[0] == "--snapshot" || args[0] == "--snapshot-compact" || args[0] == "--snapshot-dialogs" ||
                args[0] == "--self-test" || args[0] == "--diagnose" || args[0] == "--discover-games"))
            {
                try
                {
                    if (args[0] == "--diagnose")
                    {
                        var monitors = Display.List();
                        File.WriteAllLines(args[1], monitors.Select(m => String.Format("{0} | {1} | Cor avançada: {2} | Gama: {3} | Vibrância: {4}",
                            m.Title, m.Details, m.Hdr, m.Tone, m.VibranceDriver ?? "indisponível")));
                    }
                    else if (args[0] == "--discover-games")
                    {
                        GameCatalog catalog = GameCatalog.Discover();
                        File.WriteAllLines(args[1], catalog.Open.Select(g => "Em execução | " + g.Name + " | " + g.Details)
                            .Concat(catalog.Installed.Select(g => "Instalado | " + g.Name + " | " + g.Details)));
                    }
                    else
                    {
                        var app = new Application();
                        var main = new MainWindow(true);
                        if (args[0] == "--snapshot" || args[0] == "--snapshot-compact") main.Snapshot(args[1], args[0] == "--snapshot-compact");
                        else if (args[0] == "--snapshot-dialogs") { Directory.CreateDirectory(args[1]); main.SnapshotDialogs(args[1]); }
                        else { Verify(args[1]); main.VerifyUi(); File.WriteAllText(args[1], "OK: descoberta, migração, perfis, importação/exportação, curva de cor, recuperação do registro e interface."); }
                    }
                    return 0;
                }
                catch (Exception ex) { File.WriteAllText(args[1] + ".erro.txt", ex.ToString()); return 1; }
            }

            bool first;
            using (var instance = new Mutex(true, @"Local\Croma.Desktop.0.1", out first))
            {
                if (!first) { MessageBox.Show("O Croma já está aberto. Procure o ícone na bandeja do Windows.", "Croma"); return 0; }
                try
                {
                    var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
                    var main = new MainWindow(false);
                    app.SessionEnding += delegate { main.EndSession(); };
                    return app.Run(main);
                }
                catch (Exception ex) { MessageBox.Show(ex.Message, "Croma", MessageBoxButton.OK, MessageBoxImage.Error); return 1; }
                finally { instance.ReleaseMutex(); }
            }
        }

        private static void Verify(string marker)
        {
            var defaults = Store.Defaults();
            Check(defaults.Profiles.All(p => p.Kind == "mode"), "Biblioteca inicial contém apenas situações");
            Check(new System.Web.Script.Serialization.JavaScriptSerializer().Deserialize<Preferences>("{\"Version\":2}").FollowGameMonitor,
                "Preferências antigas usam o monitor do jogo por padrão");
            var game = Profile.Create("Jogo de teste", "game", "teste.exe", 4, 108, 25, -5);
            defaults.Profiles.Insert(0, game);
            Check(Store.Match(defaults.Profiles, @"C:\Games\TESTE.EXE") == game, "Correspondência por nome .exe");
            var custom = Profile.Create("Jogo alternativo", "game", @"C:\Especial\teste.exe", 0, 100, 0, 0);
            defaults.Profiles.Add(custom);
            Check(Store.Match(defaults.Profiles, @"C:\Especial\TESTE.EXE") == custom, "Preferência pelo caminho exato");
            var ambiguous = Profile.Create("Outro jogo", "game", @"D:\Outro\teste.exe", 0, 100, 0, 0);
            Check(Store.MatchForeground(new[] { custom }, "TESTE.EXE") == custom, "Nome de processo exclusivo quando o caminho não está disponível");
            Check(Store.MatchForeground(new[] { custom, ambiguous }, "teste.exe") == null, "Nome ambíguo não substitui um caminho salvo");
            Check(Store.MatchForeground(new[] { custom }, @"C:\Diferente\teste.exe") == null, "Caminho disponível deve corresponder à instalação");
            var fivem = Profile.Create("FiveM", "game", @"C:\FiveM\subprocess\FiveM_b3258_GTAProcess.exe", 0, 100, 0, 0);
            Check(Store.MatchForeground(new[] { fivem }, @"C:\FiveM\subprocess\FiveM_b3570_GTAProcess.exe") == fivem, "Perfil do FiveM acompanha a versão do processo");
            Check(Store.MatchForeground(new[] { fivem }, @"D:\Outro\FiveM_b3570_GTAProcess.exe") == null, "Perfil do FiveM continua vinculado à instalação");
            var screens = new[] { new Monitor { Key = "desk", Device = @"\\.\DISPLAY2" }, new Monitor { Key = "game", Device = @"\\.\DISPLAY1" } };
            Check(Display.SelectMonitor(screens, "desk", @"\\.\display1") == screens[1], "Janela do jogo seleciona seu monitor");
            Check(Display.SelectMonitor(screens, "desk", null) == screens[0], "Monitor manual é preservado como opção");
            Check(Store.Match(defaults.Profiles, @"C:\Especial\explorer.exe") == null, "Aplicativo desconhecido");
            Check(Profile.CleanExecutable(@"jogos\teste.exe") == "" && Profile.CleanExecutable(@"C:\Jogos\teste.exe").EndsWith("teste.exe"), "Validação de executável");
            var oldExample = Profile.Create("Counter-Strike 2", "game", "cs2.exe", 4, 108, 25, -5);
            var edited = oldExample.Copy(); edited.Id = "edited"; edited.Vibrance = 16;
            var legacy = Store.Defaults(); legacy.Version = 0;
            legacy.Profiles.InsertRange(0, new[] { oldExample, edited, custom });
            Check(Store.Migrate(legacy) && !legacy.Profiles.Contains(oldExample) && legacy.Profiles.Contains(edited) && legacy.Profiles.Contains(custom) &&
                !Store.Migrate(legacy), "Migração remove exemplos intactos e preserva perfis editados ou criados");
            VerifyDiscovery(Path.GetDirectoryName(Path.GetFullPath(marker)));

            string export = marker + ".perfis.json";
            try
            {
                Store.Export(export, defaults.Profiles);
                Store.Export(export, defaults.Profiles);
                var entries = Store.Import(export);
                Check(entries.Count == defaults.Profiles.Count && entries[0].Name == game.Name && entries[0].Id != game.Id, "Exportação, substituição e nova identidade");
                File.WriteAllText(export, "{\"Version\":3,\"Profiles\":[]}");
                try { Store.Import(export); throw new InvalidOperationException("Versão de pacote"); }
                catch (InvalidDataException) { }
            }
            finally { if (File.Exists(export)) File.Delete(export); }

            ushort[] ramp = Enumerable.Range(0, 768).Select(i => (ushort)((i % 256) * 257)).ToArray();
            var neutral = Display.MakeRamp(ramp, new Profile());
            Check(neutral.SequenceEqual(ramp), "Curva neutra preserva a calibração");
            var bright = Display.MakeRamp(ramp, game);
            Check(bright[128] > neutral[128], "Ajuste de brilho e gama");
            var warm = Display.MakeRamp(ramp, defaults.Profiles.First(p => p.Name == "Noturno"));
            Check(warm[128] > warm[512 + 128], "Temperatura quente reduz o azul");
            for (int channel = 0; channel < 3; channel++)
                for (int i = 1; i < 256; i++)
                    Check(warm[channel * 256 + i] >= warm[channel * 256 + i - 1], "Curva monotônica");

            VerifySession(marker + ".restore.json", ramp, game);
            VerifyJournalRecovery(marker + ".danificado.json", ramp, game);
        }

        private static void VerifyDiscovery(string folder)
        {
            string fixture = Path.Combine(folder, "catalogo-" + Guid.NewGuid().ToString("N"));
            string steam = Path.Combine(fixture, "Steam");
            string library = Path.Combine(fixture, "Biblioteca secundária");
            string apps = Path.Combine(library, "steamapps");
            string installedGame = Path.Combine(apps, "common", "ROB RUN");
            string runningExe = Path.Combine(installedGame, "Cliente", "Teste-Win64-Shipping.exe");
            string candidate = Path.Combine(installedGame, "Launcher.exe");
            string epicManifests = Path.Combine(fixture, "Manifests");
            string epicGame = Path.Combine(fixture, "Epic", "Jogo local");
            string epicExe = Path.Combine(epicGame, "JogoLocal.exe");
            try
            {
                Directory.CreateDirectory(Path.Combine(steam, "steamapps"));
                Directory.CreateDirectory(Path.GetDirectoryName(runningExe));
                Directory.CreateDirectory(epicGame);
                File.WriteAllText(Path.Combine(steam, "steamapps", "libraryfolders.vdf"), "\"libraryfolders\"\n{\n\"1\"\n{\n\"path\" \"" + library.Replace("\\", "\\\\") + "\"\n}\n}");
                File.WriteAllText(Path.Combine(apps, "appmanifest_4262460.acf"), "\"AppState\"\n{\n\"name\" \"ROB RUN\"\n\"StateFlags\" \"4\"\n\"installdir\" \"ROB RUN\"\n}");
                File.WriteAllText(runningExe, ""); File.WriteAllText(candidate, ""); File.WriteAllText(epicExe, "");
                Store.Write(Path.Combine(epicManifests, "sample.item"), new { DisplayName = "Jogo local", InstallLocation = epicGame, LaunchExecutable = "JogoLocal.exe" });
                Store.Write(Path.Combine(epicManifests, "broken.item"), new { DisplayName = "Caminho inválido", InstallLocation = epicGame, LaunchExecutable = @"..\JogoLocal.exe" });
                File.WriteAllText(Path.Combine(epicManifests, "invalid-json.item"), "{");
                var appsOpen = new[] {
                    new WindowApp { Title = "Launcher", Executable = candidate },
                    new WindowApp { Title = "Título diferente no Windows", Executable = runningExe },
                    new WindowApp { Title = "Janela de outro aplicativo", Executable = Path.Combine(installedGame + " Extra", "Outro.exe") }
                };
                var catalog = GameCatalog.Discover(new[] { steam, library }, epicManifests, appsOpen);
                Check(catalog.Installed.Count == 2 && catalog.Installed.Any(g => g.Executable == epicExe && g.Source == "Epic Games"), "Manifestos locais válidos da Steam e Epic Games");
                Check(catalog.Open.Count == 2 && catalog.Open[0].Name == "ROB RUN" && catalog.Open[0].Executable == runningExe && catalog.Open[0].Running &&
                    catalog.Open[1].Source == "Janela aberta", "Vincula a janela ao jogo correto, ignora launcher e respeita limites da pasta");
                var stopped = GameCatalog.Discover(new[] { steam }, epicManifests, new WindowApp[0]);
                Check(stopped.Installed.First(g => g.Name == "ROB RUN").Executable == null, "Instalação Steam sem executável inequívoco pede seleção manual");
            }
            finally { if (Directory.Exists(fixture)) Directory.Delete(fixture, true); }
        }

        private static void VerifySession(string path, ushort[] ramp, Profile profile)
        {
            var monitor = new TestMonitor { Key = "display-test", Ramp = ramp, Vibrance = 96 };
            try
            {
                bool applied, needsWrite;
                var session = new ColorSession(path);
                Check(session.Apply(monitor, profile, out applied, out needsWrite) == "" && applied && needsWrite, "Aplicação combinada de cor e tom");
                Check(monitor.Vibrance == 146 && !monitor.Ramp.SequenceEqual(ramp), "Saídas simuladas do monitor");
                Check(session.Apply(monitor, profile, out applied, out needsWrite) == "" && applied && !needsWrite, "Verificação estável não escreve novamente");
                monitor.Ramp = (ushort[])ramp.Clone(); monitor.Vibrance = 96;
                Check(session.Apply(monitor, profile, out applied, out needsWrite, false).Contains("substituiu") && !applied && needsWrite &&
                    monitor.Vibrance == 96 && monitor.Ramp.SequenceEqual(ramp), "Verificação sem permissão de escrita identifica o reset do jogo");
                Check(session.Apply(monitor, profile, out applied, out needsWrite) == "" && applied && needsWrite && monitor.Vibrance == 146,
                    "Reaplica após reset sem acumular os ajustes");
                var restarted = new ColorSession(path);
                monitor.Hdr = true;
                Check(!restarted.Restore(new[] { monitor }) && restarted.HasPending, "Restauração aguarda SDR");
                monitor.Hdr = false;
                Check(!restarted.Restore(new Monitor[0]) && restarted.HasPending, "Restauração aguarda o monitor original");
                Check(restarted.Restore(new[] { monitor }) && !restarted.HasPending && monitor.Vibrance == 96 && monitor.Ramp.SequenceEqual(ramp), "Restauração após reinício");
                session = new ColorSession(path);
                monitor.BlockTone = true;
                string note = session.Apply(monitor, profile, out applied, out needsWrite);
                Check(applied && note.Contains("luz e tom") && monitor.Vibrance == 146 && monitor.Ramp.SequenceEqual(ramp), "Aplicação parcial reportada");
                Check(session.Apply(monitor, new Profile(), out applied, out needsWrite) == "" && applied && monitor.Vibrance == 96, "Perfil neutro restaura o ajuste anterior");
            }
            finally { if (File.Exists(path)) File.Delete(path); }
        }

        private static void VerifyJournalRecovery(string path, ushort[] ramp, Profile profile)
        {
            path = Path.GetFullPath(path);
            byte[] damaged = { 0, 0 };
            var monitor = new TestMonitor { Key = "display-recovery", Ramp = ramp, Vibrance = 96 };
            try
            {
                File.WriteAllBytes(path, damaged);
                var recovered = new ColorSession(path);
                Check(!recovered.HasPending && File.ReadAllText(path) == "[]", "Recria o registro que bloqueava o aplicativo");
                var backup = Directory.GetFiles(Path.GetDirectoryName(path), Path.GetFileName(path) + ".corrompido-*.bak").Single();
                Check(File.ReadAllBytes(backup).SequenceEqual(damaged), "Cópia do registro danificado");
                bool applied, needsWrite;
                Check(recovered.Apply(monitor, profile, out applied, out needsWrite) == "" && applied && monitor.Vibrance == 146,
                    "Aplica o perfil após recuperar o registro");
                Check(new ColorSession(path).Restore(new[] { monitor }) && monitor.Vibrance == 96 && monitor.Ramp.SequenceEqual(ramp),
                    "Novo registro mantém a restauração após reiniciar");
            }
            finally
            {
                if (File.Exists(path)) File.Delete(path);
                foreach (var backup in Directory.GetFiles(Path.GetDirectoryName(path), Path.GetFileName(path) + ".corrompido-*.bak")) File.Delete(backup);
            }
        }

        private sealed class TestMonitor : Monitor
        {
            public ushort[] Ramp;
            public int Vibrance;
            public bool BlockTone;
            public override ushort[] ReadRamp() { return (ushort[])Ramp.Clone(); }
            public override bool WriteRamp(ushort[] ramp) { if (BlockTone) return false; Ramp = ramp; return true; }
            public override ColorLevel ReadVibrance() { return new ColorLevel { Vendor = "AMD", Min = 0, Max = 200, Step = 1, Current = Vibrance }; }
            public override bool WriteVibrance(string vendor, int level) { if (vendor != "AMD") return false; Vibrance = level; return true; }
        }

        private static void Check(bool value, string test) { if (!value) throw new InvalidOperationException(test); }
    }
}

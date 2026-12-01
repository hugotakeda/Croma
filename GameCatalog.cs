using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Croma
{
    internal sealed class GameCandidate
    {
        public string Name { get; set; }
        public string Executable, Folder, Source;
        public bool Running;
        public string Details
        {
            get
            {
                string file = String.IsNullOrEmpty(Executable) ? "Selecione o executável" : Path.GetFileName(Executable);
                return Source + "  ·  " + file;
            }
        }
    }

    internal sealed class GameCatalog
    {
        public readonly List<GameCandidate> Open = new List<GameCandidate>();
        public readonly List<GameCandidate> Installed = new List<GameCandidate>();

        private static readonly Regex VdfValue = new Regex(@"^\s*""(?<key>[^""\r\n]+)""\s*""(?<value>(?:\\.|[^""\\\r\n])*)""", RegexOptions.Multiline | RegexOptions.CultureInvariant);

        public static GameCatalog Discover()
        {
            var native = WindowsApps.VisibleWindows();
            string localSteam = RegistryValue(Registry.CurrentUser, @"Software\Valve\Steam", "SteamPath");
            string machineSteam = RegistryValue(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath");
            string defaultSteam = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam");
            string epic = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Epic\EpicGamesLauncher\Data\Manifests");
            return Discover(new[] { localSteam, machineSteam, defaultSteam }, epic, native);
        }

        internal static GameCatalog Discover(IEnumerable<string> steamRoots, string epicManifests, IEnumerable<WindowApp> windows)
        {
            var result = new GameCatalog();
            var libraries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string root in steamRoots.Where(p => !String.IsNullOrWhiteSpace(p) && Directory.Exists(p)))
            {
                libraries.Add(Path.GetFullPath(root));
                string config = ReadManifest(Path.Combine(root, @"steamapps\libraryfolders.vdf"));
                foreach (var pair in Values(config))
                {
                    int index;
                    if ((pair.Key == "path" || Int32.TryParse(pair.Key, out index)) && Path.IsPathRooted(pair.Value) && Directory.Exists(pair.Value))
                        libraries.Add(Path.GetFullPath(pair.Value));
                }
            }
            foreach (var library in libraries) result.Installed.AddRange(SteamGames(library));
            result.Installed.AddRange(EpicGames(epicManifests));
            var installed = result.Installed.GroupBy(g => g.Folder, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();
            result.Installed.Clear();
            result.Installed.AddRange(installed.OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase));

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var window in windows)
            {
                if (String.IsNullOrEmpty(window.Executable) || Suppress(window.Executable) || !seen.Add(window.Executable)) continue;
                var game = installed.Find(g => Inside(g.Folder, window.Executable));
                if (game != null && game.Running) continue;
                if (game != null) { game.Executable = window.Executable; game.Running = true; }
                result.Open.Add(new GameCandidate { Name = game == null ? DisplayName(window.Title) : game.Name,
                    Executable = window.Executable, Folder = game == null ? Path.GetDirectoryName(window.Executable) : game.Folder,
                    Source = game == null ? "Janela aberta" : game.Source, Running = true });
            }
            var ranked = result.Open.OrderBy(g => g.Source == "Janela aberta").ToList();
            result.Open.Clear();
            result.Open.AddRange(ranked);
            foreach (var game in result.Installed.Where(g => g.Source == "Steam" && String.IsNullOrEmpty(g.Executable)))
                game.Executable = Propose(game);
            return result;
        }

        private static IEnumerable<GameCandidate> SteamGames(string root)
        {
            string apps = Path.Combine(root, "steamapps");
            foreach (string manifest in Files(apps, "appmanifest_*.acf"))
            {
                if (String.Equals(Path.GetFileName(manifest), "appmanifest_228980.acf", StringComparison.OrdinalIgnoreCase)) continue;
                var fields = Values(ReadManifest(manifest)).ToLookup(p => p.Key, p => p.Value, StringComparer.OrdinalIgnoreCase);
                var name = fields["name"].FirstOrDefault();
                var folder = ResolveChild(Path.Combine(apps, "common"), fields["installdir"].FirstOrDefault());
                int flags;
                if (!Int32.TryParse(fields["StateFlags"].FirstOrDefault(), out flags) || (flags & 4) == 0) continue;
                if (!String.IsNullOrWhiteSpace(name) && Directory.Exists(folder))
                    yield return new GameCandidate { Name = DisplayName(name), Folder = folder, Source = "Steam" };
            }
        }

        private static IEnumerable<GameCandidate> EpicGames(string root)
        {
            foreach (string manifest in Files(root, "*.item"))
            {
                Dictionary<string, object> fields;
                try { fields = Store.Read<Dictionary<string, object>>(manifest); }
                catch (Exception ex) { if (!FileIssue(ex) && !(ex is InvalidOperationException)) throw; continue; }
                if (fields == null || String.Equals(Field(fields, "bIsIncompleteInstall"), "True", StringComparison.OrdinalIgnoreCase)) continue;
                string name = Field(fields, "DisplayName"), folder = Field(fields, "InstallLocation");
                var exe = ResolveChild(folder, Field(fields, "LaunchExecutable"));
                if (!String.IsNullOrWhiteSpace(name) && File.Exists(exe) && Profile.CleanExecutable(exe) != "" && !Suppress(exe))
                    yield return new GameCandidate { Name = DisplayName(name), Folder = Path.GetFullPath(folder), Executable = exe, Source = "Epic Games" };
            }
        }

        private static string Propose(GameCandidate game)
        {
            var roots = new[] { game.Folder }.Concat(Directories(game.Folder).Take(60));
            var shipping = roots.SelectMany(d => Files(Path.Combine(d, @"Binaries\Win64"), "*-Shipping.exe"))
                .Where(p => !Suppress(p)).Take(3).ToList();
            if (shipping.Count == 1) return shipping[0];

            var candidates = Files(game.Folder, "*.exe").Where(p => !Suppress(p)).ToList();
            var unity = candidates.Where(p => Directory.Exists(Path.Combine(game.Folder, Path.GetFileNameWithoutExtension(p) + "_Data"))).ToList();
            if (unity.Count == 1) return unity[0];
            var named = candidates.Where(p => NameKey(Path.GetFileNameWithoutExtension(p)) == NameKey(game.Name)).ToList();
            return named.Count == 1 ? named[0] : candidates.Count == 1 ? candidates[0] : null;
        }

        private static string NameKey(string value) { return new string(value.Where(Char.IsLetterOrDigit).ToArray()).ToUpperInvariant(); }

        private static bool Suppress(string file)
        {
            string name = Path.GetFileNameWithoutExtension(file).ToLowerInvariant();
            return name == "croma" || name == "explorer" || name == "applicationframehost" || name == "systemsettings" ||
                name == "steam" || name == "steamwebhelper" || name == "epicgameslauncher" ||
                name.StartsWith("easyanticheat") || name.StartsWith("unins") || name.StartsWith("vcredist") || name.StartsWith("vc_redist") ||
                name == "setup" || name == "install" || name == "dxsetup" || name.EndsWith("prereqsetup_x64") ||
                name.Contains("crash") || name.Contains("bootstrap") || name.Contains("launcher");
        }

        internal static string DisplayName(string name)
        {
            string text = String.IsNullOrWhiteSpace(name) ? "Jogo" : name.Trim();
            return text.Substring(0, Math.Min(60, text.Length)).TrimEnd();
        }

        private static string ResolveChild(string root, string child)
        {
            if (String.IsNullOrWhiteSpace(root) || String.IsNullOrWhiteSpace(child)) return null;
            try
            {
                if (!Path.IsPathRooted(root) || Path.IsPathRooted(child)) return null;
                var path = Path.GetFullPath(Path.Combine(root, child));
                return Inside(Path.GetFullPath(root), path) ? path : null;
            }
            catch (Exception ex) { if (!FileIssue(ex)) throw; return null; }
        }

        private static bool Inside(string root, string path)
        {
            return !String.IsNullOrEmpty(root) && path.StartsWith(root.TrimEnd('\\', '/') + "\\", StringComparison.OrdinalIgnoreCase);
        }

        private static IEnumerable<KeyValuePair<string, string>> Values(string vdf)
        {
            foreach (Match match in VdfValue.Matches(vdf))
                yield return new KeyValuePair<string, string>(match.Groups["key"].Value, match.Groups["value"].Value.Replace("\\\\", "\\").Replace("\\\"", "\""));
        }

        private static string Field(Dictionary<string, object> fields, string key)
        {
            object value;
            return fields.TryGetValue(key, out value) ? Convert.ToString(value) : "";
        }

        private static string ReadManifest(string path)
        {
            try { return new FileInfo(path).Length <= 2 * 1024 * 1024 ? File.ReadAllText(path) : ""; }
            catch (Exception ex) { if (!FileIssue(ex)) throw; return ""; }
        }

        private static IEnumerable<string> Files(string path, string pattern)
        {
            try { return Directory.GetFiles(path, pattern); }
            catch (Exception ex) { if (!FileIssue(ex)) throw; return new string[0]; }
        }

        private static IEnumerable<string> Directories(string path)
        {
            try { return Directory.GetDirectories(path); }
            catch (Exception ex) { if (!FileIssue(ex)) throw; return new string[0]; }
        }

        private static string RegistryValue(RegistryKey hive, string path, string name)
        {
            try { using (var key = hive.OpenSubKey(path)) return key == null ? null : key.GetValue(name) as string; }
            catch (Exception ex) { if (!FileIssue(ex)) throw; return null; }
        }

        private static bool FileIssue(Exception ex)
        {
            return ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException || ex is System.Security.SecurityException;
        }
    }
}

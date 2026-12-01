using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace Croma
{
    public sealed class Profile
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Kind { get; set; }
        public string Executable { get; set; }
        public int Brightness { get; set; }
        public int Gamma { get; set; }
        public int Vibrance { get; set; }
        public int Warmth { get; set; }

        public Profile() { Gamma = 100; }

        public Profile Copy() { return (Profile)MemberwiseClone(); }
        public bool HasTone { get { return Brightness != 0 || Gamma != 100 || Warmth != 0; } }
        public string Signature { get { return String.Join(":", Id, Brightness, Gamma, Vibrance, Warmth); } }

        public static Profile Create(string name, string kind, string exe, int brightness, int gamma, int vibrance, int warmth)
        {
            return new Profile { Id = Guid.NewGuid().ToString("N"), Name = name, Kind = kind, Executable = exe,
                Brightness = brightness, Gamma = gamma, Vibrance = vibrance, Warmth = warmth };
        }

        public static int Clamp(int value, int min, int max) { return Math.Max(min, Math.Min(max, value)); }

        public static string CleanExecutable(string value)
        {
            value = (value ?? "").Trim().Trim('"');
            if (value.Length > 1024 || value.IndexOfAny(Path.GetInvalidPathChars()) >= 0) return "";
            try
            {
                if (!String.Equals(Path.GetExtension(value), ".exe", StringComparison.OrdinalIgnoreCase)) return "";
                if (value.IndexOfAny(new[] {'\\', '/'}) >= 0)
                {
                    if (!Path.IsPathRooted(value) || value.Length < 3 ||
                        !(value.StartsWith(@"\\", StringComparison.Ordinal) || value[1] == ':' &&
                        (value[2] == '\\' || value[2] == '/'))) return "";
                    return Path.GetFullPath(value);
                }
                return value.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 ? value : "";
            }
            catch (ArgumentException) { return ""; }
            catch (NotSupportedException) { return ""; }
            catch (PathTooLongException) { return ""; }
        }

        public void Normalize()
        {
            Name = (Name ?? "").Trim();
            if (Name.Length == 0 || Name.Length > 60) throw new InvalidDataException("Cada perfil precisa de um nome de 1 a 60 caracteres.");
            if (Kind != "game" && Kind != "mode") throw new InvalidDataException("O tipo de perfil é inválido.");
            Executable = Kind == "game" ? CleanExecutable(Executable) : "";
            if (Kind == "game" && Executable == "") throw new InvalidDataException("Informe o nome ou caminho de um arquivo .exe.");
            Brightness = Clamp(Brightness, -20, 20);
            Gamma = Clamp(Gamma, 80, 125);
            Vibrance = Clamp(Vibrance, -50, 50);
            Warmth = Clamp(Warmth, -25, 25);
        }
    }

    public sealed class ProfileFile
    {
        public int Version { get; set; }
        public List<Profile> Profiles { get; set; }
    }

    public sealed class Preferences
    {
        public int Version { get; set; }
        public bool Automatic { get; set; }
        public bool FollowGameMonitor { get; set; }
        public string Monitor { get; set; }
        public string Selected { get; set; }
        public List<Profile> Profiles { get; set; }

        public Preferences() { FollowGameMonitor = true; }
    }

    internal static class Store
    {
        private const int SettingsVersion = 2;
        public static readonly string DirectoryPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Croma");
        private static readonly string SettingsFile = Path.Combine(DirectoryPath, "settings.json");

        public static Preferences Defaults()
        {
            var profiles = new List<Profile> {
                Profile.Create("Padrão", "mode", "", 0, 100, 0, 0),
                Profile.Create("Cinema", "mode", "", -5, 97, 8, 7),
                Profile.Create("Noturno", "mode", "", -12, 92, -8, 20)
            };
            return new Preferences { Version = SettingsVersion, Profiles = profiles, Selected = profiles[0].Id };
        }

        public static Preferences Load(out bool migrated)
        {
            migrated = false;
            if (!File.Exists(SettingsFile)) return Defaults();
            var settings = Read<Preferences>(SettingsFile);
            if (settings == null) throw new InvalidDataException("Preferências inválidas.");
            Validate(settings.Profiles);
            if (settings.Profiles.Select(p => p.Id).Distinct().Count() != settings.Profiles.Count ||
                settings.Profiles.Any(p => String.IsNullOrWhiteSpace(p.Id))) throw new InvalidDataException("Identificadores de perfil inválidos.");
            migrated = Migrate(settings);
            return settings;
        }

        public static bool Migrate(Preferences settings)
        {
            if (settings.Version >= SettingsVersion) return false;
            var examples = new[] {
                Profile.Create("Counter-Strike 2", "game", "cs2.exe", 4, 108, 25, -5),
                Profile.Create("VALORANT", "game", "VALORANT-Win64-Shipping.exe", 3, 105, 18, 0),
                Profile.Create("Cyberpunk 2077", "game", "Cyberpunk2077.exe", -3, 96, 12, 6)
            };
            foreach (var example in examples)
            {
                var match = settings.Profiles.FirstOrDefault(p => p.Kind == example.Kind && p.Name == example.Name &&
                    p.Executable == example.Executable && p.Brightness == example.Brightness && p.Gamma == example.Gamma &&
                    p.Vibrance == example.Vibrance && p.Warmth == example.Warmth);
                if (match != null) settings.Profiles.Remove(match);
            }
            settings.Version = SettingsVersion;
            return true;
        }

        public static void Save(Preferences value) { Write(SettingsFile, value); }

        public static List<Profile> Import(string path)
        {
            var file = Read<ProfileFile>(path);
            if (file == null || file.Version != 1) throw new InvalidDataException("Este arquivo não é um pacote de perfis Croma v1.");
            Validate(file.Profiles);
            if (file.Profiles.Count == 0) throw new InvalidDataException("O arquivo não contém perfis.");
            foreach (var profile in file.Profiles) profile.Id = Guid.NewGuid().ToString("N");
            return file.Profiles;
        }

        private static void Validate(List<Profile> profiles)
        {
            if (profiles == null || profiles.Count > 250) throw new InvalidDataException("Use até 250 perfis.");
            foreach (var profile in profiles)
            {
                if (profile == null) throw new InvalidDataException("Perfil inválido.");
                profile.Normalize();
            }
        }

        public static void Export(string path, List<Profile> profiles)
        {
            Write(path, new ProfileFile { Version = 1, Profiles = profiles });
        }

        public static T Read<T>(string path)
        {
            if (new FileInfo(path).Length > 2 * 1024 * 1024) throw new InvalidDataException("O arquivo é grande demais.");
            return new JavaScriptSerializer { RecursionLimit = 24 }.Deserialize<T>(File.ReadAllText(path));
        }

        public static void Write<T>(string path, T value, string backup = null)
        {
            path = Path.GetFullPath(path);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                byte[] data = Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(value));
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
                {
                    stream.Write(data, 0, data.Length);
                    stream.Flush(true);
                }
                if (File.Exists(path)) File.Replace(temporary, path, backup);
                else File.Move(temporary, path);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }

        public static Profile Match(IEnumerable<Profile> profiles, string path)
        {
            if (String.IsNullOrEmpty(path)) return null;
            var games = profiles.Where(p => p.Kind == "game");
            var exact = games.FirstOrDefault(p => String.Equals(p.Executable, path, StringComparison.OrdinalIgnoreCase));
            string name = Path.GetFileName(path);
            return exact ?? games.FirstOrDefault(p => String.Equals(p.Executable, name, StringComparison.OrdinalIgnoreCase));
        }

        private static readonly Regex FiveMGame = new Regex(@"^FiveM_(?:b[0-9]+_)?GTAProcess\.exe$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static Profile MatchForeground(IEnumerable<Profile> profiles, string executable)
        {
            string path = Profile.CleanExecutable(executable);
            if (path.Length == 0) return null;
            var games = profiles.Where(p => p.Kind == "game").ToList();
            var direct = Match(games, path);
            if (direct != null) return direct;
            bool filenameOnly = !Path.IsPathRooted(path);
            bool fiveM = FiveMGame.IsMatch(Path.GetFileName(path));
            if (!filenameOnly && !fiveM) return null;
            string directory = filenameOnly ? null : Path.GetDirectoryName(path);
            var matches = games.Where(game =>
            {
                string name = Path.GetFileName(game.Executable);
                if (filenameOnly && String.Equals(name, path, StringComparison.OrdinalIgnoreCase)) return true;
                if (!fiveM || !FiveMGame.IsMatch(name)) return false;
                return filenameOnly || !Path.IsPathRooted(game.Executable) ||
                    String.Equals(Path.GetDirectoryName(game.Executable), directory, StringComparison.OrdinalIgnoreCase);
            }).ToList();
            return matches.Select(p => p.Executable).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1 ? matches[0] : null;
        }
    }
}

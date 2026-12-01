using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Forms = System.Windows.Forms;

namespace Croma
{
    internal class Monitor
    {
        public string Device, Key, Title, Details, Model, VibranceDriver;
        public bool Hdr, Tone;
        public Amd.Output AmdOutput;
        public virtual ushort[] ReadRamp() { return Display.ReadRamp(Device); }
        public virtual bool WriteRamp(ushort[] ramp) { return Display.WriteRamp(Device, ramp); }
        public virtual ColorLevel ReadVibrance() { return Display.ReadVibrance(this); }
        public virtual bool WriteVibrance(string vendor, int level) { return Display.WriteVibrance(this, vendor, level); }
        public override string ToString() { return Title; }
    }

    internal sealed class ColorLevel
    {
        public string Vendor;
        public int Current, Min, Max, Step;
    }

    internal static class Display
    {
        public static Monitor SelectMonitor(IEnumerable<Monitor> monitors, string fixedKey, string gameDevice)
        {
            return monitors.FirstOrDefault(m => gameDevice != null && String.Equals(m.Device, gameDevice, StringComparison.OrdinalIgnoreCase)) ??
                monitors.FirstOrDefault(m => fixedKey != null && String.Equals(m.Key, fixedKey, StringComparison.OrdinalIgnoreCase)) ??
                monitors.FirstOrDefault();
        }

        public static List<Monitor> List()
        {
            var configuration = ReadConfiguration();
            var monitors = new List<Monitor>();
            foreach (var screen in Forms.Screen.AllScreens.OrderByDescending(s => s.Primary))
            {
                string name = screen.DeviceName.TrimEnd('\0');
                var paths = new List<string>();
                string model = "";
                for (uint index = 0; index < 32; index++)
                {
                    var device = new DisplayDevice { Size = Marshal.SizeOf(typeof(DisplayDevice)) };
                    if (!EnumDisplayDevices(name, index, ref device, 1)) break;
                    if ((device.Flags & 1) == 0) continue;
                    if (!String.IsNullOrWhiteSpace(device.Id)) paths.Add(device.Id);
                    if (model == "") model = device.Description;
                }
                DisplayConfiguration settings;
                configuration.TryGetValue(name, out settings);
                bool isHdr = settings != null && settings.AdvancedColor;
                if (settings != null && settings.Models.Count == 1 && !String.IsNullOrWhiteSpace(settings.Models[0])) model = settings.Models[0];
                if (settings != null && settings.Paths.Count > 0) paths = settings.Paths;
                string identity = paths.Count == 0 ? null : String.Join("|", paths.OrderBy(p => p));
                var monitor = new Monitor {
                    Device = name, Key = identity ?? name,
                    Title = screen.Primary ? "Monitor principal" : "Monitor " + (monitors.Count + 1),
                    Model = model,
                    Details = (String.IsNullOrWhiteSpace(model) ? "Tela do Windows" : model) + "  ·  " +
                        screen.Bounds.Width + " × " + screen.Bounds.Height,
                    Hdr = isHdr, Tone = !isHdr && ReadRamp(name) != null
                };
                monitors.Add(monitor);
            }
            var amdOutputs = Amd.Outputs();
            foreach (var monitor in monitors.Where(m => !m.Hdr))
            {
                monitor.AmdOutput = Amd.Match(monitor, monitors, amdOutputs);
                var color = ReadVibrance(monitor);
                monitor.VibranceDriver = color == null ? null : color.Vendor;
            }
            return monitors;
        }

        public static ColorLevel ReadVibrance(Monitor monitor)
        {
            var level = Nvidia.Read(monitor.Device);
            if (level.HasValue) return new ColorLevel { Vendor = "NVIDIA", Current = level.Value.Current, Min = level.Value.Min, Max = level.Value.Max, Step = 1 };
            return monitor.AmdOutput == null ? null : monitor.AmdOutput.Read();
        }

        public static bool WriteVibrance(Monitor monitor, string vendor, int level)
        {
            if (vendor == "NVIDIA") return Nvidia.Write(monitor.Device, level);
            return vendor == "AMD" && monitor.AmdOutput != null && monitor.AmdOutput.Write(level);
        }

        public static ushort[] ReadRamp(string device)
        {
            var dc = CreateDC("DISPLAY", device, null, IntPtr.Zero);
            if (dc == IntPtr.Zero) return null;
            try
            {
                var ramp = new ushort[768];
                return GetDeviceGammaRamp(dc, ramp) && Enumerable.Range(0, 3).All(c => ramp[c * 256 + 255] > ramp[c * 256 + 32]) ? ramp : null;
            }
            finally { DeleteDC(dc); }
        }

        public static bool WriteRamp(string device, ushort[] ramp)
        {
            var dc = CreateDC("DISPLAY", device, null, IntPtr.Zero);
            if (dc == IntPtr.Zero) return false;
            try { if (!SetDeviceGammaRamp(dc, ramp)) return false; }
            finally { DeleteDC(dc); }
            var actual = ReadRamp(device);
            return actual != null && RampMatches(actual, ramp);
        }

        public static bool RampMatches(ushort[] first, ushort[] second)
        {
            for (int i = 0; i < first.Length; i++)
                if (Math.Abs(first[i] - second[i]) > 385) return false;
            return true;
        }

        public static ushort[] MakeRamp(ushort[] original, Profile profile)
        {
            var result = new ushort[768];
            for (int channel = 0; channel < 3; channel++)
                for (int i = 0; i < 256; i++)
                {
                    double x = Tone(i / 255d, channel, profile);
                    double index = x * 255;
                    int low = (int)index;
                    int high = Math.Min(255, low + 1);
                    int offset = channel * 256;
                    result[offset + i] = (ushort)Math.Round(original[offset + low] +
                        (original[offset + high] - original[offset + low]) * (index - low));
                }
            return result;
        }

        public static double Tone(double value, int channel, Profile profile)
        {
            double gamma = profile.Gamma / 100d;
            double brightness = profile.Brightness * .006;
            double warmth = profile.Warmth * .0032;
            double shift = channel == 0 ? Math.Min(0, warmth) : channel == 2 ? -Math.Max(0, warmth) : -Math.Abs(warmth) * .35;
            return Math.Max(0, Math.Min(1, Math.Pow(value, 1d / gamma) * (1 + brightness + shift)));
        }

        private sealed class DisplayConfiguration
        {
            public readonly List<string> Models = new List<string>(), Paths = new List<string>();
            public bool AdvancedColor;
        }

        private static Dictionary<string, DisplayConfiguration> ReadConfiguration()
        {
            var configuration = new Dictionary<string, DisplayConfiguration>(StringComparer.OrdinalIgnoreCase);
            for (int attempt = 0; attempt < 3; attempt++)
            {
                uint paths, modes;
                const uint active = 2;
                if (GetDisplayConfigBufferSizes(active, out paths, out modes) != 0 || paths == 0 || paths > 512 || modes > 2048) return configuration;
                var outputs = new DisplayPath[paths];
                var settings = new DisplayMode[modes];
                int result = QueryDisplayConfig(active, ref paths, outputs, ref modes, settings, IntPtr.Zero);
                if (result == 122) continue;
                if (result != 0) return configuration;
                foreach (var output in outputs.Take((int)paths))
                {
                    var source = new SourceName { Header = new InfoHeader(1, 84, output.Source.Adapter, output.Source.Id) };
                    if (ReadSource(ref source) != 0 || String.IsNullOrEmpty(source.Name)) continue;
                    DisplayConfiguration info;
                    if (!configuration.TryGetValue(source.Name, out info))
                    {
                        info = new DisplayConfiguration();
                        configuration.Add(source.Name, info);
                    }
                    var target = new TargetName { Header = new InfoHeader(2, (uint)Marshal.SizeOf(typeof(TargetName)), output.Target.Adapter, output.Target.Id) };
                    if (ReadTarget(ref target) == 0)
                    {
                        info.Models.Add(target.FriendlyName);
                        if (!String.IsNullOrWhiteSpace(target.Path)) info.Paths.Add(target.Path);
                    }
                    var color = new ColorInfo2 { Header = new InfoHeader(15, 36, output.Target.Adapter, output.Target.Id) };
                    bool advanced;
                    if (ReadColor2(ref color) == 0) advanced = color.Mode == 1 || color.Mode == 2;
                    else
                    {
                        var legacy = new ColorInfo { Header = new InfoHeader(9, 32, output.Target.Adapter, output.Target.Id) };
                        advanced = ReadColor(ref legacy) == 0 && (legacy.Value & 2) != 0;
                    }
                    info.AdvancedColor |= advanced;
                }
                break;
            }
            return configuration;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DisplayDevice
        {
            public int Size;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
            public int Flags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Id;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Key;
        }
        [StructLayout(LayoutKind.Sequential)] private struct Luid { public uint Low; public int High; }
        [StructLayout(LayoutKind.Sequential)] private struct PathSource { public Luid Adapter; public uint Id, Mode, Flags; }
        [StructLayout(LayoutKind.Sequential)] private struct PathTarget
        {
            public Luid Adapter;
            public uint Id, Mode, Output, Rotation, Scale, RateNumerator, RateDenominator, Scan, Available, Flags;
        }
        [StructLayout(LayoutKind.Sequential)] private struct DisplayPath { public PathSource Source; public PathTarget Target; public uint Flags; }
        [StructLayout(LayoutKind.Sequential, Size = 64)] private struct DisplayMode { public uint Type, Id; public Luid Adapter; }
        [StructLayout(LayoutKind.Sequential)] private struct InfoHeader
        {
            public uint Type, Size;
            public Luid Adapter;
            public uint Id;
            public InfoHeader(uint type, uint size, Luid adapter, uint id) { Type = type; Size = size; Adapter = adapter; Id = id; }
        }
        [StructLayout(LayoutKind.Sequential)] private struct ColorInfo { public InfoHeader Header; public uint Value, Encoding, Bits; }
        [StructLayout(LayoutKind.Sequential)] private struct ColorInfo2 { public InfoHeader Header; public uint Value, Encoding, Bits, Mode; }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct SourceName
        {
            public InfoHeader Header;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
        }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct TargetName
        {
            public InfoHeader Header;
            public uint Flags, Output;
            public ushort EdidManufacturer, EdidProduct;
            public uint Connector;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string FriendlyName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Path;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool EnumDisplayDevices(string device, uint index, ref DisplayDevice info, uint flags);
        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateDC(string driver, string device, string output, IntPtr mode);
        [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern bool GetDeviceGammaRamp(IntPtr dc, [Out] ushort[] ramp);
        [DllImport("gdi32.dll")] private static extern bool SetDeviceGammaRamp(IntPtr dc, ushort[] ramp);
        [DllImport("user32.dll")] private static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
        [DllImport("user32.dll")] private static extern int QueryDisplayConfig(uint flags, ref uint paths, [Out] DisplayPath[] path, ref uint modes, [Out] DisplayMode[] mode, IntPtr topology);
        [DllImport("user32.dll", EntryPoint = "DisplayConfigGetDeviceInfo")] private static extern int ReadColor(ref ColorInfo info);
        [DllImport("user32.dll", EntryPoint = "DisplayConfigGetDeviceInfo")] private static extern int ReadColor2(ref ColorInfo2 info);
        [DllImport("user32.dll", EntryPoint = "DisplayConfigGetDeviceInfo")] private static extern int ReadSource(ref SourceName info);
        [DllImport("user32.dll", EntryPoint = "DisplayConfigGetDeviceInfo")] private static extern int ReadTarget(ref TargetName info);
    }

    internal static class Nvidia
    {
        [StructLayout(LayoutKind.Sequential)] internal struct Level { public uint Version; public int Current, Min, Max; }
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr Query(uint id);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Initialize();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Ansi)] private delegate int FindDisplay(string name, out IntPtr handle);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int ReadLevel(IntPtr handle, uint output, ref Level level);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int SetLevel(IntPtr handle, uint output, int level);
        private static Query query;
        private static FindDisplay find;
        private static ReadLevel read;
        private static SetLevel write;

        static Nvidia()
        {
            IntPtr module = LoadLibrary(Path.Combine(Environment.SystemDirectory, "nvapi64.dll"));
            if (module == IntPtr.Zero) return;
            IntPtr entry = GetProcAddress(module, "nvapi_QueryInterface");
            if (entry == IntPtr.Zero) return;
            query = (Query)Marshal.GetDelegateForFunctionPointer(entry, typeof(Query));
            var initialize = Bind<Initialize>(0x0150e828);
            if (initialize == null || initialize() != 0) return;
            find = Bind<FindDisplay>(0x35c29134);
            read = Bind<ReadLevel>(0x4085de45);
            write = Bind<SetLevel>(0x172409b4);
        }

        private static T Bind<T>(uint id) where T : class
        {
            var address = query(id);
            return address == IntPtr.Zero ? null : Marshal.GetDelegateForFunctionPointer(address, typeof(T)) as T;
        }

        public static Level? Read(string name)
        {
            IntPtr handle;
            if (find == null || read == null || write == null || find(name, out handle) != 0 || handle == IntPtr.Zero) return null;
            var value = new Level { Version = 0x10010 };
            return read(handle, 0, ref value) == 0 && value.Min < value.Max && value.Current >= value.Min && value.Current <= value.Max
                ? value : (Level?)null;
        }

        public static bool Write(string name, int value)
        {
            IntPtr handle;
            if (find == null || write == null || find(name, out handle) != 0 || handle == IntPtr.Zero || write(handle, 0, value) != 0) return false;
            var actual = Read(name);
            return actual.HasValue && actual.Value.Current == value;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr LoadLibrary(string path);
        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, ExactSpelling = true)] private static extern IntPtr GetProcAddress(IntPtr module, string name);
    }

    public sealed class RestoreEntry
    {
        public string Key { get; set; }
        public ushort[] Ramp { get; set; }
        public int? Vibrance { get; set; }
        public string VibranceVendor { get; set; }
    }

    internal sealed class ColorSession
    {
        private readonly string path;
        private readonly List<RestoreEntry> entries;
        private bool checkpointDirty;
        public string Error { get; private set; }
        public bool HasPending { get { return entries.Count > 0; } }

        public ColorSession(string journalPath = null)
        {
            path = journalPath ?? Path.Combine(Store.DirectoryPath, "restore.json");
            entries = LoadJournal();
        }

        private List<RestoreEntry> LoadJournal()
        {
            if (!File.Exists(path)) return new List<RestoreEntry>();
            try
            {
                var saved = Store.Read<List<RestoreEntry>>(path);
                if (saved != null && saved.All(e => e != null && !String.IsNullOrEmpty(e.Key) && (e.Ramp == null || e.Ramp.Length == 768)) &&
                    saved.Select(e => e.Key).Distinct(StringComparer.OrdinalIgnoreCase).Count() == saved.Count) return saved;
            }
            catch (Exception ex)
            {
                if (!(ex is InvalidDataException) && !(ex is ArgumentException) && !(ex is InvalidOperationException)) throw;
            }

            var fresh = new List<RestoreEntry>();
            // Keep the exact damaged record before starting from the monitor's current settings.
            string backup = Path.GetFullPath(path) + ".corrompido-" + Guid.NewGuid().ToString("N") + ".bak";
            Store.Write(path, fresh, backup);
            return fresh;
        }

        public bool Restore(IEnumerable<Monitor> monitors)
        {
            Error = null;
            bool restored = true;
            foreach (var entry in entries.ToArray())
            {
                var monitor = monitors.FirstOrDefault(m => m.Key == entry.Key);
                if (monitor == null || monitor.Hdr) { restored = false; continue; }
                restored = RestoreEntryFor(monitor, entry, true, true) && restored;
            }
            if (checkpointDirty) Save();
            if (!restored && Error == null) Error = "Restauração pendente. Confira a conexão do monitor e o modo SDR.";
            return restored;
        }

        private bool RestoreEntryFor(Monitor monitor, RestoreEntry entry, bool ramp, bool vibrance, bool keepCheckpoint = false)
        {
            bool changed = false;
            bool rampRestored = !ramp || entry.Ramp == null;
            bool vibranceRestored = !vibrance || !entry.Vibrance.HasValue;
            if (!rampRestored)
            {
                var current = monitor.ReadRamp();
                rampRestored = current != null && (Display.RampMatches(current, entry.Ramp) || monitor.WriteRamp(entry.Ramp));
                if (rampRestored && !keepCheckpoint)
                { entry.Ramp = null; changed = true; }
            }
            if (!vibranceRestored)
            {
                var current = monitor.ReadVibrance();
                string vendor = entry.VibranceVendor ?? "NVIDIA";
                vibranceRestored = current != null && current.Vendor == vendor && (current.Current == entry.Vibrance.Value ||
                    entry.Vibrance.Value >= current.Min && entry.Vibrance.Value <= current.Max &&
                    monitor.WriteVibrance(vendor, entry.Vibrance.Value));
                if (vibranceRestored && !keepCheckpoint)
                { entry.Vibrance = null; entry.VibranceVendor = null; changed = true; }
            }
            DropEmpty(entry);
            if (changed) Save();
            return rampRestored && vibranceRestored;
        }

        public string Apply(Monitor monitor, Profile profile, out bool applied, out bool needsWrite, bool mayWrite = true)
        {
            applied = false;
            needsWrite = false;
            if (monitor == null) return "Nenhum monitor disponível.";
            if (monitor.Hdr) return "Use o modo SDR para aplicar ajustes neste monitor.";
            var notices = new List<string>();
            var entry = entries.FirstOrDefault(e => e.Key == monitor.Key);
            if (mayWrite && entry != null && ((!profile.HasTone && entry.Ramp != null) || (profile.Vibrance == 0 && entry.Vibrance.HasValue)))
            {
                if (!RestoreEntryFor(monitor, entry, !profile.HasTone, profile.Vibrance == 0)) notices.Add("Restauração parcial pendente.");
                entry = entries.FirstOrDefault(e => e.Key == monitor.Key);
            }
            if (entry == null) entry = new RestoreEntry { Key = monitor.Key };
            if (profile.HasTone)
            {
                var current = monitor.ReadRamp();
                if (current == null) notices.Add("O driver não oferece ajuste de luz e tom.");
                else if (mayWrite || entry.Ramp != null)
                {
                    if (entry.Ramp == null)
                    {
                        entry.Ramp = current;
                        try { Record(entry); } catch { entry.Ramp = null; DropEmpty(entry); throw; }
                    }
                    var target = Display.MakeRamp(entry.Ramp, profile);
                    bool matches = Display.RampMatches(current, target);
                    needsWrite |= !matches;
                    if (matches || mayWrite && monitor.WriteRamp(target)) applied = true;
                    else
                    {
                        if (!mayWrite) notices.Add("O jogo ou o driver substituiu luz e tom.");
                        else
                        {
                            bool restored = RestoreEntryFor(monitor, entry, true, false, true);
                            notices.Add(restored ? "O driver não confirmou luz e tom." : "O driver não confirmou luz e tom. Restauração pendente.");
                        }
                    }
                }
                else { needsWrite = true; notices.Add("Luz e tom aguardam uma nova ativação."); }
            }
            if (profile.Vibrance != 0)
            {
                var range = monitor.ReadVibrance();
                if (range == null) notices.Add("Vibrância indisponível neste monitor.");
                else if (entry.Vibrance.HasValue && (entry.VibranceVendor ?? "NVIDIA") != range.Vendor)
                    notices.Add("Restaure a vibrância do driver anterior para continuar.");
                else if (mayWrite || entry.Vibrance.HasValue)
                {
                    if (!entry.Vibrance.HasValue)
                    {
                        entry.Vibrance = range.Current; entry.VibranceVendor = range.Vendor;
                        try { Record(entry); } catch { entry.Vibrance = null; entry.VibranceVendor = null; DropEmpty(entry); throw; }
                    }
                    double steps = profile.Vibrance * (range.Max - range.Min) / (100d * range.Step);
                    int target = Profile.Clamp(entry.Vibrance.Value + (int)Math.Round(steps) * range.Step, range.Min, range.Max);
                    bool matches = range.Current == target;
                    needsWrite |= !matches;
                    if (matches || mayWrite && monitor.WriteVibrance(range.Vendor, target)) applied = true;
                    else
                    {
                        if (!mayWrite) notices.Add("O jogo ou o driver substituiu a vibrância.");
                        else
                        {
                            bool restored = RestoreEntryFor(monitor, entry, false, true, true);
                            notices.Add(restored ? "O driver não confirmou a vibrância." : "O driver não confirmou a vibrância. Restauração pendente.");
                        }
                    }
                }
                else { needsWrite = true; notices.Add("Vibrância aguarda uma nova ativação."); }
            }
            if (!profile.HasTone && profile.Vibrance == 0 && notices.Count == 0) applied = true;
            return String.Join(" ", notices);
        }

        private void Record(RestoreEntry entry)
        {
            if (!entries.Contains(entry)) entries.Add(entry);
            Save();
        }

        private void DropEmpty(RestoreEntry entry) { if (entry.Ramp == null && !entry.Vibrance.HasValue) entries.Remove(entry); }

        private void Save()
        {
            checkpointDirty = true;
            Store.Write(path, entries);
            checkpointDirty = false;
        }
    }
}

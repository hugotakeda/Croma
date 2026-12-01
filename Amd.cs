using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace Croma
{
    internal static class Amd
    {
        private const int Saturation = 4;
        private const int ActiveDisplay = 3;
        private const int TextSize = 256;
        private static readonly Allocate allocation = size => size > 0 ? Malloc(new UIntPtr((uint)size)) : IntPtr.Zero;
        private static readonly IntPtr context;
        private static readonly EnumerateAdapters getAdapters;
        private static readonly EnumerateOutputs getOutputs;
        private static readonly ReadColor read;
        private static readonly SetColor write;
        private static readonly Destroy destroy;

        internal sealed class Output
        {
            public int Adapter, Index;
            public string Desktop, Name;

            public ColorLevel Read()
            {
                int current, factory, minimum, maximum, step;
                if (read(context, Adapter, Index, Saturation, out current, out factory, out minimum, out maximum, out step) != 0 ||
                    minimum >= maximum || current < minimum || current > maximum) return null;
                return new ColorLevel { Vendor = "AMD", Current = current, Min = minimum, Max = maximum, Step = Math.Max(1, step) };
            }

            public bool Write(int value)
            {
                if (write(context, Adapter, Index, Saturation, value) != 0) return false;
                var actual = Read();
                return actual != null && actual.Current == value;
            }
        }

        static Amd()
        {
            var dll = LoadLibrary(Path.Combine(Environment.SystemDirectory, "atiadlxx.dll"));
            if (dll == IntPtr.Zero) return;
            var initialize = Bind<Initialize>(dll, "ADL2_Main_Control_Create");
            destroy = Bind<Destroy>(dll, "ADL2_Main_Control_Destroy");
            getAdapters = Bind<EnumerateAdapters>(dll, "ADL2_Adapter_AdapterInfoX4_Get");
            getOutputs = Bind<EnumerateOutputs>(dll, "ADL2_Display_DisplayInfo_Get");
            read = Bind<ReadColor>(dll, "ADL2_Display_Color_Get");
            write = Bind<SetColor>(dll, "ADL2_Display_Color_Set");
            if (initialize == null || destroy == null || getAdapters == null || getOutputs == null || read == null || write == null) return;
            IntPtr adl;
            if (initialize(allocation, 1, out adl) == 0) context = adl;
            if (context != IntPtr.Zero) AppDomain.CurrentDomain.ProcessExit += delegate { destroy(context); };
        }

        private static T Bind<T>(IntPtr dll, string name) where T : class
        {
            var address = GetProcAddress(dll, name);
            return address == IntPtr.Zero ? null : Marshal.GetDelegateForFunctionPointer(address, typeof(T)) as T;
        }

        public static List<Output> Outputs()
        {
            var result = new List<Output>();
            if (context == IntPtr.Zero) return result;
            IntPtr adapters = IntPtr.Zero;
            int adapterCount = 0;
            int status = getAdapters(context, -1, ref adapterCount, ref adapters);
            try
            {
                if (status != 0 || adapters == IntPtr.Zero || adapterCount < 1 || adapterCount > 250) return result;
                int adapterSize = Marshal.SizeOf(typeof(AdapterInfo));
                int displaySize = Marshal.SizeOf(typeof(OutputInfo));
                for (int index = 0; index < adapterCount; index++)
                {
                    var adapter = (AdapterInfo)Marshal.PtrToStructure(IntPtr.Add(adapters, index * adapterSize), typeof(AdapterInfo));
                    if (adapter.Index < 0 || adapter.Present == 0) continue;
                    IntPtr outputs = IntPtr.Zero;
                    int outputCount = 0;
                    status = getOutputs(context, adapter.Index, ref outputCount, ref outputs, 0);
                    try
                    {
                        if (status != 0 || outputs == IntPtr.Zero || outputCount < 1 || outputCount > 150) continue;
                        for (int output = 0; output < outputCount; output++)
                        {
                            var value = (OutputInfo)Marshal.PtrToStructure(IntPtr.Add(outputs, output * displaySize), typeof(OutputInfo));
                            if ((value.Flags & ActiveDisplay) != ActiveDisplay || value.Adapter != adapter.Index || value.Index < 0) continue;
                            result.Add(new Output { Adapter = adapter.Index, Index = value.Index, Desktop = adapter.Desktop, Name = value.Name });
                        }
                    }
                    finally { if (outputs != IntPtr.Zero) Free(outputs); }
                }
            }
            finally { if (adapters != IntPtr.Zero) Free(adapters); }
            return result.GroupBy(o => Tuple.Create(o.Adapter, o.Index)).Select(g => g.First()).ToList();
        }

        public static Output Match(Monitor monitor, List<Monitor> monitors, List<Output> outputs)
        {
            // Driver adapter numbers and Windows desktop numbers can disagree on multi-monitor systems.
            var byDesktop = outputs.Where(o => Same(o.Desktop, monitor.Device)).ToList();
            if (byDesktop.Count == 1 && outputs.Count == 1) return byDesktop[0];
            if (String.IsNullOrWhiteSpace(monitor.Model) || monitors.Count(m => Same(m.Model, monitor.Model)) > 1) return null;
            var byModel = outputs.Where(o => Same(o.Name, monitor.Model)).ToList();
            return byModel.Count == 1 ? byModel[0] : null;
        }

        private static bool Same(string a, string b) { return String.Equals(a, b, StringComparison.OrdinalIgnoreCase); }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
        private struct AdapterInfo
        {
            public int Size, Index;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = TextSize)] public string Udid;
            public int Bus, Device, Function, Vendor;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = TextSize)] public string Name;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = TextSize)] public string Desktop;
            public int Present, Exists;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = TextSize)] public string Driver;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = TextSize)] public string DriverExt;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = TextSize)] public string Pnp;
            public int OsIndex, Mask, Flags;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
        private struct OutputInfo
        {
            public int Index, PhysicalIndex, Adapter, PhysicalAdapter, Controller;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = TextSize)] public string Name;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = TextSize)] public string Manufacturer;
            public int Type, OutputType, Connector, Mask, Flags;
        }

        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate IntPtr Allocate(int size);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Initialize(Allocate allocate, int connected, out IntPtr ctx);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Destroy(IntPtr ctx);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int EnumerateAdapters(IntPtr ctx, int index, ref int count, ref IntPtr list);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int EnumerateOutputs(IntPtr ctx, int index, ref int count, ref IntPtr list, int force);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int ReadColor(IntPtr ctx, int adapter, int index, int type, out int current, out int factory, out int min, out int max, out int step);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int SetColor(IntPtr ctx, int adapter, int index, int type, int value);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr LoadLibrary(string path);
        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, ExactSpelling = true)] private static extern IntPtr GetProcAddress(IntPtr module, string name);
        [DllImport("ucrtbase.dll", EntryPoint = "malloc", CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr Malloc(UIntPtr size);
        [DllImport("ucrtbase.dll", EntryPoint = "free", CallingConvention = CallingConvention.Cdecl)] private static extern void Free(IntPtr memory);
    }
}

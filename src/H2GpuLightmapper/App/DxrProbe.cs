using System;
using System.Runtime.InteropServices;

namespace H2GpuLightmapper.App
{
    /// <summary>1.7.0: an in-process "does this PC have a DirectX ray tracing 1.1 GPU?" test for the window, so Draft Super can be HIDDEN on a PC
    /// without one before anything is unpacked. It applies the same rule as <c>modern_pt.exe --check-dxr</c> (native/modern_pt/modern_pt.cpp
    /// checkDxr): every hardware DXGI adapter (software adapters skipped), D3D12CreateDevice at feature level 11_0, and
    /// D3D12_FEATURE_D3D12_OPTIONS5.RaytracingTier &gt;= 1.1. modern_pt's own check stays the authority at bake time; this one only decides
    /// whether the radio button is shown. No window, no child process; it loads dxgi.dll / d3d12.dll, which every Windows 10/11 PC has.</summary>
    public static class DxrProbe
    {
        public sealed class Result
        {
            /// <summary>True = at least one hardware adapter has DXR tier 1.1 or newer.</summary>
            public bool Ok;
            /// <summary>The adapter that qualified (or the best one seen), or the reason the test could not run.</summary>
            public string Text;
            /// <summary>True when the test itself failed (no dxgi / d3d12, an exception): the caller may fall back to modern_pt --check-dxr.</summary>
            public bool Inconclusive;
        }

        private const int D3D_FEATURE_LEVEL_11_0 = 0xb000;
        private const int D3D12_FEATURE_D3D12_OPTIONS5 = 27;
        private const int D3D12_RAYTRACING_TIER_1_0 = 10;
        private const int D3D12_RAYTRACING_TIER_1_1 = 11;
        private const uint DXGI_ADAPTER_FLAG_SOFTWARE = 2;
        private const int DXGI_ERROR_NOT_FOUND = unchecked((int)0x887A0002);

        private static readonly Guid IID_IDXGIFactory1 = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
        private static readonly Guid IID_ID3D12Device = new Guid("189819f1-1db6-4b57-be54-1821339b85f7");

        [DllImport("dxgi.dll", ExactSpelling = true)]
        private static extern int CreateDXGIFactory1(ref Guid riid, out IntPtr factory);

        [DllImport("d3d12.dll", ExactSpelling = true)]
        private static extern int D3D12CreateDevice(IntPtr adapter, int minimumFeatureLevel, ref Guid riid, out IntPtr device);

        // vtable slots: IUnknown 0..2; IDXGIObject 3..6; IDXGIFactory 7..11 (EnumAdapters 7); IDXGIFactory1 EnumAdapters1 = 12
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int EnumAdapters1Fn(IntPtr self, uint index, out IntPtr adapter);
        // IDXGIAdapter: EnumOutputs 7, GetDesc 8, CheckInterfaceSupport 9; IDXGIAdapter1 GetDesc1 = 10
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int GetDesc1Fn(IntPtr self, out DXGI_ADAPTER_DESC1 desc);
        // ID3D12Object 3..6; ID3D12Device: GetNodeCount 7, CreateCommandQueue 8, CreateCommandAllocator 9, CreateGraphicsPipelineState 10,
        // CreateComputePipelineState 11, CreateCommandList 12, CheckFeatureSupport = 13
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int CheckFeatureSupportFn(IntPtr self, int feature, ref D3D12_FEATURE_DATA_D3D12_OPTIONS5 data, int size);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate uint ReleaseFn(IntPtr self);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DXGI_ADAPTER_DESC1
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
            public uint VendorId, DeviceId, SubSysId, Revision;
            public UIntPtr DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
            public uint LuidLow; public int LuidHigh;
            public uint Flags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct D3D12_FEATURE_DATA_D3D12_OPTIONS5
        {
            public int SRVOnlyTiledResourceTier3;   // BOOL
            public int RenderPassesTier;
            public int RaytracingTier;
        }

        private static T Slot<T>(IntPtr com, int index) where T : class
        {
            IntPtr vt = Marshal.ReadIntPtr(com);
            return Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(vt, index * IntPtr.Size), typeof(T)) as T;
        }

        private static void Release(IntPtr com)
        {
            if (com != IntPtr.Zero) Slot<ReleaseFn>(com, 2)(com);
        }

        /// <summary>Runs the test. Never throws.</summary>
        public static Result Check()
        {
            IntPtr fac = IntPtr.Zero;
            try
            {
                Guid iidF = IID_IDXGIFactory1;
                if (CreateDXGIFactory1(ref iidF, out fac) < 0 || fac == IntPtr.Zero)
                    return new Result { Ok = false, Text = "no DXGI factory" };
                var enumAdapters1 = Slot<EnumAdapters1Fn>(fac, 12);
                string bestName = null, seenName = null; ulong best = 0; int seenTier = -1;
                for (uint i = 0; ; i++)
                {
                    IntPtr a;
                    int hr = enumAdapters1(fac, i, out a);
                    if (hr == DXGI_ERROR_NOT_FOUND || a == IntPtr.Zero) break;
                    try
                    {
                        DXGI_ADAPTER_DESC1 d;
                        if (Slot<GetDesc1Fn>(a, 10)(a, out d) < 0) continue;
                        if ((d.Flags & DXGI_ADAPTER_FLAG_SOFTWARE) != 0) continue;
                        Guid iidD = IID_ID3D12Device;
                        IntPtr dev;
                        if (D3D12CreateDevice(a, D3D_FEATURE_LEVEL_11_0, ref iidD, out dev) < 0 || dev == IntPtr.Zero) continue;
                        int tier = 0;
                        try
                        {
                            var o5 = new D3D12_FEATURE_DATA_D3D12_OPTIONS5();
                            if (Slot<CheckFeatureSupportFn>(dev, 13)(dev, D3D12_FEATURE_D3D12_OPTIONS5, ref o5, Marshal.SizeOf(typeof(D3D12_FEATURE_DATA_D3D12_OPTIONS5))) >= 0)
                                tier = o5.RaytracingTier;
                        }
                        finally { Release(dev); }
                        ulong vram = d.DedicatedVideoMemory.ToUInt64();
                        if (tier > seenTier) { seenTier = tier; seenName = d.Description; }
                        if (tier >= D3D12_RAYTRACING_TIER_1_1 && (bestName == null || vram > best)) { best = vram; bestName = d.Description; }
                    }
                    finally { Release(a); }
                }
                if (bestName != null) return new Result { Ok = true, Text = string.Format("{0} ({1:0.0} GB), DXR tier 1.1", bestName, best / 1073741824.0) };
                if (seenTier >= 0) return new Result { Ok = false, Text = "no D3D12 adapter with DXR tier 1.1; best was " + seenName + " with " + (seenTier >= D3D12_RAYTRACING_TIER_1_0 ? "DXR tier 1.0" : "no DXR") };
                return new Result { Ok = false, Text = "no D3D12 hardware adapter" };
            }
            catch (DllNotFoundException)
            {
                return new Result { Ok = false, Text = "d3d12.dll / dxgi.dll not found" };
            }
            catch (EntryPointNotFoundException)
            {
                return new Result { Ok = false, Text = "missing D3D12 entry points" };
            }
            catch (Exception e)
            {
                return new Result { Inconclusive = true, Text = "the ray tracing test could not run (" + e.GetType().Name + ": " + e.Message + ")" };
            }
            finally { Release(fac); }
        }
    }
}

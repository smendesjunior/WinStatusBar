using System.Diagnostics;
using System.Runtime.InteropServices;

namespace WinStatusBar.Interop;

/// <summary>Modo ativo e sincronismo vertical de uma saída de vídeo identificada pelo nome GDI.</summary>
internal static class DisplayTiming
{
    // DEVMODEW (wingdi.h), só os campos usados por EnumDisplaySettingsW.
    [StructLayout(LayoutKind.Explicit, Size = 220)]
    private struct DisplayMode
    {
        [FieldOffset(68)] public ushort Size;
        [FieldOffset(184)] public uint DisplayFrequency;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool EnumDisplaySettingsW(string device, int mode, ref DisplayMode settings);

    public static int RefreshRate(string device)
    {
        const int CurrentSettings = -1;
        var mode = new DisplayMode { Size = (ushort)Marshal.SizeOf<DisplayMode>() };
        return EnumDisplaySettingsW(device, CurrentSettings, ref mode) ? (int)mode.DisplayFrequency : 0;
    }

    // D3DKMT_OPENADAPTERFROMGDIDISPLAYNAME e D3DKMT_WAITFORVERTICALBLANKEVENT (d3dkmthk.h).
    // O LUID é um par de DWORDs com alinhamento de 4 bytes.
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Output
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        public uint Adapter, LuidLow, LuidHigh, Source;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct VerticalBlank
    {
        public uint Adapter, Device, Source;
    }

    [DllImport("gdi32.dll")] private static extern int D3DKMTOpenAdapterFromGdiDisplayName(ref Output output);
    [DllImport("gdi32.dll")] private static extern int D3DKMTWaitForVerticalBlankEvent(in VerticalBlank request);
    [DllImport("gdi32.dll")] private static extern int D3DKMTCloseAdapter(in uint adapter);

    /// <summary>Bloqueia só a thread de fundo. Retorna se a saída desaparecer ou o driver não oferecer o sinal.</summary>
    public static void Listen(string device, int hz, Func<bool> stopped, Action pulse)
    {
        var output = new Output { DeviceName = device };
        if (D3DKMTOpenAdapterFromGdiDisplayName(ref output) != 0) return;
        try
        {
            var request = new VerticalBlank { Adapter = output.Adapter, Source = output.Source };
            long start = Stopwatch.GetTimestamp();
            int samples = 0;
            while (!stopped() && D3DKMTWaitForVerticalBlankEvent(in request) == 0)
            {
                // Alguns drivers virtuais devolvem sucesso sem esperar. Nunca ficar em laço ocupado.
                if (++samples == 8)
                {
                    if (Stopwatch.GetElapsedTime(start).TotalSeconds < 4d / hz) return;
                    start = Stopwatch.GetTimestamp();
                    samples = 0;
                }
                pulse();
            }
        }
        finally { D3DKMTCloseAdapter(in output.Adapter); }
    }
}

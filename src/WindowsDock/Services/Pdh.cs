using System.Runtime.InteropServices;

namespace WindowsDock.Services;

/// <summary>
/// Contadores de desempenho do Windows (PDH), os mesmos do Gerenciador de Tarefas.
/// Uma consulta agrupa vários contadores; cada coleta mede a variação desde a anterior.
/// </summary>
internal sealed class PdhQuery : IDisposable
{
    private IntPtr _query;

    public PdhQuery()
    {
        Check(PdhOpenQuery(null, IntPtr.Zero, out _query), "PdhOpenQuery");
    }

    /// <summary>Adiciona um contador pelo nome em inglês (vale em qualquer idioma do Windows); nulo se não existir.</summary>
    public IntPtr? Add(string path)
    {
        int status = PdhAddEnglishCounter(_query, path, IntPtr.Zero, out IntPtr counter);
        if (status != 0)
        {
            Log.Info($"Contador indisponível: {path} (0x{status:X8})");
            return null;
        }
        return counter;
    }

    public bool Collect() => PdhCollectQueryData(_query) == 0;

    /// <summary>Valor de um contador de instância única.</summary>
    public double? Value(IntPtr? counter)
    {
        if (counter is not { } handle)
            return null;
        int status = PdhGetFormattedCounterValue(handle, PDH_FMT_DOUBLE | PDH_FMT_NOCAP100, out _, out var value);
        return status == 0 && value.CStatus is 0 or 1 ? value.DoubleValue : null;
    }

    /// <summary>Valores de um contador com curinga "(*)", por instância.</summary>
    public List<(string Instance, double Value)> Values(IntPtr? counter)
    {
        var result = new List<(string, double)>();
        if (counter is not { } handle)
            return result;

        uint size = 0;
        int status = PdhGetFormattedCounterArray(handle, PDH_FMT_DOUBLE | PDH_FMT_NOCAP100, ref size, out _, IntPtr.Zero);
        if (status != PDH_MORE_DATA || size == 0)
            return result;

        IntPtr buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            status = PdhGetFormattedCounterArray(handle, PDH_FMT_DOUBLE | PDH_FMT_NOCAP100, ref size, out uint count, buffer);
            if (status != 0)
                return result;

            int itemSize = Marshal.SizeOf<PDH_FMT_COUNTERVALUE_ITEM>();
            for (int i = 0; i < count; i++)
            {
                var item = Marshal.PtrToStructure<PDH_FMT_COUNTERVALUE_ITEM>(buffer + i * itemSize);
                if (item.FmtValue.CStatus is 0 or 1)
                    result.Add((Marshal.PtrToStringUni(item.Name) ?? "", item.FmtValue.DoubleValue));
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
        return result;
    }

    public void Dispose()
    {
        if (_query != IntPtr.Zero)
        {
            PdhCloseQuery(_query);
            _query = IntPtr.Zero;
        }
    }

    private static void Check(int status, string what)
    {
        if (status != 0)
            throw new InvalidOperationException($"{what} falhou (0x{status:X8})");
    }

    // ── P/Invoke ────────────────────────────────────────────────────────────

    private const uint PDH_FMT_DOUBLE = 0x00000200;
    private const uint PDH_FMT_NOCAP100 = 0x00008000;
    private const int PDH_MORE_DATA = unchecked((int)0x800007D2);

    [StructLayout(LayoutKind.Explicit)]
    private struct PDH_FMT_COUNTERVALUE
    {
        [FieldOffset(0)] public uint CStatus;
        [FieldOffset(8)] public double DoubleValue;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PDH_FMT_COUNTERVALUE_ITEM
    {
        public IntPtr Name;
        public PDH_FMT_COUNTERVALUE FmtValue;
    }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern int PdhOpenQuery(string? dataSource, IntPtr userData, out IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode, EntryPoint = "PdhAddEnglishCounterW")]
    private static extern int PdhAddEnglishCounter(IntPtr query, string path, IntPtr userData, out IntPtr counter);

    [DllImport("pdh.dll")]
    private static extern int PdhCollectQueryData(IntPtr query);

    [DllImport("pdh.dll")]
    private static extern int PdhGetFormattedCounterValue(IntPtr counter, uint format, out uint type, out PDH_FMT_COUNTERVALUE value);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode, EntryPoint = "PdhGetFormattedCounterArrayW")]
    private static extern int PdhGetFormattedCounterArray(IntPtr counter, uint format, ref uint bufferSize, out uint itemCount, IntPtr buffer);

    [DllImport("pdh.dll")]
    private static extern int PdhCloseQuery(IntPtr query);
}

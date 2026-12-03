using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace WindowsDock.Services;

/// <summary>
/// Uma configuração do app Configurações do Windows, pelo mesmo caminho que ele e as
/// configurações rápidas usam: cada ID em HKLM\SOFTWARE\Microsoft\SystemSettings\SettingId
/// aponta para uma DLL (SettingsHandlers_*.dll) que exporta GetSetting, que devolve um
/// ISettingItem (interface WinRT interna, sem documentação).
///
/// O .NET 8 não converte HSTRING/IInspectable em interfaces COM declaradas, então as chamadas
/// vão direto pela vtable. Posições (depois dos 6 métodos de IInspectable): Type = 7,
/// IsUpdating = 12, GetValue = 13, SetValue = 14.
///
/// Logo depois de criado, o item ainda está carregando e GetValue devolve o valor padrão;
/// e uma mudança feita com SetValue termina de forma assíncrona. Por isso o item vive o
/// tempo todo da dock e é criado (e usado) na thread da interface.
/// </summary>
internal sealed unsafe class WindowsSettingItem
{
    private const int SlotType = 7;
    private const int SlotIsUpdating = 12;
    private const int SlotGetValue = 13;
    private const int SlotSetValue = 14;

    private readonly IntPtr _item;

    private WindowsSettingItem(string id, IntPtr item)
    {
        Id = id;
        _item = item;
    }

    public string Id { get; }

    /// <summary>Cria o item; null se o ID ou a DLL não existirem nesta versão do Windows.</summary>
    public static WindowsSettingItem? TryCreate(string id)
    {
        try
        {
            if (Registry.GetValue($@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\SystemSettings\SettingId\{id}", "DllPath", null)
                is not string dll || !File.Exists(dll))
            {
                return null;
            }

            IntPtr lib = LoadLibraryW(dll);
            IntPtr getSetting = lib == IntPtr.Zero ? IntPtr.Zero : GetProcAddress(lib, "GetSetting");
            if (getSetting == IntPtr.Zero)
                return null;

            IntPtr name = CreateHString(id);
            try
            {
                IntPtr item;
                int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, IntPtr, int>)getSetting)(name, &item, IntPtr.Zero);
                if (hr < 0 || item == IntPtr.Zero)
                {
                    Log.Info($"Configuração {id} indisponível (0x{hr:X8})");
                    return null;
                }
                return new WindowsSettingItem(id, item);
            }
            finally
            {
                WindowsDeleteString(name);
            }
        }
        catch (Exception ex)
        {
            Log.Error($"Falha ao abrir a configuração {id}", ex);
            return null;
        }
    }

    private IntPtr* VTable => *(IntPtr**)_item;

    /// <summary>Tipo do item (3 = liga/desliga).</summary>
    public int Type
    {
        get
        {
            int type;
            return ((delegate* unmanaged[Stdcall]<IntPtr, int*, int>)VTable[SlotType])(_item, &type) < 0 ? -1 : type;
        }
    }

    public bool IsUpdating
    {
        get
        {
            byte updating;
            return ((delegate* unmanaged[Stdcall]<IntPtr, byte*, int>)VTable[SlotIsUpdating])(_item, &updating) >= 0 && updating != 0;
        }
    }

    /// <summary>Valor booleano em "Value"; null se não der para ler.</summary>
    public bool? GetBool()
    {
        IntPtr name = CreateHString("Value");
        try
        {
            IntPtr result;
            int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, int>)VTable[SlotGetValue])(_item, name, &result);
            if (hr < 0 || result == IntPtr.Zero)
                return null;
            try
            {
                return WinRT.MarshalInspectable<object>.FromAbi(result) is bool value ? value : null;
            }
            finally
            {
                Marshal.Release(result);
            }
        }
        finally
        {
            WindowsDeleteString(name);
        }
    }

    public bool SetBool(bool value)
    {
        IntPtr name = CreateHString("Value");
        IntPtr boxed = WinRT.MarshalInspectable<object>.FromManaged(Windows.Foundation.PropertyValue.CreateBoolean(value));
        try
        {
            int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, int>)VTable[SlotSetValue])(_item, name, boxed);
            if (hr < 0)
                Log.Info($"{Id}: SetValue falhou (0x{hr:X8})");
            return hr >= 0;
        }
        finally
        {
            if (boxed != IntPtr.Zero)
                Marshal.Release(boxed);
            WindowsDeleteString(name);
        }
    }

    private static IntPtr CreateHString(string text)
    {
        Marshal.ThrowExceptionForHR(WindowsCreateString(text, text.Length, out IntPtr hstring));
        return hstring;
    }

    [DllImport("combase.dll", CharSet = CharSet.Unicode)]
    private static extern int WindowsCreateString(string source, int length, out IntPtr hstring);

    [DllImport("combase.dll")]
    private static extern int WindowsDeleteString(IntPtr hstring);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadLibraryW(string path);

    [DllImport("kernel32.dll", CharSet = CharSet.Ansi, ExactSpelling = true)]
    private static extern IntPtr GetProcAddress(IntPtr module, string name);
}

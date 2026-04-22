using System.Runtime.InteropServices;
using Mirrly.Models;

namespace Mirrly.Services;

internal static class WindowsAudioRenderDeviceCatalog
{
    private const int StgmRead = 0;
    private const uint DeviceStateActive = 0x00000001;
    private const uint ClsctxInprocServer = 0x1;
    private const ushort VtLpWStr = 31;

    private static readonly PROPERTYKEY PkeyDeviceFriendlyName = new()
    {
        fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"),
        pid = 14,
    };

    public static IReadOnlyList<AudioRenderDeviceInfo> GetRenderDevices()
    {
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? defaultDevice = null;
        IMMDeviceCollection? collection = null;
        var devices = new List<AudioRenderDeviceInfo>();

        try
        {
            enumerator = (IMMDeviceEnumerator)Activator.CreateInstance(
                Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"))!)!;

            string defaultId = string.Empty;
            try
            {
                enumerator.GetDefaultAudioEndpoint(EDataFlow.Render, ERole.Console, out defaultDevice);
                defaultId = GetDeviceId(defaultDevice);
            }
            catch
            {
                defaultId = string.Empty;
            }

            enumerator.EnumAudioEndpoints(EDataFlow.Render, DeviceStateActive, out collection);
            collection.GetCount(out var count);
            for (var index = 0u; index < count; index++)
            {
                IMMDevice? device = null;
                try
                {
                    collection.Item(index, out device);
                    if (device is null)
                    {
                        continue;
                    }

                    var id = GetDeviceId(device);
                    if (string.IsNullOrWhiteSpace(id))
                    {
                        continue;
                    }

                    devices.Add(new AudioRenderDeviceInfo
                    {
                        Id = id,
                        DisplayName = GetFriendlyName(device, id),
                        IsDefault = string.Equals(id, defaultId, StringComparison.Ordinal),
                    });
                }
                finally
                {
                    ReleaseComObject(device);
                }
            }

            return devices
                .OrderByDescending(static device => device.IsDefault)
                .ThenBy(static device => device.DisplayName, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }
        finally
        {
            ReleaseComObject(collection);
            ReleaseComObject(defaultDevice);
            ReleaseComObject(enumerator);
        }
    }

    private static string GetFriendlyName(IMMDevice device, string fallback)
    {
        IPropertyStore? propertyStore = null;
        PROPVARIANT value = default;
        try
        {
            device.OpenPropertyStore(StgmRead, out propertyStore);
            var friendlyNameKey = PkeyDeviceFriendlyName;
            propertyStore.GetValue(ref friendlyNameKey, out value);
            if (value.vt == VtLpWStr && value.pointerValue != IntPtr.Zero)
            {
                var displayName = Marshal.PtrToStringUni(value.pointerValue);
                if (!string.IsNullOrWhiteSpace(displayName))
                {
                    return displayName!;
                }
            }
        }
        catch
        {
        }
        finally
        {
            PropVariantClear(ref value);
            ReleaseComObject(propertyStore);
        }

        return fallback;
    }

    private static string GetDeviceId(IMMDevice device)
    {
        device.GetId(out var idPointer);
        if (idPointer == IntPtr.Zero)
        {
            return string.Empty;
        }

        try
        {
            return Marshal.PtrToStringUni(idPointer) ?? string.Empty;
        }
        finally
        {
            Marshal.FreeCoTaskMem(idPointer);
        }
    }

    private static void ReleaseComObject(object? instance)
    {
        if (instance is not null && Marshal.IsComObject(instance))
        {
            Marshal.ReleaseComObject(instance);
        }
    }

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PROPVARIANT pvar);

    private enum EDataFlow
    {
        Render = 0,
    }

    private enum ERole
    {
        Console = 0,
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROPERTYKEY
    {
        public Guid fmtid;
        public uint pid;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct PROPVARIANT
    {
        [FieldOffset(0)] public ushort vt;
        [FieldOffset(8)] public IntPtr pointerValue;
    }

    [ComImport]
    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        int EnumAudioEndpoints(EDataFlow dataFlow, uint stateMask, out IMMDeviceCollection devices);
        int GetDefaultAudioEndpoint(EDataFlow dataFlow, ERole role, out IMMDevice endpoint);
        int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
    }

    [ComImport]
    [Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        int GetCount(out uint count);
        int Item(uint deviceNumber, out IMMDevice device);
    }

    [ComImport]
    [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        int Activate(ref Guid iid, uint clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object interfacePointer);
        int OpenPropertyStore(int stgmAccess, out IPropertyStore properties);
        int GetId(out IntPtr id);
        int GetState(out uint state);
    }

    [ComImport]
    [Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        int GetCount(out uint propertyCount);
        int GetAt(uint propertyIndex, out PROPERTYKEY key);
        int GetValue(ref PROPERTYKEY key, out PROPVARIANT value);
        int SetValue(ref PROPERTYKEY key, ref PROPVARIANT value);
        int Commit();
    }
}

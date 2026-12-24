using System.Runtime.InteropServices;

namespace HyperFluent.ThinkBook;

/// <summary>通过 Windows CoreAudio 读取和写入所有活动音频端点的静音状态。</summary>
internal static class AudioEndpoints
{
    public const int Render = 0;
    public const int Capture = 1;

    private const int Active = 1;
    private const uint ClsctxAll = 23;

    public static bool? ReadMute(int flow)
    {
        var volumes = OpenVolumes(flow);
        if (volumes.Count == 0) return null;

        try
        {
            var allMuted = true;
            foreach (var volume in volumes)
            {
                if (volume.GetMute(out var mute) != 0) throw new InvalidOperationException("无法读取音频端点静音状态。");
                allMuted &= mute;
            }
            return allMuted;
        }
        finally
        {
            Release(volumes);
        }
    }

    public static bool SetMute(int flow, bool mute)
    {
        var volumes = OpenVolumes(flow);
        if (volumes.Count == 0) return false;

        try
        {
            var context = Guid.Empty;
            foreach (var volume in volumes)
            {
                if (volume.SetMute(mute, ref context) != 0)
                    throw new InvalidOperationException("无法写入音频端点静音状态。");
            }
            return true;
        }
        finally
        {
            Release(volumes);
        }
    }

    private static List<IAudioEndpointVolume> OpenVolumes(int flow)
    {
        var result = new List<IAudioEndpointVolume>();
        IMMDeviceEnumerator? enumerator = null;
        IMMDeviceCollection? collection = null;
        try
        {
            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
            var hr = enumerator.EnumAudioEndpoints(flow, Active, out collection);
            if (hr != 0 || collection is null)
                throw new InvalidOperationException($"无法枚举音频端点（错误码 0x{hr:X8}）。");

            collection.GetCount(out var count);
            for (uint index = 0; index < count; index++)
            {
                if (collection.Item(index, out var device) != 0 || device is null)
                    continue;

                try
                {
                    var iid = typeof(IAudioEndpointVolume).GUID;
                    var activate = device.Activate(ref iid, ClsctxAll, IntPtr.Zero, out var raw);
                    if (activate == 0 && raw is IAudioEndpointVolume volume)
                        result.Add(volume);
                    else if (raw is not null)
                        Marshal.ReleaseComObject(raw);
                }
                finally
                {
                    Marshal.ReleaseComObject(device);
                }
            }
        }
        finally
        {
            if (collection is not null) Marshal.ReleaseComObject(collection);
            if (enumerator is not null) Marshal.ReleaseComObject(enumerator);
        }
        return result;
    }

    private static void Release(List<IAudioEndpointVolume> volumes)
    {
        foreach (var volume in volumes)
            Marshal.ReleaseComObject(volume);
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumeratorComObject
    {
    }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection? devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice? device);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice? device);
        [PreserveSig] int RegisterEndpointNotificationCallback(IntPtr client);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, uint classContext, IntPtr activationParams,
            [MarshalAs(UnmanagedType.IUnknown)] out object? interfacePointer);
        [PreserveSig] int OpenPropertyStore(uint access, out IntPtr properties);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetState(out uint state);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int UnregisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int GetChannelCount(out uint count);
        [PreserveSig] int SetMasterVolumeLevel(float level, ref Guid eventContext);
        [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid eventContext);
        [PreserveSig] int GetMasterVolumeLevel(out float level);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        [PreserveSig] int SetChannelVolumeLevel(uint channel, float level, ref Guid eventContext);
        [PreserveSig] int SetChannelVolumeLevelScalar(uint channel, float level, ref Guid eventContext);
        [PreserveSig] int GetChannelVolumeLevel(uint channel, out float level);
        [PreserveSig] int GetChannelVolumeLevelScalar(uint channel, out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid eventContext);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }
}

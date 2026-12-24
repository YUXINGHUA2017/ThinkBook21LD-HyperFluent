using System.Management;
using System.Runtime.InteropServices;
using HyperFluent.Hardware;

namespace HyperFluent.ThinkBook;

/// <summary>
/// 通过 Windows 显示接口切换内置屏固定刷新率，仅提供 60 Hz 与当前屏幕最高刷新率。
/// 内置屏由联想 WMI 的 MaximumRefreshRate 辅助识别，优先选择最高刷新率与面板一致的显示设备。
/// </summary>
public sealed class RefreshRate21LD : IHardwarePlugin
{
    public string Name => "屏幕刷新率";
    public string Provider => "ThinkBook 14 G6+ IMH (21LD) · Windows 显示";

    private const uint AttachedToDesktop = 0x1;
    private const uint CurrentSettings = unchecked((uint)-1);
    private const uint DisplayFrequencyField = 0x00400000;
    private const uint CdsTest = 0x2;
    private const uint CdsUpdateRegistry = 0x1;
    private const int StandardRate = 60;

    private static readonly Lazy<int> PanelMaximum = new(ReadPanelMaximum);

    public Task<HardwareState?> ReadAsync() => Task.Run<HardwareState?>(() =>
    {
        if (!ThinkBook21LD.IsMatch()) return null;
        var state = ReadState();
        return new HardwareState((int)state.Current, BuildChoices(state));
    });

    public Task SetAsync(int value) => Task.Run(() =>
    {
        if (!ThinkBook21LD.IsMatch())
            throw new InvalidOperationException("当前机型不支持刷新率切换。");

        var state = ReadState();
        if (value <= 1 || !state.Rates.Contains((uint)value))
            throw new InvalidOperationException("当前显示模式不支持所选刷新率。");
        if (state.Current == (uint)value) return;

        var mode = CreateDevMode();
        if (!EnumDisplaySettings(state.DeviceName, unchecked((int)CurrentSettings), ref mode))
            throw new InvalidOperationException("无法读取当前显示模式。");
        mode.dmDisplayFrequency = (uint)value;
        mode.dmFields |= DisplayFrequencyField;

        var test = ChangeDisplaySettingsEx(state.DeviceName, ref mode, IntPtr.Zero, CdsTest, IntPtr.Zero);
        if (test != 0)
            throw new InvalidOperationException($"显示驱动不支持 {value} Hz：{Describe(test)}");

        var apply = ChangeDisplaySettingsEx(state.DeviceName, ref mode, IntPtr.Zero, CdsUpdateRegistry, IntPtr.Zero);
        if (apply != 0)
            throw new InvalidOperationException($"系统拒绝了 {value} Hz：{Describe(apply)}");

        for (var attempt = 0; attempt < 20; attempt++)
        {
            Thread.Sleep(100);
            if (ReadCurrent(state.DeviceName) == (uint)value) return;
        }
        throw new InvalidOperationException($"刷新率写入未被系统确认（目标 {value} Hz，当前 {ReadCurrent(state.DeviceName)} Hz）。");
    });

    private static HardwareOption[] BuildChoices(DisplayState state)
    {
        var rates = new SortedSet<int>();
        if (state.Rates.Contains(StandardRate)) rates.Add(StandardRate);
        rates.Add((int)state.Rates[^1]);
        rates.Add((int)state.Current);
        return rates.Select(rate => new HardwareOption(rate, $"{rate} Hz")).ToArray();
    }

    private static DisplayState ReadState()
    {
        var panelMaximum = PanelMaximum.Value;
        DisplayState? fallback = null;
        for (uint index = 0; ; index++)
        {
            var device = new DisplayDevice { cb = Marshal.SizeOf<DisplayDevice>() };
            if (!EnumDisplayDevices(null, index, ref device, 0)) break;
            if ((device.StateFlags & AttachedToDesktop) == 0) continue;

            var current = CreateDevMode();
            if (!EnumDisplaySettings(device.DeviceName, unchecked((int)CurrentSettings), ref current)) continue;
            var rates = EnumerateFrequencies(device.DeviceName, current);
            if (rates.Count == 0) continue;

            var candidate = new DisplayState(device.DeviceName, current.dmDisplayFrequency, rates);
            fallback ??= candidate;
            if (panelMaximum > 1 && rates[^1] == panelMaximum)
                return candidate;
        }

        return fallback ?? throw new InvalidOperationException("未找到可切换刷新率的活动显示器。");
    }

    private static List<uint> EnumerateFrequencies(string deviceName, DevMode current)
    {
        var rates = new SortedSet<uint>();
        for (var index = 0; ; index++)
        {
            var candidate = CreateDevMode();
            if (!EnumDisplaySettings(deviceName, index, ref candidate)) break;
            if (candidate.dmPelsWidth == current.dmPelsWidth &&
                candidate.dmPelsHeight == current.dmPelsHeight &&
                candidate.dmBitsPerPel == current.dmBitsPerPel &&
                candidate.dmDisplayFrequency > 1)
                rates.Add(candidate.dmDisplayFrequency);
        }
        return rates.ToList();
    }

    private static uint ReadCurrent(string deviceName)
    {
        var mode = CreateDevMode();
        return EnumDisplaySettings(deviceName, unchecked((int)CurrentSettings), ref mode)
            ? mode.dmDisplayFrequency
            : throw new InvalidOperationException("无法读取当前刷新率。");
    }

    private static int ReadPanelMaximum()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\WMI",
                "SELECT * FROM LENOVO_INTERNAL_PANEL_REFRESH_RATE_DATA");
            foreach (ManagementObject instance in searcher.Get())
            {
                using (instance)
                    return instance["MaximumRefreshRate"] is { } value ? Convert.ToInt32(value) : 0;
            }
        }
        catch (ManagementException)
        {
        }
        return 0;
    }

    private static string Describe(int code) => code switch
    {
        1 => "系统要求重启后才能应用。",
        -2 => "显示驱动不支持该模式。",
        -3 => "无法保存显示配置。",
        -4 => "显示参数无效。",
        -5 => "显示标志无效。",
        _ => $"显示驱动返回代码 {code}。"
    };

    private static DevMode CreateDevMode() => new() { dmSize = (ushort)Marshal.SizeOf<DevMode>() };

    private sealed record DisplayState(string DeviceName, uint Current, List<uint> Rates);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DevMode
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public ushort dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
        public uint dmFields;
        public int dmPositionX, dmPositionY;
        public uint dmDisplayOrientation, dmDisplayFixedOutput;
        public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public ushort dmLogPixels;
        public uint dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
        public uint dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public uint StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevices(string? device, uint index, ref DisplayDevice displayDevice, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettings(string deviceName, int modeNum, ref DevMode devMode);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int ChangeDisplaySettingsEx(string deviceName, ref DevMode devMode, IntPtr hwnd, uint flags,
        IntPtr param);
}

using System.Management;
using System.Runtime.InteropServices;
using HyperFluent.Hardware;

namespace HyperFluent.ThinkBook;

/// <summary>
/// 2026-12-25 起从项目排除：按要求移除屏幕分辨率切换，保留源码仅供研究，不要在 21LD 上编译或部署。
/// 原说明：通过 Windows 显示接口切换内置屏分辨率，只列出与当前刷新率、色深一致且最大边不小于 1000 像素的模式。
/// 内置屏由联想 WMI 的 MaximumRefreshRate 辅助识别，优先选择最高刷新率与面板一致的显示设备。
/// </summary>
public sealed class Resolution21LD : IHardwarePlugin
{
    public string Name => "屏幕分辨率";
    public string Provider => "ThinkBook 14 G6+ IMH (21LD) · Windows 显示";
    public bool ShowInOverview => false;

    private const uint AttachedToDesktop = 0x1;
    private const int CurrentSettings = -1;
    private const uint PelsWidthField = 0x00080000;
    private const uint PelsHeightField = 0x00100000;
    private const uint DisplayFrequencyField = 0x00400000;
    private const uint CdsTest = 0x2;
    private const uint CdsUpdateRegistry = 0x1;

    private static readonly Lazy<int> PanelMaximum = new(ReadPanelMaximum);

    public Task<HardwareState?> ReadAsync() => Task.Run<HardwareState?>(() =>
    {
        if (!ThinkBook21LD.IsMatch()) return null;
        var state = ReadState();
        return new HardwareState(Encode(state.Current.Width, state.Current.Height), BuildChoices(state));
    });

    public Task SetAsync(int value) => Task.Run(() =>
    {
        if (!ThinkBook21LD.IsMatch())
            throw new InvalidOperationException("当前机型不支持分辨率切换。");

        var width = (uint)(value >> 16);
        var height = (uint)(value & 0xFFFF);
        if (width == 0 || height == 0)
            throw new InvalidOperationException("分辨率参数无效。");

        var state = ReadState();
        var target = state.Modes.FirstOrDefault(mode => mode.Width == width && mode.Height == height);
        if (target is null)
            throw new InvalidOperationException("当前显示模式不支持所选分辨率。");
        if (state.Current.Width == width && state.Current.Height == height) return;

        var mode = CreateDevMode();
        if (!EnumDisplaySettings(state.DeviceName, CurrentSettings, ref mode))
            throw new InvalidOperationException("无法读取当前显示模式。");
        mode.dmPelsWidth = width;
        mode.dmPelsHeight = height;
        mode.dmDisplayFrequency = state.Current.Frequency;
        mode.dmFields |= PelsWidthField | PelsHeightField | DisplayFrequencyField;

        var test = ChangeDisplaySettingsEx(state.DeviceName, ref mode, IntPtr.Zero, CdsTest, IntPtr.Zero);
        if (test != 0)
            throw new InvalidOperationException($"显示驱动不支持 {width} × {height}：{Describe(test)}");

        var apply = ChangeDisplaySettingsEx(state.DeviceName, ref mode, IntPtr.Zero, CdsUpdateRegistry, IntPtr.Zero);
        if (apply != 0)
            throw new InvalidOperationException($"系统拒绝了 {width} × {height}：{Describe(apply)}");

        for (var attempt = 0; attempt < 20; attempt++)
        {
            Thread.Sleep(100);
            var current = ReadCurrent(state.DeviceName);
            if (current.Width == width && current.Height == height) return;
        }
        throw new InvalidOperationException("分辨率写入未被系统确认。");
    });

    private static HardwareOption[] BuildChoices(DisplayState state)
    {
        var modes = state.Modes
            .Select(mode => (Width: (int)mode.Width, Height: (int)mode.Height))
            .Append((Width: (int)state.Current.Width, Height: (int)state.Current.Height))
            .Distinct()
            .OrderByDescending(mode => (long)mode.Width * mode.Height)
            .ThenByDescending(mode => mode.Width)
            .Select(mode => new HardwareOption(Encode((uint)mode.Width, (uint)mode.Height),
                $"{mode.Width} × {mode.Height}"))
            .ToArray();
        return modes;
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

            var current = ReadCurrent(device.DeviceName);
            var modes = EnumerateModes(device.DeviceName, current);
            if (modes.Count == 0) continue;

            var candidate = new DisplayState(device.DeviceName, current, modes);
            fallback ??= candidate;
            if (panelMaximum > 1 && SupportsFrequency(device.DeviceName, panelMaximum))
                return candidate;
        }

        return fallback ?? throw new InvalidOperationException("未找到可切换分辨率的活动显示器。");
    }

    private static bool SupportsFrequency(string deviceName, int frequency)
    {
        for (var index = 0; ; index++)
        {
            var candidate = CreateDevMode();
            if (!EnumDisplaySettings(deviceName, index, ref candidate)) return false;
            if (candidate.dmDisplayFrequency == frequency) return true;
        }
    }

    private static List<DisplayMode> EnumerateModes(string deviceName, DisplayMode current)
    {
        var modes = new List<DisplayMode>();
        var seen = new HashSet<(uint, uint)>();
        for (var index = 0; ; index++)
        {
            var candidate = CreateDevMode();
            if (!EnumDisplaySettings(deviceName, index, ref candidate)) break;
            if (candidate.dmBitsPerPel != current.BitsPerPel ||
                candidate.dmDisplayFrequency != current.Frequency ||
                Math.Max(candidate.dmPelsWidth, candidate.dmPelsHeight) < 1000)
                continue;
            if ((ulong)candidate.dmPelsWidth * current.Height !=
                (ulong)candidate.dmPelsHeight * current.Width)
                continue;

            var key = (candidate.dmPelsWidth, candidate.dmPelsHeight);
            if (!seen.Add(key)) continue;
            modes.Add(new DisplayMode(candidate.dmPelsWidth, candidate.dmPelsHeight,
                candidate.dmDisplayFrequency, candidate.dmBitsPerPel));
        }
        return modes;
    }

    private static DisplayMode ReadCurrent(string deviceName)
    {
        var mode = CreateDevMode();
        return EnumDisplaySettings(deviceName, CurrentSettings, ref mode)
            ? new DisplayMode(mode.dmPelsWidth, mode.dmPelsHeight, mode.dmDisplayFrequency, mode.dmBitsPerPel)
            : throw new InvalidOperationException("无法读取当前显示模式。");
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

    private static int Encode(uint width, uint height) => (int)(width << 16 | height);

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

    private sealed record DisplayState(string DeviceName, DisplayMode Current, List<DisplayMode> Modes);

    private sealed record DisplayMode(uint Width, uint Height, uint Frequency, uint BitsPerPel);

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

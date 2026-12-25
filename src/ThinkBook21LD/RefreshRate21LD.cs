using System.Management;
using System.Runtime.InteropServices;
using HyperFluent.Hardware;

namespace HyperFluent.ThinkBook;

/// <summary>
/// 内置屏刷新率：60 Hz、面板最高刷新率，以及 Windows 11 的动态刷新率（DRR）。
/// 固定刷新率走 ChangeDisplaySettingsEx；动态刷新率是 Windows 11 的
/// DISPLAYCONFIG_PATH_BOOST_REFRESH_RATE 路径标志，用 SetDisplayConfig 打开，
/// 桌面按 60 Hz 基准运行、滚动和动画时由面板升到最高刷新率。
/// 内屏由显示路径的 outputTechnology（internal / eDP / UDI embedded）识别。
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

    private const uint QdcOnlyActivePaths = 0x2;
    private const uint QdcVirtualModeAware = 0x10;
    private const uint QdcVirtualRefreshRateAware = 0x40;
    private const uint SdcUseSupplied = 0x20;
    private const uint SdcApply = 0x80;
    private const uint SdcSave = 0x200;
    private const uint SdcAllowChanges = 0x400;
    private const uint SdcVirtualModeAware = 0x8000;
    private const uint SdcVirtualRefreshRateAware = 0x20000;
    private const uint PathSupportVirtualMode = 0x8;
    private const uint PathBoostRefreshRate = 0x10;
    private const uint TechInternal = 0x80000000;
    private const uint TechDisplayPortEmbedded = 11;
    private const uint TechUdiEmbedded = 13;
    private const int ErrorInsufficientBuffer = 122;

    private static readonly Lazy<int> PanelMaximum = new(ReadPanelMaximum);

    private static bool IsWindows11 => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);

    public Task<HardwareState?> ReadAsync() => Task.Run<HardwareState?>(() =>
    {
        if (!ThinkBook21LD.IsMatch()) return null;
        var state = ReadState();
        return new HardwareState(state.Current, BuildChoices(state));
    });

    public Task SetAsync(int value) => Task.Run(() =>
    {
        if (!ThinkBook21LD.IsMatch())
            throw new InvalidOperationException("当前机型不支持刷新率切换。");

        var state = ReadState();
        if (value == 0)
        {
            if (!state.Dynamic)
                throw new InvalidOperationException("本机内屏或系统不支持动态刷新率。");
            EnableDynamic(state);
            return;
        }

        if (value <= 1 || !state.Rates.Contains((uint)value))
            throw new InvalidOperationException("当前显示模式不支持所选刷新率。");
        if (state.Current == value) return;

        if (TryFindInternalPanel() is { Boost: true })
            SetBoost(false);
        if ((int)ReadMode(state.DeviceName).dmDisplayFrequency != value)
            SetFixed(state.DeviceName, value);
    });

    private static HardwareOption[] BuildChoices(State state)
    {
        var rates = new SortedSet<int>();
        if (state.Rates.Contains(StandardRate)) rates.Add(StandardRate);
        rates.Add((int)state.Rates[^1]);
        if (state.Current > 1) rates.Add(state.Current);
        var options = rates.Select(rate => new HardwareOption(rate, $"{rate} Hz")).ToList();
        if (state.Dynamic)
            options.Add(new HardwareOption(0, "动态"));
        return options.ToArray();
    }

    private static State ReadState()
    {
        var panel = TryFindInternalPanel();
        if (panel is { } internalPanel)
        {
            var current = ReadMode(internalPanel.Gdi);
            var rates = EnumerateFrequencies(internalPanel.Gdi, current);
            if (rates.Count > 0)
            {
                var dynamic = IsWindows11 && rates.Contains(StandardRate) && rates[^1] >= 120 &&
                              (internalPanel.Flags & (PathSupportVirtualMode | PathBoostRefreshRate)) != 0;
                var now = dynamic && internalPanel.Boost ? 0 : (int)current.dmDisplayFrequency;
                return new State(internalPanel.Gdi, now, rates, dynamic);
            }
        }

        var fallback = FindFallbackDisplay();
        return new State(fallback.DeviceName, (int)fallback.Current.dmDisplayFrequency, fallback.Rates, false);
    }

    private static void EnableDynamic(State state)
    {
        var panel = TryFindInternalPanel() ??
                    throw new InvalidOperationException("内屏未点亮，无法打开动态刷新率。");
        if (!IsWindows11)
            throw new InvalidOperationException("动态刷新率需要 Windows 11。");

        var maximum = (int)state.Rates[^1];
        if (panel.Boost && panel.PhysicalHz == maximum) return;

        var previous = panel.Boost ? 0 : (int)ReadMode(panel.Gdi).dmDisplayFrequency;
        try
        {
            if (panel.Boost) SetBoost(false);
            if ((int)ReadMode(panel.Gdi).dmDisplayFrequency != maximum) SetFixed(panel.Gdi, maximum);
            SetBoost(true);
            if (TryFindInternalPanel() is not { Boost: true })
                throw new InvalidOperationException("动态刷新率已写入，但显示驱动未确认生效。");
        }
        catch
        {
            try
            {
                if (TryFindInternalPanel() is { Boost: true }) SetBoost(false);
                if (previous > 0 && (int)ReadMode(panel.Gdi).dmDisplayFrequency != previous)
                    SetFixed(panel.Gdi, previous);
            }
            catch
            {
                // 恢复失败时保留原始异常。
            }
            throw;
        }
    }

    private static (string DeviceName, DevMode Current, List<uint> Rates) FindFallbackDisplay()
    {
        var panelMaximum = PanelMaximum.Value;
        (string, DevMode, List<uint>)? fallback = null;
        for (uint index = 0; ; index++)
        {
            var device = new DisplayDevice { cb = Marshal.SizeOf<DisplayDevice>() };
            if (!EnumDisplayDevices(null, index, ref device, 0)) break;
            if ((device.StateFlags & AttachedToDesktop) == 0) continue;

            var current = CreateDevMode();
            if (!EnumDisplaySettings(device.DeviceName, unchecked((int)CurrentSettings), ref current)) continue;
            var rates = EnumerateFrequencies(device.DeviceName, current);
            if (rates.Count == 0) continue;

            var candidate = (device.DeviceName, current, rates);
            fallback ??= candidate;
            if (panelMaximum > 1 && rates[^1] == panelMaximum)
                return candidate;
        }

        return fallback ?? throw new InvalidOperationException("未找到可切换刷新率的活动显示器。");
    }

    private static Panel? TryFindInternalPanel()
    {
        try
        {
            var (paths, modes) = QueryPaths();
            foreach (var path in paths)
            {
                if (!IsInternal(path.Target.Technology)) continue;
                var name = new SourceName
                {
                    Type = 1,
                    Size = (uint)Marshal.SizeOf<SourceName>(),
                    Adapter = path.Source.Adapter,
                    Id = path.Source.Id
                };
                if (DisplayConfigGetDeviceInfo(ref name) != 0 || string.IsNullOrEmpty(name.Gdi)) continue;

                var hz = ToHz(path.Target.Refresh) ?? 0;
                var targetIndex = (int)TargetModeIndex(path);
                var physical = targetIndex >= 0 && targetIndex < modes.Length && modes[targetIndex].Type == 2
                    ? ToHz(modes[targetIndex].VSync) ?? hz
                    : hz;
                return new Panel(name.Gdi, hz, physical, (path.Flags & PathBoostRefreshRate) != 0,
                    path.Flags);
            }
        }
        catch (InvalidOperationException)
        {
        }
        return null;
    }

    private static void SetBoost(bool on)
    {
        var (paths, modes) = QueryPaths();
        var panel = TryFindInternalPanel() ??
                    throw new InvalidOperationException("内屏未点亮，无法设置动态刷新率。");

        var changed = false;
        for (var index = 0; index < paths.Length; index++)
        {
            if (!IsInternal(paths[index].Target.Technology)) continue;
            changed = true;
            if (on)
            {
                paths[index].Flags |= PathBoostRefreshRate;
                paths[index].Target.Refresh = new Rational { Numerator = StandardRate, Denominator = 1 };
            }
            else
            {
                paths[index].Flags &= ~PathBoostRefreshRate;
                var targetIndex = (int)TargetModeIndex(paths[index]);
                paths[index].Target.Refresh = targetIndex >= 0 && targetIndex < modes.Length &&
                                                  modes[targetIndex].Type == 2
                    ? modes[targetIndex].VSync
                    : new Rational { Numerator = (uint)panel.PhysicalHz, Denominator = 1 };
            }
        }

        if (!changed)
            throw new InvalidOperationException("未找到内置屏的显示路径。");

        var flags = SdcApply | SdcUseSupplied | SdcSave | SdcAllowChanges |
                    SdcVirtualModeAware | SdcVirtualRefreshRateAware;
        var result = SetDisplayConfig((uint)paths.Length, paths, (uint)modes.Length, modes, flags);
        if (result != 0)
            throw new InvalidOperationException(
                $"动态刷新率{(on ? "开启" : "关闭")}失败（显示驱动返回 {result}）。");
    }

    private static (PathInfo[] Paths, ModeInfo[] Modes) QueryPaths()
    {
        var flags = QdcOnlyActivePaths;
        if (IsWindows11) flags |= QdcVirtualModeAware | QdcVirtualRefreshRateAware;

        var result = 0;
        uint pathCount = 0, modeCount = 0;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            result = GetDisplayConfigBufferSizes(flags, out pathCount, out modeCount);
            if (result != 0)
                throw new InvalidOperationException($"无法读取显示配置缓冲区（{result}）。");
            var paths = new PathInfo[pathCount];
            var modes = new ModeInfo[modeCount];
            result = QueryDisplayConfig(flags, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero);
            if (result == ErrorInsufficientBuffer) continue;
            if (result != 0)
                throw new InvalidOperationException($"无法读取显示配置（{result}）。");
            Array.Resize(ref paths, (int)pathCount);
            Array.Resize(ref modes, (int)modeCount);
            return (paths, modes);
        }
        throw new InvalidOperationException($"读取显示配置时拓扑反复变化（{result}）。");
    }

    private static void SetFixed(string deviceName, int rate)
    {
        var mode = CreateDevMode();
        if (!EnumDisplaySettings(deviceName, unchecked((int)CurrentSettings), ref mode))
            throw new InvalidOperationException("无法读取当前显示模式。");
        mode.dmDisplayFrequency = (uint)rate;
        mode.dmFields |= DisplayFrequencyField;

        var test = ChangeDisplaySettingsEx(deviceName, ref mode, IntPtr.Zero, CdsTest, IntPtr.Zero);
        if (test != 0)
            throw new InvalidOperationException($"显示驱动不支持 {rate} Hz：{Describe(test)}");

        var apply = ChangeDisplaySettingsEx(deviceName, ref mode, IntPtr.Zero, CdsUpdateRegistry, IntPtr.Zero);
        if (apply != 0)
            throw new InvalidOperationException($"系统拒绝了 {rate} Hz：{Describe(apply)}");

        for (var attempt = 0; attempt < 20; attempt++)
        {
            Thread.Sleep(100);
            if ((int)ReadMode(deviceName).dmDisplayFrequency == rate) return;
        }
        throw new InvalidOperationException(
            $"刷新率写入未被系统确认（目标 {rate} Hz，当前 {(int)ReadMode(deviceName).dmDisplayFrequency} Hz）。");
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

    private static DevMode ReadMode(string deviceName)
    {
        var mode = CreateDevMode();
        return EnumDisplaySettings(deviceName, unchecked((int)CurrentSettings), ref mode)
            ? mode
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

    private static bool IsInternal(uint technology) =>
        technology is TechInternal or TechDisplayPortEmbedded or TechUdiEmbedded;

    private static uint TargetModeIndex(PathInfo path) => IsWindows11 ? path.Target.ModeIndex >> 16 : path.Target.ModeIndex;

    private static int? ToHz(Rational rate) =>
        rate.Denominator == 0 ? null : (int)Math.Round((double)rate.Numerator / rate.Denominator);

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

    private sealed record State(string DeviceName, int Current, List<uint> Rates, bool Dynamic);

    private sealed record Panel(string Gdi, int Hz, int PhysicalHz, bool Boost, uint Flags);

    [StructLayout(LayoutKind.Sequential)]
    private struct Luid
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rational
    {
        public uint Numerator;
        public uint Denominator;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PathSource
    {
        public Luid Adapter;
        public uint Id;
        public uint ModeIndex;
        public uint Status;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PathTarget
    {
        public Luid Adapter;
        public uint Id;
        public uint ModeIndex;
        public uint Technology;
        public uint Rotation;
        public uint Scaling;
        public Rational Refresh;
        public uint ScanLineOrdering;
        public int Available;
        public uint Status;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PathInfo
    {
        public PathSource Source;
        public PathTarget Target;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Explicit, Size = 64)]
    private struct ModeInfo
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(32)] public Rational VSync;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SourceName
    {
        public uint Type;
        public uint Size;
        public Luid Adapter;
        public uint Id;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Gdi;
    }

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
        public uint dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth,
            dmPanningHeight;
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
    private static extern bool EnumDisplayDevices(string? device, uint index, ref DisplayDevice displayDevice,
        uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettings(string deviceName, int modeNum, ref DevMode devMode);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int ChangeDisplaySettingsEx(string deviceName, ref DevMode devMode, IntPtr hwnd,
        uint flags, IntPtr param);

    [DllImport("user32.dll")]
    private static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPathArrayElements,
        out uint numModeInfoArrayElements);

    [DllImport("user32.dll")]
    private static extern int QueryDisplayConfig(uint flags, ref uint numPathArrayElements,
        [Out] PathInfo[] pathArray, ref uint numModeInfoArrayElements, [Out] ModeInfo[] modeInfoArray,
        IntPtr currentTopologyId);

    [DllImport("user32.dll")]
    private static extern int SetDisplayConfig(uint numPathArrayElements, [In] PathInfo[] pathArray,
        uint numModeInfoArrayElements, [In] ModeInfo[] modeInfoArray, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int DisplayConfigGetDeviceInfo(ref SourceName request);
}

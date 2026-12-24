using System.Runtime.InteropServices;
using HyperFluent.Hardware;

namespace HyperFluent.ThinkBook;

/// <summary>
/// 通过 Windows DisplayConfig 开关内置屏的高级颜色（HDR）。
/// 仅在内置屏报告 advancedColorSupported 时提供控制；强制停用时视为不可用。
/// </summary>
public sealed class Hdr21LD : IHardwarePlugin
{
    public string Name => "HDR 显示";
    public string Provider => "ThinkBook 14 G6+ IMH (21LD) · Windows 显示";
    public bool ShowInOverview => false;

    private const uint QdcOnlyActivePaths = 2;
    private const int GetAdvancedColorInfo = 9;
    private const int SetAdvancedColorStateType = 10;

    private static readonly HardwareOption[] Modes = [new(0, "关闭"), new(1, "开启")];

    public Task<HardwareState?> ReadAsync() => Task.Run<HardwareState?>(() =>
    {
        if (!ThinkBook21LD.IsMatch()) return null;
        var path = FindInternalPath();
        if (path is null) return null;
        var info = GetAdvancedColor(path.Value);
        if (info is null || !info.Value.Supported || info.Value.ForceDisabled) return null;
        return new HardwareState(info.Value.Enabled ? 1 : 0, Modes);
    });

    public Task SetAsync(int value) => Task.Run(() =>
    {
        if (!ThinkBook21LD.IsMatch() || value is not (0 or 1))
            throw new InvalidOperationException("当前机型不支持所选 HDR 状态。");

        var path = FindInternalPath() ?? throw new InvalidOperationException("未找到内置显示器。");
        var before = GetAdvancedColor(path);
        if (before is null || !before.Value.Supported || before.Value.ForceDisabled)
            throw new InvalidOperationException("当前内置屏不支持 HDR 切换。");
        if (before.Value.Enabled == (value == 1)) return;

        var result = SetAdvancedColor(path, value == 1);
        if (result != 0)
            throw new InvalidOperationException($"显示驱动拒绝了 HDR 切换（代码 {result}）。");

        for (var attempt = 0; attempt < 20; attempt++)
        {
            Thread.Sleep(100);
            var current = FindInternalPath() is { } currentPath ? GetAdvancedColor(currentPath) : null;
            if (current is { } state && state.Enabled == (value == 1)) return;
        }
        throw new InvalidOperationException("HDR 写入未被系统确认。");
    });

    private static PathInfo? FindInternalPath()
    {
        var result = GetDisplayConfigBufferSizes(QdcOnlyActivePaths, out var pathCount, out var modeCount);
        if (result != 0)
            throw new InvalidOperationException($"无法读取显示配置（代码 {result}）。");
        var paths = new PathInfo[pathCount];
        var modes = new ModeInfo[modeCount];
        result = QueryDisplayConfig(QdcOnlyActivePaths, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero);
        if (result != 0)
            throw new InvalidOperationException($"无法查询显示路径（代码 {result}）。");

        for (var index = 0; index < pathCount; index++)
        {
            var path = paths[index];
            if (path.targetInfo.targetAvailable != 0 &&
                ((uint)path.targetInfo.outputTechnology & 0x80000000) != 0)
                return path;
        }
        return null;
    }

    private static AdvancedColorInfo? GetAdvancedColor(PathInfo path)
    {
        var info = new AdvancedColorInfo
        {
            header = new DeviceInfoHeader
            {
                type = GetAdvancedColorInfo,
                size = (uint)Marshal.SizeOf<AdvancedColorInfo>(),
                adapterId = path.targetInfo.adapterId,
                id = path.targetInfo.id
            }
        };
        return DisplayConfigGetDeviceInfo(ref info) == 0 ? info : null;
    }

    private static int SetAdvancedColor(PathInfo path, bool enabled)
    {
        var packet = new SetAdvancedColorState
        {
            header = new DeviceInfoHeader
            {
                type = SetAdvancedColorStateType,
                size = (uint)Marshal.SizeOf<SetAdvancedColorState>(),
                adapterId = path.targetInfo.adapterId,
                id = path.targetInfo.id
            },
            value = enabled ? 1u : 0u
        };
        return DisplayConfigSetDeviceInfo(ref packet);
    }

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
    private struct PathSourceInfo
    {
        public Luid adapterId;
        public uint id;
        public uint modeInfoIdx;
        public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PathTargetInfo
    {
        public Luid adapterId;
        public uint id;
        public uint modeInfoIdx;
        public int outputTechnology;
        public int rotation;
        public int scaling;
        public Rational refreshRate;
        public int scanLineOrdering;
        public int targetAvailable;
        public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PathInfo
    {
        public PathSourceInfo sourceInfo;
        public PathTargetInfo targetInfo;
        public uint flags;
    }

    [StructLayout(LayoutKind.Explicit, Size = 48)]
    private struct ModeInfoUnion
    {
        [FieldOffset(0)] public byte Data;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ModeInfo
    {
        public uint infoType;
        public uint id;
        public Luid adapterId;
        public ModeInfoUnion modeInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DeviceInfoHeader
    {
        public int type;
        public uint size;
        public Luid adapterId;
        public uint id;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AdvancedColorInfo
    {
        public DeviceInfoHeader header;
        public uint value;
        public int colorEncoding;
        public uint bitsPerColorChannel;

        public readonly bool Supported => (value & 1) != 0;
        public readonly bool Enabled => (value & 2) != 0;
        public readonly bool ForceDisabled => (value & 8) != 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SetAdvancedColorState
    {
        public DeviceInfoHeader header;
        public uint value;
    }

    [DllImport("user32.dll")]
    private static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPathArrayElements,
        out uint numModeInfoArrayElements);

    [DllImport("user32.dll")]
    private static extern int QueryDisplayConfig(uint flags, ref uint numPathArrayElements,
        [Out] PathInfo[] pathInfoArray, ref uint numModeInfoArrayElements, [Out] ModeInfo[] modeInfoArray,
        IntPtr currentTopologyId);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(ref AdvancedColorInfo requestPacket);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigSetDeviceInfo(ref SetAdvancedColorState requestPacket);
}

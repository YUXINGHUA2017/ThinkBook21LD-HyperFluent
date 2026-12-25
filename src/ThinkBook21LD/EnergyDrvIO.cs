using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace HyperFluent.ThinkBook;

/// <summary>21LD 上联想的 EnergyDrv 控制设备，多个功能共用同一把锁避免交叉读写。</summary>
internal static class EnergyDrvIO
{
    public const uint Settings = 0x831020E8;
    public const uint Battery = 0x831020F8;
    public const uint KeyboardBacklight = 0x83102144;
    public const uint NightCharge = 0x83102150;

    private static readonly object Gate = new();

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security,
        uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, ref uint input, int inputSize,
        out uint output, int outputSize, out uint returned, nint overlapped);

    public static T WithDevice<T>(Func<SafeFileHandle, T> action)
    {
        lock (Gate)
        {
            using var device = Open();
            return action(device);
        }
    }

    public static void WithDevice(Action<SafeFileHandle> action) =>
        WithDevice<bool>(device =>
        {
            action(device);
            return true;
        });

    public static uint Call(SafeFileHandle device, uint ioctl, uint input)
    {
        if (!DeviceIoControl(device, ioctl, ref input, sizeof(uint), out var output, sizeof(uint), out _, 0))
            throw new Win32Exception(Marshal.GetLastWin32Error(), $"联想 EnergyDrv 拒绝了指令 0x{ioctl:X8}。");
        return output;
    }

    public static uint Reverse(uint value) =>
        value >> 24 | (value >> 8 & 0xFF00) | (value << 8 & 0xFF0000) | value << 24;

    /// <summary>
    /// 打开 EnergyDrv。Modern Standby 唤醒后本机曾出现 <c>\\.\EnergyDrv</c> 解析不到、
    /// 而 NT 对象路径 <c>\??\EnergyDrv</c> 仍可用的状态，因此两个名字都试。
    /// </summary>
    internal static SafeFileHandle Open()
    {
        var error = 0;
        foreach (var name in new[] { @"\\.\EnergyDrv", @"\??\EnergyDrv" })
        {
            var device = CreateFile(name, 0x80000000 | 0x40000000, 3, IntPtr.Zero, 3, 0x80, IntPtr.Zero);
            if (!device.IsInvalid) return device;
            error = Marshal.GetLastWin32Error();
            device.Dispose();
        }

        throw error switch
        {
            2 or 3 => new InvalidOperationException(
                "未检测到联想 EnergyDrv 设备。请确认联想 ACPI 电源驱动已安装。", new Win32Exception(error)),
            5 => new InvalidOperationException("访问联想 EnergyDrv 被拒绝。", new Win32Exception(error)),
            _ => new InvalidOperationException($"无法打开联想 EnergyDrv（错误码 {error}）。", new Win32Exception(error))
        };
    }

    /// <summary>
    /// EC 报告的适配器类型：0 = 原装大功率适配器（或未接电源），
    /// 1 = 不支持的充电器，2 = USB-C PD（功率受限），3 = 两者同时置位（按受限处理）。
    /// 读取失败或 EC 未就绪时返回 null，调用方应保留原来的判断方式。
    /// </summary>
    public static int? AdapterKind()
    {
        try
        {
            using var device = Open();
            var value = Call(device, Battery, 0xFF);
            if ((value & 0x800000) == 0) return null;
            return ((value & 0x8000) != 0 ? 1 : 0) | ((value & 0x10000) != 0 ? 2 : 0);
        }
        catch
        {
            return null;
        }
    }
}

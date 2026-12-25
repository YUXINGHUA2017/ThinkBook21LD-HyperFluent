using System.ComponentModel;
using System.Runtime.InteropServices;
using HyperFluent.Hardware;
using Microsoft.Win32;

namespace HyperFluent.ThinkBook;

/// <summary>
/// 21LD 经由 Lenovo Dispatcher（LenovoProcessManagement）的 ITS 用户自定义控制码切换性能档位。
/// 2026-12 本机实测：163→0（智能）、164→1（节能）、165→3（性能）、172→4（极客）。
/// </summary>
public sealed class ThinkBookModes21LD : IHardwarePlugin
{
    public string Name => "性能档位";
    public string Provider => "ThinkBook 14 G6+ IMH (21LD) · Lenovo ITS";

    private const string Dispatcher = "LenovoProcessManagement";
    private const string Slider = @"SYSTEM\CurrentControlSet\Services\LenovoProcessManagement\Performance\PowerSlider";
    private const uint ScManagerConnect = 0x0001;
    private const uint ServiceUserDefinedControl = 0x0100;
    private const uint ServiceQueryStatus = 0x0004;
    private const uint ServiceRunning = 4;

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatus
    {
        public uint Type, CurrentState, ControlsAccepted, Win32ExitCode, ServiceSpecificExitCode, CheckPoint, WaitHint;
    }

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr OpenSCManager(string? machine, string? database, uint access);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr OpenService(IntPtr manager, string name, uint access);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool QueryServiceStatus(IntPtr service, out ServiceStatus status);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool ControlService(IntPtr service, uint control, out ServiceStatus status);

    [DllImport("advapi32.dll")]
    private static extern bool CloseServiceHandle(IntPtr handle);

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerStatus
    {
        public byte AcLine, BatteryFlag, Percent, Saver;
        public uint Remaining, FullLife;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemPowerStatus(out PowerStatus status);

    private static void SendControl(uint code)
    {
        IntPtr manager = OpenSCManager(null, null, ScManagerConnect);
        if (manager == IntPtr.Zero)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "无法连接服务管理器。");
        try
        {
            IntPtr service = OpenService(manager, Dispatcher, ServiceUserDefinedControl | ServiceQueryStatus);
            if (service == IntPtr.Zero)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "未找到 Lenovo Dispatcher 服务。");
            try
            {
                if (!QueryServiceStatus(service, out var status))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "无法查询 Lenovo Dispatcher 服务状态。");
                if (status.CurrentState != ServiceRunning)
                    throw new InvalidOperationException("Lenovo Dispatcher 服务未运行。");
                if (!ControlService(service, code, out _))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "联想服务拒绝了性能档位切换。");
            }
            finally
            {
                CloseServiceHandle(service);
            }
        }
        finally
        {
            CloseServiceHandle(manager);
        }
    }

    private static HardwareState? Read()
    {
        if (!ThinkBook21LD.IsMatch()) return null;
        using var settings = Registry.LocalMachine.OpenSubKey(Slider);
        if (settings?.GetValue("Version") is not int version || version < 8192 ||
            settings.GetValue("ITS_FN_Capability") is not int capability || (capability & 0x10) == 0)
            throw new InvalidOperationException("未检测到兼容的 Lenovo ITS，请检查联想电源管理组件。");
        if (settings.GetValue("ITS_CurrentSettingV") is not int mode || mode is not (0 or 1 or 3 or 4))
            throw new InvalidDataException("联想服务未返回可识别的性能档位。");
        if (!GetSystemPowerStatus(out var power)) throw new Win32Exception();
        List<HardwareOption> choices = [new(1, "节能"), new(0, "智能"), new(3, "性能")];
        // 极客模式需要原装大功率适配器：EC 报告 USB-C PD（2）或不支持的充电器（1/3）时不给该档位。
        // EnergyDrv 读不到时保留原来的“接电源即可用”，避免驱动暂时异常导致档位消失。
        if (power.AcLine == 1 && (EnergyDrvIO.AdapterKind() ?? 0) == 0) choices.Add(new(4, "极客"));
        return new HardwareState(mode, choices);
    }

    public Task<HardwareState?> ReadAsync() => Task.Run(Read);

    public Task SetAsync(int value) => Task.Run(async () =>
    {
        var state = Read();
        if (state == null || !state.Choices.Any(option => option.Value == value))
            throw new InvalidOperationException("当前机型或供电条件不支持该档位。");
        if (value == state.Current) return;
        SendControl(value switch
        {
            0 => 163, 1 => 164, 3 => 165, 4 => 172,
            _ => throw new InvalidOperationException("未知的联想性能档位。")
        });
        await Task.Delay(1000);
    });
}

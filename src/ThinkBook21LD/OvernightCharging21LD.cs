using HyperFluent.Hardware;
using Microsoft.Win32.SafeHandles;

namespace HyperFluent.ThinkBook;

/// <summary>
/// 联想 EnergyDrv 的隔夜充电（夜间缓慢充电）开关。
/// 0x83102150 指令 0x11 读取：bit0 为有效位，bit4 表示已开启；
/// 写入 0x12 关闭，0x80000012 开启。
/// </summary>
public sealed class OvernightCharging21LD : IHardwarePlugin
{
    public string Name => "隔夜充电";
    public string Provider => "ThinkBook 14 G6+ IMH (21LD) · Lenovo EnergyDrv";
    public bool ShowInOverview => false;

    private static readonly HardwareOption[] Options = [new(0, "关闭"), new(1, "开启")];

    private static bool Read(SafeFileHandle device)
    {
        var state = EnergyDrvIO.Call(device, EnergyDrvIO.NightCharge, 0x11);
        if ((state & 1) == 0)
            throw new InvalidOperationException("本机 EnergyDrv 未报告隔夜充电能力。");
        return (state & 0x10) != 0;
    }

    public Task<HardwareState?> ReadAsync() => Task.Run<HardwareState?>(() =>
    {
        if (!ThinkBook21LD.IsMatch()) return null;
        return EnergyDrvIO.WithDevice(device => new HardwareState(Read(device) ? 1 : 0, Options));
    });

    public Task SetAsync(int value) => Task.Run(() =>
    {
        if (!ThinkBook21LD.IsMatch() || value is not (0 or 1))
            throw new InvalidOperationException("当前机型不支持隔夜充电。");

        EnergyDrvIO.WithDevice(device =>
        {
            if (Read(device) == (value == 1)) return;
            EnergyDrvIO.Call(device, EnergyDrvIO.NightCharge, value == 1 ? 0x80000012u : 0x12u);
            for (var attempt = 0; attempt < 10; attempt++)
            {
                Thread.Sleep(50);
                if (Read(device) == (value == 1)) return;
            }
            throw new InvalidOperationException("指令已发送，但联想驱动回报的隔夜充电状态未变化。");
        });
    });
}

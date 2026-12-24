using HyperFluent.Hardware;
using Microsoft.Win32.SafeHandles;

namespace HyperFluent.ThinkBook;

/// <summary>
/// 联想 EnergyDrv 的 Fn 功能锁定（Fn+Esc）。状态来自 0x831020E8 指令 0x02：
/// bit 0x200 表示支持，bit 0x400 表示当前锁定；写入指令 14 开启、15 关闭。
/// </summary>
public sealed class FnLock21LD : IHardwarePlugin
{
    public string Name => "Fn 功能锁定";
    public string Provider => "ThinkBook 14 G6+ IMH (21LD) · Lenovo EnergyDrv";
    public bool ShowInOverview => false;

    private static readonly HardwareOption[] Options = [new(0, "关闭"), new(1, "开启")];

    private static bool Read(SafeFileHandle device)
    {
        var state = EnergyDrvIO.Call(device, EnergyDrvIO.Settings, 0x02);
        if ((state & 0x200) == 0)
            throw new InvalidOperationException("本机 EnergyDrv 未报告 Fn 功能锁定能力。");
        return (state & 0x400) != 0;
    }

    public Task<HardwareState?> ReadAsync() => Task.Run<HardwareState?>(() =>
    {
        if (!ThinkBook21LD.IsMatch()) return null;
        return EnergyDrvIO.WithDevice(device => new HardwareState(Read(device) ? 1 : 0, Options));
    });

    public Task SetAsync(int value) => Task.Run(() =>
    {
        if (!ThinkBook21LD.IsMatch() || value is not (0 or 1))
            throw new InvalidOperationException("当前机型不支持 Fn 功能锁定。");

        EnergyDrvIO.WithDevice(device =>
        {
            var current = Read(device);
            if (current == (value == 1)) return;
            EnergyDrvIO.Call(device, EnergyDrvIO.Settings, value == 1 ? 14u : 15u);
            for (var attempt = 0; attempt < 10; attempt++)
            {
                Thread.Sleep(50);
                if (Read(device) == (value == 1)) return;
            }
            throw new InvalidOperationException("指令已发送，但联想驱动回报的 Fn 功能锁定状态未变化。");
        });
    });
}

using HyperFluent.Hardware;
using Microsoft.Win32.SafeHandles;

namespace HyperFluent.ThinkBook;

/// <summary>
/// 联想 EnergyDrv 的保持 USB 供电设置。0x831020E8 指令 0x02 的返回值按字节翻转后：
/// bit31 为启用位，bit31=0 表示“关闭”；启用时 bit23 表示“始终供电”，否则为“睡眠时供电”。
/// 写入序列：关闭 0x0B,0x12；睡眠时 0x0A,0x12；始终 0x0A,0x13。
/// </summary>
public sealed class AlwaysOnUsb21LD : IHardwarePlugin
{
    public string Name => "保持 USB 供电";
    public string Provider => "ThinkBook 14 G6+ IMH (21LD) · Lenovo EnergyDrv";
    public bool ShowInOverview => false;

    private static readonly HardwareOption[] Modes =
    [
        new(0, "关闭"),
        new(1, "睡眠时供电"),
        new(2, "始终供电")
    ];

    private static int Read(SafeFileHandle device)
    {
        var state = EnergyDrvIO.Reverse(EnergyDrvIO.Call(device, EnergyDrvIO.Settings, 0x02));
        if ((state & 0x80000000) == 0) return 0;
        return (state & 0x00800000) != 0 ? 2 : 1;
    }

    public Task<HardwareState?> ReadAsync() => Task.Run<HardwareState?>(() =>
    {
        if (!ThinkBook21LD.IsMatch()) return null;
        return EnergyDrvIO.WithDevice(device => new HardwareState(Read(device), Modes));
    });

    public Task SetAsync(int value) => Task.Run(() =>
    {
        if (!ThinkBook21LD.IsMatch() || value is not (0 or 1 or 2))
            throw new InvalidOperationException("当前机型不支持所选 USB 供电模式。");

        EnergyDrvIO.WithDevice(device =>
        {
            if (Read(device) == value) return;
            foreach (var command in value switch
                     {
                         0 => new uint[] { 0x0B, 0x12 },
                         1 => [0x0A, 0x12],
                         2 => [0x0A, 0x13],
                         _ => throw new InvalidOperationException()
                     })
                EnergyDrvIO.Call(device, EnergyDrvIO.Settings, command);

            for (var attempt = 0; attempt < 10; attempt++)
            {
                Thread.Sleep(50);
                if (Read(device) == value) return;
            }
            throw new InvalidOperationException("指令已发送，但联想驱动回报的 USB 供电模式未变化。");
        });
    });
}

using HyperFluent.Hardware;
using Microsoft.Win32.SafeHandles;

namespace HyperFluent.ThinkBook;

/// <summary>
/// 通过联想 EnergyDrv 的 KBLC 接口读写四档键盘背光。
/// 0x01 读配置，状态指令低半字节为 0x02；写入为 0x03 | (档位 &lt;&lt; 16)。
/// 状态低三位：0x07 自动、0x03 低亮、0x05 高亮、0x01 关闭。
/// </summary>
public sealed class KeyboardBacklight21LD : IHardwarePlugin
{
    public string Name => "键盘背光";
    public string Provider => "ThinkBook 14 G6+ IMH (21LD) · Lenovo EnergyDrv";

    private static readonly HardwareOption[] Levels =
    [
        new(0, "关闭"),
        new(1, "低亮"),
        new(2, "高亮"),
        new(3, "自动")
    ];

    private static uint Config(SafeFileHandle device) =>
        EnergyDrvIO.Call(device, EnergyDrvIO.KeyboardBacklight, 0x01) & 0xFFFFFFFEu;

    private static int ReadLevel(SafeFileHandle device)
    {
        var config = Config(device);
        var status = EnergyDrvIO.Call(device, EnergyDrvIO.KeyboardBacklight,
            (config & 0x1FFF) << 3 | 0x02) & 0xFF;
        return (status & 0x07) switch
        {
            0x07 => 3,
            0x03 => 1,
            0x05 => 2,
            0x01 => 0,
            _ => throw new InvalidDataException($"联想驱动返回了未知的键盘背光状态 0x{status:X2}。")
        };
    }

    public Task<HardwareState?> ReadAsync() => Task.Run<HardwareState?>(() =>
    {
        if (!ThinkBook21LD.IsMatch()) return null;
        return EnergyDrvIO.WithDevice(device => new HardwareState(ReadLevel(device), Levels));
    });

    public Task SetAsync(int value) => Task.Run(() =>
    {
        if (!ThinkBook21LD.IsMatch() || !Levels.Any(level => level.Value == value))
            throw new InvalidOperationException("当前机型不支持所选键盘背光档位。");

        EnergyDrvIO.WithDevice(device =>
        {
            if (ReadLevel(device) == value) return;
            var payload = value switch { 0 => 0u, 1 => 1u, 2 => 2u, 3 => 3u, _ => throw new InvalidOperationException() };
            var config = Config(device);
            EnergyDrvIO.Call(device, EnergyDrvIO.KeyboardBacklight,
                (config & 0x1FFF) << 3 | 0x03 | payload << 16);
            for (var attempt = 0; attempt < 20; attempt++)
            {
                Thread.Sleep(50);
                if (ReadLevel(device) == value) return;
            }
            throw new InvalidOperationException("指令已发送，但联想驱动回报的键盘背光档位未变化。");
        });
    });
}

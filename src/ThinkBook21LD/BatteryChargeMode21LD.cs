using HyperFluent.Hardware;
using Microsoft.Win32.SafeHandles;

namespace HyperFluent.ThinkBook;

/// <summary>
/// 通过联想 EnergyDrv 驱动读写电池充电模式，协议与 BatteryModeSwitch 一致。
/// IOCTL 0x831020F8：发 0xFF 读状态（字节序翻转后 bit17=正在充电、bit26=快充、bit29=养护）。
/// 2026-12 本机（21LD）实测三种模式均可切换；驱动缺失时 ReadAsync 会明确报告不可用。
/// </summary>
public sealed class BatteryChargeMode21LD : IHardwarePlugin
{
    public string Name => "电池充电模式";
    public string Provider => "ThinkBook 14 G6+ IMH (21LD) · Lenovo EnergyDrv";

    private const uint IoctlBatteryChargeMode = 0x831020F8;
    private static readonly HardwareOption[] Modes =
    [
        new(0, "养护模式"),
        new(1, "常规模式"),
        new(2, "智能快充")
    ];
    private static readonly object Gate = new();

    private static uint Command(SafeFileHandle device, uint input) =>
        // 写指令的返回长度可能为 0，原版 BatteryModeSwitch 同样不校验该字段。
        EnergyDrvIO.Call(device, IoctlBatteryChargeMode, input);

    private static uint Reverse(uint value) =>
        value >> 24 | (value >> 8 & 0xFF00) | (value << 8 & 0xFF0000) | value << 24;

    private static int? TryRead(SafeFileHandle device)
    {
        var state = Reverse(Command(device, 0xFF));
        if ((state & (1u << 17)) != 0)
            return (state & (1u << 26)) != 0 ? 2 : 1;
        if ((state & (1u << 29)) != 0)
            return 0;
        return null;
    }

    private static HardwareState? Read()
    {
        if (!ThinkBook21LD.IsMatch()) return null;
        lock (Gate)
        {
            using var device = EnergyDrvIO.Open();
            var current = TryRead(device) ?? throw new InvalidDataException(
                "联想 EnergyDrv 未返回可识别的充电模式（部分机型未接电源时不回报状态），请接通电源后重试。");
            return new HardwareState(current, Modes);
        }
    }

    private static void Apply(int target)
    {
        if (!ThinkBook21LD.IsMatch() || !Modes.Any(mode => mode.Value == target))
            throw new InvalidOperationException("当前机型不支持所选充电模式。");

        lock (Gate)
        {
            using var device = EnergyDrvIO.Open();
            var current = TryRead(device) ?? throw new InvalidOperationException(
                "无法读取当前充电模式，未发送切换指令。请接通电源后重试。");
            if (current == target) return;

            uint[] sequence = (current, target) switch
            {
                (2, 0) => [0x8, 0x3],
                (_, 0) => [0x3],
                (0, 1) => [0x5],
                (_, 1) => [0x8],
                (0, 2) => [0x5, 0x7],
                (_, 2) => [0x7],
                _ => throw new InvalidOperationException("未知的充电模式。")
            };
            foreach (var command in sequence)
                Command(device, command);

            for (var attempt = 0; attempt < 20; attempt++)
            {
                Thread.Sleep(50);
                if (TryRead(device) == target) return;
            }
            throw new InvalidOperationException("指令已发送，但联想驱动回报的充电模式未变化，请接通电源后重试。");
        }
    }

    public Task<HardwareState?> ReadAsync() => Task.Run<HardwareState?>(Read);

    public Task SetAsync(int value) => Task.Run(() => Apply(value));
}

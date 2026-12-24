using System.Management;
using System.Runtime.InteropServices;
using HyperFluent.Hardware;
using Microsoft.Win32;

namespace HyperFluent.ThinkBook;

/// <summary>
/// 通过联想热键 Ctrl+Win+F24 切换精密触摸板，状态从 Windows 精密触摸板注册表读取。
/// 能力由 LENOVO_UTILITY_DATA 的 GetIfSupportOrVersion(0x12) 判断，本机返回 0x18。
/// </summary>
public sealed class Touchpad21LD : IHardwarePlugin
{
    public string Name => "触摸板";
    public string Provider => "ThinkBook 14 G6+ IMH (21LD) · Lenovo 热键";
    public bool ShowInOverview => false;

    private const string StatusPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\PrecisionTouchPad\Status";
    private const uint PrecisionTouchpadDataType = 0x12;
    private const uint PrecisionTouchpadMinimumVersion = 0x18;

    private static readonly HardwareOption[] Modes = [new(0, "关闭"), new(1, "开启")];

    public Task<HardwareState?> ReadAsync() => Task.Run<HardwareState?>(() =>
    {
        if (!ThinkBook21LD.IsMatch() || !IsSupported()) return null;
        return new HardwareState(ReadEnabled() ? 1 : 0, Modes);
    });

    public Task SetAsync(int value) => Task.Run(() =>
    {
        if (!ThinkBook21LD.IsMatch() || value is not (0 or 1))
            throw new InvalidOperationException("当前机型不支持所选触摸板状态。");
        if (!IsSupported())
            throw new InvalidOperationException("本机未报告精密触摸板热键能力。");
        if ((ReadEnabled() ? 1 : 0) == value) return;

        SendCtrlWinF24();
        for (var attempt = 0; attempt < 20; attempt++)
        {
            Thread.Sleep(100);
            if ((ReadEnabled() ? 1 : 0) == value) return;
        }
        throw new InvalidOperationException("联想热键未确认触摸板状态变更。");
    });

    private static bool ReadEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(StatusPath);
        return key?.GetValue("Enabled") is { } value && Convert.ToInt32(value) != 0;
    }

    private static bool IsSupported()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\WMI", "SELECT * FROM LENOVO_UTILITY_DATA");
            foreach (ManagementObject instance in searcher.Get())
            {
                using (instance)
                {
                    if (instance.Properties["Active"] is not null && !Convert.ToBoolean(instance["Active"]))
                        continue;
                    using var input = instance.GetMethodParameters("GetIfSupportOrVersion");
                    input["datatype"] = PrecisionTouchpadDataType;
                    using var output = instance.InvokeMethod("GetIfSupportOrVersion", input, null);
                    return output?["Data"] is { } data && Convert.ToUInt32(data) >= PrecisionTouchpadMinimumVersion;
                }
            }
        }
        catch (ManagementException)
        {
        }
        return false;
    }

    private static void SendCtrlWinF24()
    {
        var inputs = new[]
        {
            Key(0x11, false), Key(0x5B, false), Key(0x87, false),
            Key(0x87, true), Key(0x5B, true), Key(0x11, true)
        };
        var sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>());
        if (sent != inputs.Length)
            throw new InvalidOperationException("无法向系统发送触摸板切换热键。");
    }

    private static Input Key(ushort key, bool keyUp) => new()
    {
        Type = 1,
        Data = new InputUnion
        {
            Keyboard = new KeyboardInput
            {
                VirtualKey = key,
                Flags = keyUp ? 0x0002u : 0u
            }
        }
    };

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        public ushort VirtualKey;
        public ushort ScanCode;
        public uint Flags;
        public uint Time;
        public UIntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int X;
        public int Y;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public UIntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HardwareInput
    {
        public uint Message;
        public ushort ParameterLow;
        public ushort ParameterHigh;
        public uint ExtraInfo;
    }

    [StructLayout(LayoutKind.Explicit, Size = 32)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MouseInput Mouse;
        [FieldOffset(0)] public KeyboardInput Keyboard;
        [FieldOffset(0)] public HardwareInput Hardware;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public InputUnion Data;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint inputCount, [In] Input[] inputs, int inputSize);
}

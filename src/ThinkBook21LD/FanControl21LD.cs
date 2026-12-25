using System.Management;
using System.Runtime.InteropServices;
using HyperFluent.Hardware;

namespace HyperFluent.ThinkBook;

/// <summary>
/// 2026-12-25 起从项目排除：21LD 的 EC 把风扇目标 0 当作停转，写入后不会交回自动控制，
/// 实测 CPU 温度升到 100°C。保留源码仅供研究，不要在 21LD 上编译或部署。
/// 原说明：通过 root\WMI:LENOVO_OTHER_METHOD 控制风扇，CPU 温度也来自同一接口，GPU 温度来自 NVML。
///   0x04030001 风扇 1（CPU）：读 = 当前转速，写 = 目标转速（0 = 交还 EC）
///   0x04030002 风扇 2（GPU）：同上
///   0x04020000 风扇全速位
///   0x05040000 CPU 温度
/// EC 看门狗会在数秒内把手动设置还原，因此后台每 3 秒重发一次；退出插件/进程后自动回到 BIOS 控制。
/// 需要 HyperFluent 以管理员身份运行。
/// </summary>
public sealed class FanControl21LD : IHardwarePlugin
{
    public string Name => _sensorText is { Length: > 0 } sensors ? $"风扇控制 · {sensors}" : "风扇控制";
    public string Provider => "ThinkBook 14 G6+ IMH (21LD) · Lenovo WMI + NVML";

    private const int FeatureFan1 = 0x04030001;
    private const int FeatureFan2 = 0x04030002;
    private const int FeatureBoost = 0x04020000;
    private const int FeatureCpuTemp = 0x05040000;

    private const int FanMin = 2000;
    private const int FanMax = 7500;
    private const int ReassertMs = 3000;
    private const int RampUp = 300;
    private const int RampDown = 200;
    private const int CrossFeed = 400;
    private const int SafetyHighRpm = 5400;

    private static readonly HardwareOption[] Modes =
    [
        new(0, "BIOS 自动"),
        new(1, "安静"),
        new(2, "均衡"),
        new(3, "强冷"),
        new(4, "全速")
    ];

    private static readonly Curve Quiet = new([45, 55, 65, 75, 85], [2100, 2500, 3200, 4000, 4800]);
    private static readonly Curve Balanced = new([45, 55, 65, 75, 85], [2200, 2800, 3600, 4500, 5400]);
    private static readonly Curve Strong = new([40, 50, 60, 68, 76], [3400, 4400, 5500, 6600, 7500]);

    private readonly object _gate = new();
    private readonly Queue<int> _cpuWindow = new();
    private readonly Queue<int> _gpuWindow = new();
    private volatile string? _sensorText;
    private int _selected;
    private bool _running;
    private Thread? _worker;
    private int _fan1Now = -1;
    private int _fan2Now = -1;
    private int _lastFan1 = -1;
    private int _lastFan2 = -1;
    private long _lastWrite;
    private bool _boostOn;
    private int _safety;
    private int _highHold;
    private int _critHold;
    private int _sensorMisses;
    private double? _cpuCurve;
    private double? _gpuCurve;

    public Task<HardwareState?> ReadAsync() => Task.Run<HardwareState?>(() =>
    {
        if (!ThinkBook21LD.IsMatch()) return null;

        int? cpu, gpu, rpm1, rpm2;
        using (var device = LenovoWmi.OpenInstance())
        {
            cpu = LenovoWmi.GetFeature(device, FeatureCpuTemp);
            rpm1 = LenovoWmi.TryGetFeature(device, FeatureFan1);
            rpm2 = LenovoWmi.TryGetFeature(device, FeatureFan2);
        }
        gpu = NvmlGpu.ReadTemperature();

        if (cpu is not (>= 5 and <= 120))
            throw new InvalidDataException("联想 WMI 未返回有效的 CPU 温度。");

        lock (_gate)
        {
            if (_selected != 0 && !_running) _selected = 0;
            UpdateSensorText(cpu, gpu, rpm1, rpm2);
            return new HardwareState(_selected, Modes);
        }
    });

    public Task SetAsync(int value) => Task.Run(() =>
    {
        if (!ThinkBook21LD.IsMatch() || value < 0 || value >= Modes.Length)
            throw new InvalidOperationException("当前机型不支持所选风扇模式。");

        if (value == 0)
        {
            Thread? worker;
            lock (_gate)
            {
                _running = false;
                worker = _worker;
                try
                {
                    using var device = LenovoWmi.OpenInstance();
                    LenovoWmi.ResetToAuto(device);
                }
                finally
                {
                    ResetLocked();
                }
            }
            worker?.Join(2000);
            return;
        }

        lock (_gate)
        {
            var restart = !_running;
            _selected = value;
            _sensorMisses = 0;
            _fan1Now = _fan2Now = -1;
            _lastFan1 = _lastFan2 = -1;
            _lastWrite = 0;
            if (restart)
            {
                _cpuWindow.Clear();
                _gpuWindow.Clear();
                _cpuCurve = _gpuCurve = null;
            }

            try
            {
                using var device = LenovoWmi.OpenInstance();
                var cpu = LenovoWmi.GetFeature(device, FeatureCpuTemp);
                var gpu = NvmlGpu.ReadTemperature();
                var rpm1 = LenovoWmi.TryGetFeature(device, FeatureFan1);
                var rpm2 = LenovoWmi.TryGetFeature(device, FeatureFan2);
                UpdateSensorText(cpu, gpu, rpm1, rpm2);
                if (cpu is not { } temperature || temperature is < 5 or > 120)
                    throw new InvalidDataException("联想 WMI 未返回有效的 CPU 温度。");
                if (restart)
                {
                    _boostOn = false;
                    if (value != 4) LenovoWmi.SetFeature(device, FeatureBoost, 0);
                }
                ApplyLocked(device, temperature, gpu, rpm1, rpm2);
            }
            catch
            {
                _selected = 0;
                try
                {
                    using var device = LenovoWmi.OpenInstance();
                    LenovoWmi.ResetToAuto(device);
                }
                catch { }
                ResetLocked();
                throw;
            }

            if (_running) return;
            _running = true;
            _worker = new Thread(WorkerLoop) { IsBackground = true, Name = "FanControl21LD" };
            _worker.Start();
        }
    });

    private void WorkerLoop()
    {
        ManagementObject? device = null;
        try
        {
            device = LenovoWmi.OpenInstance();
            while (true)
            {
                lock (_gate)
                {
                    if (!_running || _selected == 0) return;

                    var cpu = LenovoWmi.GetFeature(device, FeatureCpuTemp);
                    var gpu = NvmlGpu.ReadTemperature();
                    var rpm1 = LenovoWmi.TryGetFeature(device, FeatureFan1);
                    var rpm2 = LenovoWmi.TryGetFeature(device, FeatureFan2);
                    UpdateSensorText(cpu, gpu, rpm1, rpm2);

                    if (cpu is not { } temperature || temperature is < 5 or > 120)
                    {
                        if (++_sensorMisses >= 3)
                            throw new InvalidDataException("连续读不到 CPU 温度，已交还 BIOS 控制。");
                    }
                    else
                    {
                        _sensorMisses = 0;
                        ApplyLocked(device, temperature, gpu, rpm1, rpm2);
                    }
                }
                Thread.Sleep(1000);
            }
        }
        catch
        {
            try
            {
                if (device != null) LenovoWmi.ResetToAuto(device);
                else using (var fallback = LenovoWmi.OpenInstance()) LenovoWmi.ResetToAuto(fallback);
            }
            catch { }
            lock (_gate) ResetLocked();
        }
        finally
        {
            device?.Dispose();
        }
    }

    private void ApplyLocked(ManagementObject device, int cpu, int? gpu, int? rpm1, int? rpm2)
    {
        _cpuCurve = Smooth(_cpuCurve, _cpuWindow, cpu);
        if (gpu is { } gpuValue) _gpuCurve = Smooth(_gpuCurve, _gpuWindow, gpuValue);
        var gpuTemp = _gpuCurve ?? _cpuCurve ?? cpu;
        UpdateSafety(cpu, gpu, _cpuCurve ?? cpu, gpuTemp);

        int fan1Target, fan2Target;
        if (_safety == 2 || _selected == 4)
        {
            fan1Target = fan2Target = FanMax;
        }
        else
        {
            var curve = CurveFor(_selected);
            var cpuRpm = curve.Evaluate(_cpuCurve ?? cpu);
            var gpuRpm = curve.Evaluate(gpuTemp);
            fan1Target = Math.Max(cpuRpm, gpuRpm - CrossFeed);
            fan2Target = Math.Max(gpuRpm, cpuRpm - CrossFeed);
            if (_safety == 1)
            {
                fan1Target = Math.Max(fan1Target, SafetyHighRpm);
                fan2Target = Math.Max(fan2Target, SafetyHighRpm);
            }
        }

        fan1Target = Snap(fan1Target);
        fan2Target = Snap(fan2Target);

        var jump = _safety >= 1 || _selected == 4;
        _fan1Now = Ramp(_fan1Now, fan1Target, rpm1, jump);
        _fan2Now = Ramp(_fan2Now, fan2Target, rpm2, jump);

        var boost = _selected == 4 || _safety == 2;
        var boostChanged = boost != _boostOn;
        var now = Environment.TickCount64;
        var changed = _fan1Now != _lastFan1 || _fan2Now != _lastFan2;
        if (!changed && !boostChanged && now - _lastWrite < ReassertMs) return;

        if (boostChanged)
        {
            LenovoWmi.SetFeature(device, FeatureBoost, boost ? 1 : 0);
            _boostOn = boost;
        }
        LenovoWmi.SetFeature(device, FeatureFan1, _fan1Now);
        LenovoWmi.SetFeature(device, FeatureFan2, _fan2Now);
        _lastFan1 = _fan1Now;
        _lastFan2 = _fan2Now;
        _lastWrite = now;
    }

    private void UpdateSafety(int cpu, int? gpu, double cpuCurve, double gpuCurve)
    {
        if (gpu is >= 88 || cpu >= 97) _critHold = 2;
        else if (gpu is >= 84 || cpu >= 92) _critHold = Math.Min(_critHold + 1, 2);
        else _critHold = Math.Max(0, _critHold - 1);

        if (gpu is >= 80 || cpu >= 87) _highHold = Math.Min(_highHold + 1, 3);
        else _highHold = Math.Max(0, _highHold - 1);

        if (_critHold >= 2) _safety = 2;
        else if (_highHold >= 3 && _safety < 2) _safety = 1;
        else if (_safety > 0 && cpuCurve <= 79 && gpuCurve <= 74 && cpu <= 80 && gpu is not > 75)
        {
            _safety = 0;
            _highHold = _critHold = 0;
        }
    }

    private void ResetLocked()
    {
        _running = false;
        _worker = null;
        _selected = 0;
        _fan1Now = _fan2Now = -1;
        _lastFan1 = _lastFan2 = -1;
        _lastWrite = 0;
        _boostOn = false;
        _safety = 0;
        _highHold = _critHold = 0;
        _sensorMisses = 0;
        _cpuWindow.Clear();
        _gpuWindow.Clear();
        _cpuCurve = _gpuCurve = null;
    }

    private void UpdateSensorText(int? cpu, int? gpu, int? rpm1, int? rpm2) =>
        _sensorText = $"CPU {Show(cpu, "°C")}/{Show(rpm1)} RPM · GPU {Show(gpu, "°C")}/{Show(rpm2)} RPM";

    private static string Show(int? value, string suffix = "") => value is { } number ? $"{number}{suffix}" : "--";

    private static double Smooth(double? previous, Queue<int> window, int sample)
    {
        window.Enqueue(sample);
        while (window.Count > 3) window.Dequeue();
        double average = 0;
        foreach (var value in window) average += value;
        average /= window.Count;
        if (previous is not { } last) return average;
        return average > last ? average : Math.Max(average, last - 4);
    }

    private static int Ramp(int current, int target, int? measured, bool jump)
    {
        if (jump) return target;
        if (current < 0)
            return measured is { } rpm && rpm >= 1500 ? Snap(Math.Clamp(rpm, FanMin, FanMax)) : target;
        if (target > current) return Snap(Math.Min(target, current + RampUp));
        if (target < current) return Snap(Math.Max(target, current - RampDown));
        return current;
    }

    private static int Snap(int rpm) => Math.Clamp(rpm / 100 * 100, FanMin, FanMax);

    private static Curve CurveFor(int mode) => mode switch
    {
        1 => Quiet,
        2 => Balanced,
        3 => Strong,
        _ => Balanced
    };

    private sealed record Curve(int[] Temps, int[] Rpms)
    {
        public int Evaluate(double temperature)
        {
            if (temperature <= Temps[0]) return Rpms[0];
            if (temperature >= Temps[^1]) return Rpms[^1];

            for (var index = 0; index < Temps.Length - 1; index++)
            {
                if (temperature > Temps[index + 1]) continue;
                var span = Temps[index + 1] - Temps[index];
                var ratio = (temperature - Temps[index]) / span;
                return (int)Math.Round(Rpms[index] + (Rpms[index + 1] - Rpms[index]) * ratio);
            }
            return Rpms[^1];
        }
    }

    private static class NvmlGpu
    {
        private static readonly object Gate = new();
        private static bool _tried;
        private static bool _ready;
        private static IntPtr _device;

        public static int? ReadTemperature()
        {
            lock (Gate)
            {
                if (!_tried)
                {
                    _tried = true;
                    try
                    {
                        var result = nvmlInit_v2();
                        if ((result == 0 || result == 5) && nvmlDeviceGetCount_v2(out var count) == 0 && count > 0 &&
                            nvmlDeviceGetHandleByIndex_v2(0, out var device) == 0)
                        {
                            _device = device;
                            _ready = true;
                        }
                    }
                    catch (DllNotFoundException) { }
                    catch (EntryPointNotFoundException) { }
                    catch (BadImageFormatException) { }
                }

                if (!_ready) return null;
                try
                {
                    return nvmlDeviceGetTemperature(_device, 0, out var temperature) == 0 &&
                           temperature is >= 1 and <= 150
                        ? (int)temperature
                        : null;
                }
                catch (Exception)
                {
                    return null;
                }
            }
        }

        [DllImport("nvml.dll", EntryPoint = "nvmlInit_v2")]
        private static extern int nvmlInit_v2();

        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetCount_v2")]
        private static extern int nvmlDeviceGetCount_v2(out uint count);

        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetHandleByIndex_v2")]
        private static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);

        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetTemperature")]
        private static extern int nvmlDeviceGetTemperature(IntPtr device, int sensor, out uint temperature);
    }

    private static class LenovoWmi
    {
        public static ManagementObject OpenInstance()
        {
            try
            {
                using var searcher = new ManagementObjectSearcher(@"root\WMI", "SELECT * FROM LENOVO_OTHER_METHOD");
                using var results = searcher.Get();
                foreach (ManagementObject instance in results)
                    return instance;
                throw new InvalidOperationException("未找到联想风扇 WMI 实例（LENOVO_OTHER_METHOD）。");
            }
            catch (ManagementException error)
            {
                throw Translate(error);
            }
        }

        public static int? GetFeature(ManagementObject device, int feature)
        {
            try
            {
                using var input = device.GetMethodParameters("GetFeatureValue")
                    ?? throw new InvalidOperationException("联想风扇 WMI 不支持 GetFeatureValue。");
                input["IDs"] = feature;
                using var output = device.InvokeMethod("GetFeatureValue", input, null);
                var value = output?["Value"];
                return value is null ? null : Convert.ToInt32(value);
            }
            catch (ManagementException error)
            {
                throw Translate(error);
            }
        }

        public static int? TryGetFeature(ManagementObject device, int feature)
        {
            try
            {
                return GetFeature(device, feature);
            }
            catch (InvalidOperationException)
            {
                return null;
            }
        }

        public static void SetFeature(ManagementObject device, int feature, int value)
        {
            try
            {
                using var input = device.GetMethodParameters("SetFeatureValue")
                    ?? throw new InvalidOperationException("联想风扇 WMI 不支持 SetFeatureValue。");
                input["IDs"] = feature;
                input["value"] = value;
                device.InvokeMethod("SetFeatureValue", input, null)?.Dispose();
            }
            catch (ManagementException error)
            {
                throw Translate(error);
            }
        }

        public static void ResetToAuto(ManagementObject device)
        {
            SetFeature(device, FeatureBoost, 0);
            SetFeature(device, FeatureFan1, 0);
            SetFeature(device, FeatureFan2, 0);
        }

        private static Exception Translate(ManagementException error)
        {
            if (error.ErrorCode == ManagementStatus.AccessDenied ||
                error.HResult == unchecked((int)0x80041003) ||
                error.InnerException is UnauthorizedAccessException)
                return new InvalidOperationException(
                    "联想风扇 WMI 拒绝访问，请以管理员身份运行 HyperFluent 后重试。", error);

            if (error.ErrorCode is ManagementStatus.InvalidClass or ManagementStatus.InvalidNamespace
                or ManagementStatus.NotFound)
                return new InvalidOperationException(
                    "本机未提供联想风扇 WMI 接口（LENOVO_OTHER_METHOD），无法控制风扇。", error);

            return new InvalidOperationException($"联想风扇 WMI 调用失败（{error.ErrorCode}）：{error.Message}", error);
        }
    }
}

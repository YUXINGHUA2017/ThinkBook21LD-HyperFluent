using System.Text;
using HyperFluent.Hardware;
using HyperFluent.ThinkBook;

Console.OutputEncoding = Encoding.UTF8;

var tests = new (IHardwarePlugin Plugin, int Target)[]
{
    (new ThinkBookModes21LD(), 0),
    (new BatteryChargeMode21LD(), 1),
    (new KeyboardBacklight21LD(), 1),
    (new FnLock21LD(), 1),
    (new AlwaysOnUsb21LD(), 1),
    (new OvernightCharging21LD(), 0),
    (new FnCtrlSwap21LD(), 1),
    (new FlipToStart21LD(), 1),
    (new RefreshRate21LD(), 0),
    (new Resolution21LD(), 125830320),
    (new GpuMode21LD(), 0),
    (new Hdr21LD(), 0),
    (new Touchpad21LD(), 0),
    (new MicrophoneMute21LD(), 1),
    (new SpeakerMute21LD(), 1)
};

var failures = 0;
foreach (var (plugin, requested) in tests)
{
    Console.WriteLine($"\n== {plugin.Name} ==");
    try
    {
        var before = await plugin.ReadAsync();
        if (before is null)
        {
            Console.WriteLine("  ReadAsync => null");
            failures++;
            continue;
        }
        Console.WriteLine($"  初始 {before.Current} ({before.Label})");
        var target = requested;
        if (plugin is RefreshRate21LD && !before.Choices.Any(option => option.Value == 0))
        {
            Console.WriteLine("  动态刷新率不可用，改用最高固定刷新率");
            target = before.Choices[^1].Value;
        }
        if (before.Choices.Count == 2 && before.Current == target)
            target = before.Choices.First(option => option.Value != before.Current).Value;
        await plugin.SetAsync(target);
        var after = await plugin.ReadAsync();
        var actual = after?.Current;
        Console.WriteLine($"  设置 {target} -> 读回 {actual} ({(actual == target ? "OK" : "FAIL")})");
        if (actual != target) failures++;

        try
        {
            await plugin.SetAsync(before.Current);
        }
        finally
        {
            var restored = await plugin.ReadAsync();
            Console.WriteLine($"  恢复 {before.Current} -> 读回 {restored?.Current} ({(restored?.Current == before.Current ? "OK" : "FAIL")})");
            if (restored?.Current != before.Current) failures++;
        }
    }
    catch (Exception error)
    {
        Console.WriteLine($"  ERROR {error.GetType().Name}: {error.Message}");
        failures++;
    }
}

Console.WriteLine("\n== 只读诊断 ==");
foreach (var plugin in new IHardwarePlugin[] { new ThinkBookModes21LD(), new BatteryChargeMode21LD() })
{
    try
    {
        var state = await plugin.ReadAsync();
        Console.WriteLine($"  {plugin.Name}: {(state is null ? "null" : $"{state.Current} ({state.Label})，可选 {string.Join(" / ", state.Choices.Select(option => $"{option.Value}={option.Label}"))}")}");
    }
    catch (Exception error)
    {
        Console.WriteLine($"  {plugin.Name}: ERROR {error.Message}");
    }
}

Console.WriteLine($"\n失败项：{failures}");
return failures == 0 ? 0 : 1;

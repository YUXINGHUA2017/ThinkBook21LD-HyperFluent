using System.Text;
using HyperFluent.Hardware;
using HyperFluent.ThinkBook;

Console.OutputEncoding = Encoding.UTF8;

var tests = new (IHardwarePlugin Plugin, int Target)[]
{
    (new KeyboardBacklight21LD(), 1),
    (new FnLock21LD(), 1),
    (new AlwaysOnUsb21LD(), 1),
    (new OvernightCharging21LD(), 0),
    (new FnCtrlSwap21LD(), 1),
    (new RefreshRate21LD(), 120),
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
        var target = before.Choices.Count == 2 && before.Current == requested
            ? before.Choices.First(option => option.Value != before.Current).Value
            : requested;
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

Console.WriteLine($"\n失败项：{failures}");
return failures == 0 ? 0 : 1;

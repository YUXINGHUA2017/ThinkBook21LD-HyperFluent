using Microsoft.Win32;

namespace HyperFluent.ThinkBook;

/// <summary>ThinkBook 14 G6+ IMH（21LD）机型识别。</summary>
internal static class ThinkBook21LD
{
    public static bool IsMatch()
    {
        using var bios = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
        return bios?.GetValue("SystemManufacturer") is "LENOVO" && bios.GetValue("SystemProductName") is "21LD";
    }
}

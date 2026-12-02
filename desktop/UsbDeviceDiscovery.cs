using System.IO.Ports;
using System.Management;
using System.Text.RegularExpressions;

namespace HF811Collector.Desktop;

internal sealed record UsbDeviceCandidate(string Key, string Name, string Interface, string VidPid,
    string Status, string Binding, string? Mode)
{
    public bool CanBind => Mode is "hid" or "serial";
}
internal sealed record UsbDiscoverySnapshot(IReadOnlyList<UsbDeviceCandidate> Devices, IReadOnlyList<string> Errors);

internal static class UsbDeviceDiscovery
{
    private sealed record Pnp(string Id, string Name, string Class, string Status);
    private static readonly Regex VidPidPattern = new(@"VID_([0-9A-F]{4}).*?PID_([0-9A-F]{4})", RegexOptions.IgnoreCase);
    private static readonly Regex ComPattern = new(@"\((COM[1-9][0-9]*)\)", RegexOptions.IgnoreCase);
    internal static string VidPid(string path)
    {
        var m = VidPidPattern.Match(path);
        return m.Success ? m.Groups[1].Value.ToUpperInvariant() + ":" + m.Groups[2].Value.ToUpperInvariant() : "—";
    }

    internal static string RawPathToPnpId(string path)
    {
        // Raw Input interface paths use # separators and a trailing interface class GUID.
        if (path.StartsWith(@"\\?\")) path = path[4..];
        int suffix = path.LastIndexOf("#{", StringComparison.Ordinal);
        if (suffix >= 0) path = path[..suffix];
        return path.Replace('#', '\\');
    }

    internal static UsbDiscoverySnapshot Collect()
    {
        var result = new List<UsbDeviceCandidate>();
        var errors = new List<string>();
        var pnp = new List<Pnp>();
        try
        {
            using var search = new ManagementObjectSearcher("SELECT PNPDeviceID, Name, PNPClass, ConfigManagerErrorCode, Present FROM Win32_PnPEntity");
            search.Options.Timeout = TimeSpan.FromSeconds(12);
            using var items = search.Get();
            foreach (ManagementObject item in items)
            {
                using (item)
                {
                    if (item["Present"] is not true) continue;
                    string id = item["PNPDeviceID"]?.ToString() ?? "";
                    string cls = item["PNPClass"]?.ToString() ?? "";
                    if (!id.StartsWith(@"USB\", StringComparison.OrdinalIgnoreCase)
                        && !id.StartsWith(@"HID\", StringComparison.OrdinalIgnoreCase)
                        && cls is not ("Ports" or "Keyboard" or "HIDClass")) continue;
                    var code = item["ConfigManagerErrorCode"]?.ToString();
                    pnp.Add(new(id, item["Name"]?.ToString() ?? id, cls, code == "0" ? "OK" : code == null ? "未知" : "錯誤 " + code));
                }
            }
        }
        catch (Exception ex) { errors.Add("PnP: " + ex.Message); }

        try
        {
            foreach (var path in RawKeyboard.Devices().Values.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                string id = RawPathToPnpId(path);
                var match = pnp.FirstOrDefault(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase));
                result.Add(new("hid:" + path, match?.Name ?? "Raw Input 鍵盤", "HID Keyboard", VidPid(path),
                    match?.Status ?? "已列舉", path, "hid"));
            }
        }
        catch (Exception ex) { errors.Add("Raw Input: " + ex.Message); }

        try
        {
            foreach (var port in SerialPort.GetPortNames().Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var match = pnp.FirstOrDefault(x => string.Equals(ComPattern.Match(x.Name).Groups[1].Value, port, StringComparison.OrdinalIgnoreCase));
                result.Add(new("serial:" + port, match?.Name ?? port, "Serial / COM", VidPid(match?.Id ?? ""),
                    match?.Status ?? "已列舉", port, "serial"));
            }
        }
        catch (Exception ex) { errors.Add("COM: " + ex.Message); }

        // Non-keyboard HID, USB parent nodes, driver failures: diagnostic only.
        var boundIds = result.Where(x => x.Mode == "hid").Select(x => RawPathToPnpId(x.Binding)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var dev in pnp)
        {
            if (boundIds.Contains(dev.Id)) continue;
            var com = ComPattern.Match(dev.Name);
            if (com.Success && result.Any(x => x.Mode == "serial" && string.Equals(x.Binding, com.Groups[1].Value, StringComparison.OrdinalIgnoreCase))) continue;
            string type = dev.Class == "Keyboard" ? "鍵盤（非 Raw Input）" : dev.Class == "Ports" ? "Ports（無 COM）" :
                dev.Id.StartsWith(@"HID\", StringComparison.OrdinalIgnoreCase) || dev.Class == "HIDClass" ? "其他 HID（診斷）" : "USB / PnP（診斷）";
            result.Add(new("pnp:" + dev.Id, dev.Name, type, VidPid(dev.Id), dev.Status, dev.Id, null));
        }
        return new(result.GroupBy(x => x.Key, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToArray(), errors);
    }

    internal static void SelfTest()
    {
        const string path = @"\\?\HID#VID_046D&PID_C548&MI_00#8&1092A93D&0&0000#{884b96c3-56ef-11d1-bc8c-00a0c91405dd}";
        if (RawPathToPnpId(path) != @"HID\VID_046D&PID_C548&MI_00\8&1092A93D&0&0000" || VidPid(path) != "046D:C548")
            throw new Exception("USB path normalization failed");
        var diagnostic = new UsbDeviceCandidate("pnp:x", "USB", "Other HID", "—", "OK", "x", null);
        if (diagnostic.CanBind || !(diagnostic with { Mode = "serial" }).CanBind)
            throw new Exception("USB binding capability failed");
    }
}

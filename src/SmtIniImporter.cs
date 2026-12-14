using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HF811Collector;

public sealed record SmtIniImportResult(Settings Configuration, IReadOnlyList<string> Notes);

/// <summary>
/// A one-way, allowlisted hardware configuration import. Server URLs, passwords,
/// Socket.IO destinations and MES business rules are deliberately not imported.
/// </summary>
public static class SmtIniImporter
{
    public static SmtIniImportResult Read(string inputPath, string? collectorId = null)
    {
        var file = new FileInfo(inputPath);
        if (!file.Exists || file.Length > 65536)
            throw new InvalidDataException("請選擇 64 KiB 以內的 SMT_Com_Server.ini。");
        string text;
        try { text = File.ReadAllText(inputPath, new UTF8Encoding(false, true)); }
        catch (DecoderFallbackException) { throw new InvalidDataException("INI 請先另存為 UTF-8 編碼。"); }
        return Parse(text, collectorId);
    }

    public static SmtIniImportResult Parse(string text, string? collectorId = null)
    {
        if (text.Length > 65536) throw new InvalidDataException("INI 超過大小限制。");
        var serial = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string section = "";
        foreach (string raw in text.TrimStart('\uFEFF').Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line.StartsWith(';') || line.StartsWith('#')) continue;
            if (line.StartsWith('[') && line.EndsWith(']')) { section = line[1..^1].Trim(); continue; }
            if (!section.Equals("serial", StringComparison.OrdinalIgnoreCase)) continue;
            int separator = line.IndexOf('=');
            if (separator <= 0) throw new InvalidDataException("serial 區段需使用 key=value 格式。");
            string key = line[..separator].Trim();
            if (key.ToLowerInvariant() is not ("enabled" or "ports" or "baudrate" or "timeout" or "dedup_ms")) continue;
            if (!serial.TryAdd(key, line[(separator + 1)..].Trim()))
                throw new InvalidDataException("serial 區段含重複欄位。");
        }
        string Value(string name, string fallback) => serial.GetValueOrDefault(name, fallback);
        if (Value("enabled", "1").ToLowerInvariant() is not ("1" or "true" or "yes" or "on"))
            throw new InvalidDataException("舊設定未啟用 Serial；請先確認需要遷移的設備。");
        if (!int.TryParse(Value("baudrate", "115200"), NumberStyles.None, CultureInfo.InvariantCulture, out int baud) || baud is < 300 or > 3000000)
            throw new InvalidDataException("serial.baudrate 無效。");
        if (!int.TryParse(Value("dedup_ms", "1000"), NumberStyles.None, CultureInfo.InvariantCulture, out int dedup) || dedup is < 0 or > 600000)
            throw new InvalidDataException("serial.dedup_ms 無效。");
        if (!double.TryParse(Value("timeout", "0.1"), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double timeout)
            || !double.IsFinite(timeout) || timeout is <= 0 or > 600)
            throw new InvalidDataException("serial.timeout 無效。");
        string label = string.IsNullOrWhiteSpace(collectorId) ? "SMT-IMPORT-" + Guid.NewGuid().ToString("N")[..8] : collectorId.Trim();
        if (!ManagedProtocol.ValidId(label)) throw new ArgumentException("Collector ID 僅允許英數、點、底線與連字號，最多 96 字元。");
        var configuration = new Settings
        {
            CollectorId = label,
            DedupWindowMs = dedup,
            SyncEnabled = false,
            ServerUrl = "",
            Edge = new EdgeOptions { TestMode = true, PrimaryTcpEnabled = false, MqttEnabled = false, ManagedMqtt = false }
        };
        var notes = new List<string>
        {
            "產生獨立測試設定；HTTP 與 MQTT 均未啟用，既有設定不會被覆寫。",
            "上掃／下掃表示實體位置；PCB T/B 面、頭站／過站、工單與站點對應仍需在 SODA / MES 設定。",
            "只遷移 COM 參數；Socket.IO、NAS 網址、帳密及業務規則不會被複製。",
            "去重改為每台設備各自標記，重複與 NOREAD 仍保留；舊程式的跨設備丟棄行為不會沿用。",
            "Serial 使用 LF 分隔與 8N1；請用實機確認尾碼，再啟動正式採集。"
        };
        string ports = Value("ports", "");
        if (string.IsNullOrWhiteSpace(ports)) throw new InvalidDataException("serial.ports 未指定 COM 設備。");
        foreach (string entry in ports.Split(',', StringSplitOptions.TrimEntries))
        {
            string[] parts = entry.Split(':', 2, StringSplitOptions.TrimEntries);
            string port = parts[0].ToUpperInvariant();
            if (!Regex.IsMatch(port, @"\ACOM[1-9][0-9]{0,3}\z", RegexOptions.CultureInvariant))
                throw new InvalidDataException("serial.ports 需使用 COM3:上掃,COM4:下掃 格式。");
            string roleLabel = parts.Length == 2 ? parts[1].ToLowerInvariant() : "";
            string role = roleLabel switch
            {
                "上掃" or "上扫" or "top" or "upper" => "top",
                "下掃" or "下扫" or "bottom" or "lower" => "bottom",
                "" or "一般" or "manual" => "manual",
                _ => throw new InvalidDataException("COM 設備角色無法辨識；請明確使用上掃、下掃或一般。")
            };
            string suffix = role == "top" ? "UPPER" : role == "bottom" ? "LOWER" : "SCANNER";
            configuration.ScannerProfiles.Add(new ScannerProfile
            {
                DeviceId = $"SMT-{port}-{suffix}", Role = role, Transport = "serial", Host = port,
                BaudRate = baud, Framing = "lf", IdleGapMs = Math.Clamp((int)Math.Ceiling(timeout * 1000), 1, 600000)
            });
        }
        ScannerProfile.ValidateAll(configuration.ScannerProfiles, configuration.ApiPort);
        configuration.Edge.Validate(configuration);
        return new SmtIniImportResult(configuration, notes);
    }

    public static void WriteNew(SmtIniImportResult imported, string outputPath)
    {
        string target = Path.GetFullPath(outputPath);
        if (File.Exists(target) || Directory.Exists(target)) throw new IOException("輸出檔案已存在；請使用新的檔名。");
        string directory = Path.GetDirectoryName(target)!;
        Directory.CreateDirectory(directory);
        // The new profile cannot accidentally read or resend an existing scan database.
        imported.Configuration.DatabasePath = Path.Combine(directory, Path.GetFileNameWithoutExtension(target) + ".scans.sqlite3");
        if (File.Exists(imported.Configuration.DatabasePath) ||
            File.Exists(EdgeRuntime.DatabaseFor(imported.Configuration.DatabasePath, true)))
            throw new IOException("此檔名已有掃碼資料庫；請使用新的設定檔名以保持測試資料獨立。");
        string temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(imported.Configuration, new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
            File.Move(temporary, target, overwrite: false);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    public static int Command(string[] args)
    {
        string input = SimulatorRunner.Arg(args, "--input", "");
        string output = SimulatorRunner.Arg(args, "--output", "");
        if (string.IsNullOrWhiteSpace(input) || string.IsNullOrWhiteSpace(output))
            throw new ArgumentException("import-smt-ini requires --input SMT_Com_Server.ini --output NEW_CONFIG.json");
        var result = Read(input, SimulatorRunner.Arg(args, "--collector-id", ""));
        WriteNew(result, output);
        Console.WriteLine($"Imported {result.Configuration.ScannerProfiles.Count} COM profiles into a NEW test configuration: {Path.GetFullPath(output)}");
        foreach (var note in result.Notes) Console.WriteLine(note);
        return 0;
    }
}

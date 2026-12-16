using HF811Collector;

namespace HF811Collector.Desktop;

internal enum CollectorEnvironmentMode
{
    Legacy,
    Test,
    Production
}

// The saved Edge configuration is the only source of truth for both UI and runtime.
// A null Edge is an existing legacy installation, not an implicit test environment.
internal static class CollectorEnvironment
{
    public static CollectorEnvironmentMode Mode(EdgeOptions? edge) => edge is null
        ? CollectorEnvironmentMode.Legacy
        : edge.TestMode ? CollectorEnvironmentMode.Test : CollectorEnvironmentMode.Production;

    public static string Label(CollectorEnvironmentMode mode) => mode switch
    {
        CollectorEnvironmentMode.Test => "測試模式",
        CollectorEnvironmentMode.Production => "正式模式",
        _ => "既有模式（未選定）"
    };

    public static bool RequiresEnrollment(CollectorOptions original, CollectorEnvironmentMode target) =>
        Mode(original.Edge) != target && original.Edge is { ManagedMqtt: true } edge &&
        (edge.MqttEnabled || !string.IsNullOrWhiteSpace(edge.MqttUsername));

    public static bool RequiresMqttSetup(CollectorOptions original, CollectorEnvironmentMode target) =>
        Mode(original.Edge) != target && !RequiresEnrollment(original, target) &&
        original.Edge is { } edge && (edge.MqttEnabled || !string.IsNullOrWhiteSpace(edge.MqttUsername));

    public static void ValidateTargetDevices(CollectorOptions original, CollectorEnvironmentMode target)
    {
        if (!Enum.IsDefined(target)) throw new ArgumentException("請選擇測試模式或正式模式。");
        if (target == CollectorEnvironmentMode.Legacy && original.Edge is not null)
            throw new ArgumentException("既有模式僅保留尚未選定環境的舊設定，不能用來切回舊資料庫。");
        if (target != CollectorEnvironmentMode.Production) return;

        bool primary = original.ScannerProfiles.Count == 0 &&
            (original.Edge is null || original.Edge.PrimaryTcpEnabled) && EdgeOptions.IsLoopback(original.Host);
        bool profiles = original.ScannerProfiles.Any(p => p.Transport.StartsWith("tcp-", StringComparison.Ordinal) &&
            EdgeOptions.IsLoopback(p.Host));
        bool extras = original.Edge?.Devices.Any(d => d.Kind.StartsWith("tcp-", StringComparison.Ordinal) &&
            EdgeOptions.IsLoopback(d.Endpoint)) == true;
        if (primary || profiles || extras)
            throw new ArgumentException("正式模式不能使用本機 TCP 模擬設備。請先在設備設定將 127.0.0.1、localhost 等本機位址改為實際掃描器，再套用正式模式。");
    }

    public static CollectorOptions CreateDraft(CollectorOptions original, CollectorEnvironmentMode target,
        EdgeOptions? enrolledEdge = null)
    {
        ValidateTargetDevices(original, target);
        var draft = UnifiedDeviceModel.Clone(original);
        if (target == Mode(original.Edge))
        {
            draft.Validate();
            return draft;
        }

        bool test = target == CollectorEnvironmentMode.Test;
        if (RequiresEnrollment(original, target))
        {
            if (enrolledEdge is null)
                throw new InvalidOperationException("切換環境需要重新註冊 SODA 設備，請使用目標環境的註冊碼。");
            if (!enrolledEdge.IsManaged || enrolledEdge.TestMode != test)
                throw new InvalidOperationException("SODA 註冊碼的環境與所選模式不同；未套用設定。請取得正確環境的新註冊碼。");
            string? targetSecret = test ? enrolledEdge.MqttTestPasswordDpapi : enrolledEdge.MqttProductionPasswordDpapi;
            if (string.IsNullOrWhiteSpace(targetSecret))
                throw new InvalidOperationException("重新註冊尚未取得目標環境的加密設備密碼；未套用設定。");
            draft.Edge = UnifiedDeviceModel.Clone(enrolledEdge);
        }
        else
        {
            draft.Edge ??= new EdgeOptions();
            draft.Edge.TestMode = test;
            if (RequiresMqttSetup(original, target))
            {
                // A shared username must never be paired with the other environment's saved secret.
                // The previous environment's encrypted secret remains in the cloned configuration.
                draft.Edge.MqttEnabled = false;
                draft.Edge.MqttUsername = "";
                if (test) draft.Edge.MqttTestPasswordDpapi = "";
                else draft.Edge.MqttProductionPasswordDpapi = "";
            }
        }
        if (draft.Edge.TestMode || draft.Edge.MqttEnabled) draft.SyncEnabled = false;
        draft.Validate();
        return draft;
    }

    public static string DatabasePath(CollectorOptions cfg)
    {
        string path = cfg.ToCore().DatabasePath;
        return cfg.Edge is null ? Path.GetFullPath(path)
            : EdgeRuntime.DatabaseFor(path, cfg.Edge.TestMode, cfg.Edge.IsManaged);
    }

    public static CollectorOptions CreateOfflineTestDraft(CollectorOptions original, bool dual)
    {
        if (original.Edge?.TestMode != true)
            throw new InvalidOperationException("請先在設定頁套用測試模式，再準備離線測試。");
        var draft = UnifiedDeviceModel.Clone(original);
        draft.Edge = new EdgeOptions { TestMode = true };
        draft.SmtStationPage = "";
        draft.ScannerProfiles.Clear();
        if (dual)
        {
            draft.ScannerProfiles.Add(new ScannerProfile { DeviceId = "SIM-UPPER", Port = 55256, Role = "top" });
            draft.ScannerProfiles.Add(new ScannerProfile { DeviceId = "SIM-LOWER", Port = 55257, Role = "bottom" });
        }
        draft.Mode = "connect";
        draft.Host = "127.0.0.1";
        draft.Port = 55256;
        draft.Framing = "lf";
        draft.DeviceId = "SIMULATOR";
        draft.DatabasePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "HF811Collector", "data", "simulation-" + Guid.NewGuid().ToString("N") + ".sqlite3");
        draft.SyncEnabled = false;
        draft.CollectorId = "SIM-" + Guid.NewGuid().ToString("N");
        draft.Validate();
        return draft;
    }

    public static void SelfTest()
    {
        var legacy = new CollectorOptions
        {
            Host = "192.0.2.10", DatabasePath = "existing.sqlite3", SyncEnabled = true,
            ServerUrl = "http://127.0.0.1:18090/api/v1/collector/scans/batch",
            ScannerProfiles = new() { new() { DeviceId = "UPPER", Transport = "serial", Host = "COM3", Role = "top" } }
        };
        var untouched = CreateDraft(legacy, CollectorEnvironmentMode.Legacy);
        if (untouched.Edge is not null || !untouched.SyncEnabled || DatabasePath(untouched) != DatabasePath(legacy))
            throw new InvalidOperationException("Legacy environment was silently migrated");

        var test = CreateDraft(legacy, CollectorEnvironmentMode.Test);
        var production = CreateDraft(test, CollectorEnvironmentMode.Production);
        if (legacy.Edge is not null || !legacy.SyncEnabled || test.Edge?.TestMode != true || test.SyncEnabled ||
            production.Edge?.TestMode != false || production.DatabasePath != legacy.DatabasePath ||
            new[] { DatabasePath(legacy), DatabasePath(test), DatabasePath(production) }.Distinct().Count() != 3 ||
            ReferenceEquals(test.ScannerProfiles[0], legacy.ScannerProfiles[0]))
            throw new InvalidOperationException("Mode switch changed source settings or failed database isolation");

        try { CreateDraft(new CollectorOptions(), CollectorEnvironmentMode.Production); throw new InvalidOperationException("Production simulator accepted"); }
        catch (ArgumentException) { }

        var managed = UnifiedDeviceModel.Clone(test);
        managed.Edge!.MqttEnabled = managed.Edge.ManagedMqtt = true;
        managed.Edge.MqttHost = "broker.example.invalid";
        managed.Edge.MqttUsername = "edge-test-installation";
        managed.Edge.MqttTestPasswordDpapi = "encrypted-test-secret";
        try { CreateDraft(managed, CollectorEnvironmentMode.Production); throw new InvalidOperationException("Managed identity switched without enrollment"); }
        catch (InvalidOperationException ex) when (ex.Message.Contains("重新註冊")) { }

        var enrolled = UnifiedDeviceModel.Clone(managed.Edge);
        enrolled.TestMode = false;
        enrolled.MqttUsername = "edge-prod-installation";
        enrolled.MqttProductionPasswordDpapi = "encrypted-production-secret";
        var enrolledProduction = CreateDraft(managed, CollectorEnvironmentMode.Production, enrolled);
        if (!enrolledProduction.Edge!.IsManaged || enrolledProduction.Edge.TestMode || enrolledProduction.SyncEnabled ||
            managed.Edge.TestMode != true || managed.Edge.MqttUsername != "edge-test-installation" ||
            DatabasePath(managed) == DatabasePath(enrolledProduction) || ReferenceEquals(enrolledProduction.Edge, enrolled))
            throw new InvalidOperationException("Enrollment changed source identity or database isolation");
        try { CreateDraft(managed, CollectorEnvironmentMode.Production, managed.Edge); throw new InvalidOperationException("Wrong enrollment environment accepted"); }
        catch (InvalidOperationException ex) when (ex.Message.Contains("環境與所選模式不同")) { }

        managed.Edge.MqttEnabled = false;
        if (!RequiresEnrollment(managed, CollectorEnvironmentMode.Production))
            throw new InvalidOperationException("Disabled managed MQTT bypassed re-enrollment");

        var manual = UnifiedDeviceModel.Clone(test);
        manual.Edge!.MqttEnabled = true;
        manual.Edge.MqttHost = "broker.example.invalid";
        manual.Edge.MqttUsername = "manual-test";
        manual.Edge.MqttTestPasswordDpapi = "encrypted-test-secret";
        var manualProduction = CreateDraft(manual, CollectorEnvironmentMode.Production);
        if (manualProduction.Edge!.MqttEnabled || manualProduction.Edge.MqttUsername.Length != 0 ||
            manualProduction.Edge.MqttProductionPasswordDpapi != "" ||
            manualProduction.Edge.MqttTestPasswordDpapi != "encrypted-test-secret" || !manual.Edge.MqttEnabled)
            throw new InvalidOperationException("Manual MQTT credentials crossed environment boundary");

        var offline = CreateOfflineTestDraft(managed, true);
        if (offline.Edge?.TestMode != true || offline.Edge.MqttEnabled || offline.SyncEnabled ||
            offline.ScannerProfiles.Count != 2 || offline.ScannerProfiles[0].Role != "top" ||
            offline.ScannerProfiles[1].Role != "bottom" || offline.ScannerProfiles[0].DeviceId == offline.ScannerProfiles[1].DeviceId ||
            offline.DatabasePath == managed.DatabasePath || managed.ScannerProfiles.Count != 1)
            throw new InvalidOperationException("Offline test did not isolate its scanner profiles and database");
        try { CreateOfflineTestDraft(production, false); throw new InvalidOperationException("Production opened offline simulator"); }
        catch (InvalidOperationException ex) when (ex.Message.Contains("套用測試模式")) { }
    }
}

using System.Drawing;
using System.Windows.Forms;

namespace HF811Collector.Desktop;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        bool smokeTest = args.Any(x => string.Equals(x, "--selftest", StringComparison.OrdinalIgnoreCase));
        try
        {
            ApplicationConfiguration.Initialize();
            if (args is ["--smt-usb-preview", var scanner])
            {
                using var guard = new Mutex(false, "HF811Collector-Collector", out bool free);
                if (!free) throw new InvalidOperationException("請先停止收集，再啟動獨立 USB 網頁測試。");
                using var preview = new StationSessionDialog(UsbStation.Preview(ConfigFile.Load(), scanner), null, autoOpen: false);
                Application.Run(preview);
                return 0;
            }
            if (smokeTest)
            {
                string template = Path.Combine(AppContext.BaseDirectory, "config.default.json");
                if (!File.Exists(template)) throw new FileNotFoundException("Missing installer config template", template);
                var settings = System.Text.Json.JsonSerializer.Deserialize<CollectorOptions>(File.ReadAllText(template))
                    ?? throw new InvalidDataException("Invalid configuration template");
                settings.Validate();
                UpdateSelfTest.Run();
                DiscoverySelfTest.Run();
                DeploymentProfile.SelfTest();
                UnifiedDeviceModel.SelfTest();
                ScannerPairingDialog.SelfTest();
                HF811Collector.ScanStore.PairingAcceptanceSelfTest();
                SetupWizardDialog.SelfTest();
                Task.Run(SmtStationSelfTest.RunAsync).GetAwaiter().GetResult();
                MainForm.RunLayoutSelfTest();
                using var icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                if (icon is null) throw new InvalidOperationException("Desktop icon not embedded");
                return 0;
            }

            using var mutex = new Mutex(false, "HF811Collector-Desktop-GUI", out bool isFirst);
            if (!isFirst)
            {
                MessageBox.Show("HF811 Collector 已在系統匣執行。\n請點右下角圖示開啟主視窗。",
                    "HF811 Collector", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return 0;
            }

            bool background = args.Any(x => x is "--background" or "--minimized");
            using var main = new MainForm(background);
            Application.Run(main);
            mutex.Dispose();
            if (main.InstallAfterExit is { } release)
            {
                try { ReleaseUpdater.Launch(release, main.ReopenAfterInstall, main.ResumeBackgroundAfterInstall); }
                catch (Exception error)
                {
                    MessageBox.Show("未安裝更新，請重新開啟程式並重試。\n" + error.Message,
                        "軟體更新", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return 1;
                }
            }
            return 0;
        }
        catch (Exception ex)
        {
            if (smokeTest && Environment.GetEnvironmentVariable("HF811_LAYOUT_TEST_OUTPUT") is { Length: > 0 } output)
            {
                Directory.CreateDirectory(output);
                File.WriteAllText(Path.Combine(output, "selftest-error.txt"), ex.ToString());
            }
            if (!smokeTest)
                MessageBox.Show(ex.ToString(), "HF811 Collector 啟動失敗",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }
}

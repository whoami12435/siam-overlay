using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using ThaiWindowTranslator.Services;

namespace ThaiWindowTranslator;

public partial class App : System.Windows.Application
{
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateFile(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetStdHandle(int nStdHandle, IntPtr hHandle);

    public static void Log(string msg)
    {
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += (s, ex) =>
        {
            ex.Handled = true;
        };

        if ( e.Args.Any(a => string.Equals(a, "--self-test", StringComparison.OrdinalIgnoreCase)) )
        {
            StreamWriter? consoleWriter = null;
            try
            {
                NativeWin32.AttachConsole(NativeWin32.ATTACH_PARENT_PROCESS);
                IntPtr hConOut = CreateFile("CONOUT$", 0x40000000, 2, IntPtr.Zero, 3, 0, IntPtr.Zero);
                if ( hConOut != IntPtr.Zero && hConOut != new IntPtr(-1) )
                {
                    SetStdHandle(-11, hConOut);
                    var fs = new FileStream(new Microsoft.Win32.SafeHandles.SafeFileHandle(hConOut, true), FileAccess.Write);
                    consoleWriter = new StreamWriter(fs, Encoding.UTF8) { AutoFlush = true };
                    Console.SetOut(consoleWriter);
                    Console.SetError(consoleWriter);
                }
            }
            catch { }

            var sb = new StringBuilder();
            void Output(string line = "")
            {
                sb.AppendLine(line);
                if ( consoleWriter != null )
                {
                    try { consoleWriter.WriteLine(line); } catch { }
                }
                else
                {
                    try { Console.WriteLine(line); } catch { }
                }
            }

            Output("================================================================================");
            Output("  🧪 SIAMOVERLAY PRO: AUTONOMOUS QA TEST-DRIVEN BENCHMARK");
            Output("  Ground Truth Manga OCR + Spell Correction + Thai Localization + Garbage Filter");
            Output("================================================================================");
            Output();

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));

            try
            {
                var report = await SyntheticMangaBenchmark.RunBenchmarkAsync(cts.Token);

                Output("--- [PART 1: SYNTHETIC MANGA BALLOON OCR & SPELL CORRECTION] ---");
                foreach ( var c in report.Cases )
                {
                    string statusBadge = c.Passed ? "[ PASS ✓ ]" : "[ FAIL ✗ ]";
                    Output($"{statusBadge} {c.Name}");
                    Output($"   • GROUND TRUTH : \"{c.GroundTruth}\"");
                    Output($"   • RAW OCR      : \"{c.OcrRawText}\"");
                    Output($"   • CORRECTED    : \"{c.CorrectedText}\"");
                    Output($"   • TRANSLATION  : \"{c.ThaiTranslation}\"");
                    Output($"   • ACCURACY     : {c.AccuracyPercent:F1}% (Required: >= 95.0%)");
                    Output($"   • LATENCY      : {c.ElapsedMs} ms");
                    if ( !c.Passed )
                    {
                        Output($"   ⚠️ REASON      : {c.Message}");
                    }
                    Output();
                }

                Output("--- [PART 2: TELEMETRY & NOISE GARBAGE FILTER] ---");
                foreach ( var g in report.GarbageTests )
                {
                    string statusBadge = g.Passed ? "[ PASS ✓ ]" : "[ FAIL ✗ ]";
                    Output($"{statusBadge} Garbage Input: \"{g.Input}\" -> Filtered: {g.IsFiltered}");
                }
                Output();

                Output("--- [PART 3: THAI TYPOGRAPHY (ZWS) & STRICT NO-ENGLISH GUARD] ---");
                foreach ( var t in report.TypographyTests )
                {
                    string statusBadge = t.Passed ? "[ PASS ✓ ]" : "[ FAIL ✗ ]";
                    Output($"{statusBadge} {t.Name} -> {t.Detail}");
                }
                Output();

                if ( report.VisionTests.Count > 0 )
                {
                    Output("--- [PART 4: DIRECT IMAGE-TO-TRANSLATION VISION DETECTOR (REAL MANGA PAGES)] ---");
                    foreach ( var v in report.VisionTests )
                    {
                        string statusBadge = v.Passed ? "[ PASS ✓ ]" : "[ FAIL ✗ ]";
                        Output($"{statusBadge} {v.ImageName} -> Balloons: {v.BalloonsDetected}, Crops: {v.HasValidCrops}, Hashes: {v.HasValidHashes} ({v.ElapsedMs} ms)");
                        Output($"   • {v.Detail}");
                    }
                    Output();
                }

                Output("================================================================================");
                Output($"  BENCHMARK SUMMARY:");
                Output($"  • Total Cases Tested   : {report.Cases.Count + report.GarbageTests.Count + report.TypographyTests.Count + report.VisionTests.Count}");
                Output($"  • Average OCR Accuracy : {report.AverageAccuracy:F1}%");
                Output($"  • Total Execution Time : {report.TotalElapsedMs} ms");
                Output($"  • Overall Result       : {(report.AllPassed ? "🎉 ALL TESTS PASSED SUCCESSFULLY!" : "❌ SOME TESTS FAILED.")}");
                Output("================================================================================");

                string reportPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "selftest_report.txt");
                File.WriteAllText(reportPath, sb.ToString(), Encoding.UTF8);

                Environment.Exit(report.AllPassed ? 0 : 1);
            }
            catch ( Exception ex )
            {
                Output($"❌ Exception during self-test: {ex}");
                Environment.Exit(2);
            }
            return;
        }

        // Normal GUI launch (only when --self-test is NOT present)
        new MainWindow().Show();
        base.OnStartup(e);
    }
}

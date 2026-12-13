using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ThaiWindowTranslator.Services;

namespace ThaiWindowTranslator;

public partial class DemoGameWindow : Window
{
    private int _sceneIndex = 0;

    private readonly (string speaker, string dialogue, string itemTitle, string itemDesc, string questObj)[] _scenes =
    {
        (
            "Commander Lyra",
            "Listen carefully, traveler! The barrier protecting our fortress is weakening every hour. Take this enchanted crystal and activate the three ancient beacons before the enemy army arrives!",
            "Blade of the Fallen Star",
            "Forged from a meteorite that fell into the Northern Sea. This legendary greatsword deals bonus lightning damage against corrupted guardians and restores vitality upon victory.",
            "Speak with Commander Lyra at the eastern gate before nightfall to unlock the hidden passage."
        ),
        (
            "Archmage Valerius",
            "I never expected to see an outsider survive the Whispering Woods. If you seek the forbidden library, you must first prove your wisdom by solving the riddle of the Silver Moon.",
            "Amulet of Arcane Echoes",
            "A mystical pendant worn by the high mages of the old empire. Reduces mana consumption by twenty percent and grants immunity to silence curses.",
            "Collect three Moonstone Shards from the crystal caverns and return them to the Archmage."
        ),
        (
            "Shadow Merchant Kael",
            "Looking for rare supplies? Keep your voice down. The city guards are patrolling nearby, and these potions of invisibility do not come cheap for strangers.",
            "Elixir of Phantom Step",
            "Brewed from midnight lotus petals. Drinking this potion allows the user to walk through enemy detection zones completely unseen for thirty seconds.",
            "Purchase the secret map from Kael or find another route into the royal treasury."
        ),
        (
            "Dragon Knight Freya",
            "Stand back! The ancient wyvern has awakened from its slumber beneath the volcano. Ready your shield and strike when its wings are folded!",
            "Aegis of the Dragonheart",
            "An indestructible tower shield infused with dragon scales. Absorbs incoming fire breath and reflects a portion of the damage back to the attacker.",
            "Defeat the Crimson Wyvern at Mount Ignis and recover the stolen emblem."
        )
    };

    public DemoGameWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) =>
        {
            var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            var src = System.Windows.Interop.HwndSource.FromHwnd(hwnd);
            if ( src?.CompositionTarget != null )
            {
                src.CompositionTarget.RenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
            }
        };
    }

    private void TabMangaBtn_Click(object sender, RoutedEventArgs e)
    {
        MangaBenchView.Visibility = Visibility.Visible;
        RpgSceneView.Visibility = Visibility.Collapsed;

        TabMangaBtn.Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(37, 99, 235));
        TabMangaBtn.Foreground = System.Windows.Media.Brushes.White;

        TabRpgBtn.Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(30, 41, 59));
        TabRpgBtn.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(226, 232, 240));
    }

    private void TabRpgBtn_Click(object sender, RoutedEventArgs e)
    {
        MangaBenchView.Visibility = Visibility.Collapsed;
        RpgSceneView.Visibility = Visibility.Visible;

        TabRpgBtn.Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(37, 99, 235));
        TabRpgBtn.Foreground = System.Windows.Media.Brushes.White;

        TabMangaBtn.Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(30, 41, 59));
        TabMangaBtn.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(226, 232, 240));
    }

    private async void RunBenchBtn_Click(object sender, RoutedEventArgs e)
    {
        RunBenchBtn.IsEnabled = false;
        RunBenchBtn.Content = "⏳ กำลังทดสอบ OCR + Post-Correction...";

        try
        {
            var report = await SyntheticMangaBenchmark.RunBenchmarkAsync();

            OverallAccuracyText.Text = $"{report.AverageAccuracy:F1}%";
            TotalTimeText.Text = $"{report.TotalElapsedMs} ms";

            BenchmarkResultPanel.Children.Clear();
            foreach ( var c in report.Cases )
            {
                var card = new Border
                {
                    Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(30, 41, 59)),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(10),
                    Margin = new Thickness(0, 0, 0, 8)
                };

                var sp = new StackPanel();

                string badge = c.Passed ? "[ PASS ✓ ]" : "[ FAIL ✗ ]";
                var titleBlock = new TextBlock
                {
                    Text = $"{badge} {c.Name}",
                    Foreground = c.Passed ? new SolidColorBrush(System.Windows.Media.Color.FromRgb(16, 185, 129)) : new SolidColorBrush(System.Windows.Media.Color.FromRgb(239, 68, 68)),
                    FontWeight = FontWeights.Bold,
                    FontSize = 12
                };
                sp.Children.Add(titleBlock);

                var statsBlock = new TextBlock
                {
                    Text = $"Accuracy: {c.AccuracyPercent:F1}% • {c.ElapsedMs} ms",
                    Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(148, 163, 184)),
                    FontSize = 11,
                    Margin = new Thickness(0, 2, 0, 0)
                };
                sp.Children.Add(statsBlock);

                var transBlock = new TextBlock
                {
                    Text = $"แปล: {c.ThaiTranslation}",
                    Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(203, 213, 225)),
                    FontSize = 11.5,
                    Margin = new Thickness(0, 2, 0, 0)
                };
                sp.Children.Add(transBlock);

                card.Child = sp;
                BenchmarkResultPanel.Children.Add(card);
            }
        }
        catch ( Exception ex )
        {
            System.Windows.MessageBox.Show($"เกิดข้อผิดพลาดระหว่างทดสอบ: {ex.Message}", "Benchmark Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            RunBenchBtn.IsEnabled = true;
            RunBenchBtn.Content = "⚡ รันการทดสอบ OCR ทันที (Run Benchmark)";
        }
    }

    private void NextDialogueButton_Click(object sender, RoutedEventArgs e)
    {
        _sceneIndex = (_sceneIndex + 1) % _scenes.Length;
        var s = _scenes[_sceneIndex];
        SpeakerNameText.Text = s.speaker;
        DialogueBodyText.Text = s.dialogue;
        ItemTitleText.Text = s.itemTitle;
        ItemDescText.Text = s.itemDesc;
        QuestObjectiveText.Text = s.questObj;
    }
}

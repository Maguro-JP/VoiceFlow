using System.Speech.Recognition;
using System.Windows;
namespace VoiceFlow;
public partial class MainWindow : Window
{
    private SpeechRecognitionEngine? _recognizer;
    private string _transcript = "";
    public MainWindow() => InitializeComponent();

    private void MicButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_recognizer is not null) { _recognizer.RecognizeAsyncCancel(); StatusText.Text = "停止しています…"; return; }
            _recognizer = new SpeechRecognitionEngine(new System.Globalization.CultureInfo("ja-JP"));
            _recognizer.LoadGrammar(new DictationGrammar());
            _recognizer.SetInputToDefaultAudioDevice();
            _recognizer.SpeechRecognized += (_, args) => Dispatcher.Invoke(() => {
                if (args.Result.Confidence < 0.45) return;
                _transcript = args.Result.Text; TranscriptText.Text = _transcript; InsertButton.IsEnabled = true;
            });
            _recognizer.RecognizeCompleted += (_, _) => Dispatcher.Invoke(() => {
                StatusText.Text = "音声入力が終了しました"; _recognizer?.Dispose(); _recognizer = null;
            });
            StatusText.Text = "聞き取り中…"; _recognizer.RecognizeAsync(RecognizeMode.Multiple);
        }
        catch (Exception ex) { StatusText.Text = "音声認識を開始できません"; MessageBox.Show(ex.Message, "VoiceFlow", MessageBoxButton.OK, MessageBoxImage.Warning); _recognizer?.Dispose(); _recognizer = null; }
    }

    private void InsertButton_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_transcript)) return;
        Clipboard.SetText(_transcript); StatusText.Text = "文章をクリップボードにコピーしました";
    }
    protected override void OnClosed(EventArgs e) { _recognizer?.Dispose(); base.OnClosed(e); }
}

namespace VoiceFlow.Recognition;

/// <summary>Selects the preferred local engine, falling back to Windows Speech when no Whisper model is installed.</summary>
public static class VoiceFlowEngineFactory
{
    public static IVoiceRecognitionEngine CreateDefault()
    {
        var requested = Environment.GetEnvironmentVariable("VOICEFLOW_ENGINE");
        if (string.Equals(requested, "windows", StringComparison.OrdinalIgnoreCase))
            return new SystemSpeechRecognitionEngine();

        var whisper = new WhisperRecognitionEngine();
        if (whisper.IsAvailable)
            return whisper;

        if (string.Equals(requested, "whisper", StringComparison.OrdinalIgnoreCase))
            return whisper;

        return new SystemSpeechRecognitionEngine();
    }
}

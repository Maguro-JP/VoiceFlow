using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;

namespace VoiceFlow.Recognition;

/// <summary>Selects the preferred local engine, falling back to Windows Speech when Whisper cannot run.</summary>
public static class VoiceFlowEngineFactory
{
    public static IVoiceRecognitionEngine CreateDefault()
    {
        var requested = Environment.GetEnvironmentVariable("VOICEFLOW_ENGINE");
        if (string.Equals(requested, "windows", StringComparison.OrdinalIgnoreCase))
            return new SystemSpeechRecognitionEngine();

        var modelPath = Environment.GetEnvironmentVariable("VOICEFLOW_WHISPER_MODEL_PATH")
            ?? new WhisperModelManager().SmallModelPath;
        var whisper = new WhisperRecognitionEngine(modelPath, () => new MicrophoneRecorder(), IsWhisperRuntimeSupported());
        if (whisper.IsAvailable || string.Equals(requested, "whisper", StringComparison.OrdinalIgnoreCase))
            return whisper;

        return new SystemSpeechRecognitionEngine();
    }

    private static bool IsWhisperRuntimeSupported()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348))
            return false;

        return RuntimeInformation.ProcessArchitecture is not (Architecture.X64 or Architecture.X86)
            || (Avx.IsSupported && Avx2.IsSupported && Fma.IsSupported);
    }
}

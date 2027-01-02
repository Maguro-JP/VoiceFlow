using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;

namespace VoiceFlow.Recognition;

public enum EngineKind
{
    Whisper,
    WindowsSpeech,
}

/// <summary>
/// Which engine the next dictation will use and what the choice was based on. It is cheap to compute:
/// the model file is only looked up, not verified, and the native Whisper library is not loaded.
/// </summary>
/// <param name="Kind">The engine that <see cref="VoiceFlowEngineFactory.CreateDefault"/> creates.</param>
/// <param name="ModelPath">Where the Whisper model is expected, whether or not it is there.</param>
/// <param name="ModelFileFound">Whether a file exists at <paramref name="ModelPath"/>.</param>
/// <param name="WhisperRuntimeSupported">Whether the operating system and CPU can run the bundled Whisper library.</param>
/// <param name="UsesDevAudioFile">Whether the engine reads the diagnostic audio file instead of the microphone.</param>
public sealed record EngineSelection(
    EngineKind Kind, string ModelPath, bool ModelFileFound, bool WhisperRuntimeSupported, bool UsesDevAudioFile);

/// <summary>Selects the preferred local engine, falling back to Windows Speech when Whisper cannot run.</summary>
public static class VoiceFlowEngineFactory
{
    private const string EngineVariable = "VOICEFLOW_ENGINE";
    private const string ModelPathVariable = "VOICEFLOW_WHISPER_MODEL_PATH";

    // Diagnostics only: a 16 kHz mono 16-bit WAV file that the Whisper engine reads instead of the
    // microphone, so the whole dictation flow can be checked on a machine without one.
    private const string DevAudioFileVariable = "VOICEFLOW_DEV_AUDIO_FILE";

    /// <summary>Reports the engine that <see cref="CreateDefault"/> would create right now.</summary>
    public static EngineSelection Inspect() => Resolve().Selection;

    public static IVoiceRecognitionEngine CreateDefault()
    {
        var (selection, devAudioFile) = Resolve();
        if (selection.Kind == EngineKind.WindowsSpeech)
            return new SystemSpeechRecognitionEngine();

        Func<IAudioRecorder> recorderFactory = devAudioFile is null
            ? () => new MicrophoneRecorder()
            : () => new WaveFileAudioRecorder(devAudioFile);
        // A model chosen through the environment variable may be of any size.
        long? expectedSize = Environment.GetEnvironmentVariable(ModelPathVariable) is null
            ? WhisperModelManager.SmallModelSize
            : null;
        return new WhisperRecognitionEngine(
            selection.ModelPath, recorderFactory, selection.WhisperRuntimeSupported, expectedModelSize: expectedSize);
    }

    /// <summary>Makes the choice once for both public methods, so that they cannot disagree.</summary>
    private static (EngineSelection Selection, string? DevAudioFile) Resolve()
    {
        var requested = Environment.GetEnvironmentVariable(EngineVariable);
        var modelPath = Environment.GetEnvironmentVariable(ModelPathVariable)
            ?? new WhisperModelManager().SmallModelPath;
        var modelFileFound = File.Exists(modelPath);
        var runtimeSupported = IsWhisperRuntimeSupported();

        EngineKind kind;
        if (string.Equals(requested, "windows", StringComparison.OrdinalIgnoreCase))
            kind = EngineKind.WindowsSpeech;
        else if ((modelFileFound && runtimeSupported) || string.Equals(requested, "whisper", StringComparison.OrdinalIgnoreCase))
            kind = EngineKind.Whisper;
        else
            kind = EngineKind.WindowsSpeech;

        // Windows Speech always listens to the default audio device, so the file applies to Whisper only.
        var devAudioFile = kind == EngineKind.Whisper ? Environment.GetEnvironmentVariable(DevAudioFileVariable) : null;
        if (string.IsNullOrWhiteSpace(devAudioFile))
            devAudioFile = null;

        var selection = new EngineSelection(kind, modelPath, modelFileFound, runtimeSupported, devAudioFile is not null);
        return (selection, devAudioFile);
    }

    private static bool IsWhisperRuntimeSupported()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348))
            return false;

        return RuntimeInformation.ProcessArchitecture is not (Architecture.X64 or Architecture.X86)
            || (Avx.IsSupported && Avx2.IsSupported && Fma.IsSupported);
    }
}

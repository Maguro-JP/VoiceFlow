namespace VoiceFlow.E2E;

/// <summary>How the checks against applications outside the driver count towards the result.</summary>
internal enum ExternalMode
{
    /// <summary>Run them and report the outcome without failing the run.</summary>
    Report,

    /// <summary>Run them; anything other than a pass fails the run.</summary>
    Required,

    /// <summary>Do not run them.</summary>
    Skip
}

/// <summary>Command-line arguments of the driver.</summary>
internal sealed record Options(string App, string Wav, string Model, string Expect, string Out, ExternalMode External)
{
    public const string Usage =
        """
        Usage: VoiceFlow.E2E --app <VoiceFlow.exe> --wav <16 kHz mono wav> --model <ggml model>
                             --expect <phrase the transcript must contain> --out <directory>
                             [--external report|required|skip]
        """;

    private static readonly string[] KnownNames = ["--app", "--wav", "--model", "--expect", "--out", "--external"];

    public static Options Parse(IReadOnlyList<string> args)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var index = 0; index < args.Count; index += 2)
        {
            var name = args[index];
            if (!KnownNames.Contains(name))
                throw new ArgumentException($"Unknown argument '{name}'.");
            if (index + 1 >= args.Count)
                throw new ArgumentException($"Argument '{name}' needs a value.");
            if (!values.TryAdd(name, args[index + 1]))
                throw new ArgumentException($"Argument '{name}' was given more than once.");
        }

        string Required(string name) =>
            values.TryGetValue(name, out var value) && value.Length > 0
                ? value
                : throw new ArgumentException($"Argument '{name}' is required.");

        var external = ExternalMode.Report;
        if (values.TryGetValue("--external", out var mode))
        {
            external = mode switch
            {
                "report" => ExternalMode.Report,
                "required" => ExternalMode.Required,
                "skip" => ExternalMode.Skip,
                _ => throw new ArgumentException($"'--external' must be report, required or skip, not '{mode}'.")
            };
        }

        return new Options(
            Path.GetFullPath(Required("--app")),
            Path.GetFullPath(Required("--wav")),
            Path.GetFullPath(Required("--model")),
            Required("--expect"),
            Path.GetFullPath(Required("--out")),
            external);
    }

    /// <summary>Fails early, with the argument's name, when an input file is missing.</summary>
    public void Validate()
    {
        foreach (var (name, path) in new[] { ("--app", App), ("--wav", Wav), ("--model", Model) })
        {
            if (!File.Exists(path))
                throw new ArgumentException($"{name}: the file '{path}' does not exist.");
        }
    }
}

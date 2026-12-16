using System.Diagnostics.CodeAnalysis;
using System.IO;

namespace InvoiceSearch.CommandLine;

/// <summary>
/// Switches of a run without a window.
/// </summary>
public sealed record CommandLineOptions
{
    public const string HelpText = """
        InvoiceSearch ohne Oberfläche

        Aufruf: InvoiceSearch.Cli [Schalter]

          --search                 Alle Konten durchsuchen und Anhänge klassifizieren
          --reclassify             Gecachte Dokumente neu klassifizieren
          --export                 Offene Rechnungen exportieren
          --export-path <Ordner>   Ablageort nur für diesen Lauf (sonst der gespeicherte)
          --help                   Diese Hilfe

        Mehrere Schalter sind kombinierbar. Die Reihenfolge ist immer Suche, Neuklassifizierung, Export.
        Konten, Regeln und Ablageort werden in der Oberfläche eingerichtet.

        Exitcodes:
          0  Erfolg
          1  Teilfehler (Konto oder Ordner nicht durchsucht, Anhänge nicht geprüft, Export fehlgeschlagen)
          2  Abbruch (z. B. Ollama nicht verfügbar, kein Konto durchsuchbar, kein Ablageort, anderer Lauf aktiv)
          3  Ungültige Argumente
        """;

    public bool Search { get; init; }

    public bool Reclassify { get; init; }

    public bool Export { get; init; }

    /// <summary>
    /// Full path overriding the saved export path for this run, or <c>null</c>.
    /// </summary>
    public string? ExportPath { get; init; }

    public bool Help { get; init; }

    public static bool TryParse(
        IReadOnlyList<string> args,
        [NotNullWhen(true)] out CommandLineOptions? options,
        [NotNullWhen(false)] out string? error)
    {
        ArgumentNullException.ThrowIfNull(args);

        options = null;
        error = null;
        var parsed = new CommandLineOptions();

        for (var i = 0; i < args.Count; i++)
        {
            switch (args[i].ToLowerInvariant())
            {
                case "--search":
                    parsed = parsed with { Search = true };
                    break;
                case "--reclassify":
                    parsed = parsed with { Reclassify = true };
                    break;
                case "--export":
                    parsed = parsed with { Export = true };
                    break;
                case "--help":
                    parsed = parsed with { Help = true };
                    break;
                case "--export-path":
                    if (i + 1 >= args.Count || string.IsNullOrWhiteSpace(args[i + 1]) || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                    {
                        error = "Nach --export-path fehlt der Ordner.";
                        return false;
                    }

                    var path = args[++i];
                    // "C:\Ordner\" reaches the program with a quote and everything after it, because \" escapes the quote.
                    if (path.IndexOfAny(['"', '<', '>', '|', '*', '?']) >= 0)
                    {
                        error = $"Ungültiger Ordner für --export-path: {path}\nEin Pfad in Anführungszeichen darf nicht mit \\ enden.";
                        return false;
                    }

                    parsed = parsed with { ExportPath = Path.GetFullPath(path) };
                    break;
                default:
                    error = $"Unbekanntes Argument: {args[i]}";
                    return false;
            }
        }

        if (!parsed.Help)
        {
            if (parsed.ExportPath is not null && !parsed.Export)
                error = "--export-path gilt nur zusammen mit --export.";
            else if (!parsed.Search && !parsed.Reclassify && !parsed.Export)
                error = "Mindestens --search, --reclassify oder --export angeben.";

            if (error is not null)
                return false;
        }

        options = parsed;
        return true;
    }
}

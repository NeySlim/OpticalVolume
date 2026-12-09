using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace OpticalVolume.Modele;

/// <summary>
/// Résultat écrit par le moteur dans Journal\resultat-&lt;id&gt;.json (DESIGN-V2 § 3.3.3), clés
/// anglaises dans cet ordre : format, verb, exitCode, message, engineVersion, endpoints,
/// audioRestarted, restartAudioRecommended, warnings.
/// </summary>
public sealed class ResultatMoteur
{
    public int Format { get; set; }
    public string Verb { get; set; } = string.Empty;
    public int ExitCode { get; set; }
    public string Message { get; set; } = string.Empty;
    public string EngineVersion { get; set; } = string.Empty;
    public List<ResultatSortieMoteur> Endpoints { get; set; } = new();
    public bool AudioRestarted { get; set; }
    public bool RestartAudioRecommended { get; set; }
    public List<string> Warnings { get; set; } = new();
}

/// <summary>Une sortie traitée : outcome = installed, alreadyInstalled, replaced, removed, notInstalled, failed ou kept.</summary>
public sealed class ResultatSortieMoteur
{
    public string Id { get; set; } = string.Empty;
    public string Outcome { get; set; } = string.Empty;
    public int ExitCode { get; set; }
    public string Message { get; set; } = string.Empty;
}

/// <summary>Sérialisation générée par les sources (compatible AOT, § 3.3.3).</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(ResultatMoteur))]
internal sealed partial class ContexteJsonMoteur : JsonSerializerContext
{
}

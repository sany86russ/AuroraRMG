using System.Text.Json;
using System.Text.Json.Nodes;
using Olden_Era___Template_Editor.Models;

namespace Olden_Era___Template_Editor.Services;

/// <summary>Edits visible input groups while retaining original groups that the UI cannot fully represent.</summary>
public static class GeneratorSettingsOverlay
{
    public static GeneratorSettings Merge(GeneratorSettings originalSnapshot, GeneratorSettings uiBaseline, GeneratorSettings currentUi)
    {
        ArgumentNullException.ThrowIfNull(originalSnapshot); ArgumentNullException.ThrowIfNull(uiBaseline); ArgumentNullException.ThrowIfNull(currentUi);
        var options = SettingsSnapshotMapper.SnapshotOptions;
        var result = JsonSerializer.SerializeToNode(originalSnapshot, options)!.AsObject();
        var baseline = JsonSerializer.SerializeToNode(uiBaseline, options)!.AsObject();
        var current = JsonSerializer.SerializeToNode(currentUi, options)!.AsObject();
        MergeChanges(result, baseline, current);
        return result.Deserialize<GeneratorSettings>(options) ?? throw new JsonException("Merged generator settings could not be restored.");
    }

    // Sliders and simple controls can clamp or hide individual fields inside the same group.
    // Replace edited lists as a unit, but never let one slider reset its hidden siblings.
    private static void MergeChanges(JsonObject target, JsonObject before, JsonObject after)
    {
        foreach (var key in before.Select(x => x.Key))
            if (!after.ContainsKey(key)) target.Remove(key);
        foreach (var (key, value) in after)
        {
            if (JsonNode.DeepEquals(value, before[key])) continue;
            if (value is JsonObject updated && before[key] is JsonObject baseline && target[key] is JsonObject original)
                MergeChanges(original, baseline, updated);
            else target[key] = value?.DeepClone();
        }
    }
}

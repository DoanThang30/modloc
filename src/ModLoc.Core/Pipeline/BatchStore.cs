using System.Text.Json;
using System.Text.Json.Serialization;
using ModLoc.Core.Models;

namespace ModLoc.Core.Pipeline;

public sealed class BatchStore
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() }
    };

    public string WorkDir { get; }
    public string BatchesDir => Path.Combine(WorkDir, "batches");
    public string ManifestPath => Path.Combine(WorkDir, "manifest.json");

    public BatchStore(string workDir)
    {
        WorkDir = Path.GetFullPath(workDir);
    }

    public void SaveManifest(ScanManifest manifest)
    {
        Directory.CreateDirectory(WorkDir);
        string tmp = ManifestPath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(manifest, JsonOptions));
        File.Move(tmp, ManifestPath, overwrite: true);
    }

    public ScanManifest? LoadManifest()
    {
        if (!File.Exists(ManifestPath))
        {
            return null;
        }

        return JsonSerializer.Deserialize<ScanManifest>(File.ReadAllText(ManifestPath), JsonOptions);
    }

    public void SaveBatch(BatchFile batch)
    {
        Directory.CreateDirectory(BatchesDir);
        batch.UpdatedAtUtc = DateTimeOffset.UtcNow;
        string path = GetBatchPath(batch.BatchIndex);
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(batch, JsonOptions));
        File.Move(tmp, path, overwrite: true);
    }

    public void ReplaceAllBatches(IReadOnlyList<BatchFile> batches)
    {
        Directory.CreateDirectory(BatchesDir);
        foreach (string existing in Directory.GetFiles(BatchesDir, "batch_*.json"))
        {
            File.Delete(existing);
        }

        foreach (BatchFile batch in batches)
        {
            SaveBatch(batch);
        }
    }

    public IReadOnlyList<BatchFile> LoadAllBatches()
    {
        if (!Directory.Exists(BatchesDir))
        {
            return [];
        }

        List<BatchFile> result = [];
        foreach (string file in Directory.GetFiles(BatchesDir, "batch_*.json").OrderBy(f => f, StringComparer.Ordinal))
        {
            BatchFile? batch = JsonSerializer.Deserialize<BatchFile>(File.ReadAllText(file), JsonOptions);
            if (batch is not null)
            {
                result.Add(batch);
            }
        }

        return result.OrderBy(b => b.BatchIndex).ToList();
    }

    public string GetBatchPath(int batchIndex)
        => Path.Combine(BatchesDir, $"batch_{batchIndex:D4}.json");
}

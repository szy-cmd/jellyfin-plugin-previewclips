using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using Jellyfin.Plugin.PreviewClips.Core;
using MediaBrowser.Common.Configuration;

namespace Jellyfin.Plugin.PreviewClips.Services;

/// <summary>Where a movie is in the pipeline.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ClipStatus
{
    /// <summary>Moments picked; no clip yet (or the clip is out of date).</summary>
    Planned,

    /// <summary>The user switched the clip off for this movie.</summary>
    Skipped,

    /// <summary>Waiting for the scheduled task to render it.</summary>
    Queued,

    /// <summary>Being rendered right now.</summary>
    Rendering,

    /// <summary>Clip rendered and current.</summary>
    Done,

    /// <summary>The last render failed; see <see cref="MovieRecord.Error"/>.</summary>
    Failed,

    /// <summary>Can't be processed yet; see <see cref="MovieRecord.Reason"/>.</summary>
    Attention,
}

/// <summary>One picked moment.</summary>
public sealed class SegmentDto
{
    public double Start { get; set; }

    public double Length { get; set; }

    public double Score { get; set; }
}

/// <summary>Everything the plugin remembers about one movie.</summary>
public sealed class MovieRecord
{
    public Guid Id { get; set; }

    public string Path { get; set; } = string.Empty;

    public long SourceSize { get; set; }

    public DateTime SourceModifiedUtc { get; set; }

    public double DurationSeconds { get; set; }

    public ClipStatus Status { get; set; } = ClipStatus.Planned;

    /// <summary>Why the movie needs attention, in plain words.</summary>
    public string? Reason { get; set; }

    /// <summary>Moments picked automatically.</summary>
    public List<SegmentDto> AutoSegments { get; set; } = [];

    /// <summary>Moments chosen by hand in the editor (null = automatic).</summary>
    public List<SegmentDto>? CustomSegments { get; set; }

    /// <summary>The source file changed after moments were chosen by hand: worth a look.</summary>
    public bool NeedsCheck { get; set; }

    public double? IntroEnd { get; set; }

    public double? CreditsStart { get; set; }

    /// <summary>Settings that produced <see cref="AutoSegments"/>; a change re-plans.</summary>
    public string PlanKey { get; set; } = string.Empty;

    /// <summary>Fingerprint of the rendered clip (source + moments + output settings).</summary>
    public string? ClipFingerprint { get; set; }

    /// <summary>Audio track the clip was made with when it isn't the file's default ("a3"), else null.</summary>
    public string? AudioKey { get; set; }

    public string? ClipPath { get; set; }

    public double? ClipSizeMb { get; set; }

    public DateTime? RenderedUtc { get; set; }

    public string? Error { get; set; }

    [JsonIgnore]
    public List<SegmentDto> Segments => CustomSegments ?? AutoSegments;
}

/// <summary>JSON files in Jellyfin's data folder: one record and one signals cache per movie.</summary>
public sealed class MovieStore
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly string _records;
    private readonly string _signals;
    private readonly ConcurrentDictionary<Guid, MovieRecord> _cache = new();
    private readonly object _io = new();

    public MovieStore(IApplicationPaths paths)
    {
        var root = System.IO.Path.Combine(paths.DataPath, "previewclips");
        _records = System.IO.Path.Combine(root, "movies");
        _signals = System.IO.Path.Combine(root, "signals");
        Directory.CreateDirectory(_records);
        Directory.CreateDirectory(_signals);
        foreach (var file in Directory.EnumerateFiles(_records, "*.json"))
        {
            try
            {
                var r = JsonSerializer.Deserialize<MovieRecord>(File.ReadAllText(file), Json);
                if (r is not null)
                {
                    // A render interrupted by a restart is simply queued again.
                    if (r.Status == ClipStatus.Rendering)
                    {
                        r.Status = ClipStatus.Queued;
                    }

                    _cache[r.Id] = r;
                }
            }
            catch (JsonException)
            {
                // Corrupt record: forget it, the next run re-plans the movie.
            }
        }
    }

    public IReadOnlyCollection<MovieRecord> All => _cache.Values.ToList();

    public MovieRecord? Get(Guid id) => _cache.TryGetValue(id, out var r) ? r : null;

    public void Save(MovieRecord record)
    {
        _cache[record.Id] = record;
        lock (_io)
        {
            var path = System.IO.Path.Combine(_records, record.Id.ToString("N") + ".json");
            File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(record, Json));
            File.Move(path + ".tmp", path, true);
        }
    }

    public void Delete(Guid id)
    {
        _cache.TryRemove(id, out _);
        lock (_io)
        {
            File.Delete(System.IO.Path.Combine(_records, id.ToString("N") + ".json"));
            File.Delete(System.IO.Path.Combine(_signals, id.ToString("N") + ".json"));
        }
    }

    public MovieSignals? LoadSignals(Guid id)
    {
        var path = System.IO.Path.Combine(_signals, id.ToString("N") + ".json");
        try
        {
            var s = File.Exists(path) ? JsonSerializer.Deserialize<MovieSignals>(File.ReadAllText(path)) : null;
            return s?.Version == SignalExtractor.SignalVersion ? s : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public void SaveSignals(Guid id, MovieSignals signals)
    {
        lock (_io)
        {
            File.WriteAllText(System.IO.Path.Combine(_signals, id.ToString("N") + ".json"), JsonSerializer.Serialize(signals));
        }
    }
}

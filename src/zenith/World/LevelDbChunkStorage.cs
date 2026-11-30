namespace Zenith.World;

/// <summary>The default world storage: write-behind over ZLDB (ADR §11, §168).</summary>
/// <param name="report">Told about storage problems: log corruption found on open (ADR §202) and failed background writes (ADR §203).</param>
sealed class LevelDbChunkStorage(string directory, Action<string>? report = null)
    : WriteBehindStorage(new LevelDbRecordStore(directory, report), report: report);

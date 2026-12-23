namespace MakeItOffline.Avalonia.Models;

/// <summary>How a new livestream recording is queued, other than as Jo3ba records on its own.</summary>
/// <param name="ProfileId">The download profile it uses; null for its channel's own.</param>
/// <param name="Batch">The batch it counts towards, with the batch's speed limit and priority; null for none.</param>
public sealed record RecordingChoices(int? ProfileId = null, DownloadBatch? Batch = null);

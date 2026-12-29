namespace Api.Utilities;

/// <summary>News sent while the gate is held is not waited for, so a slow master server cannot keep actions and ticks queued.</summary>
public static class BackgroundPublish
{
    public static void InBackground(this Task publish, ILogger logger, string what) =>
        _ = publish.ContinueWith(
            failed => logger.LogWarning(failed.Exception, "Failed to publish {News}.", what),
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted,
            TaskScheduler.Default);
}

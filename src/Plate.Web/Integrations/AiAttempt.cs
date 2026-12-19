using System.Diagnostics;
using System.Net;

namespace Plate.Web.Integrations;

/// <summary>
/// One attempt at an OpenRouter call, for the log (SPEC 6): a line for every retry and every final failure, with the
/// task, model, attempt, status, time and reason. The reason is one of the app's own phrases or an exception's type,
/// never its message, the text sent or the answer.
/// </summary>
internal sealed class AiAttempt(ILogger log, string task, string? model, int number = 1)
{
    public const string ErrorStatus = "error status";
    public const string TimedOut = "timed out";
    public const string Unreadable = "unreadable answer";
    public const string EmptyList = "empty list";

    private readonly long started = Stopwatch.GetTimestamp();
    private int? status;

    /// <summary>Keeps the status for the line, if this attempt ends in one.</summary>
    public void Answered(HttpStatusCode code) => status = (int)code;

    public void Retrying(string reason) =>
        log.LogWarning("AI call retrying: task {Task}, model {Model}, attempt {Attempt}, status {Status}, {Ms} ms, {Reason}",
            task, model ?? "none", number, Status, Ms, reason);

    public void Failed(string reason) =>
        log.LogWarning("AI call failed: task {Task}, model {Model}, attempt {Attempt}, status {Status}, {Ms} ms, {Reason}",
            task, model ?? "none", number, Status, Ms, reason);

    /// <summary>
    /// An exception filter that logs a failure the client doesn't handle and lets it go on. The caller giving up (the
    /// phone went away) isn't a failure.
    /// </summary>
    public bool Unhandled(Exception ex, CancellationToken caller)
    {
        if (ex is not OperationCanceledException || !caller.IsCancellationRequested)
        {
            Failed(ex.GetType().Name);
        }

        return false;
    }

    /// <summary>What went wrong with the connection, as .NET names it: "ConnectionError", "NameResolutionError".</summary>
    public static string Reason(HttpRequestException ex) => $"no answer ({ex.HttpRequestError})";

    private object Status => status is { } code ? code : "none";

    private long Ms => (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
}

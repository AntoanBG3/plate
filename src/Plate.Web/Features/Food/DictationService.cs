using Plate.Core.Speech;

namespace Plate.Web.Features.Food;

/// <summary>Voice input on the Type tab (SPEC 6.7): checks the recording and has it turned into text. Nothing is kept.</summary>
public class DictationService(ISpeechTranscriber transcriber, Counting.DailyTotals totals)
{
    public Task<bool> IsAvailableAsync(CancellationToken ct) => transcriber.IsAvailableAsync(ct);

    /// <summary>The words heard; a recording the app can't use, or one the model didn't hear, says why.</summary>
    /// <exception cref="ValidationException">With the message for the user.</exception>
    public async Task<string> TranscribeAsync(byte[] wav, CancellationToken ct)
    {
        var check = Dictation.Check(wav);
        if (check.Clip is not { } clip)
        {
            throw new ValidationException(check.Error!);
        }

        var result = await transcriber.TranscribeAsync(clip, ct);
        var text = result.Text ?? throw new ValidationException(result.Error ?? Dictation.Unavailable);
        totals.CountFeature(Counting.FoodFeatures.Voice);
        return text;
    }
}

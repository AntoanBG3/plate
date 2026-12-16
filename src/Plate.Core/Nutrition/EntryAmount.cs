namespace Plate.Core.Nutrition;

/// <summary>
/// How a logged amount reads on the Food day (SPEC 7): by weight or volume in the entry's unit, with a count of pieces in
/// front when the food has a weight per piece and the amount is a whole or half number of them ("1 бр. · 120 г"). Only
/// the amount and the food's piece weight are stored, so the count is derived and shown only when it is clean.
/// </summary>
public static class EntryAmount
{
    private const decimal Slack = 0.5m;
    private const decimal MaxPieces = 50;

    /// <summary>The number of pieces <paramref name="amount"/> is, in halves; null without a piece weight or when it isn't a clean count.</summary>
    public static decimal? Pieces(decimal amount, decimal? pieceWeight)
    {
        if (pieceWeight is not ({ } w and > 0) || amount <= 0)
        {
            return null;
        }

        var pieces = Math.Round(amount / w * 2, MidpointRounding.AwayFromZero) / 2;
        return pieces is > 0 and <= MaxPieces && Math.Abs(pieces * w - amount) <= Slack ? pieces : null;
    }
}

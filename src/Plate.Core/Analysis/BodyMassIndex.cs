namespace Plate.Core.Analysis;

/// <summary>The WHO's groups of the body mass index of an adult.</summary>
public enum BmiCategory
{
    Underweight,
    Normal,
    Overweight,
    Obesity1,
    Obesity2,
    Obesity3,
}

/// <summary>The body mass index: weight in kg over the square of the height in metres (SPEC 14.7).</summary>
public static class BodyMassIndex
{
    /// <summary>The categories are for people of 20 and over; younger ones are compared with others of their age.</summary>
    public const int AdultAge = 20;

    /// <summary>Below this the WHO counts an adult as underweight.</summary>
    public const decimal UnderweightBelow = 18.5m;

    /// <summary>From this on the WHO counts an adult as obese.</summary>
    public const decimal ObesityFrom = 30m;

    /// <summary>
    /// The index to one decimal, as it is shown. The category is read from the rounded value, so the two never disagree:
    /// 24.96 is shown as 25 and is overweight.
    /// </summary>
    public static decimal Of(decimal weightKg, int heightCm)
    {
        var metres = heightCm / 100m;
        return Math.Round(weightKg / (metres * metres), 1, MidpointRounding.AwayFromZero);
    }

    /// <summary>The category of the World Health Organization for a BMI already rounded to 0.1.</summary>
    public static BmiCategory Category(decimal bmi) => bmi switch
    {
        < UnderweightBelow => BmiCategory.Underweight,
        < 25m => BmiCategory.Normal,
        < ObesityFrom => BmiCategory.Overweight,
        < 35m => BmiCategory.Obesity1,
        < 40m => BmiCategory.Obesity2,
        _ => BmiCategory.Obesity3,
    };

    /// <summary>The weights of the normal category for a height: 18.5 and 24.9 times its square, to 0.1 kg.</summary>
    public static (decimal FromKg, decimal ToKg) NormalWeight(int heightCm)
    {
        var square = heightCm / 100m * (heightCm / 100m);
        return (Rounded(UnderweightBelow * square), Rounded(24.9m * square));

        static decimal Rounded(decimal kg) => Math.Round(kg, 1, MidpointRounding.AwayFromZero);
    }
}

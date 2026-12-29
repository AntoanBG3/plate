using System.Globalization;
using Plate.Core.Domain;
using Plate.Web.Features.Localization;
using Microsoft.AspNetCore.Html;

namespace Plate.Web.Features;

/// <summary>Small view helpers: icons from the inline sprite and dates in the user's language.</summary>
public static class Ui
{
    /// <summary>HTML pattern for decimal inputs that accept either a dot or a comma.</summary>
    public const string DecimalPattern = @"([0-9]+([.,][0-9]*)?|[.,][0-9]+)";

    /// <summary>Whole phrases per meal: Bulgarian meal names change form inside a sentence.</summary>
    public static readonly IReadOnlyDictionary<Meal, string> AddTo = new Dictionary<Meal, string>
    {
        [Meal.Breakfast] = "Add to breakfast",
        [Meal.Lunch] = "Add to lunch",
        [Meal.Dinner] = "Add to dinner",
        [Meal.Snack] = "Add a snack",
    };

    public static readonly IReadOnlyDictionary<Meal, string> SaveTo = new Dictionary<Meal, string>
    {
        [Meal.Breakfast] = "Save to breakfast",
        [Meal.Lunch] = "Save to lunch",
        [Meal.Dinner] = "Save to dinner",
        [Meal.Snack] = "Save as a snack",
    };

    public static string UtcDay(DateTimeOffset at) => at.ToUniversalTime().ToString("d MMM HH:mm", CultureInfo.InvariantCulture) + "Z";
    public static IHtmlContent Icon(string name, string? cssClass = null) =>
        new HtmlString($"<svg class=\"icon{(cssClass is null ? "" : " " + cssClass)}\" aria-hidden=\"true\" focusable=\"false\"><use href=\"#i-{name}\"/></svg>");

    /// <summary>
    /// Both unit words for an amount field whose food can change on the page (the manual form's "Per 100 g / ml" choice,
    /// a Check foods row after Change food); app.css shows the one in force. "in-millilitres" on an ancestor picks ml.
    /// </summary>
    public static IHtmlContent UnitWords(Localizer l, string cssClass = "unit") =>
        new HtmlString($"<span class=\"{cssClass}\"><span class=\"in-g\">{System.Net.WebUtility.HtmlEncode(l["g"])}</span><span class=\"in-ml\">{System.Net.WebUtility.HtmlEncode(l["ml"])}</span></span>");

    /// <summary>"Saturday, 3 October" or "Събота, 3 октомври".</summary>
    public static string LongDate(DateOnly date) => Capitalize(date.ToString("dddd, d MMMM", Localizer.DateCulture));

    /// <summary>"Saturday" or "Събота", as a title.</summary>
    public static string Weekday(DateOnly date) => Capitalize(date.ToString("dddd", Localizer.DateCulture));

    /// <summary>"Mon", or "Пн".</summary>
    public static string WeekdayShort(DateOnly date) => Capitalize(date.ToString("ddd", Localizer.DateCulture).Replace(".", ""));

    /// <summary>"3 October" or "3 октомври", with the year when it isn't <paramref name="thisYear"/>.</summary>
    public static string DayMonthLong(DateOnly date, int thisYear) =>
        date.ToString(date.Year == thisYear ? "d MMMM" : "d MMMM yyyy", Localizer.DateCulture);

    /// <summary>"October 2026" or "Октомври 2026", as a heading.</summary>
    public static string MonthYear(DateOnly date) => Capitalize(date.ToString("MMMM yyyy", Localizer.DateCulture));

    /// <summary>"Oct 2026" or "Окт 2026".</summary>
    public static string ShortMonth(DateOnly date) => Capitalize(date.ToString("MMM yyyy", Localizer.DateCulture).Replace(".", ""));

    /// <summary>"Sat 3 Oct" or "Съб 3 окт".</summary>
    public static string ShortDate(DateOnly date) => Capitalize(date.ToString("ddd d MMM", Localizer.DateCulture).Replace(".", ""));

    /// <summary>"3 Oct" or "3 окт".</summary>
    public static string DayMonth(DateOnly date) => date.ToString("d MMM", Localizer.DateCulture).Replace(".", "");

    public static string DayMonth(DateTime date) => DayMonth(DateOnly.FromDateTime(date));

    public static string ShortDate(DateTime date) => ShortDate(DateOnly.FromDateTime(date));

    public static string Time(DateTime time) => time.ToString("HH:mm", CultureInfo.InvariantCulture);

    /// <summary>
    /// A thin bar filled to <paramref name="value"/> out of <paramref name="scale"/>, with a notch at each target bound.
    /// <paramref name="over"/> colours the fill as past a maximum.
    /// </summary>
    public static IHtmlContent Meter(decimal value, decimal scale, string label, bool over = false, params int[] notches)
    {
        string Pct(decimal v) => (scale > 0 ? Math.Clamp(v / scale, 0m, 1m) : 0m).ToString("0.###", CultureInfo.InvariantCulture);
        var marks = string.Concat(notches.Where(n => n > 0 && n < scale).Select(n => $"<b style=\"--at: {Pct(n)}\"></b>"));
        return new HtmlString(
            $"<div class=\"meter small{(over ? " over" : "")}\" role=\"img\" aria-label=\"{System.Net.WebUtility.HtmlEncode(label)}\"><i style=\"--p: {Pct(value)}\"></i>{marks}</div>");
    }

    /// <summary>The meal most likely being logged at this local time of day.</summary>
    public static Meal MealAt(DateTimeOffset local) => local.Hour switch
    {
        < 11 => Meal.Breakfast,
        < 16 => Meal.Lunch,
        >= 18 and < 23 => Meal.Dinner,
        _ => Meal.Snack,
    };

    private static string Capitalize(string s) => s.Length == 0 ? s : char.ToUpper(s[0], Localizer.DateCulture) + s[1..];
}

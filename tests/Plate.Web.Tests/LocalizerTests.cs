using System.Globalization;
using FluentAssertions;
using Plate.Core.Domain;
using Plate.Core.Text;
using Plate.Web.Features.Localization;
using Xunit;

namespace Plate.Web.Tests;

public class LocalizerTests
{
    private static readonly Localizer L = new(new Dictionary<string, string>
    {
        ["Today"] = "Днес",
        ["Hold {0} kg, add a rep"] = "Задръж {0} кг, добави повторение",
        ["Copied 1 item."] = "Копиран е 1 продукт.",
        ["Copied {0} items."] = "Копирани са {0} продукта.",
        ["Breakfast"] = "Закуска",
        ["Lat pulldown"] = "Скрипец към гърди",
    });

    private static T InCulture<T>(string culture, Func<T> f)
    {
        var before = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
        try
        {
            return f();
        }
        finally
        {
            CultureInfo.CurrentUICulture = before;
        }
    }

    [Fact]
    public void An_edited_catalogue_shows_without_a_restart_only_in_development()
    {
        var root = Directory.CreateTempSubdirectory("plate-texts-").FullName;
        try
        {
            var file = Path.Combine(root, Localizer.CatalogueFile);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, """{"Today":"Днес"}""");
            var development = Localizer.Load(root, reload: true);
            var live = Localizer.Load(root);

            File.WriteAllText(file, """{"Today":"Сега"}""");
            File.SetLastWriteTimeUtc(file, File.GetLastWriteTimeUtc(file).AddSeconds(5));

            InCulture("bg", () => development["Today"]).Should().Be("Сега");
            InCulture("bg", () => live["Today"]).Should().Be("Днес");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void English_returns_the_key_itself() =>
        InCulture("en", () => L["Today"]).Should().Be("Today");

    [Fact]
    public void Bulgarian_uses_the_catalogue_and_falls_back_to_English() =>
        InCulture("bg-BG", () => (L["Today"], L["Not translated yet"])).Should().Be(("Днес", "Not translated yet"));

    [Fact]
    public void Arguments_keep_invariant_numbers_in_both_languages() =>
        InCulture("bg-BG", () => L[new LocalText("Hold {0} kg, add a rep", 82.5m)]).Should().Be("Задръж 82.5 кг, добави повторение");

    [Fact]
    public void Counts_pick_the_singular_or_plural_form()
    {
        InCulture("bg-BG", () => L.Count(1, "Copied 1 item.", "Copied {0} items.")).Should().Be("Копиран е 1 продукт.");
        InCulture("bg-BG", () => L.Count(3, "Copied 1 item.", "Copied {0} items.")).Should().Be("Копирани са 3 продукта.");
        InCulture("en", () => L.Count(3, "Copied 1 item.", "Copied {0} items.")).Should().Be("Copied 3 items.");
    }

    [Theory]
    [InlineData("en", "Скрипец към гърди")]
    [InlineData("bg-BG", "Lat pulldown")]
    public void A_shared_exercise_has_its_name_in_the_other_language_and_an_own_one_has_none(string culture, string other)
    {
        InCulture(culture, () => L.ExerciseInOtherLanguage(new Exercise { Name = "Lat pulldown" })).Should().Be(other);
        InCulture(culture, () => L.ExerciseInOtherLanguage(new Exercise { Name = "Lat pulldown", OwnerUserId = "u" })).Should().BeNull();
    }

    [Fact]
    public void Enums_use_their_English_name_as_the_key() =>
        InCulture("bg-BG", () => L.Enum(Meal.Breakfast)).Should().Be("Закуска");

    [Fact]
    public void Notices_survive_a_round_trip_through_TempData_strings()
    {
        var temp = new Microsoft.AspNetCore.Mvc.ViewFeatures.TempDataDictionary(new Microsoft.AspNetCore.Http.DefaultHttpContext(), new NullTempDataProvider());
        temp.Notice(LocalText.Count(3, "Copied 1 item.", "Copied {0} items."));
        InCulture("bg-BG", () => L[Notices.Read(temp[Notices.MessageKey])!]).Should().Be("Копирани са 3 продукта.");
    }

    private sealed class NullTempDataProvider : Microsoft.AspNetCore.Mvc.ViewFeatures.ITempDataProvider
    {
        public IDictionary<string, object> LoadTempData(Microsoft.AspNetCore.Http.HttpContext context) => new Dictionary<string, object>();

        public void SaveTempData(Microsoft.AspNetCore.Http.HttpContext context, IDictionary<string, object> values)
        {
        }
    }
}

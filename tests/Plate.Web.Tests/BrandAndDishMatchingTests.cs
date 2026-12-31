using System.Text.RegularExpressions;
using FluentAssertions;
using Plate.Core.Domain;
using Plate.Core.Nutrition;
using Plate.Web.Data;
using Plate.Web.Features.Food;
using Plate.Web.Integrations;
using Microsoft.EntityFrameworkCore;

namespace Plate.Web.Tests;

/// <summary>Brands however they are written, common dishes, and words that say nothing about the food (SPEC 6.1), on the seeded catalogue without the decision model.</summary>
public class BrandAndDishMatchingTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    /// <summary>The Bulgarian and English names of the food the ranking picks, or "estimate".</summary>
    private static async Task<string> MatchAsync(UserScope s, string english, string original, bool liquid = false, FoodState state = FoodState.NotApplicable, string? preparation = null)
    {
        s.MatchDecider.Enabled = false;
        var item = new ParsedFoodItem(english, original, 100, state, preparation, null, new Per100g(999, 0, 0, 0), Liquid: liquid);
        var row = (await s.Matcher.ResolveAsync(original, [item], default)).Single();
        return row.FoodItemId is { } id
            ? await s.Db.FoodItems.Where(f => f.Id == id).Select(f => f.NameBg + " | " + f.Name).SingleAsync()
            : "estimate";
    }

    [Theory]
    [InlineData("Biscoff spread", "biscoff spread", "Крем за мазане Lotus Biscoff | *")] // the brand comes after "за"
    [InlineData("Twix bar", "twix", "Бисквити Twix | *")] // and the spread of the same name stays behind the bar
    [InlineData("dark chocolate, Toblerone", "dark toblerone", "Черен шоколад Toblerone * | *")] // known by its Bulgarian package name
    [InlineData("dark chocolate, Toblerone", "тъмен тоблерон", "Черен шоколад Toblerone * | *")]
    [InlineData("Milka chocolate", "шоколад милка", "*Milka*")] // a brand in Cyrillic
    [InlineData("Snickers bar", "сникърс", "*SNICKERS*")]
    [InlineData("Nutella hazelnut spread", "течен шоколад нутела", "Течен шоколад Nutella | *")]
    public async Task A_brand_is_found_however_it_is_written(string english, string original, string expected)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());

        (await MatchAsync(s, english, original)).Should().Match(expected);
    }

    [Theory]
    [InlineData("homemade pitka bread", "домашна питка", "* | Rolls, hamburger or hotdog, plain")]
    [InlineData("homemade eggs", "домашни яйца", "* | Egg, whole, raw, fresh")]
    [InlineData("cookies, homemade", "homemade cookies", "* | Cookies, butter, commercially prepared, enriched")]
    [InlineData("white bread slice", "филия", "* | Bread, white, commercially prepared")]
    [InlineData("muscovado sugar", "захар мусковадо", "* | Sugars, brown")]
    [InlineData("dark chocolate", "натурален шоколад", "* | Chocolate, dark, 45- 59% cacao solids")] // here the word does say which
    [InlineData("homemade salad", "домашна салата", "estimate")] // and a vague word stays vague
    [InlineData("natural fruit", "натурални плодове", "estimate")]
    public async Task Home_made_and_natural_do_not_hide_the_food(string english, string original, string expected)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());

        (await MatchAsync(s, english, original)).Should().Match(expected);
    }

    [Theory]
    [InlineData("natural skyr", "натурален скир", "*атурален*")]
    [InlineData("homemade brownie", "домашно брауни", "Брауни, домашно | *")]
    [InlineData("homemade French dressing", "домашен френски дресинг", "Френски дресинг, домашен | *")]
    [InlineData("homemade hummus", "домашен хумус", "Хумус, домашен | *")] // also beside an everyday word
    [InlineData("homemade pumpkin pastry", "домашен тиквеник", "Тиквеник | *")] // no home-made one, so the plain one
    [InlineData("homemade russian salad", "домашна руска салата", "Руска салата | *")]
    [InlineData("homemade lasagna", "домашна лазаня", "Лазаня с кайма, домашна | *")]
    [InlineData("homemade pasta", "домашна паста", "Домашна паста без яйца* | *cooked")] // not a dry pack, though its name says more
    [InlineData("homemade pasta", "домашни макарони", "Домашна паста без яйца* | *cooked")]
    [InlineData("omelette", "домашен омлет", "* | Egg, whole, cooked, omelet")] // but not the omelette with cheese
    public async Task A_food_that_is_home_made_or_natural_by_name_comes_before_the_plain_one(string english, string original, string expected)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());

        (await MatchAsync(s, english, original)).Should().Match(expected);
    }

    [Theory]
    [InlineData("homemade yogurt", "domashno kiselo mlqko", "Домашно кисело мляко | *")] // has a food of its own
    [InlineData("homemade pumpkin pastry", "domashen tikvenik", "Тиквеник | *")]
    [InlineData("homemade pitka bread", "domashna pitka", "* | Rolls, hamburger or hotdog, plain")]
    [InlineData("homemade cheese", "domashno sirene", "* | Cheese, feta")]
    [InlineData("homemade wine", "domashno vino", "* | Alcoholic beverage, wine*")]
    [InlineData("homemade salad", "domashna salata", "estimate")]
    [InlineData("sliced homemade bread", "narqzan domashen hlqb", "* | Bread, white, commercially prepared")]
    [InlineData("homemade beans", "домашен боб", "Печен боб, домашен | *")]
    [InlineData("homemade beans", "domashen bob", "Печен боб, домашен | *")]
    public async Task Home_made_in_Latin_letters_is_read_as_Bulgarian(string english, string original, string expected)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        if (!await s.Db.FoodItems.AnyAsync(f => f.NameBg == "Домашно кисело мляко"))
        {
            s.Db.FoodItems.Add(new FoodItem { Name = "Homemade yogurt", NameBg = "Домашно кисело мляко", Source = FoodSource.Reference, KcalPer100g = 71 });
            await s.Db.SaveChangesAsync();
        }

        (await MatchAsync(s, english, original)).Should().Match(expected);

        // The decision model is offered the food too, first or near it.
        s.MatchDecider.Enabled = true;
        await s.Matcher.ResolveAsync(original, [new ParsedFoodItem(english, original, 100, FoodState.NotApplicable, null, null, new Per100g(999, 0, 0, 0))], default);
        if (expected == "estimate") return;
        var pattern = "^" + System.Text.RegularExpressions.Regex.Escape(expected).Replace("\\*", ".*") + "$";
        s.MatchDecider.Calls.Single().Single().Candidates.Take(3).Select(c => c.NameBg + " | " + c.Name)
            .Any(name => System.Text.RegularExpressions.Regex.IsMatch(name, pattern)).Should().BeTrue();
    }

    [Theory]
    [InlineData("homemade cocoa", "домашно какао")]
    [InlineData("homemade cocoa", "domashno kakao")]
    [InlineData("homemade cocoa drink", "домашно какао")]
    [InlineData("cocoa", "домашно какао")]
    [InlineData("homemade cocoa", "homemade cocoa")]
    [InlineData("homemade hot chocolate", "домашен горещ шоколад")]
    public async Task Home_made_cocoa_is_the_drink_and_not_its_powder(string english, string original)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());

        (await MatchAsync(s, english, original, liquid: true)).Should().EndWith("| Milk, chocolate beverage, hot cocoa, homemade");

        s.MatchDecider.Enabled = true;
        await s.Matcher.ResolveAsync(original, [new ParsedFoodItem(english, original, 200, FoodState.NotApplicable, null, null, new Per100g(999, 0, 0, 0), Liquid: true)], default);
        s.MatchDecider.Calls.Single().Single().Candidates[0].Name.Should().Be("Milk, chocolate beverage, hot cocoa, homemade");
    }

    [Theory]
    [InlineData("homemade oatmeal", "homemade oatmeal", true)] // dry oats, 379 kcal
    [InlineData("homemade semolina", "домашен грис", true)] // dry semolina
    [InlineData("homemade iced tea", "домашен студен чай", true)] // a diet one
    [InlineData("homemade pizza", "домашна пица", false)] // a school lunch
    [InlineData("homemade meatballs", "домашни кюфтета", false)] // meatless ones
    [InlineData("homemade caesar salad", "домашна салата цезар", false)] // Caesar dressing
    [InlineData("sliced homemade pizza", "sliced homemade pizza", false)] // a frozen one, once "sliced" is left out too
    [InlineData("sliced homemade meatballs", "sliced homemade meatballs", false)]
    [InlineData("homemade oatmeal", "домашна овесена каша", false)] // dry, also when it isn't a drink
    [InlineData("homemade lentils", "домашна леща", false)]
    [InlineData("homemade spaghetti", "домашни спагети", false)]
    [InlineData("homemade polenta", "домашна полента", false)]
    [InlineData("homemade semolina", "домашен грис", false)]
    [InlineData("olive, natural", "натурална стадионна маслина", false)] // an oil blend
    public async Task A_home_made_food_is_not_counted_as_a_powder_or_somebody_elses_product(string english, string original, bool liquid)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());

        (await MatchAsync(s, english, original, liquid)).Should().Be("estimate");
    }

    [Theory]
    [InlineData("homemade chilli", "домашно чили")]
    [InlineData("home-made chili", "домашно чили")]
    [InlineData("home-made chili", "home-made chili")]
    [InlineData("home made chilli", "home made chilli")]
    [InlineData("chilli", "домашно чили")] // the parser leaves "home-made" out of its English
    [InlineData("chilli", "domashno chili")]
    [InlineData("chilli", "home-made chilli")]
    [InlineData("homemade chili", "домашното чили")]
    [InlineData("chilli", "domashnoto chili")]
    [InlineData("chili, homemade", "chili homemade")]
    public async Task Home_made_chili_is_a_dish_and_not_peppers_however_it_is_spelled(string english, string original)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());

        (await MatchAsync(s, english, original)).Should().Be("estimate");
    }

    [Theory]
    [InlineData("grated homemade cheese", "настъргано домашно сирене", "* | Cheese, feta")] // not a grated parmesan
    [InlineData("grated homemade cheese", "nastyrgano domashno sirene", "* | Cheese, feta")]
    [InlineData("sliced homemade lukanka", "нарязана домашна луканка", "Домашна луканка | *")] // not a sliced one of another kind
    public async Task Cutting_words_beside_home_made_do_not_decide_which_food_it_is(string english, string original, string expected)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());

        (await MatchAsync(s, english, original)).Should().Match(expected);
    }

    [Fact]
    public async Task The_shorter_names_of_an_item_nothing_matched_are_searched_for_the_decision_model()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());

        await s.Matcher.ResolveAsync("нарязани домашни кюфтета", [new ParsedFoodItem("sliced homemade meatballs", "нарязани домашни кюфтета", 200, FoodState.NotApplicable, null, null, new Per100g(999, 0, 0, 0))], default);

        s.MatchDecider.Calls.Single().Single().Candidates.Select(c => c.NameBg).Should().Contain("Домашно кюфте от свинско месо");
    }

    [Theory]
    [InlineData("хлебче за хот дог")]
    [InlineData("питка за хот дог")]
    [InlineData("hot dog bun")]
    public async Task A_hot_dog_bun_is_not_the_whole_hot_dog(string original)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        s.MatchDecider.Enabled = false;
        var bun = new ParsedFoodItem("hot dog bun", original, 60, FoodState.NotApplicable, null, null, new Per100g(999, 0, 0, 0), 1, true, CountUnit.Piece);

        var row = (await s.Matcher.ResolveAsync(original, [bun], default)).Single();

        ((await s.Db.FoodItems.SingleAsync(f => f.Id == row.FoodItemId)).Name, row.Grams).Should().Be(("Rolls, hamburger or hotdog, plain", 60m));
        (await MatchAsync(s, "hot dog with kebapche", "хот дог с кебапче")).Should().StartWith("Хот дог с кебапче | ");
    }

    [Theory]
    [InlineData("pork with cabbage and rice", "свинско със зеле и ориз")]
    [InlineData("spinach with rice", "спанак с ориз")]
    [InlineData("cabbage rolls with minced meat and rice", "зелеви сарми с кайма и ориз")]
    [InlineData("stuffed zucchini with minced meat and rice", "пълнени тиквички с кайма и ориз")]
    [InlineData("spaghetti bolognese", "спагети болонезе")] // a shop's ready dish
    public async Task A_weighed_dish_with_rice_or_pasta_in_it_does_not_become_the_dry_staple(string english, string original)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        s.MatchDecider.Enabled = false;

        foreach (var state in new[] { FoodState.Raw, FoodState.Cooked, FoodState.NotApplicable })
        {
            var row = (await s.Matcher.ResolveAsync(original, [new ParsedFoodItem(english, original, 200, state, null, null, new Per100g(999, 0, 0, 0), GramsStated: true)], default)).Single();

            row.MatchedName.Should().NotBeNull();
            (row.Per100.Kcal, row.Choice).Should().Match<(decimal Kcal, StateChoice? Choice)>(r => r.Kcal < 200 && r.Choice == null, "{0} g of {1} read as {2}", row.Grams, row.MatchedName, state);
        }
    }

    [Theory]
    [InlineData("cocoa", "какао", "* | Milk, chocolate beverage, hot cocoa, homemade")] // a cup, not dry cocoa
    [InlineData("cocoa drink", "какао", "* | Milk, chocolate beverage, hot cocoa, homemade")]
    [InlineData("oatmeal", "oatmeal", "* | Cereals, oats, *cooked with water*")]
    [InlineData("lemonade", "лимонада", "* | Lemonade, frozen concentrate, white, prepared with water")]
    [InlineData("lemonade", "домашна лимонада", "* | Lemonade, frozen concentrate, white, prepared with water")]
    [InlineData("homemade lemonade", "homemade lemonade", "* | Lemonade, frozen concentrate, white, prepared with water")]
    [InlineData("beef broth", "говежди бульон", "* | *beef*")]
    [InlineData("beef soup", "телешко варено", "Супа телешко варено | *")]
    [InlineData("vegetable soup", "зеленчукова супа", "Зеленчукова супа | *")] // not its broth, 5 kcal
    [InlineData("homemade vegetable soup", "домашна зеленчукова супа", "Зеленчукова супа | *")]
    [InlineData("bean soup", "боб чорба", "Боб чорба | *")]
    public async Task A_drink_or_a_soup_is_not_its_powder_or_broth(string english, string original, string expected)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var item = new ParsedFoodItem(english, original, 200, FoodState.NotApplicable, null, null, new Per100g(999, 0, 0, 0), Liquid: true);

        var food = await MatchAsync(s, english, original, liquid: true);

        food.Should().Match(expected);
        (await s.Matcher.ResolveAsync(original, [item], default)).Single().Per100.Kcal.Should().BeLessThan(200);
        s.MatchDecider.Enabled = true;
        await s.Matcher.ResolveAsync(original, [item], default);
        s.MatchDecider.Calls.Single().Single().Candidates.Should().NotContain(c => c.Name.Contains("powder, uns") || c.Name.Contains("cubed, dry") || c.Name == "Cocoa, dry powder, unsweetened");
    }

    [Theory]
    [InlineData("instant coffee 3 in 1", "нескафе 3 в 1", 150)]
    [InlineData("cappuccino", "капучино с шоколад", 200)]
    public async Task A_cup_of_instant_coffee_is_not_counted_as_its_powder(string english, string original, decimal ml)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        s.MatchDecider.Enabled = false;
        var estimate = new Per100g(45, 1, 8, 1);

        var cup = (await s.Matcher.ResolveAsync(original, [new ParsedFoodItem(english, original, ml, FoodState.NotApplicable, null, null, estimate, Liquid: true)], default)).Single();
        var sachet = (await s.Matcher.ResolveAsync(original, [new ParsedFoodItem(english, original, 18, FoodState.NotApplicable, null, null, estimate)], default)).Single();

        cup.Per100.Kcal.Should().BeLessThan(150);
        sachet.Per100.Kcal.Should().BeGreaterThan(350, "weighed, it is the powder");
    }

    [Theory]
    [InlineData("grated cheese", "настъргано сирене", "* | Cheese, feta")]
    [InlineData("grated cheese", "настъргано домашно сирене", "* | Cheese, feta")]
    [InlineData("grated cheese", "grated cheese", "* | Cheese, parmesan, grated")] // in English it may well be
    [InlineData("grated parmesan", "настърган пармезан", "* | Cheese, parmesan, grated")]
    [InlineData("chopped ham", "chopped ham", "* | Ham, chopped*")]
    public async Task A_kind_nobody_typed_does_not_come_with_the_cutting_word(string english, string original, string expected)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());

        (await MatchAsync(s, english, original)).Should().Match(expected);
    }

    [Theory]
    [InlineData("natural rice", "натурално ориз")] // rice crackers, natural by name
    [InlineData("homemade kashkaval", "домашен кашкавал")] // a sauce of it, home-made by name
    public async Task A_food_that_was_ruled_out_does_not_come_back(string english, string original)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());

        (await MatchAsync(s, english, original)).Should().NotMatchRegex("cracker|крекер|sauce|сос");
    }

    [Theory]
    [InlineData("boiled beef", "варено телешко", "* | Beef, *cooked, braised")] // the meat; "телешко варено" is the soup
    [InlineData("boiled beef soup", "варено телешко", "Супа телешко варено | *")] // unless the parser read it as the soup
    [InlineData("hot cocoa", "какао", "* | Milk, chocolate beverage, hot cocoa, homemade")] // a drink, also without its ml
    [InlineData("cocoa", "какао", "* | Cocoa, dry powder, unsweetened")]
    [InlineData("hot dog", "хот дог", "Хот дог | *")] // not its relish
    [InlineData("hot dog", "hot dog", "Хот дог | *")]
    [InlineData("homemade hot dog", "домашен хот дог", "Хот дог | *")]
    [InlineData("moussaka", "мусака", "Мусака | *")]
    [InlineData("shopska salad", "шопска салата", "Шопска салата | *")]
    [InlineData("banitsa", "баница", "Баница със сирене | *")]
    [InlineData("tarator", "таратор", "Таратор | *")]
    [InlineData("chicken soup", "пилешка супа", "Пилешка супа | *")]
    [InlineData("meatball soup", "супа топчета", "Супа топчета | *")]
    [InlineData("stuffed peppers with minced meat and rice", "пълнени чушки с кайма и ориз", "Пълнени чушки с кайма и ориз | *")]
    [InlineData("chicken with rice", "пиле с ориз", "Пиле с ориз | *")]
    [InlineData("pork with rice", "свинско с ориз", "Свинско с ориз | *")]
    [InlineData("chicken stew", "пилешка яхния", "Пилешка яхния | *")]
    [InlineData("bean stew", "боб яхния", "Боб яхния | *")]
    [InlineData("lentil stew", "леща яхния", "Леща яхния | *")]
    [InlineData("stuffed grape leaves", "сарми с лозов лист", "Сарми с лозов лист | *")]
    [InlineData("mish-mash", "мишмаш", "Мишмаш | *")]
    [InlineData("kebapche", "кебапче", "Кебапче | *")]
    [InlineData("kyufte", "кюфте", "Кюфте | *")]
    [InlineData("chirpan meatballs", "кюфтета по чирпански", "Кюфтета по чирпански | *")]
    [InlineData("snezhanka salad", "снежанка", "Снежанка | *")]
    [InlineData("ovcharska salad", "овчарска салата", "Овчарска салата | *")]
    [InlineData("russian salad", "руска салата", "Руска салата | *")]
    [InlineData("french fries with white cheese", "пържени картофи със сирене", "Пържени картофи със сирене | *")]
    [InlineData("mekitsa", "мекица", "Мекица | *")]
    [InlineData("pancake", "палачинка", "Палачинка | *")]
    [InlineData("creme caramel", "крем карамел", "Крем карамел | *")]
    [InlineData("rice pudding", "мляко с ориз", "Мляко с ориз | *")]
    [InlineData("biscuit cake", "бисквитена торта", "Бисквитена торта | *")]
    [InlineData("tuna with quinoa", "риба тон с киноа", "Салата с риба тон и киноа | *")] // "salad" says only how it is served
    [InlineData("dragon fruit", "драконов плод", "estimate")] // the fruit is no drink with it
    public async Task Common_foods_have_a_food_of_their_own_on_every_install(string english, string original, string expected)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());

        (await MatchAsync(s, english, original)).Should().Match(expected);
    }

    [Theory]
    [InlineData("Чили")]
    [InlineData("Chili")]
    public async Task The_accounts_own_chili_is_its_home_made_one(string name)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var mine = await s.Foods.CreateManualAsync(name, null, new Per100g(123, 1, 2, 3), null, share: false, default);

        foreach (var withDecider in new[] { false, true })
        {
            s.MatchDecider.Enabled = withDecider;
            var row = (await s.Matcher.ResolveAsync("домашно чили", [new ParsedFoodItem("homemade chili", "домашно чили", 300, FoodState.NotApplicable, null, null, new Per100g(999, 0, 0, 0))], default)).Single();
            (row.FoodItemId, row.Confidence).Should().Be((mine.Id, Confidence.High));
        }
    }

    [Theory]
    [InlineData("Chicken breast", FoodState.Cooked, "на скара", false)]
    [InlineData("Chicken breast", FoodState.Cooked, null, false)]
    [InlineData("Chicken breast, boneless, skinless", FoodState.Cooked, null, false)]
    [InlineData("Chicken fillet", FoodState.Cooked, null, false)]
    [InlineData("Chicken breast", FoodState.Raw, null, true)]
    public async Task An_own_raw_food_with_an_English_name_is_not_the_cooked_one(string name, FoodState state, string? preparation, bool wins)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        s.MatchDecider.Enabled = false;
        var mine = await s.Foods.CreateManualAsync(name, null, new Per100g(120, 22, 0, 3), null, share: false, default);
        var item = new ParsedFoodItem("chicken breast", "пилешко филе", 200, state, preparation, null, new Per100g(999, 0, 0, 0));

        ((await s.Matcher.ResolveAsync("пилешко филе", [item], default)).Single().FoodItemId == mine.Id).Should().Be(wins);
    }

    [Theory]
    [InlineData("Chicken breast curry", "chicken breast curry", false, null)]
    [InlineData("Пилешко филе терияки", "teriyaki chicken breast", false, FoodCategory.Dishes)]
    [InlineData("Телешка кайма със зеленчуци", "ground beef with vegetables", false, FoodCategory.Dishes)]
    [InlineData("Пилешко филе с картофи", "chicken breast with potatoes", true, null)]
    [InlineData("Пилешко филе по ловджийски", "hunter's chicken breast", true, null)]
    public async Task An_own_dish_named_after_its_meat_is_not_raw_meat(string name, string english, bool recipe, FoodCategory? category)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        s.MatchDecider.Enabled = false;
        var per100 = new Per100g(160, 15, 6, 8);
        var mine = recipe
            ? await new RecipeService(s.Db, new FixedCurrentUser(s.UserId), TimeProvider.System, new FakeFoodParser(), s.Matcher, s.Foods).SaveAsync(null, name, null, [new("Месо", 500, null, per100)], default)
            : await s.Foods.CreateManualAsync(name, null, per100, null, share: false, default, category: category);
        var item = new ParsedFoodItem(english, name, 300, FoodState.Cooked, null, null, new Per100g(999, 0, 0, 0));

        (await s.Matcher.ResolveAsync(name, [item], default)).Single().FoodItemId.Should().Be(mine.Id);
        if (recipe) RepeatLoggingService.Contradicts(item, mine).Should().BeFalse("a remembered recipe is no raw meat either");
    }

    [Theory]
    [InlineData("Пилешко филе Градус", FoodCategory.Meat)]
    [InlineData("Пилешко филе Градус", null)] // most own foods have no category
    [InlineData("Пилешко филе с подправки", null)]
    [InlineData("Мариновано пилешко филе", null)]
    public async Task An_own_raw_meat_with_more_in_its_name_is_not_the_cooked_one(string name, FoodCategory? category)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        s.MatchDecider.Enabled = false;
        var mine = await s.Foods.CreateManualAsync(name, null, new Per100g(107, 22, 0, 2), null, share: false, default, category: category);
        var item = new ParsedFoodItem("chicken breast", name, 200, FoodState.Cooked, null, null, new Per100g(999, 0, 0, 0));

        (await s.Matcher.ResolveAsync(name, [item], default)).Single().FoodItemId.Should().NotBe(mine.Id);
    }

    [Theory]
    [InlineData("boiled beef", "варено телешко", false, "варено", "* | Beef, chuck for stew*braised")]
    [InlineData("boiled beef", "vareno teleshko", false, "vareno", "* | Beef, chuck for stew*braised")]
    [InlineData("boiled beef", "vareno teleshko", false, "варено", "* | Beef, chuck for stew*braised")] // the parser may answer in Cyrillic
    [InlineData("boiled veal", "варено телешко", false, "варено", "* | Beef, chuck for stew*braised")]
    [InlineData("beef", "варено телешко", false, "варено", "* | Beef, chuck for stew*braised")]
    [InlineData("veal", "варено телешко", false, "варено", "* | Beef, chuck for stew*braised")]
    [InlineData("beef", "телешко варено", false, "варено", "Супа телешко варено | *")]
    [InlineData("veal", "телешко варено", false, "варено", "Супа телешко варено | *")]
    [InlineData("boiled beef soup", "телешко", false, "варено", "Супа телешко варено | *")]
    [InlineData("boiled eggs", "варени яйца", false, "варено", "* | Egg, whole, cooked, hard-boiled")] // or in another number
    [InlineData("toast", "препечена филия", false, "препечено", "* | Bread, white, commercially prepared, toasted*")]
    [InlineData("french fries", "пържени картофи", false, "fried", "* | Fast foods, potato, french fried*")] // or in English
    [InlineData("beef soup", "телешко варено", true, "boiled", "Супа телешко варено | *")]
    [InlineData("french fries", "french fries", false, "fried", "* | Fast foods, potato, french fried*")]
    [InlineData("toast", "препечена филия", false, "toasted", "* | Bread, white, commercially prepared, toasted*")]
    [InlineData("cocoa", "какао", true, "горещо", "* | Milk, chocolate beverage, hot cocoa, homemade")] // how warm it was
    [InlineData("french fries", "пържени картофи", false, "пържени в еър фрайър", "Пържени картофи | *")] // more than the word says
    [InlineData("french fries", "пържени картофи", false, "печени", "Пържени картофи | *")] // cooked another way
    [InlineData("french fries", "пържени картофи", false, "baked", "Пържени картофи | *")]
    [InlineData("boiled beef", "телешко варено", false, "варено", "Супа телешко варено | *")]
    [InlineData("beef soup", "телешко варено", true, "варено", "Супа телешко варено | *")]
    public async Task A_cooking_word_that_is_part_of_the_everyday_word_changes_nothing(string english, string original, bool liquid, string preparation, string expected)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());

        (await MatchAsync(s, english, original, liquid, FoodState.Cooked, preparation)).Should().Match(expected);
    }

    [Theory]
    [InlineData("cocoa powder", "какао на прах", false, FoodState.Cooked)]
    [InlineData("hot cocoa", "какао на прах", false, FoodState.NotApplicable)]
    [InlineData("cocoa", "kakao na prah", true, FoodState.NotApplicable)]
    [InlineData("natural cocoa", "натурално какао", false, FoodState.NotApplicable)]
    [InlineData("homemade cocoa", "домашно какао на прах", false, FoodState.NotApplicable)]
    public async Task Cocoa_powder_stays_the_powder(string english, string original, bool liquid, FoodState state)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());

        (await MatchAsync(s, english, original, liquid, state)).Should().MatchRegex("Cocoa, dry powder|^Какао на прах");
    }

    [Theory]
    [InlineData("protein", "протеин")]
    [InlineData("whey protein", "суроватъчен протеин")]
    [InlineData("whey isolate", "суроватъчен изолат")]
    [InlineData("casein", "казеин")]
    [InlineData("protein", "протеин с вода")]
    [InlineData("protein powder", "протеин")] // the parser's word, not the user's
    [InlineData("cocoa", "топло какао")] // nor its butter
    [InlineData("cocoa", "какао с вода")]
    [InlineData("cocoa", "какао без захар")]
    [InlineData("milk with cocoa", "мляко с какао")]
    [InlineData("instant coffee", "разтворимо кафе")]
    [InlineData("vegetable broth", "зеленчуков бульон")]
    [InlineData("mushroom broth", "гъбен бульон")]
    public async Task A_drink_or_a_broth_is_not_counted_as_what_it_is_made_from(string english, string original)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var item = new ParsedFoodItem(english, original, 300, FoodState.NotApplicable, null, null, new Per100g(20, 0, 0, 0), Liquid: true);

        (await s.Matcher.ResolveAsync(original, [item], default)).Single().Per100.Kcal.Should().BeLessThan(150);
        s.MatchDecider.Calls.SelectMany(c => c).SelectMany(q => q.Candidates).Should().NotContain(c => c.Per100.Kcal > 300 && Regex.IsMatch(c.Name + " " + c.NameBg, "whey|protein|casein|instant|суроватъч|протеин|изолат|казеин|разтворим|бульон|cocoa butter|какаово масло", RegexOptions.IgnoreCase));
        s.MatchDecider.Enabled = false;
        var ranked = (await s.Matcher.ResolveAsync(original, [item], default)).Single();
        ranked.Per100.Kcal.Should().BeLessThan(150);
        (ranked.MatchedName + " " + ranked.MatchedNameEn).Should().NotMatchRegex("(?i)cheese|сирене");
    }

    [Theory]
    [InlineData("chicken soup", "супа с пиле", FoodState.Cooked)]
    [InlineData("chicken soup", "супа с пиле", FoodState.NotApplicable)]
    [InlineData("chicken soup", "супа от пиле", FoodState.Cooked)]
    [InlineData("chicken soup", "супа пиле", FoodState.Cooked)]
    [InlineData("chicken noodle soup", "пилешка супа с фиде", FoodState.Cooked)]
    [InlineData("chicken soup", "chicken soup", FoodState.Cooked)]
    [InlineData("mushroom soup", "гъбена супа", FoodState.Cooked)]
    [InlineData("onion soup", "лучена супа", FoodState.Cooked)]
    public async Task A_weighed_soup_is_not_a_dry_soup_mix(string english, string original, FoodState state)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var item = new ParsedFoodItem(english, original, 200, state, null, null, new Per100g(45, 3, 5, 1), GramsStated: true, Liquid: false);

        await s.Matcher.ResolveAsync(original, [item], default);
        var options = s.MatchDecider.Calls.SelectMany(c => c).SelectMany(q => q.Candidates).ToList();
        options.Should().NotContain(c => c.Per100.Kcal > 250 && Regex.IsMatch(c.Name + " " + c.NameBg, "soup|dry|mix|broth|bouillon|супа|прах|сух|инстант|бульон", RegexOptions.IgnoreCase));

        s.MatchDecider.Enabled = false;
        var ranked = (await s.Matcher.ResolveAsync(original, [item], default)).Single();
        ranked.Per100.Kcal.Should().BeLessThan(150);
    }

    [Theory]
    [InlineData("cocoa butter", "какаово масло", true, "* | Oil, cocoa butter")]
    [InlineData("dry chicken noodle soup mix", "пилешка супа на прах", false, "* | Soup, chicken noodle, dry, mix")]
    [InlineData("dried chicken noodle soup", "dried chicken noodle soup", false, "* | Soup, chicken noodle, dry, mix")]
    [InlineData("dried chicken noodle soup", "изсушена пилешка супа с фиде", false, "* | Soup, chicken noodle, dry, mix")]
    [InlineData("dried onion soup", "dried onion soup", false, "* | Soup, onion, dry, mix")]
    [InlineData("dried onion soup", "изсушена лучена супа", false, "* | Soup, onion, dry, mix")]
    [InlineData("mushroom soup powder", "гъбена супа на прах", false, "Гъбена супа на прах | *")]
    [InlineData("instant potato soup", "инстантна картофена супа", false, "* | Potato soup, instant, dry mix")]
    [InlineData("soup crackers", "soup crackers", false, "* | Crackers, saltines*")]
    [InlineData("soup noodles", "фиде за супа", false, "* | Soup, ramen noodle, any flavor, dry")]
    public async Task Explicit_fats_and_dry_soup_mixes_still_match(string english, string original, bool liquid, string expected)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());

        (await MatchAsync(s, english, original, liquid)).Should().Match(expected);
    }

    [Theory]
    [InlineData("dry chicken soup", "суха пилешка супа", "Soup, chicken noodle, dry, mix")]
    [InlineData("chicken soup powder", "пилешка супа на прах", "Soup, chicken noodle, dry, mix")]
    [InlineData("instant chicken soup", "инстантна пилешка супа", "Soup, chicken noodle, dry, mix")]
    [InlineData("dried chicken noodle soup", "dried chicken noodle soup", "Soup, chicken noodle, dry, mix")]
    [InlineData("dried chicken noodle soup", "изсушена пилешка супа с фиде", "Soup, chicken noodle, dry, mix")]
    [InlineData("freeze-dried chicken noodle soup", "лиофилизирана пилешка супа с фиде", "Soup, chicken noodle, dry, mix")]
    [InlineData("dried onion soup", "изсушена лучена супа", "Soup, onion, dry, mix")]
    [InlineData("dehydrated onion soup", "dehydrated onion soup", "Soup, onion, dry, mix")]
    public async Task Explicit_dry_or_instant_soups_keep_the_dry_mix_on_the_shortlist(string english, string original, string expectedCandidate)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        var item = new ParsedFoodItem(english, original, 20, FoodState.NotApplicable, null, null, new Per100g(350, 10, 60, 5), GramsStated: true, Liquid: false);

        await s.Matcher.ResolveAsync(original, [item], default);
        s.MatchDecider.Calls.Single()[0].Candidates.Should().Contain(c => c.Name == expectedCandidate);

        s.MatchDecider.Enabled = false;
        var ranked = (await s.Matcher.ResolveAsync(original, [item], default)).Single();
        ranked.Per100.Kcal.Should().BeGreaterThan(250, "an explicit dry or instant soup weighed in grams is never a prepared liquid soup");
    }

    [Theory]
    [InlineData("natural honey", "natural honey", true, "estimate")] // no granola with honey
    [InlineData("homemade honey", "домашен мед", false, "* | Honey")]
    [InlineData("homemade chocolate", "домашен шоколад", true, "estimate")] // a drink, not a bar
    [InlineData("homemade protein", "домашен протеин", true, "estimate")] // no soy sauce made from protein
    [InlineData("lemonade", "студена лимонада", true, "* | Lemonade, powder, prepared with water")] // no hard lemonade
    [InlineData("icing sugar", "пудра захар", true, "* | Sugars, powdered")] // by the cup, but no drink
    [InlineData("nuts", "ядки", true, "* | Nuts, mixed nuts, dry roasted*")]
    [InlineData("natural rice", "natural rice", false, "estimate")] // no rice crackers, natural by name
    [InlineData("canned chicken", "canned chicken", false, "* | Chicken, canned, no broth")]
    [InlineData("consomme", "консоме", true, "* | Soup, beef broth, bouillon, consomme, *")]
    public async Task What_was_ruled_out_or_left_out_is_only_what_nobody_meant(string english, string original, bool liquid, string expected)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());

        (await MatchAsync(s, english, original, liquid)).Should().Match(expected);
    }

    [Theory]
    [InlineData("sliced homemade meatballs", "narqzani domashni kyufteta", false, "Domashno|Домашно кюфте от свинско месо")]
    [InlineData("homemade oil", "domashno olio", true, "слънчоглед|sunflower")]
    public async Task Home_made_food_in_Latin_letters_gets_the_options_it_has_in_Cyrillic(string english, string original, bool liquid, string option)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());

        await s.Matcher.ResolveAsync(original, [new ParsedFoodItem(english, original, 100, FoodState.NotApplicable, null, null, new Per100g(999, 0, 0, 0), Liquid: liquid)], default);

        var question = s.MatchDecider.Calls.Single().Single();
        var at = question.Candidates.ToList().FindIndex(c => System.Text.RegularExpressions.Regex.IsMatch(c.NameBg + " " + c.Name, option, System.Text.RegularExpressions.RegexOptions.IgnoreCase));
        at.Should().BeInRange(0, liquid ? 0 : 49);
        if (liquid) question.Item.NameEn.Should().Be("sunflower oil");
    }

    [Theory]
    [InlineData("nuts with honey", "орехи с мед")]
    [InlineData("tomatoes with white cheese", "домати със сирене")]
    [InlineData("tomatoes with feta", "домати със сирене")]
    [InlineData("cabbage with rice", "зеле с ориз")]
    [InlineData("lukanka with lyutenitsa", "луканка с лютеница")]
    [InlineData("mushrooms with cream", "гъби със сметана")]
    [InlineData("baked white cheese", "сирене на фурна")]
    [InlineData("homemade chili", "домашно чили")]
    public async Task Foods_eaten_together_are_not_a_dish_that_has_them(string english, string original)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());

        (await MatchAsync(s, english, original)).Should().NotMatchRegex("Палачинка|Сандвич|Свинско|Пилешко|Макарони|Чушка|чушки");
    }

    [Theory]
    [InlineData("pancake with lyutenitsa and lukanka", "палачнка с лютеница и луканка", "Палачинка с лютеница и луканка | *")] // its first word misspelled
    [InlineData("omelette", "omlet", "Омлет | *")]
    [InlineData("burek", "бюрек", "Бюрек със сирене | *")] // not the stuffed pepper
    [InlineData("omelette", "омлет", "Омлет | *")]
    [InlineData("beef soup with vegetables", "телешко варено", "*елешко варено* | *soup*")]
    public async Task A_dish_named_by_itself_is_found(string english, string original, string expected)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());

        (await MatchAsync(s, english, original)).Should().Match(expected);
    }

    [Theory]
    [InlineData("boiled beef", "варено телешко", FoodState.Cooked)]
    [InlineData("boiled beef", "телешко", FoodState.Cooked)]
    public async Task Boiled_beef_is_not_the_soup(string english, string original, FoodState state)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        s.MatchDecider.Enabled = false;

        var row = (await s.Matcher.ResolveAsync(original, [new ParsedFoodItem(english, original, 200, state, "варено", null, new Per100g(999, 0, 0, 0))], default)).Single();

        row.Per100.Kcal.Should().BeGreaterThan(100);
    }

    [Theory]
    [InlineData("olive, natural", "натурална маслина")]
    [InlineData("natural olives, large", "натурални едри маслини")]
    [InlineData("olive, natural", "натурална стадионна маслина")] // a variety the catalogue doesn't have
    [InlineData("homemade peanut", "домашен фъстък")]
    public async Task A_natural_food_is_not_the_oil_made_from_it(string english, string original)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());

        (await MatchAsync(s, english, original)).Should().NotMatchRegex("(?i)\\boil\\b|олио|масло");
    }

    [Fact]
    public async Task A_plain_food_found_for_a_home_made_one_asks_to_be_checked()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        s.MatchDecider.Enabled = false;
        async Task<Confidence> OfAsync(string english, string original) =>
            (await s.Matcher.ResolveAsync(original, [new ParsedFoodItem(english, original, 100, FoodState.NotApplicable, null, null, new Per100g(999, 0, 0, 0))], default)).Single().Confidence;

        (await OfAsync("homemade pumpkin pastry", "домашен тиквеник")).Should().Be(Confidence.Medium);
        (await OfAsync("homemade pitka bread", "домашна питка")).Should().Be(Confidence.High); // an everyday word
        (await OfAsync("homemade brownie", "домашно брауни")).Should().Be(Confidence.High); // home-made by name
    }

    [Theory]
    [InlineData("sliced homemade bread", "нарязан домашен хляб", "* | Bread, white, commercially prepared")]
    [InlineData("chopped homemade salad", "нарязана домашна салата", "estimate")]
    [InlineData("sliced homemade pumpkin pastry", "нарязан домашен тиквеник", "Тиквеник | *")]
    [InlineData("sliced homemade hummus", "нарязан домашен хумус", "Хумус, домашен | *")]
    public async Task A_cutting_word_and_home_made_together_are_both_left_out(string english, string original, string expected)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());

        (await MatchAsync(s, english, original)).Should().Match(expected);
    }

    [Theory]
    [InlineData("Домашна салата", "homemade salad", "домашна салата")]
    [InlineData("Домашни яйца", "homemade eggs", "домашни яйца")]
    [InlineData("Домашна лютеница", "homemade lyutenitsa", "домашна лютеница")]
    [InlineData("Домашна салата", "homemade salad", "domashna salata")]
    [InlineData("Тиквеник", "pumpkin pastry", "тиквеник")] // the shared dish has the same name
    [InlineData("Тиквеник", "homemade pumpkin pastry", "домашен тиквеник")]
    [InlineData("Тиквеник", "sliced homemade pumpkin pastry", "нарязан домашен тиквеник")]
    [InlineData("Нарязан тиквеник", "sliced pumpkin pastry", "нарязан тиквеник")]
    [InlineData("Домашна наденица", "sliced homemade sausage", "нарязана домашна наденица")] // before the plain sausage
    [InlineData("Домашен хляб", "sliced homemade bread", "нарязан домашен хляб")]
    [InlineData("Шунка", "sliced homemade ham", "нарязана домашна шунка")] // before a shared sliced ham
    [InlineData("Domashen bob", "homemade beans", "domashen bob")]
    public async Task The_accounts_own_food_of_exactly_that_name_wins(string own, string english, string original)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        await using var other = new UserScope(fixture, await fixture.CreateUserAsync());
        var mine = await s.Foods.CreateManualAsync(own, null, new Per100g(123, 1, 2, 3), null, share: false, default);
        var item = new ParsedFoodItem(english, original, 100, FoodState.NotApplicable, null, null, new Per100g(999, 0, 0, 0));

        foreach (var withDecider in new[] { false, true })
        {
            s.MatchDecider.Enabled = withDecider;
            var row = (await s.Matcher.ResolveAsync(original, [item], default)).Single();
            (row.FoodItemId, row.Confidence).Should().Be((mine.Id, Confidence.High));
        }

        s.MatchDecider.Calls.Should().BeEmpty("there is nothing to ask");
        other.MatchDecider.Enabled = false;
        (await other.Matcher.ResolveAsync(original, [item], default)).Single().FoodItemId.Should().NotBe(mine.Id);
    }

    [Theory]
    // Said to be cooked, so the raw or dry food of that name isn't what was eaten.
    [InlineData("Пилешко филе", "grilled chicken breast", "пилешко филе", FoodState.Cooked, "на скара", false)]
    [InlineData("Пилешко филе", "chicken breast", "пилешко филе", FoodState.Cooked, null, false)]
    [InlineData("Ориз", "boiled rice", "ориз", FoodState.Cooked, "сварен", false)]
    [InlineData("Картофи", "fried potatoes", "картофи", FoodState.Cooked, "пържени", false)]
    [InlineData("Яйца", "fried eggs", "яйца", FoodState.Cooked, "пържени", false)]
    // The parser's own guess at the state, cutting, or a preparation the food's name has too, change nothing.
    [InlineData("Пилешко филе", "chicken breast", "пилешко филе", FoodState.Raw, null, true)]
    [InlineData("Ориз", "rice", "ориз", FoodState.Cooked, null, true)]
    [InlineData("Кашкавал", "kashkaval", "кашкавал", FoodState.NotApplicable, "настърган", true)]
    [InlineData("Картофи на фурна", "roasted potatoes", "картофи на фурна", FoodState.Cooked, "на фурна", true)]
    [InlineData("Пилешко филе на скара", "grilled chicken breast", "пилешко филе на скара", FoodState.Cooked, "grilled", true)]
    [InlineData("Пиле с картофи", "chicken with potatoes", "пиле с картофи", FoodState.Cooked, null, true)]
    public async Task An_own_food_of_that_name_gives_way_to_a_preparation_it_does_not_have(string own, string english, string original, FoodState state, string? preparation, bool wins)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        s.MatchDecider.Enabled = false;
        var mine = await s.Foods.CreateManualAsync(own, null, new Per100g(own == "Ориз" ? 355 : 123, 1, 2, 3), null, share: false, default);
        var item = new ParsedFoodItem(english, original, 100, state, preparation, null, new Per100g(999, 0, 0, 0));

        ((await s.Matcher.ResolveAsync(original, [item], default)).Single().FoodItemId == mine.Id).Should().Be(wins);
    }

    [Fact]
    public async Task An_own_food_whose_name_says_more_does_not_take_over_a_dish()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        await s.Foods.CreateManualAsync("Тиквеник без захар", null, new Per100g(123, 1, 2, 3), null, share: false, default);

        (await MatchAsync(s, "pumpkin pastry", "тиквеник")).Should().StartWith("Тиквеник | ");
    }

    [Fact]
    public async Task Natural_chocolate_with_something_in_it_is_not_milk_chocolate()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());

        (await MatchAsync(s, "dark chocolate with hazelnuts", "натурален шоколад с лешници")).Should().NotContainEquivalentOf("млеч").And.NotContainEquivalentOf("milk");
    }

    [Theory]
    [InlineData("cabbage rolls", "сарми", "Зелеви сарми с кайма и ориз | *")]
    [InlineData("stuffed cabbage rolls with minced meat", "зелеви сърми с кайма", "Зелеви сарми с кайма и ориз | *")]
    [InlineData("pork with cabbage", "свинско със зеле", "Свинско със зеле и ориз | *")]
    [InlineData("roasted chicken with potatoes", "пиле с картофи на фурна", "Пиле с картофи | *")]
    [InlineData("pumpkin pastry", "тиквеник", "Тиквеник | *")]
    [InlineData("pancakes with chocolate", "палачинки с шоколад", "Палачинка с течен шоколад | *")]
    [InlineData("panagyurishte-style eggs", "яйца по панагюрски", "Яйца по панагюрски | *")]
    public async Task A_common_dish_has_a_food_of_its_own(string english, string original, string expected)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());

        (await MatchAsync(s, english, original)).Should().Match(expected);
    }

    [Fact]
    public async Task A_name_with_every_word_comes_before_a_shorter_dish()
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        s.Db.FoodItems.Add(new FoodItem { Name = "Cream of potato soup", NameBg = "Картофена крем супа", Source = FoodSource.Reference, KcalPer100g = 109, Brand = "Кухня", Category = FoodCategory.Dishes });
        await s.Db.SaveChangesAsync();

        // With a typo in the Bulgarian the English decides, and "Potato soup" lacks a word the user wrote.
        (await MatchAsync(s, "potato cream soup", "каттофена крем супа")).Should().StartWith("Картофена крем супа");
    }

    [Theory]
    [InlineData("kebapche", "kebap4eta")]
    [InlineData("kebapche", "кебапче")]
    [InlineData("lukanka, dry cured sausage", "lukanka")]
    [InlineData("lukanka sausage", "луканкова наденица")]
    [InlineData("minced meat", "кайма")]
    public async Task A_food_is_not_the_dish_it_is_served_in(string english, string original)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());

        (await MatchAsync(s, english, original)).Should().NotMatchRegex("Хот дог|Сандвич|Палачинка|Принцеса|Лазаня|сарми");
    }

    [Theory]
    [InlineData("пастицио")]
    [InlineData("pastitsio")]
    public async Task A_dish_whose_translation_starts_with_what_is_in_it_keeps_its_own_name(string typed)
    {
        await using var s = new UserScope(fixture, await fixture.CreateUserAsync());
        s.Db.FoodItems.Add(new FoodItem { Name = "Pasta baked with minced meat (pastitsio)", NameBg = "Пастицио", Source = FoodSource.Reference, KcalPer100g = 130 });
        await s.Db.SaveChangesAsync();

        (await MatchAsync(s, "pastitsio", typed)).Should().StartWith("Пастицио | Pasta");
    }
}

using FluentAssertions;
using Plate.Core.Nutrition;

namespace Plate.Core.Tests;

/// <summary>The raw or cooked status shown with a food's name comes from the name itself (SPEC 6.1).</summary>
public class FoodStatesTests
{
    [Theory]
    [InlineData("Chicken, broiler or fryers, breast, skinless, boneless, meat only, raw", FoodState.Raw)]
    [InlineData("Chicken, broiler or fryers, breast, skinless, boneless, meat only, cooked, braised", FoodState.Cooked)]
    [InlineData("Bananas, raw", FoodState.Raw)]
    [InlineData("Rice, white, long-grain, regular, enriched, cooked", FoodState.Cooked)]
    [InlineData("Egg, whole, cooked, hard-boiled", FoodState.Cooked)]
    [InlineData("Beef, tripe uncooked, raw", FoodState.Raw)]
    [InlineData("Apples, raw, without skin, cooked, boiled", FoodState.Cooked)]
    [InlineData("Пилешко филе (гърди), без кожа и кост, сурово", FoodState.Raw)]
    [InlineData("Телешко бонфиле за печене, сурово", FoodState.Raw)]
    [InlineData("Ориз, бял, варен", FoodState.Cooked)]
    [InlineData("Пилешки гърди, на скара", FoodState.Cooked)]
    [InlineData("Картофи, печени", FoodState.Cooked)]
    [InlineData("Яйца, сварени", FoodState.Cooked)]
    public void The_name_says_the_state(string name, FoodState expected) =>
        FoodStates.FromName(name).Should().Be(expected);

    [Theory]
    [InlineData("Strawberries, frozen, unsweetened")]
    [InlineData("Beverages, Kiwi Strawberry Juice Drink")]
    [InlineData("Сушени кайсии")]
    [InlineData("Кисело мляко, 2%")]
    [InlineData("Суроватъчен протеин")]
    [InlineData("Сметана за готвене")]
    [InlineData("Oats")]
    [InlineData("")]
    [InlineData(null)]
    public void A_name_without_a_state_has_none(string? name) =>
        FoodStates.FromName(name).Should().Be(FoodState.NotApplicable);

    [Fact]
    public void The_bulgarian_name_answers_when_the_english_one_does_not() =>
        FoodStates.FromName("Bulgarian meatballs (kyufte)", "Кюфтета на скара").Should().Be(FoodState.Cooked);

    [Fact]
    public void The_english_name_wins_when_both_say_a_state() =>
        FoodStates.FromName("Spinach, raw", "Спанак, варен").Should().Be(FoodState.Raw);
}

public class MeatStatesTests
{
    [Theory]
    [InlineData("chicken breast", "chicken breast")]
    [InlineData("Chicken, broilers or fryers, breast, meat only, cooked, roasted", "chicken breast")]
    [InlineData("пилешко филе", "chicken breast")]
    [InlineData("Пилешки гърди, без кост и кожа, сурови", "chicken breast")]
    [InlineData("пилешко бутче", "chicken thigh")]
    [InlineData("chicken thigh fillet", "chicken thigh")]
    [InlineData("пуешко филе", "turkey breast")]
    [InlineData("Turkey, retail parts, breast, meat only, raw", "turkey breast")]
    [InlineData("ground beef", "ground beef")]
    [InlineData("ground beef, 80/20", "ground beef")]
    [InlineData("minced beef", "ground beef")]
    [InlineData("Beef, ground, 80% lean meat / 20% fat, raw", "ground beef")]
    [InlineData("Beef, ground, 80% lean meat / 20% fat, crumbles, cooked, pan-browned", "ground beef")]
    [InlineData("Beef, ground, unspecified fat content, cooked", "ground beef")]
    [InlineData("Телешка кайма", "ground beef")]
    [InlineData("Телешка кайма (20% мазнини), надробена, запържена", "ground beef")]
    [InlineData("говежда кайма", "ground beef")]
    [InlineData("Pork, fresh, ground, raw", "ground pork")]
    [InlineData("свинска кайма", "ground pork")]
    [InlineData("Turkey, ground, 93% lean, 7% fat, pan-broiled crumbles", "ground turkey")]
    [InlineData("пуешка кайма", "ground turkey")]
    [InlineData("Chicken, ground, raw", "ground chicken")]
    [InlineData("пилешка кайма", "ground chicken")]
    [InlineData("Lamb, ground, cooked, broiled", "ground lamb")]
    [InlineData("агнешка кайма", "ground lamb")]
    [InlineData("Chicken breast, roll, oven-roasted", null)]
    [InlineData("Chicken breast tenders, breaded, uncooked", null)]
    [InlineData("ПУШЕНО ПИЛЕШКО ФИЛЕ слайс", null)]
    [InlineData("САНДВИЧ Пилешко филе с пармезан", null)]
    [InlineData("Beef, ground, 80% lean meat / 20% fat, patty, cooked, broiled", null)]
    [InlineData("Beef, ground, 80% lean meat / 20% fat, loaf, cooked, baked", null)]
    [InlineData("Beef, ground, patties, frozen, cooked, broiled", null)]
    [InlineData("ON THE BORDER, soft taco with ground beef, cheese and lettuce", null)]
    [InlineData("Fast foods, nachos, with cheese, beans, ground beef, and tomatoes", null)]
    [InlineData("Sausage, pork, chorizo, link or ground, raw", null)]
    [InlineData("Luncheon meat, pork with ham, minced, canned, includes Spam (Hormel)", null)]
    [InlineData("Beef and pork, ground, raw", null)]
    [InlineData("ground pork/beef mix", null)]
    [InlineData("Кайма от свинско и говеждо месо", null)]
    [InlineData("Кайма смес", null)]
    [InlineData("Кисело мляко с каймак 4%", null)]
    [InlineData("Кайма с кашкавал за принцеси", null)]
    [InlineData("Телешки кюфтета", null)]
    [InlineData("Филе от сьомга", null)]
    [InlineData("свинско филе", null)]
    public void Knows_the_cuts_and_ground_meats_weighed_raw_or_cooked(string name, string? cut) =>
        FoodStates.Meat(name).Should().Be(cut);

    [Theory]
    [InlineData("Chicken breast", true)]
    [InlineData("Chicken fillet, boneless, skinless", true)]
    [InlineData("Ground beef, 80% lean", true)]
    [InlineData("minced pork", true)]
    [InlineData("Пилешко филе", true)]
    [InlineData("Пилешки бутчета без кост, с кожа", true)]
    [InlineData("Телешка кайма 20% мазнини, прясна", true)]
    [InlineData("Пресни пилешки гърди", true)]
    [InlineData("Пилешко филе, замразено", true)]
    [InlineData("Chicken breast, frozen", true)]
    [InlineData("Ground beef, fat free", true)]
    [InlineData("Телешка кайма, обезмаслена", true)]
    [InlineData("Chicken breast curry", false)]
    [InlineData("Пилешко филе по ловджийски", false)]
    [InlineData("Пилешко филе със сметана", false)]
    [InlineData("Телешка кайма болонезе", false)]
    [InlineData("Пилешко филе Градус", false)] // may be raw, but the name is no longer only the cut
    [InlineData("Свинска пържола", false)] // not a cut the app asks about
    [InlineData("", false)]
    [InlineData(null, false)]
    public void A_plain_meat_is_the_cut_and_nothing_more(string? name, bool plain) =>
        FoodStates.IsPlainMeat(name).Should().Be(plain);

    [Theory]
    [InlineData("Beef, ground, 80% lean meat / 20% fat, raw", null, 80)]
    [InlineData("Beef, ground, 93% lean meat /7% fat, crumbles, cooked, pan-browned", null, 93)]
    [InlineData("Pork, ground, 84% lean / 16% fat, raw", null, 84)]
    [InlineData("Turkey, ground, 85% lean, 15% fat, pan-broiled crumbles", null, 85)]
    [InlineData("Turkey, ground, fat free, raw", null, 100)]
    [InlineData("ground beef, 80/20", null, 80)]
    [InlineData("90/10 ground beef", null, 90)]
    [InlineData("85% lean ground beef", null, 85)]
    [InlineData("ground beef 15% fat", null, 85)]
    [InlineData("Телешка кайма (20% мазнини), сурова", null, 80)]
    [InlineData("Телешка кайма (70/30), запържена на тиган", null, 70)]
    [InlineData("Пуешка кайма, обезмаслена, сурова", null, 100)]
    [InlineData("Beef, ground, unspecified fat content, cooked", null, null)]
    [InlineData("Pork, fresh, ground, raw", null, null)]
    [InlineData("Телешка кайма", null, null)]
    [InlineData("Beef, ground", "Телешка кайма (15% мазнини), сурова", 85)]
    [InlineData("Кайма смес 60/40", null, null)]
    public void Reads_lean_percentage_from_ground_meat_names(string name, string? nameBg, int? expected) =>
        FoodStates.LeanPercent(name, nameBg).Should().Be(expected);

    [Theory]
    [InlineData("Пилешко филе", FoodState.Raw)]
    [InlineData("Chicken, breast, boneless, skinless, raw", FoodState.Raw)]
    [InlineData("Chicken, broilers or fryers, breast, meat only, cooked, roasted", FoodState.Cooked)]
    [InlineData("Печено пилешко филе", FoodState.Cooked)]
    [InlineData("Chicken, broiler, rotisserie, BBQ, breast, meat only", FoodState.Cooked)]
    public void A_plain_cut_that_says_no_state_is_raw(string name, FoodState state) =>
        FoodStates.OfMeat(name, null).Should().Be(state);

    [Theory]
    [InlineData("пилешко филе сурово", true)]
    [InlineData("raw chicken breast", true)]
    [InlineData("chicken breast grilled", false)]
    [InlineData("пилешко филе на скара", false)]
    [InlineData("пилешко филе", false)]
    public void Only_a_raw_word_says_when_meat_was_weighed(string typed, bool raw) =>
        FoodStates.StatesRaw(typed).Should().Be(raw);

    [Theory]
    [InlineData("basmati rice, dry", true)]
    [InlineData("pasta, uncooked", true)]
    [InlineData("basmati rice, cooked", false)]
    [InlineData("rice", false)]
    public void The_English_name_counts_only_for_dry(string nameEn, bool dry) =>
        FoodStates.SaysDry(nameEn).Should().Be(dry);

    [Theory]
    [InlineData("Фъстъчена паста")]
    [InlineData("Лешникова паста")]
    [InlineData("Суха паста Балкан")]
    [InlineData("Оризов оцет")]
    [InlineData("Rice vinegar")]
    public void Pastes_cakes_and_vinegar_are_not_dry_staples(string name) =>
        FoodStates.Staple(name).Should().BeNull();

    [Theory]
    [InlineData("басмати ориз сготвен", "basmati rice, cooked", FoodState.Cooked)]
    [InlineData("сварен басмати ориз", "basmati rice", FoodState.Cooked)]
    [InlineData("ориз басмати", "basmati rice, dry", FoodState.Raw)]
    [InlineData("ориз басмати сух", "basmati rice", FoodState.Raw)]
    [InlineData("басмати ориз", "basmati rice, cooked", FoodState.NotApplicable)]
    public void Stated_state_reads_explicit_cooked_or_dry_words(string typed, string? nameEn, FoodState expected) =>
        FoodStates.StatedState(typed, nameEn).Should().Be(expected);
}

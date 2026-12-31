# Matcher benchmark cases

Input for `feedback matchbench` (SPEC 11). Each line is one entry with its parsed items and which catalogue foods are right for each.

- `cases.jsonl`: the development set, 231 items. Tune against this one.
- `held-out-families.jsonl`: 39 items from food families the development set doesn't use (Bulgarian plurals and inflected forms, transliterated Bulgarian, fat-level and flavour variants, brands, absent dishes). It was written after the identity and variant ranking changes, so nothing has been tuned on it. Keep it that way: don't change the matcher to fix one of its misses. A fix for one of them needs new cases to check against.

## Run without credit

With the matcher off the run needs no OpenRouter key. Point it at a disposable database with the normal seed (the app migrates and seeds it on start), not the dev database, and use the same catalogue for every revision you compare:

```sh
export ConnectionStrings__Default="Host=127.0.0.1;Port=<port>;Database=postgres;Username=postgres"
for corpus in cases held-out-families; do
  dotnet run --project src/Plate.Web -- feedback matchbench --models off < "tools/matchbench/${corpus}.jsonl"
done
```

Results on the local seed, matcher off, 2026-11-22. Before the identity and variant changes, development 84/107 (83 of 106 selections right, 1 of 10 absent foods declined) and held-out 33/39. After them (`ff50629`), development 97/107 (85 of 95 right, 10 of 10 declined) and held-out 34/39. The held-out misses left are light sour cream for plain, baby zucchini, turkey bacon, and "boza" and "lukanka" typed in Latin letters, which the search doesn't reach.

2026-11-25, after the Cyrillic reading of Latin-script Bulgarian (QA 2026-11-24 M4), matcher off, same seed for both: nine transliterated cases were added to the development set first (c97 to c105). Development, before (`c6a671e`) and after: 92 of 103 selections right, 10 of 10 absent foods declined, the same answer on every item. The parser's English names already reach eight of the nine new cases; "pastarma" still misses, as the reading gives "а" where the name has "ъ". Held-out: 26 of 29 selections right and 2 required matches declined before, 28 of 31 right and none declined after, 8 of 8 absent foods declined both times. "boza" and "lukanka" are now found, and nothing got worse.

2026-11-25, after poultry weighed raw or cooked and deli and rotisserie meat counted as niche (QA 2026-11-24 M7), matcher off, same seed for both: two grilled chicken cases were added first (c106, c107). Development 92 of 105 selections right before, 96 after (c106, c107, c29 and c93 now right, nothing worse); held-out unchanged at 28 of 31.

2026-11-25, after brands compared with spaces ignored (QA 2026-11-24 M3), matcher off, same seed for both: "кроасан 7days" was added first (c108). It went from wrong (an unbranded croissant) to a 7 Days croissant; every other item gave the same answer. Development 92 to 93 of 104 right; held-out unchanged.

2026-12-21, after unspecified cooking oil defaulted to sunflower oil (c109 to c112 added: "oil", "vegetable oil", "cooking oil" and Bulgarian "олио" parsed as "vegetable oil"), matcher off on the local seed: all four new cases went from wrong (oat oil, palm kernel oil, ENOVA diglyceride oil and palm kernel oil) to sunflower oil at rank 1; c23 ("зехтин") and c24 ("олио") stayed rank 1 right; held-out unchanged at 28 of 31 selections right and 8 of 8 absent declined.

2026-12-21, after a retry without cutting words (c201 to c205 added: grated kashkaval, diced onion, chopped tomatoes, sliced cucumber and grated halloumi, which the catalogue lacks), matcher off, same seed for both, compared with `caca316`, which has neither this nor the sunflower oil default. Development 89 of 103 selections right and 12 required matches declined before, 97 of 107 and 8 after: c109 to c112 and c201 to c204 went from wrong to right, c205 stays declined with the other 10 absent foods, and every other item gave the same answer. Held-out unchanged.

2026-12-21, after the table of everyday words and the shortlist that always holds the ranking's best foods (c301 to c325 added first: bare words and plurals in both languages, "vegetable oil" for "масло", cut everyday foods, a word more that turns the default off, and vague words), matcher off, same seed for both, compared with `f363b62`. Development 101 of 129 selections right, 11 required matches declined and 11 of 16 absent foods declined before; 121 of 127, 8 and 16 of 16 after. Nothing that was right went wrong. Four older cases became right: c15 ("пилешко филе"), c32 ("avocado"), the milk in c92 and the yogurt in c95. Held-out: 28 to 31 of 31 right, 8 of 8 absent declined both times. The three that changed, sour cream, zucchini and bacon, are common words that belong in any such table; they were not used to choose its foods, but they no longer measure anything the table doesn't decide.

The seed lacks the private reference foods, so here "сирене", "извара" and "кисело мляко" are tested through their USDA stand-ins, and "кашкавал" through the ranking.

2026-12-22, the same change with the production decision model, on a copy of the live shared catalogue, three repeats with the same answers each time. Final accuracy at `f363b62` and after: development 81.0 and 94.8%, held-out 97.4 and 100%, nothing worse.

2026-12-28, after 5,534 more Open Food Facts products and 1,935 private foods from makers' and chains' own pages, matcher off. c401 to c422 were added first (brands typed and not typed, chain dishes, cut and grilled everyday foods). Kinder Bueno (c68) and gnocchi (held-39) used to be absent foods and are in the catalogue now, so those two expect them; that changes the answer key, not the matcher. Development with the matcher at `ebf0e9d`: 143 of 149 selections right and 18 of 18 absent foods declined on the old seed, 147 of 160 and 13 of 18 on the new one. With makers' foods ranked behind plain ones, "зеро" read as a variant, the everyday food instead of a maker's cut product, chain dishes that need their own name, and rows for grilled chicken breast, doner and sushi: 150 of 155 and 18 of 18. "нарязан лук" (c422) is wrong in all three: USDA's frozen chopped onion has both words. Held-out went from 31 of 31 to 31 of 32 with the new seed, with either matcher: "lukanka" typed in Latin letters now meets a private lukanka-style salami. It is left as it is.

2026-12-30, after brands read in both alphabets and by their English name, "home-made" and "natural" left out when no food has them by name, dishes that no longer stand in for what is in them, and 57 common dishes in the seed, matcher off, on a copy of the live shared catalogue. c501 to c542 were added first: brands and everyday words (c501 to c519), dishes with four plain foods as guards (c520 to c540), and two foods the new dishes had displaced (c541, c542). Before the dishes were seeded, 14 of the 21 cases c520 to c540 had no right food. With the new seed for both matchers, development went from 194 to 212 of 217 items right and nothing got worse; held-out stayed at 38 of 39. With only the public seed, development went from 188 to 204. The five still wrong are older cases: c36, c53, c93, c101 and c422. This was not measured with the decision model.

These sets don't show a food losing its own name or a dish answering for its ingredients, so more inputs were made from the catalogue and the everyday words, and compared with the matcher before the change:

- 345 foods with "home-made", "natural" or their Bulgarian in a name, by that name (414 lookups, some with the words in spoken order): 401 find themselves before, 400 after.
- 260 of those names typed in Latin letters: 193 before, 228 after, none lost.
- 900 random foods with "with", "for" or brackets in a name: 890 both times.
- 800 pairs of foods joined by "с", with their English: 12 answers are one of the new dishes, each of which is mostly those two foods ("спанак с ориз"). Before the "with" rule covered pairs, "орехи с мед" was a pancake.
- 780 combinations of the everyday words: only "сарми" gives one of the dishes.

2026-12-31, after a drink no longer became its powder, a soup its broth or an everyday food a kind nobody typed, after a cooking word that is part of an everyday word stopped turning it off, and with seven more common dishes in the seed, matcher off, on a copy of the live shared catalogue. c601 to c614 were added first. A case can now say that its item is a drink or a soup (`liquid`) and how it was cooked (`preparation`), both of which the parser gives and the matcher reads. Main before this change is compared with it on the same foods:

- Development: 216 and 226 of 231 right. The ten are all new cases, and every older one gives the same food.
- Held out: 38 of 39 both times, the same foods.
- 398 items from real entries, 19 of them drinks or soups and 29 with a preparation: two get a closer food and the rest the same. Without the preparations this replay showed no difference at all, so earlier replays missed what depends on them.

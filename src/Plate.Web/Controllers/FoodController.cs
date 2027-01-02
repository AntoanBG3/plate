using Plate.Core.Text;
using Plate.Web.Features.Localization;
using Plate.Core.Domain;
using Plate.Core.Nutrition;
using Plate.Core.Speech;
using Plate.Web.Features;
using Plate.Web.Features.Feedback;
using Plate.Web.Features.Food;
using Plate.Web.Features.Profile;
using Plate.Web.ViewModels;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Plate.Web.Controllers;

[Route("food")]
public class FoodController(
    FoodLogService log,
    SavedMealService savedMeals,
    FoodItemService foods,
    RepeatLoggingService repeat,
    LabelScanService labels,
    DictationService dictation,
    ManualFoodService manualFoods,
    ParseRunService parseRuns,
    RecipeService recipes,
    NutritionTargets targets,
    ProfileService profiles,
    UserTime userTime,
    Plate.Web.Data.ICurrentUser currentUser,
    Localizer localizer,
    TimeProvider time) : Controller
{
    private static readonly string[] Tabs = ["text", "barcode", "search", "recent", "manual"];

    /// <summary>Which of the review's foods count in ml, read when the page is shown (SPEC 4).</summary>
    private async Task<ConfirmViewModel> WithUnitsAsync(ConfirmViewModel draft, CancellationToken ct) =>
        draft with { Foods = await foods.ReviewFoodsAsync(draft.Items.Select(i => i.FoodItemId).OfType<int>(), ct) };

    [HttpGet("")]
    public async Task<IActionResult> Index(DateOnly? date, CancellationToken ct)
    {
        var today = await profiles.TodayAsync(ct);
        if (date is { } asked && !FoodDays.IsOpenable(asked, today))
        {
            return Redirect("/food"); // future days and ancient ones can't be opened (SPEC 7)
        }

        var shown = date ?? today;
        var day = await log.DayAsync(shown, ct);
        DailyTargets? dayTargets;
        DateOnly? start = null;
        if (shown == today)
        {
            dayTargets = await targets.ForTodayAsync(ct);
        }
        else
        {
            (dayTargets, start) = await targets.ForDateAsync(shown, ct);
        }

        var week = shown == today && dayTargets is not null ? await log.WeekCardAsync(today, dayTargets, ct) : null;
        var previous = await log.DayAsync(shown.AddDays(-1), ct);
        var hidden = (await profiles.GetAsync(ct)).HiddenFeatures;
        var showNotes = hidden.Enabled(HiddenFeatures.DayNotes);
        var now = await DefaultMealAsync();
        var fits = shown == today && hidden.Enabled(HiddenFeatures.FitsLeft) && dayTargets?.Kcal is { } target
            ? await log.FitsNowAsync(day, target, dayTargets.ProteinG, now, ct)
            : [];
        return View(new FoodDayViewModel(day, today, dayTargets, week, start, previous, await parseRuns.PhotosAvailableAsync(ct),
            showNotes, showNotes ? await log.NoteAsync(shown, ct) : null, fits.Select(f => new RecentRowModel(f, today, now)).ToList()));
    }

    [HttpPost("day")]
    public async Task<IActionResult> SaveDay(DateOnly date, string? note, bool incomplete, CancellationToken ct)
    {
        if (!ModelState.IsValid) return BadRequest();
        if (await log.SaveDayAsync(date, note, incomplete, ct)) await targets.DayCountChangedAsync(date, ct);
        return Request.Headers.ContainsKey("HX-Request") ? NoContent() : Redirect($"/food?date={date:yyyy-MM-dd}");
    }

    [HttpGet("add")]
    public async Task<IActionResult> Add(DateOnly? date, Meal? meal, string? tab, string? q, bool off, CancellationToken ct, string? text = null, int? from = null, Guid? draft = null, FoodCategory? category = null, string? sort = null)
    {
        var today = await profiles.TodayAsync(ct);
        if (date is { } asked && !FoodDays.IsOpenable(asked, today))
        {
            return Redirect("/food");
        }

        var d = date ?? today;
        var m = meal ?? await DefaultMealAsync();
        tab = Tabs.Contains(tab) ? tab! : "text";

        var mostProtein = sort == FoodAddViewModel.ProteinSort;
        var local = tab == "search" ? await foods.SearchForPickerAsync(q ?? "", 20, ct, category: category, mostProtein: mostProtein) : [];
        var offResults = tab == "search" && off && !string.IsNullOrWhiteSpace(q) ? await foods.SearchOpenFoodFactsAsync(q, ct) : null;
        if (mostProtein && offResults is not null)
        {
            offResults = offResults with { Products = offResults.Products.OrderByDescending(p => FoodMath.ProteinPer100Kcal(p.Per100)).ToList() };
        }

        var recents = tab == "recent" ? await log.RecentsAsync(today, m, ct) : [];
        var saved = tab == "recent" ? await savedMeals.ListAsync(ct) : [];
        var recipeList = tab == "recent" ? await recipes.ListAsync(ct) : null;
        var labelAvailable = tab == "manual" && await labels.IsAvailableAsync(ct);
        var voiceAvailable = tab == "text" && await dictation.IsAvailableAsync(ct);
        var lastGrams = local.Count > 0 ? await repeat.LastAmountsAsync(local.Select(f => f.Id).ToList(), ct) : null;
        var initialText = tab == "manual" && text is { Length: > 0 } ? text[..Math.Min(text.Length, Dictation.MaxTextLength)]
            : tab == "text" && (from is not null || draft is not null) ? await parseRuns.ReviewTextAsync(from, draft, ct)
            : null;
        return View(new FoodAddViewModel(d, m, tab, initialText, null, q, local, offResults, recents, saved, labelAvailable, lastGrams, Recipes: recipeList,
            VoiceAvailable: voiceAvailable, Category: category, PhotoAvailable: tab == "text" && await parseRuns.PhotosAvailableAsync(ct), MostProtein: mostProtein));
    }

    /// <summary>
    /// Foods from the account's own log that match the one food being typed on the Type tab (SPEC 5.10), drawn as Recent
    /// rows under the text. Empty for anything else. Reads only.
    /// </summary>
    [HttpGet("add/suggest")]
    public async Task<IActionResult> Suggest(DateOnly date, Meal meal, string? text, CancellationToken ct)
    {
        var today = await profiles.TodayAsync(ct);
        var foods = FoodDays.IsOpenable(date, today) && Enum.IsDefined(meal) && text is { Length: <= Dictation.MaxTextLength }
            ? await log.TypedSuggestionsAsync(text, today, meal, ct)
            : [];
        return PartialView("_TypeSuggestions", new TypeSuggestionsModel(foods, date, meal));
    }

    [HttpPost("parse")]
    [EnableRateLimiting(RateLimits.AiParse)]
    public async Task<IActionResult> Parse(DateOnly date, Meal meal, string? text, CancellationToken ct)
    {
        text = text?.Trim() ?? "";
        if (text.Length is 0 or > Dictation.MaxTextLength)
        {
            return View("Add", new FoodAddViewModel(date, meal, "text", text, new LocalText("Write what you ate, up to 1000 characters."), null, [], null, [], [],
                VoiceAvailable: await dictation.IsAvailableAsync(ct), PhotoAvailable: await parseRuns.PhotosAvailableAsync(ct)));
        }

        var draft = await parseRuns.CreateReviewAsync(date, meal, text, ct);
        if (draft.Items.Count == 0)
        {
            return View("Add", new FoodAddViewModel(date, meal, "text", text, draft.Warning ?? new LocalText("Couldn't read that."), null, [], null, [], [],
                VoiceAvailable: await dictation.IsAvailableAsync(ct), PhotoAvailable: await parseRuns.PhotosAvailableAsync(ct)));
        }

        var url = Url.Action(nameof(Review), new { id = draft.RequestId, run = draft.ParseRunId })!;
        if (Request.Headers["HX-Request"] == "true")
        {
            Response.Headers["HX-Push-Url"] = url;
            return View("Confirm", await WithUnitsAsync(draft, ct));
        }
        return Redirect(url);
    }

    /// <summary>Reads the foods on a photo of a meal and answers with the address of Check foods for them (SPEC 6.10).</summary>
    [HttpPost("photo")]
    [EnableRateLimiting(RateLimits.AiPhoto)]
    // Above the 1 MB request limit (SPEC 9): one photo the phone shrank to under 2 MB.
    [RequestSizeLimit(3 * 1024 * 1024)]
    public async Task<IActionResult> Photo(DateOnly date, Meal meal, string? note, IFormFile? photo, CancellationToken ct)
    {
        if (!await parseRuns.PhotosAvailableAsync(ct))
        {
            return NotFound();
        }

        if (photo is null || photo.Length == 0)
        {
            throw new ValidationException("Attach a photo (JPEG, PNG or WebP).");
        }

        if (photo.Length > MealPhotos.MaxBytes)
        {
            throw new ValidationException("That photo is too large.");
        }

        using var buffer = new MemoryStream((int)photo.Length);
        await photo.CopyToAsync(buffer, ct);
        var bytes = buffer.ToArray();
        var type = ImageSniffer.ContentType(bytes) ?? throw new ValidationException("Attach a photo (JPEG, PNG or WebP).");
        bytes = ImageMetadata.Strip(bytes, type) ?? throw new ValidationException("Attach a photo (JPEG, PNG or WebP).");
        note = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        var draft = await parseRuns.CreatePhotoReviewAsync(date, meal, new LabelImage(bytes, type), note is { Length: > Dictation.MaxTextLength } ? note[..Dictation.MaxTextLength] : note, ct);
        return draft.Items.Count == 0
            ? throw new ValidationException(draft.Warning ?? new LocalText("Couldn't read the photo. Try again or describe the meal in words."))
            : Json(new { url = Url.Action(nameof(Review), new { id = draft.RequestId, run = draft.ParseRunId }) });
    }

    [HttpGet("review/{id:guid}")]
    public async Task<IActionResult> Review(Guid id, int? run, CancellationToken ct)
    {
        if (await parseRuns.SavedLocationAsync(id, ct) is { } saved)
        {
            TempData.SavedReview(id, alreadySaved: true);
            return LocalRedirect(saved);
        }
        var draft = await parseRuns.ReviewAsync(run, id, ct);
        return draft is null ? NotFound() : View("Confirm", await WithUnitsAsync(draft, ct));
    }

    [HttpGet("review/{id:guid}/estimate")]
    [EnableRateLimiting(RateLimits.AiEstimate)]
    public async Task<IActionResult> Estimate(Guid id, int run, CancellationToken ct)
    {
        var updates = await parseRuns.EstimateReviewAsync(run, id, ct);
        if (updates is null)
        {
            return NotFound();
        }

        Response.Headers.CacheControl = "no-store";
        return Json(new
        {
            rows = updates.Select(u => new
            {
                index = u.Index,
                kcal = u.Per100.Kcal.Kg(),
                protein = u.Per100.Protein.Kg(),
                carbs = u.Per100.Carbs.Kg(),
                fat = u.Per100.Fat.Kg(),
                fiber = u.Per100.Fiber?.Kg() ?? "",
                saturatedFat = u.Per100.SaturatedFat?.Kg() ?? "",
                notes = u.Notes.Select(n => localizer[n]).ToList(),
            }),
        });
    }

    [HttpPost("confirm")]
    [IdempotentFoodPost(review: true)]
    [HandlesInvalidNumbers]
    public async Task<IActionResult> Confirm(DateOnly date, Meal meal, string? aiModel, int? parseRunId, List<ConfirmRow> items, CancellationToken ct)
    {
        if (!items.Any(i => i.Include))
        {
            throw new ValidationException("Tick at least one food to save.");
        }

        var keys = RowKeys(await Request.ReadFormAsync(ct), items.Count);
        if (HasInvalidIncludedNumber(ModelState, items, keys))
            throw new ValidationException(DecimalModelBinder.InvalidNumber);

        var saved = items.Select(i => new SavedItem(i.Include, i.Description ?? "", i.Grams, i.Per100, i.FoodItemId)).ToList();
        var runId = await parseRuns.ConfirmAsync(parseRunId, saved, ct);
        var entries = items.Select((row, index) => (row, index))
            .Where(x => x.row.Include)
            .Select(x => new NewEntry(date, meal, x.row.Description ?? "", x.row.Grams, x.row.Per100, x.row.FoodItemId, EntrySource.Ai,
                aiModel, string.IsNullOrWhiteSpace(x.row.MatchModel) ? null : x.row.MatchModel.Trim(), runId, x.row.Status,
                Unit: x.row.Unit ?? FoodUnit.Grams, ParseItemIndex: runId is null ? null : x.index))
            .ToList();
        await log.AddAsync(entries, ct, await parseRuns.FeatureAsync(runId, ct));
        await parseRuns.RememberAsync(runId, saved, ct);
        return this.BackToMeal(date, meal);
    }

    /// <summary>Foods to put on a confirmation row instead of the one it matched (the Change food sheet).</summary>
    [HttpGet("candidates")]
    public async Task<IActionResult> Candidates(string? q, bool excludeRecipes, CancellationToken ct) =>
        PartialView("_Candidates", string.IsNullOrWhiteSpace(q) ? [] : await foods.SearchForPickerAsync(q, 20, ct, excludeRecipes));

    [HttpGet("barcode")]
    public async Task<IActionResult> Barcode(DateOnly date, Meal meal, string? code, CancellationToken ct, string? from = null, string? q = null, FoodCategory? category = null, string? sort = null)
    {
        var digits = Barcodes.Normalize(code);
        if (!Barcodes.IsValid(digits))
        {
            // Back to the Barcode tab with what was typed, so one wrong digit can be fixed (Phase 11).
            return View("Add", new FoodAddViewModel(date, meal, "barcode", new string((code ?? "").Where(char.IsAsciiDigit).ToArray()),
                "That isn't a valid EAN or UPC barcode.", null, [], null, [], []));
        }

        var result = await foods.LookupBarcodeAsync(digits, ct);
        if (result.Status is LookupStatus.NotFound or LookupStatus.NoNutrition && Barcodes.ExpandUpcE(digits) is { } expanded)
        {
            var alternative = await foods.LookupBarcodeAsync(expanded, ct);
            if (alternative.Item is not null) (digits, result) = (expanded, alternative);
        }

        decimal? last = null;
        if (result.Item is { } found && (await repeat.LastAmountsAsync([found.Id], ct)).TryGetValue(found.Id, out var grams))
        {
            last = grams;
        }

        return View(new BarcodeViewModel(date, meal, digits, result,
            AddedByAnother: result.Item is { } item && FoodItemService.AddedByAnother(item, currentUser.UserId),
            LabelAvailable: result.Item is null && await labels.IsAvailableAsync(ct),
            LastGrams: last, SearchQuery: from == "search" && q is { Length: <= 200 } ? q : null, SearchCategory: category, SearchSort: sort == FoodAddViewModel.ProteinSort ? sort : null));
    }

    /// <summary>The food the app already has for a barcode typed or scanned into the manual form (SPEC 7). Local only: no Open Food Facts call.</summary>
    [HttpGet("barcode/known")]
    public async Task<IActionResult> KnownBarcode(DateOnly date, Meal meal, string? code, CancellationToken ct)
    {
        var digits = Barcodes.Normalize(code);
        if (!Barcodes.IsValid(digits)) return NoContent();
        var item = await foods.FindByBarcodeAsync(digits, ct);
        if (item is null && Barcodes.ExpandUpcE(digits) is { } expanded)
        {
            digits = expanded;
            item = await foods.FindByBarcodeAsync(expanded, ct);
        }
        if (item is null || FoodItemService.UnusableBarcodeFood(item))
        {
            return NoContent();
        }

        return PartialView("_KnownBarcode", new KnownBarcodeModel(date, meal, digits, item,
            Own: item.OwnerUserId is not null && item.OwnerUserId == currentUser.UserId,
            AddedByAnother: FoodItemService.AddedByAnother(item, currentUser.UserId),
            SharedByYou: item.OwnerUserId is null && item.AddedByUserId is not null && item.AddedByUserId == currentUser.UserId));
    }

    [HttpPost("log-item")]
    [IdempotentFoodPost]
    public async Task<IActionResult> LogItem(DateOnly date, Meal meal, int foodItemId, decimal grams, EntrySource source, string? name, string? next, CancellationToken ct)
    {
        var entry = await FoodEntryAsync(date, meal, foodItemId, grams, source, name, ct);
        var id = (await log.AddAsync([entry], ct))[0];
        if (next == "scan" && source == EntrySource.Barcode)
        {
            // The Barcode tab for the same day and meal; the camera starts on the user's tap, as always (SPEC 7).
            TempData.Notice(new LocalText("Added: {0}", entry.Description));
            return Redirect($"/food/add?date={date:yyyy-MM-dd}&meal={meal}&tab=barcode");
        }

        OfferTakeBack(id, date, meal);
        return this.BackToMeal(date, meal);
    }

    /// <summary>The foods picked on the Search tab, saved together in the order they were picked (SPEC 7).</summary>
    [HttpPost("log-items")]
    [IdempotentFoodPost(review: true)]
    public async Task<IActionResult> LogItems(DateOnly date, Meal meal, List<PickedFood> items, CancellationToken ct)
    {
        if (items.Count is 0 or > MaxPicked)
        {
            throw new ValidationException(new LocalText("Pick 1 to {0} foods to save together.", MaxPicked));
        }

        var entries = new List<NewEntry>();
        foreach (var picked in items)
        {
            var source = picked.Source == EntrySource.Barcode ? EntrySource.Barcode : EntrySource.Search;
            try
            {
                entries.Add(await FoodEntryAsync(date, meal, picked.FoodItemId, picked.Grams, source, picked.Name, ct));
            }
            catch (NotFoundException)
            {
                // Deleted in another tab or on another phone after it was picked. Nothing is saved, so say which one it is.
                throw new ValidationException(new LocalText("{0} was deleted from your foods. Take it out or choose another food.", string.IsNullOrWhiteSpace(picked.Title) ? $"#{picked.FoodItemId}" : picked.Title));
            }
        }

        await log.AddAsync(entries, ct);
        return this.BackToMeal(date, meal);
    }

    private const int MaxPicked = 50;

    /// <param name="Name">The name given to a product Open Food Facts has none for.</param>
    /// <param name="Title">The name shown in the list, for a message about it.</param>
    public record PickedFood(int FoodItemId, decimal Grams, EntrySource Source, string? Name, string? Title = null);

    /// <summary>A food of this account or a shared one as a log entry, with its own values.</summary>
    private async Task<NewEntry> FoodEntryAsync(DateOnly date, Meal meal, int foodItemId, decimal grams, EntrySource source, string? name, CancellationToken ct)
    {
        var item = await foods.GetAsync(foodItemId, ct);
        if (item.Unnamed && name is not null)
        {
            item = await foods.NameUnnamedAsync(item, name, ct);
        }

        return new NewEntry(date, meal, FoodItemService.EntryDescription(item.DisplayName(), item.Brand), grams, item.Per100(), item.Id, source);
    }

    [HttpPost("items")]
    [IdempotentFoodPost]
    [HandlesInvalidNumbers]
    public async Task<IActionResult> CreateItem(DateOnly date, Meal meal, string? name, string? barcode, decimal kcal, decimal protein, decimal carbs, decimal fat, decimal? fiber, decimal? saturatedFat, decimal? servingGrams, decimal grams, bool share, int? labelScanId, bool barcodeField, string? declinedBarcode, FoodCategory? category, CancellationToken ct, FoodUnit unit = FoodUnit.Grams)
    {
        // Hidden routing and scan fields cannot be corrected in the form. Never reuse their binding defaults.
        if (ModelState.Values.Any(field => field.Errors.Any(e => e.ErrorMessage != DecimalModelBinder.InvalidNumber)))
            throw new ValidationException("This food form is out of date. Check whether it was saved, then reload before trying again.");
        try
        {
            if (ModelState.FirstOrDefault(pair => pair.Value?.Errors.Count > 0).Key is { } field)
                throw new ValidationException(DecimalModelBinder.InvalidNumber, field);

            await manualFoods.SaveAndLogAsync(date, meal, name, barcode, new Per100g(kcal, protein, carbs, fat, fiber, saturatedFat), servingGrams, grams, share, labelScanId, ct, unit, declinedBarcode, category);
        }
        catch (ValidationException ex) when (!Request.Headers.ContainsKey("HX-Request")
            && (Request.Headers["X-Gym-Nav"] != "1" || (barcodeField && labelScanId is null)))
        {
            var available = await labels.IsAvailableAsync(ct);
            var manual = new ManualFoodFormModel(date, meal, barcodeField ? null : barcode, name, barcodeField,
                LabelScanId: labelScanId, LabelAvailable: available, BarcodeValue: barcode, Share: share,
                InvalidField: ex.Field, Submitted: true, Unit: unit, DeclinedBarcode: declinedBarcode, Category: category);
            if (!barcodeField && barcode is not null)
            {
                return View("Barcode", new BarcodeViewModel(date, meal, barcode, new BarcodeResult(LookupStatus.NotFound, null),
                    LabelAvailable: available, Manual: manual, Error: ex.Text));
            }
            return View("Add", new FoodAddViewModel(date, meal, "manual", null, ex.Text, null, [], null, [], [],
                available, Manual: manual));
        }
        return this.BackToMeal(date, meal);
    }

    /// <summary>
    /// Turns a recording dictated on the Type tab into text (SPEC 6.7): JSON with the text, or a 400 with what to tell
    /// the user. The recording isn't kept.
    /// </summary>
    [HttpPost("transcribe")]
    [EnableRateLimiting(RateLimits.AiTranscribe)]
    // Above the 1 MB request limit (SPEC 9): a minute of 16 kHz mono WAV is 1.9 MB.
    [RequestSizeLimit(2 * 1024 * 1024)]
    public async Task<IActionResult> Transcribe(IFormFile? audio, CancellationToken ct)
    {
        if (!await dictation.IsAvailableAsync(ct))
        {
            return NotFound();
        }

        if (audio?.Length > Dictation.MaxBytes)
        {
            throw new ValidationException(Dictation.TooLong);
        }

        using var buffer = new MemoryStream((int)(audio?.Length ?? 0));
        if (audio is not null)
        {
            await audio.CopyToAsync(buffer, ct);
        }

        return Json(new { text = await dictation.TranscribeAsync(buffer.ToArray(), ct) });
    }

    /// <summary>Reads one to three label photos and answers with the manual food form filled from them (SPEC 6.6).</summary>
    [HttpPost("label")]
    [EnableRateLimiting(RateLimits.AiLabel)]
    // Above the 1 MB request limit (SPEC 9): up to three photos the phone shrank to under 2 MB each.
    [RequestSizeLimit(7 * 1024 * 1024)]
    [HandlesInvalidNumbers]
    public async Task<IActionResult> Label(DateOnly date, Meal meal, string? barcode, bool barcodeField, string? name, FoodCategory? category, bool? share, string? declinedBarcode, decimal? grams, decimal? servingGrams,
        List<int> width, List<int> height, List<IFormFile> photo, CancellationToken ct)
    {
        if (!await labels.IsAvailableAsync(ct))
        {
            return NotFound();
        }

        if (photo.Count == 0 || photo.Any(p => p.Length == 0))
        {
            throw new ValidationException("Attach a photo (JPEG, PNG or WebP).");
        }

        if (photo.Count > LabelScanPhoto.MaxPerScan)
        {
            throw new ValidationException("Attach one to three photos.");
        }

        if (photo.Any(p => p.Length > LabelScanPhoto.MaxBytes))
        {
            throw new ValidationException("That photo is too large.");
        }

        var uploads = new List<LabelPhotoUpload>(photo.Count);
        for (var i = 0; i < photo.Count; i++)
        {
            using var buffer = new MemoryStream((int)photo[i].Length);
            await photo[i].CopyToAsync(buffer, ct);
            uploads.Add(new LabelPhotoUpload(buffer.ToArray(), width.ElementAtOrDefault(i), height.ElementAtOrDefault(i)));
        }

        var result = await labels.ReadAsync(uploads, ct);
        if (result.Values is null)
        {
            // Only the message goes back: the form the user already filled in stays as it is (SPEC 6.6).
            throw new ValidationException(result.Error ?? "Couldn't read the label. Enter the values by hand.");
        }

        barcode = string.IsNullOrWhiteSpace(barcode) ? null : barcode.Trim();
        return PartialView("_ManualFoodForm", new ManualFoodFormModel(date, meal, barcodeField ? null : barcode, string.IsNullOrWhiteSpace(name) ? null : name.Trim(), barcodeField,
            Label: result.Values, LabelScanId: result.ScanId, LabelAvailable: true,
            BarcodeValue: barcodeField ? barcode : null, Share: share ?? true, TypedGrams: grams, TypedServing: servingGrams,
            DeclinedBarcode: declinedBarcode, Category: category,
            AttemptedGrams: ModelState[nameof(grams)] is { Errors.Count: > 0 } amount ? amount.AttemptedValue : null,
            AttemptedServing: ModelState[nameof(servingGrams)] is { Errors.Count: > 0 } serving ? serving.AttemptedValue : null));
    }

    [HttpPost("log-recent")]
    [IdempotentFoodPost]
    public async Task<IActionResult> LogRecent(DateOnly date, Meal meal, string description, int? foodItemId, decimal grams, decimal kcal, decimal protein, decimal carbs, decimal fat, decimal? fiber, decimal? saturatedFat, CancellationToken ct, FoodUnit unit = FoodUnit.Grams)
    {
        if (!ModelState.IsValid || !Enum.IsDefined(unit))
            throw new ValidationException("This food form is out of date. Check whether it was saved, then reload before trying again.");
        var added = await log.AddAsync([new NewEntry(date, meal, description, grams, new Per100g(kcal, protein, carbs, fat, fiber, saturatedFat), foodItemId, EntrySource.Recent, Unit: unit)], ct);
        OfferTakeBack(added[0], date, meal);
        return this.BackToMeal(date, meal);
    }

    /// <summary>The sheet that lists meals to copy: the latest of the same kind, or all of a chosen day's.</summary>
    [HttpGet("copy")]
    public async Task<IActionResult> CopyForm(DateOnly date, Meal meal, DateOnly? from, CancellationToken ct)
    {
        var today = await profiles.TodayAsync(ct);
        from = from is { } day && FoodDays.IsOpenable(day, today) ? day : null;
        return PartialView("_CopyMeal", new CopyMealViewModel(date, meal, today, from, await log.MealsToCopyAsync(date, meal, from, ct)));
    }

    /// <param name="from">The day to copy from; without one, the day before.</param>
    /// <param name="fromMeal">The meal to copy; without one, the same meal.</param>
    [HttpPost("copy")]
    [IdempotentFoodPost]
    public async Task<IActionResult> Copy(DateOnly date, Meal meal, DateOnly? from, Meal? fromMeal, CancellationToken ct)
    {
        var copied = await log.CopyMealAsync(from ?? date.AddDays(-1), date, meal, ct, fromMeal);
        if (copied == 0)
        {
            TempData.Info(from is null ? new LocalText(NothingToCopy[meal]) : new LocalText("That meal has no food to copy any more."));
        }
        else
        {
            TempData.Notice(LocalText.Count(copied, "Copied 1 item.", "Copied {0} items."));
        }
        return this.BackToMeal(date, meal);
    }

    // One sentence per meal: Bulgarian meal names change form inside a sentence.
    private static readonly Dictionary<Meal, string> NothingToCopy = new()
    {
        [Meal.Breakfast] = "Nothing was logged for breakfast the day before.",
        [Meal.Lunch] = "Nothing was logged for lunch the day before.",
        [Meal.Dinner] = "Nothing was logged for dinner the day before.",
        [Meal.Snack] = "No snacks were logged the day before.",
    };

    [HttpGet("quick")]
    public IActionResult QuickForm(DateOnly date, Meal meal) => PartialView("_QuickAddForm", new QuickAddViewModel(date, meal));

    [HttpPost("quick")]
    [IdempotentFoodPost]
    public async Task<IActionResult> Quick(DateOnly date, Meal meal, string? description, decimal kcal, decimal? protein, decimal? carbs, decimal? fat, decimal? fiber, decimal? saturatedFat, CancellationToken ct)
    {
        // Left empty, the name is shown as "Quick add" in whichever language is reading it (Localizer.Entry).
        await log.AddQuickAsync(date, meal, description ?? "", kcal, protein ?? 0, carbs ?? 0, fat ?? 0, fiber, saturatedFat, ct);
        return this.BackToMeal(date, meal);
    }

    [HttpPost("entries/{id:int}/quick")]
    public async Task<IActionResult> UpdateQuick(int id, string? description, Meal? meal, decimal kcal, decimal? protein, decimal? carbs, decimal? fat, decimal? fiber, decimal? saturatedFat, CancellationToken ct)
    {
        var target = RequireMeal(meal);
        var (date, previous) = await log.UpdateQuickAsync(id, description ?? "", target, kcal, protein ?? 0, carbs ?? 0, fat ?? 0, fiber, saturatedFat, ct);
        OfferMoveBack(date, date, target, [new(id, previous)]);
        return this.BackToMeal(date, previous, fallbackOnly: true);
    }

    [HttpPost("entries/batch")]
    [IdempotentFoodPost]
    public async Task<IActionResult> Batch(DateOnly day, List<int> ids, string operation, DateOnly? date, Meal? meal, [FromForm] Guid requestId, CancellationToken ct)
    {
        if (!ModelState.IsValid) throw new ValidationException("Choose a day and meal.");
        var before = await log.ApplySelectionAsync(day, ids, operation, date, meal, requestId, ct);
        if (operation == "delete")
        {
            TempData.Undo(LocalText.Count(ids.Count, "Entry deleted.", "{0} entries deleted."), $"/undo/entry/{ids[0]}?group={requestId}");
            return Redirect($"/food?date={day:yyyy-MM-dd}");
        }
        var (target, destination) = (date!.Value, meal!.Value);
        if (operation == "move")
        {
            OfferMoveBack(day, target, destination, before);
            // Within the day the page stays where it is, as after any other change to a row.
            if (target == day) return this.BackToMeal(day, before[0].Before, fallbackOnly: true);
        }
        return this.BackToMeal(target, destination);
    }

    [HttpPost("entries/{id:int}/split")]
    [IdempotentFoodPost]
    public async Task<IActionResult> Split(int id, [FromForm] Guid requestId, CancellationToken ct)
    {
        var (date, meal) = await log.SplitAsync(id, recipes, requestId, ct);
        TempData.Undo(new LocalText("Recipe split."), $"/undo/entry/{id}?group={requestId}");
        return this.BackToMeal(date, meal, fallbackOnly: true);
    }

    [HttpGet("entries/{id:int}")]
    public async Task<IActionResult> Entry(int id, CancellationToken ct)
    {
        var entry = await log.GetAsync(id, ct);
        if (entry.FoodItemId is { } foodId)
        {
            // Another user's private food stays hidden: the name is then left out rather than shown.
            if (await foods.FindVisibleAsync(foodId, ct) is { } food)
            {
                ViewData["MatchedName"] = Plate.Web.Features.Localization.FoodNames.DisplayName(food);
                ViewData["FoodState"] = FoodStates.FromName(food.Name, food.NameBg);
                ViewData["AddedByAnother"] = FoodItemService.AddedByAnother(food, currentUser.UserId);
                ViewData["RecipeId"] = food.Source == FoodSource.Recipe ? food.Id : null;
            }
        }

        return View(entry);
    }

    [HttpPost("entries/{id:int}")]
    public async Task<IActionResult> UpdateEntry(int id, string description, decimal grams, Meal? meal, CancellationToken ct)
    {
        var target = RequireMeal(meal);
        var (date, previous) = await log.UpdateAsync(id, description, grams, target, ct);
        OfferMoveBack(date, date, target, [new(id, previous)]);
        return this.BackToMeal(date, previous, fallbackOnly: true);
    }

    /// <summary>Undo of a move, of one entry or several: each goes back to the day and meal it came from.</summary>
    [HttpPost("entries/move-back")]
    public async Task<IActionResult> MoveBack(DateOnly day, DateOnly from, Meal meal, [FromQuery] List<int> ids, [FromQuery] List<Meal> meals, CancellationToken ct)
    {
        if (!ModelState.IsValid || ids.Count == 0 || ids.Count != meals.Count) return BadRequest();
        await log.MoveBackAsync(from, meal, day, ids.Zip(meals, (id, before) => new MovedEntry(id, before)).ToList(), ct);
        return this.BackToMeal(day, meals[0], fallbackOnly: true);
    }

    /// <summary>Undo of one tap on Add: the entry goes out again.</summary>
    [HttpPost("entries/{id:int}/take-back")]
    public async Task<IActionResult> TakeBack(int id, DateOnly day, Meal meal, CancellationToken ct)
    {
        if (!ModelState.IsValid) return BadRequest();
        await log.TakeBackAsync(id, day, meal, ct);
        return this.BackToMeal(day, meal, fallbackOnly: true);
    }

    private void OfferTakeBack(int id, DateOnly day, Meal meal) =>
        TempData.Undo(new LocalText(AddedTo[meal]), $"/food/entries/{id}/take-back?day={day:yyyy-MM-dd}&meal={meal}");

    private void OfferMoveBack(DateOnly day, DateOnly to, Meal meal, IReadOnlyList<MovedEntry> moved)
    {
        if (day == to && moved.All(m => m.Before == meal)) return;
        var entries = string.Concat(moved.Select(m => $"&ids={m.Id}&meals={m.Before}"));
        TempData.Undo(new LocalText(MovedTo[meal]), $"/food/entries/move-back?day={day:yyyy-MM-dd}&from={to:yyyy-MM-dd}&meal={meal}{entries}");
    }

    private Meal RequireMeal(Meal? meal) =>
        ModelState[nameof(meal)]?.Errors.Count > 0 || meal is not { } target || !Enum.IsDefined(target)
            ? throw new ValidationException("Choose a meal.")
            : target;

    private static readonly Dictionary<Meal, string> AddedTo = new()
    {
        [Meal.Breakfast] = "Added to breakfast.",
        [Meal.Lunch] = "Added to lunch.",
        [Meal.Dinner] = "Added to dinner.",
        [Meal.Snack] = "Added to snacks.",
    };

    private static readonly Dictionary<Meal, string> MovedTo = new()
    {
        [Meal.Breakfast] = "Moved to breakfast.",
        [Meal.Lunch] = "Moved to lunch.",
        [Meal.Dinner] = "Moved to dinner.",
        [Meal.Snack] = "Moved to snacks.",
    };

    /// <summary>Change food on the entry page: the entry takes the picked food's name and values at the same amount.</summary>
    [HttpPost("entries/{id:int}/food")]
    public async Task<IActionResult> ChangeEntryFood(int id, int foodItemId, CancellationToken ct)
    {
        var before = await log.GetAsync(id, ct);
        var (runId, description) = (before.ParseRunId, before.Description);
        var previous = await log.ChangeFoodAsync(id, foodItemId, ct);
        await parseRuns.RememberChangedFoodAsync(runId, previous, description, foodItemId, ct, before);
        TempData.Notice(new LocalText("Food changed."));
        return Redirect($"/food/entries/{id}");
    }

    [HttpPost("entries/{id:int}/delete")]
    public async Task<IActionResult> DeleteEntry(int id, CancellationToken ct)
    {
        var meal = (await log.GetAsync(id, ct)).Meal;
        var date = await log.DeleteAsync(id, ct);
        TempData.Undo("Entry deleted.", $"/undo/entry/{id}");
        return this.BackToMeal(date, meal, fallbackOnly: true);
    }

    /// <summary>The meal that fits the user's local time of day.</summary>
    private async Task<Meal> DefaultMealAsync()
    {
        var hour = (await userTime.LocalAsync(time.GetUtcNow())).Hour;
        return hour switch
        {
            < 4 => Meal.Snack,
            < 11 => Meal.Breakfast,
            < 16 => Meal.Lunch,
            < 22 => Meal.Dinner,
            _ => Meal.Snack,
        };
    }

    internal static string[] RowKeys(IFormCollection form, int count)
    {
        var keys = form["items.Index"].OfType<string>().ToArray();
        return keys.Length == 0
            ? Enumerable.Range(0, count).Select(n => n.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray()
            : keys;
    }

    internal static bool HasInvalidIncludedNumber(Microsoft.AspNetCore.Mvc.ModelBinding.ModelStateDictionary state,
        IReadOnlyList<ConfirmRow> items, IReadOnlyList<string> keys) =>
        state.Any(field => field.Value?.Errors.Any(e => e.ErrorMessage == DecimalModelBinder.InvalidNumber) == true
            && (!field.Key.StartsWith("items[", StringComparison.OrdinalIgnoreCase)
                || Enumerable.Range(0, Math.Min(items.Count, keys.Count)).Any(n =>
                    items[n].Include && field.Key.StartsWith($"items[{keys[n]}].", StringComparison.OrdinalIgnoreCase))));

    public class ConfirmRow
    {
        public bool Include { get; set; }
        public string? Description { get; set; }
        public decimal Grams { get; set; }
        public decimal? Kcal { get; set; }
        public decimal? Protein { get; set; }
        public decimal? Carbs { get; set; }
        public decimal? Fat { get; set; }
        public decimal? Fiber { get; set; }
        public decimal? SaturatedFat { get; set; }
        public int? FoodItemId { get; set; }
        public string? MatchModel { get; set; }
        public string? Status { get; set; }

        /// <summary>An estimate's unit (ml for a drink); a database food's own unit wins when the entry is saved.</summary>
        public FoodUnit? Unit { get; set; }

        public Per100g Per100 => new(Kcal ?? 0, Protein ?? 0, Carbs ?? 0, Fat ?? 0, Fiber, SaturatedFat);
    }
}

internal static class FoodRedirects
{
    /// <summary>Redirects to the food day and scrolls to the meal a change was made in (Phase 11).</summary>
    internal static IActionResult BackToMeal(this Controller controller, DateOnly date, Meal meal, bool fallbackOnly = false)
    {
        var target = $"meal-{meal.ToString().ToLowerInvariant()}";
        if (fallbackOnly)
        {
            controller.TempData.FocusFallback(target);
        }
        else
        {
            controller.TempData.Focus(target);
        }
        return controller.Redirect($"/food?date={date:yyyy-MM-dd}");
    }
}

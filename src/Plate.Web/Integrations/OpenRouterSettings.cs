using System.Security.Cryptography;
using Plate.Web.Data;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Plate.Web.Integrations;

public enum KeySource
{
    None,
    Environment,
    Settings,
}

/// <param name="Last4">The last four characters, so a user can tell which key is in use without seeing it.</param>
public record OpenRouterKeyStatus(KeySource Source, string? Last4);

/// <summary>What a setting was before it was saved.</summary>
/// <param name="Before">The value from before; null when nothing was saved and the default counted.</param>
/// <param name="SavedAt">When the new value was saved, which tells it from the same value saved again later.</param>
public record SettingBefore(string? Before, DateTimeOffset SavedAt);

/// <summary>
/// The OpenRouter API key and model, shared by all accounts. A key set in Settings (encrypted with Data Protection)
/// wins over OPENROUTER_API_KEY from the environment; a model picked in Settings wins over OPENROUTER_MODEL. The key
/// itself is never shown or logged.
/// </summary>
public class OpenRouterSettings(
    AppDbContext db,
    ICurrentUser currentUser,
    IDataProtectionProvider protection,
    IOptions<OpenRouterOptions> options,
    OpenRouterModels catalog,
    TimeProvider time,
    ILogger<OpenRouterSettings> log)
{
    public const string KeySettingName = "OpenRouter:ApiKey";
    public const int MaxLength = 200;

    private readonly IDataProtector protector = protection.CreateProtector("Plate.Settings.OpenRouterApiKey");

    public async Task<string?> GetKeyAsync(CancellationToken ct) => (await ResolveKeyAsync(ct)).Key;

    public async Task<OpenRouterKeyStatus> KeyStatusAsync(CancellationToken ct)
    {
        var (key, source) = await ResolveKeyAsync(ct);
        return new OpenRouterKeyStatus(source, key is { Length: >= 8 } ? key[^4..] : null);
    }

    public async Task SetKeyAsync(string key, CancellationToken ct)
    {
        key = key.Trim();
        if (key.Length is < 20 or > MaxLength || key.Any(char.IsWhiteSpace))
        {
            throw new Features.ValidationException("That doesn't look like an API key.");
        }

        await SaveAsync(KeySettingName, protector.Protect(key), ct);
    }

    public async Task ClearKeyAsync(CancellationToken ct)
    {
        await db.AppSettings.Where(s => s.Name == KeySettingName).ExecuteDeleteAsync(ct);
        values = null;
    }

    /// <summary>
    /// The model picked for a task in Settings, else its default (<see cref="AiTasks.DefaultModel"/>); the parser's can
    /// come from configuration.
    /// </summary>
    public async Task<string> GetModelAsync(AiTask task, CancellationToken ct) =>
        await StoredAsync(AiTasks.SettingName(task), ct) ?? DefaultModel(task);

    /// <summary>The model a task uses while none is picked.</summary>
    public string DefaultModel(AiTask task) =>
        task == AiTask.Parser && !string.IsNullOrWhiteSpace(options.Value.Model) ? options.Value.Model.Trim() : AiTasks.DefaultModel(task);

    /// <summary>
    /// The reasoning effort picked for a chat task, or null for the model's lowest, the default (SPEC 12). The food
    /// namer uses the parser's model, so it takes the parser's effort too.
    /// </summary>
    public async Task<string?> GetEffortAsync(AiTask task, CancellationToken ct) =>
        AiTasks.HasEffort(task) ? await StoredAsync(AiTasks.EffortSettingName(task), ct) : null;

    /// <summary>
    /// Picks the effort for a task's current model: one of the efforts the model lists, or "lowest" for the default.
    /// Changing the model later keeps the pick, which is sent only while the model accepts it.
    /// </summary>
    public async Task SetEffortAsync(AiTask task, string effort, CancellationToken ct)
    {
        effort = effort.Trim().ToLowerInvariant();
        if (!AiTasks.HasEffort(task))
        {
            throw new Features.ValidationException(task == AiTask.Matcher ? "The food matcher has no effort setting." : "Voice input has no effort setting.");
        }

        if (effort is "" or AiTasks.LowestEffort)
        {
            await db.AppSettings.Where(s => s.Name == AiTasks.EffortSettingName(task)).ExecuteDeleteAsync(ct);
            values = null;
            return;
        }

        var model = await FindModelAsync(task, await GetModelAsync(task, ct), ct)
            ?? throw new Features.ValidationException("OpenRouter's model list can't be loaded right now. Try again later.");
        if (!(model.Efforts ?? []).Contains(effort))
        {
            throw new Features.ValidationException("That model doesn't take that effort.");
        }

        await SaveAsync(AiTasks.EffortSettingName(task), effort, ct);
    }

    /// <summary>The models a task can use; null when OpenRouter's list can't be loaded.</summary>
    public async Task<IReadOnlyList<OpenRouterModel>?> ListModelsAsync(AiTask task, CancellationToken ct)
    {
        var models = task switch
        {
            AiTask.Matcher => await catalog.ListDecisionsAsync(ct),
            AiTask.Transcriber => await catalog.ListTranscribersAsync(ct),
            AiTask.Label or AiTask.Photo => (await catalog.ListAsync(ct))?.Where(m => m.AcceptsImages).ToList(),
            _ => await catalog.ListAsync(ct),
        };
        // The parser can't be turned off: food logging needs it.
        return models is null ? null : task == AiTask.Parser ? models : [AiTasks.OffModel(task), .. models];
    }

    /// <summary>
    /// What a task's picker shows: every current decision or speech-to-text model for the matcher and voice input, and
    /// for the chat tasks the most used recent models (<see cref="AiTasks.ForPicker"/>). Any listed model can still be
    /// set from the CLI.
    /// </summary>
    public async Task<IReadOnlyList<OpenRouterModel>?> PickerModelsAsync(AiTask task, CancellationToken ct) =>
        await ListModelsAsync(task, ct) is { } models
            ? AiTasks.ForPicker(models, await GetModelAsync(task, ct), time.GetUtcNow(), task is AiTask.Matcher or AiTask.Transcriber ? null : AiTasks.PickerSize)
            : null;

    public async Task<OpenRouterModel?> FindModelAsync(AiTask task, string id, CancellationToken ct) =>
        (await ListModelsAsync(task, ct))?.FirstOrDefault(m => m.Id == id);

    /// <summary>
    /// Only listed models are accepted: for the parser, catalog models that can return structured JSON; for the
    /// matcher, OpenRouter's decision models; for voice input, its speech-to-text models. Returns what
    /// <see cref="UndoModelAsync"/> takes.
    /// </summary>
    public async Task<SettingBefore> SetModelAsync(AiTask task, string id, CancellationToken ct)
    {
        var models = await ListModelsAsync(task, ct)
            ?? throw new Features.ValidationException("OpenRouter's model list can't be loaded right now. Try again later.");
        if (models.All(m => m.Id != id))
        {
            throw new Features.ValidationException(task switch
            {
                AiTask.Parser => "That model can't parse food.",
                AiTask.Matcher => "That model can't match food.",
                AiTask.Weekly => "That model can't write the weekly summary.",
                AiTask.Label => "That model can't read labels.",
                AiTask.Photo => "That model can't read meal photos.",
                AiTask.Estimator => "That model can't estimate food.",
                AiTask.Transcriber => "That model can't turn speech into text.",
                _ => "That model can't run the setup chat.",
            });
        }

        return await SaveAsync(AiTasks.SettingName(task), id, ct);
    }

    /// <summary>
    /// Puts a task's model setting back as it was, in one statement: false when it was saved again since, also with the
    /// same model. The model from before needn't be listed any more.
    /// </summary>
    public async Task<bool> UndoModelAsync(AiTask task, SettingBefore before, CancellationToken ct)
    {
        var name = AiTasks.SettingName(task);
        var saved = db.AppSettings.Where(s => s.Name == name && s.UpdatedAt == before.SavedAt);
        var (now, userId) = (time.GetUtcNow(), currentUser.UserId);
        var changed = before.Before is { } value
            ? await saved.ExecuteUpdateAsync(u => u.SetProperty(s => s.Value, value).SetProperty(s => s.UpdatedAt, now).SetProperty(s => s.UpdatedByUserId, userId), ct)
            : await saved.ExecuteDeleteAsync(ct);
        values = null;
        return changed > 0;
    }

    private async Task<SettingBefore> SaveAsync(string name, string value, CancellationToken ct)
    {
        var setting = await db.AppSettings.SingleOrDefaultAsync(s => s.Name == name, ct);
        if (setting is null)
        {
            setting = new AppSetting { Name = name };
            db.AppSettings.Add(setting);
        }

        // To the microsecond, as the database keeps it, so that it can be found by it again.
        var now = time.GetUtcNow();
        var saved = new SettingBefore(db.Entry(setting).State == EntityState.Added ? null : setting.Value, now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond)));
        setting.Value = value;
        setting.UpdatedAt = saved.SavedAt;
        setting.UpdatedByUserId = currentUser.UserId;
        await db.SaveChangesAsync(ct);
        values = null;
        return saved;
    }

    /// <summary>
    /// All settings in one query per request: a page asking for the key and several models costs one round trip. The
    /// load itself is kept, not just its result, so the namer and the estimator asking at once share one query instead
    /// of using the request's DbContext at the same time.
    /// </summary>
    private Task<Dictionary<string, string>>? values;

    private async Task<string?> StoredAsync(string name, CancellationToken ct) =>
        (await (values ??= db.AppSettings.AsNoTracking().ToDictionaryAsync(s => s.Name, s => s.Value, ct))).GetValueOrDefault(name);

    private async Task<(string? Key, KeySource Source)> ResolveKeyAsync(CancellationToken ct)
    {
        if (await StoredAsync(KeySettingName, ct) is { } stored)
        {
            try
            {
                return (protector.Unprotect(stored), KeySource.Settings);
            }
            catch (CryptographicException)
            {
                // The Data Protection keys were lost or replaced; the key has to be entered again.
                log.LogWarning("The OpenRouter key saved in Settings can no longer be decrypted; ignoring it");
            }
        }

        var fromEnvironment = options.Value.ApiKey?.Trim();
        return string.IsNullOrEmpty(fromEnvironment) ? (null, KeySource.None) : (fromEnvironment, KeySource.Environment);
    }
}

/// <summary>Uses OpenRouter when a key is available, otherwise the simple built-in parser.</summary>
public class SwitchingFoodParser(OpenRouterSettings settings, IServiceProvider services) : Plate.Core.Nutrition.IFoodParser
{
    /// <summary>The parser model active when an OpenRouter key is configured; null when using the built-in fallback.</summary>
    public async Task<string?> ActiveModelAsync(CancellationToken ct) =>
        await settings.GetKeyAsync(ct) is not null ? await settings.GetModelAsync(AiTask.Parser, ct) : null;

    public async Task<Plate.Core.Nutrition.FoodParseResult> ParseAsync(string text, CancellationToken ct) =>
        await settings.GetKeyAsync(ct) is { } key
            ? await services.GetRequiredService<OpenRouterFoodParser>().ParseAsync(text, key, await settings.GetModelAsync(AiTask.Parser, ct), ct, await settings.GetEffortAsync(AiTask.Parser, ct))
            : await new FakeFoodParser().ParseAsync(text, ct);
}

/// <summary>Names matched foods and their status with the parser's model when there is a key; otherwise no names, so the database names stand.</summary>
public class SwitchingFoodNamer(OpenRouterSettings settings, IServiceProvider services) : Plate.Core.Nutrition.IFoodNamer
{
    public async Task<IReadOnlyList<Plate.Core.Nutrition.FoodName?>?> NameAsync(IReadOnlyList<Plate.Core.Nutrition.NameRequest> items, CancellationToken ct) =>
        await settings.GetKeyAsync(ct) is { } key
            ? await services.GetRequiredService<OpenRouterFoodNamer>().NameAsync(items, key, await settings.GetModelAsync(AiTask.Parser, ct), ct, await settings.GetEffortAsync(AiTask.Parser, ct))
            : null;
}

/// <summary>Asks the matcher model picked in Settings when there is a key; otherwise no decision, so the ranking decides.</summary>
public class SwitchingMatchDecider(OpenRouterSettings settings, IServiceProvider services) : Plate.Core.Nutrition.IFoodMatchDecider
{
    public async Task<bool> IsEnabledAsync(CancellationToken ct) =>
        await settings.GetModelAsync(AiTask.Matcher, ct) != AiTasks.Off && await settings.GetKeyAsync(ct) is not null;

    public async Task<Plate.Core.Nutrition.MatchDecisions?> DecideAsync(string text, IReadOnlyList<Plate.Core.Nutrition.MatchQuestion> questions, CancellationToken ct)
    {
        var model = await settings.GetModelAsync(AiTask.Matcher, ct);
        if (model == AiTasks.Off || await settings.GetKeyAsync(ct) is not { } key)
        {
            return null;
        }

        return await services.GetRequiredService<OpenRouterFoodMatchDecider>().DecideAsync(text, questions, key, model, ct);
    }
}

/// <summary>
/// Estimates unmatched foods with the estimator model when there is a key and it isn't off; otherwise no answer, so the
/// parser's own guesses stand (SPEC 6.1 step 6).
/// </summary>
public class SwitchingFoodEstimator(OpenRouterSettings settings, IServiceProvider services) : Plate.Core.Nutrition.IFoodEstimator
{
    public async Task<bool> IsEnabledAsync(CancellationToken ct) =>
        await settings.GetModelAsync(AiTask.Estimator, ct) != AiTasks.Off && await settings.GetKeyAsync(ct) is not null;

    public async Task<Plate.Core.Nutrition.FoodEstimates?> EstimateAsync(string text, IReadOnlyList<Plate.Core.Nutrition.EstimateRequest> items, CancellationToken ct)
    {
        var model = await settings.GetModelAsync(AiTask.Estimator, ct);
        if (model == AiTasks.Off || await settings.GetKeyAsync(ct) is not { } key)
        {
            return null;
        }

        return await services.GetRequiredService<OpenRouterFoodEstimator>().EstimateAsync(text, items, key, model, ct, await settings.GetEffortAsync(AiTask.Estimator, ct));
    }
}

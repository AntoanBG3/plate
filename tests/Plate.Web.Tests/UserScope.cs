using Microsoft.Extensions.Caching.Memory;
using Plate.Web.Data;
using Plate.Web.Features.Body;
using Plate.Web.Features.Profile;
using Plate.Web.Features.Training;

namespace Plate.Web.Tests;

/// <summary>The services as one user sees them, sharing one DbContext like a request scope.</summary>
public sealed class UserScope : IAsyncDisposable
{
    /// <summary>Daily totals turned off, for services built without the app.</summary>
    public static Plate.Web.Features.Counting.DailyTotals NoTotals { get; } = new(null!, TimeProvider.System,
        Microsoft.Extensions.Options.Options.Create(new Plate.Web.Features.Counting.DailyTotalsOptions { Enabled = false }),
        Microsoft.Extensions.Logging.Abstractions.NullLogger<Plate.Web.Features.Counting.DailyTotals>.Instance);

    private readonly MemoryCache cache = new(new MemoryCacheOptions());

    public UserScope(PostgresFixture fixture, string userId)
    {
        UserId = userId;
        Db = fixture.CreateContext(userId);
        var currentUser = new FixedCurrentUser(userId);
        Templates = new TemplateService(Db, currentUser, TimeProvider.System);
        Sessions = new SessionService(Db, currentUser, new ProfileLookup(Db), TimeProvider.System);
        Bodyweights = new BodyweightService(Db, currentUser);
        var profiles = new ProfileService(Db, TimeProvider.System);
        Measurements = new MeasurementService(Db, currentUser, profiles, new Plate.Web.Features.Food.NutritionTargets(Db, currentUser, profiles, Bodyweights, TimeProvider.System));
        Exercises = new ExerciseService(Db, currentUser);
        ExerciseSettings = new ExerciseSettingsService(Db, currentUser);
        FoodDatabase = new FakeFoodDatabase();
        Foods = new Plate.Web.Features.Food.FoodItemService(Db, currentUser, FoodDatabase);
        OwnFoods = new Plate.Web.Features.Food.OwnFoodService(Db, currentUser, Foods, SharedFoodsFor(Db));
        Repeat = new Plate.Web.Features.Food.RepeatLoggingService(Db, currentUser, TimeProvider.System, Microsoft.Extensions.Logging.Abstractions.NullLogger<Plate.Web.Features.Food.RepeatLoggingService>.Instance);
        Matcher = new Plate.Web.Features.Food.FoodMatcher(Foods, MatchDecider, Repeat, cache);
        FoodLog = new Plate.Web.Features.Food.FoodLogService(Db, currentUser, TimeProvider.System, NoTotals);
        SavedMeals = new Plate.Web.Features.Food.SavedMealService(Db, currentUser, TimeProvider.System, NoTotals);
        Undo = new Plate.Web.Features.Undo.UndoService(Db, TimeProvider.System);
        ParseRuns = new Plate.Web.Features.Feedback.ParseRunService(Db, currentUser, new Plate.Web.Integrations.FakeFoodParser(), Matcher, Namer, TimeProvider.System,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<Plate.Web.Features.Feedback.ParseRunService>.Instance, cache, Repeat, Estimator);
    }

    /// <summary>Changes to shared foods, audited as from the CLI: there is no request to read the account from.</summary>
    public static Plate.Web.Features.Food.SharedFoodService SharedFoodsFor(AppDbContext db) =>
        new(db, new Plate.Web.Features.Admin.AdminAuditLog(db, new Microsoft.AspNetCore.Http.HttpContextAccessor(), TimeProvider.System));

    public Plate.Web.Features.Feedback.ParseRunService ParseRuns { get; }

    public FakeFoodDatabase FoodDatabase { get; }

    /// <summary>Makes no decision unless a test scripts one, so the matcher behaves as without a decision model.</summary>
    public StubMatchDecider MatchDecider { get; } = new();

    /// <summary>Names nothing unless a test scripts it, so rows keep their database names as without a key.</summary>
    public StubFoodNamer Namer { get; } = new();

    /// <summary>Estimates nothing unless a test scripts it, so unmatched rows keep the parser's values as without a key.</summary>
    public StubFoodEstimator Estimator { get; } = new();
    public Plate.Web.Features.Food.FoodItemService Foods { get; }
    public Plate.Web.Features.Food.OwnFoodService OwnFoods { get; }
    public Plate.Web.Features.Food.RepeatLoggingService Repeat { get; }
    public Plate.Web.Features.Food.FoodMatcher Matcher { get; }
    public Plate.Web.Features.Food.FoodLogService FoodLog { get; }
    public Plate.Web.Features.Food.SavedMealService SavedMeals { get; }
    public Plate.Web.Features.Undo.UndoService Undo { get; }

    public string UserId { get; }
    public AppDbContext Db { get; }
    public TemplateService Templates { get; }
    public SessionService Sessions { get; }
    public BodyweightService Bodyweights { get; }
    public MeasurementService Measurements { get; }
    public ExerciseService Exercises { get; }
    public ExerciseSettingsService ExerciseSettings { get; }

    public ValueTask DisposeAsync()
    {
        cache.Dispose();
        return Db.DisposeAsync();
    }
}

using Plate.Core.Domain;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Plate.Web.Data;

public class AppDbContext(DbContextOptions<AppDbContext> options, ICurrentUser currentUser)
    : IdentityDbContext<AppUser>(options)
{
    /// <summary>Query filter names on the soft-deleted entities. Undo ignores only SoftDelete, never Owner.</summary>
    public const string OwnerFilter = "Owner";
    public const string SoftDeleteFilter = "SoftDelete";

    // Read by the query filters on every query, so each request only sees its own user's rows.
    private string? CurrentUserId => currentUser.UserId;

    public DbSet<UserProfile> Profiles => Set<UserProfile>();
    public DbSet<Exercise> Exercises => Set<Exercise>();
    public DbSet<WorkoutTemplate> Templates => Set<WorkoutTemplate>();
    public DbSet<TemplateExercise> TemplateExercises => Set<TemplateExercise>();
    public DbSet<TrainingProgram> Programs => Set<TrainingProgram>();
    public DbSet<ProgramAssignment> ProgramAssignments => Set<ProgramAssignment>();
    public DbSet<ProgramComment> ProgramComments => Set<ProgramComment>();
    public DbSet<TrainerRequest> TrainerRequests => Set<TrainerRequest>();
    public DbSet<WorkoutSession> Sessions => Set<WorkoutSession>();
    public DbSet<SessionExercise> SessionExercises => Set<SessionExercise>();
    public DbSet<SetEntry> Sets => Set<SetEntry>();
    public DbSet<ExercisePhoto> ExercisePhotos => Set<ExercisePhoto>();
    public DbSet<UserExerciseSettings> ExerciseSettings => Set<UserExerciseSettings>();
    public DbSet<BodyweightEntry> Bodyweights => Set<BodyweightEntry>();
    public DbSet<FoodItem> FoodItems => Set<FoodItem>();
    public DbSet<RemovedSeedFood> RemovedSeedFoods => Set<RemovedSeedFood>();
    public DbSet<FoodShortName> FoodShortNames => Set<FoodShortName>();
    public DbSet<FoodLogEntry> FoodLog => Set<FoodLogEntry>();
    public DbSet<FoodLogRequest> FoodLogRequests => Set<FoodLogRequest>();
    public DbSet<SavedMeal> SavedMeals => Set<SavedMeal>();
    public DbSet<SavedMealItem> SavedMealItems => Set<SavedMealItem>();
    public DbSet<UsualFood> UsualFoods => Set<UsualFood>();
    public DbSet<AiCall> AiCalls => Set<AiCall>();
    public DbSet<Recipe> Recipes => Set<Recipe>();
    public DbSet<RecipeIngredient> RecipeIngredients => Set<RecipeIngredient>();
    public DbSet<MaintenanceEstimate> MaintenanceEstimates => Set<MaintenanceEstimate>();
    public DbSet<NutritionTargetDay> NutritionTargetDays => Set<NutritionTargetDay>();
    public DbSet<AppSetting> AppSettings => Set<AppSetting>();
    public DbSet<ParseRun> ParseRuns => Set<ParseRun>();
    public DbSet<Feedback> Feedback => Set<Feedback>();
    public DbSet<FeedbackAttachment> FeedbackAttachments => Set<FeedbackAttachment>();
    public DbSet<LabelScan> LabelScans => Set<LabelScan>();
    public DbSet<LabelScanPhoto> LabelScanPhotos => Set<LabelScanPhoto>();
    public DbSet<ErrorEvent> ErrorEvents => Set<ErrorEvent>();
    public DbSet<ErrorEventDay> ErrorEventDays => Set<ErrorEventDay>();
    public DbSet<DailyTotal> DailyTotals => Set<DailyTotal>();
    public DbSet<ChangelogEntry> Changelog => Set<ChangelogEntry>();
    public DbSet<AdminAudit> AdminAudit => Set<AdminAudit>();
    public DbSet<OnboardingChat> OnboardingChats => Set<OnboardingChat>();
    public DbSet<WeeklySummary> WeeklySummaries => Set<WeeklySummary>();
    public DbSet<Invite> Invites => Set<Invite>();
    public DbSet<PasswordReset> PasswordResets => Set<PasswordReset>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        // Fuzzy name matching for food search and for resolving parsed text to database foods.
        builder.HasPostgresExtension("pg_trgm");

        builder.Entity<UserProfile>(e =>
        {
            e.HasKey(p => p.UserId);
            e.HasOne<AppUser>().WithOne().HasForeignKey<UserProfile>(p => p.UserId).OnDelete(DeleteBehavior.Cascade);
            e.Property(p => p.DisplayName).HasMaxLength(100);
            e.Property(p => p.TimeZoneId).HasMaxLength(64);
            e.Property(p => p.Sex).HasConversion<string>().HasMaxLength(10);
            e.Property(p => p.Goal).HasConversion<string>().HasMaxLength(10);
            e.Property(p => p.ActivityLevel).HasConversion<string>().HasMaxLength(12);
            e.Property(p => p.TargetRatePercentPerWeek).HasPrecision(4, 2);
            e.Property(p => p.GoalWeightKg).HasPrecision(6, 2);
            e.Property(p => p.GoalBeforeChange).HasConversion<string>().HasMaxLength(10);
            e.Property(p => p.RateBeforeChange).HasPrecision(4, 2);
            e.Property(p => p.ProteinGramsPerKg).HasPrecision(4, 2);
            e.Property(p => p.DefaultWeightIncrementKg).HasPrecision(6, 2);
            e.Property(p => p.BarWeightKg).HasPrecision(5, 2);
            e.Property(p => p.Theme).HasConversion<string>().HasMaxLength(10);
            e.Property(p => p.Language).HasConversion<string>().HasMaxLength(12);
            e.HasQueryFilter(p => p.UserId == CurrentUserId);
        });

        builder.Entity<Exercise>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(100);
            e.Property(x => x.NameBg).HasMaxLength(100);
            e.Property(x => x.SeedName).HasMaxLength(100);
            e.Property(x => x.PrimaryMuscle).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Equipment).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Category).HasConversion<string>().HasMaxLength(12);
            e.Property(x => x.Description).HasMaxLength(Exercise.MaxDescriptionLength);
            e.Property(x => x.DescriptionBg).HasMaxLength(Exercise.MaxDescriptionLength);
            e.Property(x => x.VideoUrl).HasMaxLength(Exercise.MaxVideoUrlLength);
            e.Property(x => x.Met).HasPrecision(4, 1);
            e.Ignore(x => x.SecondaryMuscles);
            // Owned, so they are only ever read through an exercise, which has the filter below.
            e.OwnsMany(x => x.MuscleRows, m =>
            {
                m.ToTable("ExerciseMuscles");
                m.WithOwner().HasForeignKey(x => x.ExerciseId);
                m.HasKey(x => new { x.ExerciseId, x.Muscle });
                m.Property(x => x.Muscle).HasConversion<string>().HasMaxLength(20);
            });
            e.HasOne<AppUser>().WithMany().HasForeignKey(x => x.OwnerUserId).OnDelete(DeleteBehavior.Cascade);
            e.HasQueryFilter(x => x.OwnerUserId == null || x.OwnerUserId == CurrentUserId);
        });

        // Visible to whoever sees the exercise: everyone for the shared library, the owner for their own.
        builder.Entity<ExercisePhoto>(e =>
        {
            e.HasKey(p => p.ExerciseId);
            e.Property(p => p.ContentType).HasMaxLength(20);
            e.HasOne(p => p.Exercise).WithOne().HasForeignKey<ExercisePhoto>(p => p.ExerciseId).OnDelete(DeleteBehavior.Cascade);
            e.HasQueryFilter(p => p.Exercise.OwnerUserId == null || p.Exercise.OwnerUserId == CurrentUserId);
        });

        builder.Entity<WorkoutTemplate>(e =>
        {
            e.Property(t => t.Name).HasMaxLength(100);
            e.HasOne<AppUser>().WithMany().HasForeignKey(t => t.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(t => new { t.UserId, t.SortOrder });
            e.HasOne(t => t.Program).WithMany(p => p.Workouts).HasForeignKey(t => t.ProgramId).OnDelete(DeleteBehavior.Cascade);
            // The copy is the person's own and stays when the trainer takes the program back.
            e.HasOne(t => t.Assignment).WithMany().HasForeignKey(t => t.AssignmentId).OnDelete(DeleteBehavior.SetNull);
            e.HasQueryFilter(t => t.UserId == CurrentUserId);
        });

        // Trainers' programs (SPEC 14.1).
        builder.Entity<TrainingProgram>(e =>
        {
            e.Property(p => p.Name).HasMaxLength(100);
            e.Property(p => p.Description).HasMaxLength(TrainingProgram.MaxDescriptionLength);
            e.HasOne<AppUser>().WithMany().HasForeignKey(p => p.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasQueryFilter(p => p.UserId == CurrentUserId);
        });

        // Visible to the person it was given to. The trainer reads the ones of their own programs past this filter, only
        // in TrainerPrograms.
        builder.Entity<ProgramAssignment>(e =>
        {
            e.Property(a => a.Status).HasConversion<string>().HasMaxLength(10);
            e.HasOne(a => a.Program).WithMany(p => p.Assignments).HasForeignKey(a => a.ProgramId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<AppUser>().WithMany().HasForeignKey(a => a.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(a => new { a.ProgramId, a.UserId }).IsUnique();
            e.HasQueryFilter(a => a.UserId == CurrentUserId);
        });

        // The trainer's, like the program. The people who have it read them past this filter, only in AssignedPrograms.
        builder.Entity<ProgramComment>(e =>
        {
            e.Property(c => c.Text).HasMaxLength(ProgramComment.MaxTextLength);
            e.HasOne(c => c.Program).WithMany(p => p.Comments).HasForeignKey(c => c.ProgramId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(c => c.Assignment).WithMany().HasForeignKey(c => c.AssignmentId).OnDelete(DeleteBehavior.Cascade);
            e.HasQueryFilter(c => c.Program.UserId == CurrentUserId);
        });

        // The administrator reads and answers them past the filter, only in TrainerRequests.
        builder.Entity<TrainerRequest>(e =>
        {
            e.HasKey(r => r.UserId);
            e.Property(r => r.Message).HasMaxLength(TrainerRequest.MaxMessageLength);
            e.Property(r => r.Status).HasConversion<string>().HasMaxLength(10);
            e.HasOne<AppUser>().WithOne().HasForeignKey<TrainerRequest>(r => r.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasQueryFilter(r => r.UserId == CurrentUserId);
        });

        builder.Entity<TemplateExercise>(e =>
        {
            e.HasOne(x => x.Template).WithMany(t => t.Exercises).HasForeignKey(x => x.TemplateId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Exercise).WithMany().HasForeignKey(x => x.ExerciseId).OnDelete(DeleteBehavior.Restrict);
            e.HasQueryFilter(OwnerFilter, x => x.Template.UserId == CurrentUserId);
            e.HasQueryFilter(SoftDeleteFilter, x => x.DeletedAt == null);
        });

        builder.Entity<WorkoutSession>(e =>
        {
            e.HasOne<AppUser>().WithMany().HasForeignKey(s => s.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(s => s.Template).WithMany().HasForeignKey(s => s.TemplateId).OnDelete(DeleteBehavior.SetNull);
            e.Property(s => s.Notes).HasMaxLength(2000);
            e.Ignore(s => s.IsActive);
            e.HasIndex(s => new { s.UserId, s.StartedAt });

            // At most one active session per user.
            e.HasIndex(s => s.UserId).IsUnique().HasFilter("\"EndedAt\" IS NULL").HasDatabaseName("IX_Sessions_OneActivePerUser");
            e.HasQueryFilter(s => s.UserId == CurrentUserId);
        });

        builder.Entity<SessionExercise>(e =>
        {
            e.HasOne(x => x.Session).WithMany(s => s.Exercises).HasForeignKey(x => x.SessionId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Exercise).WithMany().HasForeignKey(x => x.ExerciseId).OnDelete(DeleteBehavior.Restrict);
            e.Property(x => x.WeightIncrementKg).HasPrecision(6, 2);
            e.HasQueryFilter(OwnerFilter, x => x.Session.UserId == CurrentUserId);
            e.HasQueryFilter(SoftDeleteFilter, x => x.DeletedAt == null);
        });

        builder.Entity<SetEntry>(e =>
        {
            e.HasOne(x => x.SessionExercise).WithMany(se => se.Sets).HasForeignKey(x => x.SessionExerciseId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.WeightKg).HasPrecision(6, 2);
            e.Property(x => x.Rpe).HasPrecision(3, 1);
            e.HasIndex(x => x.ClientId).IsUnique();
            e.HasQueryFilter(OwnerFilter, x => x.SessionExercise.Session.UserId == CurrentUserId);

            // Also hidden while its exercise is removed, so history, volume and export skip it.
            e.HasQueryFilter(SoftDeleteFilter, x => x.DeletedAt == null && x.SessionExercise.DeletedAt == null);
        });

        builder.Entity<UserExerciseSettings>(e =>
        {
            e.HasKey(x => new { x.UserId, x.ExerciseId });
            e.Property(x => x.Note).HasMaxLength(UserExerciseSettings.MaxNoteLength);
            e.Property(x => x.BarWeightKg).HasPrecision(5, 2);
            e.Property(x => x.WeightIncrementKg).HasPrecision(6, 2);
            e.HasOne<AppUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Exercise>().WithMany().HasForeignKey(x => x.ExerciseId).OnDelete(DeleteBehavior.Cascade);
            e.HasQueryFilter(x => x.UserId == CurrentUserId);
        });

        builder.Entity<BodyweightEntry>(e =>
        {
            e.HasOne<AppUser>().WithMany().HasForeignKey(b => b.UserId).OnDelete(DeleteBehavior.Cascade);
            e.Property(b => b.WeightKg).HasPrecision(6, 2);
            e.Property(b => b.WaistCm).HasPrecision(5, 1);
            e.HasIndex(b => new { b.UserId, b.Date }).IsUnique();
            e.HasQueryFilter(b => b.UserId == CurrentUserId);
        });

        builder.Entity<FoodItem>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(200);
            e.Property(x => x.NameBg).HasMaxLength(200);
            e.Property(x => x.Brand).HasMaxLength(200);
            e.Property(x => x.Barcode).HasMaxLength(32);
            e.Property(x => x.Source).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Category).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Unit).HasConversion<string>().HasMaxLength(12);
            e.Property(x => x.KcalPer100g).HasPrecision(7, 2);
            e.Property(x => x.ProteinPer100g).HasPrecision(6, 2);
            e.Property(x => x.CarbsPer100g).HasPrecision(6, 2);
            e.Property(x => x.FatPer100g).HasPrecision(6, 2);
            e.Property(x => x.FiberPer100g).HasPrecision(6, 2);
            e.Property(x => x.SaturatedFatPer100g).HasPrecision(6, 2);
            e.Property(x => x.DefaultServingGrams).HasPrecision(7, 1);
            e.Property(x => x.PieceGrams).HasPrecision(7, 1);
            e.Property(x => x.PackGrams).HasPrecision(7, 1);
            e.HasOne<AppUser>().WithMany().HasForeignKey(x => x.OwnerUserId).OnDelete(DeleteBehavior.Cascade);
            // A barcode is unique among shared foods, and per owner among private ones (SPEC 4).
            e.HasIndex(x => x.Barcode).IsUnique().HasFilter("\"Barcode\" IS NOT NULL AND \"OwnerUserId\" IS NULL").HasDatabaseName("IX_FoodItems_Barcode_Shared");
            e.HasIndex(x => new { x.OwnerUserId, x.Barcode }).IsUnique().HasFilter("\"Barcode\" IS NOT NULL AND \"OwnerUserId\" IS NOT NULL").HasDatabaseName("IX_FoodItems_Owner_Barcode");
            // AddedByUserId has no foreign key, like Invite.CreatedByUserId: a deleted account's id stays, so its shared
            // foods still read as another user's, and null means only "creator unknown" (SPEC 4).
            e.Property(x => x.AddedByUserId).HasMaxLength(450);
            // The owner index above is filtered to barcodes, so the foreign key keeps its own.
            e.HasIndex(x => x.OwnerUserId);
            e.HasIndex(x => x.Name).HasMethod("gin").HasOperators("gin_trgm_ops");
            e.HasIndex(x => x.NameBg).HasMethod("gin").HasOperators("gin_trgm_ops");
            e.HasIndex(x => x.Brand).HasMethod("gin").HasOperators("gin_trgm_ops");
            e.HasQueryFilter(x => x.OwnerUserId == null || x.OwnerUserId == CurrentUserId);
        });

        builder.Entity<RemovedSeedFood>(e =>
        {
            e.HasKey(x => x.Key);
            e.Property(x => x.Key).HasMaxLength(220);
        });

        builder.Entity<FoodShortName>(e =>
        {
            e.HasKey(x => new { x.FoodItemId, x.Language });
            e.Property(x => x.Language).HasMaxLength(5);
            e.Property(x => x.SourceName).HasMaxLength(200);
            e.Property(x => x.ShortName).HasMaxLength(Plate.Core.Nutrition.FoodNaming.MaxLength);
            e.Property(x => x.Status).HasMaxLength(Plate.Core.Nutrition.FoodNaming.MaxStatusLength);
            e.HasOne<FoodItem>().WithMany().HasForeignKey(x => x.FoodItemId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<FoodLogEntry>(e =>
        {
            e.Property(x => x.Description).HasMaxLength(200);
            e.Property(x => x.Meal).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Source).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Unit).HasConversion<string>().HasMaxLength(12);
            e.Property(x => x.AiModel).HasMaxLength(100);
            e.Property(x => x.MatchModel).HasMaxLength(100);
            e.Property(x => x.Status).HasMaxLength(Plate.Core.Nutrition.FoodNaming.MaxStatusLength);
            e.Property(x => x.Grams).HasPrecision(7, 1);
            e.Property(x => x.Kcal).HasPrecision(7, 1);
            e.Property(x => x.ProteinG).HasPrecision(6, 1);
            e.Property(x => x.CarbsG).HasPrecision(6, 1);
            e.Property(x => x.FatG).HasPrecision(6, 1);
            e.Property(x => x.FiberG).HasPrecision(6, 1);
            e.Property(x => x.SaturatedFatG).HasPrecision(6, 1);
            e.HasOne<AppUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.FoodItem).WithMany().HasForeignKey(x => x.FoodItemId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne<ParseRun>().WithMany().HasForeignKey(x => x.ParseRunId).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(x => new { x.UserId, x.Date });
            e.HasIndex(x => new { x.UserId, x.FoodItemId, x.CreatedAt }); // last amounts (SPEC 5.10)
            e.HasQueryFilter(OwnerFilter, x => x.UserId == CurrentUserId);
            e.HasQueryFilter(SoftDeleteFilter, x => x.DeletedAt == null);
        });

        builder.Entity<FoodLogRequest>(e =>
        {
            e.HasKey(x => new { x.UserId, x.RequestId });
            e.Property(x => x.Location).HasMaxLength(2048);
            e.HasOne<AppUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasQueryFilter(x => x.UserId == CurrentUserId);
        });

        builder.Entity<SavedMeal>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(SavedMeal.MaxNameLength);
            e.HasOne<AppUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => x.UserId);
            e.HasQueryFilter(x => x.UserId == CurrentUserId);
        });

        builder.Entity<SavedMealItem>(e =>
        {
            e.HasOne(x => x.SavedMeal).WithMany(m => m.Items).HasForeignKey(x => x.SavedMealId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<FoodItem>().WithMany().HasForeignKey(x => x.FoodItemId).OnDelete(DeleteBehavior.SetNull);
            e.Property(x => x.Description).HasMaxLength(200);
            e.Property(x => x.Source).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Unit).HasConversion<string>().HasMaxLength(12);
            e.Property(x => x.Grams).HasPrecision(7, 1);
            e.Property(x => x.Kcal).HasPrecision(7, 1);
            e.Property(x => x.ProteinG).HasPrecision(6, 1);
            e.Property(x => x.CarbsG).HasPrecision(6, 1);
            e.Property(x => x.FatG).HasPrecision(6, 1);
            e.Property(x => x.FiberG).HasPrecision(6, 1);
            e.Property(x => x.SaturatedFatG).HasPrecision(6, 1);
            e.HasQueryFilter(x => x.SavedMeal.UserId == CurrentUserId);
        });

        builder.Entity<AiCall>(e =>
        {
            e.Property(x => x.Task).HasMaxLength(AiCall.MaxTaskLength);
            e.Property(x => x.Model).HasMaxLength(AiCall.MaxModelLength);
            e.Property(x => x.Cost).HasPrecision(12, 8);
            e.HasOne<AppUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.UserId, x.At });
            e.HasIndex(x => x.At);
            e.HasQueryFilter(x => x.UserId == CurrentUserId);
        });

        builder.Entity<Recipe>(e =>
        {
            e.HasKey(x => x.FoodItemId);
            e.HasOne(x => x.FoodItem).WithOne().HasForeignKey<Recipe>(x => x.FoodItemId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.YieldGrams).HasPrecision(7, 1);
            // The recipe's food is private, so its owner is the recipe's.
            e.HasQueryFilter(x => x.FoodItem.OwnerUserId != null && x.FoodItem.OwnerUserId == CurrentUserId);
        });

        builder.Entity<RecipeIngredient>(e =>
        {
            e.HasOne(x => x.Recipe).WithMany(r => r.Ingredients).HasForeignKey(x => x.RecipeFoodItemId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<FoodItem>().WithMany().HasForeignKey(x => x.FoodItemId).OnDelete(DeleteBehavior.SetNull);
            e.Property(x => x.Description).HasMaxLength(200);
            e.Property(x => x.Grams).HasPrecision(7, 1);
            e.Property(x => x.KcalPer100g).HasPrecision(7, 2);
            e.Property(x => x.ProteinPer100g).HasPrecision(6, 2);
            e.Property(x => x.CarbsPer100g).HasPrecision(6, 2);
            e.Property(x => x.FatPer100g).HasPrecision(6, 2);
            e.Property(x => x.FiberPer100g).HasPrecision(6, 2);
            e.Property(x => x.SaturatedFatPer100g).HasPrecision(6, 2);
            e.HasQueryFilter(x => x.Recipe.FoodItem.OwnerUserId != null && x.Recipe.FoodItem.OwnerUserId == CurrentUserId);
        });

        builder.Entity<UsualFood>(e =>
        {
            e.Property(x => x.Phrase).HasMaxLength(Plate.Core.Nutrition.UsualFoods.MaxLength);
            e.HasOne<AppUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<FoodItem>().WithMany().HasForeignKey(x => x.FoodItemId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.UserId, x.Phrase }).IsUnique();
            e.HasQueryFilter(x => x.UserId == CurrentUserId);
        });

        // Shared by all accounts, so no user filter.
        builder.Entity<AppSetting>(e =>
        {
            e.HasKey(x => x.Name);
            e.Property(x => x.Name).HasMaxLength(64);
            e.Property(x => x.Value).HasMaxLength(2000);
            e.Property(x => x.UpdatedByUserId).HasMaxLength(450);
        });

        builder.Entity<NutritionTargetDay>(e =>
        {
            e.HasKey(x => new { x.UserId, x.Date });
            e.HasOne<AppUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.Values).HasColumnType("jsonb");
            e.HasQueryFilter(x => x.UserId == CurrentUserId);
        });

        builder.Entity<MaintenanceEstimate>(e =>
        {
            e.Property(x => x.Method).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.TrendWeightKg).HasPrecision(6, 2);
            e.Property(x => x.LoggingCompleteness).HasPrecision(4, 3);
            e.HasOne<AppUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.UserId, x.CalculatedOn }).IsUnique();
            e.HasQueryFilter(x => x.UserId == CurrentUserId);
        });

        // Feedback (SPEC 11). JSON snapshots are stored as jsonb strings and read only by the CLI and the services.
        builder.Entity<OnboardingChat>(e =>
        {
            e.HasKey(x => x.UserId);
            e.HasOne<AppUser>().WithOne().HasForeignKey<OnboardingChat>(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.Draft).HasColumnType("jsonb");
            e.Property(x => x.Messages).HasColumnType("jsonb");
            e.Property(x => x.Rejected).HasColumnType("jsonb");
            e.Property(x => x.QuickReplies).HasColumnType("jsonb");
            e.Property(x => x.Model).HasMaxLength(100);
            e.HasQueryFilter(x => x.UserId == CurrentUserId);
        });

        builder.Entity<WeeklySummary>(e =>
        {
            e.HasOne<AppUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.UserId, x.WeekStart }).IsUnique();
            e.Property(x => x.Summary).HasMaxLength(Plate.Core.Summary.WeeklySummaryText.MaxSummary);
            e.Property(x => x.Motivation).HasMaxLength(Plate.Core.Summary.WeeklySummaryText.MaxLine);
            e.Property(x => x.Language).HasConversion<string>().HasMaxLength(12);
            e.Property(x => x.Model).HasMaxLength(100);
            e.HasQueryFilter(x => x.UserId == CurrentUserId);
        });

        builder.Entity<ParseRun>(e =>
        {
            e.Property(x => x.Text).HasMaxLength(1000);
            e.Property(x => x.AiModel).HasMaxLength(100);
            e.Property(x => x.MatchModel).HasMaxLength(100);
            e.Property(x => x.ParserError).HasMaxLength(500);
            e.Property(x => x.Parsed).HasColumnType("jsonb");
            e.Property(x => x.Resolved).HasColumnType("jsonb");
            e.Property(x => x.Saved).HasColumnType("jsonb");
            e.HasOne<AppUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.UserId, x.CreatedAt });
            e.HasIndex(x => x.CreatedAt);
            e.HasQueryFilter(x => x.UserId == CurrentUserId);
        });

        // Label photos read by the label model (SPEC 6.6), up to three per scan, in their own table so lists never load them.
        builder.Entity<LabelScan>(e =>
        {
            e.Property(x => x.Model).HasMaxLength(100);
            e.Property(x => x.Error).HasMaxLength(300);
            e.Property(x => x.Reading).HasColumnType("jsonb");
            e.Property(x => x.Values).HasColumnType("jsonb");
            e.Property(x => x.Saved).HasColumnType("jsonb");
            e.HasOne<AppUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<FoodItem>().WithMany().HasForeignKey(x => x.FoodItemId).OnDelete(DeleteBehavior.SetNull);
            e.HasMany(x => x.Photos).WithOne(p => p.LabelScan).HasForeignKey(p => p.LabelScanId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.UserId, x.CreatedAt });
            e.HasIndex(x => x.CreatedAt);
            e.HasQueryFilter(x => x.UserId == CurrentUserId);
        });

        builder.Entity<LabelScanPhoto>(e =>
        {
            e.Property(x => x.ContentType).HasMaxLength(20);
            e.HasIndex(x => new { x.LabelScanId, x.Position }).IsUnique();
            e.HasQueryFilter(x => x.LabelScan.UserId == CurrentUserId);
        });

        builder.Entity<ErrorEventDay>(e =>
        {
            e.HasKey(x => new { x.ErrorEventId, x.Day });
            e.HasOne<ErrorEvent>().WithMany().HasForeignKey(x => x.ErrorEventId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => x.Day);
        });

        // Nobody's data: no user column, so no query filter, export or account deletion (SPEC 11).
        builder.Entity<DailyTotal>(e =>
        {
            e.HasKey(x => new { x.Day, x.Kind, x.Name });
            e.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Name).HasMaxLength(DailyTotal.MaxNameLength);
            e.Property(x => x.Cost).HasPrecision(14, 8);
        });

        builder.Entity<Feedback>(e =>
        {
            e.Property(x => x.Source).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Area).HasConversion<string>().HasMaxLength(30);
            e.Property(x => x.Rating).HasConversion<string>().HasMaxLength(10);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Message).HasMaxLength(Core.Domain.Feedback.MaxMessageLength);
            e.Property(x => x.Reply).HasMaxLength(Core.Domain.Feedback.MaxReplyLength);
            e.Property(x => x.FixedInVersion).HasMaxLength(40);
            e.Property(x => x.Context).HasColumnType("jsonb");
            e.Ignore(x => x.HasUnreadReply);
            e.HasOne<AppUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.ParseRun).WithMany().HasForeignKey(x => x.ParseRunId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne<ErrorEvent>().WithMany().HasForeignKey(x => x.ErrorEventId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(x => x.Attachment).WithOne(a => a.Feedback).HasForeignKey<FeedbackAttachment>(a => a.FeedbackId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => x.ClientId).IsUnique();
            e.HasIndex(x => new { x.UserId, x.CreatedAt });
            e.HasIndex(x => x.Status);
            e.HasQueryFilter(x => x.UserId == CurrentUserId);
        });

        builder.Entity<FeedbackAttachment>(e =>
        {
            e.Property(x => x.ContentType).HasMaxLength(20);
            e.HasIndex(x => x.FeedbackId).IsUnique();
            e.HasQueryFilter(x => x.Feedback.UserId == CurrentUserId);
        });

        // Not user data: written for anyone, read only by the CLI.
        builder.Entity<ErrorEvent>(e =>
        {
            e.Property(x => x.Fingerprint).HasMaxLength(16);
            e.Property(x => x.Origin).HasConversion<string>().HasMaxLength(10);
            e.Property(x => x.Type).HasMaxLength(200);
            e.Property(x => x.Message).HasMaxLength(1000);
            e.Property(x => x.Path).HasMaxLength(300);
            e.Property(x => x.Stack).HasMaxLength(4000);
            e.Property(x => x.UserId).HasMaxLength(450);
            e.Property(x => x.LastTraceId).HasMaxLength(100);
            e.Property(x => x.FirstVersion).HasMaxLength(40);
            e.Property(x => x.LastVersion).HasMaxLength(40);
            e.HasIndex(x => x.Fingerprint).IsUnique();
            e.HasIndex(x => x.LastSeenAt);
        });

        // Shared by all accounts.
        builder.Entity<ChangelogEntry>(e =>
        {
            e.Property(x => x.TextEn).HasMaxLength(ChangelogEntry.MaxTextLength);
            e.Property(x => x.TextBg).HasMaxLength(ChangelogEntry.MaxTextLength);
            e.Property(x => x.Version).HasMaxLength(40);
            e.HasOne<Feedback>().WithMany().HasForeignKey(x => x.FeedbackId).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(x => x.CreatedAt);
        });

        // Invites (SPEC 9): not user data, only the developer sees them. CreatedByUserId has no foreign key, so an
        // invite outlives the account that made it; deleting the account it created only clears RedeemedByUserId.
        builder.Entity<Invite>(e =>
        {
            e.Property(x => x.TokenHash).HasMaxLength(32);
            e.Property(x => x.Note).HasMaxLength(InviteRules.MaxNoteLength);
            e.Property(x => x.CreatedByUserId).HasMaxLength(450);
            e.HasOne<AppUser>().WithMany().HasForeignKey(x => x.RedeemedByUserId).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(x => x.TokenHash).IsUnique();
            e.HasIndex(x => x.CreatedAt);
        });

        // Password reset links (SPEC 9 and 12): not user-facing data, only the developer creates and revokes them.
        // Deleting the target account cascades its reset links; CreatedByUserId has no foreign key, like Invite.
        builder.Entity<PasswordReset>(e =>
        {
            e.Property(x => x.TokenHash).HasMaxLength(32);
            e.Property(x => x.CreatedByUserId).HasMaxLength(450);
            e.HasOne<AppUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => x.TokenHash).IsUnique();
            e.HasIndex(x => new { x.UserId, x.CreatedAt });
            e.HasIndex(x => x.CreatedAt);
        });

        // Admin actions (SPEC 12): read only in the admin area and the CLI. No foreign key, so the trail outlives an account.
        builder.Entity<AdminAudit>(e =>
        {
            e.Property(x => x.UserId).HasMaxLength(450);
            e.Property(x => x.Via).HasConversion<string>().HasMaxLength(10);
            e.Property(x => x.Action).HasMaxLength(40);
            e.Property(x => x.Target).HasMaxLength(Data.AdminAudit.MaxTargetLength);
            e.Property(x => x.Ip).HasMaxLength(64);
            e.Property(x => x.Detail).HasMaxLength(Data.AdminAudit.MaxDetailLength);
            e.HasIndex(x => x.At);
        });
    }
}

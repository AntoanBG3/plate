using Plate.Core.Domain;
using Microsoft.EntityFrameworkCore;
using static Plate.Core.Domain.Equipment;
using static Plate.Core.Domain.Muscle;

namespace Plate.Web.Data.Seed;

/// <summary>
/// The shared catalogue of exercises (SPEC 14.12): the strength exercises of <see cref="ExerciseSeed"/> with a
/// description, and the cardio and stretching ones, which only this version has.
/// </summary>
public static class ExerciseCatalogue
{
    // The MET values are from the Compendium of Physical Activities (2024), by the code beside each.
    private static Exercise Cardio(string name, Equipment equipment, decimal met, Muscle primary, params Muscle[] secondary) =>
        new() { Name = name, Equipment = equipment, Category = ExerciseCategory.Cardio, Met = met, PrimaryMuscle = primary, SecondaryMuscles = [.. secondary] };

    private static Exercise Stretch(string name, Muscle primary, params Muscle[] secondary) =>
        new() { Name = name, Equipment = Bodyweight, Category = ExerciseCategory.Stretching, PrimaryMuscle = primary, SecondaryMuscles = [.. secondary] };

    private static IEnumerable<Exercise> Timed() =>
    [
        Cardio("Running", Other, 8.5m, Quads, Hamstrings, Glutes, Calves), // 12030
        Cardio("Brisk walking", Other, 4.8m, Quads, Hamstrings, Glutes, Calves), // 17200
        Cardio("Treadmill walking", Machine, 3.8m, Quads, Hamstrings, Glutes, Calves), // 17355
        Cardio("Cycling", Other, 6.8m, Quads, Glutes, Hamstrings, Calves), // 01020
        Cardio("Exercise bike", Machine, 6.8m, Quads, Glutes, Hamstrings, Calves), // 01200
        Cardio("Elliptical trainer", Machine, 5.0m, Quads, Glutes, Hamstrings, Back), // 02048
        Cardio("Rowing machine", Machine, 5.0m, Back, Quads, Glutes, Hamstrings, Biceps), // 02071
        Cardio("Stair climber", Machine, 9.3m, Glutes, Quads, Hamstrings, Calves), // 02065
        Cardio("Jump rope", Other, 8.3m, Calves, Quads, Shoulders), // 15552
        Cardio("Swimming", Other, 5.8m, Back, Shoulders, Triceps, Abs), // 18240
        Cardio("Circuit training", Bodyweight, 5.0m, Quads, Glutes, Chest, Abs), // 02035
        Stretch("Hamstring stretch", Hamstrings, Calves),
        Stretch("Quad stretch", Quads),
        Stretch("Hip flexor stretch", Quads, Glutes),
        Stretch("Calf stretch", Calves),
        Stretch("Glute stretch", Glutes),
        Stretch("Butterfly stretch", Glutes),
        Stretch("Chest stretch", Chest, Shoulders),
        Stretch("Shoulder stretch", Shoulders, Back),
        Stretch("Triceps stretch", Triceps, Shoulders),
        Stretch("Child's pose", Back, Shoulders),
        Stretch("Cobra stretch", Abs, Back),
        Stretch("Cat-cow", Back, Abs),
    ];

    public static IReadOnlyList<Exercise> All()
    {
        var all = ExerciseSeed.All().Concat(Timed()).ToList();
        all.ForEach(e => (e.SeedName, e.Description) = (e.Name, Descriptions[e.Name]));
        return all;
    }

    /// <summary>
    /// Adds what the shared library lacks, and fills in the details of the exercises it had before there were any. One that
    /// an administrator renamed is still known by its first name, and what they wrote or cleared stays (SPEC 14.14).
    /// </summary>
    public static async Task SeedAsync(AppDbContext db, CancellationToken ct)
    {
        // An added exercise can have the first name of a renamed one; then the renamed one is the seed's.
        var existing = (await db.Exercises.IgnoreQueryFilters().Where(e => e.OwnerUserId == null).ToListAsync(ct))
            .GroupBy(e => e.SeedName ?? e.Name)
            .ToDictionary(g => g.Key, g => g.OrderBy(e => e.SeedName is null).First());
        foreach (var exercise in All())
        {
            if (!existing.TryGetValue(exercise.Name, out var known))
            {
                db.Exercises.Add(exercise);
            }
            else if (known.EditedAt is null)
            {
                known.Description ??= exercise.Description;
            }
        }

        // Writes only what changed, which after the first start is nothing.
        await db.SaveChangesAsync(ct);
    }

    /// <summary>In English, by name; the Bulgarian is in strings.bg.json, like the names.</summary>
    private static readonly Dictionary<string, string> Descriptions = new()
    {
        ["Bench press"] = "Lie on the bench with your eyes under the bar and your shoulder blades pulled together. Lower the bar to the middle of your chest and press it back up until your arms are straight.",
        ["Incline bench press"] = "Set the bench to about 30 degrees. Lower the bar to the upper chest, just below the collarbones, and press it straight up.",
        ["Dumbbell bench press"] = "Lie on the bench with a dumbbell in each hand beside your chest. Press both up until your arms are straight and lower them slowly to chest level.",
        ["Incline dumbbell press"] = "Set the bench to about 30 degrees. Press the dumbbells up from the sides of your upper chest and lower them under control.",
        ["Machine chest press"] = "Set the seat so that the handles are level with the middle of your chest. Push them forward without lifting your back from the pad, then return slowly.",
        ["Cable fly"] = "Stand between the two pulleys with your elbows slightly bent. Bring your hands together in front of your chest in a wide arc and open them slowly.",
        ["Dip"] = "Hold yourself up on the parallel bars with straight arms. Lean slightly forward, lower yourself until your upper arms are level with the floor, and push back up.",
        ["Push-up"] = "Place your hands a little wider than your shoulders and keep your body in a straight line. Lower your chest almost to the floor and push back up.",
        ["Decline bench press"] = "Lie on a bench that slopes down towards your head, with your feet held. Lower the bar to the bottom of your chest and press it up.",
        ["Smith machine bench press"] = "Place the bench so that the bar comes down to the middle of your chest. Turn the bar to unlock it, lower it to your chest and press it up along the rails.",
        ["Dumbbell fly"] = "Lie on the bench with the dumbbells above your chest and your elbows slightly bent. Open your arms wide until you feel a stretch in the chest and bring them back together.",
        ["Incline dumbbell fly"] = "On a bench set to about 30 degrees, open your arms wide with slightly bent elbows and bring the dumbbells together above your upper chest.",
        ["Pec deck"] = "Sit with your back against the pad and your arms open at chest height. Bring the handles together in front of you and open them slowly.",
        ["Dumbbell pullover"] = "Lie on the bench and hold one dumbbell above your chest with both hands. Lower it in an arc behind your head with almost straight arms and bring it back.",
        ["Deadlift"] = "Stand with the bar over the middle of your feet, bend down and take hold of it with a flat back. Push the floor away and stand up, keeping the bar close to your legs.",
        ["Pull-up"] = "Hang from the bar with your palms facing away, a little wider than your shoulders. Pull yourself up until your chin passes the bar and lower yourself slowly.",
        ["Chin-up"] = "Hang from the bar with your palms facing you, at shoulder width. Pull yourself up until your chin passes the bar and lower yourself slowly.",
        ["Lat pulldown"] = "Sit with your thighs under the pads and hold the bar wider than your shoulders. Pull it down to your upper chest without swinging and let it up slowly.",
        ["Barbell row"] = "Bend forward with a flat back and the bar hanging from straight arms. Pull it to your stomach, squeeze your shoulder blades together and lower it.",
        ["Dumbbell row"] = "Support yourself on the bench with one hand and one knee. Pull the dumbbell towards your hip with the other hand and lower it until the arm is straight.",
        ["Seated cable row"] = "Sit with slightly bent knees and an upright back. Pull the handle to your stomach, squeeze your shoulder blades together and return without rounding your back.",
        ["Chest-supported row"] = "Rest your chest on the pad so that your lower back does no work. Pull the handles back, squeeze your shoulder blades together and return slowly.",
        ["Neutral-grip pull-up"] = "Hang from the parallel handles with your palms facing each other. Pull yourself up until your chin is above your hands and lower yourself slowly.",
        ["Inverted row"] = "Hang under a low bar with your body straight and your heels on the floor. Pull your chest to the bar and lower yourself until your arms are straight.",
        ["T-bar row"] = "Stand over the bar, bend forward with a flat back and take hold of the handle. Pull the weight to your chest and lower it under control.",
        ["Straight-arm pulldown"] = "Stand facing the high pulley with almost straight arms. Push the bar down in an arc to your thighs and let it up slowly.",
        ["Back extension"] = "Fix your feet in the machine with your hips on the pad. Lower your upper body with a flat back and raise it until your body is in a straight line.",
        ["Barbell shrug"] = "Hold the bar in front of your thighs with straight arms. Lift your shoulders straight up towards your ears, pause and lower them.",
        ["Dumbbell shrug"] = "Hold a dumbbell at each side with straight arms. Lift your shoulders straight up towards your ears, pause and lower them.",
        ["Sumo deadlift"] = "Stand with your feet wide apart, toes pointing out, and hold the bar between your knees. Keep your chest up and stand up by pushing your knees out.",
        ["Trap bar deadlift"] = "Stand inside the bar and hold the handles at your sides. Keep your back flat and stand up by pushing the floor away.",
        ["Overhead press"] = "Hold the bar on your upper chest with your hands just outside your shoulders. Press it straight above your head without leaning back and lower it.",
        ["Seated dumbbell shoulder press"] = "Sit with your back against the pad and the dumbbells at ear height. Press them above your head until your arms are straight and lower them slowly.",
        ["Lateral raise"] = "Stand with a dumbbell at each side and your elbows slightly bent. Raise your arms out to the sides up to shoulder height and lower them slowly.",
        ["Cable lateral raise"] = "Stand sideways to the low pulley and hold the handle with the far hand. Raise the arm out to the side up to shoulder height and lower it slowly.",
        ["Rear delt fly"] = "Bend forward with a flat back and let the dumbbells hang. Raise your arms out to the sides, feel the back of the shoulders work and lower them slowly.",
        ["Face pull"] = "Set the rope at face height. Pull it towards your forehead with your elbows high, so that your hands end up beside your ears, and return slowly.",
        ["Arnold press"] = "Start with the dumbbells in front of your shoulders and your palms facing you. Turn your palms forward while you press up, and turn them back on the way down.",
        ["Machine shoulder press"] = "Set the seat so that the handles are at shoulder height. Push them up without lifting your back from the pad and lower them slowly.",
        ["Front raise"] = "Hold the dumbbells in front of your thighs. Raise them forward with almost straight arms up to shoulder height and lower them slowly.",
        ["Upright row"] = "Hold the bar in front of your thighs at shoulder width. Pull it up along your body, leading with the elbows, until they are level with your shoulders.",
        ["Reverse pec deck"] = "Sit facing the machine and hold the handles at shoulder height. Open your arms back in a wide arc and return slowly.",
        ["Barbell curl"] = "Stand with the bar in front of your thighs, palms facing forward. Bend your elbows to bring it up to your chest without moving the upper arms, and lower it slowly.",
        ["Dumbbell curl"] = "Stand with a dumbbell at each side. Bend your elbows and turn your palms up as you lift, then lower the dumbbells slowly.",
        ["Hammer curl"] = "Hold the dumbbells with your palms facing each other, as you would hold a hammer. Bend your elbows without turning your hands and lower slowly.",
        ["Cable curl"] = "Stand facing the low pulley with your elbows at your sides. Bring the bar up to your chest and lower it slowly against the pull of the cable.",
        ["Bayesian curl"] = "Stand with your back to the low pulley and let the cable pull your arm behind you. Bend the elbow without moving the upper arm and return slowly.",
        ["EZ-bar curl"] = "Hold the angled parts of the bar, which are easier on the wrists. Bring it up to your chest with your elbows at your sides and lower it slowly.",
        ["Preacher curl"] = "Rest your upper arms on the sloping pad. Lift the bar until your forearms are upright and lower it slowly until your arms are almost straight.",
        ["Incline dumbbell curl"] = "Sit back on a bench set to about 45 degrees and let your arms hang. Bend your elbows without moving the upper arms forward and lower slowly.",
        ["Concentration curl"] = "Sit and rest your elbow on the inside of your thigh. Lift the dumbbell towards your shoulder, pause and lower it slowly.",
        ["Reverse curl"] = "Hold the bar with your palms facing down. Bend your elbows without moving the upper arms and lower the bar slowly.",
        ["Wrist curl"] = "Rest your forearms on your thighs or a bench with your palms up. Let the bar pull your wrists down and curl it up using only the wrists.",
        ["Triceps pushdown"] = "Stand at the high pulley with your elbows at your sides. Push the handle down until your arms are straight and let it up slowly.",
        ["Overhead cable triceps extension"] = "Stand with your back to the pulley and hold the rope behind your head. Straighten your arms forward and up without moving the elbows, then return slowly.",
        ["Skull crusher"] = "Lie on the bench with the bar above you. Bend only your elbows to lower it towards your forehead and straighten your arms again.",
        ["Close-grip bench press"] = "Hold the bar at shoulder width. Lower it to the bottom of your chest with your elbows close to your body and press it up.",
        ["Overhead dumbbell triceps extension"] = "Hold one dumbbell above your head with both hands. Lower it behind your head by bending your elbows and straighten your arms again.",
        ["Triceps kickback"] = "Bend forward with your upper arm along your body. Straighten the elbow until the arm is level with your back and return slowly.",
        ["Bench dip"] = "Put your hands on the edge of a bench behind you and your legs out in front. Lower yourself until your elbows are bent at a right angle and push back up.",
        ["Diamond push-up"] = "Place your hands under your chest so that the thumbs and index fingers touch. Lower your chest to your hands with your elbows close to your body and push up.",
        ["Squat"] = "Rest the bar on your upper back and stand with your feet at shoulder width. Sit down until your thighs are at least level with the floor and stand up.",
        ["Front squat"] = "Hold the bar on the front of your shoulders with your elbows high. Squat down with an upright back and stand up without letting the elbows drop.",
        ["Leg press"] = "Sit in the machine with your feet on the platform at shoulder width. Lower it until your knees are bent at a right angle and push it back without locking the knees.",
        ["Bulgarian split squat"] = "Stand in front of a bench and put the top of one foot on it behind you. Lower yourself on the front leg until its thigh is level with the floor and push up.",
        ["Leg extension"] = "Sit with the pad above your ankles. Straighten your knees, pause at the top and lower the weight slowly.",
        ["Romanian deadlift"] = "Stand with the bar in front of your thighs and your knees slightly bent. Push your hips back and lower it along your legs until your hamstrings stretch, then stand up.",
        ["Lying leg curl"] = "Lie face down with the pad just above your heels. Bend your knees to bring it towards your buttocks and lower it slowly.",
        ["Seated leg curl"] = "Sit with the pad behind your ankles and your thighs held down. Bend your knees as far as you can and return slowly.",
        ["Hip thrust"] = "Rest your upper back on a bench with the bar across your hips. Lift your hips until your body is level from the knees to the shoulders, pause and lower them.",
        ["Standing calf raise"] = "Stand with the front of your feet on the edge and your heels hanging. Rise onto your toes as high as you can and lower your heels below the edge.",
        ["Seated calf raise"] = "Sit with the pad on your knees and the front of your feet on the step. Raise your heels as high as you can and lower them slowly.",
        ["Hack squat"] = "Stand in the machine with your back and shoulders against the pads. Lower yourself until your thighs are level with the platform and push up.",
        ["Smith machine squat"] = "Stand under the bar with your feet slightly forward. Turn the bar to unlock it, squat down until your thighs are level with the floor and stand up.",
        ["Goblet squat"] = "Hold one dumbbell upright against your chest with both hands. Squat down between your knees with an upright back and stand up.",
        ["Dumbbell lunge"] = "Hold a dumbbell at each side and take a long step forward. Lower yourself until the back knee almost touches the floor and push back up.",
        ["Stiff-leg deadlift"] = "Stand with almost straight legs and lower the bar by bending at the hips with a flat back. Go as low as your hamstrings allow and stand up.",
        ["Dumbbell Romanian deadlift"] = "Hold the dumbbells in front of your thighs. Push your hips back and lower them along your legs with a flat back, then stand up.",
        ["Good morning"] = "Rest the bar on your upper back and bend your knees slightly. Push your hips back and lean forward with a flat back, then stand up.",
        ["Glute bridge"] = "Lie on your back with bent knees and your feet on the floor. Lift your hips until your body is straight from the knees to the shoulders and lower them.",
        ["Hip abduction machine"] = "Sit with the pads on the outside of your knees. Push your legs apart, pause and bring them back slowly.",
        ["Cable hip abduction"] = "Fasten the low cable to the ankle of the far leg and hold on to the machine. Move the leg out to the side without leaning and return slowly.",
        ["Kettlebell swing"] = "Swing the kettlebell back between your legs with a flat back. Push your hips forward sharply so that it flies up to chest height, and let it swing back.",
        ["Leg press calf raise"] = "Put only the front of your feet on the lower edge of the platform with almost straight legs. Push it with your toes and lower it until your calves stretch.",
        ["Hanging leg raise"] = "Hang from the bar with straight arms. Raise your legs almost straight up to hip height or higher without swinging, and lower them slowly.",
        ["Cable crunch"] = "Kneel facing the high pulley and hold the rope beside your head. Curl your upper body down towards your knees using your abs and return slowly.",
        ["Plank"] = "Rest on your forearms and toes with your body in a straight line. Tighten your abs and buttocks and hold without letting your hips drop.",
        ["Crunch"] = "Lie on your back with bent knees. Lift your head and shoulders by curling your upper body, without pulling on your neck, and lower them slowly.",
        ["Hanging knee raise"] = "Hang from the bar with straight arms. Bring your knees up towards your chest without swinging and lower them slowly.",
        ["Lying leg raise"] = "Lie on your back with your lower back pressed to the floor. Raise your straight legs until they are upright and lower them without touching the floor.",
        ["Russian twist"] = "Sit with bent knees and lean back slightly. Turn your upper body from side to side, touching the floor beside your hips each time.",
        ["Side plank"] = "Lie on your side and rest on one forearm. Lift your hips until your body is in a straight line and hold, then change sides.",
        ["Ab wheel rollout"] = "Kneel and hold the wheel under your shoulders. Roll it forward with tight abs as far as you can without arching your back and pull it back.",
        ["Running"] = "Run at a pace at which you can still say a short sentence. Take short, quick steps and land with your foot under your body.",
        ["Brisk walking"] = "Walk fast enough to breathe harder but still talk. Keep your back upright and swing your arms.",
        ["Treadmill walking"] = "Set a speed of about 5 km/h and walk without holding on to the rails. Add some incline when it becomes easy.",
        ["Cycling"] = "Set the saddle so that your knee stays slightly bent at the lowest point. Pedal lightly and evenly rather than in a heavy gear.",
        ["Exercise bike"] = "Set the seat level with your hips when you stand beside it. Pedal evenly at a resistance that makes you breathe harder.",
        ["Elliptical trainer"] = "Stand upright with your whole foot on the pedals. Push and pull the handles in time with your legs.",
        ["Rowing machine"] = "Push with your legs first, then lean back slightly and pull the handle to your stomach. Return in the opposite order: arms, back, legs.",
        ["Stair climber"] = "Step with your whole foot and keep your back upright. Touch the rails only for balance.",
        ["Jump rope"] = "Jump just high enough for the rope to pass and land softly on the front of your feet. Turn the rope with your wrists.",
        ["Swimming"] = "Swim at an even pace with long strokes and breathe out under the water. Rest at the wall between lengths when you need to.",
        ["Circuit training"] = "Do several exercises one after another, such as squats, push-ups and jumps, without resting between them. Log the whole time.",
        ["Hamstring stretch"] = "Sit with one leg straight and the other bent. Lean forward from the hips towards the straight leg with a long back and hold.",
        ["Quad stretch"] = "Stand on one leg and pull the other heel towards your buttock. Keep your knees together and your hips forward, and hold.",
        ["Hip flexor stretch"] = "Kneel on one knee with the other foot in front of you. Push your hips forward with an upright back until the front of the hip stretches, and hold.",
        ["Calf stretch"] = "Lean on a wall with one leg back. Keep the back knee straight and its heel on the floor until the calf stretches, and hold.",
        ["Glute stretch"] = "Lie on your back and cross one ankle over the other knee. Pull the lower leg towards your chest until the buttock stretches, and hold.",
        ["Butterfly stretch"] = "Sit with the soles of your feet together and your knees out to the sides. Sit tall and let your knees drop towards the floor.",
        ["Chest stretch"] = "Put your forearm on a door frame with the elbow at shoulder height. Turn your body away from it until the chest stretches, and hold.",
        ["Shoulder stretch"] = "Bring one arm across your chest and press it towards you with the other. Keep the shoulder down and hold.",
        ["Triceps stretch"] = "Raise one arm and bend the elbow so that the hand is behind your head. Pull the elbow gently with the other hand and hold.",
        ["Child's pose"] = "Kneel, sit back on your heels and stretch your arms forward on the floor. Let your forehead rest on the floor and breathe calmly.",
        ["Cobra stretch"] = "Lie face down with your hands under your shoulders. Lift your chest by straightening your arms while your hips stay on the floor, and hold.",
        ["Cat-cow"] = "On your hands and knees, round your back up as you breathe out and let it sink as you breathe in. Move slowly for the whole time.",
    };
}

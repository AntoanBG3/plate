# Using Plate

[Plate](../README.md) · [Documentation](../README.md#documentation)

On first sign-in, fill in your profile and goal to get starting targets. If the server has setup chat enabled, you can choose the form instead. Change the language and theme in **Settings → General**. Each account has its own preferences.

## Installing on iPhone

1. Open your Plate site over HTTPS in Safari and sign in.
2. Tap **Share** (under `⋯` next to the address bar on iOS 26), then **Add to Home Screen → Add**.
3. Launch Plate from the home-screen icon. You may need to sign in again because iOS gives the installed app separate storage.

**Settings → Add to Home Screen** has instructions for other browsers. Under **Settings → Sign-in & security**, you can register a passkey for Face ID or Touch ID.

## Start a workout

Open **Train** and pick a starting plan, create a template, or start a freestyle session. Filter exercises by equipment or muscle, or add your own. The next time you open **Today**, you can start the suggested workout or resume the one in progress.

- **Choose a weight.** Each exercise shows your last sets alongside the suggested weight and reps. For example, with three sets of 6–10 reps, Plate suggests adding reps until all three reach 10, then increasing the load. See the [progression rules](../SPEC.md#51-progression-double-progression) for mixed weights and deloads. Tap the exercise's name for its history, your best estimated 1RM and weights for fewer or more reps.
- **Use one arm or both.** For dumbbell, cable and machine exercises, turn on **One arm at a time** in **Exercise settings**, in the exercise's menu. Each set then has reps for left and right, and its own suggestions and history.
- **Warm up.** When a weight is suggested, **Warm-up** adds lighter sets that lead up to it. Swipe away the ones you don't want.
- **Log the set.** Change the suggested numbers if needed and tap the circle. For a timed exercise such as a plank, start the timer and tap to record the elapsed seconds. You can edit a set after logging it.
- **Rest between sets.** The timer shows the next set. For a superset, it starts after the round. Change the default rest time or turn on rating your effort (RPE, or the reps you had left) in **Settings → Training**. The screen flashes when the rest is over. Tap the lock at the top before you put the phone in a pocket, and hold it for a second to unlock.
- **Calculate plates.** Set your bar weight and available plates in **Settings → Training**. Use **Plates** on a barbell exercise to see the loaded bar. You can override the bar weight for a particular exercise.

Finish the workout to see new records. Add a note to a template workout and Plate will show it the next time you use that template. If you only track food, you can hide the workout section on **Today** in **Settings → Training**.

## Log a meal

Open **Food** and tap **+** beside the meal. To log an earlier meal, choose the day first.

| When you have… | Try |
| --- | --- |
| A list of foods | **Type** a description in English or Bulgarian. Check each match, amount, and preparation before saving. |
| A packaged product | **Barcode** scans the code with the camera or reads a photo. Plate looks up unknown codes on Open Food Facts. |
| A nutrition label | **Label** lets you enter values per 100 g or 100 ml. With label reading enabled, you can also supply up to three photos. |
| Several ingredients | **Search** across your foods, shared products, and USDA entries. Filter by category, select several results, and save them together. |
| A regular breakfast | Copy it from another day or save it as a meal. Find saved meals and recipes under **Recent**. |
| A home-cooked dish | Create a recipe with the ingredients and final cooked weight. Plate uses the yield to calculate nutrition per 100 g. |

**Settings → Your foods** lets you add and correct foods without logging a meal. You can correct a barcode you shared for everyone, keep a private copy of another user's product, or report a mistake. Changes leave past food logs intact.

The built-in text parser works without a key. If the host enables [OpenRouter](administration.md#ai-models-label-photos-and-voice-input), the app can also take dictation, estimate portions from a meal photo, and read labels. These inputs go to an external service. Plate stores neither meal photos nor voice recordings. It keeps label photos for 30 days.

## Follow your progress

Log a weigh-in on **Today**. Use **Progress → Measurements** to add, change, or delete a weight or waist measurement for an earlier day. **Settings → Notifications** lets you choose weigh-in reminders and rest alerts for this device. On iPhone, install Plate first.

**Today** shows calories and protein remaining, plus fat, carbohydrate, and fiber targets. Plate estimates maintenance calories from your profile until your logs cover enough days, then updates the estimate weekly. During a cut, check-ins can flag low protein or fast weight loss and offer a two-week break at maintenance.

**Progress** charts trend weight, estimated one-rep max, weekly sets per muscle, calories, and protein. Open **Analysis** for the numbers behind each recommendation and a goal-weight forecast. Choose **Report for a period** to compare specific dates. These calculations run locally on the server. An optional Monday summary uses OpenRouter.

## Data export and offline safety

**Settings → Export all data** downloads a ZIP of CSV files. It includes workouts, measurements, nutrition history, foods, recipes, preferences, feedback, and activity records such as label scans (without photos) and model calls.

If the connection drops during a workout, keep the session open. Plate queues sets and feedback on that device for the signed-in account. It retries on reconnect, on return to the app, and every 15 seconds. If the browser cannot save the queue, Plate warns you to keep the page open. Finishing a workout sends pending sets first.

Opening a new page needs a connection. Food forms use one-time request IDs so a retry after a dropped connection does not log the same meal twice.

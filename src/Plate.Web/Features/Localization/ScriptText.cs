namespace Plate.Web.Features.Localization;

/// <summary>
/// Strings the browser scripts show, passed to them translated in a JSON block in the layout.
/// Scripts look them up with t("..."); a test checks every t("...") in wwwroot/js is listed here.
/// </summary>
public static class ScriptText
{
    public static readonly string[] Keys =
    [
        // site.js
        "{0} kcal and {1} g protein per 100 g, {2} kcal in all",
        "Something went wrong ({0}). Try again.",
        "Couldn't load the page. That change may have been saved. Check before trying again.",
        "{0} kcal · {1} g protein",
        "Couldn't load the page.",
        "Enter {0} or more.",
        "Enter {0} or less.",
        "{0} × a piece of {1} ml",
        "{0} × a pack of {1} ml",
        "{0} × a serving of {1} ml",
        "Check the amount in ml.",
        "OK",
        "Add",
        "Add {0}",
        "Database: {0}",
        "Database",
        "{0} × a piece of {1} g",
        "{0} × a pack of {1} g",
        "{0} × a serving of {1} g",
        "No weight per piece for this food, so check the grams.",
        "The pack size isn't known, so check the grams.",
        "No serving size for this food, so check the grams.",
        "These values are estimated from the recipe, not read from a label.",
        "Counted as weighed after cooking.",
        "Counted as weighed before cooking.",
        "The detailed estimate didn't come back, so these are rough numbers. Check them.",
        // session.js
        "This browser can't save pending changes. Keep this page open until they are sent.",
        "Your sign-in changed. Reload this page before sending pending changes.",
        "This session expired. Sign in again in another tab, then return here to send pending changes.",
        "Your sign-in changed. Sign back into this account in another tab, then return here to send pending changes.",
        "Some older sets on this phone couldn't be sent from this account. They send when the account that logged them signs in.",
        "1 set is saved on this phone and will send when the connection is back.",
        "{0} sets are saved on this phone and will send when the connection is back.",
        "That set was not valid.",
        "Some sets are still waiting to send. Try finishing again when you have signal.",
        "That set's exercise no longer exists.",
        "Rest over",
        "Waiting for signal",
        "Rest",
        "Next: {0}",
        "{0} kg × {1}",
        // motion.js
        "Undo",
        "Set deleted.",
        "Undo didn't go through.",
        "Try again",
        // scanner.js
        "This browser can't open the camera. Type the digits or take a photo instead.",
        "Barcode scanning isn't available here. Type the digits instead.",
        "Camera access was refused. Type the digits or take a photo instead.",
        "Point the camera at the barcode.",
        "Found {0}. Looking it up…",
        "Reading the photo…",
        "No barcode found in that photo. Try again closer, or type the digits.",
        "Couldn't read that photo. Type the digits instead.",
        // progress.js
        "Weigh-in",
        "Trend",
        "Eaten",
        "Target",
        "Maintenance",
        "This week",
        "Last week",
        "{0} kg",
        "{0} kcal",
        "1 set",
        "{0} sets",
        "Aim",
        "Minimum",
        "{0} g",
        // feedback.js
        "This report is waiting to send. Its contents are locked. Keep this page open and press Send to retry.",
        "Report",
        "Food rating",
        "Thanks!",
        "Thanks. What was wrong?",
        "Thanks. This helps it read food better.",
        "Couldn't read that picture. Try a screenshot.",
        "No connection. Remove the screenshot to keep the message on this phone, or try again with signal.",
        // passkey.js
        "Couldn't add the passkey. Try again.",
        "This account is temporarily locked. Try again later.",
        "Too many requests. Try again shortly.",
        "That passkey didn't work. Try again or use your password.",
        "That passkey didn't work. Try again.",
        // label.js
        "Needs a connection",
        "Couldn't read that picture. Try another photo.",
        "Too many photos for now. Try again in a few minutes.",
        "Couldn't read the label. Enter the values by hand.",
    ];

    public static Dictionary<string, string> For(Localizer localizer) =>
        Localizer.IsBulgarian ? Keys.ToDictionary(k => k, k => localizer[k]) : [];
}

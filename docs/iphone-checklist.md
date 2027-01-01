# iPhone checklist

What no browser engine in the tests covers. Run it on an iPhone from the installed app (Add to Home Screen) after a change to the workout screen, food logging, layout or sign-in. Each line is a pass or a fail; note the phone and iOS version for any fail.

## Workout

- [ ] Start a workout, log a set: the screen stays on through a full rest (wake lock).
- [ ] Let a rest timer run out with the phone unlocked and the sound on: it beeps once.
- [ ] Lock the phone mid-rest for a minute, unlock: the timer shows the right time left, and the page is as you left it.
- [ ] Type a weight in a blank row, lock the phone, unlock: the typed value is still there (set drafts).
- [ ] Edit a logged set's weight, tap elsewhere: "Saved" shows; reload the app: the new weight stays.
- [ ] Delete a set by swiping during a rest: the Undo toast sits above the rest timer, and tapping Undo brings the set back. Wait for the toast to go, then tap where Undo was: the rest is not skipped.
- [ ] Airplane mode, log two sets: "2 sets are saved on this phone" shows. Airplane mode off: the banner goes and each set is there once.
- [ ] Finish with sets not logged: the app's own sheet (not a system alert) says how many.

## Food

- [ ] Scan a barcode with the camera; then use "Take a photo instead" on another product.
- [ ] Type a decimal with the Bulgarian keyboard (comma) in a weight or grams field: it saves as the right number and shows with a dot.
- [ ] Swipe a food entry left: blue Move and red Delete show; move it to another meal (scroll position stays put) and tap Undo, then delete it and tap Undo.
- [ ] Airplane mode, open a page not opened before: the offline page shows (the browser tests check this in Chromium only).

## Layout and system

- [ ] Larger Text (Settings › Accessibility › Display & Text Size) at the largest size: Today, Food, a workout and Settings stay readable, nothing overlaps.
- [ ] Safe areas: nothing under the notch or Dynamic Island, and the tab bar clears the home indicator, in portrait.
- [ ] The keyboard never covers the field being typed in (set rows, food text, Settings, the setup chat).
- [ ] Pull past the top and bottom of long pages (rubber band): the top bar and tab bar stay put, no white flash in dark mode.
- [ ] Switch theme in Settings: the change is instant, with no grey crossfade.
- [ ] Settings: change height, then go to another tab at once; come back: the change was saved.

## Passkeys and admin

- [ ] Add a passkey in Settings with Face ID, log out, sign in with it.
- [ ] Tap Admin in Settings: Face ID appears at once and the admin area opens. Close the app, open it again: Admin opens without Face ID.
- [ ] Make an invite over 10 minutes later: Face ID appears first, and the note typed is on the invite. The same for Download as JSONL under Parses: the file downloads after Face ID.
- [ ] With the Cloudflare login expired, tap Admin: the login appears, and after it the unlock page, in the account's language.

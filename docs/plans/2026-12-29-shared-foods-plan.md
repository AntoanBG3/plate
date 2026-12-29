# Correcting shared foods: plan of 2026-12-29

A food typed in by hand with a barcode is shared by default, and after saving nobody can change it in the app: Your foods leaves it out, and the only tools are SQL or typing a private copy. One mistyped label then stays wrong for everyone who scans the product.

Two pull requests, the second stacked on the first. This file goes in with the first and is removed by the last commit of the second.

## Decisions

- **Who may change a shared food:** the account that added it (`AddedByUserId`), and the developer from the admin area. Everyone else reports it, or makes a private copy. Not a wiki: one person's typo or another package size would change the food for everyone without a word.
- **What a change does:** it counts from the next time the food is logged. Entries, saved meals and recipe ingredients keep the name, amount, values and raw or cooked label they have, as for a private food today (SPEC 7, Your foods).
- **The barcode of a shared food can't be changed.** It is how others find it. A wrong barcode means: stop sharing, and enter it again.
- **"Stop sharing", not "Delete", for the account that added it.** Others may have logged it, and their past days must not change.
- **USDA and Reference foods stay out.** Their corrections belong in the seed files (`reference-fixes.csv`), or the next start would undo them.

## 1. The account that added it changes it, and an admin page

### Your foods
- `/settings/foods` also lists shared manual foods this account added (`OwnerUserId` null, `Source` Manual, `AddedByUserId` = this account), with "Shared" in the line under the name. The ? beside the title now says what Shared means, and no longer that they are missing.
- The food's page is the same form, with the barcode shown as text, a line above Save: "This changes it for everyone who logs it.", and "Stop sharing" in place of "Delete food", with the app's confirmation sheet.
- A shared food of another account, or of an unknown creator, answers 404 here, as someone else's private food does.

### Stop sharing
In one transaction:
1. Give every entry and saved meal, of every account, that has no label of its own the one the food's name shows now, when that isn't "none" (see The label, below).
2. The food becomes private: `OwnerUserId` = the account that added it.
3. For all other accounts: `FoodItemId` to null in entries (deleted ones too), saved meals, recipe ingredients and label scans, and their `UsualFood` rows for it are removed. That is what deleting a food already does to them; without it they would keep links to a food they can't see.

When the account already has a private food with that barcode, refuse with "You already have a food with that barcode." and change nothing. After it, a scan by someone else asks Open Food Facts again, and the first to enter the product shares it anew.

### The label (the risk in this change)
Entries and saved meals whose `Status` is null show raw or cooked from the food's current name. `OwnFoodService.KeepLabelsAsync` freezes that before a rename, but through the owner filter: right for a private food, and wrong for a shared one, where other accounts' past days would change. The shared version must ignore both filters and reach every account, and be the only place that does. Don't loosen the private one.

### Admin: `/admin/foods`
- Search by name or barcode over shared foods with `Source` Manual or OpenFoodFacts; nothing is listed until something is searched, except the most recent 20 manual ones. A row: name, brand, barcode, kcal and protein, source, and the day it was last changed when the audit log has it.
- A food's page: the same fields as Your foods, plus the Bulgarian name and the brand; the barcode as text; how many accounts and entries use it (counts only, never who or when: the admin area doesn't browse food logs, SPEC 12); Save; and "Remove from the app" with a confirmation. Removing keeps labels as above and deletes the row, and the foreign keys do the rest.
- For an Open Food Facts food say that `admin refresh-barcode` replaces the values with theirs again.
- Built like the present admin pages, with `_AdminNav`. A rework of the area is planned separately, so no new styling here.

### Audit
Each change to a shared food writes an `AdminAudit` row, by the account that added it too: actions `shared-food-change`, `shared-food-unshare`, `shared-food-remove`; target `#id barcode`; detail the values and names from before that changed, numbers first because the column holds 300 characters. What it was before is what a repair needs. Nothing is written when nothing changed. Add the actions to SPEC 12.

### Check before relying on it
- Startup seeds and `DataFixups` must not undo a change to an Open Food Facts food. If one does, say so in the pull request, and leave those foods out of the form rather than build a way around the seed.
- `FoodShortNames` holds short names made from `SourceName`: after a rename the old one must not be shown.
- `FoodSearchIndex` notices changes by itself; confirm it does for a change of owner.
- Both unique barcode indexes, and what a lost race returns.

### Tests
Each must fail without the change (check once).
- The account that added it changes values and name: another account's next log has the new ones; its past entry, saved meal and recipe keep the old values, name and label. Cover a rename from "… raw" to one without a state and back, entries with and without `Status`, and a deleted entry that is restored with Undo.
- A third account gets 404 for the page, the save and stop sharing; so does a food with an unknown creator.
- Stop sharing: others can't find it by search, scan, Recent or typing; their entries keep their values; their links and usual foods are gone; the account that added it keeps its own. The case with a private food with the same barcode changes nothing.
- The barcode posted by hand to a shared food is ignored or refused, never saved.
- Admin: 404 without the role or the unlock; change, remove and the audit rows with the old values; no row when nothing changed; USDA and Reference foods can't be opened.
- `UserIsolationTests` gets the new routes. One browser test in Your foods at 320 px in Bulgarian, Chromium and WebKit.

SPEC: sections 4, 7 (Your foods) and 12, a new Phase 30 above "Later", and "Changing whether a manual food is shared after it is saved" there narrowed to what is still open (sharing a private one).

## 2. Reporting it, and "Fix it for me only"

- Where a food says "Added by another user" with room for a link (the amount sheet after a scan, and the page of an entry logged from it), add "Something's wrong?" with two choices:
  - **Fix it for me only** opens Your foods' new-food form filled in from the shared food, barcode included (`/settings/foods/new?from={id}`). Saving makes a private food, which this account's scans use first already. This account's `UsualFood` rows for the shared food move to the copy; its Recent rows and past entries stay. Only a food this account can see can be copied. One it already has with that barcode opens instead of the form.
  - **Report it** opens the feedback form with the food attached, like the existing contextual link from a barcode result: id, barcode and values as shown, loaded through the query filters on the server.
- The report's admin page links to `/admin/foods/{id}` when a food is attached and still shared.
- Nothing new is stored for a report beyond the context snapshot. If that needs a new field name in stored JSON, pin it with a literal sample test.

### Tests
The copy is private, has the shared food's values, wins this account's next scan and changes nothing for others; a private food of someone else can't be copied through `from`; an existing own copy opens; the report carries the food and the admin page links to it; a browser test of both choices at 320 px in Bulgarian.

## Both
- No migration is expected. If one turns out to be needed, stop and say why.
- New strings go through the localizer with Bulgarian; the service worker's cache name is bumped if a script or stylesheet changes.
- Per change: all Core tests, the affected Web and browser classes, JS tests for scripts. The pull request's CI is the full gate.
- What's new: one entry after the deploy of the second, for correcting shared foods.

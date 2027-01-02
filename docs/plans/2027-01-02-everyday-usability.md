# Phase 2 of the January backlog

Two pull requests, so the food work can go live without waiting for the workout page. Each step has its own tests and commit. Everything works at 320 and 390 px, in English and Bulgarian, dark and light.

## Food (no migration)

1. **Category from a label photo (#177).** The label model also picks one of the app's categories, or none, in the same call. It fills the form's empty Category; a category the user chose stays. This is the one field the model judges instead of copying, so an unknown answer is ignored and it doesn't count as a misread. Scans stored before this still load.
2. **Breakdown sheets (#162).** Every nutrient row and the calorie line on a Food day open a sheet listing the day's entries, largest first, with each one's share. Foods without a fiber or saturated fat value come last as "no value". The sheet is in the page already, so it opens at once and offline.
3. **Fits what's left (#162).** Today's Food page offers up to four of the account's Recent foods that fit the calories left, by protein while protein is left. Add uses Recent's form and Undo. It gets a switch on the Features page, as #172 planned.
4. **Most protein in Search (#162).** A sort beside the category list, kept in the address like the category. It has to sort all matches, not the first twenty.

## Training (one migration)

5. **Exercise history sheet (#165).** The exercise's name opens the existing exercise sheet with the best e1RM, the heaviest weight, a sparkline and the last eight sessions. Typed values and the rest timer stay as they were.
6. **Effort in the numbers (#164).** Pin the RPE rules in Core first: e1RM from reps plus reps in reserve, and two increments when every set was easy. Then add the RPE or RIR choice (new column with a default, so the previous version still runs on the database) and the load table in the history sheet. Past estimates change for sets rated under 10; compare one exercise's chart before and after on a copy of live data.
7. **Warm-up ramp (#163).** One tap on Warm-up adds the ramp when a working weight is known. The targets are worked out from the same rule on every render, so a reload, a draft and the offline queue see the same rows. Also a switch on the Features page.
8. **Rest flash, pocket lock, template length (#173).** Three small changes in separate commits. The length rule moves to Core and must give today's numbers for the starter plans.

Run the affected tests per step. Leave the full Web and browser suites to CI. The pocket lock and the flash need a check on a real iPhone from the Home Screen.

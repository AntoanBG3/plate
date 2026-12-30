# Admin area rework: plan of 2026-12-29

The area does what it was built for, but it is a copy of the CLI on a phone and it is slow to get into. It should answer "does anything need me?" in one tap and one screen, and let the answer be given there.

Starts after the first pull request of the shared-foods plan is merged, because that one adds `/admin/foods`.

## What is wrong now

Seen at 390 and 1280 px with made-up data.
- **Getting in.** Three gates one after another: the app's own sign-in, Cloudflare's emailed code once a day, and a passkey page. The passkey unlock ends after 30 minutes without a request, after 4 hours in any case, and whenever iOS closes the app, since it is a session cookie. The unlock page is a page of its own with a button to tap before Face ID appears.
- **The menu.** Eleven equal buttons in three rows. They end 285 px down an 844 px screen, on every page, before anything of the page itself. Eval and Labels weigh as much as Reports.
- **The first page.** It counts what happened in seven days. "9 reports" doesn't say whether one waits for an answer; planned and fixed ones are listed under "New reports".
- **Reading it.** Times are in UTC. Values are the code's names (WorkoutLogging, Settings / Problem). Parse runs, errors and context are the CLI's text in a box that scrolls sideways.
- **Doing something.** A status takes: open the report, a picker, scroll, Save, and back to the list to find the next. The form for What's new is open under every report. An error can't be marked as dealt with, so it stays until its period runs out.
- **Missing.** What the AI calls cost (stored, and shown only by the CLI), and use of the app over time (the same).
- **On a computer** it is the phone's page stretched to 930 px.

## 1. Getting in

The passkey is the real lock: it needs the person, on their device. The other gates only have to be there.

- **Unlock from the tap.** The Admin row in Settings asks for the passkey itself, so one tap and Face ID opens the area. When that request fails because Cloudflare's session has ended, it goes to `/admin` as a page, as now. `/admin/unlock` stays for links and for browsers where that isn't possible, and asks by itself where the browser allows it.
- **It lasts longer.** 12 hours from the last admin request and 7 days at most, in a cookie that survives closing the app. It still ends on Lock now, log out, Log out everywhere, a password change and losing the role, all checked on every request as now.
- **What could do harm asks again.** A passkey used in the last 10 minutes is needed to: save or remove the OpenRouter key, make a password reset link, change an account's email, delete an account, make an invite, download regression cases or label photos. The page asks at the tap and goes on with what was asked, without losing what was typed. This is what allows the longer unlock: a phone taken while unlocked can read reports, and can't take over an account or the key.
- **Cloudflare Access.** `/admin` gets an application of its own, with a session of one month. The app's own check of the token stays as it is, and its audience setting changes to the new application's.

Without a passkey on the account nothing changes: the page says to add one.

Decisions for Antoan: the 7 days (1 day and 30 days are the alternatives), and the change at Cloudflare, which needs a restart of the app with the new audience. While it is done the area is closed for a few minutes, never open.

## 2. Five places instead of eleven

| Place | Address | What is in it |
|---|---|---|
| Inbox | `/admin` | everything that needs an answer |
| Food | `/admin/food` | shared foods, parses, label scans |
| People | `/admin/people` | accounts with their invites and reset links |
| AI | `/admin/ai` | models and accuracy, spending, the key, Eval |
| System | `/admin/system` | version, use of the app, errors, What's new, audit, Lock now |

- One row of tabs under the title, the component the Food page already uses (`mode-tabs`), 44 px high, never wrapping at 320 px. A dot on Inbox when something is new.
- Old addresses go on working, as pages inside these or as redirects.
- From 1024 px: the list on the left and what is opened on the right, with its own scrolling. Between 768 and 1024 px one column, as the rest of the app.

## 3. Inbox

One list, newest first, of what waits for an answer: reports with status New, Seen or Needs info; errors that are new or came back; parses that were rated down. Each row has its kind as an icon, the person, when ("2 h ago"), and two lines of what they wrote. Nothing left shows "Nothing needs you." and the day's numbers.

Under the list: Planned, collapsed with its count. Search and filters (kind, area, person, period, answered ones too) sit behind one button, and what is chosen shows as removable chips.

**A report**, top to bottom: the message, the screenshot, then the answer: a reply box and three buttons, "Planned", "Fixed", "Won't do", with the other statuses in a menu. Tapping one saves the reply with it and goes to the next in the Inbox, with Undo in the toast. A reply is visible to the reporter at once, so with a reply typed the toast's Undo delays the save instead of taking it back. "Add to What's new" appears after Fixed. Parse run, error and device details are collapsed below, as labelled rows rather than preformatted text; the raw text can be copied for a bug report.

**An error** has "Dealt with". It leaves the Inbox, and comes back when the same error is seen again in a later version.

## 4. The other pages

- **Food:** the search over shared foods from the shared-foods plan first; under it parses (corrected or rated down by default) and label scans. A parse shows what was typed, and per item what was suggested beside what was saved, with the changed values marked.
- **People:** a row per account with its name, when it was last here (day only) and what is open (invite, reset link). Its page has the email, passkeys, how it came, the reset link, and Delete at the bottom. Invites are made from a button on the same page, and open ones are listed above the accounts. No food, weights or workouts, as now.
- **AI:** this month's spending against last month's, by task and by model; then a row per task with its model, effort and correction rate. The key and Eval have pages of their own.
- **System:** the running version and since when; people active, meals and workouts logged per week, from the anonymous daily totals; errors; What's new; audit, grouped by day.

## 5. Looks and words

The components the rest of the app is built from, and nothing made for the admin area that they already do. Times in the account's own zone, "2 h ago" with the full time on a tap. Areas, kinds and statuses in words. Numbers with units. Red only for what deletes. The area stays English only. Light and dark, 320, 390, 768 and 1280 px.

## Work, in order

Each is a pull request that can be merged by itself.
1. Done (#131). **Getting in** (section 1): the unlock's length and cookie, unlocking from Settings, asking again. SPEC 12 and README. The change at Cloudflare is Antoan's to approve and is done with this one.
2. Done (#135). **Tabs, addresses and layout** (2 and 5) with today's pages moved into them, and the two-column view. Built with one difference: "2 h ago" is in the lists and the full time on the page a row opens, instead of on a tap, since a tap on a row opens it.
3. Done (#136). **Inbox and report** (3). Needs a migration: when an error was dealt with and in which version. Built with one difference: a reply is saved at once and kept from the reporter for 10 seconds, instead of delaying the save, so closing the app right after an answer doesn't lose it.
4. Done. **Food, People, AI and System** (4), two pages at a time. Food and People (#137) are built with two differences: Food keeps the picker of step 2 for its three lists, since parses and labels have filters of their own, and "last here" is the last day somebody logged, asked or reported something, since nothing records a visit. AI and System are built with two more: people, meals and workouts per week are counted from the log, since the daily totals have no people and no workouts, and a week is seven days that end today, so the newest is as long as the others.

The CLI keeps doing everything it does. `feedback digest` gets the state of an error, so that both say the same.

## Tests

- **Access, first and in full:** without the role 404; without a valid token 404; locked goes to the unlock page; each limit (12 hours, 7 days) at its edge; the unlock ends on Lock now, log out everywhere, a password change and a revoked role; every action in the list above is refused without a recent passkey, tested by a list of routes that fails when an admin POST is added without deciding which kind it is; another account's passkey never unlocks.
- Statuses, reply with Undo, next in line, an error dealt with that comes back only in a later version, the old addresses.
- Browser tests at 320 and 1280 px, Chromium and WebKit: tap Admin in Settings and arrive unlocked; answer two reports in a row; nothing scrolls sideways.
- On the iPhone after the first deploy: the Home Screen app keeps the unlock after being closed, and coming back from Cloudflare's login works.

## Done when

On an iPhone, from the app closed: two taps and Face ID to the Inbox; a report answered in two more; and a day with nothing to do says so on the first screen.

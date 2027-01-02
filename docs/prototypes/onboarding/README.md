# Onboarding prototype (#183)

This is a standalone interaction design, not an implementation of the production
onboarding controller. It uses Plate's dark/light design tokens and an illustrative
sample profile. No authentication, account data, API calls or database changes are
involved.

## Run locally

From the repository root:

```sh
python3 -m http.server 8000 --directory docs/prototypes/onboarding
```

Open http://localhost:8000. No install or build is needed. The controls outside the
phone preview select the scenario, language, theme, and whether chat is available.

## Proposed flows

- First sign-in: choose **Log food** or **Start a workout**. Food offers optional
  target setup through a form or chat; workout goes straight to the first set
  without requiring nutrition setup. Skip is available.
- Setup: keep data in a draft while answering or editing. End the chat before
  presenting a separate review with explicit Save and Edit details.
- Settings replay: show the saved profile and allow review/edit or form/chat.
  Cancel leaves the saved profile unchanged.
- Complete: return to the action that brought the user into setup. The sample
  meal and workout interactions illustrate the destination, not actual logging.

## Refinement handoff

The prototype intentionally has no dependency on the running app. Treat it as a
reference for the user experience, not a source of production business logic.

- Review `SPEC.md` §6.4 and the existing `OnboardingController`,
  `OnboardingService`, `Views/Onboarding/Index.cshtml`, `_SetupForm.cshtml` and
  `wwwroot/js/onboarding.js`. Reuse their validation, localization, draft
  persistence, session/return URL and existing Save/skip handling.
- Decide how the first-action selection maps to current routes. Settings replay
  should return to Settings, not force a new activity.
- Use the existing components and source design tokens, not the copy in this
  prototype. Make the review editable and independent of later chat messages.
- The prototype's target values are illustrative; production must use the
  existing core calculation and server validation. The chat is deterministic
  sample input, not a replacement for the existing assistant. Keep the
  OpenRouter disclosure and the no-AI form.
- Preserve localization conventions, accessible labels, 44 px tap targets,
  focus/scroll behavior, reduced motion and error recovery. Use the existing
  English/Bulgarian catalogue.
- Avoid schema/persistence changes unless a separately justified requirement
  emerges. No new persistent fields are necessary for the first pass.

## Acceptance checks

| Scenario | Expected behavior |
| --- | --- |
| New user chooses food | Setup optional; form and chat end on the same standalone review |
| New user chooses workout | Can log a first set without nutrition setup |
| Skip setup | Reach the selected destination without saved settings |
| Edit from review | Draft is retained, preview refreshed; saved settings unchanged |
| Save from review | Apply once and return to the intended destination |
| Settings replay | Existing values prefilled; Cancel leaves prior values unchanged |
| Chat unavailable or fails | Form remains available and retains already collected answers |
| EN/BG, light/dark, 320/390 px | No clipping; controls remain reachable; transitions don't jump |

The core flows were exercised in Chrome (form and Save, replay edit and Cancel,
workout bypass, chat-to-review, AI-off fallback and retained draft, Bulgarian
light theme). The source passes Node syntax checking. Actual mobile WebKit,
production routes, server validation, E2E tests, and exact nutrition outputs
remain to be verified during implementation. The full application suite is not
needed to run this static prototype; CI on the PR is the gate for repository changes.

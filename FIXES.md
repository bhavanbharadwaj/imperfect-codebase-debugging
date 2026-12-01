# Mock 1: issues found and fixed

Service: `remind` (reminders API plus a background delivery worker).
Each entry: what was wrong, the fix, severity, and the signal that reveals it in an unfamiliar codebase.

Severity is judged on four questions: who is affected, how often, would we notice, and is it reversible?

## Fixed

| # | Issue | Area | Severity |
| --- | --- | --- | --- |
| A | `GET /reminders/{id}` returned other users' reminders | Security / identity | High |
| E | One failing send broke the whole delivery tick, and retried forever | Delivery | High |
| F | Overlapping ticks delivered the same reminder twice | Delivery / concurrency | High |
| I | Cancel during a send said "cancelled" but the message still went out | Concurrency | Medium-High |
| B | Invalid recipient email gave 500 | Validation | Medium |
| C | Bad `page` / `pageSize` gave 500 | Validation | Medium |
| G | `GetDue` read the dictionary without the lock | Concurrency | Medium |
| H | Recurring reminders drifted later on every delivery | Delivery | Medium |
| D | `Snooze` accepted a time in the past | Validation | Medium-Low |

### A. Get leaked other users' reminders
- **Before:** `Get(id)` never received the caller's id. The endpoint read `X-User-Id` and discarded it (`out _`). Anyone who had a GUID could read someone else's recipient and message.
- **Fix:** `Get(userId, id)` returns `NotFound` when the reminder belongs to someone else, like `Cancel` and `Snooze`. It is a 404, not a 403, so the response does not reveal that the id exists.
- **Signal:** four endpoints use `userId` and one does not. Look for discarded identity values.

### E. One failing send blocked every other reminder
- **Before:** `SendAsync` could throw out of `ProcessDueAsync`, so the reminders after it were skipped for that tick. The failing one stayed `Pending` and was retried every tick forever. `MaxAttempts` and `Failed` were defined but never used.
- **Fix:** each reminder has its own `try/catch`. Failures are logged with the reminder id and attempt count. At `MaxAttempts` the status becomes `Failed`.
- **Signal:** in a loop that does I/O per item, ask what happens when item 3 of 10 throws. Settings and states that nothing uses mean a feature was never finished.

### F. Overlapping ticks sent a reminder twice
- **Before:** the timer fires every `TickSeconds` even if the previous tick is still running. The status only became `Sent` after the slow send, so a second tick saw the same reminder as `Pending`.
- **Fix:** a non-blocking `SemaphoreSlim`. A tick that finds another running logs a warning and skips. Skipping loses nothing, because the next tick picks up what is still due.
- **Signal:** `System.Threading.Timer` with an `async` callback. Ask what happens when a run takes longer than the interval, and when the work is marked done.

### I. Cancel racing with a send
- **Before:** `Cancel` and the worker each read the status and then wrote it as separate steps. A cancel during a send returned 200, then the worker overwrote `Cancelled` with `Sent`.
- **Fix:**
  - A repository method `TryTransition(id, from, to)` checks and changes the status in one lock.
  - The worker claims `Pending -> Sending` before the send.
  - `Cancel` uses `Pending -> Cancelled`, and returns 409 if the claim already happened.
  - A failed attempt with retries left, or a shutdown, returns the reminder to `Pending`.
- **New value:** `ReminderStatus.Sending` was added at the end of the enum, so existing values are unchanged.
- **Signal:** read-then-write on shared state (`if (status == X) status = Y`). Also ask when work is marked "in progress".

### B. Invalid email gave 500
- **Before:** `new MailAddress(x) == null` can never be true. A constructor throws `FormatException` for bad input.
- **Fix:** `MailAddress.TryCreate`. Bad input returns 400.
- **Signal:** a check that cannot fail. Parsing calls that throw on user input.

### C. Bad paging gave 500
- **Before:** `List` threw `ArgumentException`, and nothing caught it.
- **Fix:** `List` returns `Result.Invalid`, which the existing `ToHttp` maps to 400. Chosen over a global handler, which would also turn real programmer bugs into 400s.
- **Signal:** a `throw` that user input can reach.

### G. `GetDue` had no lock
- **Before:** every other repository method locked, but `GetDue` enumerated the dictionary without it. A concurrent `Add` throws "Collection was modified" and fails the whole tick.
- **Fix:** wrapped in the lock.
- **Signal:** in a class with a lock, check each method. The odd one out is the bug.

### H. Recurrence drift
- **Before:** `NextOccurrence` ignored `scheduledUtc` and added the step to the delivery time. A daily 09:00 reminder delivered at 09:00:40 moved to 09:00:40, then 09:01:20, and so on.
- **Fix:** step from the scheduled time, and keep stepping until the result is in the future. After downtime, missed slots are skipped, not replayed.
- **Signal:** an unused parameter. Ask whether a schedule is derived from the plan or from the last actual event.

### D. Snooze accepted the past
- **Before:** `Create` rejected a past due date, `Snooze` assigned `Until` unchecked, which made the reminder due immediately.
- **Fix:** `Until` must be in the future, otherwise 400.
- **Signal:** two operations that write the same field should apply the same rules.

## Not fixed (known, deliberate)

- **Snooze race:** `Snooze` still checks the status and writes `DueAtUtc` as separate steps. A snooze that lands as the worker claims the reminder changes a due time that is no longer used. The reminder is sent either way, so impact is low.
- **Daylight saving:** a daily step is 24 hours in UTC. "9:00 local" shifts across a clock change. Fixing it needs a stored time zone, which is a feature.
- **No retry backoff:** retries happen on consecutive ticks.
- **A recurring reminder that fails permanently stops recurring.** This is a product decision.
- **Identity:** `X-User-Id` is a header the client controls. It is a stand-in for authentication, so anyone can claim to be any user. Real authentication is outside this exercise.
- **Missed recurrences are skipped, not replayed.** Also a product decision.

## Tests

Added regression tests for E, F, H and I (`DeliveryFailureTests`, `DeliveryOverlapTests`, `RecurrenceCalculatorTests`, `CancelDuringSendTests`). Each was run against the old code first and failed, then passed after the fix. Fixes A, B, C, D and G do not have their own tests yet.

Run: `dotnet test Remind.Tests`

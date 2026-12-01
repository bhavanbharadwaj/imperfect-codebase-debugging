# Mock 1: what was wrong and what I fixed

This is a small reminders service. Users create reminders through an API. A background worker sends them when they are due.

To rate how serious a bug is, I asked four questions:
1. Who is affected?
2. How often does it happen?
3. Would we notice?
4. Can it be undone?

## Summary

| # | Problem | Severity |
| --- | --- | --- |
| A | Any user could read another user's reminder | High |
| E | One failed send blocked all other reminders | High |
| F | The same reminder could be sent twice | High |
| I | Cancel said "done", but the reminder was still sent | Medium-High |
| B | A bad email address caused a 500 error | Medium |
| C | A bad page number caused a 500 error | Medium |
| G | One method read the data without a lock | Medium |
| H | Repeating reminders slowly drifted later | Medium |
| D | Snooze accepted a time in the past | Medium-Low |

## The fixes

### A. Any user could read another user's reminder
- **Problem:** The "get one reminder" endpoint did not check who was asking. Anyone with a reminder id could read it.
- **Fix:** It now checks the owner. If the reminder belongs to someone else, it returns 404, the same as "not found".
- **How to spot it:** Four endpoints used the user id and one did not. Look for the odd one out.

### E. One failed send blocked all other reminders
- **Problem:** If the provider rejected one reminder, the error stopped the whole run. The other due reminders were skipped. The failed one was retried forever.
- **Fix:** Each reminder is handled on its own. After 3 failed attempts it is marked `Failed`. The settings for this already existed, but nothing used them.
- **How to spot it:** In any loop that calls something outside, ask what happens if one item fails.

### F. The same reminder could be sent twice
- **Problem:** The timer starts a new run every 30 seconds, even if the last run is still going. Two runs could pick up the same reminder.
- **Fix:** Only one run at a time. If a run is already going, the new one skips. The next run will pick up anything still due.
- **How to spot it:** A timer that calls async code. Ask what happens if one run takes longer than the interval.

### I. Cancel said "done", but the reminder was still sent
- **Problem:** Cancel and the worker both checked the status first and changed it later. If a cancel arrived while a send was in progress, the API said "cancelled", but the message went out anyway.
- **Fix:**
  - The check and the change now happen together, in one lock.
  - The worker marks a reminder `Sending` before it sends.
  - Cancel is now refused with 409 once sending has started.
  - If a send fails or the app shuts down, the reminder goes back to `Pending`.
- **Note:** I added a new status, `Sending`, at the end of the list. Old values are unchanged.
- **How to spot it:** Code like "if status is X, set it to Y" on data that two threads can touch.

### B. A bad email address caused a 500 error
- **Problem:** The code checked `new MailAddress(x) == null`. That check can never be true. A bad email throws an error instead.
- **Fix:** Use `MailAddress.TryCreate`. A bad email now returns 400.
- **How to spot it:** A check that can never fail.

### C. A bad page number caused a 500 error
- **Problem:** The list method threw an exception for a bad `page` or `pageSize`. Nothing caught it, so the user got a 500.
- **Fix:** It now returns a validation result, which becomes a 400. A bad request from a user is not a server error.
- **How to spot it:** A `throw` that user input can reach.

### G. One method read the data without a lock
- **Problem:** Every method in the repository used a lock except `GetDue`. If another request added a reminder at the same time, `GetDue` could crash.
- **Fix:** `GetDue` now uses the lock too.
- **How to spot it:** In a class that uses a lock, check that every method uses it.

### H. Repeating reminders slowly drifted later
- **Problem:** The next time was worked out from when the reminder was actually sent, not from when it was due. A 9:00 reminder sent at 9:00:40 became 9:00:40 tomorrow, and kept moving later.
- **Fix:** The next time is worked out from the due time. If the service was down, it skips the missed days. It does not send them all at once.
- **How to spot it:** A parameter that is passed in but never used.

### D. Snooze accepted a time in the past
- **Problem:** Create rejects a past time, but Snooze did not. A past time made the reminder due right away.
- **Fix:** Snooze now returns 400 if the new time is not in the future.
- **How to spot it:** Two actions that change the same field should follow the same rules.

## Not fixed, on purpose

- **Identity:** The `X-User-Id` header is set by the caller, so anyone can pretend to be any user. The README calls it a stand-in for real login.
- **Snooze race:** Snooze can still collide with the worker, but the reminder is sent either way, so the impact is small.
- **Daylight saving:** A daily reminder repeats every 24 hours in UTC, so the local time can shift by an hour when the clocks change.
- **No retry delay:** Retries happen on the next run, 30 seconds later.
- **Product choices:**
  - A repeating reminder that fails for good stops repeating.
  - Missed repeats are skipped, not replayed.

## Tests

I wrote tests for E, F, H and I. Each one failed on the old code and passes on the new code. A, B, C, D and G do not have tests yet.

To run them: `dotnet test Remind.Tests`

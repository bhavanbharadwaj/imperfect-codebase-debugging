# remind — service walkthrough

`remind` is a small backend service for scheduling and delivering reminders.
Users create a reminder with a recipient, a message and a due time. A background
worker delivers reminders when they become due. Reminders can optionally repeat
daily or weekly.

This is the walkthrough your interviewer would give you. Read it, run it, then
start exploring the code.

## What it does

| Method | Route | Purpose |
| --- | --- | --- |
| POST | `/reminders` | Create a reminder |
| GET | `/reminders?page=&pageSize=` | List the caller's reminders, ordered by due time |
| GET | `/reminders/{id}` | Fetch one reminder |
| DELETE | `/reminders/{id}` | Cancel a pending reminder |
| POST | `/reminders/{id}/snooze` | Move a pending reminder to a later time |
| GET | `/health` | Liveness |

Callers identify themselves with the `X-User-Id` header (a stand-in for real authentication).

Request body for create:

```json
{ "message": "Stand-up", "recipient": "ana@example.com", "dueAt": "2030-01-01T09:00:00Z", "recurrence": "None" }
```

`recurrence` is one of `None`, `Daily`, `Weekly` (sent as a string or number).

## How it is put together

```
Remind/
  Program.cs / Startup.cs        composition root
  Http/ReminderEndpoints.cs      minimal API endpoints
  Services/ReminderService.cs    create / list / get / cancel / snooze
  Services/ReminderValidator.cs  input rules
  Services/DeliveryProcessor.cs  finds due reminders and delivers them
  Services/RecurrenceCalculator.cs
  Workers/DeliveryWorker.cs      timer that triggers the processor
  Infrastructure/                clock, in-memory repository, simulated sender
  Domain/ Contracts/             entities, DTOs, result type
Remind.Tests/                    xUnit tests
```

## Run

```bash
dotnet build
dotnet test Remind.Tests
dotnet run --project Remind        # http://localhost:5081
```

```bash
curl -X POST localhost:5081/reminders \
  -H "X-User-Id: ana" -H "Content-Type: application/json" \
  -d '{"message":"Stand-up","recipient":"ana@example.com","dueAt":"2030-01-01T09:00:00Z"}'
```

Settings live in `Remind/appsettings.json` (`Delivery:TickSeconds`, `Delivery:MaxAttempts`,
`Delivery:MaxTransientRetries`, `Delivery:RetryBaseDelayMilliseconds`, `Delivery:RetryJitter`,
`Sender:DelayMilliseconds`, `Sender:FailureRate`, `Storage:Path`).

## Product notes

- Reminders belong to the user who created them.
- Delivery happens in the background; users do not wait for it.
- Operators rely on the logs when something goes wrong.

All 12 tests pass when you start. That does not mean the service is correct.

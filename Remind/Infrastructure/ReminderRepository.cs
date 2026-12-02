using Remind.Domain;

namespace Remind.Infrastructure;

public interface IReminderRepository
{
    void Add(Reminder reminder);
    Reminder? Find(Guid id);
    IReadOnlyList<Reminder> ListForUser(string userId);
    IReadOnlyList<Reminder> GetDue(DateTime utcNow);
    void Update(Reminder reminder);
    bool TryTransition(Guid id, ReminderStatus from, ReminderStatus to);
}

public class InMemoryReminderRepository : IReminderRepository
{
    private readonly Dictionary<Guid, Reminder> _items = new();

    // Called inside the lock after every change, so a subclass can save the state.
    protected virtual void OnChanged(IReadOnlyCollection<Reminder> all)
    {
    }

    // Lets a subclass load saved state before the repository is used. Does not call OnChanged.
    protected void Seed(IEnumerable<Reminder> reminders)
    {
        lock (_items)
        {
            foreach (var reminder in reminders)
            {
                _items[reminder.Id] = reminder;
            }
        }
    }

    public void Add(Reminder reminder)
    {
        lock (_items)
        {
            _items[reminder.Id] = reminder;
            OnChanged(_items.Values);
        }
    }

    public Reminder? Find(Guid id)
    {
        lock (_items)
        {
            return _items.TryGetValue(id, out var reminder) ? reminder : null;
        }
    }

    public IReadOnlyList<Reminder> ListForUser(string userId)
    {
        lock (_items)
        {
            return _items.Values.Where(r => r.UserId == userId).ToList();
        }
    }

    public IReadOnlyList<Reminder> GetDue(DateTime utcNow)
    {
        lock (_items)
        {
            return _items.Values
                .Where(r => r.Status == ReminderStatus.Pending && r.DueAtUtc <= utcNow)
                .OrderBy(r => r.DueAtUtc)
                .ToList();
        }
    }

    public void Update(Reminder reminder)
    {
        lock (_items)
        {
            _items[reminder.Id] = reminder;
            OnChanged(_items.Values);
        }
    }

    // Check and change in one lock. A separate read then write lets two threads both pass the check
    // (for example Cancel and the delivery worker), and the later write wins.
    public bool TryTransition(Guid id, ReminderStatus from, ReminderStatus to)
    {
        lock (_items)
        {
            if (!_items.TryGetValue(id, out var reminder) || reminder.Status != from)
            {
                return false;
            }

            reminder.Status = to;
            OnChanged(_items.Values);
            return true;
        }
    }
}

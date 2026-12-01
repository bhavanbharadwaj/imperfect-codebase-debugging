using Remind.Contracts;
using Remind.Infrastructure;
using System.Net.Mail;

namespace Remind.Services;

public sealed class ReminderValidator
{
    public const int MaxMessageLength = 500;

    private readonly IClock _clock;

    public ReminderValidator(IClock clock)
    {
        _clock = clock;
    }

    public string? ValidateCreate(CreateReminderRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Message))
        {
            return "Message is required.";
        }

        if (request.Message.Length > MaxMessageLength)
        {
            return $"Message must be at most {MaxMessageLength} characters.";
        }
        
        if (string.IsNullOrWhiteSpace(request.Recipient) || !MailAddress.TryCreate(request.Recipient, out _))
        {
            return "Recipient is required and must be a valid email address.";
        }

        if (request.DueAt.UtcDateTime <= _clock.UtcNow)
        {
            return "DueAt must be in the future.";
        }

        if (!Enum.IsDefined(request.Recurrence))
        {
            return "Unknown recurrence.";
        }

        return null;
    }
}

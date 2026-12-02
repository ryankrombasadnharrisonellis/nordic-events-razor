using System.Security.Cryptography;
using System.Text;
using NordicEvents.Web.Data;

namespace NordicEvents.Web.Services;

public static class AttendeeHub
{
    public const string Cookie = "nordic_attendee_hub";
    public static string NewCode() => Convert.ToHexString(RandomNumberGenerator.GetBytes(18));
    public static string? Hash(string? code) =>
        code is { Length: 36 } && code.All(char.IsAsciiHexDigit)
            ? Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(code.ToUpperInvariant())))
            : null;

    public static IQueryable<Attendee> Eligible(AppDb db) =>
        db.Attendees.Where(a => a.Status == RegistrationStatus.Registered || a.Status == RegistrationStatus.CheckedIn);
}

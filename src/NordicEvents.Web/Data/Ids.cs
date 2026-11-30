using System.Security.Cryptography;

namespace NordicEvents.Web.Data;

// Ids in the shared schema are made by the application, not the database (Prisma's cuid()).
// Same shape: "c" + time + counter + random, lower-case base 36, 25 characters, sortable by creation time.
public static class Ids
{
    private const string Digits = "0123456789abcdefghijklmnopqrstuvwxyz";
    private static int _counter = RandomNumberGenerator.GetInt32(0, 1_679_616);

    public static string New()
    {
        var time = Base36(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), 8);
        var count = Base36(Interlocked.Increment(ref _counter) % 1_679_616, 4); // 36^4
        var random = new char[12];
        for (var i = 0; i < random.Length; i++) random[i] = Digits[RandomNumberGenerator.GetInt32(36)];
        return $"c{time}{count}{new string(random)}";
    }

    private static string Base36(long value, int width)
    {
        var chars = new char[width];
        for (var i = width - 1; i >= 0; i--) { chars[i] = Digits[(int)(value % 36)]; value /= 36; }
        return new string(chars);
    }
}

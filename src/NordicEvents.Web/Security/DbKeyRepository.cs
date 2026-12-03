using System.Xml.Linq;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Npgsql;

namespace NordicEvents.Web.Security;

// Keeps the sign-in / form keys in the database so a redeploy doesn't log everyone out or break forms that were
// already open (the login page answered "400" after each deploy). Own schema, so the shared Prisma pushes never see it.
// If the database can't be reached (tests, a brief outage) the keys are kept in memory for this run, as before.
public sealed class DbKeyRepository(string connectionString) : IXmlRepository
{
    private readonly List<XElement> memory = [];
    private const string Setup = """
        CREATE SCHEMA IF NOT EXISTS data_protection;
        CREATE TABLE IF NOT EXISTS data_protection."Key" (
            name text PRIMARY KEY,
            xml text NOT NULL,
            "createdAt" timestamp(3) NOT NULL DEFAULT now()
        );
        """;
    private bool ready;

    private NpgsqlConnection Open()
    {
        var conn = new NpgsqlConnection(connectionString);
        conn.Open();
        if (!ready)
        {
            using var cmd = new NpgsqlCommand(Setup, conn);
            cmd.ExecuteNonQuery();
            ready = true;
        }
        return conn;
    }

    public IReadOnlyCollection<XElement> GetAllElements()
    {
        try { return Load(); }
        catch (NpgsqlException ex) { Warn(ex); lock (memory) return memory.ToList(); }
    }

    public void StoreElement(XElement element, string friendlyName)
    {
        try { Save(element, friendlyName); }
        catch (NpgsqlException ex) { Warn(ex); lock (memory) memory.Add(element); }
    }

    private static void Warn(Exception ex) => Console.Error.WriteLine($"warn: sign-in keys kept in memory only - database not reachable ({ex.Message})");

    private List<XElement> Load()
    {
        using var conn = Open();
        using var cmd = new NpgsqlCommand("""SELECT xml FROM data_protection."Key" ORDER BY "createdAt" """, conn);
        using var r = cmd.ExecuteReader();
        var list = new List<XElement>();
        while (r.Read()) list.Add(XElement.Parse(r.GetString(0)));
        return list;
    }

    private void Save(XElement element, string friendlyName)
    {
        using var conn = Open();
        using var cmd = new NpgsqlCommand("""INSERT INTO data_protection."Key" (name, xml) VALUES (@n, @x) ON CONFLICT (name) DO UPDATE SET xml = EXCLUDED.xml""", conn);
        cmd.Parameters.AddWithValue("n", string.IsNullOrEmpty(friendlyName) ? Guid.NewGuid().ToString() : friendlyName);
        cmd.Parameters.AddWithValue("x", element.ToString(SaveOptions.DisableFormatting));
        cmd.ExecuteNonQuery();
    }
}

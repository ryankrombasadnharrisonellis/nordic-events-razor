using System.Security.Claims;
using Microsoft.Extensions.Configuration;
using NordicEvents.Web.Data;
using NordicEvents.Web.Security;
using Xunit;

namespace NordicEvents.Tests;

// "View as" an example account: who may switch, and to whom
public class ExampleAccountTests
{
    private static ClaimsPrincipal As(Role role, string? switchedFrom = null)
    {
        var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, "u1"), new(ClaimTypes.Name, "Someone"), new(ClaimTypes.Role, role.ToString()) };
        if (switchedFrom is not null) claims.Add(new(ExampleAccounts.SwitchedFromClaim, switchedFrom));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, "test"));
    }
    private static IConfiguration Config(string? value = null) =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["NORDIC_EVENTS_EXAMPLE_ACCOUNTS"] = value }).Build();

    [Fact] public void OnlyAdminsOrSwitchedSessionsMaySwitch()
    {
        Assert.True(ExampleAccounts.MaySwitch(As(Role.Admin), Config()));
        Assert.False(ExampleAccounts.MaySwitch(As(Role.EventManager), Config()));
        Assert.False(ExampleAccounts.MaySwitch(As(Role.Staff), Config()));
        Assert.True(ExampleAccounts.MaySwitch(As(Role.Staff, switchedFrom: "admin1"), Config()));
        Assert.False(ExampleAccounts.MaySwitch(As(Role.Admin), Config("off")));
    }

    [Fact] public void OnlyActiveDemoAccountsAreExamples()
    {
        Assert.True(ExampleAccounts.IsExample(new User { Email = "tom@nordic.demo", Active = true }));
        Assert.False(ExampleAccounts.IsExample(new User { Email = "tom@nordic.demo", Active = false }));
        Assert.False(ExampleAccounts.IsExample(new User { Email = "someone@nordicgroup.eu", Active = true }));
    }
}

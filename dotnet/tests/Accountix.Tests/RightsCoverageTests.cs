using System.Reflection;
using Accountix.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace Accountix.Tests;

/// <summary>
/// Every action of a module controller names the right it needs, or says it
/// is open to any member of the module. A page added later cannot slip
/// through unguarded (same job as the Python app's test_rights_enforced).
/// </summary>
public class RightsCoverageTests
{
    [Fact]
    public void Every_module_action_declares_a_right_or_any_member()
    {
        // The controllers live in the module assemblies: the host's own has none of them, and a test
        // that looked only there passed whatever a module left open.
        var controllers = BigCompanySweepTests.AllModules.Append(typeof(Accountix.SuperAdmin.SuperAdminModule).Assembly)
            .SelectMany(a => a.GetTypes())
            .Where(t => typeof(ControllerBase).IsAssignableFrom(t) && !t.IsAbstract).ToList();
        var inModules = controllers.Where(t => t.GetCustomAttribute<ModuleAttribute>() is not null).ToList();
        Assert.True(inModules.Count > 30, $"Only {inModules.Count} module controllers found.");
        var missing = inModules
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Where(m => m.GetCustomAttribute<NonActionAttribute>() is null)
                .Where(m => !m.IsSpecialName)
                .Where(m => !m.IsDefined(typeof(RightAttribute)) && !m.IsDefined(typeof(AnyRightAttribute)) && !m.IsDefined(typeof(AnyMemberAttribute))
                            && !m.IsDefined(typeof(CompanyAdminAttribute)) && !t.IsDefined(typeof(CompanyAdminAttribute)))
                .Select(m => $"{t.Name}.{m.Name}"))
            .ToList();
        Assert.True(missing.Count == 0, "No [Right] or [AnyMember] on: " + string.Join(", ", missing));
    }

    /// <summary>A controller behind no gate at all is open to the whole internet: the ones meant to be are named here.</summary>
    [Fact]
    public void Only_the_named_controllers_have_no_gate()
    {
        string[] open = ["AuthController", "LoginController", "LegacyAuthController"];
        var ungated = BigCompanySweepTests.AllModules.Append(typeof(Accountix.SuperAdmin.SuperAdminModule).Assembly)
            .SelectMany(a => a.GetTypes())
            .Where(t => typeof(ControllerBase).IsAssignableFrom(t) && !t.IsAbstract)
            .Where(t => !t.GetCustomAttributes(true).OfType<Microsoft.AspNetCore.Mvc.Filters.IAsyncAuthorizationFilter>().Any())
            .Select(t => t.Name).Except(open).Order().ToList();
        Assert.True(ungated.Count == 0, "No gate on: " + string.Join(", ", ungated));
    }
}

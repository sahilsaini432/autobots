using Autobots.Data.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Autobots.Data.Tests;

public sealed class IdentityModelTests
{
    [Fact]
    public void Identity_passkey_data_is_owned_in_non_web_hosts()
    {
        using var services = new ServiceCollection()
            .AddIdentityStoreOptions()
            .BuildServiceProvider();
        var options = new DbContextOptionsBuilder<AutobotsDbContext>()
            .UseApplicationServiceProvider(services)
            .UseNpgsql("Host=localhost;Database=autobots")
            .Options;

        using var db = new AutobotsDbContext(options);

        Assert.True(db.Model.FindEntityType(typeof(IdentityPasskeyData))?.IsOwned());
    }
}

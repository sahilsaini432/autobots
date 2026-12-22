using Autobots.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Autobots.Data.Persistence;

/// <summary>Stores a value as <c>jsonb</c> using Newtonsoft.Json.</summary>
public static class JsonColumn
{
    public static PropertyBuilder<T> HasJsonColumn<T>(this PropertyBuilder<T> property) where T : class?
    {
        property.HasColumnType("jsonb")
            .HasConversion(
                value => Json.Serialize(value),
                text => Deserialize<T>(text))
            .Metadata.SetValueComparer(new ValueComparer<T>(
                (a, b) => Json.Serialize(a) == Json.Serialize(b),
                value => Json.Serialize(value).GetHashCode(StringComparison.Ordinal),
                value => Deserialize<T>(Json.Serialize(value))));
        return property;
    }

    private static T Deserialize<T>(string text) where T : class?
        => Json.Deserialize<T>(text) ?? throw new InvalidOperationException("A jsonb column held null.");
}

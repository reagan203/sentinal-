using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Sentinel.Infrastructure.Persistence.Configurations;

internal static class ConfigurationHelpers
{
    /// <summary>Stores an enum as text and adds a CHECK constraint listing the allowed values.</summary>
    public static void EnumAsText<TEntity, TEnum>(this EntityTypeBuilder<TEntity> builder, string table, string column, bool nullable = false)
        where TEntity : class
        where TEnum : struct, Enum
    {
        var values = string.Join(", ", Enum.GetNames<TEnum>().Select(n => $"'{n}'"));
        var check = nullable ? $"\"{column}\" IS NULL OR \"{column}\" IN ({values})" : $"\"{column}\" IN ({values})";
        builder.ToTable(table, t => t.HasCheckConstraint($"CK_{table}_{column}", check));
    }

    public static PropertyBuilder<string> Jsonb(this PropertyBuilder<string> property) =>
        property.HasColumnType("jsonb").IsRequired();

    public static PropertyBuilder<Guid> UuidKey(this PropertyBuilder<Guid> property) =>
        property.HasDefaultValueSql("gen_random_uuid()");
}

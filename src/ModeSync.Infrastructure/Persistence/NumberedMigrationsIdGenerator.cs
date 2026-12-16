using System.Globalization;
using System.Reflection;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace ModeSync.Infrastructure.Persistence;

/// <summary>
/// Міграції нумеруються по порядку: <c>0001_Initial</c>, <c>0002_JobRuns</c>…
/// <c>dotnet ef migrations add AdminAuditLog</c> сам дає наступний номер.
/// Нулі попереду потрібні, бо EF упорядковує міграції порівнянням рядків (інакше 10 стало б перед 2).
/// </summary>
internal sealed class NumberedMigrationsIdGenerator : IMigrationsIdGenerator
{
    private const int Digits = 4;

    public string GenerateId(string name)
    {
        // Міграції лежать у цій самій збірці.
        var next = typeof(NumberedMigrationsIdGenerator).Assembly.GetTypes()
            .Select(t => t.GetCustomAttribute<MigrationAttribute>()?.Id)
            .Where(id => id is not null && IsValidId(id))
            .Select(id => int.Parse(id![..Digits], CultureInfo.InvariantCulture))
            .DefaultIfEmpty(0)
            .Max() + 1;
        return $"{next.ToString($"D{Digits}", CultureInfo.InvariantCulture)}_{name}";
    }

    public string GetName(string id) => id[(Digits + 1)..];

    public bool IsValidId(string value) =>
        value.Length > Digits + 1 && value[Digits] == '_' && value[..Digits].All(char.IsAsciiDigit);
}

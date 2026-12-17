namespace ModeSync.Application;

/// <summary>Збирає ZIP з даними користувача в межах його прав. Реалізація — в API, де правила видимості модулів.</summary>
public interface IDataExportBuilder
{
    Task<byte[]> BuildAsync(Guid userId, bool csv, CancellationToken ct);
}

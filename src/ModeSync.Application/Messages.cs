namespace ModeSync.Application;

/// <summary>
/// Тексти для користувача: <c>Messages.resx</c> (українська, мова за замовчуванням) і <c>Messages.en.resx</c>.
/// Використання: <c>IStringLocalizer&lt;Messages&gt;</c>. Тест перевіряє, що кожен ключ є в обох мовах.
/// </summary>
public sealed class Messages
{
    public const string Ukrainian = "uk";

    public const string English = "en";

    public static readonly string[] Languages = [Ukrainian, English];
}

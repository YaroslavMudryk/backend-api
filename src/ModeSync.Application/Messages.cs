using System.Globalization;
using System.Resources;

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

    private static readonly ResourceManager Resources = new(typeof(Messages).FullName!, typeof(Messages).Assembly);

    /// <summary>Текст мовою користувача поза запитом (фонові задачі, листи).</summary>
    public static string Text(string key, string? language, params object[] args)
    {
        var culture = CultureInfo.GetCultureInfo(language == English ? English : Ukrainian);
        var text = Resources.GetString(key, culture) ?? key;
        return args.Length == 0 ? text : string.Format(culture, text, args);
    }
}

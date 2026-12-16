namespace ModeSync.Domain.Locations;

public enum LocationTemplate
{
    Empty,
    Apartment,
    House,
    CountryHouse,
    Office,
}

/// <summary>Кімнати, які створюються разом з новою локацією, мовою користувача.</summary>
public static class LocationTemplates
{
    private static readonly Dictionary<LocationTemplate, (string Uk, string En)[]> Rooms = new()
    {
        [LocationTemplate.Empty] = [],
        [LocationTemplate.Apartment] =
        [
            ("Кухня", "Kitchen"), ("Вітальня", "Living room"), ("Спальня", "Bedroom"),
            ("Ванна", "Bathroom"), ("Балкон", "Balcony"), ("Коридор", "Hallway"),
        ],
        [LocationTemplate.House] =
        [
            ("Кухня", "Kitchen"), ("Вітальня", "Living room"), ("Спальня", "Bedroom"), ("Ванна", "Bathroom"),
            ("Коридор", "Hallway"), ("Подвір'я", "Yard"), ("Гараж", "Garage"),
        ],
        [LocationTemplate.CountryHouse] =
        [
            ("Кухня", "Kitchen"), ("Кімната", "Room"), ("Веранда", "Porch"), ("Подвір'я", "Yard"), ("Город", "Garden"),
        ],
        [LocationTemplate.Office] =
        [
            ("Робоча зона", "Workspace"), ("Кухня", "Kitchen"), ("Переговорна", "Meeting room"), ("Санвузол", "Restroom"),
        ],
    };

    public static IReadOnlyList<string> RoomNames(LocationTemplate template, string language) =>
        Rooms[template].Select(r => language == "en" ? r.En : r.Uk).ToList();

    /// <summary>Група «Всюди», що охоплює всі кімнати, зокрема майбутні.</summary>
    public static string EverywhereGroupName(string language) => language == "en" ? "Everywhere" : "Всюди";
}

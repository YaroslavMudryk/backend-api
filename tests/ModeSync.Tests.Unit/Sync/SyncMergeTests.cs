using System.Text.Json.Nodes;
using ModeSync.Domain.Sync;

namespace ModeSync.Tests.Unit.Sync;

/// <summary>Правила злиття з розділу 11 як таблиця: тип поля × чи змінював сервер × значення.</summary>
public sealed class SyncMergeTests
{
    public static TheoryData<SyncFieldKind, bool, string?, string?, SyncDecision> Rules => new()
    {
        // Сервер не чіпав поле — застосовуємо зміну клієнта, хай який тип.
        { SyncFieldKind.Text, false, "\"Новий опис\"", "\"Старий\"", SyncDecision.Apply },
        { SyncFieldKind.Money, false, "250.00", "200.00", SyncDecision.Apply },
        // Обоє змінили однаково — нічого робити.
        { SyncFieldKind.Text, true, "\"Те саме\"", "\"Те саме\"", SyncDecision.Keep },
        { SyncFieldKind.Money, true, "250.00", "250.00", SyncDecision.Keep },
        // Обоє змінили по-різному.
        { SyncFieldKind.Setting, true, "\"2026-12-20\"", "\"2026-12-19\"", SyncDecision.Apply },
        { SyncFieldKind.Order, true, "\"a0V\"", "\"a0M\"", SyncDecision.Apply },
        { SyncFieldKind.Text, true, "\"Мій опис\"", "\"Опис Олі\"", SyncDecision.Conflict },
        { SyncFieldKind.Money, true, "250.00", "300.00", SyncDecision.Conflict },
        { SyncFieldKind.Quantity, true, "2", "3", SyncDecision.Conflict },
        { SyncFieldKind.Completion, true, "\"DONE\"", "\"TODO\"", SyncDecision.Apply },
        { SyncFieldKind.Completion, true, "true", "false", SyncDecision.Apply },
        { SyncFieldKind.Completion, true, "\"TODO\"", "\"DONE\"", SyncDecision.Keep },
        { SyncFieldKind.Text, true, null, "\"Опис\"", SyncDecision.Conflict },
    };

    [Theory]
    [MemberData(nameof(Rules))]
    public void Field_merge_follows_section_11(SyncFieldKind kind, bool serverChanged, string? client, string? server, SyncDecision expected) =>
        Assert.Equal(expected, SyncMerge.Decide(kind, serverChanged, client is null ? null : JsonNode.Parse(client), server is null ? null : JsonNode.Parse(server)));
}

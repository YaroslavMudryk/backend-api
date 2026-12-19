using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ModeSync.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _0045_WeatherOwnFormat : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // Знімки погоди зберігали сиру відповідь Open-Meteo; тепер — формат ModeSync. Це лише резервний кеш: наступний запит заповнить його знову.
        migrationBuilder.Sql("DELETE FROM weather_snapshots;");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("DELETE FROM weather_snapshots;");
    }
}

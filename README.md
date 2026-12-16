# backend-api

API ModeSync: ASP.NET Core (.NET 11), PostgreSQL + EF Core, Redis, Quartz.NET.

## Що потрібно

- .NET SDK 11.0.100 або новіший 11.0.x (версію закріплено в `global.json`).
- Docker Desktop (для PostgreSQL, Redis і інтеграційних тестів).

## Структура

| Шлях | Що там |
| :--- | :--- |
| `src/ModeSync.Domain` | сутності й доменні правила, без залежностей |
| `src/ModeSync.Application` | сценарії використання, інтерфейси сервісів |
| `src/ModeSync.Infrastructure` | EF Core, Redis, зовнішні інтеграції |
| `src/ModeSync.Jobs` | фонові задачі Quartz |
| `src/ModeSync.Api` | HTTP API, точка входу |
| `tests/ModeSync.Tests.Unit` | unit-тести й архітектурний тест шарів |
| `tests/ModeSync.Tests.Integration` | інтеграційні тести API |

Дозволені посилання між шарами: `Api → Jobs → Infrastructure → Application → Domain`. Архітектурний тест (`ArchitectureTests`) падає, якщо проєкт посилається на щось поза цим ланцюжком.

## Запуск локально

1. Створи локальні налаштування з прикладу (файл ігнорується git):

   ```powershell
   Copy-Item src/ModeSync.Api/appsettings.Development.example.json src/ModeSync.Api/appsettings.Development.json
   ```

2. Збери й запусти тести:

   ```powershell
   dotnet build ModeSync.slnx
   dotnet test --solution ModeSync.slnx
   ```

3. Запусти API:

   ```powershell
   dotnet run --project src/ModeSync.Api
   ```

   API слухає `http://localhost:5025`.

## Домовленості

- Коміти за [Conventional Commits](https://www.conventionalcommits.org/): `feat:`, `fix:`, `chore:`, `docs:`, `test:`, `refactor:`. Один коміт на задачу плану, в описі — її ID, наприклад `feat(0.3): base entity and EF Core`.
- Гілки: `feature/<етап>-<задача>`, наприклад `feature/0-3`.
- Попередження компілятора й аналізаторів у Release — помилки (`Directory.Build.props`).
- Версії NuGet-пакетів задаються лише в `Directory.Packages.props`.

## Кінці рядків

У всіх репозиторіях ModeSync файли зберігаються з кінцями рядків CRLF. Це закріплено в `.gitattributes` і `.editorconfig`.

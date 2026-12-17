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
| `openapi.json` | контракт API (генерується тестом) |
| `check.ps1`, `check.sh` | повна локальна перевірка |

Фічі API живуть у `src/ModeSync.Api/<Фіча>` (ендпоінти + сервіс, що працює з `ModeSyncDbContext` напряму), сутності — у `src/ModeSync.Domain/<Модуль>`.

Дозволені посилання між шарами: `Api → Jobs → Infrastructure → Application → Domain`. Архітектурний тест (`ArchitectureTests`) падає, якщо проєкт посилається на щось поза цим ланцюжком.

## Запуск у Docker (усе разом)

```powershell
./dev.ps1 up
```

Піднімає PostgreSQL, Redis, Seq і API (`docker compose up -d --build --wait`). Без файлу `.env` працюють локальні значення за замовчуванням; щоб змінити порти, паролі чи ключі інтеграцій, скопіюй `.env.example` у `.env` (ігнорується git).

| Сервіс | Адреса |
| :--- | :--- |
| API, Swagger | http://localhost:5025/swagger |
| Seq (логи) | http://localhost:5341 |
| PostgreSQL | `localhost:5432`, БД / користувач / пароль `modesync` |
| Redis | `localhost:6379` |

Інші команди: `./dev.ps1 down`, `./dev.ps1 logs` (логи API), `./dev.ps1 reset-db` (видаляє том PostgreSQL і створює порожню БД). На Linux те саме робить `./dev.sh`.

**Dev-сервер** використовує той самий `docker-compose.yml` з власним `.env`: `ASPNETCORE_ENVIRONMENT=Staging`, свої паролі, `SEQ_NO_AUTH=false` і `SEQ_ADMIN_PASSWORD`.

## Запуск API з IDE

1. Створи локальні налаштування з прикладу (файл ігнорується git):

   ```powershell
   Copy-Item src/ModeSync.Api/appsettings.Development.example.json src/ModeSync.Api/appsettings.Development.json
   ```

2. Підніми лише залежності: `docker compose up -d --wait postgres redis seq`.

3. Збери, протестуй і запусти:

   ```powershell
   dotnet build ModeSync.slnx
   dotnet test --solution ModeSync.slnx
   dotnet run --project src/ModeSync.Api
   ```

   API слухає `http://localhost:5025`, Swagger — `http://localhost:5025/swagger`.

## База даних і міграції

- Усі сутності успадковують `Entity` (`src/ModeSync.Domain/Entity.cs`): `id` (UUID v7), `version`, `created_at`, `updated_at`, `updated_by`, `deleted_at`. Поля заповнює `EntityStampInterceptor`; `Remove()` робить м'яке видалення, а `version` — токен конкурентності.
- Сутності локації реалізують `ILocationScoped`: глобальний фільтр `location` пропускає лише локації поточного користувача (`CurrentUser.LocationIds`). Фільтр `soft_delete` ховає видалені записи. Обхід — `IgnoreQueryFilters([ModeSyncDbContext.LocationFilter])`, лише в адмінських і фонових задачах.
- Назви в БД — snake_case, час — `timestamptz` (`DateTimeOffset`), гроші — `numeric(18,2)` плюс поле валюти.
- API застосовує міграції при старті.
- **Міграції нумеруються по порядку:** `0001_Initial`, `0002_JobRuns`, `0003_AdminAuditLog`… Номер дає сам `dotnet ef migrations add <Назва>` (`NumberedMigrationsIdGenerator`), вручну його писати не треба. Чотири цифри з нулями попереду потрібні, бо EF упорядковує міграції порівнянням рядків. Архітектурний тест перевіряє, що номери йдуть підряд без пропусків.

Інструмент `dotnet-ef` закріплено в `dotnet-tools.json`, перед першим використанням виконай `dotnet tool restore`.

```powershell
# нова міграція
dotnet ef migrations add <Назва> --project src/ModeSync.Infrastructure --startup-project src/ModeSync.Api --output-dir Persistence/Migrations
# застосувати до локальної БД
dotnet ef database update --project src/ModeSync.Infrastructure --startup-project src/ModeSync.Api
# відкотити до попередньої міграції (наприклад 0002_JobRuns)
dotnet ef database update <ПопередняМіграція> --project src/ModeSync.Infrastructure --startup-project src/ModeSync.Api
```

## Фонові задачі

Quartz.NET з AdoJobStore у PostgreSQL (схема `quartz`, таблиці створюють наші міграції) у кластерному режимі: кожен інстанс API — вузол, одна задача ніколи не виконується на двох вузлах одночасно.

- Нова задача успадковує `TrackedJob` (`src/ModeSync.Jobs`) і реалізує `RunAsync(JobRunContext run, CancellationToken)`. Архітектурний тест не пропустить задачу без `TrackedJob`.
- Через `run` задача пише журнал кроків (`Info` / `Warn` / `Error`), лічильники елементів, метрики (`Metric`) і резюме (`Summary`). Кожен рядок журналу також іде в загальні логи з `job_run_id`.
- `JobRunListener` створює запис `job_runs` перед стартом і закриває після. Статус: виняток або таймаут → `Failed`; попередження чи елементи з помилками → `SucceededWithWarnings`; інакше `Succeeded`. Пропущений через misfire запуск записується як `Skipped`.
- Таймаут задачі — властивість `Timeout` (за замовчуванням 5 хв). `JobRunWatchdogJob` щохвилини позначає `Abandoned` запуски, що лишились `Running` після дедлайну.
- `JobRetentionJob` щодня о 03:30 UTC створює денні партиції наперед, рахує `job_daily_stats`, видаляє успішні запуски старші за 14 днів, усі старші за 90 днів, статистику старшу за рік.
- Розклад реєструється в `ModeSync.Jobs.DependencyInjection` (cron, misfire — «пропустити»).

## Ліміти запитів

Ліміти з таблиці розділу 13 `modesync.md` задаються в секції `RateLimits` файлу `appsettings.json` і змінюються без зміни коду. Лічильники (token bucket) живуть у Redis, тож ліміт спільний для всіх інстансів API. Ключ — користувач, для анонімних запитів і політик з `"ByIp": true` — IP.

- `global` і `writes` діють на всі запити (крім `/health`); решта політик вмикаються на ендпоінті: `.RequireRateLimiting("comments")`.
- Перевищення — `429` з `Retry-After` і Problem Details (`error_code: rate_limited`).
- Якщо Redis недоступний, ліміти тимчасово не діють, а в лог іде попередження.
- Міграції при старті виконуються під `pg_advisory_lock`, тож кілька інстансів, що стартують разом, не заважають одне одному.

## Запуск у локальній мережі

Як відкрити API з телефона чи іншого ПК і запустити разом з вебом і мобільним — `docs/local-run.md` у теці проєкту. Коротко: `dotnet run --project src/ModeSync.Api --launch-profile lan` слухає `0.0.0.0:5025`. Лише в Development API дозволяє CORS з будь-якого origin, а з `DevSignIn:Enabled` (`DEV_SIGN_IN=true` у `.env`) — вхід за email без Google (`POST /dev/sign-in`).

## Перевірка перед комітом

```powershell
./check.ps1   # або ./check.sh
```

Одна команда робить усе, що запускає CI (GitHub Actions, `.github/workflows/ci.yml`, на кожен PR і push у `main`): restore, Release-збірку (попередження = помилки), unit- та інтеграційні тести (потрібен запущений Docker) і збірку Docker-образу API. Будь-яка помилка дає ненульовий код виходу. Триває близько хвилини.

Серед тестів:
- **міграції актуальні:** якщо модель змінено без `dotnet ef migrations add`, тест падає;
- **`openapi.json` відповідає коду:** контракт API для веб- і мобільного клієнтів лежить у корені репозиторію. Якщо API змінилось, тест перезаписує файл і падає. Переглянь diff, закоміть `openapi.json` і запусти перевірку ще раз.

Щоб перевірка запускалась перед кожним `git push`: `git config core.hooksPath .githooks` (пропустити разово: `git push --no-verify`).

## Вхід і токени

- `POST /auth/google` з `id_token` від Google Sign-In: сервер перевіряє підпис, `iss`, `aud` (один з `Auth:Google:ClientIds`), `exp` і `email_verified`, знаходить користувача за Google-акаунтом, інакше за email, інакше створює. Відповідь: `access_token` (JWT, 15 хв, з `sub`, `system_role`, `session_id`, `lang`), `refresh_token` (60 днів), `expires_in`.
- `POST /auth/refresh` з `refresh_token` повертає нову пару, а старий токен стає недійсним. Якщо використаний токен пред'явлено ще раз, сесія відкликається повністю і в журнал безпеки пишеться `SESSION_REVOKED`. Тож клієнт має оновлювати токен з одного місця (а не з кожної вкладки окремо).
- `POST /auth/logout` завершує поточну сесію. `GET /me/identities` і `DELETE /me/identities/{id}` показують і відв'язують способи входу (останній відв'язати не можна).
- **Сесії («Мої пристрої»):** кожен вхід — окрема сесія. Мобільний застосунок передає в `POST /auth/google` об'єкт `device` (`client`, `kind`, `brand`, `model`, `os_name`, `os_version`), веб визначається за User-Agent і Client Hints (`Sec-CH-UA-Platform`, `Sec-CH-UA-Platform-Version`; лише з ними видно Windows 11). На кожному запиті з токеном сервер перевіряє, що сесія жива, і раз на хвилину оновлює `last_active_at`, тож вихід з пристрою діє одразу. `GET /me/sessions`, `PATCH /me/sessions/{id}` (`custom_name` до 40 символів, порожнє значення повертає автоматичну назву), `DELETE /me/sessions/{id}`, `POST /me/sessions/revoke-others`.
- У БД лежить лише SHA-256 хеш refresh-токена.
- **Ручна перевірка входу:** у Development сторінка `http://localhost:5025/dev/sign-in` входить через Google (кнопка Google Identity Services) і викликає основні ендпоінти; з `?recover=ТОКЕН` вона проходить відновлення доступу. Для цього в OAuth-клієнта в Google Cloud Console має бути origin `http://localhost:5025`, а його Client ID — у `GOOGLE_CLIENT_ID` (`.env`) або `Auth:Google:ClientIds:0`. Колекція Postman — `postman/ModeSync.postman_collection.json`: id_token копіюється з тієї ж сторінки, токени зберігаються в змінні колекції самі.
- **Профіль і налаштування:** `GET /me` і `PATCH /me` (змінюються лише передані поля, невалідний запит дає `422` з помилками за полями й нічого не змінює). Мова береться з профілю на кожному запиті, тож зміна діє одразу, без нового токена. `POST /me/settings/reset` з `{"groups": ["APPEARANCE"]}` (`NOTIFICATIONS`, `APPEARANCE`, `FORMATS`, `HOME`, `ALL`) повертає стандартні значення лише цих груп; мова, часовий пояс і ім'я не скидаються.
- **Журнал безпеки:** `GET /me/security-events?limit=&cursor=` — найновіші зверху, `next_cursor` веде на наступну сторінку. Дії адміна видно як `actor = ADMIN` без його id. Вхід з пристрою (застосунок + назва + ОС) чи міста, яких в акаунті ще не було, пишеться як `SIGN_IN_NEW_DEVICE`. Записи старші за 180 днів видаляє `AccountCleanupJob`.
- **Безпека акаунта (адмін):** `POST /admin/users/{id}/block` (`reason`, `until?`) одразу завершує всі сесії; вхід і refresh далі повертають `403 account_blocked` з `reason` і `blocked_until`. Блок з датою знімає `UnblockAccountsJob` (кожні 5 хв), а після дати він не діє й раніше. Також `unblock`, `sessions/revoke-all`, `DELETE sessions/{sessionId}`, `DELETE identities/{identityId}`, `settings/reset` і `recovery-links` (токен показується один раз, 24 год, одне використання; `DELETE /admin/recovery-links/{id}` відкликає). Користувач відновлює доступ через `POST /auth/recover` з `token` і `id_token` нового Google-акаунта: той прив'язується, старі сесії завершуються. Кожна дія вимагає `reason` (тіло запиту, і для `DELETE` теж) і пишеться в журнал дій адміна та журнал безпеки користувача.
- **Локації й кімнати:** `POST /locations` з `template` (`APARTMENT`, `HOUSE`, `COUNTRY_HOUSE`, `OFFICE`, `EMPTY`) за один запит створює локацію, власника, кімнати мовою користувача й групу «Всюди». Роль перевіряє `LocationAccess.RequireAsync`: чужа локація дає `404`, замала роль — `403 location_role_required`. Кожен запит з токеном знає локації користувача (`CurrentUser.LocationIds`), і фільтр `location` пропускає лише їхні дані. Порядок, закріплення, приглушення й колір — особисті (`PATCH /locations/{id}/my-settings`, `PUT /locations/order`). Поточна локація й кімната — `POST /context/switch`.
- **Учасники й запрошення:** ролі `OWNER` > `EDITOR` > `MEMBER` > `VIEWER` (у БД — рядки, тож сортувати за роллю треба в пам'яті). Запросити можна знайдену людину (`GET /users/search`: `@username` за префіксом лише серед тих, хто дозволив, або точний email; пошта частково прихована), посиланням для наявних акаунтів або зовнішнім посиланням з реєстрацією (`/join/{token}`, токен 128 біт, у БД лише хеш). Через запрошення видається щонайбільше `EDITOR` і не вище за свою роль. Власник не може вийти, доки не передасть права (`POST /locations/{id}/transfer-ownership`). Запити від людей, що ще не в локації (мої запрошення, приєднання), ідуть повз фільтр локацій через `IgnoreQueryFilters([LocationFilter])`.
- **Псевдо учасників:** `MemberAlias` належить автору й ніколи не віддається іншим (усі запити фільтрують за `owner_user_id`). У списку учасників поле `alias` поруч із `display_name`: псевдо локації перекриває загальне (`location_id = null`). Унікальність з `NULLS NOT DISTINCT`, тож загальне псевдо теж одне.
- **Справи:** повторювана справа — один запис. Після відмітки `due_at` переходить на наступну дату розкладу, статус стає `DONE`, а `TaskRecurrenceJob` (кожні 5 хв) знову відкриває її о `reopens_at` — опівночі дня повтору в часовому поясі локації (`locations.time_zone`). Розклади (`Recurrence`) рахуються в локальних датах, усі типи зводяться до підмножини RRULE (`FREQ`, `INTERVAL`, `BYDAY`, `BYMONTHDAY`, `UNTIL`). Відмітку можна скасувати, поки справа не відкрилася знову: попередній термін лежить у `task_activities.details`. Коди переліків у query-параметрах приймаються в будь-якому регістрі (`due=overdue`, `type=ONE_OFF`).
- **Відповідальні й барабан:** `PATCH /tasks/{id}/assign` задає нікого / вибраних / усіх (від `MEMBER`), правило `ANY` / `EACH` і порядок `FIXED` / `ROTATE` / `RANDOM`. Для `EACH` з «усіма учасниками» рядки `task_assignees` створюються при відмітці й лише зберігають виконання. Барабан (`Assignment.Pick`, `RandomNumberGenerator`) обирає до анімації; вага = 11 − скільки разів людина виконувала справу за останні 10, а той, хто випав минулого разу, двічі поспіль не випадає. Новий повтор повторюваної справи сервер крутить сам (`spun_by = null`, одразу `CONFIRMED`).
- **Демо-дані:** у `Development` з `Seed:Enabled` (у `docker compose` — `SEED_DEMO_DATA=true` за замовчуванням) API при старті додає дані з макетів: Квартира, Дача, Батьки, Офіс, 6 людей, 20+ справ. Власник «Я» — `SEED_OWNER_EMAIL` або `BOOTSTRAP_ADMIN_EMAIL`, тож після входу через Google з цією поштою дані одразу твої. Повторний старт нічого не дублює; `./dev.ps1 reset-db` стирає БД і перезапускає API, яке заповнює все заново. Поза `Development` сідер не запускається.
- **Графіки світла (alerts.energy):** токен — `ALERTS_ENERGY_TOKEN` у `.env` (`Integrations:AlertsEnergy:Token`); без нього пошук відповідає `503 power_provider_unavailable`, а задачі нічого не запитують. Кожен запит рахується в `integration_usage` до відправлення (атомарний `INSERT … ON CONFLICT … WHERE requests < ліміт`), тож 250 на добу не перевищують ні помилки, ні повтори; 50 з них лишаються на налаштування локацій (пошук і перше завантаження черг). `PowerChangeCheckJob` за київським часом перевіряє `last-updated` (18–23 кожні 10 хв, 06–18 і 23–01 кожні 30, уночі раз на 1,5 год ≈ 62 запити), і лише при зміні завантажує `/atu/{katottg}/shutdowns` для територій з локаціями; `PowerScheduleSyncJob` (кожні 5 хв) дозавантажує відкладені, `PowerStateTickJob` щохвилини перемикає `locations.current_power_state`. Після `429` інтеграція на паузі до `resets_at` чи `Retry-After`. Зміна графіка пишеться в `power_schedule_changes` з похвилинним diff лише при новому `content_hash`. Пошук населених пунктів і знайдені території кешуються в БД назавжди. Поруч з графіком клієнт показує підпис з `attribution`.
- **Кастомні джерела світла:** `POST /power-sources` — сторінка громади (`CUSTOM_PAGE`: URL і CSS-селектори рядка / черги / інтервалів або `format: JSON` з `json_path`), адаптер у коді (`CUSTOM_ADAPTER`: реалізація `IPowerScheduleProvider`, зареєстрована в DI) чи ручний графік (`MANUAL_SCHEDULE`: інтервали вводять через `POST /locations/{id}/power-schedule`). `POST /power-sources/{id}/test` показує, що парсер знайшов, нічого не зберігаючи. Сторінки завантажуються лише з публічних адрес (`PublicOnlyConnect`: localhost, приватні мережі й метадані хмари заблоковано, зокрема після переспрямувань), до 2 МБ. `CustomPowerSourceSyncJob` (кожні 5 хв, не частіше `sync_interval_minutes` ≥ 10) оновлює кожне джерело окремо: збій одного — помилка в журналі запуску, після трьох поспіль джерело `FAILING`; там же попередження, якщо графік активного джерела не змінювався 3 дні. Ручний стан світла: `PATCH /locations/{id}/state` з `until` (обов'язково, якщо є графік) — до того часу графік стан не перемикає.
- **Повітряні тривоги (alerts.in.ua):** токен — `ALERTS_IN_UA_TOKEN` (`Integrations:AlertsInUa:Token`), лише на сервері. `locations.region_id` — UID регіону alerts.in.ua (`GET /alerts/regions` — області). `AirAlertSyncJob` запускається щохвилини й робить 6 запитів `active_air_raid_alerts.json` з паузою 10 с і `If-Modified-Since`; ліміт 10 запитів на хвилину рахується в `integration_usage` (у джерела жорсткий — 12). Стан локацій (`current_alert_state`) оновлюється одразу, а події для сповіщень (`air_alert_events`) проходять `AirAlertRules.Step`: тривога — один раз, відбій — лише після тривоги й коли протримався 60 с (миготіння об'єднується). Новий регіон і запуск після простою приймають поточний стан мовчки. 3 помилки поспіль — інтеграція `DEGRADED`, 10 — `FAILING`; `GET /alerts/status` каже, чи дані застаріли (понад 60 с без успіху).
- **Курси й погода:** `FxRatesSyncJob` кожні 15 хв тягне НБУ, ПриватБанк (готівка й картка) і Монобанк у `exchange_rates`; джерела незалежні (збій одного — попередження, решта зберігаються), Монобанк — не частіше разу на 5 хв (`integrations.min_interval_seconds`). `GET /rates`, `/rates/history`, `/rates/convert` (джерело й сторона — з `PATCH /me` або параметрів). Погода — `GET /locations/{id}/weather`: Open-Meteo на запит, кеш у Redis 30 хв за координатами, округленими до 0,05°; останній знімок у `weather_snapshots` віддається з `stale: true`, коли джерело недоступне.
- **Облік інтеграцій:** кожен запит до зовнішнього джерела проходить `IntegrationMeter`: лічильники запитів, помилок і `429` у вікнах `integration_usage` (хвилина, година, доба), статус у `integrations` (3 помилки поспіль — `DEGRADED`, 10 — `FAILING`, успіх — `OK`), `min_interval_seconds`. Погіршення статусу пише `integration_incidents` для адмінів не частіше разу на 30 хв на інтеграцію (доставку push і email додасть модуль сповіщень). Адмінка: `GET /admin/integrations` (використання поточного вікна), `GET /admin/integrations/incidents`, `PATCH /admin/integrations/{key}` `{enabled}` — вимкнена (`DISABLED`) інтеграція не робить запитів.
- **Головний екран:** `GET /home?mode=active|all` збирає екран «Сьогодні» одним запитом: `safety` (P0: тривога чи аварійні відключення у відстежуваних локаціях; приглушені не дають банера), картка активної локації зі світлом зараз і наступною зміною, `now` (P1: відключення чи справа з часом протягом години), `my_tasks` і `unavailable_now` (P2: без світла справи з `requires_power`, під час тривоги — ті, що не дозволені), `other_locations` (P3), у режимі `all` — `locations` (активна → P0/P1 → закріплені → решта), `attention` (P4–P5, поки порожньо), погода з кешу, курси обраних валют за джерелом користувача, графік світла на завтра. Кожен елемент має `location_id`, `priority_class`, `reason`, `sort_key`; `badge` — кількість елементів P0–P2.
- **Події в реальному часі (SSE):** кожна збережена зміна справи, локації, зони чи учасника пишеться в `entity_changes` (глобальний `seq`, змінені поля) тією ж транзакцією (`ChangeJournalInterceptor`) і йде в Redis-канал `loc:{id}:events`. `GET /stream` (токен у `Authorization` або `?access_token=`) віддає події лише з локацій користувача; справи з обмеженою видимістю перевіряються в БД перед доставкою. `Last-Event-ID` дотягує пропущене за 5 хв, давніше — подія `resync`. До 5 з'єднань на користувача (слоти в Redis), heartbeat кожні 15 с; відкликана сесія чи блокування закривають потік на наступному heartbeat.
- **Офлайн-синхронізація:** `POST /sync/ops` приймає пакет операцій (`op_id`, `entity_type`, `entity_id`, `action` CREATE/UPDATE/DELETE/COMPLETE, `base_version`, змінені `fields`); повтор `op_id` повертає збережений результат (`sync_ops`). Що змінилось на сервері після `base_version`, береться з `entity_changes`: різні поля зливаються, налаштування — остання зміна перемагає, текст і гроші (`SyncMerge`) — у `sync_conflicts`, як і редагування видаленого й видалення зміненого. `GET /sync/changes?since=` віддає журнал за курсором `seq` (створення несе всі поля), `resync_required` — коли курсор старший за журнал (90 днів). `GET /sync/conflicts`, `POST /sync/conflicts/{id}/resolve`. Ліміт — 500 операцій на 5 с. `SyncCleanupJob` чистить журнал і закриває конфлікти після 30 днів. Поки синхронізуються справи; нові модулі додають свої поля в таблицю типів.
- **Оголошення й голосування:** `/locations/{id}/announcements`, `/announcements/{id}` (+ `/read`, `/reads` — хто прочитав і хто ні; прочитання фіксується один раз), `/locations/{id}/polls`, `/polls/{id}` (`/vote` — заміна набору варіантів, `/options`, `/close`, `/results`, `/apply` — переможця справою). Ролі: читає Глядач, створює й голосує Учасник, закріплює, видаляє чуже й закриває чуже — Редактор. `PollCloseJob` щохвилини закриває голосування з дедлайном. Анонімні голосування не віддають, хто як голосував; результати — за `results_visibility`.
- **Коментарі й реакції:** `/{announcements|polls|tasks}/{id}/comments?order=` і `/{...}/{id}/reactions/{emoji}` (той самий POST ставить і знімає), реакції й на коментарі (`/comments/{id}/reactions/{emoji}`). Коментар — лише текст до 2000 символів (вкладення 422, HTML не інтерпретується: клієнт показує як текст), своє редагується 15 хв, видаляє автор або Редактор. Порядок — з `comment_sort` профілю. Видимість наслідує об'єкт: коментарі приватної справи — лише тим, хто бачить справу (і в SSE теж). Ліміти: коментарі 10/хв, реакції 60/хв.
- **«Що нового»:** `GET /me/whats-new?location_id=` — чужі дії в моїх локаціях за останні 2 доби з журналу змін (приватне чуже не потрапляє), з позначкою `unseen` і лічильниками за локаціями; `POST /me/whats-new/seen` (`location_id` або всі) зсуває серверну позначку, тож лічильник обнуляється на всіх пристроях. Лічильник є і на картках локацій у `GET /home` (`whats_new`).
- **Покупки:** `/locations/{id}/shopping-lists` (фільтри `status`, `due`, `assigned_to=me`), `/shopping-lists/{id}` (з позиціями й підсумком, `/summary`), `/shopping-lists/{id}/items` (одна позиція або `items`), `/shopping-items/{id}`. Один тип списку, усі налаштування необов'язкові; у позиції обов'язкова лише назва. Списки налаштовує Редактор (свій приватний — Учасник), позиції додає й відмічає Учасник. Одночасні відмітки не губляться (повтор при конфлікті версій). Позиції синхронізуються й через `/sync/ops` (`entity_type: shopping_item`): «куплено» перемагає, ціни конфліктують лише вручну.
- **Рецепти:** `GET /recipes?location_id=&tag=&no_power=true&q=` (пошук за назвою, описом й інгредієнтами; фільтри діють разом), `/locations/{id}/recipes`, `/recipes/{id}`, `POST /recipes/{id}/to-shopping-list` (`list_id`, `servings`, `include_optional`) — інгредієнти однією дією, кількість масштабується, однакова некуплена позиція (назва й одиниця) об'єднується. Рецепти змінює Редактор, переносить у список Учасник.
- **Витрати:** `/expenses` (фільтри `from`, `to`, `category_id` з підкатегоріями, `tag`, `location_id`), `/expenses/report?group_by=category|tag|location|payer` — суми в основній валюті користувача за його джерелом і стороною курсу на дату кожної витрати, з сумою за попередній період і лічильником витрат без курсу. Категорії (`/expense-categories`: системні з кодами, свої, спільні для локації, ієрархія), теги (`/tags`, створюються з витрати за назвою), необов'язкові бюджети (`/budgets` зі станом `OK` / `WARNING` / `EXCEEDED`). Суми — `numeric(18,2)`, більше двох знаків після коми — 422.
- **Розподіл і борги:** витрату локації можна розділити (`split_mode`: порівну на всіх, на вибраних, відсотками, сумами) — частки до копійки (100 на трьох — 33,33 + 33,33 + 33,34), кожна чужа частка стає боргом перед платником. `POST /shopping-items/{id}/purchase` і `POST /shopping-lists/{id}/complete` записують купівлю як витрату з розподілом списку чи товару. Контакти (`/contacts`), борги (`/debts`, `/debts/summary`, `/debts/{id}/payments`, `PATCH /debts/{id}` — пробачити чи закрити), історія кожного боргу, згортання взаємних боргів на прохання (`POST /debts/net`), «хто кому винен» у локації (`/locations/{id}/balances`). Погашення боржника чекає підтвердження кредитора (`/debt-payments/{id}/confirm|dispute`), якщо той не вимкнув `require_repayment_confirmation` у профілі.
- **Календар і нагадування:** `/events` (разові й повторювані за RRULE, особисті чи для локації), `/calendar?from&to&layers=events,tasks,debts,shopping&mine` — події з розгорнутими повтореннями, справи з терміном і майбутні дати повторюваних, терміни боргів, списки покупок з датою. `/reminders` — нагадування про подію, справу, борг або самостійне: готовий зсув, власний у хвилинах чи точний час; відкласти, відхилити. Типові набори — `/me/reminder-defaults` (справи й борги з терміном отримують їх автоматично). Час рахує `ReminderScheduleInterceptor` при кожній зміні події чи терміну: цілі дні — у календарі користувача (перехід на літній час не зсуває «за день о 10:00»), для подій на весь день — від `all_day_time`. `ReminderDispatchJob` щохвилини «забирає» кожне нагадування умовним оновленням у транзакції зі сповіщенням, тож двох однакових не буде навіть з двох вузлів.
- **Сповіщення:** `Notifier.PublishAsync` — єдиний вхід для всіх модулів. Кожен отримувач отримує запис у центрі сповіщень (`/notifications`, непрочитані, «прочитати все») і доставки по каналах за правилами «обов'язкове адміна → локація → загальне → типові адміна», з тихими годинами, приглушенням локації, паузою (акаунт чи пристрій, «пропускати тривоги», підсумок після неї), дайджестами (`NotificationDigestJob`) і профілем кожного пристрою. Подія для кількох локацій однієї людини — одне сповіщення зі списком локацій (ключ дедуплікації, 60 с). Налаштування — `/me/notification-settings`, `/me/notification-preferences`, `/me/notification-pause`, `/notification-presets` (системні «Усе», «Лише важливе», «Тиша, крім тривог» і власні), `/me/sessions/{id|current}/notification-profile`; для адміна — `/admin/notification-types` (обов'язкові, вимкнені, типові канали) і склад системних профілів.
- **Доставка:** `DeliverySendJob` (кожні 10 с) надсилає доставки `PENDING`: push через FCM HTTP v1 (`FCM_SERVICE_ACCOUNT_JSON`; тривоги — high priority / time-sensitive, недійсні токени видаляються), email через SMTP (`SMTP_*`; шаблон мовою користувача) і in-app — подією `notification` у `/stream` лише на свій пристрій. Тимчасові збої — до 5 спроб з наростаючою паузою. Токен пристрою — `PUT/DELETE /me/sessions/{id|current}/push-token`, тестове сповіщення — `POST /me/sessions/{id|current}/test-push` (3 на годину), статистика для адміна — `GET /admin/notification-stats`.
- **Банери й сповіщення безпеки:** системні банери адміна (`/admin/banners`; аудиторія ALL / REGION / ADMINS / WEB / MOBILE, період, можна закрити, «також сповістити») — `GET /me/banners` і `POST /me/banners/{id}/dismiss`. Вхід з нового пристрою чи міста — сповіщення з пристроєм, містом і посиланням на сесію для «Вийти з нього» (якщо `notify_new_sign_in`); блокування — лист із причиною й датою; інші дії адміна з акаунтом — у застосунку й листом. Усе це йде з `SecurityJournal.NotifyAsync` після збереження.
- **Google Calendar:** `POST /me/google-calendar/connect` обмінює код авторизації Google (дозволи `calendar.events` і `calendar.calendarlist.readonly`, `access_type=offline`) на токени, що зберігаються зашифрованими AES-GCM (`GOOGLE_TOKEN_KEY`). `GoogleCalendarSyncJob` щохвилини переносить у вибраний календар події й призначені мені справи з терміном, створені після згоди (лише ModeSync → Google). Налаштування — `PATCH /me/google-calendar` (календар, типи, локації, пауза), список календарів — `GET /me/google-calendar/calendars`, відключення — `DELETE /me/google-calendar[?remove_events=true]`.
- **Стан системи (адмін):** `GET /admin/health` — API, PostgreSQL, Redis, Quartz, SSE, FCM, email; `GET /admin/integrations` (статус, останній успіх і помилка, ліміт), `/admin/integrations/limits` (використання вікна у %), `/{key}/usage` (історія), `POST /{key}/test` (один запит, результат і затримка), `PATCH /{key}` (увімкнути, вимкнути, інтервал адміна). `AdminAlertsJob` щохвилини надсилає адмінам збої інтеграцій, ліміт понад 80 % і недоступний Redis — про ту саму проблему не частіше разу на 30 хв.
- **Фонові задачі (адмін):** `GET /admin/jobs` (розклад, пауза, наступний запуск, останній запуск, успішність за 24 год), `/admin/jobs/{key}/stats` (30 днів), `POST /admin/jobs/{key}/trigger|pause|resume`; `GET /admin/job-runs` (фільтри `job_key`, `status`, `from`, `to`, сторінки `before`), `/{id}` (помилка зі стеком, метрики, `correlation_id`), `/{id}/log`, `POST /{id}/retry` (`trigger = RETRY`, посилання на попередній, хто запустив). Адміни отримують сповіщення про 3 падіння поспіль або попередження в більшості запусків за годину — не частіше разу на 30 хв для задачі.
- **Користувачі (адмін):** `GET /admin/users?q=` — пошук за частиною імені чи email (зі статусом); `GET /admin/users/{id}` — картка: профіль, статус блокування, локації з ролями, сесії (IP лише за 30 днів, «є push-токен» без самого токена), способи входу, посилання відновлення; `GET /admin/users/{id}/security-events`. Дії вкладки «Безпека» (блокування з датою, розблокування, завершення сесій, посилання відновлення, відв'язування входу, скидання налаштувань, роль) — з обов'язковою причиною.
- **Перегляд як користувач (адмін):** `POST /admin/users/{id}/impersonate` (`reason` обов'язкова, `minutes` 1–60, типово 30) дає окремий access-токен (`sub` = користувач, `act` = адмін, `imp` = сесія перегляду) без refresh. З ним проходять лише `GET`: будь-який інший метод і SSE — `403 impersonation_read_only` (middleware перед лімітами, покриває й нові ендпоінти). Перегляд не змінює активність і IP сесій, не ставить «прочитано» і не має доступу до `/admin`. Відкриті розділи (шаблони маршрутів) пишуться в сесію; `POST /admin/impersonations/{id}/end` завершує її й пише в журнал адміна, `GET /admin/impersonations` — історія. Користувача не повідомляємо.
- **Сповіщення й журнал (адмін):** шаблони `GET /admin/notification-templates`, `PUT|DELETE /admin/notification-templates/{type}/{channel}/{lang}` (`{title}` і `{body}` — стандартний текст; застосовуються під час надсилання), `POST /admin/notification-templates/preview`; глобальні `GET|PATCH /admin/notification-settings` (`disabled_channels`, `max_push_per_user_per_hour`; тривоги ліміт не обмежує); налаштування користувача `GET /admin/users/{id}/notification-settings`, `PUT /admin/users/{id}/notification-preferences` (`locked`, обов'язкова `reason`) — користувач бачить `set_by_admin` і `locked` і не може змінити заблоковане. Зміни банерів одразу йдуть подією `banners` у SSE. `GET /admin/audit-log?admin_id=&user_id=&action=banner.*&from=&to=&cursor=` — журнал дій адмінів; зміни налаштувань приймають `reason`.
- **Експорт і видалення акаунта:** `POST /me/export` (`format`: `JSON` або `CSV_ZIP`, не більше 3 на добу) ставить архів у чергу; `DataExportJob` щохвилини збирає ZIP по файлу на модуль (профіль, налаштування, псевдо, локації, справи, покупки, рецепти, витрати, бюджети, контакти, борги, події, нагадування; спільні дані — лише видимі користувачу) і надсилає сповіщення. `GET /me/exports`, `GET /me/exports/{id}/download` — лише власнику, 7 днів, потім `410 export_expired`. `GET /me/deletion-preview` показує, кому перейдуть локації; `DELETE /me` з `confirm_email` передає власність (найвища роль, за рівності — хто раніше приєднався; новий власник отримує сповіщення), видаляє локації без інших учасників і особисті дані, знеособлює акаунт (`DELETED`). Спільні записи інших лишаються.
- **Місто за IP:** країна й місто визначаються локально за базою [DB-IP City Lite](https://db-ip.com/db/download/ip-to-city-lite) (CC BY 4.0, атрибуція — на сторінці «Про застосунок»). Базу завантажує `GeoIpUpdateJob` (щодня перевіряє, чи файл цього місяця) у `GeoIp:DatabasePath`; у compose це том `geoip`. Поки файлу немає (перший запуск або збій), місто просто порожнє, вхід працює. Щоб не чекати 04:00 UTC, файл `dbip-city-lite-РРРР-ММ.mmdb.gz` можна завантажити з сайту DB-IP, розпакувати й покласти за цим шляхом. Місце оновлюється при вході й раз на годину активності; сам IP стирається через 30 днів (`AccountCleanupJob`), місто й країна лишаються. За проксі IP береться з `X-Forwarded-For` лише від `ForwardedHeaders:KnownProxies`. Прострочені токени щодня видаляє `AccountCleanupJob`.
- Усі ендпоінти, додані через групу `api` у `Program.cs`, вимагають токен; відкриті позначаються `.AllowAnonymous()`. У Swagger UI токен вводиться кнопкою «Authorize».
- Налаштування: `Auth:Jwt:SigningKey` (обов'язковий, щонайменше 32 символи; ключ `dev-only…` з прикладу працює лише в Development) і `Auth:Google:ClientIds` (client id вебу, Android та iOS з Google Cloud Console). У docker compose: `JWT_SIGNING_KEY` і `GOOGLE_CLIENT_ID` у `.env`.
- JSON API — snake_case для полів і значень переліків (`access_token`, `"GOOGLE"`).

## Адміни

- Перший адмін: користувач з email `BOOTSTRAP_ADMIN_EMAIL` (`Bootstrap:AdminEmail`) отримує роль `ADMIN` при вході, поки в системі немає жодного адміна. Далі ролі змінюють адміни: `PATCH /admin/users/{id}/system-role` з `role` і обов'язковим `reason`; останнього адміна понизити не можна (`409 last_admin`). Кожна зміна пишеться в `admin_audit_logs` і журнал безпеки користувача.
- Усі `/admin/*` додаються в групу з політикою `AdminOnly`; тест перевіряє, що жоден ендпоінт `/admin` її не оминає. Роль перевіряється в БД на кожному запиті, тож знятий адмін втрачає доступ одразу.

## Мова, аудит, стан сервісу

- **Тексти для користувача** лише з ресурсів `src/ModeSync.Application/Messages.resx` (українська) і `Messages.en.resx` (англійська), через `IStringLocalizer<Messages>`. Мова запиту: мова з профілю → `Accept-Language` → `uk`. Тест падає, якщо ключ є лише в одній мові. Заголовок (`title`) помилок береться з ключа `error.<error_code>`, а якщо його немає — із загального для статусу.
- **Аудит дій адміна:** `IAuditLog.Record(action, before, after, reason, targetUserId, targetRef)` додає запис `admin_audit_logs` у той самий `SaveChanges`, що й саму зміну. Автор — поточний користувач.
- **Стан сервісу:** `GET /health` — процес живий (без перевірок); `GET /health/ready` — PostgreSQL, Redis і Quartz, `503`, якщо хоч один недоступний, з JSON по кожній перевірці.

## Домовленості

- Коміти за [Conventional Commits](https://www.conventionalcommits.org/): `feat:`, `fix:`, `chore:`, `docs:`, `test:`, `refactor:`. Один коміт на задачу плану, в описі — її ID, наприклад `feat(0.3): base entity and EF Core`.
- Гілки: `feature/<етап>-<задача>`, наприклад `feature/0-3`.
- Попередження компілятора й аналізаторів у Release — помилки (`Directory.Build.props`).
- Версії NuGet-пакетів задаються лише в `Directory.Packages.props`.

## Кінці рядків

У всіх репозиторіях ModeSync файли зберігаються з кінцями рядків CRLF. Це закріплено в `.gitattributes` і `.editorconfig`.

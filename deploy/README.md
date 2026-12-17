# Продакшн ModeSync

Усе для власного сервера: Docker Compose (PostgreSQL, Redis, API, веб, Caddy), HTTPS через Cloudflare, щоденні резервні копії з місячною перевіркою відновлення, моніторинг з алертами, розгортання з відкатом.

```
Cloudflare (DNS, HTTPS, 300 запитів/хв з IP)
   └─ сервер :443 Caddy (edge) ── modesync.app        → лендинг і політика (landing/)
                               ├─ web.modesync.app    → web (статика) і /api → api
                               └─ api.modesync.app    → api (мобільний застосунок)
      api ── postgres, redis (лише внутрішня мережа Docker)
```

| Файл | Навіщо |
| :--- | :--- |
| `docker-compose.yml` | сервіси продакшну; версія образів — з `release.env`, який пише `deploy.sh` |
| `.env.example` | усі секрети й налаштування; на сервері — `.env` (не в git) |
| `caddy/` | Caddy на вході (`Caddyfile`): HTTPS, справжній IP клієнта з Cloudflare, ліміт 300/хв, SSE без буферизації; `Dockerfile` додає модуль ліміту |
| `landing/` | лендинг, політика конфіденційності, атрибуції джерел даних |
| `deploy.sh` | розгорнути версію: копія БД → нові образи → перевірка `/health/ready` → автовідкат, якщо не піднялось |
| `rollback.sh` | повернути попередню версію |
| `backup.sh`, `restore-check.sh`, `restore.sh` | копія БД, перевірка відновлення на тимчасовому PostgreSQL, відновлення робочої БД |
| `monitor.sh` | API, диск, пам'ять, частка 5xx; алерт у Telegram або вебхук при збої і при відновленні |
| `crontab.example` | розклад моніторингу й копій |

## 1. Сервер

- Linux (Ubuntu 24.04 LTS або новіша), 2 vCPU, 4 ГБ RAM, 40 ГБ диска; доступ по SSH ключем.
- Docker Engine з плагіном Compose: https://docs.docker.com/engine/install/ubuntu/
- Користувач для розгортання в групі `docker`: `sudo usermod -aG docker deploy`.
- Брандмауер: відкриті лише 22, 80, 443 (`ufw allow OpenSSH && ufw allow 80,443/tcp && ufw enable`).
- `rclone` — якщо копії мають іти за межі сервера (дуже бажано): https://rclone.org/install/

Скопіюй цей каталог на сервер, наприклад у `/opt/modesync/deploy`, і зроби скрипти виконуваними: `chmod +x *.sh`.

## 2. Секрети

```sh
cp .env.example .env && chmod 600 .env
```

Заповни `.env`. Згенерувати значення: `openssl rand -base64 48` (JWT), `openssl rand -base64 24` (пароль БД), `openssl rand -base64 32` (ключ токенів Google). Секрети живуть лише в `.env` на сервері й у менеджері паролів; у git і в образах їх немає.

## 3. Cloudflare і HTTPS

1. Додай домен у Cloudflare, переведи NS.
2. DNS: записи `A` для `@`, `web` і `api` на IP сервера, обидва з помаранчевою хмаркою (Proxied).
3. SSL/TLS → Overview: режим **Full (strict)**. Edge Certificates: Always Use HTTPS, мінімум TLS 1.2.
4. SSL/TLS → Origin Server → Create Certificate (для `домен` і `*.домен`, 15 років). Збережи сертифікат як `certs/origin.pem`, ключ як `certs/origin.key` (`chmod 600 certs/origin.key`).
5. Security → WAF → Rate limiting rules: «Requests from the same IP», 300 запитів за 1 хвилину, дія Block на 1 хвилину. Caddy тримає той самий ліміт як запасний (відповідь 429).

Caddy довіряє заголовку `CF-Connecting-IP` лише від адрес Cloudflare (`trusted_proxies` у `caddy/Caddyfile`), тож API бачить справжній IP клієнта. Образ Caddy з модулем ліміту збирається на сервері під час першого `deploy.sh` (близько хвилини). Після зміни `Caddyfile`: `docker compose --env-file .env --env-file release.env restart edge`.

## 4. Образи

Образи збирає CI з тегу `v1.2.3` в обох репозиторіях (`.github/workflows/release.yml`): `ghcr.io/<власник>/modesync-api` і `ghcr.io/<власник>/modesync-web`. Впиши їх у `API_IMAGE`, `WEB_IMAGE` у `.env`.

Якщо пакети приватні, увійди на сервері один раз токеном GitHub з правом `read:packages`:

```sh
echo <токен> | docker login ghcr.io -u <логін> --password-stdin
```

## 5. Розгортання і відкат

```sh
./deploy.sh 1.0.0      # перший реліз
./deploy.sh 1.0.1      # наступний: спершу копія БД backups/pre-1.0.1-*.dump
./rollback.sh          # назад на попередню версію (образи вже на сервері, ~10 с)
```

Те саме з GitHub: Actions → Deploy → Run workflow (секрети `DEPLOY_HOST`, `DEPLOY_USER`, `DEPLOY_SSH_KEY`, `DEPLOY_PATH`).

Міграції БД застосовує сам API під час старту. Назад вони не відкочуються, тому міграції пишемо сумісними з попередньою версією: додаємо колонки й таблиці, а видаляємо старі в наступному релізі. Якщо реліз зіпсував дані — `./restore.sh backups/pre-<версія>-*.dump`.

## 6. Резервні копії, моніторинг, алерти

```sh
crontab -e   # встав рядки з crontab.example, підстав свій шлях
```

- Щодня о 02:30 UTC `backup.sh` знімає `pg_dump` у `backups/`, тримає 14 днів і копіює в `BACKUP_RCLONE_REMOTE`.
- 1-го числа щомісяця `restore-check.sh` відновлює останню копію в окремий тимчасовий PostgreSQL і перевіряє дані; збій — алерт.
- Щохвилини `monitor.sh`: `/health/ready` (БД, Redis, Quartz), диск ≥ 85 %, вільна пам'ять < 200 МБ, 5xx ≥ 5 % за 5 хв. Алерт приходить при збої й при відновленні, без повторів.
- Алерти: Telegram-бот (`ALERT_TELEGRAM_BOT_TOKEN`, `ALERT_TELEGRAM_CHAT_ID`) і/або вебхук (`ALERT_WEBHOOK_URL`). Журнал — `logs/alerts.log`.
- Падіння всього сервера `monitor.sh` не побачить. Додай зовнішню перевірку, наприклад UptimeRobot або Better Stack (безкоштовні плани): HTTP(S) monitor на `https://api.<домен>/health/ready` раз на 1–5 хв зі сповіщенням у той самий Telegram або на пошту.

Перевірка, що алерти доходять: `./monitor.sh` при зупиненому API (`docker compose --env-file .env --env-file release.env stop api`), потім `start api` — прийдуть «API не відповідає» і «відновлено».

## 7. Перевірено локально

Повний стек з цього каталогу піднято в Docker на Windows (самопідписаний сертифікат, `DOMAIN=localhost`):

- лендинг, веб, `/api/health` і `api.localhost/health/ready` відповідають по HTTPS, HTTP переадресовується на HTTPS;
- `backup.sh` → `restore-check.sh`: копія відновилась у тимчасовий PostgreSQL, остання міграція на місці;
- `deploy.sh 1.0.1` за 9 с, `rollback.sh` за 8 с;
- зламаний реліз (контейнер не стартує) — `deploy.sh` за 2 хв визнав невдачу, надіслав алерт і сам відкотився;
- `monitor.sh`: алерт при зупиненому API, при 25 відповідях 502 і «відновлено» після старту.

## 8. Чек-лист перед релізом

- [ ] CI зелений у всіх трьох репозиторіях; теги `vX.Y.Z` поставлено в backend-api і frontend-ui, образи зібрано (Actions → Release).
- [ ] Нові міграції сумісні з попередньою версією (лише додають); `openapi.json` оновлено.
- [ ] Свіжа резервна копія є (`ls -t backups | head`), останній `restore-check.sh` у `logs/backup.log` — успішний.
- [ ] Моніторинг працює: `crontab -l`, зовнішній uptime-монітор зелений, тестовий алерт доходить.
- [ ] `./deploy.sh X.Y.Z` → `logs/deploy.log` «ok»; при проблемі — `./rollback.sh`.
- [ ] Вхід через Google у вебі, на Android і (якщо опубліковано) на iOS; push і тривога доходять на телефон.
- [ ] Політика конфіденційності (`landing/privacy.html`) відповідає тому, що робить реліз; дата й адреса для звернень заповнені.
- [ ] Нотатки до релізу — у `CHANGELOG.md` кожного репозиторію.

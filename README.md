# backend-api

## Локальні налаштування

Налаштування для локальної розробки зберігаються в `src/ModeSync.Api/appsettings.Development.json`. Цей файл ігнорується git, тож секрети й локальні адреси не потрапляють у репозиторій. Створи його з прикладу:

```powershell
Copy-Item src/ModeSync.Api/appsettings.Development.example.json src/ModeSync.Api/appsettings.Development.json
```

## Кінці рядків

У всіх репозиторіях ModeSync файли зберігаються з кінцями рядків CRLF. Це закріплено в `.gitattributes` і `.editorconfig`.

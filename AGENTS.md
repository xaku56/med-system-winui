# Med System — паспорт проекта для AI-агентов

## Суть проекта

**Med System** — локальное настольное Windows-приложение (WinUI 3 / MSIX) для медицинского пункта колледжа. Предназначено для одного оператора и работает полностью офлайн без внешнего сервера. Позволяет вести учёт студентов, сотрудников, учебных групп, обращений, диспансерных наблюдений, лекарств (остатки, сроки годности, заказы) и справочника МКБ-10, включая импорт студентов из DOCX и кодов МКБ из CSV.

## Стек технологий

- **Язык и платформа**: C#, .NET 11 (`net11.0` для Core/Data/Checks, `net11.0-windows10.0.19041.0` для App, `TargetPlatformMinVersion` 10.0.17763.0 / Windows 10 1809+, `Nullable=enable`).
- **UI**: WinUI 3 — `Microsoft.WindowsAppSDK` `2.2.0`, `Microsoft.Windows.SDK.BuildTools` `10.0.28000.2270`, `<DefaultLanguage>ru-RU</DefaultLanguage>`, Fluent Design (Mica, `NavigationView`, панель предпросмотра с инлайн-редактированием и быстрыми действиями).
- **Хранение данных**: локальная БД SQLite — `Microsoft.Data.Sqlite` `11.0.0`, схема версии `3` (`PRAGMA user_version = 3`).
- **Упаковка и дистрибуция**: self-contained MSIX (`AppxBundle=Always`, платформы `x86|x64`, профили публикации `win-x86`, `win-x64`, `win-arm64`).
- **Тестирование**: консольный проект `MedSystem.Checks` (без сторонних тестовых фреймворков, 166 регрессионных проверок на временной SQLite-БД).

## Команды

Среда: Windows (PowerShell 5.1+), .NET 11 SDK (проверено на `11.0.100`). При запуске в изолированной среде без доступа к реестру/серверу MSBuild может потребоваться `$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'`.

```powershell
# Сборка всего решения без подписи MSIX (проверено: OK, 0 ошибок)
dotnet build MedSystem/MedSystem.slnx -c Release -p:Platform=x64 -p:AppxPackageSigningEnabled=false

# Сборка и запуск регрессионных проверок (проверено: OK, Passed 166 regression checks)
dotnet build MedSystem/MedSystem.Checks -c Release -m:1 -p:UseSharedCompilation=false
dotnet run --project MedSystem/MedSystem.Checks -c Release --no-build --no-restore

# Проверка обновления конкретной БД без её изменения (не проверялось без файла БД)
dotnet run --project MedSystem/MedSystem.Checks -c Release --no-build --no-restore -- --verify-upgrade путь\к\med_system.db

# Проверка форматирования (не проверялось в sandbox: BuildHost требует named pipes)
dotnet format MedSystem/MedSystem.slnx --verify-no-changes --no-restore

# Аудит уязвимостей NuGet (не проверялось: требует доступ к сети)
dotnet list MedSystem/MedSystem.slnx package --vulnerable --include-transitive
```

Запуск GUI-приложения (`MedSystem.App`) выполняется из Visual Studio 2026 (18.12+) с рабочей нагрузкой «Разработка приложений для Windows» либо через установленный MSIX-пакет (автоматические UI-тесты отсутствуют).

## Структура каталогов

```text
MedSystem/
├── MedSystem.slnx                  Решение (.slnx) с 4 проектами
├── MedSystem.Core/                 Предметная область без зависимостей от БД и UI
│   ├── Models/                     Student, Employee, Group, Medicine, Appeal, IcdCode, DispensaryObservation, PersonOption
│   ├── Validation/Validators.cs    Валидация моделей, дат, времени и числовых полей
│   ├── ExpirationRules.cs          Расчёт просрочек и предупреждений (14 дней, формат dd.MM.yyyy)
│   ├── MedicineRules.cs            Порог малого остатка лекарств (LowQuantityThreshold = 5)
│   ├── Pagination.cs               Константы и расчёт страниц (DefaultPageSize = 100, Max = 200)
│   ├── ComplaintTemplates.cs       Логика шаблонов жалоб
│   ├── StudentDocxReader.cs        Парсер списков студентов из DOCX (ZIP/XML)
│   ├── StudentRosterRules.cs       Правила разбора групп, колонок, ФИО, дат и статусов выбытия при импорте DOCX
│   └── IcdImport.cs                Парсер справочника МКБ-10 из CSV
├── MedSystem.Data/                 Слой данных SQLite
│   ├── Db.cs                       Открытие соединений, ForeignKeys=true, WAL, busy_timeout=5000, SQL-функции (contains_ci, equals_ci, person_status, medicine_status)
│   ├── DatabaseInitializer.cs      DDL, версионированные миграции (v0→v3), начальный сид МКБ-10, бэкап перед апгрейдом
│   ├── MedicalMigration.cs         Миграция v3: таблицы student_observations и medical_specialties
│   ├── AppealMigration.cs          Миграция v3: таблица complaint_templates и индекс журнала
│   ├── BackupService.cs            Двухуровневые бэкапы (быстрые раз в 15 мин по изменениям — 12, перед операциями — 10, суточные — 10), список точек восстановления, валидация, восстановление
│   ├── PageResult.cs               Общая обёртка постраничного результата PageResult<T>
│   └── Repositories/               Репозитории: Student, Employee, Group, Medicine, Appeal, Icd, Dashboard, Trash, Specialty, ComplaintTemplate, StudentImport
├── MedSystem.App/                  WinUI 3 приложение и MSIX-манифест
│   ├── App.xaml(.cs)               Точка входа: задаёт Db.DbPath в LocalFolder, автобэкап, инициализация БД, запуск MainWindow
│   ├── MainWindow.xaml(.cs)        Навигация (NavigationView), панель предпросмотра (автоскрытие, инлайн-редактирование, быстрые действия), горячие клавиши (Ctrl+K/F/N), автоперевод групп и очистка корзины
│   ├── ThemeHelper.cs / Badges.cs  Управление темой (LocalSettings) и бейджи статусов
│   ├── Pages/                      Страницы: Home, Settings, Trash и папки Students/, Employees/, Medicines/, Appeals/
│   ├── UI/                         Общие компоненты: LatestLoad, RecordAction, RecordDetails, RecordFieldsView, DiagnosisPicker, Dialogs, InlineFieldEditor, PreviewToggleButton, QuickSearchDialog, IPageShortcuts, IRecordRefresh
│   ├── Package.appxmanifest        Манифест MSIX (Identity Name, Publisher, версия 1.4.0.0, runFullTrust)
│   └── Properties/PublishProfiles/ Профили публикации win-x86, win-x64, win-arm64
└── MedSystem.Checks/               Консольные регрессионные проверки (Program.cs, AppealFeatureChecks, MedicalChecks, QuickEditChecks, RecordDetailsChecks, StudentImportChecks, UpgradeVerification)
```

## Архитектура / как работает

- **Направление зависимостей**: `MedSystem.App` → `MedSystem.Data` → `MedSystem.Core` (и `MedSystem.App` → `MedSystem.Core`). `MedSystem.Checks` ссылается на `MedSystem.Data` и компилирует напрямую 3 UI-файла без WinUI-зависимостей (`LatestLoad.cs`, `RecordAction.cs`, `RecordDetails.cs`) через `<Compile Include=... Link=... />`, а `Core` и `Data` открывают ему internal-типы через `InternalsVisibleTo`.
- **Поток запуска**: `App.OnLaunched` задаёт `Db.DbPath = <LocalFolder>\med_system.db` → `BackupService.CreateAutomaticBackupIfDue()` → `DatabaseInitializer.Initialize()` (при старой схеме сначала делает бэкап `med_system_before_upgrade_*` и применяет миграции в транзакции) → `MainWindow` открывает `HomePage` и в фоне запускает `GroupRepository.CheckAndAutoIncrementGroups` (ежегодный перевод с 15 августа) и `TrashRepository.PurgeExpired`.
- **Работа с данными**: все выборки и поиск выполняются SQL-запросами с параметрами и пользовательскими SQLite-функциями (`contains_ci` для регистронезависимого поиска по кириллице, `person_status`, `medicine_status`). Списки загружаются страницами по 100 записей через `LatestLoad` (отмена устаревших фоновых чтений). Удаление — мягкое (`deleted_at` → корзина); студенты, сотрудники и группы поддерживают архивацию (`archived_at`, `archive_reason`).
- **Внешние API**: отсутствуют; приложение полностью автономно.

## Конфигурация

Файлов `.env` / `.env.example` и переменных окружения приложение не использует.

- **Путь к БД**: в MSIX — `%LOCALAPPDATA%\Packages\<PackageFamilyName>\LocalState\med_system.db`; резервные копии — в подкаталоге `Backups` рядом с БД. По умолчанию в `Db.DbPath` используется `AppContext.BaseDirectory`.
- **Настройки в БД** (таблица `system_info`): `trash_retention_days` (по умолчанию `60`, `0` — отключить автоочистку), `last_group_increment_year`.
- **Настройки UI** (`ApplicationData.Current.LocalSettings`): `AppTheme` (`Default`/`Light`/`Dark`), `PreviewPaneOpen` (`bool`).

## Соглашения и правила для агентов

- **Язык**: интерфейс, сообщения об ошибках, комментарии в коде и документация — на русском языке.
- **Стиль кода**: C# с `Nullable=enable`, file-scoped namespaces, параметризованные SQL-запросы (никакой конкатенации пользовательского ввода в SQL), многотабличные изменения — строго в транзакциях.
- **Тесты и проверки**: после любых изменений в `Core`, `Data` или общих файлах `UI` (`LatestLoad`, `RecordAction`, `RecordDetails`) обязательно собирать и прогонять `MedSystem.Checks`, а также проверять сборку решения с `-p:AppxPackageSigningEnabled=false`. Новые бизнес-правила и миграции покрывать проверками в `MedSystem.Checks`.
- **Что нельзя трогать и коммитить**:
  - сертификаты и ключи подписи (`*.pfx`, `*.cer`, например локальный `MedSystem.App_TemporaryKey.pfx`), отпечаток `PackageCertificateThumbprint` и `Identity Name`/`Publisher` в `Package.appxmanifest` (их смена сломает обновление установленных MSIX-пакетов);
  - файлы баз данных (`*.db`, `*.db-wal`, `*.db-shm`, резервные копии) — содержат персональные и медицинские данные;
  - сгенерированные и локальные каталоги (`bin/`, `obj/`, `AppPackages/`, `BundleArtifacts/`, `*.csproj.user`, устаревший локальный каталог `MedSystem/SmokeCheck/`).
- **Особенности (gotchas)**:
  - Даты хранятся строками `dd.MM.yyyy`, время — `HH:mm`; сравнение сроков идёт по дням (срок «сегодня» ещё действителен).
  - В `Release`-сборке `AppxPackageSigningEnabled` по умолчанию `True` — для сборки без установленного сертификата всегда передавайте `-p:AppxPackageSigningEnabled=false`.
  - При редактировании `LatestLoad.cs`, `RecordAction.cs` или `RecordDetails.cs` помните, что они компилируются и в консольный `MedSystem.Checks` (под `net11.0` без WinUI), поэтому не добавляйте в них WinUI-зависимости.
  - В репозитории нет `.editorconfig` и CI-конфигов (`.github/workflows`).

# VideoRender.API

**Генерация MP4-видео со звуком из HTML+CSS+JS шаблонов** — полноценное решение на .NET 10:
ASP.NET Core Web API с рендерингом через Playwright, кодированием FFmpeg, хранением в MinIO (S3),
real-time прогрессом через SignalR, исходящими Webhooks (HMAC-SHA256) и кроссплатформенным
тестовым клиентом на .NET MAUI.

```
JSON-данные ──▶ HTML-шаблон (CSS3/JS-анимация) ──▶ Playwright (.webm)
                                                        │
MinIO (S3) ◀── FFmpeg (H.264 + AAC, .mp4) ◀─────────────┘
    │
    ├─▶ Presigned / публичная ссылка на видео
    ├─▶ SignalR: RenderProgressUpdated / RenderCompleted / RenderFailed
    └─▶ Webhook: render.completed / render.failed (+ X-Webhook-Signature)
```

---

## Содержание

- [Архитектура](#архитектура)
- [Структура репозитория](#структура-репозитория)
- [Быстрый старт через Docker](#быстрый-старт-через-docker)
- [Локальный запуск без Docker](#локальный-запуск-без-docker)
- [Шаблоны видео](#шаблоны-видео)
- [Хранение шаблонов](#хранение-шаблонов)
- [API-контракты](#api-контракты)
- [SignalR-хаб](#signalr-хаб)
- [Webhook-контракт](#webhook-контракт)
- [MAUI-клиент](#maui-клиент)
- [Конфигурация](#конфигурация)
- [CI](#ci)

---

## Архитектура

> Подробные диаграммы (Mermaid): [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) —
> компоненты, последовательности sync/async, жизненный цикл задачи, хранение шаблонов, развёртывание.

### Компоненты

| Компонент | Технология | Назначение |
|---|---|---|
| **VideoRender.Api** | ASP.NET Core 10, C# | REST API, SignalR-хаб, очередь рендеринга, вебхуки |
| **VideoRender.Client** | .NET MAUI 10 (MVVM) | Тестовый клиент: шаблоны, JSON-редактор, прогресс, плеер |
| **Рендеринг** | Microsoft.Playwright (Chromium headless) | Запись анимированного HTML в `.webm`; singleton `IBrowser`, изолированный `IBrowserContext` на каждый рендер |
| **Кодирование** | FFmpeg (`Process`) | `.webm` → `.mp4` (H.264, `yuv420p`, `+faststart`) + наложение AAC-аудио |
| **Хранилище** | MinIO (`Minio` NuGet) | Бакет `rendered-videos`, presigned/public URL |
| **Очередь** | `System.Threading.Channels` + `BackgroundService` + `SemaphoreSlim(2)` | Асинхронные задачи; состояния — в `ConcurrentDictionary` |
| **Real-time** | ASP.NET Core SignalR | Хаб `/hubs/render`, группы `job-{jobId}` |
| **Webhooks** | `IHttpClientFactory` | POST с HMAC-SHA256 подписью, 3 попытки с экспоненциальной задержкой |

### Пайплайн рендеринга

```
POST /api/render/async
        │
        ▼
Channel<RenderJob> ──▶ RenderWorker (BackgroundService)
                              │  SemaphoreSlim(2) — максимум 2 параллельных рендера
                              ▼
                      RenderPipeline.ExecuteAsync:
                        1. RenderingHtml   (10–60%)  Playwright пишет .webm
                        2. EncodingAudio   (60–85%)  FFmpeg: mp4 + AAC
                        3. UploadingS3     (85–95%)  MinIO putObject
                        4. Completed       (100%)
                              │
                              ├──▶ SignalR: группа job-{jobId}
                              └──▶ Webhook (если webhookUrl задан)
```

Прогресс и события летят через SignalR в реальном времени; `GET /api/render/status/{jobId}`
дублирует состояние для поллинга (fallback). Состояния задач живут в `ConcurrentDictionary`
в памяти процесса.

---

## Структура репозитория

```
VideoRender.API/
├── VideoRender.API.sln
├── .gitignore
├── README.md
├── docs/
│   └── ARCHITECTURE.md           # архитектура с Mermaid-диаграммами
├── .github/
│   └── workflows/
│       └── dotnet-ci.yml           # CI: restore → build → publish (Release)
├── deploy/
│   ├── Dockerfile                  # API + ffmpeg + Playwright Chromium + генерация аудио
│   └── docker-compose.yml          # API + MinIO + init бакета (+ Postgres, профиль postgres)
└── src/
    ├── VideoRender.Api/            # ASP.NET Core Web API (.NET 10)
    │   ├── Contracts/              # DTO и enum этапов
    │   ├── Controllers/            # Templates, Render, WebhookReceiver
    │   ├── Hubs/
    │   │   └── RenderHub.cs        # SignalR-хаб /hubs/render
    │   ├── Services/
    │   │   ├── TemplatesProvider.cs    # каталог шаблонов (template-meta) + CRUD
    │   │   ├── TemplateStorage.cs      # ITemplateStore: Disk / PostgreSQL
    │   │   ├── HtmlVideoRenderer.cs    # Playwright → .webm
    │   │   ├── FfmpegEncoder.cs        # .webm → .mp4 (H.264/AAC)
    │   │   ├── VideoStorage.cs         # MinIO: upload + presigned URL
    │   │   ├── RenderJobQueue.cs       # Channel + воркер + pipeline
    │   │   ├── WebhookNotifier.cs      # IWebhookNotifier: HMAC + retry
    │   │   └── WebhookSigner.cs        # HMAC-SHA256 утилита
    │   └── wwwroot/
    │       ├── templates/          # 7 HTML-шаблонов + *.sample.json
    │       └── audio/              # тестовые аудиодорожки (генерируются в Docker)
    └── VideoRender.Client/         # .NET MAUI 10 (net10.0-android/ios/maccatalyst/windows)
        ├── Models/                 # зеркальные контракты API
        ├── Services/               # VideoRenderApiClient (HttpClient)
        ├── ViewModels/             # MainViewModel (CommunityToolkit.Mvvm)
        ├── Pages/                  # MainPage.xaml (MediaElement, ProgressBar)
        ├── Converters/             # XAML-конвертеры
        ├── Platforms/              # Android / iOS / MacCatalyst / Windows
        └── Resources/              # иконки, сплэш, стили
```

---

## Быстрый старт через Docker

Требуется Docker + Docker Compose v2.

```bash
git clone https://github.com/mordman/VideoRender.API.git
cd VideoRender.API/deploy

docker compose up --build
```

Compose поднимает три сервиса:

1. **minio** — S3-хранилище (API на `:9000`, веб-консоль на `:9001`, логин/пароль `minioadmin/minioadmin`);
2. **minio-init** — one-shot контейнер `minio/minio` (содержит `mc`; отдельный образ `minio/mc` удалён с Docker Hub): создаёт бакет `rendered-videos` и включает публичное чтение;
3. **videorender-api** — сам API на `http://localhost:5000` (Scalar UI: `/scalar/v1`, OpenAPI-документ: `/openapi/v1.json`).

Опционально: хранение шаблонов в PostgreSQL — `TEMPLATES_PROVIDER=Postgres docker compose --profile postgres up -d`
(подробнее в разделе [Хранение шаблонов](#хранение-шаблонов)).

Первый запуск занимает несколько минут (сборка образа, установка Chromium и ffmpeg).
Готовность можно проверить:

```bash
curl http://localhost:5000/health
curl http://localhost:5000/api/templates
```

### Первый рендер (синхронный)

```bash
curl -X POST http://localhost:5000/api/render/sync \
  -H "Content-Type: application/json" \
  -d '{
    "templateName": "new_year",
    "durationSeconds": 8,
    "audioFileName": "ambient_sine_440.mp3",
    "data": {
      "title": "С Новым",
      "year": "2027",
      "recipientName": "Команда VideoRender!",
      "message": "Пусть новый год принесёт отличные релизы и зелёный CI!",
      "signature": "Ваш VideoRender.API"
    }
  }'
```

Ответ (займёт ~15–30 секунд):

```json
{
  "jobId": "b6f2c1d8e94a4f0aa11c2d3e4f5a6b7c",
  "status": "Completed",
  "stage": "Completed",
  "progressPercent": 100,
  "videoUrl": "http://localhost:9000/rendered-videos/videos/2026-12-05/b6f2....mp4",
  "fileSizeBytes": 523841,
  "renderTimeMs": 14231
}
```

`videoUrl` открывается напрямую (бакет с публичным чтением) или в плеере MAUI-клиента.

### Асинхронный рендер + вебхук на сам API

```bash
JOB=$(curl -s -X POST http://localhost:5000/api/render/async \
  -H "Content-Type: application/json" \
  -d '{
    "templateName": "bank_report",
    "durationSeconds": 15,
    "audioFileName": "chime_slide_220.mp3",
    "data": { "clientName": "Александр", "turnover": { "amount": 1248500 } },
    "webhookUrl": "http://localhost:5000/api/webhook-receiver",
    "webhookSecret": "test-webhook-secret"
  }')
echo "$JOB"
# → {"jobId":"...","status":"Queued","signalRHubUrl":"http://localhost:5000/hubs/render","statusUrl":"/api/render/status/..."}

# Статус (fallback, если SignalR недоступен):
curl http://localhost:5000/api/render/status/<jobId>

# Проверить, что вебхук реально пришёл (лог + проверка подписи):
curl http://localhost:5000/api/webhook-receiver
```

### Скачать видео файлом

```bash
curl -L -o happy-new-year.mp4 \
  "http://localhost:5000/api/render/sync?asFile=true" \
  -H "Content-Type: application/json" \
  -d '{ "templateName": "shampoo_promo", "durationSeconds": 12 }'
```

---

## Локальный запуск без Docker

Требуется: .NET 10 SDK, ffmpeg в PATH, запущенный MinIO (или `docker run -p 9000:9000 minio/minio server /data`).

```bash
# 1. Аудио-дорожки (см. wwwroot/audio/README.md)
mkdir -p src/VideoRender.Api/wwwroot/audio
ffmpeg -y -f lavfi -i "sine=frequency=440:duration=30" -af "volume=0.25" \
  -ar 44100 src/VideoRender.Api/wwwroot/audio/ambient_sine_440.mp3

# 2. Chromium для Playwright
cd src/VideoRender.Api
dotnet tool install --global Microsoft.Playwright.CLI   # если ещё не установлен
playwright install chromium

# 3. В appsettings.json поправьте Minio__Endpoint на "localhost:9000", затем:
dotnet run
```

API поднимется на `http://localhost:5000` (Scalar UI на `/scalar/v1`, доступен в окружении Development).

---

## Шаблоны видео

Все шаблоны — самодостаточные HTML-файлы `1280×720` с единым контрактом:

```js
window.initTemplate(data)  // data — JSON из запроса (data / DataJson)
```

Данные инжектируются в страницу до запуска её скриптов как `window.__renderData`,
после чего шаблон сам вызывает `window.initTemplate(window.__renderData || {})` —
это работает и при открытии шаблона напрямую в браузере (с дефолтным контентом).

Метаданные шаблона задаются HTML-комментарием в первой строке тела файла:

```html
<!-- template-meta: title=...; description=...; complexity=simple|medium|advanced;
     defaultDuration=10; minDuration=5; maxDuration=30 -->
```

| Шаблон | Сложность | Что внутри |
|---|---|---|
| **new_year** | simple | Ночной градиент, падающий снег на `<canvas>`, мерцающие звёзды, пульсирующая луна, каскадное появление заголовка/имени/текста/подписи |
| **shampoo_promo** | medium | Split-screen, всплывающие пузырьки и блики, выезд карточки продукта (URL картинки **или** CSS-мокап флакона), анимированные бейджи преимуществ, оффер со скидкой |
| **bank_report** | advanced | Тёмная тема + неоновые акценты, 3-сценовый JS-таймлайн: бегущие цифры оборота → анимированный топ-3 категорий трат → кольцо кэшбэка и статус клиента |
| **stats_dashboard** | medium | Числа: анимированные счётчики KPI (easeOutCubic), дельты ▲/▼, прогресс-бары и столбчатая диаграмма с подсветкой максимума |
| **text_showcase** | simple | Строки: каскадное появление заголовка по словам, абзац, цитата с автором, настраиваемый акцентный цвет |
| **data_table** | advanced | Таблицы: универсальный рендер из `columns`/`rows`, каскад строк, мини-бары в числовых колонках, подсветка ТОП-строки и итоговая строка |
| **render_data_demo** | medium | Демо контракта: чтение `window.__renderData`, адаптация под `__width`/`__height` (масштаб, ландшафт/портрет), панель полученных данных и код контракта |

Примеры входных данных: `src/VideoRender.Api/wwwroot/templates/*.sample.json`
(эндпоинт `GET /api/templates` отдаёт их в поле `sampleData`).

---

## Хранение шаблонов

Шаблоны можно хранить **на диске** (по умолчанию) или в **PostgreSQL**.
Переключатель — настройка `Templates:Provider` (env: `Templates__Provider`).

### Disk (по умолчанию)

- Файлы: `src/VideoRender.Api/wwwroot/templates/{name}.html` + `{name}.sample.json`.
- Метаданные — в HTML-комментарии `<!-- template-meta: ... -->` первой строки.
- В Docker каталог смонтирован в volume **`templates-data`**: шаблоны, созданные через
  CRUD API, переживают пересоздание контейнера.
- Новые файлы, добавленные вручную, подхватываются при перезапуске API.

### PostgreSQL

- Таблица `templates (name TEXT PK, html TEXT, sample_json TEXT, updated_at TIMESTAMPTZ)`
  создаётся автоматически при старте; при пустой БД встроенные шаблоны переносятся в неё.
- Для рендеринга Playwright шаблоны материализуются в локальный кэш
  `{ContentRoot}/templates-cache` (настройка `Templates:CacheDirectory`); кэш — производный,
  источник истины — БД.
- Подключение: `Templates:ConnectionString` (или `ConnectionStrings:Templates`), например
  `Host=localhost;Port=5432;Database=videorender;Username=videorender;Password=videorender`.

Запуск всего стека с PostgreSQL (опциональный сервис `postgres`, профиль `postgres`):

```bash
# Linux/macOS
TEMPLATES_PROVIDER=Postgres docker compose --profile postgres up -d

# Windows (cmd)
set TEMPLATES_PROVIDER=Postgres&& docker compose --profile postgres up -d

# Windows (PowerShell)
$env:TEMPLATES_PROVIDER="Postgres"; docker compose --profile postgres up -d
```

Вернуться к дисковому хранению: `docker compose up -d` без профиля и без
`TEMPLATES_PROVIDER` (шаблоны, созданные в БД, останутся в volume `postgres-data`).

### Работа с шаблонами (CRUD API)

- `GET /api/templates` — каталог; `GET /api/templates/{name}` — детали + полный HTML.
- `POST /api/templates` — создать; `PUT /api/templates/{name}` — обновить;
  `DELETE /api/templates/{name}` — удалить (подробности в разделе [API-контракты](#api-контракты)).
- Созданный/обновлённый шаблон сразу доступен для рендеринга без перезапуска.
- В MAUI-клиенте каталог загружается автоматически при подключении;
  кнопка «⟳» рядом с выбором шаблона перечитывает его в любой момент.

---

## API-контракты

### GET /api/templates

```json
{
  "count": 7,
  "templates": [
    {
      "name": "new_year",
      "title": "Новогоднее поздравление",
      "description": "…",
      "complexity": "simple",
      "defaultDurationSeconds": 10,
      "minDurationSeconds": 5,
      "maxDurationSeconds": 30,
      "audioTracks": ["ambient_sine_440.mp3", "ambient_tremolo_523.mp3", "chime_slide_220.mp3"],
      "sampleData": { "title": "С Новым", "year": "2027", "…": "…" }
    }
  ]
}
```

### CRUD шаблонов

| Метод | Маршрут | Описание |
|---|---|---|
| `GET` | `/api/templates/{name}` | Детали шаблона: метаданные + `sampleData` + полный `html` |
| `POST` | `/api/templates` | Создать шаблон (201; 409 — имя занято, 400 — ошибка валидации) |
| `PUT` | `/api/templates/{name}` | Обновить метаданные, HTML и sample (200; 404 — не найден) |
| `DELETE` | `/api/templates/{name}` | Удалить шаблон и его sample-файл (204; 404) |

Тело POST/PUT: `{ "name"?, "title", "description"?, "complexity"?, "defaultDurationSeconds"?,
"minDurationSeconds"?, "maxDurationSeconds"?, "html", "sampleData"? }`.
Имя: строчные латинские буквы, цифры, `_`, `-` (до 64 символов). HTML — самодостаточный 1280×720
с контрактом `window.initTemplate(data)`; строка `template-meta` генерируется из метаданных автоматически.
Созданный шаблон сразу доступен для рендеринга без перезапуска. В Docker шаблоны хранятся
в volume `templates-data` и переживают пересоздание контейнера.

### POST /api/render/sync

Тело: `{ "templateName", "durationSeconds"?, "audioFileName"?, "width"?, "height"?, "quality"?, "data" }` —
рендер выполняется в рамках запроса. Ответ 200:

```json
{ "jobId", "status": "Completed", "stage", "progressPercent": 100,
  "videoUrl", "fileSizeBytes", "renderTimeMs", "objectKey" }
```

`?asFile=true` — 302-редирект на presigned URL файла в MinIO.
Ошибки рендеринга → `500` с `ProblemDetails.detail`.

**Опциональные параметры видео** (принимаются sync/async; в page `width`/`height` внедряются в данные):

| Параметр | Тип | По умолчанию | Описание |
|---|---|---|---|
| `width` | int | 1280 (`Render:Width`) | Ширина видео в пикселях; чётное, 16–4096 |
| `height` | int | 720 (`Render:Height`) | Высота видео в пикселях; чётное, 16–4096 |
| `quality` | string | `Ffmpeg:Crf` (20) | `low` → CRF 28, `medium` → CRF 23, `high` → CRF 18 |

Если `width`/`height` заданы, они передаются шаблону в данных как `__width`/`__height`
(корень `data` должен быть JSON-объектом) — шаблон может адаптировать вёрстку под размер.
Чётность обязательна из-за пиксельного формата `yuv420p`. Некорректные значения → `400`.

### POST /api/render/page

Возвращает **HTML-страницу, на которой основан рендер**, вместо видео: шаблон + внедрённые
данные (`window.__renderData`), без Playwright/FFmpeg/MinIO. Тело запроса совпадает с
`POST /api/render/sync` (`durationSeconds`/`quality` принимаются, но на страницу не влияют).

```json
{ "templateName": "new_year", "audioFileName": "ambient_sine_440.mp3",
  "data": { "recipientName": "Команда" } }
```

Ответ `200` — JSON-конверт, как у sync: `{ "templateName", "status": "Completed", "stage",
"progressPercent": 100, "html", "pageSizeBytes", "renderTimeMs" }`. Поле `html` — полная страница
с инъекцией `<script>window.__renderData = JSON.parse(...)</script>` сразу после `<head>`
(та же семантика, что при рендеринге видео). Заданные `width`/`height` внедряются в данные
шаблона как `__width`/`__height`. При `?asFile=true` возвращается сам HTML
(`text/html`) — его можно открыть в браузере или сохранить как `.html`. `400` — неизвестный
шаблон или аудиофайл.

**Встроенный звук**: если задан `audioFileName`, аудио встраивается прямо в страницу как
base64 data URI (`<audio autoplay loop controls>` перед `</body>`) — страница остаётся
самодостаточной и звучит без внешних файлов. Из-за политики autoplay браузеров элемент
имеет controls и повторяет попытку запуска по первому клику. В MAUI-клиенте кнопка
«📄 Страница» показывает эту страницу во встроенном WebView (предпросмотр без генерации видео).

### POST /api/render/page/async

Асинхронный вариант генерации страницы — полная аналогия с `POST /api/render/async`:
тело совпадает с `POST /api/render/page` (+ `webhookUrl`?/`webhookSecret`?), задача ставится
в `Channel<RenderJob>`, немедленный ответ `202 Accepted`:

```json
{ "jobId": "…", "status": "Queued",
  "signalRHubUrl": "http://localhost:5000/hubs/render",
  "statusUrl": "/api/render/status/…" }
```

Готовый HTML возвращается в поле **`pageHtml`** ответа `GET /api/render/status/{jobId}`
(стадии: `Queued` → `Completed` | `Failed`). Финальное событие `RenderCompleted` рассылается
в SignalR-группу `job-{jobId}` (`videoUrl = null`); при заданном `webhookUrl` отправляется
вебхук с HMAC-SHA256 подписью. Звук и размеры встраиваются так же, как в синхронном варианте.

### POST /api/render/async

Тело: `{ "templateName", "durationSeconds"?, "audioFileName"?, "width"?, "height"?, "quality"?,
"data", "webhookUrl"?, "webhookSecret"? }` — задача ставится в `Channel<RenderJob>`,
немедленный ответ `202 Accepted`:

```json
{ "jobId": "…", "status": "Queued",
  "signalRHubUrl": "http://localhost:5000/hubs/render",
  "statusUrl": "/api/render/status/…" }
```

### GET /api/render/status/{jobId}

```json
{ "jobId": "…", "status": "RenderingHtml", "stage": "RenderingHtml",
  "progressPercent": 34, "videoUrl": null, "pageHtml": null, "fileSizeBytes": null,
  "renderTimeMs": null, "error": null, "objectKey": null }
```

Для page-задач (`POST /api/render/page/async`) в `pageHtml` возвращается готовый HTML страницы.

Стадии: `Queued` → `RenderingHtml` → `EncodingAudio` → `UploadingS3` → `Completed` | `Failed`.

### POST /api/webhook-receiver (тестовый)

Логирует входящий вебхук, проверяет подпись (секрет: заголовок `X-Webhook-Secret`
или настройка `Webhook:TestSecret`), рассылает событие в SignalR-группу `webhooks`.
`GET /api/webhook-receiver` возвращает последние 20 принятых вебхуков.

### GET /health

Healthcheck для docker-compose: `{ "status": "healthy", "timestampUtc": "…" }`.

---

## SignalR-хаб

Хаб: **`/hubs/render`** (поддержка CORS с credentials для MAUI-клиента).

**Методы клиента → сервер:**

| Метод | Описание |
|---|---|
| `SubscribeToJob(jobId)` | Добавляет подключение в группу `job-{jobId}` |
| `UnsubscribeFromJob(jobId)` | Убирает подключение из группы |

**События сервер → клиент:**

| Событие | Параметры |
|---|---|
| `RenderProgressUpdated` | `(jobId, stage, progressPercent)` — на каждом этапе: Queued → RenderingHtml → EncodingAudio → UploadingS3 |
| `RenderCompleted` | `(jobId, videoUrl, renderTimeMs, fileSizeBytes)` |
| `RenderFailed` | `(jobId, errorMessage)` |

Пример (.NET-клиент):

```csharp
var hub = new HubConnectionBuilder()
    .WithUrl("http://localhost:5000/hubs/render")
    .WithAutomaticReconnect()
    .Build();

hub.On<string, string, int>("RenderProgressUpdated",
    (jobId, stage, percent) => Console.WriteLine($"{stage}: {percent}%"));
hub.On<string, string?, long, long>("RenderCompleted",
    (jobId, url, ms, bytes) => Console.WriteLine($"Готово: {url}"));
hub.On<string, string>("RenderFailed",
    (jobId, error) => Console.WriteLine($"Ошибка: {error}"));

await hub.StartAsync();
var accepted = await api.RenderAsyncAsync(request);
await hub.InvokeAsync("SubscribeToJob", accepted.JobId);
```

---

## Webhook-контракт

Если в `POST /api/render/async` передан `webhookUrl`, после завершения задачи
(успех **или** ошибка) сервер отправляет POST с JSON:

```json
{
  "event": "render.completed",
  "jobId": "b6f2c1d8e94a4f0aa11c2d3e4f5a6b7c",
  "status": "Completed",
  "videoUrl": "http://localhost:9000/rendered-videos/videos/…/….mp4",
  "error": null,
  "timestampUtc": "2026-12-05T12:34:56.789Z"
}
```

при ошибке: `"event": "render.failed"`, `"status": "Failed"`, `"videoUrl": null`, `"error": "текст"`.

**Подпись.** Если передан `webhookSecret`, в заголовке `X-Webhook-Signature`
идёт hex-представление `HMAC-SHA256(secret, body)`. Проверка на стороне приёмника:

```csharp
bool ok = WebhookSigner.Verify(secret, bodyBytes, Request.Headers["X-Webhook-Signature"]);
```

**Retry-политика:** 3 попытки с экспоненциальной задержкой (2с → 4с → 8с);
не-2xx ответ или сетевая ошибка считается неудачей попытки.

Для локального теста укажите `webhookUrl = http://localhost:5000/api/webhook-receiver` —
API сам примет свой вебхук и покажет его через `GET /api/webhook-receiver`.

---

## MAUI-клиент

`src/VideoRender.Client` — кроссплатформенное приложение (Android / iOS / MacCatalyst / Windows):

- **Подключение**: поле Base URL (по умолчанию `http://localhost:5000`) + индикатор
  `Connected` / `Disconnected` (SignalR `WithAutomaticReconnect`). При подключении каталог
  шаблонов загружается автоматически; повторное подключение корректно освобождает старое
  соединение, а кнопка «⟳» перечитывает шаблоны без переподключения.
- **Настройка задачи**: `Picker` шаблонов из `GET /api/templates` c автоподстановкой
  `sampleData` в JSON-редактор (моноширинный `Editor`) и дефолтной длительности;
  слайдер длительности, выбор аудиодорожки, поля Webhook URL / Secret.
- **Размер и качество видео**: поля «Ширина» / «Высота» (по умолчанию 1280×720, чётные
  16–4096; передаются в API и шаблону как `__width`/`__height`) и `Picker` качества
  («— по умолчанию —» / `low` / `medium` / `high`). Применяются и к рендерингу видео,
  и к предпросмотру страницы; некорректные размеры подсвечиваются в статусе до отправки.
- **Режимы**: *Синхронный* (один HTTP-запрос) или *Асинхронный (SignalR)* —
  во втором клиент подписывается через `SubscribeToJob(jobId)` и обновляет
  `ProgressBar` и статус этапа в реальном времени, без поллинга
  (поллинг `/api/render/status` остаётся fallback'ом).
- **Просмотр**: `MediaElement` автоматически играет `videoUrl`; кнопки «Открыть в браузере»
  и «Копировать ссылку»; журнал последних 30 сгенерированных роликов.
- **Скачивание**: кнопка ⬇ в строке журнала сохраняет ролик на устройство
  (`VideoFileSaver`, без внешних зависимостей): Windows — диалог «Сохранить как»,
  Android — `Movies/VideoRender` через MediaStore (на API 24–28 — каталог приложения),
  iOS / MacCatalyst — системный диалог «Файлы».
- **Предпросмотр страницы**: кнопка «📄 Страница» запрашивает `POST /api/render/page`
  и показывает HTML-страницу (основу видео) во WebView — без рендеринга; закрывается кнопкой «✕».

Сборка (нужны соответствующие workload'ы и SDK платформ):

```bash
dotnet workload install maui        # android / maccatalyst
dotnet build -t:Run -f net10.0-android src/VideoRender.Client   # Android
# Windows: dotnet build -t:Run -f net10.0-windows10.0.19041.0 src/VideoRender.Client
```

> Для Android-эмулятора `localhost` указывает на само устройство — используйте
> `http://10.0.2.2:5000` (алиас хоста). iOS требует включённого ATS-исключения
> для локального HTTP (уже добавлено в `Info.plist`).

---

## Конфигурация

`src/VideoRender.Api/appsettings.json` (переопределяется env-переменными `Section__Key`):

| Ключ | По умолчанию | Описание |
|---|---|---|
| `Render:Width` / `Render:Height` | 1280 / 720 | Разрешение видео |
| `Render:FramesPerSecond` | 30 | FPS записи |
| `Render:FfmpegPath` | `ffmpeg` | Путь к ffmpeg |
| `Render:RenderTimeoutSeconds` | 300 | Таймаут задачи |
| `Render:MaxConcurrentRenders` | 2 | Размер `SemaphoreSlim` |
| `Render:JobRetentionMinutes` | 60 | Сколько минут хранить завершённые задачи в реестре состояний |
| `Render:TempDirectory` | `%TEMP%/videorender` | Временные `.webm`/`.mp4` |
| `Ffmpeg:Preset` / `Ffmpeg:Crf` | veryfast / 20 | Качество x264 |
| `Minio:Endpoint` | `localhost:9000` | S3 endpoint |
| `Minio:Bucket` | `rendered-videos` | Бакет (создаётся при старте) |
| `Minio:PresignExpiryMinutes` | 120 | Срок presigned URL |
| `Minio:PublicBaseUrl` | `http://localhost:9000` | База публичных ссылок |
| `Webhook:TestSecret` | `test-webhook-secret` | Секрет тестового приёмника |
| `Templates:Provider` | `Disk` | Хранилище шаблонов: `Disk` или `Postgres` |
| `Templates:ConnectionString` | — | Строка подключения PostgreSQL (или `ConnectionStrings:Templates`) |
| `Templates:CacheDirectory` | `templates-cache` | Локальный кэш шаблонов для Postgres (относительно ContentRoot) |

---

## CI

`.github/workflows/dotnet-ci.yml` — на каждый push/PR в `main`:
`dotnet restore` → `dotnet build -c Release` → `dotnet publish` (smoke-check) →
артефакт сборки. MAUI-клиент не собирается в CI (требует платформенных SDK),
проверяется только API.

> **Примечание:** если ворклоут ещё не включён, его файл лежит в `.github/ci-workflow.yml` —
> перенесите в `.github/workflows/` (GitHub не позволяет токену без скоупа `workflow`
> писать в эту папку):
>
> ```bash
> mv .github/ci-workflow.yml .github/workflows/dotnet-ci.yml
> git add .github/workflows/dotnet-ci.yml && git commit -m "ci: enable workflow" && git push
> ```

---

## Лицензия

Apache 2.0 © [Morozov Dmitry Anatolievich](LICENSE)
